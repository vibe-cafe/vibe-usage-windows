//! 「复制诊断信息」: the app's own half of the one-click diagnostics summary.
//!
//! Approved by the maintainer on 2026-11-09 under the architecture approval
//! gate (一键诊断方案修订二: "可以开工，你派活吧。 1、2、3我都同意。"). It is
//! built only when the user presses the button, stays on this machine, and is
//! copied to the clipboard by the user's own action.
//!
//! Whitelist only. Every field is an enum, a number, a boolean or one of our
//! fixed templates: no path or directory name, no hostname (a 4-character
//! hash instead), no environment-variable *value*, no proxy address, no key,
//! no Claude Code output and no CLI text. Variable names are reported only
//! when they look like ordinary names (`[A-Z0-9_]`); anything else is counted.
//! The backend formats and scrubs the report before returning it to the host.
//!
//! The CLI's own `doctor --json` (plan step 2′) runs alongside and is merged
//! in through `services::cli_doctor`, which applies the same whitelist rule;
//! when the CLI cannot answer the report still has this half. It does not
//! touch the test-build diagnostics module.

use crate::services::claude_usage::{self, CandidateNow, ProbeRecord};
use crate::services::cli_doctor::{self, CliDoctor};
use crate::services::sync_engine;
use crate::services::sync_history::{self, KeyVerdict, SyncRecord};
use crate::state::SyncStatus;
use crate::system_proxy::{self, ProxySettings, Route};
use serde::Serialize;
use sha2::{Digest, Sha256};
use std::path::Path;
use crate::Backend;
use vibe_core::runtime::RuntimeKind;
use vibe_core::{
    ProviderRateLimit, RateLimitEmptyReason, RateLimitLiveFailure, RateLimitProvider,
    RateLimitSource, RateLimitStatus,
};

pub const SCHEMA_VERSION: u32 = 1;
const MAX_NAMES: usize = 20;
const PROXY_VARIABLES: [&str; 3] = ["HTTPS_PROXY", "HTTP_PROXY", "ALL_PROXY"];

#[derive(Debug, Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct DiagnosticsReport {
    pub schema_version: u32,
    /// Epoch milliseconds.
    pub generated_at: u64,
    pub app: AppInfo,
    pub system: SystemInfo,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub runtime: Option<RuntimeInfo>,
    pub cli: CliInfo,
    pub account: AccountInfo,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub device_tag: Option<String>,
    pub network: NetworkInfo,
    pub scheduler: SchedulerInfo,
    /// The app's own sync history, newest first.
    pub syncs: Vec<SyncRecord>,
    pub quotas: Vec<QuotaCard>,
    pub claude: ClaudeInfo,
    /// The CLI's `doctor --json`, or why it could not answer.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub doctor: Option<CliDoctor>,
}

#[derive(Debug, Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct AppInfo {
    pub version: String,
    pub build: BuildKind,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub enum BuildKind {
    Release,
    ExternalTest,
    Development,
}

#[derive(Debug, Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct SystemInfo {
    /// 10 or 11, from the build number.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub windows_release: Option<u8>,
    /// `23H2`-style feature-update name, alphanumeric only.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub display_version: Option<String>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub build: Option<u32>,
    pub architecture: &'static str,
}

#[derive(Debug, Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct RuntimeInfo {
    pub kind: RuntimeName,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub version: Option<String>,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub enum RuntimeName {
    BundledNode,
    SystemNode,
    Bun,
}

#[derive(Debug, Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct CliInfo {
    pub launcher_present: bool,
    /// Highest complete version in the launcher's cache.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub cached_version: Option<String>,
}

#[derive(Debug, Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct AccountInfo {
    pub key_configured: bool,
    /// What the newest sync says about the key (only the newest record).
    pub last_sync_key: KeyVerdict,
}

#[derive(Debug, Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct NetworkInfo {
    pub system_proxy: ProxyKind,
    /// The CLI takes the manual proxy unless the app has its own proxy.
    pub system_proxy_passed_to_sync: bool,
    /// An automatic proxy script (PAC, 「使用设置脚本」) is configured. Only
    /// its presence; the address is never read out.
    pub auto_config_script: bool,
    pub variables: Vec<ProxyVariable>,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub enum ProxyKind {
    None,
    /// Enabled, pointing at this machine (a local proxy client).
    Loopback,
    /// Enabled, pointing elsewhere.
    Remote,
    SocksLoopback,
    SocksRemote,
    /// Enabled, but not a value the app can hand on.
    Unrecognized,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct ProxyVariable {
    pub name: &'static str,
    /// Set as a user environment variable.
    pub user: bool,
    /// Set as a system environment variable.
    pub system: bool,
    /// Present in the app's own process environment.
    pub app: bool,
}

#[derive(Debug, Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct SchedulerInfo {
    pub running: bool,
    pub syncing: bool,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub last_success_at: Option<u64>,
}

#[derive(Debug, Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct QuotaCard {
    pub provider: RateLimitProvider,
    pub status: &'static str,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub source: Option<RateLimitSource>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub live_failure: Option<RateLimitLiveFailure>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub empty_reason: Option<RateLimitEmptyReason>,
    pub meter_count: usize,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub data_as_of: Option<f64>,
}

#[derive(Debug, Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct ClaudeInfo {
    pub selected: bool,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub last_probe: Option<ProbeRecord>,
    pub candidates: Vec<CandidateNow>,
    /// File names of every `claude.*` on PATH (`claude.cmd`, `claude`, …).
    pub path_matches: Vec<String>,
    /// `ANTHROPIC*` / `CLAUDE*` user environment variables, names only.
    pub user_variables: VariableNames,
    pub settings: ClaudeSettings,
    pub config_dir_set: bool,
}

#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct VariableNames {
    pub names: Vec<String>,
    /// Names not shown: unusual characters, or beyond the first twenty.
    pub other: usize,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
#[serde(tag = "kind", rename_all = "camelCase")]
pub enum ClaudeSettings {
    Missing,
    Unreadable,
    /// Names of the keys under `env`, never their values.
    Read {
        env: VariableNames,
    },
}

/// The app's half, the Claude candidates' versions and the CLI's `doctor`
/// run side by side; `doctor` bounds the wait (`cli_doctor::TIMEOUT`).
pub async fn collect(app: &Backend) -> DiagnosticsReport {
    let blocking_app = app.clone();
    let local = tokio::task::spawn_blocking(move || collect_local(&blocking_app));
    let (local, candidates, doctor) = tokio::join!(
        local,
        claude_usage::candidates_with_versions(),
        cli_doctor::run(app)
    );
    let mut report = local.expect("diagnostics collection panicked");
    report.claude.candidates = candidates;
    report.doctor = Some(doctor);
    report
}

/// Both preview and clipboard consume this same locally assembled report.
pub(crate) fn text(report: &DiagnosticsReport) -> String {
    let time = |ms| {
        chrono::DateTime::from_timestamp_millis(ms)
            .map(|t| {
                t.with_timezone(&chrono::Local)
                    .format("%Y-%m-%d %H:%M:%S")
                    .to_string()
            })
            .unwrap_or_else(|| "?".into())
    };
    let build = match report.app.build {
        BuildKind::Release => "正式版",
        BuildKind::ExternalTest => "外测版",
        BuildKind::Development => "开发版",
    };
    let runtime = report
        .runtime
        .as_ref()
        .map(|rt| {
            let name = match rt.kind {
                RuntimeName::BundledNode => "App 内置 Node",
                RuntimeName::SystemNode => "系统 Node",
                RuntimeName::Bun => "Bun",
            };
            format!("{name} {}", rt.version.as_deref().unwrap_or("版本未知"))
        })
        .unwrap_or_else(|| "未找到 Node.js 或 Bun".into());
    let verdict = match report.account.last_sync_key {
        KeyVerdict::NoRecord => "暂无同步记录",
        KeyVerdict::Accepted => "最近一次同步未被服务器拒绝",
        KeyVerdict::Rejected => "最近一次同步被服务器拒绝（Key 无效）",
        KeyVerdict::Undetermined => "最近一次同步无法判断 Key 是否被拒",
    };
    let mut lines = vec![
        format!(
            "Vibe Usage 原生版诊断报告 v{} · {}",
            report.schema_version,
            time(report.generated_at as i64)
        ),
        format!(
            "Windows {} {}（build {}）· {} · App {} {build} · {runtime}",
            report
                .system
                .windows_release
                .map(|v| v.to_string())
                .unwrap_or_else(|| "?".into()),
            report.system.display_version.as_deref().unwrap_or(""),
            report
                .system
                .build
                .map(|v| v.to_string())
                .unwrap_or_else(|| "?".into()),
            report.system.architecture,
            report.app.version
        ),
        format!(
            "CLI 启动器{} · 本机缓存 {}",
            if report.cli.launcher_present {
                "已就绪"
            } else {
                "缺失"
            },
            report.cli.cached_version.as_deref().unwrap_or("无")
        ),
        format!(
            "账号{} · {verdict}",
            if report.account.key_configured {
                "已配置 Key"
            } else {
                "未配置 Key"
            }
        ),
    ];
    if let Some(tag) = &report.device_tag {
        lines.push(format!("设备标签 {tag}"));
    }
    let proxy = match report.network.system_proxy {
        ProxyKind::None => "无",
        ProxyKind::Loopback => "本机地址",
        ProxyKind::Remote => "外部地址",
        ProxyKind::SocksLoopback => "SOCKS，本机地址",
        ProxyKind::SocksRemote => "SOCKS，外部地址",
        ProxyKind::Unrecognized => "已开启，格式无法识别",
    };
    let yes = |present| if present { "有" } else { "无" };
    lines.push(format!(
        "系统代理 {proxy} · PAC {} · 系统代理交给同步 {}",
        yes(report.network.auto_config_script),
        yes(report.network.system_proxy_passed_to_sync)
    ));
    for v in &report.network.variables {
        lines.push(format!(
            "  {}  用户变量 {} · 系统变量 {} · App 环境 {}",
            v.name,
            yes(v.user),
            yes(v.system),
            yes(v.app)
        ));
    }
    lines.push(format!(
        "定时同步{}{} · 上次成功 {}",
        if report.scheduler.running {
            "运行中（每 30 分钟）"
        } else {
            "未运行"
        },
        if report.scheduler.syncing {
            " · 正在同步"
        } else {
            ""
        },
        report
            .scheduler
            .last_success_at
            .map(|ms| time(ms as i64))
            .unwrap_or_else(|| "暂无记录".into())
    ));
    lines.push("最近同步（新的在前）".into());
    if report.syncs.is_empty() {
        lines.push("  暂无记录".into());
    }
    for row in &report.syncs {
        let trigger = if row.trigger == sync_history::SyncTrigger::Manual {
            "手动"
        } else {
            "定时"
        };
        let outcome = match row.outcome {
            sync_history::SyncOutcome::Success => "成功",
            sync_history::SyncOutcome::Failed => "失败",
            sync_history::SyncOutcome::TimedOut => "超时",
            sync_history::SyncOutcome::CliStartupFailed => "CLI 启动失败",
        };
        let mut line = format!(
            "  {}  {trigger} · {outcome} · {:.1} 秒",
            time(row.started_at as i64),
            row.duration_ms as f64 / 1000.0
        );
        if let Some(reason) = row.reason {
            line.push_str(&format!(" · {reason:?}"));
        }
        if let Some(stage) = row.cli_fallback {
            line.push_str(&format!(" · 回退到缓存 CLI（{stage:?}）"));
        }
        lines.push(line);
    }
    // Retain all typed probe steps, tool counters and CLI reason codes in
    // the detailed sections used by support.
    let value = serde_json::to_value(report).expect("typed diagnostics");
    for (key, title) in [
        ("quotas", "订阅配额"),
        ("claude", "Claude 探测"),
        ("doctor", "CLI 诊断"),
    ] {
        if let Some(section) = value.get(key) {
            lines.push(format!(
                "{title}\n{}",
                serde_json::to_string_pretty(section).expect("JSON value")
            ));
        }
    }
    scrub(&lines.join("\n"))
}

fn scrub(text: &str) -> String {
    use regex::{Captures, Regex};
    use std::sync::LazyLock;
    static PRIVATE: LazyLock<Regex> = LazyLock::new(|| {
        Regex::new(concat!(
            r#"(?i:[a-z][a-z0-9+.\-]*://)[^\s"·]*|[A-Za-z]:[\\/][^\n"·]*|\\\\[^\s"·]+|"#,
            r#"/(?:Users|home)/[^\n"·]*|-(?:Users|home)-[^\s"·]*|(?:vbu_|sk-)[A-Za-z0-9_-]+|"#,
            r#"Bearer\s+[^\s"]+|eyJ[A-Za-z0-9_-]*(?:\.[A-Za-z0-9_-]*)*|"#,
            r#"[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}|[A-Za-z0-9_.=+/\-]{40,}"#
        ))
        .unwrap()
    });
    PRIVATE
        .replace_all(text, |m: &Captures<'_>| {
            let word = &m[0];
            if word
                .bytes()
                .all(|c| c.is_ascii_uppercase() || c.is_ascii_digit() || c == b'_')
            {
                word.to_owned()
            } else {
                "***".into()
            }
        })
        .into_owned()
}

fn collect_local(app: &Backend) -> DiagnosticsReport {
    let ctx = app.ctx();
    let config_dir = ctx.config.config_dir.clone();
    let syncs = ctx
        .settings_path
        .parent()
        .map(|dir| sync_history::load(&sync_history::path_in(dir)))
        .unwrap_or_default();
    let sync_state = ctx.sync_state.lock().unwrap().clone();
    let scheduler_running = ctx.scheduler_task.lock().unwrap().is_some();
    let selected = ctx
        .settings
        .lock()
        .unwrap()
        .selected_quota_product_ids
        .clone();
    let quotas = {
        let cache = ctx.rate_limits.lock().unwrap();
        selected
            .iter()
            .map(|provider| quota_card(*provider, cache.snapshots.get(provider).map(|(s, _)| s)))
            .collect()
    };
    let environment = vibe_core::quota_product::DiscoveryEnvironment::live();
    let user_names = registry::environment_names(registry::Scope::User);
    let system_names = registry::environment_names(registry::Scope::System);

    DiagnosticsReport {
        schema_version: SCHEMA_VERSION,
        generated_at: now_ms(),
        app: AppInfo {
            version: plain_version(&app.options().version)
                .unwrap_or_else(|| "?".into()),
            build: if crate::state::IS_DEV {
                BuildKind::Development
            } else if cfg!(feature = "external-test-diagnostics") {
                BuildKind::ExternalTest
            } else {
                BuildKind::Release
            },
        },
        system: system_info(),
        runtime: runtime_info(app),
        cli: CliInfo {
            launcher_present: sync_engine::cli_entry(app).is_some(),
            cached_version: cached_cli_version(&config_dir.join("cli-cache")),
        },
        account: AccountInfo {
            key_configured: ctx.config.is_configured(),
            last_sync_key: sync_history::last_key_verdict(&syncs),
        },
        device_tag: gethostname::gethostname().to_str().map(device_tag),
        network: network_info(
            &system_proxy::read_settings(),
            &user_names,
            &system_names,
            |name| std::env::var(name).ok(),
        ),
        scheduler: SchedulerInfo {
            running: scheduler_running,
            syncing: sync_state.status == SyncStatus::Syncing,
            last_success_at: sync_state.last_sync_at,
        },
        syncs,
        quotas,
        claude: ClaudeInfo {
            selected: selected.contains(&RateLimitProvider::ClaudeCode),
            last_probe: claude_usage::last_probe(),
            candidates: Vec::new(),
            path_matches: vibe_core::claude_code::path_match_names(&environment),
            user_variables: variable_names(
                user_names
                    .iter()
                    .filter(|name| is_claude_related(name))
                    .cloned(),
            ),
            settings: claude_settings(&claude_settings_file()),
            config_dir_set: std::env::var_os("CLAUDE_CONFIG_DIR")
                .is_some_and(|value| !value.is_empty()),
        },
        doctor: None,
    }
}

pub(crate) fn system_info() -> SystemInfo {
    let (build, display_version) = registry::windows_version();
    SystemInfo {
        windows_release: build.map(windows_release),
        display_version: display_version.and_then(|value| short_token(&value)),
        build,
        architecture: std::env::consts::ARCH,
    }
}

/// Runs `node -v`, so call it off the async threads.
pub(crate) fn runtime_info(app: &Backend) -> Option<RuntimeInfo> {
    sync_engine::detect_runtime(app).map(|runtime| RuntimeInfo {
        kind: match runtime.kind {
            RuntimeKind::BundledNode => RuntimeName::BundledNode,
            RuntimeKind::Node => RuntimeName::SystemNode,
            RuntimeKind::Bun => RuntimeName::Bun,
        },
        version: sync_engine::runtime_version(&runtime),
    })
}

fn now_ms() -> u64 {
    std::time::SystemTime::now()
        .duration_since(std::time::UNIX_EPOCH)
        .map(|d| d.as_millis() as u64)
        .unwrap_or(0)
}

fn quota_card(provider: RateLimitProvider, snapshot: Option<&ProviderRateLimit>) -> QuotaCard {
    let Some(snapshot) = snapshot else {
        return QuotaCard {
            provider,
            status: "notRead",
            source: None,
            live_failure: None,
            empty_reason: None,
            meter_count: 0,
            data_as_of: None,
        };
    };
    QuotaCard {
        provider,
        // The kind only: `Error`'s message is never copied.
        status: match snapshot.status {
            RateLimitStatus::Ok => "ok",
            RateLimitStatus::NoData => "noData",
            RateLimitStatus::Disabled => "disabled",
            RateLimitStatus::Unauthorized => "unauthorized",
            RateLimitStatus::RetryableError => "retryableError",
            RateLimitStatus::Error { .. } => "error",
        },
        source: snapshot.source,
        live_failure: snapshot.live_failure,
        empty_reason: snapshot.empty_reason,
        meter_count: snapshot.meter_count(),
        data_as_of: snapshot.data_as_of,
    }
}

/// A short hash that tells one person's two machines apart without showing
/// the hostname (which often carries a real name).
fn device_tag(hostname: &str) -> String {
    let digest = Sha256::digest(hostname.trim().to_lowercase().as_bytes());
    format!("{:02x}{:02x}", digest[0], digest[1])
}

fn windows_release(build: u32) -> u8 {
    if build >= 22000 {
        11
    } else {
        10
    }
}

/// Digits and dots only (`0.7.5`), or nothing.
pub(crate) fn plain_version(raw: &str) -> Option<String> {
    let version = raw.trim().trim_start_matches('v');
    let valid = !version.is_empty()
        && version.len() <= 20
        && version
            .split('.')
            .all(|part| !part.is_empty() && part.bytes().all(|b| b.is_ascii_digit()));
    valid.then(|| version.to_string())
}

/// An alphanumeric token of at most eight characters (`23H2`), or nothing.
fn short_token(raw: &str) -> Option<String> {
    let token = raw.trim();
    (!token.is_empty() && token.len() <= 8 && token.bytes().all(|b| b.is_ascii_alphanumeric()))
        .then(|| token.to_string())
}

/// Highest complete version in the launcher's cache (`<config>/cli-cache`).
pub(crate) fn cached_cli_version(cache: &Path) -> Option<String> {
    let entries = std::fs::read_dir(cache).ok()?;
    entries
        .flatten()
        .filter(|entry| entry.path().join("complete").is_file())
        .filter_map(|entry| plain_version(&entry.file_name().to_string_lossy()))
        .max_by_key(|version| {
            version
                .split('.')
                .map(|part| part.parse::<u64>().unwrap_or(0))
                .collect::<Vec<_>>()
        })
}

fn network_info(
    settings: &ProxySettings,
    user: &[String],
    system: &[String],
    lookup: impl Fn(&str) -> Option<String>,
) -> NetworkInfo {
    // Report the manual HTTPS choice only. Live routes would evaluate PAC.
    let route = match (settings.proxy_enable, settings.proxy_server.as_deref()) {
        (true, Some(server)) => system_proxy::route_from_proxy_server(server, true),
        _ => Route::Direct,
    };
    let local = route.proxy_endpoint().is_some_and(|(host, _)| {
        host.eq_ignore_ascii_case("localhost")
            || host
                .parse::<std::net::IpAddr>()
                .is_ok_and(|ip| ip.is_loopback())
    });
    NetworkInfo {
        system_proxy: match route {
            Route::Direct => ProxyKind::None,
            Route::Unresolved => ProxyKind::Unrecognized,
            Route::Http(_) if local => ProxyKind::Loopback,
            Route::Http(_) => ProxyKind::Remote,
            Route::Socks(_) if local => ProxyKind::SocksLoopback,
            Route::Socks(_) => ProxyKind::SocksRemote,
        },
        system_proxy_passed_to_sync: matches!(route, Route::Http(_) | Route::Socks(_))
            && !system_proxy::has_own_proxy(&lookup),
        auto_config_script: settings.auto_config_url.is_some(),
        variables: proxy_variables(user, system, |name| {
            lookup(name).is_some_and(|value| !value.trim().is_empty())
        }),
    }
}

fn proxy_variables(
    user: &[String],
    system: &[String],
    app_has: impl Fn(&str) -> bool,
) -> Vec<ProxyVariable> {
    let has =
        |names: &[String], wanted: &str| names.iter().any(|name| name.eq_ignore_ascii_case(wanted));
    PROXY_VARIABLES
        .iter()
        .map(|name| ProxyVariable {
            name,
            user: has(user, name),
            system: has(system, name),
            app: app_has(name) || app_has(&name.to_ascii_lowercase()),
        })
        .collect()
}

fn is_claude_related(name: &str) -> bool {
    let upper = name.to_ascii_uppercase();
    upper.starts_with("ANTHROPIC") || upper.starts_with("CLAUDE")
}

/// Ordinary variable names (`[A-Z0-9_]`, at most 64 characters), sorted and
/// de-duplicated; anything else is only counted.
fn variable_names(names: impl IntoIterator<Item = String>) -> VariableNames {
    let mut shown = Vec::new();
    let mut other = 0;
    for name in names {
        let upper = name.to_ascii_uppercase();
        let ordinary = !upper.is_empty()
            && upper.len() <= 64
            && upper
                .bytes()
                .all(|b| b.is_ascii_uppercase() || b.is_ascii_digit() || b == b'_');
        if ordinary {
            shown.push(upper);
        } else {
            other += 1;
        }
    }
    shown.sort();
    shown.dedup();
    if shown.len() > MAX_NAMES {
        other += shown.len() - MAX_NAMES;
        shown.truncate(MAX_NAMES);
    }
    VariableNames {
        names: shown,
        other,
    }
}

pub(crate) fn claude_settings_file() -> std::path::PathBuf {
    std::env::var_os("CLAUDE_CONFIG_DIR")
        .filter(|value| !value.is_empty())
        .map(std::path::PathBuf::from)
        .or_else(|| dirs::home_dir().map(|home| home.join(".claude")))
        .unwrap_or_else(|| std::path::PathBuf::from(".claude"))
        .join("settings.json")
}

fn claude_settings(file: &Path) -> ClaudeSettings {
    let Ok(bytes) = std::fs::read(file) else {
        return if file.exists() {
            ClaudeSettings::Unreadable
        } else {
            ClaudeSettings::Missing
        };
    };
    let Ok(root) = serde_json::from_slice::<serde_json::Value>(&bytes) else {
        return ClaudeSettings::Unreadable;
    };
    let keys = root
        .get("env")
        .and_then(serde_json::Value::as_object)
        .map(|env| env.keys().cloned().collect::<Vec<_>>())
        .unwrap_or_default();
    ClaudeSettings::Read {
        env: variable_names(keys),
    }
}

/// Read-only registry lookups: environment-variable *names* and the Windows
/// version. Values of environment variables are never read.
mod registry {
    #[derive(Clone, Copy)]
    pub enum Scope {
        User,
        System,
    }

    #[cfg(windows)]
    pub fn environment_names(scope: Scope) -> Vec<String> {
        use winreg::enums::{HKEY_CURRENT_USER, HKEY_LOCAL_MACHINE};
        use winreg::RegKey;
        let key = match scope {
            Scope::User => RegKey::predef(HKEY_CURRENT_USER).open_subkey("Environment"),
            Scope::System => RegKey::predef(HKEY_LOCAL_MACHINE)
                .open_subkey("SYSTEM\\CurrentControlSet\\Control\\Session Manager\\Environment"),
        };
        key.map(|key| key.enum_values().flatten().map(|(name, _)| name).collect())
            .unwrap_or_default()
    }

    #[cfg(not(windows))]
    pub fn environment_names(_scope: Scope) -> Vec<String> {
        Vec::new()
    }

    /// `(CurrentBuild, DisplayVersion)`.
    #[cfg(windows)]
    pub fn windows_version() -> (Option<u32>, Option<String>) {
        use winreg::enums::HKEY_LOCAL_MACHINE;
        use winreg::RegKey;
        let Ok(key) = RegKey::predef(HKEY_LOCAL_MACHINE)
            .open_subkey("SOFTWARE\\Microsoft\\Windows NT\\CurrentVersion")
        else {
            return (None, None);
        };
        let build = key
            .get_value::<String, _>("CurrentBuild")
            .ok()
            .and_then(|value| value.trim().parse().ok());
        (build, key.get_value::<String, _>("DisplayVersion").ok())
    }

    #[cfg(not(windows))]
    pub fn windows_version() -> (Option<u32>, Option<String>) {
        (None, None)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::services::sync_history::{SyncOutcome, SyncTrigger};

    /// Synthetic values that must never reach the report.
    const SECRETS: [&str; 12] = [
        "张三",
        "张 三",
        "My Projects",
        "-Users-zhangsan-Coding-secret-project",
        "vbu_test_0123456789abcdef",
        "sk-ant-api03-FAKEFAKEFAKE",
        "someone@example.com",
        "eyJhbGciOiJIUzI1NiJ9",
        "user:p%40ss",
        "10.0.0.5",
        "ZhangSan-PC",
        "secret-project",
    ];

    fn assert_clean(json: &str) {
        for secret in SECRETS {
            assert!(!json.contains(secret), "{secret} leaked into {json}");
        }
    }

    #[test]
    fn variable_names_keep_ordinary_names_and_only_count_the_rest() {
        let names = variable_names(
            [
                "ANTHROPIC_BASE_URL",
                "anthropic_auth_token",
                "CLAUDE_张三",
                "CLAUDE-sk-ant-api03-FAKEFAKEFAKE",
                "someone@example.com",
                "-Users-zhangsan-Coding-secret-project",
                "ANTHROPIC_BASE_URL",
            ]
            .map(String::from),
        );
        assert_eq!(names.names, ["ANTHROPIC_AUTH_TOKEN", "ANTHROPIC_BASE_URL"]);
        assert_eq!(names.other, 4);
        assert_clean(&serde_json::to_string(&names).unwrap());

        let many = variable_names((0..25).map(|i| format!("CLAUDE_{i:02}")));
        assert_eq!(many.names.len(), 20);
        assert_eq!(many.other, 5);
    }

    #[test]
    fn claude_settings_report_env_key_names_never_values() {
        let dir = tempfile::tempdir().unwrap();
        let file = dir.path().join("张 三").join("settings.json");
        assert_eq!(claude_settings(&file), ClaudeSettings::Missing);
        std::fs::create_dir_all(file.parent().unwrap()).unwrap();
        std::fs::write(
            &file,
            serde_json::json!({
                "env": {
                    "ANTHROPIC_AUTH_TOKEN": "sk-ant-api03-FAKEFAKEFAKE",
                    "HTTPS_PROXY": "http://user:p%40ss@10.0.0.5:8080",
                    "VIBE_KEY": "vbu_test_0123456789abcdef",
                    "-Users-zhangsan-Coding-secret-project": "1",
                    "someone@example.com": "eyJhbGciOiJIUzI1NiJ9.e30.sig"
                },
                "model": "my secret-project model"
            })
            .to_string(),
        )
        .unwrap();
        let settings = claude_settings(&file);
        assert_eq!(
            settings,
            ClaudeSettings::Read {
                env: VariableNames {
                    names: vec![
                        "ANTHROPIC_AUTH_TOKEN".into(),
                        "HTTPS_PROXY".into(),
                        "VIBE_KEY".into()
                    ],
                    other: 2,
                }
            }
        );
        assert_clean(&serde_json::to_string(&settings).unwrap());
        std::fs::write(&file, b"{broken").unwrap();
        assert_eq!(claude_settings(&file), ClaudeSettings::Unreadable);
    }

    fn manual(server: &str) -> ProxySettings {
        ProxySettings {
            proxy_enable: true,
            proxy_server: Some(server.into()),
            ..ProxySettings::default()
        }
    }

    #[test]
    fn proxy_is_classified_without_its_address() {
        let mut report = contract_sample();
        for (server, proxy, passed) in [
            ("socks=127.0.0.1:7891", "SOCKS，本机地址", "有"),
            ("socks5://[::1]:7891", "SOCKS，本机地址", "有"),
            ("socks=user:p%40ss@10.0.0.5:7891", "SOCKS，外部地址", "有"),
            ("socks=127.0.0.1：7891", "已开启，格式无法识别", "无"),
            ("http://127.0.0.1:7890", "本机地址", "有"),
            ("http://localhost:7890", "本机地址", "有"),
            ("http://[::1]:7890", "本机地址", "有"),
            ("http://user:p%40ss@10.0.0.5:8080", "外部地址", "有"),
            ("http=10.0.0.5:8080;socks=127.0.0.1:7891", "外部地址", "有"),
            ("https=bad:port;socks=localhost", "SOCKS，本机地址", "有"),
            ("http=;https=;socks=", "无", "无"),
        ] {
            report.network = network_info(&manual(server), &[], &[], |_| None);
            let expected = format!("系统代理 {proxy} · PAC 无 · 系统代理交给同步 {passed}");
            let summary = text(&report);
            assert!(summary.lines().any(|line| line == expected), "{server}");
            let json = serde_json::to_string(&report.network).unwrap();
            assert_clean(&json);
            assert!(!json.contains("127.0.0.1") && !json.contains("7891"));
        }
    }

    #[test]
    fn disabled_manual_proxy_and_pac_are_reported_separately() {
        let mut settings = manual("socks=127.0.0.1:7891");
        settings.proxy_enable = false;
        settings.auto_config_url = Some("https://10.0.0.5/proxy.pac".into());
        let network = network_info(&settings, &[], &[], |_| None);
        assert_eq!(network.system_proxy, ProxyKind::None);
        assert!(!network.system_proxy_passed_to_sync);
        assert!(network.auto_config_script);
        assert_clean(&serde_json::to_string(&network).unwrap());
    }

    #[test]
    fn app_proxy_overrides_the_system_proxy_for_sync() {
        let settings = manual("socks=127.0.0.1:7891");
        for key in ["HTTPS_PROXY", "http_proxy", "ALL_PROXY"] {
            let network = network_info(&settings, &[], &[], |name| {
                (name == key).then(|| "http://user:p%40ss@10.0.0.5:8080".into())
            });
            assert_eq!(network.system_proxy, ProxyKind::SocksLoopback);
            assert!(!network.system_proxy_passed_to_sync);
            assert_clean(&serde_json::to_string(&network).unwrap());
        }
    }

    #[test]
    fn proxy_variables_distinguish_user_system_and_app() {
        let variables = proxy_variables(
            &["https_proxy".into(), "Path".into()],
            &["ALL_PROXY".into()],
            |name| name == "http_proxy",
        );
        assert_eq!(
            variables,
            vec![
                ProxyVariable {
                    name: "HTTPS_PROXY",
                    user: true,
                    system: false,
                    app: false
                },
                ProxyVariable {
                    name: "HTTP_PROXY",
                    user: false,
                    system: false,
                    app: true
                },
                ProxyVariable {
                    name: "ALL_PROXY",
                    user: false,
                    system: true,
                    app: false
                },
            ]
        );
    }

    #[test]
    fn device_tag_is_four_hex_characters_and_stable() {
        let tag = device_tag("ZhangSan-PC");
        assert_eq!(tag.len(), 4);
        assert!(tag.bytes().all(|b| b.is_ascii_hexdigit()));
        assert_eq!(tag, device_tag(" zhangsan-pc "));
        assert_ne!(tag, device_tag("Other-PC"));
        assert_clean(&tag);
    }

    #[test]
    fn versions_and_tokens_accept_only_their_plain_shape() {
        assert_eq!(plain_version("0.7.5").as_deref(), Some("0.7.5"));
        assert_eq!(plain_version("v22.23.1").as_deref(), Some("22.23.1"));
        assert_eq!(plain_version("-Users-zhangsan-Coding-secret-project"), None);
        assert_eq!(plain_version("0.14.9-beta"), None);
        assert_eq!(short_token("23H2").as_deref(), Some("23H2"));
        assert_eq!(short_token("张三的电脑"), None);
        assert_eq!(windows_release(22631), 11);
        assert_eq!(windows_release(19045), 10);

        let dir = tempfile::tempdir().unwrap();
        for (name, complete) in [
            ("0.14.9", true),
            ("0.14.10", true),
            ("0.15.0", false),
            ("-Users-zhangsan-Coding-secret-project", true),
            (".staging-1", true),
        ] {
            let version = dir.path().join(name);
            std::fs::create_dir_all(&version).unwrap();
            if complete {
                std::fs::write(version.join("complete"), name).unwrap();
            }
        }
        assert_eq!(cached_cli_version(dir.path()).as_deref(), Some("0.14.10"));
    }

    #[test]
    fn quota_cards_copy_codes_but_never_an_error_message() {
        let mut snapshot = ProviderRateLimit::empty(
            RateLimitProvider::KimiCode,
            RateLimitStatus::Error {
                message: "Bearer eyJhbGciOiJIUzI1NiJ9 someone@example.com".into(),
            },
        );
        snapshot.live_failure = Some(RateLimitLiveFailure::CliFailed);
        let card = quota_card(RateLimitProvider::KimiCode, Some(&snapshot));
        assert_eq!(card.status, "error");
        let json = serde_json::to_string(&card).unwrap();
        assert_clean(&json);
        assert!(json.contains("cliFailed"));
        assert_eq!(quota_card(RateLimitProvider::Grok, None).status, "notRead");
    }

    #[test]
    fn a_report_built_from_hostile_inputs_serializes_clean() {
        let report = DiagnosticsReport {
            schema_version: SCHEMA_VERSION,
            generated_at: 1,
            app: AppInfo {
                version: plain_version("0.7.5").unwrap(),
                build: BuildKind::Release,
            },
            system: SystemInfo {
                windows_release: Some(11),
                display_version: short_token("张三的电脑"),
                build: Some(22631),
                architecture: "x86_64",
            },
            runtime: Some(RuntimeInfo {
                kind: RuntimeName::BundledNode,
                version: plain_version("v22.23.1"),
            }),
            cli: CliInfo {
                launcher_present: true,
                cached_version: plain_version("-Users-zhangsan-Coding-secret-project"),
            },
            account: AccountInfo {
                key_configured: true,
                last_sync_key: KeyVerdict::Accepted,
            },
            device_tag: Some(device_tag("ZhangSan-PC")),
            network: network_info(
                &manual("http://user:p%40ss@10.0.0.5:8080"),
                &["HTTPS_PROXY".into()],
                &[],
                |_| None,
            ),
            scheduler: SchedulerInfo {
                running: true,
                syncing: false,
                last_success_at: Some(1),
            },
            syncs: vec![SyncRecord {
                started_at: 1,
                trigger: SyncTrigger::Manual,
                outcome: SyncOutcome::TimedOut,
                duration_ms: 120_000,
                reason: None,
                cli_fallback: None,
            }],
            quotas: vec![],
            claude: ClaudeInfo {
                selected: true,
                last_probe: None,
                candidates: vec![],
                path_matches: vec!["claude.cmd".into()],
                user_variables: variable_names(
                    ["CLAUDE_张三", "ANTHROPIC_API_KEY"].map(String::from),
                ),
                settings: ClaudeSettings::Missing,
                config_dir_set: false,
            },
            doctor: Some(CliDoctor::Failed { exit_code: 1 }),
        };
        assert_clean(&serde_json::to_string(&report).unwrap());
    }

    /// One report touching every serialized field shape.
    fn contract_sample() -> DiagnosticsReport {
        use crate::services::claude_usage::{
            AnswerFields, CandidateNow, DesktopStep, ProbeAttempt, ProbeRecord, ProcessExit,
        };
        use crate::services::sync_history::{LauncherStage, SyncReason};
        use vibe_core::claude_code::{LaunchOrigin, LaunchVia, PathExtension};
        const AT: u64 = 1_794_205_920_000; // 2026-11-09 06:32 UTC
        let minute = 60_000;
        let sync = |ago: u64, trigger, outcome, duration_ms, reason| SyncRecord {
            started_at: AT - ago * minute,
            trigger,
            outcome,
            duration_ms,
            reason,
            cli_fallback: None,
        };
        let card = |provider, status, source, live_failure, empty_reason, meter_count| QuotaCard {
            provider,
            status,
            source,
            live_failure,
            empty_reason,
            meter_count,
            data_as_of: Some((AT / 1000) as f64 - 1800.0),
        };
        let npm = LaunchOrigin::Path {
            position: 3,
            extension: PathExtension::Cmd,
        };
        DiagnosticsReport {
            schema_version: SCHEMA_VERSION,
            generated_at: AT,
            app: AppInfo {
                version: "0.7.5".into(),
                build: BuildKind::Release,
            },
            system: SystemInfo {
                windows_release: Some(11),
                display_version: Some("23H2".into()),
                build: Some(22631),
                architecture: "x86_64",
            },
            runtime: Some(RuntimeInfo {
                kind: RuntimeName::BundledNode,
                version: Some("22.23.1".into()),
            }),
            cli: CliInfo {
                launcher_present: true,
                cached_version: Some("0.14.9".into()),
            },
            account: AccountInfo {
                key_configured: true,
                last_sync_key: KeyVerdict::Undetermined,
            },
            device_tag: Some("7c2e".into()),
            network: network_info(
                &ProxySettings {
                    auto_config_url: Some("https://example.invalid/proxy.pac".into()),
                    ..manual("socks=127.0.0.1:7891")
                },
                &["HTTPS_PROXY".into()],
                &["ALL_PROXY".into()],
                |_| None,
            ),
            scheduler: SchedulerInfo {
                running: true,
                syncing: false,
                last_success_at: Some(AT - 50 * minute),
            },
            syncs: vec![
                SyncRecord {
                    cli_fallback: Some(LauncherStage::Network),
                    ..sync(5, SyncTrigger::Scheduled, SyncOutcome::Success, 14_000, None)
                },
                sync(
                    10,
                    SyncTrigger::Scheduled,
                    SyncOutcome::CliStartupFailed,
                    21_000,
                    Some(SyncReason::Launcher {
                        stage: LauncherStage::Network,
                    }),
                ),
                sync(
                    20,
                    SyncTrigger::Manual,
                    SyncOutcome::TimedOut,
                    120_000,
                    None,
                ),
                sync(
                    30,
                    SyncTrigger::Scheduled,
                    SyncOutcome::Failed,
                    3_000,
                    Some(SyncReason::CliExit { exit_code: 3 }),
                ),
                sync(
                    40,
                    SyncTrigger::Scheduled,
                    SyncOutcome::Failed,
                    2_000,
                    Some(SyncReason::ServerStatus { status: 502 }),
                ),
                sync(
                    45,
                    SyncTrigger::Manual,
                    SyncOutcome::Failed,
                    1_500,
                    Some(SyncReason::KeyRejected),
                ),
                sync(
                    50,
                    SyncTrigger::Scheduled,
                    SyncOutcome::Success,
                    18_000,
                    None,
                ),
            ],
            quotas: vec![
                card(
                    RateLimitProvider::ClaudeCode,
                    "ok",
                    Some(RateLimitSource::Cache),
                    Some(RateLimitLiveFailure::ClaudeTimedOut),
                    None,
                    1,
                ),
                card(
                    RateLimitProvider::Codex,
                    "noData",
                    Some(RateLimitSource::Live),
                    Some(RateLimitLiveFailure::EndpointHttpStatus { status: Some(502) }),
                    None,
                    0,
                ),
                card(
                    RateLimitProvider::OpenCodeGo,
                    "noData",
                    None,
                    None,
                    Some(RateLimitEmptyReason::NotEntitled),
                    0,
                ),
            ],
            claude: ClaudeInfo {
                selected: true,
                last_probe: Some(ProbeRecord {
                    at: AT - minute,
                    desktop: DesktopStep::NoRecord,
                    candidates_found: 2,
                    attempts: vec![
                        ProbeAttempt {
                            origin: LaunchOrigin::LocalBin,
                            via: LaunchVia::Direct,
                            initialize_ms: Some(900),
                            get_usage_ms: None,
                            failure: Some(RateLimitLiveFailure::ClaudeTimedOut),
                            exit: ProcessExit::EndedByApp,
                            answer: None,
                        },
                        ProbeAttempt {
                            origin: npm,
                            via: LaunchVia::ShimBinary,
                            initialize_ms: Some(1_200),
                            get_usage_ms: Some(2_300),
                            failure: Some(RateLimitLiveFailure::ClaudeNoWindows),
                            exit: ProcessExit::Exited { code: Some(1) },
                            answer: Some(AnswerFields {
                                rate_limits_available: Some(true),
                                five_hour: false,
                                seven_day: false,
                                plan: true,
                                error: true,
                            }),
                        },
                    ],
                }),
                candidates: vec![
                    CandidateNow {
                        origin: LaunchOrigin::LocalBin,
                        via: LaunchVia::Direct,
                        version: Some("2.1.282".into()),
                    },
                    CandidateNow {
                        origin: npm,
                        via: LaunchVia::ShimBinary,
                        version: Some("2.1.319".into()),
                    },
                ],
                path_matches: vec!["claude.exe".into(), "claude".into(), "claude.cmd".into()],
                user_variables: variable_names(["ANTHROPIC_BASE_URL".to_string()]),
                settings: ClaudeSettings::Read {
                    env: variable_names(["CLAUDE_CODE_USE_BEDROCK".to_string()]),
                },
                config_dir_set: true,
            },
            doctor: Some(CliDoctor::Ok {
                report: cli_doctor::sample_report(),
            }),
        }
    }

    /// The fixture pins the serialized report fields and their shapes.
    /// Regenerate it with `VIBE_UPDATE_FIXTURES=1 cargo test -p vibe-backend`.
    #[test]
    fn contract_fixture_matches_what_rust_serializes() {
        let path = std::path::Path::new(env!("CARGO_MANIFEST_DIR"))
            .join("../../tests/fixtures/diagnostics-report.json");
        let actual = serde_json::to_value(contract_sample()).unwrap();
        if std::env::var_os("VIBE_UPDATE_FIXTURES").is_some() {
            let mut text = serde_json::to_string_pretty(&actual).unwrap();
            text.push('\n');
            std::fs::write(&path, text).unwrap();
        }
        let stored: serde_json::Value =
            serde_json::from_str(&std::fs::read_to_string(&path).unwrap()).unwrap();
        assert_eq!(
            stored, actual,
            "tests/fixtures/diagnostics-report.json is out of date; regenerate it with VIBE_UPDATE_FIXTURES=1"
        );
    }

    #[test]
    fn native_diagnostics_scrub_the_finished_text_before_preview_or_copy() {
        let mut sample = contract_sample();
        sample.app.version = "https://private.invalid/path".into();
        let report = text(&sample);
        assert!(report.contains("原生版") && report.contains("CLI 诊断"));
        assert!(!report.contains("private.invalid"));
        let report = scrub(r"C:\Users\fixture · alice@example.invalid · Bearer abc123 · sk-private · vbu_private · /home/alice · CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC");
        assert!(!report.contains("fixture") && !report.contains("alice"));
        assert!(!report.contains("abc123") && !report.contains("private"));
        assert!(report.contains("CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC"));
        // One line per shape, each with nothing private left after its label.
        for line in [
            r"home C:\Users\张 三\My Projects\-Users-zhangsan-Coding-secret-project\a.jsonl",
            r"unc \\server\share\张三",
            "mac /Users/zhangsan/Coding/secret-project",
            "dir -Users-zhangsan-Coding-secret-project",
            "key vbu_test_0123456789abcdef",
            "anthropic sk-ant-api03-FAKEFAKEFAKE",
            "auth Bearer abc.def",
            "mail someone@example.com",
            "jwt eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxIn0.c2ln",
            "proxy http://user:p%40ss@10.0.0.5:8080",
            "blob QUJDREVGR0hJSktMTU5PUFFSU1RVVldYWVphYmNkZWZnaGlqa2xtbm9wcXJzdHV2d3h5eg==",
        ] {
            let label = line.split_once(' ').unwrap().0;
            assert_eq!(scrub(line), format!("{label} ***"));
        }
    }
}
