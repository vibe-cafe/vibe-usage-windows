//! The egress check before a vendor-account read that goes out direct
//! (network-privacy principle, rule 3, workspace AGENTS.md / docs/NETWORK_PRIVACY.md;
//! maintenance plan 「代理与地区风险-修复方案」§3.4, decided by the maintainer
//! 2026-11-24). Same rules as macOS `EgressCheck`.
//!
//! When the live route of the vendor's host is a proxy (the app's own proxy
//! variable, the system proxy, a PAC answer), the request follows it
//! (`system_proxy`) and nothing here runs. When it is direct — no proxy, the
//! bypass list or a PAC `DIRECT`, or a proxy this computer cannot see (TUN, a
//! proxy on the router) — the app first asks the vendor's Cloudflare edge on
//! the same direct route which country it sees: an anonymous
//! `GET https://<host>/cdn-cgi/trace` with no cookie, token or account header,
//! of which only the two-letter `loc=` is read. A country the vendor does not
//! serve, or no answer, pauses the read: nothing carrying the account is sent
//! and the card says why. The next read checks again.
//!
//! The app checks Codex (`chatgpt.com`) and Claude (Anthropic's hosts, all with
//! a trace page). Antigravity is checked by the CLI, which gets the two
//! settings as environment variables (`Settings::cli_environment`).

use std::collections::HashMap;
use std::future::Future;
use std::pin::Pin;
use std::sync::OnceLock;
use std::time::{Duration, Instant};

use reqwest::{StatusCode, Url};
use vibe_core::{EgressRegion, RateLimitLiveFailure};

use crate::system_proxy::Route;

/// Regions the paused vendors (OpenAI, Anthropic, xAI, Google) do not serve
/// and our users may be in.
pub const UNSUPPORTED_REGIONS: [&str; 3] = ["CN", "HK", "MO"];
pub const SUPPORTED_LIFETIME: Duration = Duration::from_secs(600);
pub const PAUSED_LIFETIME: Duration = Duration::from_secs(60);
const TIMEOUT: Duration = Duration::from_secs(5);
const MAX_BODY_BYTES: usize = 4096;

/// The hosts Codex's usage URL may name that are OpenAI's own and have a
/// trace page. A `chatgpt_base_url` pointing elsewhere is a relay the user
/// chose: OpenAI sees the relay, not this computer.
pub const OPENAI_HOSTS: [&str; 2] = ["chatgpt.com", "chat.openai.com"];

/// Why a read was deliberately not sent.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Pause {
    RegionUnsupported(EgressRegion),
    Unconfirmed,
    ProxyNotDetected,
    /// The system, or an `ALL_PROXY` with no HTTP proxy variable beside it,
    /// sends an Anthropic host through a SOCKS proxy and Claude Code has no
    /// HTTP proxy it can use (`ClaudeRoute::SocksUnusable`): it would connect
    /// direct with the user's login (principle rules 1 and 2).
    /// A proxy was detected, so 「没检测到代理时」 does not apply; shown as
    /// 「无法确认网络出口」. Left for what the relay cannot help with
    /// (`relay_routes`).
    SocksUnusable,
    /// The same pause when the SOCKS proxy itself is why (`beyond_relay`):
    /// another port of the proxy client is the way out, so the card says
    /// 「代理无法照着走」 (as on macOS) and what to change.
    ProxyUnsupported,
    /// No route is known for an Anthropic host, and Claude Code's own settings
    /// would send it there direct; or the address of the proxy it follows
    /// cannot be read (`ClaudeRoute::Unresolved`).
    ProxyUnresolved,
}

impl Pause {
    pub fn live_failure(self) -> RateLimitLiveFailure {
        match self {
            Self::RegionUnsupported(region) => RateLimitLiveFailure::EgressRegionUnsupported { region },
            Self::Unconfirmed | Self::SocksUnusable => RateLimitLiveFailure::EgressUnconfirmed,
            Self::ProxyNotDetected => RateLimitLiveFailure::ProxyNotDetected,
            Self::ProxyUnsupported => RateLimitLiveFailure::ProxyUnsupported,
            Self::ProxyUnresolved => RateLimitLiveFailure::ProxyUnresolved,
        }
    }
}

/// Settings → 隐私保护 → 「没检测到代理时」, one of three (the maintainer's
/// wording, 2026-11-25; same as macOS `EgressCheck.Mode`).
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default, serde::Serialize)]
#[serde(rename_all = "camelCase")]
pub enum EgressMode {
    /// 「自动判断（推荐）」, the default: check the egress first.
    #[default]
    Auto,
    /// 「暂停读取」: a direct read always pauses, and no check is sent.
    Pause,
    /// 「照常读取」: no check; a direct read is sent as before.
    Allow,
}

impl EgressMode {
    pub fn settings(self) -> Settings {
        Settings {
            enabled: self != EgressMode::Allow,
            require_proxy: self == EgressMode::Pause,
        }
    }

    /// The two switches of development builds (never released), for a
    /// settings file written before the menu: require-proxy on → 暂停读取,
    /// check off → 照常读取, else the default.
    pub fn from_legacy(object: &serde_json::Map<String, serde_json::Value>) -> Option<Self> {
        if object.contains_key("egressMode") {
            return None;
        }
        let require = object.get("egressRequireLocalProxy").and_then(|v| v.as_bool());
        let enabled = object.get("egressCheckEnabled").and_then(|v| v.as_bool());
        match (require, enabled) {
            (Some(true), _) => Some(EgressMode::Pause),
            (_, Some(false)) => Some(EgressMode::Allow),
            (None, None) => None,
            _ => Some(EgressMode::Auto),
        }
    }
}

impl<'de> serde::Deserialize<'de> for EgressMode {
    /// A value this build does not know falls back to the default instead of
    /// failing the whole settings file.
    fn deserialize<D: serde::Deserializer<'de>>(deserializer: D) -> Result<Self, D::Error> {
        let value = serde_json::Value::deserialize(deserializer)?;
        Ok(match value.as_str() {
            Some("pause") => EgressMode::Pause,
            Some("allow") => EgressMode::Allow,
            _ => EgressMode::Auto,
        })
    }
}

/// What `EgressMode` means for the checks (and, as two variables, for the
/// CLI): `enabled` off only for 「照常读取」, `require_proxy` on only for
/// 「暂停读取」.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct Settings {
    pub enabled: bool,
    pub require_proxy: bool,
}

impl Settings {
    /// The same settings for the CLI, which checks Antigravity itself. Both
    /// are always written out, so a value the user set in their own
    /// environment for the terminal cannot override what Settings shows.
    pub fn cli_environment(self) -> Vec<(&'static str, &'static str)> {
        vec![
            ("VIBE_USAGE_EGRESS_CHECK", if self.enabled { "1" } else { "0" }),
            ("VIBE_USAGE_REQUIRE_PROXY", if self.require_proxy { "1" } else { "0" }),
        ]
    }
}

/// `Err` when a read whose route is direct must not go out: the manual
/// setting, an unsupported country, or no answer. `Ok` when it may (also with
/// the check switched off).
pub async fn require_direct(trace_host: &str, settings: Settings, checker: &Checker) -> Result<(), Pause> {
    if settings.require_proxy {
        return Err(Pause::ProxyNotDetected);
    }
    if !settings.enabled {
        return Ok(());
    }
    match checker.region_through(trace_host).await {
        None => Err(Pause::Unconfirmed),
        Some(region) if UNSUPPORTED_REGIONS.contains(&region.as_str()) => {
            Err(Pause::RegionUnsupported(EgressRegion::from_code(&region)))
        }
        Some(_) => Ok(()),
    }
}

/// Before each Codex account request (every attempt, as the route is read
/// again for each one): checked only when that URL's live route is direct and
/// the URL is OpenAI's own.
pub async fn check_codex(url: &Url, settings: Settings) -> Result<(), Pause> {
    let Some(host) = url.host_str().map(str::to_ascii_lowercase) else {
        return Ok(());
    };
    if !OPENAI_HOSTS.contains(&host.as_str()) {
        return Ok(());
    }
    let target = url.clone();
    let route = tokio::task::spawn_blocking(move || crate::system_proxy::live_route(&target))
        .await
        .unwrap_or(Route::Unresolved);
    if route != Route::Direct {
        return Ok(());
    }
    require_direct(&host, settings, shared()).await
}

/// How Claude Code reaches Anthropic.
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum ClaudeRoute {
    /// Every host it reaches goes through a proxy it can use.
    Proxied,
    /// This host goes direct under any reading of the bypass list: check it.
    Direct(String),
    /// Some host may go direct, but none surely does.
    Unsure,
    /// The system routes a host through SOCKS and Claude Code would not take
    /// an HTTP proxy to it (it has none, or its own bypass list may name that
    /// host), or the only proxy variable set is a SOCKS `ALL_PROXY`, which it
    /// ignores: it would connect direct. Not started, and not checked either:
    /// the anonymous check would go direct past the user's SOCKS proxy.
    SocksUnusable,
    /// The route for a host cannot be worked out (the system's, or the app's
    /// own proxy variable), and Claude Code's own settings may send it there
    /// direct; or the address of the proxy it follows cannot be read. Not
    /// started and not checked either, for the same reason.
    Unresolved,
}

/// How Claude Code reaches Anthropic, judged by the environment it is
/// started with (the app's own proxy variables, or the system proxy for its
/// hosts with the ones a PAC sends direct in `NO_PROXY`, or the fail-closed
/// port) with the proxy keys of its own `settings.json` `env`, then of an
/// organization's managed settings, on top (Claude Code applies those over
/// its environment; a proxy set only in `settings.json` is common). Claude Code
/// follows `HTTPS_PROXY` / `HTTP_PROXY` (either case) and not a SOCKS
/// `ALL_PROXY`. Measured on macOS with 2.1.332 and 2.1.354 (2026-12-23): a
/// `socks5://`, `socks5h://` or `socks4://` value there is spoken to as an
/// HTTP proxy (`CONNECT`), which a client's mixed port answers and a
/// SOCKS-only port does not; a value without a scheme works from the
/// environment and fails to connect from `settings.json`. None of these goes
/// direct, nor did any of 29 addresses written wrong (2026-12-25): it exits
/// with `Invalid proxy URL`, or looks for a proxy by the name it made out. It
/// is not started on one that cannot be read all the same (`Unresolved`): the
/// card can then say so, and nothing rests on how it reads them. With such
/// a proxy a host goes direct only when the bypass list (`NO_PROXY` and
/// `no_proxy` together) names it. How Claude Code reads an entry such as
/// `.api.anthropic.com` or `*.anthropic.com` is not settled (three
/// cross-review rounds read its code differently), so both ways count: a host
/// that may go direct under any reading is not let through unchecked, and the
/// anonymous check goes only to a host that goes direct under every reading,
/// never to one the user's settings may proxy.
///
/// A host the system routes through SOCKS (`routes`, the live system routes of
/// its hosts; when the app's own proxy variables win, only the hosts no route
/// is known for, `system_proxy::routes_to_hold`) is one Claude Code cannot
/// reach that way: it cannot use SOCKS. It reaches such a host through its
/// proxy only when it has an HTTP proxy (another host's HTTP route, the local
/// relay, see `relay_routes`, or its own `settings.json`; only a full `http://`
/// / `https://` URL in `HTTPS_PROXY` / `HTTP_PROXY` counts, the one kind sure
/// to be an HTTP proxy) and its bypass list cannot name that host under any
/// reading. Else it may connect direct with the user's login: `SocksUnusable`,
/// decided before any host is picked for the check, so the check never goes to
/// a host the system sends through SOCKS (Claude Code's own bypass list rules
/// Claude Code only; it gives the app no leave to go past the system's proxy).
/// A host the app's own `NO_PROXY` sends direct has a direct system route, and
/// is checked as such.
///
/// A host no route is known for (`Route::Unresolved`: a PAC that cannot be
/// evaluated, an address that cannot be read) is held the same way: the
/// closed port handed over stops only what goes through a proxy, so when its
/// own bypass list may name that host, or its own settings leave it no proxy,
/// it would connect direct all the same: `Unresolved`.
///
/// With no variable Claude Code follows, a SOCKS `ALL_PROXY` (the app's
/// environment or Claude Code's `settings.json`, vibe-usage-windows#134) is
/// one it ignores: it connects direct (measured as above). That is
/// `SocksUnusable` too, unless the user's bypass list surely sends every host
/// direct. An HTTP `ALL_PROXY` of the app's environment reaches it as
/// `HTTPS_PROXY` (`system_proxy::proxy_variables`). One in its own settings it
/// uses as well (measured as above), but it is not counted here yet: the read
/// is checked as a direct one, at worst a pause it did not need
/// (vibe-usage-app#325). One that cannot be read is `Unresolved`: there Claude
/// Code does not stop, and on `http//127.0.0.1:7890` it went direct.
pub fn claude_route(effective: &HashMap<String, String>, routes: &[(String, Route)]) -> ClaudeRoute {
    let proxy = first(effective, &["https_proxy", "HTTPS_PROXY", "http_proxy", "HTTP_PROXY"]);
    let bypass = ["no_proxy", "NO_PROXY"]
        .iter()
        .filter_map(|name| effective.get(*name).cloned())
        .collect::<Vec<_>>()
        .join(",");
    // Beside a SOCKS system proxy only a full `http://` / `https://` URL
    // counts: Claude Code sends a `socks…://` value or a bare `host:port` to
    // that address too, but the address may be the SOCKS port, which does not
    // speak HTTP, so the card gives the reason instead of a failed read.
    let http_proxy = proxy.is_some_and(|value| {
        let value = value.to_ascii_lowercase();
        value.starts_with("http://") || value.starts_with("https://")
    });
    let hosts = crate::system_proxy::CLAUDE_HOSTS;
    let ignores_socks = proxy.is_none()
        && first(effective, &["all_proxy", "ALL_PROXY"]).is_some_and(|value| value.to_ascii_lowercase().starts_with("socks"));
    let socks_unusable = routes
        .iter()
        .any(|(host, route)| matches!(route, Route::Socks(_)) && (!http_proxy || bypass_possibly(host, &bypass)))
        || (ignores_socks && !hosts.iter().all(|host| bypass_surely(host, &bypass)));
    if socks_unusable {
        return ClaudeRoute::SocksUnusable;
    }
    let past_unresolved = routes
        .iter()
        .any(|(host, route)| *route == Route::Unresolved && (proxy.is_none() || bypass_possibly(host, &bypass)));
    let misread = proxy.or_else(|| first(effective, &["all_proxy", "ALL_PROXY"])).is_some_and(crate::system_proxy::unreadable)
        && !hosts.iter().all(|host| bypass_surely(host, &bypass));
    if past_unresolved || misread {
        return ClaudeRoute::Unresolved;
    }
    if let Some(host) = hosts.iter().find(|host| proxy.is_none() || bypass_surely(host, &bypass)) {
        return ClaudeRoute::Direct(host.to_string());
    }
    if hosts.iter().any(|host| bypass_possibly(host, &bypass)) {
        ClaudeRoute::Unsure
    } else {
        ClaudeRoute::Proxied
    }
}

/// The routes the local relay (`claude_relay`) carries for Claude Code, when
/// without it Claude Code would go direct past a SOCKS proxy
/// (`SocksUnusable`): the system's, or, when `ALL_PROXY` alone names one, that
/// proxy for every host the app's `NO_PROXY` does not send direct. With the
/// relay's variables (`system_proxy::relay_variables`) `claude_route` decides
/// again on these routes. `None` leaves the read paused: a proxy the relay
/// cannot carry (`beyond_relay`), or an HTTP proxy that is there already
/// (Claude Code's own bypass list then names the SOCKS host).
pub fn relay_routes(
    effective: &HashMap<String, String>,
    routes: &[(String, Route)],
    lookup: &impl Fn(&str) -> Option<String>,
) -> Option<Vec<(String, Route)>> {
    if claude_route(effective, routes) != ClaudeRoute::SocksUnusable
        || routes.iter().any(|(_, route)| matches!(route, Route::Http(_)))
        || beyond_relay(effective, routes)
    {
        return None;
    }
    if routes.iter().any(|(_, route)| matches!(route, Route::Socks(_))) {
        return Some(routes.to_vec());
    }
    let socks = Route::Socks(crate::system_proxy::socks5_endpoint(first(effective, &["all_proxy", "ALL_PROXY"])?)?);
    let bypass = ["no_proxy", "NO_PROXY"].iter().filter_map(|name| lookup(name)).find(|list| !list.trim().is_empty());
    let direct = |host: &str| bypass.as_deref().is_some_and(|list| crate::system_proxy::no_proxy_matches(host, list));
    let hosts = crate::system_proxy::CLAUDE_HOSTS;
    Some(hosts.iter().map(|host| (host.to_string(), if direct(host) { Route::Direct } else { socks.clone() })).collect())
}

/// Whether the SOCKS proxy of a `SocksUnusable` read is one the relay cannot
/// carry: SOCKS4, one with a user name or password, or an address that cannot
/// be read. The system's when it names one (only the second shows there), else
/// the one in `ALL_PROXY`.
fn beyond_relay(effective: &HashMap<String, String>, routes: &[(String, Route)]) -> bool {
    if routes.iter().any(|(_, route)| matches!(route, Route::Socks(_))) {
        return routes.iter().any(|(_, route)| matches!(route, Route::Socks(proxy) if proxy.contains('@')));
    }
    first(effective, &["all_proxy", "ALL_PROXY"]).is_some_and(|value| crate::system_proxy::socks5_endpoint(value).is_none())
}

/// The first of these variables that is set.
fn first<'a>(variables: &'a HashMap<String, String>, names: &[&str]) -> Option<&'a str> {
    names.iter().filter_map(|name| variables.get(*name)).map(|value| value.trim()).find(|value| !value.is_empty())
}

/// Entries of a bypass list that concern an https host: no port, or 443.
fn bypass_entries(list: &str) -> Vec<String> {
    list.split(|c: char| c == ',' || c.is_whitespace())
        .filter(|entry| !entry.is_empty())
        .filter_map(|raw| {
            let mut entry = raw.to_ascii_lowercase();
            if !entry.starts_with('[') {
                if let Some(colon) = entry.rfind(':') {
                    if &entry[colon + 1..] != "443" {
                        return None;
                    }
                    entry.truncate(colon);
                }
            }
            (!entry.is_empty()).then_some(entry)
        })
        .collect()
}

/// Bypassed under every reading: `*`, or the host itself.
pub fn bypass_surely(host: &str, list: &str) -> bool {
    let host = host.to_ascii_lowercase();
    bypass_entries(list).iter().any(|entry| entry == "*" || *entry == host)
}

/// Bypassed under some reading: also a domain of it, with or without a
/// leading `.` / `*.`.
pub fn bypass_possibly(host: &str, list: &str) -> bool {
    let host = host.to_ascii_lowercase();
    bypass_entries(list).iter().any(|entry| {
        if entry == "*" {
            return true;
        }
        let domain = entry.strip_prefix("*.").or_else(|| entry.strip_prefix('.')).unwrap_or(entry);
        !domain.is_empty() && (host == domain || host.ends_with(&format!(".{domain}")))
    })
}

pub const PROXY_NAMES: [&str; 8] = [
    "HTTPS_PROXY", "https_proxy", "HTTP_PROXY", "http_proxy", "ALL_PROXY", "all_proxy", "NO_PROXY", "no_proxy",
];

/// Claude Code's settings file as text, as Claude Code reads it: UTF-8 with
/// or without a byte-order mark, or little-endian UTF-16 with one (what
/// Windows PowerShell 5.1 writes).
pub fn settings_text(bytes: &[u8]) -> Option<String> {
    let utf16 = |rest: &[u8], little: bool| {
        let units = rest
            .chunks_exact(2)
            .map(|pair| if little { u16::from_le_bytes([pair[0], pair[1]]) } else { u16::from_be_bytes([pair[0], pair[1]]) })
            .collect::<Vec<_>>();
        String::from_utf16(&units).ok()
    };
    match bytes {
        [0xEF, 0xBB, 0xBF, rest @ ..] => String::from_utf8(rest.to_vec()).ok(),
        [0xFF, 0xFE, rest @ ..] => utf16(rest, true),
        // Claude Code reads anything else as UTF-8 (big-endian UTF-16 too).
        _ => String::from_utf8(bytes.to_vec()).ok(),
    }
}

/// The proxy keys of Claude Code's own `settings.json` `env`
/// (`%CLAUDE_CONFIG_DIR%\settings.json`, else `~\.claude\settings.json`).
/// Only those keys are read; nothing is kept or logged.
pub fn claude_settings_proxy_env() -> HashMap<String, String> {
    std::fs::read(crate::services::diagnostics::claude_settings_file()).map(|bytes| proxy_env_of(&bytes)).unwrap_or_default()
}

/// The proxy keys of these settings' `env`. Windows ignores the case of a
/// variable's name: one in mixed case counts as its upper-case spelling.
fn proxy_env_of(settings: &[u8]) -> HashMap<String, String> {
    let root = settings_text(settings).and_then(|text| serde_json::from_str::<serde_json::Value>(&text).ok());
    let Some(env) = root.as_ref().and_then(|root| root.get("env")?.as_object()) else {
        return HashMap::new();
    };
    let known = |name: &str| PROXY_NAMES.contains(&name);
    env.iter()
        .map(|(name, value)| (if known(name) { name.clone() } else { name.to_ascii_uppercase() }, value))
        .filter_map(|(name, value)| Some((known(&name).then_some(name)?, value.as_str()?.to_string())))
        .collect()
}

/// The proxy variables Claude Code is started with: the inherited ones
/// overlaid by the ones the app adds (`proxy_env`), as `probe_command` does.
pub fn claude_child(inherited: &impl Fn(&str) -> Option<String>, proxy_env: &[(&'static str, String)]) -> HashMap<String, String> {
    let mut child: HashMap<String, String> = PROXY_NAMES
        .iter()
        .filter_map(|name| inherited(name).map(|value| (name.to_string(), value)))
        .collect();
    child.extend(proxy_env.iter().map(|(name, value)| (name.to_string(), value.clone())));
    child
}

/// The proxy variables Claude Code ends up with: its own (the user's
/// `claude_settings_proxy_env`, under an organization's managed ones) over the
/// ones it is started with (`claude_child`). To Windows both spellings of a
/// name are one variable, so its own value takes the place of either: with
/// `HTTPS_PROXY` emptied in its settings, an inherited `https_proxy` must not
/// count as a proxy it still has. Its bypass list replaces the inherited one
/// under the same spelling only; one left under the other spelling is read
/// together with it (`claude_route`), so a host either names is not taken as
/// proxied.
pub fn with_claude_settings(mut child: HashMap<String, String>, claude_env: HashMap<String, String>) -> HashMap<String, String> {
    child.retain(|name, _| name.eq_ignore_ascii_case("NO_PROXY") || !claude_env.keys().any(|own| own.eq_ignore_ascii_case(name)));
    child.extend(claude_env);
    child
}

/// Whether Claude Code with these variables has no route to any of its hosts:
/// the system's could not be worked out and it has no proxy of its own.
pub fn claude_fails_closed(effective: &HashMap<String, String>) -> bool {
    crate::system_proxy::CLAUDE_HOSTS
        .iter()
        .all(|host| crate::system_proxy::fails_closed(&|name| effective.get(name).cloned(), host))
}

/// Before Claude Code is started with the user's login. `effective` holds the
/// proxy variables it ends up with (`with_claude_settings`); `routes` the live
/// routes of its hosts.
pub async fn check_claude(settings: Settings, effective: &HashMap<String, String>, routes: &[(String, Route)]) -> Result<(), Pause> {
    match claude_decision(claude_route(effective, routes), settings, shared()).await {
        // Paused either way; only the reason shown is more exact.
        Err(Pause::SocksUnusable) if beyond_relay(effective, routes) => Err(Pause::ProxyUnsupported),
        decision => decision,
    }
}

async fn claude_decision(route: ClaudeRoute, settings: Settings, checker: &Checker) -> Result<(), Pause> {
    match route {
        ClaudeRoute::Proxied => Ok(()),
        // Under every setting: a proxy was detected, Claude Code just cannot
        // follow it, and nothing (the check included) may go direct past it.
        ClaudeRoute::SocksUnusable => Err(Pause::SocksUnusable),
        ClaudeRoute::Unresolved => Err(Pause::ProxyUnresolved),
        ClaudeRoute::Direct(host) => require_direct(&host, settings, checker).await,
        // It may go direct, but no host is surely direct to check through.
        ClaudeRoute::Unsure if settings.require_proxy => Err(Pause::ProxyNotDetected),
        ClaudeRoute::Unsure if !settings.enabled => Ok(()),
        ClaudeRoute::Unsure => Err(Pause::Unconfirmed),
    }
}

// -- The check itself ----------------------------------------------------------

type FetchRegion = Box<dyn Fn(String) -> Pin<Box<dyn Future<Output = Option<String>> + Send>> + Send + Sync>;

struct Entry {
    region: Option<String>,
    checked_at: Instant,
    network: String,
}

/// Answers per host, valid for one network (`network_fingerprint`): a
/// supported country for 10 minutes, anything that pauses for 1 minute, so a
/// proxy turned back on is seen by the next read. The lock is held across a
/// check, so callers arriving meanwhile share its answer.
pub struct Checker {
    entries: tokio::sync::Mutex<HashMap<String, Entry>>,
    fetch: FetchRegion,
    fingerprint: Box<dyn Fn() -> String + Send + Sync>,
    now: Box<dyn Fn() -> Instant + Send + Sync>,
}

impl Checker {
    pub fn new(
        fetch: FetchRegion,
        fingerprint: Box<dyn Fn() -> String + Send + Sync>,
        now: Box<dyn Fn() -> Instant + Send + Sync>,
    ) -> Self {
        Self {
            entries: tokio::sync::Mutex::new(HashMap::new()),
            fetch,
            fingerprint,
            now,
        }
    }

    pub async fn region_through(&self, host: &str) -> Option<String> {
        let mut entries = self.entries.lock().await;
        let network = (self.fingerprint)();
        if let Some(entry) = entries.get(host) {
            let supported = entry
                .region
                .as_deref()
                .is_some_and(|region| !UNSUPPORTED_REGIONS.contains(&region));
            let lifetime = if supported { SUPPORTED_LIFETIME } else { PAUSED_LIFETIME };
            if entry.network == network && (self.now)().saturating_duration_since(entry.checked_at) < lifetime {
                return entry.region.clone();
            }
        }
        let region = (self.fetch)(host.to_string()).await;
        entries.insert(
            host.to_string(),
            Entry { region: region.clone(), checked_at: (self.now)(), network },
        );
        region
    }
}

fn shared() -> &'static Checker {
    static CHECKER: OnceLock<Checker> = OnceLock::new();
    CHECKER.get_or_init(|| {
        Checker::new(
            Box::new(|host| Box::pin(fetch_region(host))),
            Box::new(network_fingerprint),
            Box::new(Instant::now),
        )
    })
}

/// The two-letter country in a trace body, or `None` (unknown `XX`, Tor's
/// `T1`, absent).
pub fn trace_region(body: &str) -> Option<String> {
    let line = body.lines().find(|line| line.starts_with("loc="))?;
    let value = line["loc=".len()..].trim().to_ascii_uppercase();
    (value.len() == 2 && value.bytes().all(|byte| byte.is_ascii_uppercase()) && value != "XX").then_some(value)
}

/// One anonymous trace request, direct: a client with every proxy off (the
/// environment's and the system's), no cookie store (reqwest keeps none
/// without its `cookies` feature), no redirect followed, 5 s, at most 4 KiB.
async fn fetch_region(host: String) -> Option<String> {
    #[cfg(debug_assertions)]
    if let Ok(forced) = std::env::var("VIBE_USAGE_EGRESS_TEST_REGION") {
        // UI acceptance builds: show a paused card without a network request.
        return (forced != "none").then_some(forced);
    }
    let client = reqwest::Client::builder()
        .no_proxy()
        .redirect(reqwest::redirect::Policy::none())
        .timeout(TIMEOUT)
        .build()
        .ok()?;
    let mut response = client
        .get(format!("https://{host}/cdn-cgi/trace"))
        .header("Accept", "text/plain")
        .send()
        .await
        .ok()?;
    if response.status() != StatusCode::OK {
        return None;
    }
    let mut body = Vec::new();
    while let Some(chunk) = response.chunk().await.ok()? {
        body.extend_from_slice(&chunk);
        if body.len() > MAX_BODY_BYTES {
            return None;
        }
    }
    trace_region(&String::from_utf8_lossy(&body))
}

/// The computer's network addresses, hashed: joining another network or a
/// TUN adapter (Wintun, TAP) coming or going changes it, and with it every
/// cached answer. Loopback and IPv6 link-local addresses are left out.
pub fn network_fingerprint() -> String {
    fingerprint(adapter_addresses())
}

pub fn fingerprint(mut entries: Vec<String>) -> String {
    use sha2::{Digest, Sha256};
    entries.sort();
    let digest = Sha256::digest(entries.join("\n").as_bytes());
    digest.iter().take(8).map(|byte| format!("{byte:02x}")).collect()
}

#[cfg(windows)]
fn adapter_addresses() -> Vec<String> {
    use windows_sys::Win32::NetworkManagement::IpHelper::{
        GetAdaptersAddresses, GAA_FLAG_SKIP_ANYCAST, GAA_FLAG_SKIP_DNS_SERVER, GAA_FLAG_SKIP_FRIENDLY_NAME,
        GAA_FLAG_SKIP_MULTICAST, IF_TYPE_SOFTWARE_LOOPBACK, IP_ADAPTER_ADDRESSES_LH,
    };
    use windows_sys::Win32::NetworkManagement::Ndis::IfOperStatusUp;
    use windows_sys::Win32::Networking::WinSock::{AF_INET, AF_INET6, AF_UNSPEC, SOCKADDR_IN, SOCKADDR_IN6};

    const ERROR_BUFFER_OVERFLOW: u32 = 111;
    let flags = GAA_FLAG_SKIP_ANYCAST | GAA_FLAG_SKIP_MULTICAST | GAA_FLAG_SKIP_DNS_SERVER | GAA_FLAG_SKIP_FRIENDLY_NAME;
    let mut size: u32 = 16 * 1024;
    let mut buffer: Vec<u64> = Vec::new();
    let mut ok = false;
    for _ in 0..3 {
        // u64 elements keep the buffer aligned for the structures inside.
        buffer = vec![0u64; (size as usize).div_ceil(8)];
        let result = unsafe {
            GetAdaptersAddresses(
                AF_UNSPEC as u32,
                flags,
                std::ptr::null(),
                buffer.as_mut_ptr() as *mut IP_ADAPTER_ADDRESSES_LH,
                &mut size,
            )
        };
        if result == 0 {
            ok = true;
            break;
        }
        if result != ERROR_BUFFER_OVERFLOW {
            break;
        }
    }
    let mut entries = Vec::new();
    if !ok {
        return entries;
    }
    let mut adapter = buffer.as_ptr() as *const IP_ADAPTER_ADDRESSES_LH;
    while !adapter.is_null() {
        let current = unsafe { &*adapter };
        if current.OperStatus == IfOperStatusUp && current.IfType != IF_TYPE_SOFTWARE_LOOPBACK {
            let mut unicast = current.FirstUnicastAddress;
            while !unicast.is_null() {
                let address = unsafe { &*unicast };
                let sockaddr = address.Address.lpSockaddr;
                if !sockaddr.is_null() {
                    let family = unsafe { (*sockaddr).sa_family };
                    let text = if family == AF_INET {
                        let v4 = unsafe { &*(sockaddr as *const SOCKADDR_IN) };
                        let raw = unsafe { v4.sin_addr.S_un.S_addr };
                        Some(std::net::Ipv4Addr::from(raw.to_ne_bytes()).to_string())
                    } else if family == AF_INET6 {
                        let v6 = unsafe { &*(sockaddr as *const SOCKADDR_IN6) };
                        let ip = std::net::Ipv6Addr::from(unsafe { v6.sin6_addr.u.Byte });
                        ((ip.segments()[0] & 0xffc0) != 0xfe80).then(|| ip.to_string())
                    } else {
                        None
                    };
                    if let Some(text) = text {
                        entries.push(format!("{}|{family}|{text}", current.IfType));
                    }
                }
                unicast = address.Next;
            }
        }
        adapter = current.Next;
    }
    entries
}

/// Development and test builds on other systems: no interfaces read, so only
/// the lifetimes apply.
#[cfg(not(windows))]
fn adapter_addresses() -> Vec<String> {
    Vec::new()
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::sync::{Arc, Mutex};

    struct Script {
        answer: Mutex<Option<String>>,
        calls: Mutex<Vec<String>>,
        network: Mutex<String>,
        clock: Mutex<Instant>,
    }

    fn scripted(answer: Option<&str>) -> (Arc<Script>, Checker) {
        let script = Arc::new(Script {
            answer: Mutex::new(answer.map(str::to_string)),
            calls: Mutex::new(Vec::new()),
            network: Mutex::new("net-a".into()),
            clock: Mutex::new(Instant::now()),
        });
        let (fetch, network, clock) = (script.clone(), script.clone(), script.clone());
        let checker = Checker::new(
            Box::new(move |host| {
                let script = fetch.clone();
                Box::pin(async move {
                    script.calls.lock().unwrap().push(host);
                    script.answer.lock().unwrap().clone()
                })
            }),
            Box::new(move || network.network.lock().unwrap().clone()),
            Box::new(move || *clock.clock.lock().unwrap()),
        );
        (script, checker)
    }

    const ON: Settings = Settings { enabled: true, require_proxy: false };

    #[test]
    fn the_menu_is_one_value_and_the_old_switches_map_onto_it() {
        assert_eq!(EgressMode::default(), EgressMode::Auto);
        assert_eq!(EgressMode::Auto.settings(), Settings { enabled: true, require_proxy: false });
        assert_eq!(EgressMode::Pause.settings(), Settings { enabled: true, require_proxy: true });
        assert_eq!(EgressMode::Allow.settings(), Settings { enabled: false, require_proxy: false });
        assert_eq!(serde_json::to_value(EgressMode::Pause).unwrap(), serde_json::json!("pause"));
        for (raw, mode) in [("\"auto\"", EgressMode::Auto), ("\"pause\"", EgressMode::Pause), ("\"allow\"", EgressMode::Allow),
            ("\"somethingNew\"", EgressMode::Auto), ("true", EgressMode::Auto), ("null", EgressMode::Auto)] {
            assert_eq!(serde_json::from_str::<EgressMode>(raw).unwrap(), mode, "{raw}");
        }
        let object = |json: serde_json::Value| json.as_object().unwrap().clone();
        assert_eq!(EgressMode::from_legacy(&object(serde_json::json!({}))), None);
        assert_eq!(EgressMode::from_legacy(&object(serde_json::json!({"egressCheckEnabled": false}))), Some(EgressMode::Allow));
        assert_eq!(
            EgressMode::from_legacy(&object(serde_json::json!({"egressCheckEnabled": false, "egressRequireLocalProxy": true}))),
            Some(EgressMode::Pause)
        );
        assert_eq!(
            EgressMode::from_legacy(&object(serde_json::json!({"egressCheckEnabled": true, "egressRequireLocalProxy": false}))),
            Some(EgressMode::Auto)
        );
        // Once the menu has been saved, its value wins.
        assert_eq!(
            EgressMode::from_legacy(&object(serde_json::json!({"egressMode": "allow", "egressRequireLocalProxy": true}))),
            None
        );
        // An unknown value keeps every other setting.
        let settings: crate::state::AppSettings =
            serde_json::from_str(r#"{"showTokensInTray": true, "egressMode": "somethingNew"}"#).unwrap();
        assert!(settings.show_tokens_in_tray);
        assert_eq!(settings.egress_mode, EgressMode::Auto);
    }

    #[test]
    fn trace_region_reads_only_a_two_letter_loc_line() {
        assert_eq!(trace_region("fl=1\nh=chatgpt.com\nip=203.0.113.9\nloc=US\ntls=TLSv1.3\n").as_deref(), Some("US"));
        assert_eq!(trace_region("loc=cn\r\n").as_deref(), Some("CN"));
        assert_eq!(trace_region("loc=XX\n"), None);
        assert_eq!(trace_region("loc=T1\n"), None);
        assert_eq!(trace_region("loc=USA\n"), None);
        assert_eq!(trace_region("colo=HKG\n"), None);
        assert_eq!(trace_region(""), None);
    }

    #[tokio::test]
    async fn a_direct_read_pauses_on_an_unsupported_or_unknown_egress() {
        for (answer, expected) in [
            (Some("US"), Ok(())),
            (Some("SG"), Ok(())),
            (Some("CN"), Err(Pause::RegionUnsupported(EgressRegion::CN))),
            (Some("HK"), Err(Pause::RegionUnsupported(EgressRegion::HK))),
            (Some("MO"), Err(Pause::RegionUnsupported(EgressRegion::MO))),
            (None, Err(Pause::Unconfirmed)),
        ] {
            let (script, checker) = scripted(answer);
            assert_eq!(require_direct("chatgpt.com", ON, &checker).await, expected, "{answer:?}");
            assert_eq!(*script.calls.lock().unwrap(), vec!["chatgpt.com".to_string()]);
        }
    }

    #[tokio::test]
    async fn the_two_settings_decide_without_a_check() {
        let (script, checker) = scripted(Some("CN"));
        let off = Settings { enabled: false, require_proxy: false };
        assert_eq!(require_direct("chatgpt.com", off, &checker).await, Ok(()));
        let manual = Settings { enabled: true, require_proxy: true };
        assert_eq!(require_direct("chatgpt.com", manual, &checker).await, Err(Pause::ProxyNotDetected));
        assert!(script.calls.lock().unwrap().is_empty());
        assert_eq!(
            off.cli_environment(),
            vec![("VIBE_USAGE_EGRESS_CHECK", "0"), ("VIBE_USAGE_REQUIRE_PROXY", "0")]
        );
        assert_eq!(
            manual.cli_environment(),
            vec![("VIBE_USAGE_EGRESS_CHECK", "1"), ("VIBE_USAGE_REQUIRE_PROXY", "1")]
        );
        assert_eq!(
            ON.cli_environment(),
            vec![("VIBE_USAGE_EGRESS_CHECK", "1"), ("VIBE_USAGE_REQUIRE_PROXY", "0")]
        );
    }

    #[tokio::test]
    async fn answers_are_kept_per_network_ten_minutes_when_supported_one_minute_otherwise() {
        let (script, checker) = scripted(Some("US"));
        let start = *script.clock.lock().unwrap();
        let at = |minutes: f64| *script.clock.lock().unwrap() = start + Duration::from_secs_f64(minutes * 60.0);
        let calls = || script.calls.lock().unwrap().len();

        assert_eq!(checker.region_through("chatgpt.com").await.as_deref(), Some("US"));
        at(9.9);
        assert_eq!(checker.region_through("chatgpt.com").await.as_deref(), Some("US"));
        assert_eq!(calls(), 1);
        // Another network (Wi-Fi switched, TUN adapter gone) asks again.
        *script.answer.lock().unwrap() = Some("CN".into());
        *script.network.lock().unwrap() = "net-b".into();
        assert_eq!(checker.region_through("chatgpt.com").await.as_deref(), Some("CN"));
        assert_eq!(calls(), 2);
        at(10.4);
        assert_eq!(checker.region_through("chatgpt.com").await.as_deref(), Some("CN"));
        assert_eq!(calls(), 2);
        // A paused answer lasts a minute: a proxy turned on is seen soon.
        *script.answer.lock().unwrap() = Some("US".into());
        at(11.0);
        assert_eq!(checker.region_through("chatgpt.com").await.as_deref(), Some("US"));
        assert_eq!(calls(), 3);
        at(21.5);
        assert_eq!(checker.region_through("chatgpt.com").await.as_deref(), Some("US"));
        assert_eq!(calls(), 4);
        assert_eq!(checker.region_through("api.anthropic.com").await.as_deref(), Some("US"));
        assert_eq!(script.calls.lock().unwrap().last().map(String::as_str), Some("api.anthropic.com"));
    }

    #[test]
    fn claude_is_judged_by_the_environment_it_really_gets() {
        let env = |pairs: &[(&str, &str)]| pairs.iter().map(|(k, v)| (k.to_string(), v.to_string())).collect::<HashMap<_, _>>();
        let proxy = "http://127.0.0.1:7890";
        let none: Vec<(String, Route)> = Vec::new();
        let direct = |host: &str| ClaudeRoute::Direct(host.to_string());
        assert_eq!(claude_route(&env(&[]), &none), direct("api.anthropic.com"));
        assert_eq!(claude_route(&env(&[("HTTPS_PROXY", proxy)]), &none), ClaudeRoute::Proxied);
        assert_eq!(claude_route(&env(&[("http_proxy", proxy)]), &none), ClaudeRoute::Proxied);
        // Claude Code ignores ALL_PROXY: it would go direct past the proxy the
        // user named. In HTTPS_PROXY it speaks HTTP to a SOCKS address.
        assert_eq!(claude_route(&env(&[("ALL_PROXY", "socks5://127.0.0.1:7891")]), &none), ClaudeRoute::SocksUnusable);
        assert_eq!(claude_route(&env(&[("HTTPS_PROXY", " SOCKS5H://127.0.0.1:7891 ")]), &none), ClaudeRoute::Proxied);
        // A host a PAC sends direct, added to NO_PROXY when Claude is started,
        // stays direct under a proxy from Claude's own settings.
        assert_eq!(
            claude_route(&env(&[("NO_PROXY", "localhost,127.0.0.1,::1,claude.ai"), ("HTTPS_PROXY", proxy)]), &none),
            direct("claude.ai")
        );
        // Both spellings of the list count together.
        assert_eq!(
            claude_route(&env(&[("HTTPS_PROXY", proxy), ("no_proxy", "localhost"), ("NO_PROXY", "api.anthropic.com")]), &none),
            direct("api.anthropic.com")
        );
        // Entries read differently by different runtimes: unsure, no check.
        for entry in [".api.anthropic.com", "*.anthropic.com", ".anthropic.com", "anthropic.com"] {
            assert_eq!(claude_route(&env(&[("HTTPS_PROXY", proxy), ("NO_PROXY", entry)]), &none), ClaudeRoute::Unsure, "{entry}");
        }
        assert_eq!(claude_route(&env(&[("HTTPS_PROXY", proxy), ("NO_PROXY", "api.anthropic.com:8443")]), &none), ClaudeRoute::Proxied);
        assert_eq!(claude_route(&env(&[("HTTPS_PROXY", proxy), ("NO_PROXY", "*")]), &none), direct("api.anthropic.com"));
        // SOCKS hosts: no proxy Claude Code can use, so it is not started,
        // and not checked either, so the anonymous check never bypasses that
        // proxy. A `socks5://` value in its proxy variables does not count.
        let socks = crate::system_proxy::CLAUDE_HOSTS
            .iter()
            .map(|host| (host.to_string(), Route::Socks("127.0.0.1:7891".into())))
            .collect::<Vec<_>>();
        assert_eq!(claude_route(&env(&[]), &socks), ClaudeRoute::SocksUnusable);
        assert_eq!(claude_route(&env(&[("HTTPS_PROXY", "socks5://127.0.0.1:7891")]), &socks), ClaudeRoute::SocksUnusable);
        assert_eq!(claude_route(&env(&[("https_proxy", " SOCKS5H://127.0.0.1:7891 ")]), &socks), ClaudeRoute::SocksUnusable);
        assert_eq!(claude_route(&env(&[("HTTP_PROXY", "127.0.0.1:7890")]), &socks), ClaudeRoute::SocksUnusable);
        assert_eq!(claude_route(&env(&[("HTTPS_PROXY", proxy)]), &socks), ClaudeRoute::Proxied);
        assert_eq!(claude_route(&env(&[("HTTPS_PROXY", "https://proxy.example:8443")]), &socks), ClaudeRoute::Proxied);
        assert!(bypass_surely("api.anthropic.com", "localhost, api.anthropic.com:443"));
        assert!(!bypass_surely("api.anthropic.com", ".anthropic.com"));
        assert!(bypass_possibly("api.anthropic.com", "anthropic.com"));
        assert!(bypass_possibly("api.anthropic.com", "*.anthropic.com"));
        assert!(bypass_possibly("api.anthropic.com", ".api.anthropic.com"));
        assert!(!bypass_possibly("api.anthropic.com", ".anthropic.com:8443"));
        assert!(!bypass_possibly("api.anthropic.com", ".notanthropic.com"));
    }

    /// What `claude_usage::fetch` hands Claude Code, built the same way: the
    /// system routes of its hosts (`settings`, with `pac` answering per host
    /// as WinHTTP does), the variables the app adds for them on top of the
    /// inherited ones, then the proxy keys of Claude Code's own `settings.json`.
    fn launched(
        settings: &crate::system_proxy::ProxySettings,
        pac: &dyn Fn(&str) -> Option<String>,
        inherited: &[(&str, &str)],
        claude_settings: &[(&str, &str)],
    ) -> ClaudeRoute {
        let lookup = |name: &str| inherited.iter().find(|(key, _)| *key == name).map(|(_, value)| value.to_string());
        let routes = crate::system_proxy::routes_to_hold(&crate::system_proxy::CLAUDE_HOSTS, &lookup, |urls| {
            urls.iter()
                .map(|url| {
                    let route = crate::system_proxy::route_for(url, settings, &lookup, &|_, target| {
                        pac(Url::parse(target).unwrap().host_str().unwrap())
                    });
                    (url.host_str().unwrap().to_string(), route)
                })
                .collect()
        });
        let proxy_env = crate::system_proxy::proxy_variables(&routes, &lookup, false, false);
        let own = claude_settings.iter().map(|(key, value)| (key.to_string(), value.to_string())).collect();
        claude_route(&with_claude_settings(claude_child(&lookup, &proxy_env), own), &routes)
    }

    fn manual(server: &str, bypass: Option<&str>) -> crate::system_proxy::ProxySettings {
        crate::system_proxy::ProxySettings {
            proxy_enable: true,
            proxy_server: Some(server.into()),
            proxy_override: bypass.map(str::to_string),
            auto_config_url: None,
        }
    }

    fn pac_only() -> crate::system_proxy::ProxySettings {
        crate::system_proxy::ProxySettings {
            auto_config_url: Some("http://127.0.0.1:33331/pac".into()),
            ..Default::default()
        }
    }

    fn no_pac(_: &str) -> Option<String> {
        panic!("no PAC configured")
    }

    /// The gap this closes: with a SOCKS-only system proxy Claude Code got
    /// no proxy at all and was let through as "proxied", so it reached
    /// Anthropic direct with the user's login.
    #[test]
    fn a_socks_only_system_proxy_never_lets_claude_go_direct() {
        // Manual proxy, SOCKS only, in each spelling the registry may hold;
        // a host the bypass list sends direct does not change it.
        for server in ["socks=127.0.0.1:7891", "socks5://127.0.0.1:7891", "SOCKS=127.0.0.1:7891"] {
            assert_eq!(launched(&manual(server, None), &no_pac, &[], &[]), ClaudeRoute::SocksUnusable, "{server}");
        }
        assert_eq!(
            launched(&manual("socks=127.0.0.1:7891", Some("claude.ai;<local>")), &no_pac, &[], &[]),
            ClaudeRoute::SocksUnusable
        );
        // PAC answering SOCKS (WinHTTP's `socks=` form), for every host or
        // for one with the others DIRECT (before: those were checked and
        // Claude Code started with no proxy).
        assert_eq!(launched(&pac_only(), &|_| Some("socks=127.0.0.1:7891".into()), &[], &[]), ClaudeRoute::SocksUnusable);
        let one_socks = |host: &str| Some(if host == "api.anthropic.com" { "socks=127.0.0.1:7891".into() } else { String::new() });
        assert_eq!(launched(&pac_only(), &one_socks, &[], &[]), ClaudeRoute::SocksUnusable);
        // Claude Code's own settings: an HTTP proxy there is a way through; a
        // SOCKS address, which may be the port the system names, or only a
        // bypass list, is not taken as one.
        let socks = manual("socks=127.0.0.1:7891", None);
        assert_eq!(launched(&socks, &no_pac, &[], &[("HTTPS_PROXY", "http://127.0.0.1:7890")]), ClaudeRoute::Proxied);
        assert_eq!(
            launched(&socks, &no_pac, &[], &[("HTTPS_PROXY", "socks5://127.0.0.1:7891")]),
            ClaudeRoute::SocksUnusable
        );
        // An address copied without its scheme: from its settings Claude Code
        // fails to connect through it, so it is no way through either.
        assert_eq!(launched(&socks, &no_pac, &[], &[("HTTP_PROXY", "127.0.0.1:7890")]), ClaudeRoute::SocksUnusable);
        assert_eq!(launched(&socks, &no_pac, &[], &[("HTTP_PROXY", "http://127.0.0.1:7890")]), ClaudeRoute::Proxied);
        assert_eq!(launched(&socks, &no_pac, &[], &[("NO_PROXY", "localhost")]), ClaudeRoute::SocksUnusable);
        // The app's own proxy variables win over the system's, as before.
        assert_eq!(launched(&socks, &no_pac, &[("HTTPS_PROXY", "http://127.0.0.1:7890")], &[]), ClaudeRoute::Proxied);
    }

    /// vibe-usage-windows#134: with only a SOCKS `ALL_PROXY` the read was
    /// checked direct, then Claude Code, which ignores that variable, went
    /// direct with the user's login. The app's own requests do follow it
    /// (`route_for`).
    #[test]
    fn a_socks_all_proxy_alone_never_lets_claude_go_direct() {
        let none = crate::system_proxy::ProxySettings::default();
        let (socks, http) = ("socks5://127.0.0.1:7891", "http://127.0.0.1:7890");
        let app = |inherited: &[(&str, &str)]| launched(&none, &no_pac, inherited, &[]);
        let own = |claude_settings: &[(&str, &str)]| launched(&none, &no_pac, &[], claude_settings);
        let direct = || ClaudeRoute::Direct("api.anthropic.com".into());
        for name in ["ALL_PROXY", "all_proxy"] {
            for value in [socks, "socks5h://127.0.0.1:7891", " SOCKS4://127.0.0.1:7891 "] {
                assert_eq!(app(&[(name, value)]), ClaudeRoute::SocksUnusable, "{name}={value}");
                assert_eq!(own(&[(name, value)]), ClaudeRoute::SocksUnusable, "settings {name}={value}");
            }
        }
        // An HTTP ALL_PROXY: the app hands its own to Claude Code as
        // HTTPS_PROXY. One in Claude Code's settings is not counted yet: checked
        // as a direct read (vibe-usage-app#325).
        assert_eq!(app(&[("ALL_PROXY", http)]), ClaudeRoute::Proxied);
        assert_eq!(own(&[("ALL_PROXY", http)]), direct());
        // Every host surely direct by the user's own bypass list, with or
        // without the port: checked as any direct read. Else paused.
        for list in ["*", "api.anthropic.com,platform.claude.com,claude.ai", "api.anthropic.com:443 platform.claude.com:443 claude.ai:443"] {
            assert_eq!(app(&[("ALL_PROXY", socks), ("NO_PROXY", list)]), direct(), "{list}");
        }
        for list in [
            "api.anthropic.com",
            "api.anthropic.com:8443,platform.claude.com:8443,claude.ai:8443",
            ".anthropic.com,.claude.com,.claude.ai",
            ".anthropic.com,.claude.com,claude.ai",
        ] {
            assert_eq!(app(&[("ALL_PROXY", socks), ("NO_PROXY", list)]), ClaudeRoute::SocksUnusable, "{list}");
        }
        // The system's HTTP proxy, or one of Claude Code's own, is followed;
        // the system's not beside the app's own ALL_PROXY, which wins over it.
        let system = manual("127.0.0.1:7890", None);
        assert_eq!(launched(&system, &no_pac, &[], &[("ALL_PROXY", socks)]), ClaudeRoute::Proxied);
        assert_eq!(launched(&system, &no_pac, &[("ALL_PROXY", socks)], &[]), ClaudeRoute::SocksUnusable);
        assert_eq!(launched(&none, &no_pac, &[("ALL_PROXY", socks)], &[("HTTPS_PROXY", http)]), ClaudeRoute::Proxied);
    }

    /// Claude Code speaks HTTP to whatever `HTTPS_PROXY` / `HTTP_PROXY` names
    /// (measured, see `claude_route`), so a SOCKS address there, common with a
    /// client's mixed port, keeps the read as it was: started, not checked.
    #[test]
    fn a_socks_address_in_the_variables_claude_reads_still_reads() {
        let none = crate::system_proxy::ProxySettings::default();
        for name in ["HTTPS_PROXY", "https_proxy", "HTTP_PROXY", "http_proxy"] {
            for value in ["http://127.0.0.1:7890", "127.0.0.1:7890", "socks5://127.0.0.1:7890", "socks5h://127.0.0.1:7890", "SOCKS4://127.0.0.1:7890"] {
                let set = [(name, value)];
                assert_eq!(launched(&none, &no_pac, &set, &[]), ClaudeRoute::Proxied, "{name}={value}");
                assert_eq!(launched(&none, &no_pac, &[], &set), ClaudeRoute::Proxied, "settings {name}={value}");
                // Beside the SOCKS ALL_PROXY proxy clients offer to copy.
                let beside = [(name, value), ("ALL_PROXY", "socks5://127.0.0.1:7890")];
                assert_eq!(launched(&none, &no_pac, &beside, &[]), ClaudeRoute::Proxied, "{name}={value}, ALL_PROXY");
            }
        }
    }

    /// Windows answers for a variable under either spelling, so both are
    /// inherited; the one in Claude Code's settings replaces both.
    #[test]
    fn a_proxy_emptied_in_claude_settings_is_gone_under_both_spellings() {
        let http = "http://127.0.0.1:7890";
        let inherited = [("HTTPS_PROXY", http), ("https_proxy", http)];
        for name in ["HTTPS_PROXY", "https_proxy"] {
            assert_eq!(
                launched(&Default::default(), &no_pac, &inherited, &[(name, "")]),
                ClaudeRoute::Direct("api.anthropic.com".into()),
                "{name}"
            );
        }
    }

    #[test]
    fn http_next_to_socks_gives_claude_the_http_proxy() {
        // A per-protocol list: https takes the HTTP entry, SOCKS is unused.
        assert_eq!(
            launched(&manual("http=127.0.0.1:7890;socks=127.0.0.1:7891", None), &no_pac, &[], &[]),
            ClaudeRoute::Proxied
        );
        // A PAC answering SOCKS for one host and HTTP for the others: Claude
        // Code has one proxy for all, the HTTP one (as on macOS).
        let mixed = |host: &str| {
            let answer = if host == "api.anthropic.com" { "socks=127.0.0.1:7891" } else { "127.0.0.1:7890" };
            Some(answer.to_string())
        };
        assert_eq!(launched(&pac_only(), &mixed, &[], &[]), ClaudeRoute::Proxied);
        // Its bypass list naming a host the system routes over HTTP reads as
        // before: surely direct, so that host is checked.
        assert_eq!(
            launched(&pac_only(), &mixed, &[], &[("NO_PROXY", "claude.ai")]),
            ClaudeRoute::Direct("claude.ai".into())
        );
        // Naming the SOCKS host, under any reading: Claude Code would go
        // direct past the system's SOCKS proxy, and so would the check.
        for (name, list) in [("NO_PROXY", "api.anthropic.com"), ("no_proxy", ".anthropic.com"), ("NO_PROXY", "*")] {
            assert_eq!(launched(&pac_only(), &mixed, &[], &[(name, list)]), ClaudeRoute::SocksUnusable, "{name}={list}");
        }
    }

    #[test]
    fn no_proxy_beside_a_socks_system_proxy() {
        let socks = manual("socks=127.0.0.1:7891", None);
        // The app's NO_PROXY decides the system routes. Every Claude host
        // bypassed: the user's own direct rule, checked as any direct read.
        for list in ["*", "api.anthropic.com,platform.claude.com,claude.ai", "api.anthropic.com platform.claude.com claude.ai"] {
            for name in ["NO_PROXY", "no_proxy"] {
                assert_eq!(
                    launched(&socks, &no_pac, &[(name, list)], &[]),
                    ClaudeRoute::Direct("api.anthropic.com".into()),
                    "{name}={list}"
                );
            }
        }
        // Any Claude host left on SOCKS: paused. A domain entry covers its
        // subdomains only, a bare one that host only, a port entry nothing.
        for list in [".anthropic.com", "*.anthropic.com", "anthropic.com", "api.anthropic.com", "api.anthropic.com:443", "claude.ai"] {
            assert_eq!(launched(&socks, &no_pac, &[("NO_PROXY", list)], &[]), ClaudeRoute::SocksUnusable, "{list}");
        }
        // Claude Code's own NO_PROXY, beside its own HTTP proxy, naming a host
        // the system sends through SOCKS (surely or possibly): paused, never
        // checked. An entry for another port names nothing here.
        let own = |list: &'static str| [("HTTPS_PROXY", "http://127.0.0.1:7890"), ("NO_PROXY", list)];
        for list in ["*", "claude.ai", "api.anthropic.com:443", ".anthropic.com", "*.anthropic.com", "anthropic.com", ".api.anthropic.com"] {
            assert_eq!(launched(&socks, &no_pac, &[], &own(list)), ClaudeRoute::SocksUnusable, "{list}");
        }
        assert_eq!(launched(&socks, &no_pac, &[], &own("api.anthropic.com:8443")), ClaudeRoute::Proxied);
        assert_eq!(launched(&socks, &no_pac, &[], &own("localhost")), ClaudeRoute::Proxied);
    }

    /// From the system settings to the decision: every one of these pauses
    /// under each of the three settings, and no check is sent.
    #[tokio::test]
    async fn socks_combinations_pause_end_to_end_without_a_check() {
        let socks = manual("socks=127.0.0.1:7891", None);
        let mixed = |host: &str| {
            let answer = if host == "api.anthropic.com" { "socks=127.0.0.1:7891" } else { "127.0.0.1:7890" };
            Some(answer.to_string())
        };
        let http = [("HTTPS_PROXY", "http://127.0.0.1:7890")];
        let routes = [
            launched(&socks, &no_pac, &[], &[]),
            launched(&manual("socks=127.0.0.1:7891", Some("claude.ai")), &no_pac, &[], &[]),
            launched(&pac_only(), &|_| Some("socks=127.0.0.1:7891".into()), &[], &[]),
            launched(&socks, &no_pac, &[("NO_PROXY", ".anthropic.com")], &[]),
            launched(&socks, &no_pac, &[], &[http[0], ("NO_PROXY", "*")]),
            launched(&socks, &no_pac, &[], &[http[0], ("NO_PROXY", "api.anthropic.com")]),
            launched(&socks, &no_pac, &[], &[http[0], ("no_proxy", "*.anthropic.com")]),
            launched(&pac_only(), &mixed, &[], &[("NO_PROXY", "api.anthropic.com")]),
            launched(&socks, &no_pac, &[], &[("HTTPS_PROXY", "127.0.0.1:7890")]),
            launched(&Default::default(), &no_pac, &[("ALL_PROXY", "socks5://127.0.0.1:7891")], &[]),
            launched(&Default::default(), &no_pac, &[], &[("ALL_PROXY", "socks5://127.0.0.1:7891")]),
            launched(&Default::default(), &no_pac, &[("ALL_PROXY", "socks5://127.0.0.1:7891"), ("NO_PROXY", "claude.ai")], &[]),
        ];
        let (script, checker) = scripted(Some("US"));
        for (index, route) in routes.into_iter().enumerate() {
            for settings in [EgressMode::Auto, EgressMode::Pause, EgressMode::Allow].map(EgressMode::settings) {
                assert_eq!(
                    claude_decision(route.clone(), settings, &checker).await,
                    Err(Pause::SocksUnusable),
                    "case {index}, {settings:?}"
                );
            }
        }
        assert!(script.calls.lock().unwrap().is_empty());
    }

    /// A proxy that gives no route (an address that cannot be read, the
    /// system's or the app's own variable, a PAC that cannot be evaluated) is
    /// not passed by Claude Code's own settings either: paused under each of
    /// the three settings, unchecked.
    #[tokio::test]
    async fn claude_settings_lead_nowhere_past_a_proxy_without_a_route() {
        let broken = manual("socks=127.0.0.1 :7891", None);
        let none = crate::system_proxy::ProxySettings::default();
        let held = |own: &[(&str, &str)]| {
            [
                launched(&broken, &no_pac, &[], own),
                launched(&pac_only(), &|_| None, &[], own),
                launched(&none, &no_pac, &[("HTTPS_PROXY", "http://127.0.0.1 :7890")], own),
                launched(&none, &no_pac, &[("all_proxy", "my pc:7890")], own),
            ]
        };
        let http = ("HTTPS_PROXY", "http://127.0.0.1:7890");
        let mut routes = Vec::new();
        for list in ["api.anthropic.com", "claude.ai", "*.anthropic.com", "*"] {
            routes.extend(held(&[("NO_PROXY", list)]));
            routes.extend(held(&[http, ("no_proxy", list)]));
        }
        routes.extend(held(&[("HTTPS_PROXY", ""), ("HTTP_PROXY", ""), ("ALL_PROXY", "")]));
        let (script, checker) = scripted(Some("US"));
        for (index, route) in routes.into_iter().enumerate() {
            for settings in [EgressMode::Auto, EgressMode::Pause, EgressMode::Allow].map(EgressMode::settings) {
                assert_eq!(
                    claude_decision(route.clone(), settings, &checker).await,
                    Err(Pause::ProxyUnresolved),
                    "case {index}, {settings:?}"
                );
            }
        }
        assert!(script.calls.lock().unwrap().is_empty());
        // Its own proxy, or a list naming none of its hosts: as before.
        for own in [vec![http], vec![("NO_PROXY", "localhost")]] {
            assert_eq!(held(&own), [0; 4].map(|_| ClaudeRoute::Proxied), "{own:?}");
        }
        // The app's own NO_PROXY gives the host a direct route, and so does a
        // PAC that answers DIRECT for it alone: checked, as before.
        let direct = ClaudeRoute::Direct("api.anthropic.com".into());
        assert_eq!(launched(&broken, &no_pac, &[("NO_PROXY", "api.anthropic.com")], &[]), direct);
        let own = [("HTTPS_PROXY", "http://127.0.0.1 :7890"), ("NO_PROXY", "api.anthropic.com")];
        assert_eq!(launched(&none, &no_pac, &own, &[]), direct);
        let one = |host: &str| (host == "api.anthropic.com").then(String::new);
        assert_eq!(launched(&pac_only(), &one, &[], &[]), direct);
    }

    /// The proxy Claude Code follows, from the app's environment or from its
    /// own settings, is an address that cannot be read: not started, and no
    /// check sent, under any setting.
    #[tokio::test]
    async fn claude_is_not_started_on_a_proxy_address_that_cannot_be_read() {
        let none = crate::system_proxy::ProxySettings::default();
        let app = |own: &[(&str, &str)]| launched(&none, &no_pac, own, &[]);
        let settings = |own: &[(&str, &str)]| launched(&none, &no_pac, &[], own);
        let (script, checker) = scripted(Some("US"));
        for value in [
            "http://127.0.0.1 :7890",
            "127.0.0.1：7890",
            "socks5://my pc:7891",
            "\"http://127.0.0.1:7890\"",
            "http//127.0.0.1:7890",
            "http:/127.0.0.1:7890",
        ] {
            let mut routes = vec![settings(&[("HTTPS_PROXY", value)]), settings(&[("http_proxy", value)])];
            // A list naming only one of its hosts leaves the others to the proxy.
            routes.push(settings(&[("HTTPS_PROXY", value), ("NO_PROXY", "claude.ai")]));
            // Over a proxy that can be read, the app's or the system's.
            routes.push(launched(&none, &no_pac, &[("HTTPS_PROXY", "http://127.0.0.1:7890")], &[("HTTPS_PROXY", value)]));
            routes.push(launched(&manual("127.0.0.1:7890", None), &no_pac, &[], &[("HTTPS_PROXY", value), ("HTTP_PROXY", value)]));
            if value.starts_with("socks") {
                routes.push(app(&[("HTTPS_PROXY", value)]));
            } else {
                // A SOCKS one it ignores (`SocksUnusable`, above).
                routes.push(settings(&[("ALL_PROXY", value)]));
                routes.push(settings(&[("all_proxy", value), ("NO_PROXY", "claude.ai")]));
            }
            for (index, route) in routes.into_iter().enumerate() {
                for mode in [EgressMode::Auto, EgressMode::Pause, EgressMode::Allow] {
                    let decision = claude_decision(route.clone(), mode.settings(), &checker).await;
                    assert_eq!(decision, Err(Pause::ProxyUnresolved), "{value}, case {index}, {mode:?}");
                }
            }
            // Every host sent direct by the user's own list: the address is not
            // used, and the read is checked as any direct one.
            let direct = ClaudeRoute::Direct("api.anthropic.com".into());
            assert_eq!(settings(&[("HTTPS_PROXY", value), ("NO_PROXY", "*")]), direct, "{value}");
            assert_eq!(settings(&[("ALL_PROXY", value), ("NO_PROXY", "*")]), direct, "{value}");
            assert_eq!(app(&[("HTTPS_PROXY", value), ("NO_PROXY", "*")]), direct, "{value}");
        }
        assert!(script.calls.lock().unwrap().is_empty());
        // Its own settings name a proxy that can be read: used, as before.
        let good = [("HTTPS_PROXY", "http://127.0.0.1:7890")];
        assert_eq!(launched(&none, &no_pac, &[("HTTPS_PROXY", "my pc:7890")], &good), ClaudeRoute::Proxied);
    }

    #[tokio::test]
    async fn claude_behind_an_unusable_socks_proxy_pauses_under_every_setting_without_a_check() {
        let (script, checker) = scripted(Some("US"));
        for settings in [EgressMode::Auto, EgressMode::Pause, EgressMode::Allow].map(EgressMode::settings) {
            assert_eq!(
                claude_decision(ClaudeRoute::SocksUnusable, settings, &checker).await,
                Err(Pause::SocksUnusable),
                "{settings:?}"
            );
        }
        assert!(script.calls.lock().unwrap().is_empty());
        assert_eq!(Pause::SocksUnusable.live_failure(), RateLimitLiveFailure::EgressUnconfirmed);
        // The other routes decide as before.
        assert_eq!(claude_decision(ClaudeRoute::Proxied, ON, &checker).await, Ok(()));
        assert_eq!(claude_decision(ClaudeRoute::Unsure, ON, &checker).await, Err(Pause::Unconfirmed));
        assert_eq!(claude_decision(ClaudeRoute::Direct("api.anthropic.com".into()), ON, &checker).await, Ok(()));
        assert_eq!(*script.calls.lock().unwrap(), vec!["api.anthropic.com".to_string()]);
    }

    /// What the relay cannot carry pauses as before, under every setting; the
    /// reason names the proxy, and only then.
    #[tokio::test]
    async fn a_proxy_the_relay_cannot_carry_is_the_reason_given() {
        let system = |proxy: &str| crate::system_proxy::CLAUDE_HOSTS.map(|host| (host.to_string(), Route::Socks(proxy.into()))).to_vec();
        let socks5 = "socks5://127.0.0.1:7891";
        let cases = [
            (vec![("ALL_PROXY", "socks4://127.0.0.1:7891")], Vec::new(), Pause::ProxyUnsupported),
            (vec![("all_proxy", " SOCKS4A://127.0.0.1:7891 ")], Vec::new(), Pause::ProxyUnsupported),
            (vec![("ALL_PROXY", "socks5://user:pass@127.0.0.1:7891")], Vec::new(), Pause::ProxyUnsupported),
            (vec![("ALL_PROXY", "socks5h://user@127.0.0.1:7891")], Vec::new(), Pause::ProxyUnsupported),
            (vec![("ALL_PROXY", "socks5://127.0.0.1:port")], Vec::new(), Pause::ProxyUnsupported),
            (vec![("ALL_PROXY", "socks5://127.0.0.1：7891")], Vec::new(), Pause::ProxyUnsupported),
            (Vec::new(), system("user:pass@127.0.0.1:7891"), Pause::ProxyUnsupported),
            // One the relay can carry: something else is in the way.
            (vec![("ALL_PROXY", socks5)], Vec::new(), Pause::SocksUnusable),
            (Vec::new(), system("127.0.0.1:7891"), Pause::SocksUnusable),
            (vec![("HTTPS_PROXY", "http://127.0.0.1:9"), ("NO_PROXY", "api.anthropic.com")], system("127.0.0.1:7891"), Pause::SocksUnusable),
        ];
        for (variables, routes, pause) in cases {
            let effective = variables.iter().map(|(name, value)| (name.to_string(), value.to_string())).collect();
            for settings in [EgressMode::Auto, EgressMode::Pause, EgressMode::Allow].map(EgressMode::settings) {
                assert_eq!(check_claude(settings, &effective, &routes).await, Err(pause), "{variables:?} {routes:?} {settings:?}");
            }
        }
        // Beside an HTTP proxy Claude Code uses, the read is let through as before.
        let beside = [("HTTPS_PROXY", "http://127.0.0.1:9"), ("ALL_PROXY", "socks4://127.0.0.1:7891")];
        let effective = beside.map(|(name, value)| (name.to_string(), value.to_string())).into();
        assert_eq!(check_claude(EgressMode::Auto.settings(), &effective, &[]).await, Ok(()));
    }

    #[test]
    fn claude_settings_are_read_in_the_encodings_windows_writes() {
        let json = r#"{"env":{"NO_PROXY":"claude.ai"}}"#;
        let mut bom = vec![0xEF, 0xBB, 0xBF];
        bom.extend_from_slice(json.as_bytes());
        let mut le = vec![0xFF, 0xFE];
        le.extend(json.encode_utf16().flat_map(u16::to_le_bytes));
        for bytes in [json.as_bytes().to_vec(), bom, le] {
            assert_eq!(settings_text(&bytes).as_deref(), Some(json));
        }
        // Names count in any case, as they do to Windows.
        let mixed = proxy_env_of(br#"{"env":{"No_Proxy":"claude.ai","https_proxy":"http://p:1","OTHER":"x"}}"#);
        let expected = [("NO_PROXY", "claude.ai"), ("https_proxy", "http://p:1")].map(|(name, value)| (name.to_string(), value.to_string()));
        assert_eq!(mixed, HashMap::from(expected));
        // Big-endian UTF-16: not read, as Claude Code does not read it either.
        let mut be = vec![0xFE, 0xFF];
        be.extend(json.encode_utf16().flat_map(u16::to_be_bytes));
        assert_eq!(settings_text(&be), None);
    }

    #[test]
    fn a_pause_carries_its_own_reason() {
        assert_eq!(
            Pause::RegionUnsupported(EgressRegion::CN).live_failure(),
            RateLimitLiveFailure::EgressRegionUnsupported { region: EgressRegion::CN }
        );
        assert_eq!(Pause::Unconfirmed.live_failure(), RateLimitLiveFailure::EgressUnconfirmed);
        assert_eq!(Pause::ProxyNotDetected.live_failure(), RateLimitLiveFailure::ProxyNotDetected);
        assert_eq!(Pause::ProxyUnsupported.live_failure(), RateLimitLiveFailure::ProxyUnsupported);
        assert_eq!(Pause::ProxyUnresolved.live_failure(), RateLimitLiveFailure::ProxyUnresolved);
        assert!(RateLimitLiveFailure::EgressUnconfirmed.is_pause());
        assert!(!RateLimitLiveFailure::EndpointUnreachable.is_pause());
        assert_eq!(
            serde_json::to_value(RateLimitLiveFailure::EgressRegionUnsupported { region: EgressRegion::HK }).unwrap(),
            serde_json::json!({ "code": "egressRegionUnsupported", "region": "HK" })
        );
    }

    #[test]
    fn the_network_fingerprint_ignores_order_and_follows_the_addresses() {
        let base = fingerprint(vec!["6|2|192.168.1.20".into(), "6|23|2001:db8::1".into()]);
        assert_eq!(fingerprint(vec!["6|23|2001:db8::1".into(), "6|2|192.168.1.20".into()]), base);
        assert_ne!(
            fingerprint(vec!["6|2|192.168.1.20".into(), "6|23|2001:db8::1".into(), "53|2|198.18.0.1".into()]),
            base
        );
        assert_eq!(base.len(), 16);
    }

    #[test]
    fn claude_has_no_route_only_when_the_system_gave_none_and_it_has_no_proxy() {
        use crate::system_proxy::{proxy_variables, CLAUDE_HOSTS};
        let effective = |route: fn(&str) -> Route, claude_settings: &[(&str, &str)]| {
            let routes: Vec<_> = CLAUDE_HOSTS.iter().map(|host| (host.to_string(), route(host))).collect();
            let mut child = claude_child(&|_| None, &proxy_variables(&routes, &|_| None, false, false));
            child.extend(claude_settings.iter().map(|(name, value)| (name.to_string(), value.to_string())));
            child
        };
        let down: fn(&str) -> Route = |_| Route::Unresolved;
        assert!(claude_fails_closed(&effective(down, &[])));
        // Claude Code's own proxy gives it a route. So would its own bypass
        // list, but then it is not started (`ClaudeRoute::Unresolved`).
        assert!(!claude_fails_closed(&effective(down, &[("HTTPS_PROXY", "http://127.0.0.1:7890")])));
        assert!(!claude_fails_closed(&effective(down, &[("NO_PROXY", "api.anthropic.com")])));
        // A PAC that answers for one of its hosts, a proxy, or none at all.
        let split: fn(&str) -> Route = |host| if host == "api.anthropic.com" { Route::Direct } else { Route::Unresolved };
        assert!(!claude_fails_closed(&effective(split, &[])));
        assert!(!claude_fails_closed(&effective(|_| Route::Http("http://127.0.0.1:7890".into()), &[])));
        assert!(!claude_fails_closed(&effective(|_| Route::Direct, &[])));
    }
}
