//! Claude quota reader using Claude Code's inert stdio control protocol.
//! It sends no prompt, exposes no tools, loads no MCP servers, and persists no
//! session. Claude's own on-disk cache and Claude Desktop's record are the
//! offline fallbacks.

use chrono::DateTime;
use serde_json::{json, Value};
use std::collections::HashMap;
use std::future::Future;
use std::path::{Path, PathBuf};
use std::process::Stdio;
use std::sync::OnceLock;
use std::time::Duration;
use tokio::io::{AsyncBufReadExt, AsyncRead, AsyncWrite, AsyncWriteExt, BufReader};
use serde::Serialize;
use std::sync::Mutex;
use std::time::Instant;
use vibe_core::claude_code::{ClaudeLaunch, LaunchOrigin, LaunchVia};
use vibe_core::quota_product::DiscoveryEnvironment;
use vibe_core::rate_limit::claude_desktop::{self, DesktopRecord};
use vibe_core::rate_limit::claude_models::{
    weekly_meters, AccountScope, OrganizationScope, SEVEN_DAY_MODELS,
};
use vibe_core::rate_limit::now_epoch;
use vibe_core::{
    ProviderRateLimit, RateLimitEmptyReason, RateLimitLiveFailure, RateLimitMeter,
    RateLimitProvider, RateLimitSource, RateLimitStatus, RateLimitWindow,
};

use crate::claude_relay::ClaudeRelay;
use crate::egress_check::Pause;
use crate::state::RateLimitCache;
use crate::system_proxy::Route;

const CANDIDATE_TIMEOUT: Duration = Duration::from_secs(8);
const FIVE_HOURS: f64 = 5.0 * 3600.0;
const SEVEN_DAYS: f64 = 7.0 * 86_400.0;

/// Mirrors macOS `ClaudeUsageProbe.processArguments`. `--print` is required:
/// Claude Code (2.1.246 and later) exits with "--input-format=stream-json
/// requires --print." before the control protocol starts, so without it every
/// probe fails (vibe-usage-windows#25, vibe-usage-app#35).
///
/// `run_probe` appends `--settings` with process-local, in-memory JSON
/// (`vibe_core::claude_nonessential::probe_settings`): the nonessential-traffic
/// master switch cleared — with it on, Claude Code blocks the usage read
/// itself — and every separate off switch on, so every feature with a switch
/// of its own stays off (what remains is listed on
/// `vibe_core::claude_nonessential`). Claude Code re-applies
/// `env` from the user's settings files after start; flag settings outrank
/// them. Never written to disk, and never `--bare` (it skips the login the
/// binary needs to fetch usage). Mirrors macOS `ClaudeUsageProbe.processArguments`.
const PROBE_ARGS: [&str; 13] = [
    "--print",
    "--safe-mode",
    "--no-session-persistence",
    "--strict-mcp-config",
    "--mcp-config",
    r#"{"mcpServers":{}}"#,
    "--tools",
    "",
    "--output-format",
    "stream-json",
    "--input-format",
    "stream-json",
    "--verbose",
];

/// `get_usage` control request. `skip_behaviors` stops Claude Code from first
/// scanning every local transcript of the last seven days for the `/usage`
/// "what's contributing" analysis; the card never reads it, and on heavy
/// accounts that scan can outlast `CANDIDATE_TIMEOUT`. The quota fields come
/// from the same code path either way. Approved by the maintainer on
/// 2026-11-06 under the architecture approval gate (vibe-usage-windows#25).
fn usage_request() -> Value {
    json!({
        "type": "control_request",
        "request_id": "vibe-usage",
        "request": {"subtype": "get_usage", "skip_behaviors": true}
    })
}

/// The app's bundled `node.exe`, used to run a JavaScript shim entry only when
/// neither the shim's directory nor PATH has a Node (see
/// `vibe_core::claude_code::discover_with_fallback_node`).
static BUNDLED_NODE: OnceLock<Option<PathBuf>> = OnceLock::new();

/// Called once at startup with `sync_engine::bundled_node`.
pub fn set_bundled_node(path: Option<PathBuf>) {
    let _ = BUNDLED_NODE.set(path);
}

/// Grace period for a child that already stopped answering to exit on its
/// own, so its exit code can be reported, before the tree is terminated.
const EXIT_GRACE: Duration = Duration::from_millis(500);
const MAX_CANDIDATES: usize = 3;
const VERSION_TIMEOUT: Duration = Duration::from_secs(5);
/// How long the answer "no plan limits with this login" stands while Claude
/// Desktop's record has numbers to show: until then only a manual refresh
/// starts Claude Code again. With Bedrock and the like each start may send a
/// tiny request on the user's cloud account.
const WITHOUT_PLAN_AGE: Duration = Duration::from_secs(30 * 60);
const WAIT_FILE: &str = "claude-wait-until.json";
/// The source named while Claude Code and Claude Desktop are known to be
/// signed in to different organizations.
const CLAUDE_CODE_ACCOUNT: &str = "Claude Code 登录的账号";

/// Only the deadline (Unix milliseconds) crosses restarts. Use a monotonic
/// clock in this process, even when the file cannot be written or removed.
pub(crate) struct PlanWait {
    path: PathBuf,
    until: Mutex<Option<tokio::time::Instant>>,
}

impl PlanWait {
    pub(crate) fn load(local_data: &Path, now_ms: u64) -> Self {
        use std::io::Read;

        let path = local_data.join(WAIT_FILE);
        let mut until = None;
        if let Ok(file) = std::fs::File::open(&path) {
            // A u64 has at most 20 digits. Read one extra to reject larger files.
            let remaining = std::io::read_to_string(file.take(21))
                .ok()
                .filter(|text| text.len() <= 20)
                .and_then(|text| serde_json::from_str::<u64>(&text).ok())
                .and_then(|end| end.checked_sub(now_ms))
                .map(Duration::from_millis);
            // A longer wait means the clock went backwards or the file is bad.
            if let Some(left) = remaining.filter(|d| !d.is_zero() && *d <= WITHOUT_PLAN_AGE) {
                until = Some(tokio::time::Instant::now() + left);
            } else {
                let _ = std::fs::remove_file(&path);
            }
        }
        Self { path, until: Mutex::new(until) }
    }

    fn active(&self) -> bool {
        let mut until = self.until.lock().unwrap();
        if until.is_some_and(|end| tokio::time::Instant::now() >= end) {
            *until = None;
            let _ = std::fs::remove_file(&self.path);
        }
        until.is_some()
    }

    fn start(&self, cards: &Mutex<RateLimitCache>) {
        // Serialize the pending check and write with clear(). Turning the card
        // off removes it from this round before clearing, even if reopened.
        let mut until = self.until.lock().unwrap();
        let pending = cards.lock().unwrap().refreshing_providers.contains(&RateLimitProvider::ClaudeCode);
        if !pending {
            return;
        }
        *until = Some(tokio::time::Instant::now() + WITHOUT_PLAN_AGE);
        let end = ((now_epoch() + WITHOUT_PLAN_AGE.as_secs_f64()) * 1000.0) as u64;
        let _ = vibe_core::config::atomic_write(&self.path, end.to_string().as_bytes());
    }

    pub(crate) fn clear(&self) {
        let mut until = self.until.lock().unwrap();
        if until.take().is_some() {
            let _ = std::fs::remove_file(&self.path);
        }
    }
}

/// What the most recent real read did, for the copyable diagnostics summary
/// (一键诊断 1b). Typed fields only: fixed origin templates instead of paths,
/// step timings, the process exit code and which answer fields were present.
/// Claude Code's own output (stderr, answer values) is never kept.
#[derive(Debug, Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct ProbeRecord {
    /// Epoch milliseconds.
    pub at: u64,
    pub desktop: DesktopStep,
    /// Candidates discovered before the per-refresh limit was applied.
    pub candidates_found: usize,
    pub attempts: Vec<ProbeAttempt>,
}

/// Claude Desktop's record at that read. Whether Claude Code was started is
/// what `attempts` says.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize)]
#[serde(tag = "kind", rename_all = "camelCase")]
pub enum DesktopStep {
    NoRecord,
    Found {
        /// Why the record cannot be used.
        #[serde(skip_serializing_if = "Option::is_none")]
        failure: Option<RateLimitLiveFailure>,
    },
}

#[derive(Debug, Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct ProbeAttempt {
    pub origin: LaunchOrigin,
    pub via: LaunchVia,
    /// From start until Claude Code answered `initialize`.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub initialize_ms: Option<u64>,
    /// From sending `get_usage` until the answer.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub get_usage_ms: Option<u64>,
    /// `None` when this candidate produced the card.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub failure: Option<RateLimitLiveFailure>,
    pub exit: ProcessExit,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub answer: Option<AnswerFields>,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize)]
#[serde(tag = "kind", rename_all = "camelCase")]
pub enum ProcessExit {
    NotStarted,
    /// Exited on its own; `code` is absent when Windows reported none.
    Exited {
        #[serde(skip_serializing_if = "Option::is_none")]
        code: Option<i32>,
    },
    /// Still running when the app ended it (timeout, or after the answer).
    EndedByApp,
}

/// Which fields the `get_usage` answer carried — presence only, no values.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct AnswerFields {
    #[serde(skip_serializing_if = "Option::is_none")]
    pub rate_limits_available: Option<bool>,
    pub five_hour: bool,
    pub seven_day: bool,
    pub plan: bool,
    pub error: bool,
}

impl AnswerFields {
    fn of(root: &Value) -> Self {
        let window = |key: &str| {
            root.get("rate_limits")
                .and_then(|limits| limits.get(key))
                .is_some_and(|value| !value.is_null())
        };
        Self {
            rate_limits_available: root.get("rate_limits_available").and_then(Value::as_bool),
            five_hour: window("five_hour"),
            seven_day: window("seven_day"),
            plan: root
                .get("subscription_type")
                .and_then(Value::as_str)
                .is_some_and(|value| !value.is_empty()),
            error: root.get("error").is_some_and(|value| !value.is_null()),
        }
    }
}

/// One discovered candidate at the moment diagnostics were copied.
#[derive(Debug, Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct CandidateNow {
    pub origin: LaunchOrigin,
    pub via: LaunchVia,
    /// `claude --version`, reduced to its version number.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub version: Option<String>,
}

static LAST_PROBE: Mutex<Option<ProbeRecord>> = Mutex::new(None);

fn remember(record: ProbeRecord) {
    *LAST_PROBE.lock().unwrap_or_else(|poisoned| poisoned.into_inner()) = Some(record);
}

pub fn last_probe() -> Option<ProbeRecord> {
    LAST_PROBE
        .lock()
        .unwrap_or_else(|poisoned| poisoned.into_inner())
        .clone()
}

fn discover_candidates(environment: &DiscoveryEnvironment) -> Vec<ClaudeLaunch> {
    let override_bin = std::env::var_os("VIBE_USAGE_CLAUDE_BIN")
        .filter(|value| !value.is_empty())
        .map(PathBuf::from);
    vibe_core::claude_code::discover_with_fallback_node(
        environment,
        override_bin,
        BUNDLED_NODE.get().and_then(Option::as_deref),
    )
}

/// What this computer has before anything is asked.
struct Here<'a> {
    desktop: Option<DesktopRecord>,
    wait: &'a PlanWait,
    /// The organization's policy forces Claude Code's nonessential traffic off.
    blocked: bool,
    candidates: Vec<ClaudeLaunch>,
}

/// A live Claude Code read, with Claude Desktop's record behind it, as on macOS
/// (`read`). The child's stderr and launch-error text are never kept.
///
/// When the organization's policy forces Claude Code's nonessential traffic
/// off (which also blocks its usage read), Claude Code is not started: Claude
/// Desktop's record still shows (reading it is offline), otherwise the
/// card names the policy (no older numbers, no retry).
/// Checked on every refresh, so a policy change takes effect on the next one.
/// A user's own switch does not stop the read: the probe keeps it off and
/// still reads the quota (`vibe_core::claude_nonessential`).
///
/// When the system, or an `ALL_PROXY` set alone, sends an Anthropic host
/// through SOCKS and Claude Code has no HTTP proxy to use, it would connect
/// direct with the user's login: a local relay takes it through that proxy
/// (`claude_relay`). Where the relay cannot help, Claude Code is not started:
/// the card is paused, without older live numbers, and the next refresh looks
/// again (`egress_check::ClaudeRoute::SocksUnusable`).
///
/// `cards` holds what the card shows now; `painted` publishes it after the
/// record was put there.
pub async fn fetch(
    egress: crate::egress_check::Settings,
    manual: bool,
    cards: &Mutex<RateLimitCache>,
    wait: &PlanWait,
    pending: impl Fn() -> bool,
    painted: impl Fn(),
) -> ProviderRateLimit {
    let environment = DiscoveryEnvironment::live();
    let here = Here {
        desktop: claude_desktop::read_record(&environment, now_epoch()),
        wait,
        blocked: nonessential_traffic_forced_by_policy(),
        candidates: discover_candidates(&environment),
    };
    let route = async {
        // Claude Code reads proxy variables, never Windows settings: hand it the
        // system proxy for Anthropic's hosts (HTTP only; it does not support
        // SOCKS). Resolved off the async threads (a PAC is evaluated by WinHTTP).
        let lookup = |name: &str| std::env::var(name).ok();
        let (routes, own) = tokio::task::spawn_blocking(move || {
            let routes = if crate::system_proxy::has_own_proxy(&lookup) {
                Vec::new()
            } else {
                crate::system_proxy::live_routes(&crate::system_proxy::host_urls(&crate::system_proxy::CLAUDE_HOSTS))
            };
            let (hklm, hkcu) = claude_policy_documents();
            let user = crate::egress_check::claude_settings_proxy_env();
            (routes, own_proxy_env(user, hklm.as_deref(), &claude_policy_files(), hkcu.as_deref()))
        })
        .await
        .unwrap_or_default();
        let way = way_out(routes, &lookup, own, ClaudeRelay::start).await;
        // Claude Code may reach Anthropic direct with that environment: confirm
        // the egress before it starts with the user's login (`egress_check`).
        let allowed = crate::egress_check::check_claude(egress, &way.effective, &way.routes).await;
        (way, allowed)
    };
    read(here, route, local_record, manual, cards, pending, painted).await
}

/// One read. `route` is only polled when Claude Code is about to be started:
/// it may evaluate a PAC and check the egress. `local` reads `~/.claude.json`.
async fn read(
    here: Here<'_>,
    route: impl Future<Output = (WayOut, Result<(), Pause>)>,
    local: impl FnOnce() -> LocalRecord + Send + 'static,
    manual: bool,
    cards: &Mutex<RateLimitCache>,
    pending: impl Fn() -> bool,
    painted: impl Fn(),
) -> ProviderRateLimit {
    let Here { desktop, wait, blocked, candidates } = here;
    let waiting = wait.active();
    let record = ProbeRecord {
        at: (now_epoch() * 1000.0) as u64,
        desktop: match &desktop {
            None => DesktopStep::NoRecord,
            Some(record) => DesktopStep::Found { failure: record.snapshot.live_failure },
        },
        candidates_found: candidates.len(),
        attempts: Vec::new(),
    };
    if blocked || candidates.is_empty() {
        return match desktop {
            // As it is, the reason it cannot be used included.
            Some(desktop) => {
                remember(record);
                desktop.snapshot
            }
            None if blocked => {
                log::debug!("Claude nonessential traffic forced off by policy; not starting Claude Code");
                nonessential_traffic_disabled_snapshot()
            }
            None => {
                remember(record);
                failed(RateLimitLiveFailure::ClaudeBinaryNotFound, local, None, cards).await
            }
        };
    }
    {
        let mut cache = cards.lock().unwrap();
        let shown = cache.snapshots.get(&RateLimitProvider::ClaudeCode).map(|(row, _)| row);
        if let Some(found) = usable(desktop.as_ref()).filter(|_| waiting && !manual) {
            // Keep a manual refresh's failure or pause only on the same
            // desktop sample. Never copy Claude Code's numbers.
            let mut card = found.clone();
            card.live_failure = shown
                .filter(|row| {
                    row.source == Some(RateLimitSource::DesktopRecord)
                        && row.data_as_of == found.data_as_of
                        && row.meters == found.meters
                })
                .and_then(|row| row.live_failure);
            return card;
        }
        // macOS `paintClaudeCache`: a card without numbers does not wait for
        // Claude Code when the record has some.
        let empty = shown.is_none_or(|row| row.status != RateLimitStatus::Ok);
        let wanted = cache.refreshing_providers.contains(&RateLimitProvider::ClaudeCode);
        if let Some(found) = usable(desktop.as_ref()).filter(|_| empty && wanted) {
            let generation = cache.generation();
            cache.store(found.clone(), generation);
            drop(cache);
            painted();
        }
    }
    let (way, allowed) = route.await;
    match allowed {
        Ok(()) => {}
        // A SOCKS proxy neither Claude Code nor the relay can follow: it lasts
        // until the user changes it, so numbers read live, and Claude Code's own
        // cache, would only grow older. Claude Desktop keeps its record up to
        // date itself. The card says why (as for any pause, without a retry; the
        // next refresh checks again).
        Err(pause @ (Pause::SocksUnusable | Pause::ProxyUnsupported)) => {
            remember(record);
            return after_live_failure(pause.live_failure(), LocalRecord::default(), desktop, None, now_epoch());
        }
        Err(pause) => {
            remember(record);
            return failed(pause.live_failure(), local, desktop, cards).await;
        }
    }
    let mut snapshot = match read_live(candidates, way, pending, record).await {
        Ok(snapshot) => snapshot,
        Err(failure) => return failed(failure, local, desktop, cards).await,
    };
    if snapshot.empty_reason == Some(RateLimitEmptyReason::SessionWithoutPlanLimits) {
        if let Some(found) = usable(desktop.as_ref()) {
            wait.start(cards);
            return found.clone();
        }
        return snapshot;
    }
    if snapshot.status == RateLimitStatus::Ok {
        wait.clear();
        if let Some(organization) = desktop.and_then(|desktop| desktop.organization) {
            let local = tokio::task::spawn_blocking(local).await.unwrap_or_default();
            name_account(&mut snapshot, &local, Some(organization));
        }
    }
    snapshot
}

/// The card after a live read gave no numbers (`after_live_failure`).
async fn failed(
    failure: RateLimitLiveFailure,
    local: impl FnOnce() -> LocalRecord + Send + 'static,
    desktop: Option<DesktopRecord>,
    cards: &Mutex<RateLimitCache>,
) -> ProviderRateLimit {
    log::debug!("Claude live quota unavailable: {failure:?}");
    let local = tokio::task::spawn_blocking(local).await.unwrap_or_default();
    let shown = cards
        .lock()
        .unwrap()
        .snapshots
        .get(&RateLimitProvider::ClaudeCode)
        .map(|(snapshot, _)| snapshot.clone());
    after_live_failure(failure, local, desktop, shown.as_ref(), now_epoch())
}

/// The record's numbers, when it has some.
fn usable(desktop: Option<&DesktopRecord>) -> Option<&ProviderRateLimit> {
    desktop
        .map(|desktop| &desktop.snapshot)
        .filter(|snapshot| snapshot.status == RateLimitStatus::Ok)
}

/// The proxy variables of Claude Code's own settings: the user's, with the
/// organization's managed ones (`managed_env`) on top. Those outrank whatever
/// the app hands to Claude Code, the relay included.
fn own_proxy_env(user: HashMap<String, String>, hklm: Option<&str>, files: &[PathBuf], hkcu: Option<&str>) -> HashMap<String, String> {
    let managed = ["HTTPS_PROXY", "HTTP_PROXY", "ALL_PROXY", "NO_PROXY"].into_iter().filter_map(|name| {
        let value = vibe_core::claude_nonessential::managed_env(hklm, files, hkcu, name)?;
        Some((name.to_string(), value.as_str()?.to_string()))
    });
    crate::egress_check::with_claude_settings(user, managed.collect())
}

/// How Claude Code is sent to Anthropic. The variables it is started with
/// (`proxy_env`) are the ones it is judged by (`effective`: the same, with its
/// own settings on top).
struct WayOut {
    proxy_env: Vec<(&'static str, String)>,
    effective: HashMap<String, String>,
    routes: Vec<(String, Route)>,
    /// Open until this is dropped: when the read ends, fails or is cancelled.
    relay: Option<ClaudeRelay>,
}

/// The system's proxy, or the app's own proxy variables, for Claude Code; a
/// SOCKS5 one through a relay of its own, started here (`start`). When the
/// relay cannot start or could not help, the read stays paused (`check_claude`).
async fn way_out(
    routes: Vec<(String, Route)>,
    lookup: &impl Fn(&str) -> Option<String>,
    own: HashMap<String, String>,
    start: impl AsyncFnOnce(Vec<(String, Route)>) -> std::io::Result<ClaudeRelay>,
) -> WayOut {
    use crate::egress_check::{claude_child, relay_routes, with_claude_settings};
    let proxy_env = crate::system_proxy::proxy_variables(&routes, lookup, false, false);
    let effective = with_claude_settings(claude_child(lookup, &proxy_env), own.clone());
    if let Some(carried) = relay_routes(&effective, &routes, lookup) {
        if let Ok(relay) = start(carried.clone()).await {
            let proxy_env = crate::system_proxy::relay_variables(relay.url(), &carried, lookup);
            let effective = with_claude_settings(claude_child(lookup, &proxy_env), own);
            return WayOut { proxy_env, effective, routes: carried, relay: Some(relay) };
        }
    }
    WayOut { proxy_env, effective, routes, relay: None }
}

/// Starts the candidates in turn until one answers. The error is the fixed
/// reason of the last one tried, as on macOS.
async fn read_live(
    candidates: Vec<ClaudeLaunch>,
    way: WayOut,
    pending: impl Fn() -> bool,
    mut record: ProbeRecord,
) -> Result<ProviderRateLimit, RateLimitLiveFailure> {
    let mut last_error = RateLimitLiveFailure::ClaudeNoResponse;
    for candidate in candidates.into_iter().take(MAX_CANDIDATES) {
        if !pending() {
            return Ok(ProviderRateLimit::empty(RateLimitProvider::ClaudeCode, RateLimitStatus::NoData));
        }
        let mut attempt = ProbeAttempt {
            origin: candidate.origin,
            via: candidate.via,
            initialize_ms: None,
            get_usage_ms: None,
            failure: None,
            exit: ProcessExit::NotStarted,
            answer: None,
        };
        let result = run_probe(&candidate, &mut attempt, &way.proxy_env).await;
        attempt.failure = result.as_ref().err().copied();
        record.attempts.push(attempt);
        match result {
            Ok(snapshot) => {
                remember(record);
                return Ok(snapshot);
            }
            Err(error) => {
                log::debug!(
                    "Claude quota probe {} failed: {error:?}",
                    candidate.program.display()
                );
                last_error = error;
            }
        }
    }
    remember(record);
    let unrouted = crate::egress_check::claude_fails_closed(&way.effective)
        || way.relay.as_ref().is_some_and(ClaudeRelay::proxy_down);
    Err(if unrouted { without_route(last_error) } else { last_error })
}

/// The reason of a read whose Claude Code had no route to Anthropic
/// (`egress_check::claude_fails_closed`, or a SOCKS proxy the relay could not
/// reach): it started but could not answer because of the system proxy. One
/// that did not start keeps its own reason.
fn without_route(failure: RateLimitLiveFailure) -> RateLimitLiveFailure {
    use RateLimitLiveFailure::{ClaudeNoResponse, ClaudeNoWindows, ClaudeTimedOut, ProxyUnresolved};
    match failure {
        ClaudeNoResponse | ClaudeNoWindows | ClaudeTimedOut => ProxyUnresolved,
        other => other,
    }
}

/// Whether the organization's managed settings force Claude Code's
/// nonessential traffic on, read the way Claude Code picks its managed source:
/// the HKLM `SOFTWARE\Policies\ClaudeCode` `Settings` value when it holds a
/// policy, else `C:\Program Files\ClaudeCode\managed-settings.json` merged
/// with its `managed-settings.d\*.json`, else the user-writable HKCU value.
/// Those outrank the probe's `--settings`. Only that one key is read here;
/// `own_proxy_env` reads the proxy variables the same way.
fn nonessential_traffic_forced_by_policy() -> bool {
    let (hklm, hkcu) = claude_policy_documents();
    vibe_core::claude_nonessential::is_forced_by_policy(hklm.as_deref(), &claude_policy_files(), hkcu.as_deref())
}

fn claude_policy_files() -> Vec<PathBuf> {
    vibe_core::claude_nonessential::managed_settings_files(Path::new(r"C:\Program Files\ClaudeCode"))
}

/// The managed-settings JSON Claude Code reads from the registry: HKLM, and
/// the user-writable HKCU fallback. Missing keys or values are `None`.
#[cfg(windows)]
fn claude_policy_documents() -> (Option<String>, Option<String>) {
    use winreg::enums::{HKEY_CURRENT_USER, HKEY_LOCAL_MACHINE};
    use winreg::RegKey;
    let read = |root| {
        RegKey::predef(root)
            .open_subkey(r"SOFTWARE\Policies\ClaudeCode")
            .ok()?
            .get_value::<String, _>("Settings")
            .ok()
    };
    (read(HKEY_LOCAL_MACHINE), read(HKEY_CURRENT_USER))
}

#[cfg(not(windows))]
fn claude_policy_documents() -> (Option<String>, Option<String>) {
    (None, None)
}

/// The card while the organization's policy forces nonessential traffic off:
/// an empty state that names the policy. No source, no failure, no numbers.
fn nonessential_traffic_disabled_snapshot() -> ProviderRateLimit {
    let mut snapshot =
        ProviderRateLimit::empty(RateLimitProvider::ClaudeCode, RateLimitStatus::NoData);
    snapshot.empty_reason = Some(RateLimitEmptyReason::NonessentialTrafficDisabled);
    snapshot.fetched_at = Some(now_epoch());
    snapshot
}

/// The candidates a read would try right now, each with its version. Runs
/// `--version` only when the user copies diagnostics, never during refresh.
pub async fn candidates_with_versions() -> Vec<CandidateNow> {
    let environment = DiscoveryEnvironment::live();
    let candidates: Vec<_> = discover_candidates(&environment)
        .into_iter()
        .take(MAX_CANDIDATES)
        .collect();
    let mut tasks = tokio::task::JoinSet::new();
    for (index, candidate) in candidates.iter().cloned().enumerate() {
        tasks.spawn(async move { (index, version_of(&candidate).await) });
    }
    let mut versions = vec![None; candidates.len()];
    while let Some(Ok((index, version))) = tasks.join_next().await {
        versions[index] = version;
    }
    candidates
        .into_iter()
        .zip(versions)
        .map(|(candidate, version)| CandidateNow {
            origin: candidate.origin,
            via: candidate.via,
            version,
        })
        .collect()
}

async fn version_of(candidate: &ClaudeLaunch) -> Option<String> {
    let mut command = tokio::process::Command::new(&candidate.program);
    if let Some(script) = &candidate.script {
        command.arg(script);
    }
    command
        .arg("--version")
        .stdin(Stdio::null())
        .stdout(Stdio::piped())
        .stderr(Stdio::null())
        .kill_on_drop(true);
    if let Some(home) = dirs::home_dir() {
        command.current_dir(home);
    }
    crate::process_utils::hide_tokio_command_window(&mut command);
    let output = tokio::time::timeout(VERSION_TIMEOUT, crate::process_lifecycle::output(&mut command))
        .await
        .ok()?
        .ok()?;
    parse_version(&String::from_utf8_lossy(&output.stdout))
}

/// `2.1.319 (Claude Code)` → `2.1.319`. Only digits and dots survive, so the
/// rest of the output can never reach the report.
fn parse_version(output: &str) -> Option<String> {
    output
        .split(|c: char| !(c.is_ascii_digit() || c == '.'))
        .map(|token| token.trim_matches('.'))
        .find(|token| {
            token.contains('.')
                && token.len() <= 20
                && token.split('.').all(|part| !part.is_empty())
        })
        .map(str::to_string)
}

/// What `~/.claude.json` offers beside a live read: Claude Code's cache entry
/// when it is usable, and who is signed in to Claude Code now (only as the
/// in-process scopes; no profile data is kept).
#[derive(Default)]
pub struct LocalRecord {
    pub cached: Option<ProviderRateLimit>,
    pub signed_in: Option<AccountScope>,
    pub organization: Option<OrganizationScope>,
}

fn local_record() -> LocalRecord {
    local_record_from(&claude_config_file(), now_epoch())
}

/// Says whose numbers Claude Code's are while Claude Desktop is known to use
/// another organization, and returns whether it is. The file's organization
/// only counts for numbers of the account the file names.
fn name_account(
    numbers: &mut ProviderRateLimit,
    local: &LocalRecord,
    desktop: Option<OrganizationScope>,
) -> bool {
    let known = numbers.claude_account.is_some() && numbers.claude_account == local.signed_in;
    let own = local.organization.filter(|_| known);
    let differ = matches!((own, desktop), (Some(own), Some(desktop)) if own != desktop);
    numbers.source_label = differ.then(|| CLAUDE_CODE_ACCOUNT.to_string());
    differ
}

/// What the card shows after the live read failed, annotated with why: the
/// newest of the numbers it already shows, Claude Code's own cache and Claude
/// Desktop's record; with none, the failure itself. A record known to be
/// another organization's only fills in for the other two. No program at all
/// is not something a retry fixes, so it stays an empty state; every other
/// failure is retryable, as on macOS. `shown` is the card's current snapshot
/// (None for a result that must not keep numbers).
pub fn after_live_failure(
    failure: RateLimitLiveFailure,
    local: LocalRecord,
    desktop: Option<DesktopRecord>,
    shown: Option<&ProviderRateLimit>,
    now: f64,
) -> ProviderRateLimit {
    // The record was just read again: what the card has from it is no newer.
    let shown = shown.filter(|shown| shown.source != Some(RateLimitSource::DesktopRecord));
    let mut own = own_numbers(&local, shown);
    let differ = own.as_mut().is_some_and(|own| {
        name_account(own, &local, desktop.as_ref().and_then(|desktop| desktop.organization))
    });
    let record = usable(desktop.as_ref())
        .filter(|record| own.as_ref().is_none_or(|own| !differ && is_newer(record, own)));
    if let Some(numbers) = record.or(own.as_ref()) {
        return keep_numbers(numbers, failure, now);
    }
    // Nothing to retry: no program, or a read paused on purpose.
    if failure == RateLimitLiveFailure::ClaudeBinaryNotFound || failure.is_pause() {
        return ProviderRateLimit::failed(
            RateLimitProvider::ClaudeCode,
            RateLimitStatus::NoData,
            None,
            failure,
        );
    }
    ProviderRateLimit::failed(
        RateLimitProvider::ClaudeCode,
        RateLimitStatus::RetryableError,
        Some(RateLimitSource::Live),
        failure,
    )
}

/// Claude Code's own numbers after a failed read: the card's, or its cache.
///
/// macOS `RateLimitCoordinator`: the disk cache replaces the card only when
/// it was produced later (`isNewerSnapshot`); otherwise the card keeps its
/// numbers, source and plan and takes the reason (`markLiveFailure`), so a
/// timeout cannot turn a reading from a minute ago into an older cached one.
/// As on macOS (vibe-usage-app#294): numbers known to be another account's
/// (Claude Code now signed in to someone else) are not kept.
fn own_numbers(local: &LocalRecord, shown: Option<&ProviderRateLimit>) -> Option<ProviderRateLimit> {
    let cached = local.cached.as_ref();
    shown
        .filter(|shown| {
            shown.status == RateLimitStatus::Ok
                && !matches!((shown.claude_account, local.signed_in), (Some(was), Some(is)) if was != is)
                && !cached.is_some_and(|cached| is_newer(cached, shown))
        })
        .or(cached)
        .cloned()
}

/// The numbers a card shows, kept with why the new read gave none.
pub(super) fn keep_numbers(shown: &ProviderRateLimit, failure: RateLimitLiveFailure, now: f64) -> ProviderRateLimit {
    let mut kept = shown.clone();
    kept.live_failure = Some(failure);
    lose_lengths_past_reset(&mut kept, now);
    kept
}

/// A kept reading is not parsed again: a window whose reset passed since loses
/// its length, the rule a fresh read applies (`parse_window`), so the classic
/// card does not draw a full time bar for it.
fn lose_lengths_past_reset(snapshot: &mut ProviderRateLimit, now: f64) {
    let past = |resets_at: Option<f64>| resets_at.is_some_and(|at| at <= now);
    for window in [&mut snapshot.five_hour, &mut snapshot.seven_day].into_iter().flatten() {
        if past(window.resets_at) {
            window.window_duration = None;
        }
    }
    let models = snapshot.model_scoped_meters.iter_mut().flatten();
    for meter in snapshot.meters.iter_mut().chain(models) {
        if past(meter.resets_at) {
            meter.window_duration = None;
        }
    }
}

/// macOS `isNewerSnapshot`: an ok reading produced strictly later, by its data
/// time or else its fetch time; one with a time beats one without.
fn is_newer(candidate: &ProviderRateLimit, current: &ProviderRateLimit) -> bool {
    if candidate.status != RateLimitStatus::Ok {
        return false;
    }
    match (
        candidate.data_as_of.or(candidate.fetched_at),
        current.data_as_of.or(current.fetched_at),
    ) {
        (Some(candidate), Some(current)) => candidate > current,
        (Some(_), None) => true,
        _ => false,
    }
}

/// The probe's command line and environment. An npm shim resolved to a
/// JavaScript entry runs as `node <entry> ...`, never through cmd.exe (see
/// `vibe_core::claude_code`). The environment drops the session markers Claude
/// Code exports into its own children (they would make the probe a nested
/// session) and applies `QUIET_ENVIRONMENT`: the nonessential-traffic master
/// switch removed, every separate off switch on (`--settings` carries the same
/// set past the user's settings files), then the proxy variables that make it
/// follow the system proxy (`system_proxy`).
fn probe_command(
    candidate: &ClaudeLaunch,
    proxy_env: &[(&'static str, String)],
) -> tokio::process::Command {
    let mut command = tokio::process::Command::new(&candidate.program);
    if let Some(script) = &candidate.script {
        command.arg(script);
    }
    command.args(PROBE_ARGS);
    command
        .arg("--settings")
        .arg(vibe_core::claude_nonessential::probe_settings());
    for (key, value) in vibe_core::claude_nonessential::QUIET_ENVIRONMENT {
        if value.is_empty() {
            command.env_remove(key);
        } else {
            command.env(key, value);
        }
    }
    command
        .stdin(Stdio::piped())
        .stdout(Stdio::piped())
        .stderr(Stdio::null())
        .kill_on_drop(true)
        .env_remove("CLAUDECODE")
        .env_remove("CLAUDE_CODE_ENTRYPOINT")
        .env_remove("CLAUDE_CODE_SESSION_ID")
        .env_remove("CLAUDE_CODE_CHILD_SESSION")
        .env_remove("CLAUDE_PID")
        .envs(proxy_env.iter().map(|(name, value)| (*name, value.as_str())));
    command
}

async fn run_probe(
    candidate: &ClaudeLaunch,
    attempt: &mut ProbeAttempt,
    proxy_env: &[(&'static str, String)],
) -> Result<ProviderRateLimit, RateLimitLiveFailure> {
    let mut command = probe_command(candidate, proxy_env);
    if let Some(home) = dirs::home_dir() {
        command.current_dir(home);
    }
    crate::process_utils::hide_tokio_command_window(&mut command);

    let (mut child, _process_guard) = crate::process_lifecycle::spawn(&mut command)
        .map_err(|_| RateLimitLiveFailure::ClaudeLaunchFailed)?;
    let stdin = child
        .stdin
        .take()
        .ok_or(RateLimitLiveFailure::ClaudeLaunchFailed)?;
    let stdout = child
        .stdout
        .take()
        .ok_or(RateLimitLiveFailure::ClaudeLaunchFailed)?;
    let mut steps = Steps::new();
    let result =
        tokio::time::timeout(CANDIDATE_TIMEOUT, exchange(stdin, stdout, &mut steps)).await;
    attempt.initialize_ms = steps.initialize.map(millis);
    attempt.get_usage_ms = steps.get_usage.map(millis);
    let payload = match result {
        Ok(Ok(payload)) => payload,
        Ok(Err(error)) => {
            attempt.exit = finish(&mut child, EXIT_GRACE).await;
            return Err(error);
        }
        Err(_) => {
            crate::process_utils::kill_child_tree(&mut child);
            attempt.exit = ProcessExit::EndedByApp;
            return Err(RateLimitLiveFailure::ClaudeTimedOut);
        }
    };
    attempt.answer = Some(AnswerFields::of(&payload));

    if let Some(mut snapshot) = snapshot_from_payload(
        &payload,
        now_epoch(),
        steps.initialize_subscription_type.as_deref(),
    ) {
        if snapshot.status == RateLimitStatus::Ok {
            snapshot.claude_account = steps.account;
        }
        // stdin was closed by `exchange`; give the child a short graceful-exit
        // window, then terminate the whole tree so no helper survives a refresh.
        attempt.exit = finish(&mut child, Duration::from_secs(1)).await;
        return Ok(snapshot);
    }
    attempt.exit = finish(&mut child, EXIT_GRACE).await;
    Err(RateLimitLiveFailure::ClaudeNoWindows)
}

/// Let the child exit on its own within `grace` (so its code is known), else
/// terminate the whole tree.
async fn finish(child: &mut tokio::process::Child, grace: Duration) -> ProcessExit {
    match tokio::time::timeout(grace, child.wait()).await {
        Ok(Ok(status)) => ProcessExit::Exited {
            code: status.code(),
        },
        _ => {
            crate::process_utils::kill_child_tree(child);
            ProcessExit::EndedByApp
        }
    }
}

fn millis(duration: Duration) -> u64 {
    duration.as_millis() as u64
}

/// State of one exchange. Step timings are filled while it runs, so they
/// survive the exchange being cut off by the candidate timeout.
struct Steps {
    started: Instant,
    usage_sent: Option<Instant>,
    initialize: Option<Duration>,
    get_usage: Option<Duration>,
    account: Option<AccountScope>,
    initialize_subscription_type: Option<String>,
}

impl Steps {
    fn new() -> Self {
        Self {
            started: Instant::now(),
            usage_sent: None,
            initialize: None,
            get_usage: None,
            account: None,
            initialize_subscription_type: None,
        }
    }
}

/// Every way the exchange can end without a payload is "no response": the
/// child stopped reading, closed stdout, or answered without success. Which
/// one exactly lives only in its stderr, which is never read.
async fn exchange(
    mut stdin: impl AsyncWrite + Unpin,
    stdout: impl AsyncRead + Unpin,
    steps: &mut Steps,
) -> Result<Value, RateLimitLiveFailure> {
    const NO_RESPONSE: RateLimitLiveFailure = RateLimitLiveFailure::ClaudeNoResponse;
    send(
        &mut stdin,
        &json!({"type":"control_request","request_id":"vibe-init","request":{"subtype":"initialize"}}),
    )
    .await
    .map_err(|_| NO_RESPONSE)?;
    let mut lines = BufReader::new(stdout).lines();
    let mut sent_usage = false;
    while let Some(line) = lines.next_line().await.map_err(|_| NO_RESPONSE)? {
        let Ok(object) = serde_json::from_str::<Value>(&line) else {
            continue;
        };
        if object.get("type").and_then(Value::as_str) != Some("control_response") {
            continue;
        }
        let Some(response) = object.get("response") else {
            continue;
        };
        match response.get("request_id").and_then(Value::as_str) {
            Some("vibe-init") if !sent_usage => {
                if response.get("subtype").and_then(Value::as_str) == Some("success") {
                    steps.account = AccountScope::new(
                        response.pointer("/response/account/email").and_then(Value::as_str),
                        response.pointer("/response/account/organization").and_then(Value::as_str),
                    );
                    steps.initialize_subscription_type = response
                        .pointer("/response/account/subscriptionType")
                        .and_then(Value::as_str)
                        .map(str::to_owned);
                }
                sent_usage = true;
                steps.initialize = Some(steps.started.elapsed());
                steps.usage_sent = Some(Instant::now());
                send(&mut stdin, &usage_request())
                    .await
                    .map_err(|_| NO_RESPONSE)?;
            }
            Some("vibe-usage") => {
                steps.get_usage = steps.usage_sent.map(|sent| sent.elapsed());
                stdin.shutdown().await.map_err(|_| NO_RESPONSE)?;
                if response.get("subtype").and_then(Value::as_str) != Some("success") {
                    return Err(NO_RESPONSE);
                }
                return response.get("response").cloned().ok_or(NO_RESPONSE);
            }
            _ => {}
        }
    }
    Err(NO_RESPONSE)
}

async fn send(stdin: &mut (impl AsyncWrite + Unpin), value: &Value) -> Result<(), String> {
    let mut data = serde_json::to_vec(value).map_err(|e| e.to_string())?;
    data.push(b'\n');
    stdin.write_all(&data).await.map_err(|e| e.to_string())
}

/// Claude's answer for one probe payload.
///
/// `rate_limits_available: false` is Claude saying this login method (API key,
/// Bedrock, Vertex) has no plan windows at all. That is definitive, so it must
/// not be collapsed into "no data here": the card explains the account instead
/// of looking like a missing install and offering a retry that cannot help.
fn snapshot_from_payload(
    root: &Value,
    now: f64,
    initialize_subscription_type: Option<&str>,
) -> Option<ProviderRateLimit> {
    if root
        .get("rate_limits_available")
        .and_then(Value::as_bool)
        == Some(false)
    {
        return Some(session_without_plan_limits());
    }
    parse_payload(root, now, initialize_subscription_type)
}

fn session_without_plan_limits() -> ProviderRateLimit {
    let mut snapshot =
        ProviderRateLimit::empty(RateLimitProvider::ClaudeCode, RateLimitStatus::NoData);
    snapshot.empty_reason = Some(RateLimitEmptyReason::SessionWithoutPlanLimits);
    snapshot.source = Some(RateLimitSource::Live);
    snapshot
}

fn parse_payload(
    root: &Value,
    now: f64,
    initialize_subscription_type: Option<&str>,
) -> Option<ProviderRateLimit> {
    let limits = root.get("rate_limits")?;
    let five_hour = parse_window(limits.get("five_hour"), FIVE_HOURS, now);
    let seven_day = parse_window(limits.get("seven_day"), SEVEN_DAYS, now);
    if five_hour.is_none() && seven_day.is_none() {
        return None;
    }
    // Claude Code can report Ultra as "max" in get_usage. Its initialize
    // reply gives the plan display name, independently of the quota windows.
    let plan_label = root
        .get("subscription_type")
        .and_then(Value::as_str)
        .filter(|s| !s.is_empty())
        .map(|plan| {
            if plan == "max"
                && initialize_subscription_type
                    .is_some_and(|name| name.trim().eq_ignore_ascii_case("Claude Ultra"))
            {
                "Ultra".to_owned()
            } else {
                capitalize(plan)
            }
        });
    Some(ProviderRateLimit {
        provider: RateLimitProvider::ClaudeCode,
        meters: extra_usage_meter(limits.get("extra_usage")).into_iter().collect(),
        model_scoped_meters: model_meters(limits, now),
        claude_account: None,
        five_hour,
        seven_day,
        plan_label,
        data_as_of: Some(now),
        fetched_at: Some(now),
        source_label: None,
        source: Some(RateLimitSource::Live),
        live_failure: None,
        five_hour_not_enforced: false,
        reset_credits_count: None,
        // A JSONL/cache snapshot cannot tell "used up" from "nothing here".
        empty_reason: None,
        sign_in: None,
        status: RateLimitStatus::Ok,
    })
}

fn parse_window(raw: Option<&Value>, duration: f64, now: f64) -> Option<RateLimitWindow> {
    let dict = raw?.as_object()?;
    let utilization = dict.get("utilization")?.as_f64()?;
    let resets_at = dict
        .get("resets_at")
        .and_then(Value::as_str)
        .and_then(parse_iso_epoch);
    Some(RateLimitWindow {
        utilization,
        resets_at,
        window_duration: resets_at.filter(|at| *at > now).map(|_| duration),
    })
}

/// The raw `limits` rows, then `seven_day_opus` / `seven_day_sonnet` under
/// their reserved ids (macOS `sevenDayOpus` / `sevenDaySonnet`, read with the
/// same window rule as 5h and 7d). They ride in the model list so the shared
/// snapshot type, and with it the frozen Tauri app, stays as it is.
fn model_meters(limits: &Value, now: f64) -> Option<Vec<RateLimitMeter>> {
    let mut meters = weekly_meters(limits.get("limits"), now);
    for (key, label) in SEVEN_DAY_MODELS {
        if let Some(found) = parse_window(limits.get(key), SEVEN_DAYS, now) {
            meters.get_or_insert_with(Vec::new).push(RateLimitMeter {
                id: key.into(),
                label: label.into(),
                utilization: found.utilization,
                resets_at: found.resets_at,
                window_duration: found.window_duration,
                breakdown: Vec::new(),
            });
        }
    }
    meters
}

/// Claude's pay-as-you-go spend (macOS `ExtraUsage`) as the 「额外」 row
/// Cursor's on-demand meter already draws: spend over the monthly limit, in
/// percent, the only figure either card shows. Switched off, without a limit,
/// or not reported, there is no row.
fn extra_usage_meter(raw: Option<&Value>) -> Option<RateLimitMeter> {
    let extra = raw?.as_object()?;
    if !extra.get("is_enabled")?.as_bool()? {
        return None;
    }
    // Minor units of the account currency. Same steps as macOS (each over 100
    // in `ClaudeUsageProbe.extraUsage`, then spend / limit * 100 in
    // `QuotaPanelDisplay`), so a reading on a rounding edge shows the same percent.
    let spend = extra.get("used_credits").and_then(Value::as_f64).unwrap_or(0.0) / 100.0;
    let limit = extra.get("monthly_limit").and_then(Value::as_f64).unwrap_or(0.0) / 100.0;
    if limit <= 0.0 {
        return None;
    }
    Some(RateLimitMeter {
        id: "on-demand".into(),
        label: "额外".into(),
        utilization: spend / limit * 100.0,
        resets_at: None,
        window_duration: None,
        breakdown: Vec::new(),
    })
}

fn claude_config_file() -> PathBuf {
    if let Some(custom) = std::env::var_os("CLAUDE_CONFIG_DIR").filter(|v| !v.is_empty()) {
        return PathBuf::from(custom).join(".claude.json");
    }
    dirs::home_dir()
        .unwrap_or_else(|| PathBuf::from("."))
        .join(".claude.json")
}

fn local_record_from(path: &Path, now: f64) -> LocalRecord {
    let root = std::fs::read(path)
        .ok()
        .and_then(|bytes| serde_json::from_slice::<Value>(&bytes).ok());
    LocalRecord {
        cached: root.as_ref().and_then(|root| cached_snapshot_in(root, now)),
        signed_in: root.as_ref().and_then(signed_in_account),
        organization: root.as_ref().and_then(|root| {
            OrganizationScope::new(root.pointer("/oauthAccount/organizationUuid")?.as_str())
        }),
    }
}

/// The account Claude Code is signed in to, from the same file its cache is in.
fn signed_in_account(root: &Value) -> Option<AccountScope> {
    AccountScope::new(
        root.pointer("/oauthAccount/emailAddress").and_then(Value::as_str),
        root.pointer("/oauthAccount/organizationName").and_then(Value::as_str),
    )
}

#[cfg(test)]
fn cached_snapshot_from(path: &Path, now: f64) -> Option<ProviderRateLimit> {
    local_record_from(path, now).cached
}

fn cached_snapshot_in(root: &Value, now: f64) -> Option<ProviderRateLimit> {
    let cached = root.get("cachedUsageUtilization")?;
    let fetched_at = cached.get("fetchedAtMs")?.as_f64()? / 1000.0;
    if !(0.0..=SEVEN_DAYS).contains(&(now - fetched_at)) {
        return None;
    }
    let cached_account = cached.get("accountUuid").and_then(Value::as_str);
    let active_account = root
        .pointer("/oauthAccount/accountUuid")
        .and_then(Value::as_str);
    if cached_account.is_some() && active_account.is_some() && cached_account != active_account {
        return None;
    }
    let limits = cached.get("utilization")?;
    // Same window rule as the live answer (macOS `ClaudeUsageCache.window`): a
    // window past its reset keeps its percentage without its length, so the card
    // reads 「已重置，等下次读取」 instead of losing the row or the whole cache.
    let five_hour = parse_window(limits.get("five_hour"), FIVE_HOURS, now);
    let seven_day = parse_window(limits.get("seven_day"), SEVEN_DAYS, now);
    if five_hour.is_none() && seven_day.is_none() {
        return None;
    }
    let claude_account = if cached_account.is_some_and(|id| !id.is_empty()) && cached_account == active_account {
        signed_in_account(root)
    } else {
        None
    };
    Some(ProviderRateLimit {
        provider: RateLimitProvider::ClaudeCode,
        meters: Vec::new(),
        model_scoped_meters: model_meters(limits, now),
        claude_account,
        five_hour,
        seven_day,
        plan_label: None,
        data_as_of: Some(fetched_at),
        fetched_at: Some(fetched_at),
        source_label: None,
        source: Some(RateLimitSource::Cache),
        live_failure: None,
        five_hour_not_enforced: false,
        reset_credits_count: None,
        // A JSONL/cache snapshot cannot tell "used up" from "nothing here".
        empty_reason: None,
        sign_in: None,
        status: RateLimitStatus::Ok,
    })
}

fn parse_iso_epoch(raw: &str) -> Option<f64> {
    DateTime::parse_from_rfc3339(raw)
        .ok()
        .map(|value| value.timestamp_millis() as f64 / 1000.0)
}

fn capitalize(raw: &str) -> String {
    let mut chars = raw.chars();
    chars
        .next()
        .map(|first| first.to_uppercase().collect::<String>() + chars.as_str())
        .unwrap_or_default()
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::claude_relay::fixtures::{closed_port, closes, Behavior, SocksServer};
    use serde_json::json;

    #[test]
    fn parses_live_payload_without_prompt_data() {
        let payload = json!({
            "subscription_type":"max",
            "rate_limits":{"five_hour":{"utilization":14,"resets_at":"2030-01-01T01:00:00Z"},"seven_day":{"utilization":10,"resets_at":"2030-01-05T00:00:00Z"}}
        });
        let result = parse_payload(&payload, 1_800_000_000.0, None).unwrap();
        assert_eq!(result.plan_label.as_deref(), Some("Max"));
        assert_eq!(result.five_hour.unwrap().utilization, 14.0);
    }

    #[test]
    fn not_applicable_login_reports_the_login_method_instead_of_missing_data() {
        let snapshot = snapshot_from_payload(
            &json!({"rate_limits_available": false}),
            1_800_000_000.0,
            None,
        )
        .unwrap();
        assert_eq!(snapshot.status, RateLimitStatus::NoData);
        assert_eq!(
            snapshot.empty_reason,
            Some(RateLimitEmptyReason::SessionWithoutPlanLimits)
        );

        // A plan-backed session keeps the ordinary live parsing path.
        let payload = json!({
            "rate_limits_available": true,
            "rate_limits":{"five_hour":{"utilization":14,"resets_at":"2030-01-01T01:00:00Z"}}
        });
        let snapshot = snapshot_from_payload(&payload, 1_800_000_000.0, None).unwrap();
        assert_eq!(snapshot.status, RateLimitStatus::Ok);
        assert_eq!(snapshot.empty_reason, None);
    }

    /// Without `--print` Claude Code rejects stream-json input and exits before
    /// `initialize`; the argument list must stay in step with macOS.
    #[test]
    fn probe_runs_in_print_mode_with_the_same_arguments_as_macos() {
        assert_eq!(
            PROBE_ARGS,
            [
                "--print",
                "--safe-mode",
                "--no-session-persistence",
                "--strict-mcp-config",
                "--mcp-config",
                r#"{"mcpServers":{}}"#,
                "--tools",
                "",
                "--output-format",
                "stream-json",
                "--input-format",
                "stream-json",
                "--verbose",
            ]
        );
        assert!(!PROBE_ARGS.contains(&"--bare"));
    }

    /// Network-privacy principle, rules 4 and 6: the user's nonessential-
    /// traffic switch would block the usage read itself, so the probe clears
    /// only that master switch for its own process and turns every separate
    /// off switch on — in the environment and, past the user's settings files,
    /// in `--settings`. Whatever the user turned off stays off.
    #[test]
    fn probe_keeps_the_users_traffic_off_except_the_usage_read() {
        use std::ffi::OsStr;
        use vibe_core::claude_nonessential::{probe_settings, QUIET_ENVIRONMENT, VARIABLE};
        let candidate = ClaudeLaunch {
            program: PathBuf::from(r"C:\claude.exe"),
            script: None,
            origin: vibe_core::claude_code::LaunchOrigin::Override,
            via: vibe_core::claude_code::LaunchVia::Direct,
        };
        let command = probe_command(&candidate, &[]);
        let std = command.as_std();
        let args: Vec<&OsStr> = std.get_args().collect();
        let settings = probe_settings();
        let index = args.iter().position(|a| *a == "--settings").unwrap();
        assert_eq!(args[index + 1], OsStr::new(&settings));
        assert_eq!(&args[..PROBE_ARGS.len()], PROBE_ARGS.map(OsStr::new).as_slice());

        let envs: std::collections::HashMap<&OsStr, Option<&OsStr>> = std.get_envs().collect();
        assert_eq!(envs.get(OsStr::new(VARIABLE)), Some(&None));
        for (key, value) in QUIET_ENVIRONMENT.iter().filter(|(_, v)| !v.is_empty()) {
            assert_eq!(envs.get(OsStr::new(key)), Some(&Some(OsStr::new(value))), "{key}");
        }
        for marker in [
            "CLAUDECODE",
            "CLAUDE_CODE_ENTRYPOINT",
            "CLAUDE_CODE_SESSION_ID",
            "CLAUDE_CODE_CHILD_SESSION",
            "CLAUDE_PID",
        ] {
            assert_eq!(envs.get(OsStr::new(marker)), Some(&None), "{marker}");
        }
    }

    /// While the policy forces the switch on, the card is an empty state naming
    /// it: no numbers, no source, no failure (so no retry and no stale reading).
    #[test]
    fn nonessential_traffic_card_names_the_setting() {
        let snapshot = nonessential_traffic_disabled_snapshot();
        assert_eq!(snapshot.provider, RateLimitProvider::ClaudeCode);
        assert_eq!(snapshot.status, RateLimitStatus::NoData);
        assert_eq!(
            snapshot.empty_reason,
            Some(RateLimitEmptyReason::NonessentialTrafficDisabled)
        );
        assert_eq!(snapshot.source, None);
        assert_eq!(snapshot.live_failure, None);
        assert!(snapshot.five_hour.is_none() && snapshot.seven_day.is_none());
        assert!(snapshot.meters.is_empty());
    }

    /// Without `skip_behaviors`, Claude Code scans seven days of transcripts
    /// before it answers; heavy accounts time out (vibe-usage-windows#25).
    #[test]
    fn usage_request_skips_the_transcript_scan() {
        let request = usage_request();
        assert_eq!(request["type"], "control_request");
        assert_eq!(request["request_id"], "vibe-usage");
        assert_eq!(
            request["request"],
            json!({"subtype": "get_usage", "skip_behaviors": true})
        );
        assert!(request["request"]["skip_behaviors"].is_boolean());
    }

    /// With `skip_behaviors` the reply carries `behaviors: null`; windows and
    /// plan are unaffected.
    #[test]
    fn reply_without_behaviors_keeps_windows_and_plan() {
        let payload = json!({
            "subscription_type": "max",
            "rate_limits_available": true,
            "behaviors": null,
            "rate_limits": {
                "five_hour": {"utilization": 3, "resets_at": "2030-01-01T01:00:00Z"},
                "seven_day": {"utilization": 42, "resets_at": "2030-01-05T00:00:00Z"}
            }
        });
        let snapshot = snapshot_from_payload(&payload, 1_800_000_000.0, None).unwrap();
        assert_eq!(snapshot.status, RateLimitStatus::Ok);
        assert_eq!(snapshot.plan_label.as_deref(), Some("Max"));
        assert_eq!(snapshot.five_hour.unwrap().utilization, 3.0);
        assert_eq!(snapshot.seven_day.unwrap().utilization, 42.0);
    }

    /// A weekly-only Max reply still carries ordinary subscription quotas.
    #[test]
    fn weekly_only_plan_parses_without_a_five_hour_window() {
        let payload = json!({
            "subscription_type": "max",
            "rate_limits_available": true,
            "rate_limits": {
                "five_hour": null,
                "seven_day": {"utilization": 47, "resets_at": "2030-01-05T00:00:00Z"}
            }
        });
        let snapshot = snapshot_from_payload(&payload, 1_800_000_000.0, None).unwrap();
        assert_eq!(snapshot.status, RateLimitStatus::Ok);
        assert_eq!(snapshot.empty_reason, None);
        assert!(snapshot.five_hour.is_none());
        assert_eq!(snapshot.seven_day.unwrap().utilization, 47.0);
        assert_eq!(snapshot.plan_label.as_deref(), Some("Max"));
    }

    #[tokio::test]
    async fn stdio_plan_badge_leaves_quota_rows_intact() {
        let now = 1_800_000_000.0;
        for (initialize_plan, usage_plan, has_five_hour, expected_label) in [
            (Some("Claude Ultra"), "max", true, "Ultra"),
            (Some("  cLaUdE uLtRa\t"), "max", false, "Ultra"),
            (Some("Claude Max"), "max", false, "Max"),
            (None, "max", true, "Max"),
            (Some("Claude Max"), "ultra", true, "Ultra"),
            (Some("Claude Ultra"), "pro", true, "Pro"),
            (Some("Claude Ultra Max"), "max", true, "Max"),
        ] {
            let account = match initialize_plan {
                Some(name) => json!({"subscriptionType": name}),
                None => json!({}),
            };
            let five_hour = if has_five_hour {
                json!({"utilization": 3, "resets_at": "2030-01-01T01:00:00Z"})
            } else {
                Value::Null
            };
            let payload = json!({
                "subscription_type": usage_plan,
                "rate_limits_available": true,
                "rate_limits": {
                    "five_hour": five_hour,
                    "seven_day": {"utilization": 47, "resets_at": "2030-01-05T00:00:00Z"},
                    "limits": [{
                        "group": "weekly",
                        "scope": {"model": {"display_name": "Fable"}},
                        "percent": 12
                    }]
                }
            });
            let (probe, fixture) = tokio::io::duplex(4096);
            let (stdout, stdin) = tokio::io::split(probe);
            let (requests, mut replies) = tokio::io::split(fixture);
            let fixture = async {
                let mut requests = BufReader::new(requests).lines();
                let init = requests.next_line().await.unwrap().unwrap();
                assert_eq!(
                    serde_json::from_str::<Value>(&init).unwrap(),
                    json!({
                        "type": "control_request",
                        "request_id": "vibe-init",
                        "request": {"subtype": "initialize"}
                    })
                );
                let initialized = json!({
                    "type": "control_response",
                    "response": {
                        "request_id": "vibe-init",
                        "subtype": "success",
                        "response": {"account": account}
                    }
                });
                send(&mut replies, &initialized).await.unwrap();
                let usage = requests.next_line().await.unwrap().unwrap();
                assert_eq!(
                    serde_json::from_str::<Value>(&usage).unwrap(),
                    usage_request()
                );
                let usage_reply = json!({
                    "type": "control_response",
                    "response": {"request_id": "vibe-usage", "subtype": "success", "response": payload}
                });
                send(&mut replies, &usage_reply).await.unwrap();
            };
            let mut steps = Steps::new();
            let (answer, ()) = tokio::time::timeout(CANDIDATE_TIMEOUT, async {
                tokio::join!(exchange(stdin, stdout, &mut steps), fixture)
            })
            .await
            .unwrap();

            let snapshot = snapshot_from_payload(
                &answer.unwrap(),
                now,
                steps.initialize_subscription_type.as_deref(),
            )
            .unwrap();
            let mut expected = snapshot_from_payload(&payload, now, None).unwrap();
            expected.plan_label = Some(expected_label.into());
            let mut cache = crate::state::RateLimitCache::default();
            cache.store(snapshot, cache.generation());
            assert_eq!(
                cache.snapshots[&RateLimitProvider::ClaudeCode].0,
                expected,
                "initialize: {initialize_plan:?}, get_usage: {usage_plan}, 5h: {has_five_hour}"
            );
        }
    }

    #[test]
    fn cache_without_a_five_hour_window_keeps_the_weekly_window() {
        let dir = tempfile::tempdir().unwrap();
        let file = dir.path().join(".claude.json");
        let now = 1_800_000_000.0;
        let value = json!({
            "oauthAccount": {"accountUuid": "same"},
            "cachedUsageUtilization": {
                "fetchedAtMs": (now - 60.0) * 1000.0,
                "accountUuid": "same",
                "utilization": {
                    "five_hour": null,
                    "seven_day": {"utilization": 47, "resets_at": "2030-01-05T00:00:00Z"}
                }
            }
        });
        std::fs::write(&file, value.to_string()).unwrap();
        let snapshot = cached_snapshot_from(&file, now).unwrap();
        assert!(snapshot.five_hour.is_none());
        assert_eq!(snapshot.seven_day.unwrap().utilization, 47.0);
    }

    #[test]
    fn live_and_offline_cache_read_the_same_raw_weekly_models() {
        let now = 1_800_000_000.0;
        let limits = json!({
            "seven_day": {"utilization": 47},
            "limits": [{"group":"weekly", "scope":{"model":{"display_name":"Fable"}}, "percent":12, "resets_at":now + 60.0}],
            "model_scoped": [{"display_name":"Fable", "utilization":99}]
        });
        let live = snapshot_from_payload(&json!({"rate_limits":limits}), now, None).unwrap();
        let dir = tempfile::tempdir().unwrap();
        let file = dir.path().join(".claude.json");
        let mut config = json!({
            "oauthAccount":{"accountUuid":"fixture", "emailAddress":"a@example.invalid", "organizationName":""},
            "cachedUsageUtilization":{"fetchedAtMs":now * 1000.0, "accountUuid":"fixture", "utilization":limits}
        });
        std::fs::write(&file, config.to_string()).unwrap();
        let cached = cached_snapshot_from(&file, now).unwrap();
        let paused = after_live_failure(RateLimitLiveFailure::ProxyNotDetected, cache_only(Some(cached)), None, now);
        assert_eq!(paused.meter_count(), 1);
        assert_eq!(paused.source, Some(RateLimitSource::Cache));
        assert_eq!(paused.model_scoped_meters, live.model_scoped_meters);
        let models = paused.model_scoped_meters.unwrap();
        assert_eq!(models.len(), 1);
        assert_eq!((models[0].label.as_str(), models[0].utilization), ("Fable", 12.0));
        assert_eq!(paused.claude_account, AccountScope::new(Some("a@example.invalid"), None));
        assert!(paused.five_hour.is_none());
        assert_eq!(paused.seven_day.unwrap().utilization, 47.0);

        let after_reset = cached_snapshot_from(&file, now + 60.0).unwrap();
        assert_eq!(after_reset.model_scoped_meters, Some(vec![]));
        assert_eq!(after_reset.seven_day.unwrap().utilization, 47.0);

        config["cachedUsageUtilization"].as_object_mut().unwrap().remove("accountUuid");
        std::fs::write(&file, config.to_string()).unwrap();
        assert_eq!(cached_snapshot_from(&file, now).unwrap().claude_account, None);
    }

    #[test]
    fn rejects_stale_or_cross_account_cache() {
        let dir = tempfile::tempdir().unwrap();
        let file = dir.path().join(".claude.json");
        let now = 1_800_000_000.0;
        let value = json!({
            "oauthAccount":{"accountUuid":"new"},
            "cachedUsageUtilization":{"fetchedAtMs":now * 1000.0,"accountUuid":"old","utilization":{"five_hour":{"utilization":14,"resets_at":"2030-01-01T01:00:00Z"}}}
        });
        std::fs::write(&file, value.to_string()).unwrap();
        assert!(cached_snapshot_from(&file, now).is_none());
    }

    #[test]
    fn live_failure_keeps_the_cache_and_says_why_live_failed() {
        let dir = tempfile::tempdir().unwrap();
        let file = dir.path().join(".claude.json");
        let now = 1_800_000_000.0;
        let value = json!({
            "cachedUsageUtilization": {
                "fetchedAtMs": (now - 60.0) * 1000.0,
                "utilization": {"seven_day": {"utilization": 47, "resets_at": "2030-01-05T00:00:00Z"}}
            }
        });
        std::fs::write(&file, value.to_string()).unwrap();
        let cached = cached_snapshot_from(&file, now).unwrap();
        assert_eq!(cached.source, Some(RateLimitSource::Cache));

        let shown = after_live_failure(RateLimitLiveFailure::ClaudeTimedOut, cache_only(Some(cached)), None, now);
        assert_eq!(shown.status, RateLimitStatus::Ok);
        assert_eq!(shown.source, Some(RateLimitSource::Cache));
        assert_eq!(shown.live_failure, Some(RateLimitLiveFailure::ClaudeTimedOut));
        assert_eq!(shown.seven_day.unwrap().utilization, 47.0);
    }

    #[test]
    fn live_failure_without_cache_is_retryable_except_for_a_missing_program() {
        for failure in [
            RateLimitLiveFailure::ClaudeLaunchFailed,
            RateLimitLiveFailure::ClaudeTimedOut,
            RateLimitLiveFailure::ClaudeNoResponse,
            RateLimitLiveFailure::ClaudeNoWindows,
        ] {
            let shown = after_live_failure(failure, LocalRecord::default(), None, 0.0);
            assert_eq!(shown.status, RateLimitStatus::RetryableError);
            assert_eq!(shown.source, Some(RateLimitSource::Live));
            assert_eq!(shown.live_failure, Some(failure));
        }
        let missing = after_live_failure(RateLimitLiveFailure::ClaudeBinaryNotFound, LocalRecord::default(), None, 0.0);
        assert_eq!(missing.status, RateLimitStatus::NoData);
        assert_eq!(missing.source, None);
        assert_eq!(
            missing.live_failure,
            Some(RateLimitLiveFailure::ClaudeBinaryNotFound)
        );
        // A read paused by the egress check is not retried: the card says why.
        for paused in [
            RateLimitLiveFailure::EgressRegionUnsupported { region: vibe_core::EgressRegion::CN },
            RateLimitLiveFailure::EgressUnconfirmed,
            RateLimitLiveFailure::ProxyNotDetected,
            RateLimitLiveFailure::ProxyUnsupported,
            RateLimitLiveFailure::ProxyUnresolved,
        ] {
            let shown = after_live_failure(paused, LocalRecord::default(), None, 0.0);
            assert_eq!(shown.status, RateLimitStatus::NoData);
            assert_eq!(shown.live_failure, Some(paused));
        }
    }

    #[test]
    fn without_a_route_only_an_unanswered_read_names_the_proxy() {
        use RateLimitLiveFailure::*;
        for unanswered in [ClaudeTimedOut, ClaudeNoResponse, ClaudeNoWindows] {
            assert_eq!(without_route(unanswered), ProxyUnresolved);
        }
        for own in [ClaudeLaunchFailed, ClaudeBinaryNotFound] {
            assert_eq!(without_route(own), own);
        }
    }

    #[test]
    fn live_answers_are_marked_live() {
        let payload = json!({
            "rate_limits":{"five_hour":{"utilization":14,"resets_at":"2030-01-01T01:00:00Z"}}
        });
        let snapshot = snapshot_from_payload(&payload, 1_800_000_000.0, None).unwrap();
        assert_eq!(snapshot.source, Some(RateLimitSource::Live));
        assert_eq!(snapshot.live_failure, None);
        let not_applicable = snapshot_from_payload(
            &json!({"rate_limits_available": false}),
            1_800_000_000.0,
            None,
        )
        .unwrap();
        assert_eq!(not_applicable.source, Some(RateLimitSource::Live));
        // Answered, but no usable window: the probe reports "no windows".
        assert!(snapshot_from_payload(&json!({"rate_limits": null}), 1_800_000_000.0, None).is_none());
    }

    /// The coordinator stores whole snapshots, so no annotation outlives the
    /// read that produced it: a failed live read marks the card with its
    /// reason, and the next live success clears it. Like macOS
    /// (`isNewerSnapshot`, `markLiveFailure`), the disk cache replaces the card
    /// only when it is newer than what the card shows; an older cache leaves
    /// the newer numbers, their source and plan in place.
    fn cache_only(cached: Option<ProviderRateLimit>) -> LocalRecord {
        LocalRecord { cached, ..Default::default() }
    }

    /// `after_live_failure` without a Claude Desktop record.
    fn after_live_failure(
        failure: RateLimitLiveFailure,
        local: LocalRecord,
        shown: Option<&ProviderRateLimit>,
        now: f64,
    ) -> ProviderRateLimit {
        super::after_live_failure(failure, local, None, shown, now)
    }

    #[test]
    fn coordinator_keeps_the_newer_reading_and_marks_why_live_failed() {
        let now = 1_800_000_000.0;
        let live = |five_hour: f64| {
            snapshot_from_payload(
                &json!({
                    "subscription_type": "pro",
                    "rate_limits": {"five_hour": {"utilization": five_hour, "resets_at": "2030-01-01T01:00:00Z"}}
                }),
                now,
                None,
            )
            .unwrap()
        };
        let dir = tempfile::tempdir().unwrap();
        let file = dir.path().join(".claude.json");
        let cache_written = |at: f64, seven_day: f64| {
            std::fs::write(
                &file,
                json!({"cachedUsageUtilization": {
                    "fetchedAtMs": at * 1000.0,
                    "utilization": {"seven_day": {"utilization": seven_day, "resets_at": "2030-01-05T00:00:00Z"}}
                }})
                .to_string(),
            )
            .unwrap();
            cached_snapshot_from(&file, now + 120.0)
        };
        let mut cache = crate::state::RateLimitCache::default();
        let generation = cache.generation();
        let shown = |cache: &crate::state::RateLimitCache| {
            cache.snapshots[&RateLimitProvider::ClaudeCode].0.clone()
        };
        let fail = |cache: &mut crate::state::RateLimitCache, failure, cached| {
            let current = shown(cache);
            cache.store(after_live_failure(failure, cache_only(cached), Some(&current), now + 120.0), generation);
        };

        cache.store(live(14.0), generation);
        let first = shown(&cache);
        assert_eq!(first.source, Some(RateLimitSource::Live));
        assert_eq!(first.live_failure, None);

        // A cache written ten minutes before the live read: the live 14 % stays.
        fail(&mut cache, RateLimitLiveFailure::ClaudeTimedOut, cache_written(now - 600.0, 47.0));
        let kept = shown(&cache);
        assert_eq!(kept.source, Some(RateLimitSource::Live));
        assert_eq!(kept.live_failure, Some(RateLimitLiveFailure::ClaudeTimedOut));
        assert_eq!(kept.five_hour.unwrap().utilization, 14.0);
        assert!(kept.seven_day.is_none(), "the older cached 7d must not appear");
        assert_eq!(kept.plan_label.as_deref(), Some("Pro"));

        // No cache at all: still the live numbers, now with this reason.
        fail(&mut cache, RateLimitLiveFailure::ClaudeNoResponse, None);
        let again = shown(&cache);
        assert_eq!(again.live_failure, Some(RateLimitLiveFailure::ClaudeNoResponse));
        assert_eq!(again.five_hour.unwrap().utilization, 14.0);

        // Claude Code fetched after our read: the newer cache replaces it whole.
        fail(&mut cache, RateLimitLiveFailure::ClaudeTimedOut, cache_written(now + 60.0, 47.0));
        let newer = shown(&cache);
        assert_eq!(newer.source, Some(RateLimitSource::Cache));
        assert_eq!(newer.live_failure, Some(RateLimitLiveFailure::ClaudeTimedOut));
        assert!(newer.five_hour.is_none(), "the older live 5h must not linger");
        assert_eq!(newer.seven_day.unwrap().utilization, 47.0);
        assert_eq!(newer.plan_label, None);

        // A cache from the same moment with other numbers is not newer: the card keeps 47 %.
        fail(&mut cache, RateLimitLiveFailure::ClaudeNoResponse, cache_written(now + 60.0, 52.0));
        let same = shown(&cache);
        assert_eq!((same.source, same.live_failure), (Some(RateLimitSource::Cache), Some(RateLimitLiveFailure::ClaudeNoResponse)));
        assert_eq!(same.seven_day.unwrap().utilization, 47.0);

        cache.store(live(20.0), generation);
        let recovered = shown(&cache);
        assert_eq!(recovered.source, Some(RateLimitSource::Live));
        assert_eq!(recovered.live_failure, None, "a good read clears the failure");
        assert_eq!(recovered.five_hour.unwrap().utilization, 20.0);
        assert!(recovered.seven_day.is_none(), "the cached 7d number must not linger");
        assert_eq!(recovered.plan_label.as_deref(), Some("Pro"));
    }

    /// A card that is not showing numbers takes any usable cache, older or not.
    #[test]
    fn a_failure_card_takes_the_cache_whatever_its_age() {
        let now = 1_800_000_000.0;
        let dir = tempfile::tempdir().unwrap();
        let file = dir.path().join(".claude.json");
        std::fs::write(
            &file,
            json!({"cachedUsageUtilization": {
                "fetchedAtMs": (now - 3600.0) * 1000.0,
                "utilization": {"seven_day": {"utilization": 47, "resets_at": "2030-01-05T00:00:00Z"}}
            }})
            .to_string(),
        )
        .unwrap();
        let mut failed = after_live_failure(RateLimitLiveFailure::ClaudeTimedOut, LocalRecord::default(), None, now);
        failed.fetched_at = Some(now);
        let shown = after_live_failure(
            RateLimitLiveFailure::ClaudeNoResponse,
            local_record_from(&file, now),
            Some(&failed),
            now,
        );
        assert_eq!(shown.status, RateLimitStatus::Ok);
        assert_eq!(shown.source, Some(RateLimitSource::Cache));
        assert_eq!(shown.live_failure, Some(RateLimitLiveFailure::ClaudeNoResponse));
        assert_eq!(shown.seven_day.unwrap().utilization, 47.0);
        // And with no cache, the failure itself.
        let none = after_live_failure(RateLimitLiveFailure::ClaudeNoResponse, LocalRecord::default(), Some(&failed), now);
        assert_eq!(none.status, RateLimitStatus::RetryableError);
    }

    /// As on macOS (vibe-usage-app#294): after Claude Code switched to another
    /// account, a failed first read does not keep the previous account's numbers or plan.
    /// Only clear evidence counts: both accounts known and different.
    #[test]
    fn another_accounts_numbers_are_not_kept() {
        let now = 1_800_000_000.0;
        let mut previous = snapshot_from_payload(
            &json!({
                "subscription_type": "pro",
                "rate_limits": {"five_hour": {"utilization": 70, "resets_at": "2030-01-01T01:00:00Z"}}
            }),
            now,
            None,
        )
        .unwrap();
        previous.claude_account = AccountScope::new(Some("a@example.invalid"), None);
        let dir = tempfile::tempdir().unwrap();
        let file = dir.path().join(".claude.json");
        let signed_in = |account: Value| {
            let mut config = json!({"cachedUsageUtilization": {
                "fetchedAtMs": (now - 600.0) * 1000.0,
                "accountUuid": "uuid-a",
                "utilization": {"seven_day": {"utilization": 47, "resets_at": "2030-01-05T00:00:00Z"}}
            }});
            if !account.is_null() {
                config["oauthAccount"] = account;
            }
            std::fs::write(&file, config.to_string()).unwrap();
            local_record_from(&file, now + 60.0)
        };
        let fail = |local| after_live_failure(RateLimitLiveFailure::ClaudeTimedOut, local, Some(&previous), now + 60.0);

        // Signed in to B now; A's cache is refused, so nothing of A's is shown.
        let switched = signed_in(json!({"accountUuid": "uuid-b", "emailAddress": "b@example.invalid"}));
        assert!(switched.cached.is_none());
        let shown = fail(switched);
        assert_eq!(shown.status, RateLimitStatus::RetryableError);
        assert!(shown.five_hour.is_none() && shown.plan_label.is_none());

        // Still A: the newer live numbers stay.
        let same = fail(signed_in(json!({"accountUuid": "uuid-a", "emailAddress": "a@example.invalid"})));
        assert_eq!((same.source, same.five_hour.unwrap().utilization), (Some(RateLimitSource::Live), 70.0));

        // Who is signed in is not known: kept, as on macOS.
        let unknown = fail(signed_in(Value::Null));
        assert_eq!(unknown.five_hour.unwrap().utilization, 70.0);

        // Whose numbers the card shows is not known: kept too.
        let mut anonymous = previous.clone();
        anonymous.claude_account = None;
        let local = signed_in(json!({"accountUuid": "uuid-b", "emailAddress": "b@example.invalid"}));
        let kept = after_live_failure(RateLimitLiveFailure::ClaudeTimedOut, local, Some(&anonymous), now + 60.0);
        assert_eq!(kept.five_hour.unwrap().utilization, 70.0);

        // B's own cache takes over, even though it is older than A's reading.
        let b_cache = json!({
            "oauthAccount": {"accountUuid": "uuid-b", "emailAddress": "b@example.invalid"},
            "cachedUsageUtilization": {
                "fetchedAtMs": (now - 600.0) * 1000.0,
                "accountUuid": "uuid-b",
                "utilization": {"seven_day": {"utilization": 23, "resets_at": "2030-01-05T00:00:00Z"}}
            }
        });
        std::fs::write(&file, b_cache.to_string()).unwrap();
        let b = fail(local_record_from(&file, now + 60.0));
        assert_eq!((b.source, b.live_failure), (Some(RateLimitSource::Cache), Some(RateLimitLiveFailure::ClaudeTimedOut)));
        assert_eq!(b.seven_day.unwrap().utilization, 23.0);
        assert!(b.five_hour.is_none() && b.plan_label.is_none());
        assert_eq!(b.claude_account, AccountScope::new(Some("b@example.invalid"), None));
    }

    /// A kept reading is not parsed again, so a window whose reset passed
    /// between two failed reads loses its length like a fresh read would.
    #[test]
    fn a_kept_reading_loses_window_lengths_once_their_reset_passed() {
        let now = 1_800_000_000.0;
        let dir = tempfile::tempdir().unwrap();
        let file = dir.path().join(".claude.json");
        std::fs::write(
            &file,
            json!({"cachedUsageUtilization": {
                "fetchedAtMs": (now - 600.0) * 1000.0,
                "utilization": {
                    "five_hour": {"utilization": 64, "resets_at": "2027-01-15T09:00:00Z"},
                    "seven_day": {"utilization": 69, "resets_at": "2027-01-18T08:00:00Z"},
                    "seven_day_opus": {"utilization": 53, "resets_at": "2027-01-15T09:00:00Z"}
                }
            }})
            .to_string(),
        )
        .unwrap();
        let reset = 1_800_003_600.0; // 2027-01-15T09:00:00Z
        let shown = cached_snapshot_from(&file, now).unwrap();
        let read_at = |at: f64| {
            after_live_failure(RateLimitLiveFailure::ClaudeTimedOut, local_record_from(&file, at), Some(&shown), at)
        };

        let before = read_at(reset - 60.0);
        assert_eq!(before.five_hour.unwrap().window_duration, Some(FIVE_HOURS));
        let after = read_at(reset + 60.0);
        let five = after.five_hour.unwrap();
        assert_eq!((five.utilization, five.window_duration), (64.0, None));
        assert_eq!(after.seven_day.unwrap().window_duration, Some(SEVEN_DAYS));
        let opus = &after.model_scoped_meters.unwrap()[0];
        assert_eq!((opus.id.as_str(), opus.window_duration), ("seven_day_opus", None));
    }

    #[test]
    fn version_output_is_reduced_to_its_number() {
        assert_eq!(parse_version("2.1.319 (Claude Code)\n").as_deref(), Some("2.1.319"));
        assert_eq!(parse_version("claude 2.0.5").as_deref(), Some("2.0.5"));
        assert_eq!(parse_version("Error: C:\\Users\\张 三\\x"), None);
        assert_eq!(parse_version(""), None);
        assert_eq!(parse_version("v.1."), None);
    }

    #[test]
    fn answer_fields_record_presence_not_values() {
        let fields = AnswerFields::of(&json!({
            "rate_limits_available": true,
            "subscription_type": "max",
            "rate_limits": {"five_hour": null, "seven_day": {"utilization": 47}},
            "error": null
        }));
        assert_eq!(
            fields,
            AnswerFields {
                rate_limits_available: Some(true),
                five_hour: false,
                seven_day: true,
                plan: true,
                error: false,
            }
        );
        let text = serde_json::to_string(&fields).unwrap();
        assert!(!text.contains("max") && !text.contains("47"));
    }

    /// macOS `ClaudeUsageProbe.extraUsage`: credits over the monthly limit,
    /// shown as the 「额外」 row only when switched on with a limit.
    #[test]
    fn extra_usage_is_a_percent_row_only_when_on_with_a_limit() {
        let now = 1_800_000_000.0;
        let read = |extra: Value| {
            let mut limits = json!({"seven_day": {"utilization": 47, "resets_at": "2030-01-05T00:00:00Z"}});
            if !extra.is_null() {
                limits["extra_usage"] = extra;
            }
            snapshot_from_payload(&json!({"rate_limits": limits}), now, None).unwrap()
        };
        let on = read(json!({"is_enabled": true, "used_credits": 1800, "monthly_limit": 10000}));
        assert_eq!(
            on.meters,
            [RateLimitMeter {
                id: "on-demand".into(),
                label: "额外".into(),
                utilization: 18.0,
                resets_at: None,
                window_duration: None,
                breakdown: Vec::new(),
            }]
        );
        assert_eq!(on.seven_day.as_ref().unwrap().utilization, 47.0);
        assert_eq!(on.meter_count(), 2);
        let unspent = read(json!({"is_enabled": true, "used_credits": null, "monthly_limit": 2000}));
        assert_eq!(unspent.meters[0].utilization, 0.0);
        // 570 of 2000 is 28.5 %: in macOS's order it lands just above, so both show 29 %.
        let edge = read(json!({"is_enabled": true, "used_credits": 570, "monthly_limit": 2000}));
        let percent = edge.meters[0].utilization;
        assert!((28.5..28.51).contains(&percent), "{percent}");
        assert_eq!(percent.round(), 29.0);

        for (case, extra) in [
            ("off", json!({"is_enabled": false, "used_credits": 1800, "monthly_limit": 10000})),
            ("no limit", json!({"is_enabled": true, "used_credits": 1800, "monthly_limit": 0})),
            ("limit missing", json!({"is_enabled": true, "used_credits": 1800})),
            ("switch missing", json!({"used_credits": 1800, "monthly_limit": 10000})),
            ("null", json!(null)),
            ("not an object", json!("on")),
        ] {
            let snapshot = read(extra);
            assert!(snapshot.meters.is_empty(), "{case}");
            assert_eq!(snapshot.meter_count(), 1, "{case}");
        }
    }

    /// macOS reads `seven_day_opus` / `seven_day_sonnet` like 5h and 7d; here
    /// they follow the raw `limits` rows under reserved ids.
    #[test]
    fn opus_and_sonnet_windows_follow_the_named_weekly_rows() {
        let now = 1_800_000_000.0;
        let limits = json!({
            "five_hour": {"utilization": 3, "resets_at": "2030-01-01T01:00:00Z"},
            "seven_day": {"utilization": 42, "resets_at": "2030-01-05T00:00:00Z"},
            "seven_day_opus": {"utilization": 61, "resets_at": "2030-01-05T00:00:00Z"},
            "seven_day_sonnet": {"utilization": 9, "resets_at": "2020-01-05T00:00:00Z"},
            "limits": [{"group":"weekly", "scope":{"model":{"display_name":"Fable"}}, "percent":12, "resets_at":now + 60.0}]
        });
        let live = snapshot_from_payload(&json!({"rate_limits": limits}), now, None).unwrap();
        let models = live.model_scoped_meters.clone().unwrap();
        let rows: Vec<_> = models
            .iter()
            .map(|m| (m.id.as_str(), m.label.as_str(), m.utilization, m.window_duration))
            .collect();
        assert_eq!(
            rows,
            [
                ("Fable", "Fable", 12.0, Some(SEVEN_DAYS)),
                ("seven_day_opus", "Opus", 61.0, Some(SEVEN_DAYS)),
                // Past its reset: the percentage stays, the elapsed bar goes (same as 5h / 7d).
                ("seven_day_sonnet", "Sonnet", 9.0, None),
            ]
        );
        assert!(live.meters.is_empty());
        assert_eq!(live.meter_count(), 4);

        let mut plain = limits.clone();
        let plain_limits = plain.as_object_mut().unwrap();
        plain_limits.remove("seven_day_opus");
        plain_limits.insert("seven_day_sonnet".into(), Value::Null);
        let without = snapshot_from_payload(&json!({"rate_limits": plain}), now, None).unwrap();
        assert_eq!(without.model_scoped_meters.as_ref().unwrap().len(), 1);
        assert_eq!(without.meter_count(), 2);

        plain_limits_remove(&mut plain, "limits");
        let neither = snapshot_from_payload(&json!({"rate_limits": plain}), now, None).unwrap();
        assert_eq!(neither.model_scoped_meters, None);

        let mut opus_only = limits.clone();
        plain_limits_remove(&mut opus_only, "limits");
        plain_limits_remove(&mut opus_only, "seven_day_sonnet");
        let opus = snapshot_from_payload(&json!({"rate_limits": opus_only}), now, None).unwrap();
        let labels: Vec<_> = opus.model_scoped_meters.unwrap().into_iter().map(|m| m.label).collect();
        assert_eq!(labels, ["Opus"]);
    }

    /// macOS fills only named models from the last live reading; Opus and
    /// Sonnet show what this reading says, so a null Sonnet hides the row.
    #[test]
    fn a_later_reading_without_sonnet_does_not_show_the_old_one() {
        let now = now_epoch();
        let account = AccountScope::new(Some("a@example.invalid"), None);
        let read = |limits: Value| {
            let mut snapshot = snapshot_from_payload(&json!({"rate_limits": limits}), now, None).unwrap();
            snapshot.claude_account = account;
            snapshot
        };
        let mut cache = crate::state::RateLimitCache::default();
        let generation = cache.generation();
        let shown = |cache: &crate::state::RateLimitCache| -> Vec<String> {
            let snapshot = &cache.snapshots[&RateLimitProvider::ClaudeCode].0;
            snapshot.model_scoped_meters.iter().flatten().map(|m| m.id.clone()).collect()
        };
        cache.store(
            read(json!({
                "seven_day": {"utilization": 42, "resets_at": "2099-01-05T00:00:00Z"},
                "seven_day_sonnet": {"utilization": 9, "resets_at": "2099-01-05T00:00:00Z"},
                "limits": [{"group":"weekly", "scope":{"model":{"display_name":"Fable"}}, "percent":12, "resets_at":now + 3600.0}]
            })),
            generation,
        );
        assert_eq!(shown(&cache), ["Fable", "seven_day_sonnet"]);
        cache.store(
            read(json!({
                "seven_day": {"utilization": 43, "resets_at": "2099-01-05T00:00:00Z"},
                "seven_day_sonnet": null
            })),
            generation,
        );
        // Fable still comes from the last live list; Sonnet does not.
        assert_eq!(shown(&cache), ["Fable"]);
    }

    fn plain_limits_remove(limits: &mut Value, key: &str) {
        limits.as_object_mut().unwrap().remove(key);
    }

    /// macOS `ClaudeUsageCache` reads the two model windows too, but not the
    /// spend; a window past its reset keeps its percentage like 5h and 7d.
    #[test]
    fn cache_reads_opus_and_sonnet_but_not_extra_usage() {
        let dir = tempfile::tempdir().unwrap();
        let file = dir.path().join(".claude.json");
        let now = 1_800_000_000.0;
        let value = json!({
            "oauthAccount": {"accountUuid": "same"},
            "cachedUsageUtilization": {
                "fetchedAtMs": (now - 60.0) * 1000.0,
                "accountUuid": "same",
                "utilization": {
                    "seven_day": {"utilization": 47, "resets_at": "2030-01-05T00:00:00Z"},
                    "seven_day_opus": {"utilization": 61, "resets_at": "2030-01-05T00:00:00Z"},
                    "seven_day_sonnet": {"utilization": 9, "resets_at": "2020-01-05T00:00:00Z"},
                    "extra_usage": {"is_enabled": true, "used_credits": 1800, "monthly_limit": 10000}
                }
            }
        });
        std::fs::write(&file, value.to_string()).unwrap();
        let snapshot = cached_snapshot_from(&file, now).unwrap();
        let models: Vec<_> = snapshot
            .model_scoped_meters
            .unwrap()
            .into_iter()
            .map(|m| (m.id, m.utilization, m.window_duration))
            .collect();
        assert_eq!(
            models,
            [
                ("seven_day_opus".into(), 61.0, Some(SEVEN_DAYS)),
                ("seven_day_sonnet".into(), 9.0, None),
            ]
        );
        assert!(snapshot.meters.is_empty());
    }

    /// macOS `ClaudeUsageCache.window`, the live answer's rule: a cached window
    /// past its reset keeps its percentage and reset time but not its length,
    /// so the card says 「已重置，等下次读取」. With both past, the cache still
    /// paints the card instead of being thrown away.
    #[test]
    fn cached_windows_past_their_reset_stay_without_their_length() {
        let dir = tempfile::tempdir().unwrap();
        let file = dir.path().join(".claude.json");
        let now = 1_800_000_000.0;
        let write = |five: Value, seven: Value| {
            let value = json!({
                "oauthAccount": {"accountUuid": "same"},
                "cachedUsageUtilization": {
                    "fetchedAtMs": (now - 6.0 * 3600.0) * 1000.0,
                    "accountUuid": "same",
                    "utilization": {"five_hour": five, "seven_day": seven}
                }
            });
            std::fs::write(&file, value.to_string()).unwrap();
        };
        let past = "2027-01-15T06:00:00Z"; // 1_799_992_800, two hours before `now`
        let future = "2027-01-18T08:00:00Z";
        write(
            json!({"utilization": 64, "resets_at": past}),
            json!({"utilization": 69, "resets_at": future}),
        );
        let mixed = cached_snapshot_from(&file, now).unwrap();
        let five = mixed.five_hour.unwrap();
        assert_eq!((five.utilization, five.resets_at, five.window_duration), (64.0, Some(1_799_992_800.0), None));
        assert_eq!(mixed.seven_day.unwrap().window_duration, Some(SEVEN_DAYS));
        assert_eq!(mixed.source, Some(RateLimitSource::Cache));
        assert_eq!(mixed.data_as_of, Some(now - 6.0 * 3600.0));

        write(
            json!({"utilization": 64, "resets_at": past}),
            json!({"utilization": 69, "resets_at": past}),
        );
        let both = cached_snapshot_from(&file, now).unwrap();
        assert_eq!(both.meter_count(), 2);
        assert_eq!(both.five_hour.unwrap().window_duration, None);
        assert_eq!(both.seven_day.unwrap().utilization, 69.0);

        // Still bounded as before: a cache over seven days old is not used at all.
        assert!(cached_snapshot_from(&file, now + 7.0 * 86_400.0).is_none());
    }

    /// A stand-in for Claude Code: it answers `initialize`, then asks for the
    /// usage at Anthropic through the HTTP proxy in its environment, as Claude
    /// Code does. Without one it would go direct: it reports 99 %.
    const STAND_IN: &str = r#"
        const net = require("node:net");
        const reply = (request_id, subtype, response) =>
            process.stdout.write(JSON.stringify({ type: "control_response", response: { request_id, subtype, response } }) + "\n");
        const usage = () => new Promise((resolve, reject) => {
            if (!process.env.HTTPS_PROXY) return resolve({ rate_limits: { five_hour: { utilization: 99 } } });
            const proxy = new URL(process.env.HTTPS_PROXY);
            const credential = Buffer.from(proxy.username + ":" + proxy.password).toString("base64");
            const socket = net.connect(Number(proxy.port), proxy.hostname);
            let text = "", open = false;
            socket.on("error", reject).on("close", () => reject(new Error("closed")));
            socket.on("data", (data) => {
                text += data;
                if (!open && text.includes("\r\n\r\n")) {
                    if (!text.startsWith("HTTP/1.1 200 ")) return socket.destroy();
                    [open, text] = [true, ""];
                    socket.write("usage\n");
                } else if (open && text.endsWith("\n")) {
                    resolve(JSON.parse(text));
                    socket.destroy();
                }
            });
            socket.write("CONNECT api.anthropic.com:443 HTTP/1.1\r\nProxy-Authorization: Basic " + credential + "\r\n\r\n");
        });
        require("node:readline").createInterface({ input: process.stdin }).on("line", (line) => {
            const { request_id } = JSON.parse(line);
            if (request_id === "vibe-init") return reply(request_id, "success", {});
            usage().then((answer) => reply(request_id, "success", answer), () => reply(request_id, "error"));
        });
    "#;
    const USAGE: &str = r#"{"subscription_type":"max","rate_limits":{"five_hour":{"utilization":14}}}"#;

    fn stand_in(dir: &Path, source: &str) -> Vec<ClaudeLaunch> {
        let script = dir.join("claude.cjs");
        std::fs::write(&script, source).unwrap();
        // The Node the app ships, where it was fetched (Windows CI).
        let bundled = Path::new(env!("CARGO_MANIFEST_DIR")).join("../../src-tauri/resources/node/node.exe");
        vec![ClaudeLaunch {
            program: if cfg!(windows) && bundled.is_file() { bundled } else { "node".into() },
            script: Some(script),
            origin: LaunchOrigin::Override,
            via: LaunchVia::ShimScript,
        }]
    }

    fn system(routes: [Route; 3]) -> Vec<(String, Route)> {
        crate::system_proxy::CLAUDE_HOSTS.iter().map(|host| host.to_string()).zip(routes).collect()
    }

    fn all_socks(address: &str) -> Vec<(String, Route)> {
        system([0; 3].map(|_| Route::Socks(address.to_string())))
    }

    /// `way_out` with the app's environment and Claude Code's settings given.
    async fn way(routes: Vec<(String, Route)>, app: &[(&str, &str)], own: &[(&str, &str)]) -> WayOut {
        let lookup = |name: &str| app.iter().find(|(key, _)| *key == name).map(|(_, value)| value.to_string());
        let own = own.iter().map(|(key, value)| (key.to_string(), value.to_string())).collect();
        way_out(routes, &lookup, own, ClaudeRelay::start).await
    }

    /// A read with only Claude Code installed.
    async fn read(dir: &Path, way: WayOut) -> ProviderRateLimit {
        let auto = crate::egress_check::EgressMode::Auto.settings();
        let allowed = crate::egress_check::check_claude(auto, &way.effective, &way.routes).await;
        let wait = PlanWait::load(dir, 0);
        let here = Here { desktop: None, wait: &wait, blocked: false, candidates: stand_in(dir, STAND_IN) };
        let cards = Mutex::default();
        super::read(here, async { (way, allowed) }, LocalRecord::default, false, &cards, || true, || ()).await
    }

    fn five_hour(card: ProviderRateLimit) -> f64 {
        card.five_hour.unwrap().utilization
    }

    /// The point of the relay (vibe-usage-windows#134): with only a SOCKS5
    /// proxy the quota is read, through that proxy, and the port is gone after.
    #[tokio::test]
    async fn a_socks5_proxy_alone_still_reads_through_that_proxy() {
        let dir = tempfile::tempdir().unwrap();
        let proxy = SocksServer::start(Behavior::Answer(USAGE)).await;
        let all_proxy = format!("socks5://{}", proxy.address);
        for (name, way) in [
            ("system", way(all_socks(&proxy.address), &[], &[]).await),
            ("app's ALL_PROXY", way(Vec::new(), &[("ALL_PROXY", &all_proxy)], &[]).await),
            ("Claude Code's ALL_PROXY", way(system([0; 3].map(|_| Route::Direct)), &[], &[("ALL_PROXY", &all_proxy)]).await),
        ] {
            proxy.hosts.lock().unwrap().clear();
            let relay = way.relay.as_ref().unwrap().url().to_string();
            // Judged by what it is started with.
            assert_eq!(way.effective["HTTPS_PROXY"], relay, "{name}");
            assert!(way.proxy_env.contains(&("HTTPS_PROXY", relay.clone())), "{name}");
            assert_eq!(five_hour(read(dir.path(), way).await), 14.0, "{name}");
            assert_eq!(proxy.hosts(), ["api.anthropic.com"], "{name}");
            closes(&relay).await;
        }
    }

    #[tokio::test]
    async fn two_reads_at_once_have_a_relay_each() {
        let dir = tempfile::tempdir().unwrap();
        let proxy = SocksServer::start(Behavior::Answer(USAGE)).await;
        let (first, second) = (way(all_socks(&proxy.address), &[], &[]).await, way(all_socks(&proxy.address), &[], &[]).await);
        let urls = [&first, &second].map(|way| way.relay.as_ref().unwrap().url().to_string());
        assert_ne!(urls[0].rsplit_once('@').unwrap().0, urls[1].rsplit_once('@').unwrap().0);
        let (first, second) = tokio::join!(read(dir.path(), first), read(dir.path(), second));
        assert_eq!((five_hour(first), five_hour(second)), (14.0, 14.0));
        assert_eq!(proxy.hosts().len(), 2);
        for url in urls {
            closes(&url).await;
        }
    }

    /// Whatever goes wrong at the proxy fails the read; nothing goes direct.
    #[tokio::test]
    async fn a_failing_socks_proxy_fails_the_read() {
        let dir = tempfile::tempdir().unwrap();
        for behavior in [Behavior::WantsPassword, Behavior::Refuses, Behavior::HangsUp, Behavior::Breaks] {
            let proxy = SocksServer::start(behavior).await;
            let way = way(all_socks(&proxy.address), &[], &[]).await;
            let relay = way.relay.as_ref().unwrap().url().to_string();
            assert_eq!(read(dir.path(), way).await.live_failure, Some(RateLimitLiveFailure::ClaudeNoResponse), "{behavior:?}");
            closes(&relay).await;
        }
        // Nothing listens there: the card names the proxy.
        let (_held, address) = closed_port();
        let way = way(all_socks(&address), &[], &[]).await;
        assert_eq!(read(dir.path(), way).await.live_failure, Some(RateLimitLiveFailure::ProxyUnresolved));
    }

    /// What the relay cannot help with stays paused, and Claude Code unstarted.
    /// The card names the proxy when the proxy is why.
    #[tokio::test]
    async fn what_the_relay_cannot_carry_stays_paused() {
        use RateLimitLiveFailure::{EgressUnconfirmed, ProxyUnsupported};
        let dir = tempfile::tempdir().unwrap();
        let proxy = SocksServer::start(Behavior::Answer(USAGE)).await;
        let at = |scheme: &str| format!("{scheme}{}", proxy.address);
        let (socks5, http) = (at("socks5://"), "http://127.0.0.1:9");
        let mixed = || system([Route::Socks(proxy.address.clone()), Route::Http(http.into()), Route::Http(http.into())]);
        let paused = [
            ("SOCKS4", way(Vec::new(), &[("ALL_PROXY", &at("socks4://"))], &[]).await, false, ProxyUnsupported),
            ("own SOCKS4", way(system([0; 3].map(|_| Route::Direct)), &[], &[("ALL_PROXY", &at("socks4://"))]).await, false, ProxyUnsupported),
            ("password", way(Vec::new(), &[("ALL_PROXY", &at("socks5://user:pass@"))], &[]).await, false, ProxyUnsupported),
            ("system password", way(all_socks(&at("user:pass@")), &[], &[]).await, false, ProxyUnsupported),
            ("an HTTP proxy for the others", way(mixed(), &[], &[("NO_PROXY", "api.anthropic.com")]).await, false, EgressUnconfirmed),
            // Claude Code's own bypass list, or proxy, takes a host past the relay.
            ("own list", way(all_socks(&proxy.address), &[], &[("NO_PROXY", "api.anthropic.com")]).await, true, EgressUnconfirmed),
            ("own list, ALL_PROXY", way(Vec::new(), &[("ALL_PROXY", &socks5)], &[("NO_PROXY", ".claude.com")]).await, true, EgressUnconfirmed),
            ("own SOCKS address", way(all_socks(&proxy.address), &[], &[("HTTPS_PROXY", &socks5)]).await, true, EgressUnconfirmed),
        ];
        let lookup = |_: &str| None;
        let failed = way_out(all_socks(&proxy.address), &lookup, HashMap::new(), async |_| Err(std::io::ErrorKind::AddrInUse.into())).await;
        for (name, way, relayed, reason) in paused.into_iter().chain([("the relay cannot start", failed, false, EgressUnconfirmed)]) {
            assert_eq!(way.relay.is_some(), relayed, "{name}");
            let card = read(dir.path(), way).await;
            assert_eq!((card.status, card.live_failure), (RateLimitStatus::NoData, Some(reason)), "{name}");
            assert!(card.five_hour.is_none(), "{name}");
        }
        assert!(proxy.hosts().is_empty());
    }

    /// An organization's managed settings outrank the relay and the user's own
    /// settings: one that sends an Anthropic host past the proxy keeps the read
    /// paused, and its HTTP proxy is the one Claude Code uses.
    #[tokio::test]
    async fn managed_settings_outrank_the_relay() {
        let dir = tempfile::tempdir().unwrap();
        let proxy = SocksServer::start(Behavior::Answer(USAGE)).await;
        let user = || HashMap::from([("NO_PROXY".to_string(), "localhost".to_string())]);
        let lookup = |_: &str| None;
        let managed = dir.path().join("managed-settings.json");
        std::fs::write(&managed, r#"{"env":{"No_Proxy":"api.anthropic.com"}}"#).unwrap();
        for (hklm, files) in [(None, vec![managed]), (Some(r#"{"env":{"NO_PROXY":"api.anthropic.com"}}"#), Vec::new())] {
            let own = own_proxy_env(user(), hklm, &files, None);
            let way = way_out(all_socks(&proxy.address), &lookup, own, ClaudeRelay::start).await;
            let card = read(dir.path(), way).await;
            assert_eq!(card.live_failure, Some(RateLimitLiveFailure::EgressUnconfirmed), "{hklm:?}");
            assert!(card.five_hour.is_none(), "{hklm:?}");
        }
        assert!(proxy.hosts().is_empty());

        let own = own_proxy_env(user(), Some(r#"{"env":{"HTTPS_PROXY":"http://127.0.0.1:9"}}"#), &[], None);
        let way = way_out(all_socks(&proxy.address), &lookup, own, ClaudeRelay::start).await;
        assert!(way.relay.is_none());
        assert_eq!(crate::egress_check::claude_route(&way.effective, &way.routes), crate::egress_check::ClaudeRoute::Proxied);
    }

    /// A host the user's rules send direct is checked as any direct read; the
    /// others go through the relay. A proxy Claude Code can use needs none.
    #[tokio::test]
    async fn direct_rules_and_http_proxies_are_decided_as_before() {
        use crate::egress_check::{claude_route, ClaudeRoute};
        let decide = |way: &WayOut| claude_route(&way.effective, &way.routes);
        let socks = || Route::Socks("127.0.0.1:9".into());
        let relayed = [
            // A PAC, or the system's bypass list.
            way(system([socks(), socks(), Route::Direct]), &[], &[]).await,
            way(Vec::new(), &[("ALL_PROXY", "socks5h://127.0.0.1:9"), ("NO_PROXY", "claude.ai")], &[]).await,
        ];
        for way in relayed {
            assert!(way.relay.is_some());
            assert_eq!(decide(&way), ClaudeRoute::Direct("claude.ai".into()));
        }
        let http = "http://127.0.0.1:9";
        for (way, expected) in [
            (way(Vec::new(), &[("ALL_PROXY", "socks5://127.0.0.1:9"), ("NO_PROXY", "*")], &[]).await, ClaudeRoute::Direct("api.anthropic.com".into())),
            (way(system([0; 3].map(|_| Route::Direct)), &[], &[]).await, ClaudeRoute::Direct("api.anthropic.com".into())),
            (way(system([socks(), Route::Http(http.into()), Route::Direct]), &[], &[]).await, ClaudeRoute::Direct("claude.ai".into())),
            (way(all_socks("127.0.0.1:9"), &[], &[("HTTPS_PROXY", http)]).await, ClaudeRoute::Proxied),
            (way(Vec::new(), &[("HTTPS_PROXY", "socks5://127.0.0.1:9")], &[]).await, ClaudeRoute::Proxied),
        ] {
            assert!(way.relay.is_none(), "{expected:?}");
            assert_eq!(decide(&way), expected);
        }
    }

    /// A stand-in for Claude Code that counts its starts and answers with
    /// `answer.json` beside it; without that file it ends unanswered.
    const COUNTED: &str = r#"
        const fs = require("node:fs");
        const beside = (name) => require("node:path").join(__dirname, name);
        fs.appendFileSync(beside("starts"), ".");
        if (!fs.existsSync(beside("answer.json"))) process.exit(1);
        const answer = JSON.parse(fs.readFileSync(beside("answer.json"), "utf8"));
        require("node:readline").createInterface({ input: process.stdin }).on("line", (line) => {
            const { request_id } = JSON.parse(line);
            const response = { request_id, subtype: "success", response: answer[request_id] };
            process.stdout.write(JSON.stringify({ type: "control_response", response }) + "\n");
        });
    "#;

    const HOUR: f64 = 3600.0;
    const EMAIL: &str = "a@example.invalid";

    /// A computer with Claude Desktop's record and Claude Code on it.
    struct Computer {
        dir: tempfile::TempDir,
        wait: PlanWait,
        here: std::cell::Cell<(bool, bool)>,
        cards: Mutex<RateLimitCache>,
        /// What the card showed at each early publication.
        painted: Mutex<Vec<f64>>,
        routed: std::cell::Cell<bool>,
        /// Claude is turned off while the read runs.
        closed: std::cell::Cell<bool>,
    }

    impl Computer {
        fn new() -> Self {
            let dir = tempfile::tempdir().unwrap();
            Self {
                wait: PlanWait::load(&dir.path().join("local-data"), 0),
                dir,
                here: std::cell::Cell::new((false, true)),
                cards: Mutex::default(),
                painted: Mutex::default(),
                routed: std::cell::Cell::new(false),
                closed: std::cell::Cell::new(false),
            }
        }

        fn environment(&self) -> DiscoveryEnvironment {
            DiscoveryEnvironment {
                home: self.dir.path().into(),
                path_directories: vec![],
                path_extensions: vec![],
                app_data: Some(self.dir.path().join("Roaming")),
                local_app_data: Some(self.dir.path().join("Local")),
                program_files: vec![],
                windows: true,
            }
        }

        fn write(&self, name: &str, text: String) {
            let file = self.dir.path().join(name);
            std::fs::create_dir_all(file.parent().unwrap()).unwrap();
            std::fs::write(file, text).unwrap();
        }

        /// Claude Desktop's samples: hours ago, organization, 5h percent.
        fn record(&self, samples: &[(f64, &str, f64)]) {
            let now = now_epoch();
            let samples: Vec<_> = samples
                .iter()
                .map(|(hours, org, used)| json!({"t": (now - hours * HOUR) * 1000.0, "org": org, "u": {"fh": used}}))
                .collect();
            let text = json!({"version": 2, "samples": samples}).to_string();
            self.write("Roaming/Claude/plan-usage-history.json", text);
        }

        /// Another Claude Desktop beside the first: whose record counts is unclear.
        fn second_desktop(&self) {
            let text = json!({"version": 2, "samples": []}).to_string();
            self.write("Local/Claude-Data/claude_abc/plan-usage-history.json", text);
        }

        fn forget(&self, name: &str) {
            std::fs::remove_file(self.dir.path().join(name)).unwrap();
        }

        fn forget_record(&self) {
            self.forget("Roaming/Claude/plan-usage-history.json");
        }

        /// Claude Code answers with this usage from now on.
        fn answers(&self, usage: Value) {
            let account = json!({"account": {"email": EMAIL, "organization": "Org"}});
            self.write("answer.json", json!({"vibe-init": account, "vibe-usage": usage}).to_string());
        }

        fn answers_live(&self) {
            self.answers(json!({"rate_limits": {"five_hour": {"utilization": 14}}}));
        }

        /// `~/.claude.json`: who is signed in, and a cache of that age.
        fn signed_in(&self, email: &str, organization: &str, cache: Option<(f64, f64)>) {
            let cache = cache.map(|(hours, used)| json!({
                "accountUuid": "uuid",
                "fetchedAtMs": (now_epoch() - hours * HOUR) * 1000.0,
                "utilization": {"five_hour": {"utilization": used}}
            }));
            let account = json!({
                "accountUuid": "uuid", "emailAddress": email,
                "organizationName": "Org", "organizationUuid": organization
            });
            let config = json!({"oauthAccount": account, "cachedUsageUtilization": cache});
            self.write(".claude.json", config.to_string());
        }

        fn starts(&self) -> usize {
            std::fs::read(self.dir.path().join("starts")).map_or(0, |starts| starts.len())
        }

        fn restart(&mut self, now_ms: u64) {
            self.cards = Mutex::default();
            self.wait = PlanWait::load(&self.dir.path().join("local-data"), now_ms);
        }

        fn desktop(&self) -> Option<DesktopRecord> {
            claude_desktop::read_record(&self.environment(), now_epoch())
        }

        /// One read as `rate_limits::read_selected` runs it, the card stored.
        async fn read(&self, manual: bool, allowed: Result<(), Pause>) -> ProviderRateLimit {
            let (blocked, installed) = self.here.get();
            let here = Here {
                desktop: self.desktop(),
                wait: &self.wait,
                blocked,
                candidates: if installed { stand_in(self.dir.path(), COUNTED) } else { vec![] },
            };
            let config = self.dir.path().join(".claude.json");
            let local = move || local_record_from(&config, now_epoch());
            let route = async {
                self.routed.set(true);
                let way = WayOut { proxy_env: vec![], effective: HashMap::new(), routes: vec![], relay: None };
                (way, allowed)
            };
            let shown = || {
                let cards = self.cards.lock().unwrap();
                cards.snapshots[&RateLimitProvider::ClaudeCode].0.clone()
            };
            let painted = || self.painted.lock().unwrap().push(used(&shown()));
            self.routed.set(false);
            let reading = if self.closed.get() { vec![] } else { vec![RateLimitProvider::ClaudeCode] };
            self.cards.lock().unwrap().refreshing_providers = reading;
            let card = super::read(here, route, local, manual, &self.cards, || true, painted).await;
            let mut cards = self.cards.lock().unwrap();
            if self.closed.get() {
                return card;
            }
            cards.refreshing_providers.clear();
            let generation = cards.generation();
            cards.store(card.clone(), generation);
            card
        }

        fn painted(&self) -> Vec<f64> {
            std::mem::take(&mut self.painted.lock().unwrap())
        }
    }

    /// The 5h percent of a card that shows numbers, wherever they are from.
    fn used(card: &ProviderRateLimit) -> f64 {
        assert_eq!(card.status, RateLimitStatus::Ok, "{:?}", card.live_failure);
        card.five_hour.as_ref().map_or_else(|| card.meters[0].utilization, |window| window.utilization)
    }

    /// What a card shows: its number, where that is from and why the live read
    /// gave none.
    fn facts(card: &ProviderRateLimit) -> (f64, RateLimitSource, Option<RateLimitLiveFailure>) {
        (used(card), card.source.unwrap(), card.live_failure)
    }

    #[tokio::test]
    async fn the_record_shows_until_the_live_numbers_are_in() {
        let computer = Computer::new();
        computer.record(&[(2.0, "one", 28.0)]);
        computer.answers_live();
        let live = (14.0, RateLimitSource::Live, None);
        assert_eq!(facts(&computer.read(false, Ok(())).await), live);
        assert_eq!((computer.painted(), computer.starts()), (vec![28.0], 1));

        // A card with numbers keeps them until then.
        assert_eq!(facts(&computer.read(false, Ok(())).await), live);
        assert_eq!((computer.painted(), computer.starts()), (vec![], 2));
    }

    #[tokio::test]
    async fn a_record_that_cannot_be_used_does_not_stop_the_live_read() {
        let several = |computer: &Computer| computer.record(&[(5.0, "two", 9.0), (2.0, "one", 28.0)]);
        let old = |computer: &Computer| computer.record(&[(25.0, "one", 28.0)]);
        let installs = |computer: &Computer| {
            computer.record(&[(2.0, "one", 28.0)]);
            computer.second_desktop();
        };
        for (name, prepare) in [("several organizations", several as fn(&Computer)), ("old", old), ("two installations", installs)] {
            let computer = Computer::new();
            prepare(&computer);
            computer.answers_live();
            let card = computer.read(false, Ok(())).await;
            assert_eq!(facts(&card), (14.0, RateLimitSource::Live, None), "{name}");
            assert_eq!((computer.painted(), computer.starts()), (vec![], 1), "{name}");
        }
    }

    #[tokio::test]
    async fn turning_claude_off_during_route_evaluation_prevents_launch() {
        let computer = Computer::new();
        computer.answers_live();
        let here = Here {
            desktop: None,
            wait: &computer.wait,
            blocked: false,
            candidates: stand_in(computer.dir.path(), COUNTED),
        };
        let route = async {
            computer.closed.set(true);
            let way = WayOut { proxy_env: vec![], effective: HashMap::new(), routes: vec![], relay: None };
            (way, Ok(()))
        };
        let pending = || !computer.closed.get();
        let card = super::read(here, route, LocalRecord::default, false, &computer.cards, pending, || ()).await;
        assert!(computer.closed.get());
        assert_eq!((card.status, computer.starts()), (RateLimitStatus::NoData, 0));
    }

    /// A read that ends after Claude was turned off leaves nothing behind.
    #[tokio::test]
    async fn a_read_nobody_waits_for_keeps_nothing() {
        let mut computer = Computer::new();
        computer.closed.set(true);
        computer.record(&[(2.0, "one", 28.0)]);
        computer.answers(json!({"rate_limits_available": false}));
        computer.read(false, Ok(())).await;
        assert_eq!((computer.painted(), computer.starts()), (vec![], 1));
        assert!(computer.cards.lock().unwrap().snapshots.is_empty());
        assert!(!computer.wait.active());
        assert!(!computer.wait.path.exists());
        computer.closed.set(false);
        computer.restart((now_epoch() * 1000.0) as u64);
        computer.answers_live();
        assert_eq!(used(&computer.read(false, Ok(())).await), 14.0);
        assert_eq!(computer.starts(), 2);
    }

    /// With only Claude Desktop, or under a policy that keeps Claude Code from
    /// reading, the card is the record's, with its own reason if it has one.
    #[tokio::test]
    async fn without_claude_code_the_card_is_the_record_as_it_is() {
        use RateLimitLiveFailure::*;
        for here in [(false, false), (true, true)] {
            let computer = Computer::new();
            computer.here.set(here);
            let none = computer.read(false, Ok(())).await;
            assert_eq!(none.status, RateLimitStatus::NoData);
            assert_eq!(
                (none.live_failure, none.empty_reason),
                if here.0 {
                    (None, Some(RateLimitEmptyReason::NonessentialTrafficDisabled))
                } else {
                    (Some(ClaudeBinaryNotFound), None)
                }
            );

            computer.record(&[(2.0, "one", 28.0)]);
            let card = computer.read(false, Ok(())).await;
            assert_eq!(facts(&card), (28.0, RateLimitSource::DesktopRecord, None));

            let mut reasons = Vec::new();
            let mut check = |card: ProviderRateLimit| {
                assert_eq!(card, computer.desktop().unwrap().snapshot);
                reasons.push(card.live_failure.unwrap());
            };
            computer.record(&[(25.0, "one", 28.0)]);
            check(computer.read(false, Ok(())).await);
            computer.record(&[(5.0, "two", 9.0), (2.0, "one", 28.0)]);
            check(computer.read(false, Ok(())).await);
            computer.write("Roaming/Claude/plan-usage-history.json", "{".into());
            check(computer.read(false, Ok(())).await);
            computer.second_desktop();
            check(computer.read(false, Ok(())).await);
            assert_eq!(
                reasons,
                [DesktopRecordStale, DesktopMixedOrganizations, DesktopRecordUnreadable, DesktopMultipleInstalls]
            );
            assert_eq!((computer.starts(), computer.routed.get()), (0, false));
        }
    }

    /// Claude Code with an API key, a relay service or a cloud provider: Claude
    /// Desktop's numbers stay, and it is not asked again for half an hour.
    #[tokio::test]
    async fn a_login_without_plan_limits_leaves_the_record_and_is_not_asked_again_soon() {
        let computer = Computer::new();
        computer.record(&[(2.0, "one", 28.0)]);
        computer.answers(json!({"rate_limits_available": false}));
        let record = (28.0, RateLimitSource::DesktopRecord, None);
        for (manual, starts) in [(false, 1), (false, 1), (true, 2), (false, 2)] {
            assert_eq!(facts(&computer.read(manual, Ok(())).await), record);
            assert_eq!(computer.starts(), starts);
        }
        assert!(!computer.routed.get(), "the route, and its egress check, wait too");

        // Without a usable record the card names the login, and every read asks:
        // signing in with a subscription shows at the next one.
        computer.forget_record();
        for starts in [3, 4] {
            let card = computer.read(false, Ok(())).await;
            assert_eq!(card.status, RateLimitStatus::NoData);
            assert_eq!(card.empty_reason, Some(RateLimitEmptyReason::SessionWithoutPlanLimits));
            assert_eq!(computer.starts(), starts);
        }

        computer.record(&[(2.0, "one", 28.0)]);
        tokio::time::pause();
        tokio::time::advance(WITHOUT_PLAN_AGE).await;
        tokio::time::resume();
        computer.read(false, Ok(())).await;
        assert_eq!(computer.starts(), 5);

        // Signed in with a subscription since: a live answer ends the wait.
        computer.answers_live();
        for starts in [6, 7] {
            assert_eq!(used(&computer.read(starts == 6, Ok(())).await), 14.0);
            assert_eq!(computer.starts(), starts);
        }
    }

    #[tokio::test]
    async fn the_wait_survives_restart_and_a_manual_live_answer_clears_it() {
        let mut computer = Computer::new();
        computer.record(&[(2.0, "one", 28.0)]);
        computer.answers(json!({"rate_limits_available": false}));
        computer.read(false, Ok(())).await;
        computer.restart((now_epoch() * 1000.0) as u64);
        computer.answers_live();
        let card = computer.read(false, Ok(())).await;
        assert_eq!((computer.starts(), computer.routed.get()), (1, false));
        assert_eq!(facts(&card), (28.0, RateLimitSource::DesktopRecord, None));

        assert_eq!(used(&computer.read(true, Ok(())).await), 14.0);
        assert!(!computer.wait.path.exists());
        computer.restart((now_epoch() * 1000.0) as u64);
        assert_eq!(used(&computer.read(false, Ok(())).await), 14.0);
        assert_eq!(computer.starts(), 3);
    }

    #[tokio::test]
    async fn restarting_and_reading_without_a_record_do_not_extend_the_wait() {
        let mut computer = Computer::new();
        computer.record(&[(2.0, "one", 28.0)]);
        computer.answers(json!({"rate_limits_available": false}));
        let before = (now_epoch() * 1000.0) as u64;
        computer.read(false, Ok(())).await;
        let bytes = std::fs::read(&computer.wait.path).unwrap();
        let end: u64 = serde_json::from_slice(&bytes).unwrap();
        let after = (now_epoch() * 1000.0) as u64;
        assert!((before + 1_800_000..=after + 1_800_000).contains(&end));

        computer.restart(end - 60_000);
        computer.forget_record();
        let card = computer.read(false, Ok(())).await;
        assert_eq!(card.empty_reason, Some(RateLimitEmptyReason::SessionWithoutPlanLimits));
        assert_eq!(std::fs::read(&computer.wait.path).unwrap(), bytes);
        computer.record(&[(1.0, "one", 33.0)]);
        computer.answers_live();
        assert_eq!(used(&computer.read(false, Ok(())).await), 33.0);
        assert_eq!((computer.starts(), computer.routed.get()), (2, false));

        tokio::time::pause();
        tokio::time::advance(Duration::from_secs(60)).await;
        tokio::time::resume();
        computer.read(false, Err(Pause::Unconfirmed)).await;
        assert!(computer.routed.get());
        assert!(!computer.wait.path.exists());
        assert_eq!(used(&computer.read(false, Ok(())).await), 14.0);
        assert_eq!(computer.starts(), 3);
    }

    #[tokio::test]
    async fn invalid_expired_or_clock_skewed_deadlines_do_not_pause_the_reader() {
        let mut computer = Computer::new();
        computer.record(&[(2.0, "one", 28.0)]);
        computer.answers_live();
        for data in ["{", "9999999", "10000000", "11800001", "18446744073709551615", "123456789012345678901"] {
            computer.write("local-data/claude-wait-until.json", data.into());
            computer.restart(10_000_000);
            assert!(!computer.wait.path.exists());
            assert_eq!(used(&computer.read(false, Ok(())).await), 14.0);
        }
    }

    #[tokio::test]
    async fn an_unwritable_local_directory_still_honors_the_in_process_wait() {
        let computer = Computer::new();
        computer.write("local-data", String::new());
        computer.record(&[(2.0, "one", 28.0)]);
        computer.answers(json!({"rate_limits_available": false}));
        computer.read(false, Ok(())).await;
        computer.answers_live();
        assert_eq!(used(&computer.read(false, Ok(())).await), 28.0);
        assert_eq!((computer.starts(), computer.routed.get()), (1, false));
        assert_eq!(used(&computer.read(true, Ok(())).await), 14.0);
        assert_eq!(used(&computer.read(false, Ok(())).await), 14.0);
    }

    #[tokio::test]
    async fn no_usable_record_does_not_start_a_wait_for_a_later_record() {
        let computer = Computer::new();
        computer.answers(json!({"rate_limits_available": false}));
        computer.read(false, Ok(())).await;
        computer.record(&[(25.0, "one", 28.0)]);
        let card = computer.read(false, Ok(())).await;
        assert_eq!(card.empty_reason, Some(RateLimitEmptyReason::SessionWithoutPlanLimits));
        assert!(!computer.wait.path.exists());
        computer.record(&[(2.0, "one", 28.0)]);
        computer.answers_live();
        assert_eq!(facts(&computer.read(false, Ok(())).await), (14.0, RateLimitSource::Live, None));
        assert_eq!(computer.starts(), 3);
    }

    #[tokio::test]
    async fn waiting_keeps_a_manual_failure_on_the_same_desktop_reading_only() {
        let computer = Computer::new();
        computer.record(&[(2.0, "one", 28.0)]);
        computer.answers(json!({"rate_limits_available": false}));
        computer.read(false, Ok(())).await;

        computer.forget("answer.json");
        let failed = (28.0, RateLimitSource::DesktopRecord, Some(RateLimitLiveFailure::ClaudeNoResponse));
        assert_eq!(facts(&computer.read(true, Ok(())).await), failed);
        assert_eq!(facts(&computer.read(false, Ok(())).await), failed);
        assert!(!computer.routed.get());

        computer.record(&[(1.0, "one", 28.0)]);
        assert_eq!(facts(&computer.read(false, Ok(())).await), (28.0, RateLimitSource::DesktopRecord, None));
        assert_eq!((computer.starts(), computer.routed.get()), (2, false));
    }

    #[tokio::test]
    async fn waiting_keeps_a_manual_pause_on_the_same_desktop_reading_only() {
        let mut computer = Computer::new();
        computer.record(&[(2.0, "one", 28.0)]);
        computer.answers(json!({"rate_limits_available": false}));
        computer.read(false, Ok(())).await;
        let pause = Pause::Unconfirmed;
        let paused = (28.0, RateLimitSource::DesktopRecord, Some(pause.live_failure()));
        assert_eq!(facts(&computer.read(true, Err(pause)).await), paused);
        assert_eq!(facts(&computer.read(false, Ok(())).await), paused);
        assert!(!computer.routed.get());

        computer.restart((now_epoch() * 1000.0) as u64);
        assert_eq!(facts(&computer.read(false, Ok(())).await), (28.0, RateLimitSource::DesktopRecord, None));
        assert_eq!(facts(&computer.read(true, Err(pause)).await), paused);
        computer.record(&[(1.0, "one", 33.0)]);
        let record = (33.0, RateLimitSource::DesktopRecord, None);
        assert_eq!(facts(&computer.read(false, Ok(())).await), record);
        computer.signed_in(EMAIL, "two", Some((0.5, 41.0)));
        assert_eq!(computer.read(true, Err(pause)).await.source, Some(RateLimitSource::Cache));
        assert_eq!(facts(&computer.read(false, Ok(())).await), record);
        assert_eq!((computer.starts(), computer.routed.get()), (1, false));
    }

    #[tokio::test]
    async fn a_failed_read_shows_the_newest_numbers_there_are() {
        use RateLimitSource::{Cache, DesktopRecord, Live};
        let reason = Some(RateLimitLiveFailure::ClaudeNoResponse);
        let computer = Computer::new();
        let none = computer.read(false, Ok(())).await;
        assert_eq!((none.status, none.live_failure), (RateLimitStatus::RetryableError, reason));

        computer.record(&[(2.0, "one", 28.0)]);
        assert_eq!(facts(&computer.read(false, Ok(())).await), (28.0, DesktopRecord, reason));
        computer.signed_in(EMAIL, "one", Some((1.0, 41.0)));
        assert_eq!(facts(&computer.read(false, Ok(())).await), (41.0, Cache, reason));
        computer.signed_in(EMAIL, "one", Some((48.0, 41.0)));
        *computer.cards.lock().unwrap() = Default::default();
        assert_eq!(facts(&computer.read(false, Ok(())).await), (28.0, DesktopRecord, reason));
        // A newer record replaces the one on the card.
        computer.record(&[(1.0, "one", 33.0)]);
        assert_eq!(facts(&computer.read(false, Ok(())).await), (33.0, DesktopRecord, reason));

        computer.answers_live();
        computer.read(false, Ok(())).await;
        computer.forget("answer.json");
        assert_eq!(facts(&computer.read(false, Ok(())).await), (14.0, Live, reason));
        computer.record(&[(0.0, "one", 35.0)]);
        assert_eq!(facts(&computer.read(false, Ok(())).await), (35.0, DesktopRecord, reason));

        // The record's own reason is not the one to name.
        *computer.cards.lock().unwrap() = Default::default();
        computer.forget(".claude.json");
        computer.record(&[(25.0, "one", 28.0)]);
        let old = computer.read(false, Ok(())).await;
        assert_eq!((old.status, old.live_failure), (RateLimitStatus::RetryableError, reason));
        assert_eq!(computer.starts(), 9);
    }

    /// Whatever pauses the read, Claude Code is not started and the record's
    /// numbers stay, with the reason.
    #[tokio::test]
    async fn a_paused_read_keeps_the_record_and_starts_nothing() {
        let region = vibe_core::EgressRegion::CN;
        for (pause, keeps_live) in [
            (Pause::RegionUnsupported(region), true),
            (Pause::Unconfirmed, true),
            (Pause::ProxyNotDetected, true),
            (Pause::ProxyUnresolved, true),
            (Pause::SocksUnusable, false),
            (Pause::ProxyUnsupported, false),
        ] {
            let computer = Computer::new();
            computer.answers_live();
            computer.record(&[(2.0, "one", 28.0)]);
            let reason = Some(pause.live_failure());
            let record = (28.0, RateLimitSource::DesktopRecord, reason);
            for manual in [false, true] {
                let card = computer.read(manual, Err(pause)).await;
                assert_eq!(facts(&card), record, "{pause:?}");
                assert_eq!(card.data_as_of, computer.desktop().unwrap().snapshot.data_as_of);
            }
            assert_eq!((computer.painted(), computer.starts()), (vec![28.0], 0), "{pause:?}");

            // Numbers read live before it stay only while the read may resume
            // by itself; without a record there are then none.
            computer.read(true, Ok(())).await;
            let card = computer.read(true, Err(pause)).await;
            assert_eq!(facts(&card), if keeps_live { (14.0, RateLimitSource::Live, reason) } else { record }, "{pause:?}");
            computer.read(true, Ok(())).await;
            computer.forget_record();
            let card = computer.read(true, Err(pause)).await;
            assert_eq!(card.live_failure, reason);
            assert_eq!(card.status == RateLimitStatus::Ok, keeps_live, "{pause:?}");
            assert_eq!(computer.starts(), 2);
        }
    }

    /// Claude Code's numbers name their account only while Claude Desktop is
    /// known to use another organization; then the two do not replace each other.
    #[tokio::test]
    async fn numbers_of_another_organization_are_named_and_not_mixed() {
        let name = Some(CLAUDE_CODE_ACCOUNT.to_string());
        let computer = Computer::new();
        computer.answers_live();
        for (case, email, organization, record, expected) in [
            ("another", EMAIL, "two", (1.0, "one"), &name),
            ("the same", EMAIL, "ONE", (1.0, "one"), &None),
            ("an old record", EMAIL, "two", (25.0, "one"), &None),
            ("the file names another account", "b@example.invalid", "two", (1.0, "one"), &None),
            ("the file has no organization", EMAIL, "", (1.0, "one"), &None),
        ] {
            computer.signed_in(email, organization, None);
            computer.record(&[(record.0, record.1, 28.0)]);
            let card = computer.read(false, Ok(())).await;
            assert_eq!((used(&card), &card.source_label), (14.0, expected), "{case}");
        }
        // Not signed in, or two Claude Desktops: not known either.
        computer.signed_in(EMAIL, "two", None);
        computer.record(&[(1.0, "one", 28.0)]);
        computer.second_desktop();
        assert_eq!(computer.read(false, Ok(())).await.source_label, None);

        // The read fails: an old number of the same account stays beside a
        // newer one of another organization, and gives way otherwise.
        for (organization, card, label) in [
            ("two", (41.0, RateLimitSource::Cache), &name),
            ("one", (28.0, RateLimitSource::DesktopRecord), &None),
            ("", (28.0, RateLimitSource::DesktopRecord), &None),
        ] {
            let computer = Computer::new();
            computer.record(&[(1.0, "one", 28.0)]);
            computer.signed_in(EMAIL, organization, Some((48.0, 41.0)));
            let failed = computer.read(false, Ok(())).await;
            let (used, source, _) = facts(&failed);
            assert_eq!((used, source), card, "{organization}");
            assert_eq!(failed.source_label.as_ref().filter(|_| source == RateLimitSource::Cache), label.as_ref(), "{organization}");

            // With nothing else, another organization's record still shows.
            computer.signed_in(EMAIL, organization, None);
            *computer.cards.lock().unwrap() = Default::default();
            let (used, source, _) = facts(&computer.read(false, Ok(())).await);
            assert_eq!((used, source), (28.0, RateLimitSource::DesktopRecord), "{organization}");
        }
    }
}
