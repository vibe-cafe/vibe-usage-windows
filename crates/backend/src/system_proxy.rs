//! The user's Windows proxy settings, resolved for one URL at a time and read
//! again for every request (network-privacy principle, rule 1: follow the
//! user's proxy, PAC included, in the processes we start too). Mirrors macOS
//! `SystemProxy`.
//!
//! Before this, the app's own reqwest client read the proxy once, when the app
//! started (so an app that started before the proxy client kept connecting
//! directly), ignored PAC, and turned a per-protocol `ProxyServer` into an
//! invalid proxy (direct). The CLI got the registry value on every run but no
//! PAC; Claude Code got nothing.
//!
//! Order, per URL:
//! 1. Proxy variables already in the app's environment (`HTTPS_PROXY`, …), as
//!    before.
//! 2. A PAC (`AutoConfigURL`), evaluated by WinHTTP (`WinHttpGetProxyForUrlEx`,
//!    3 s timeouts); the app never runs PAC JavaScript itself. The app reads
//!    the script (no proxy, 3 s, 1 MiB) and WinHTTP evaluates a copy served on
//!    loopback, with the `SOCKS5` and `HTTPS` keywords WinHTTP skips rewritten
//!    (`pac_script`, vibe-usage-windows#205). The first
//!    entry in the answer is the route: an HTTP or SOCKS proxy, or `DIRECT`
//!    as the user's rule. When the PAC cannot be evaluated (unreachable, 404,
//!    a broken script, no entries), the manual proxy below applies if it is on
//!    (what WinINet does), otherwise the route is `Unresolved`. The older
//!    `WinHttpGetProxyForUrl` reported a SOCKS-only PAC as direct
//!    (vibe-usage-windows#203). WinHTTP knows `SOCKS`, not `SOCKS5`: without
//!    the rewrite, `SOCKS5 …; DIRECT` was direct.
//! 3. The manual proxy (`ProxyEnable` + `ProxyServer`), honouring the bypass
//!    list (`ProxyOverride`, with `<local>`). A per-protocol list picks the
//!    entry for the URL's scheme (`https=` for https, falling back to
//!    `http=` as the CLI injection always did, then `socks=`).
//!
//! An address that cannot be read, wherever it is written, is `Unresolved`
//! too, not a missing proxy: reqwest drops one it cannot parse without a word
//! and connects directly, so it is asked first (`client_reads`,
//! vibe-usage-windows#206).
//!
//! `Unresolved` fails closed: requests and children are pointed at a closed
//! local port (`FAIL_CLOSED_PROXY`), never sent direct. What failed because of
//! it says so (`UNRESOLVED_TEXT`, vibe-usage-windows#210), judged by the route
//! that very request had: `noting_route` for the app's own client,
//! `fails_closed` for a child's proxy variables. The route is never read again
//! to explain a failure.

use std::cell::Cell;
use std::future::Future;
use std::time::{Duration, Instant};

use hyper_util::client::proxy::matcher::Matcher;
use url::{Host, Url};

#[derive(Debug, Clone, PartialEq, Eq)]
pub enum Route {
    Direct,
    /// An HTTP proxy URL (`http://host:port`, possibly with credentials).
    Http(String),
    /// A SOCKS proxy, `host:port`, possibly with credentials.
    Socks(String),
    Unresolved,
}

/// Where a request goes when its route cannot be resolved (a PAC that is set
/// but cannot be fetched or evaluated, typically while the proxy client is
/// restarting, or a proxy address that cannot be read): a closed local port, so
/// the request fails instead of going direct. Never a real proxy.
pub const FAIL_CLOSED_PROXY: &str = "http://127.0.0.1:1";

/// Why such a request failed, as the user reads it; a caller adds what stopped
/// (「，已暂停同步」).
pub const UNRESOLVED_TEXT: &str = "系统代理没响应";

impl Route {
    /// The proxy's `host:port`, for a reachability check; `None` when there is
    /// no proxy to check (direct, or a route that cannot be resolved).
    pub fn proxy_endpoint(&self) -> Option<(String, u16)> {
        let url = match self {
            Route::Http(url) => Url::parse(url).ok()?,
            Route::Socks(endpoint) => Url::parse(&format!("socks5://{endpoint}")).ok()?,
            Route::Direct | Route::Unresolved => return None,
        };
        let host = url.host_str()?.trim_matches(['[', ']']).to_string();
        Some((host, url.port_or_known_default().unwrap_or(1080)))
    }

    /// The proxy URL reqwest should use, or `None` for a direct connection.
    pub fn reqwest_proxy(&self) -> Option<String> {
        match self {
            Route::Http(url) => Some(url.clone()),
            Route::Socks(endpoint) => Some(format!("socks5h://{endpoint}")),
            Route::Unresolved => Some(FAIL_CLOSED_PROXY.to_string()),
            Route::Direct => None,
        }
    }
}

/// The registry values that decide a route (HKCU Internet Settings).
#[derive(Debug, Clone, Default, PartialEq, Eq)]
pub struct ProxySettings {
    pub proxy_enable: bool,
    pub proxy_server: Option<String>,
    pub proxy_override: Option<String>,
    pub auto_config_url: Option<String>,
}

pub fn read_settings() -> ProxySettings {
    #[cfg(windows)]
    {
        use winreg::enums::HKEY_CURRENT_USER;
        use winreg::RegKey;
        let Ok(key) = RegKey::predef(HKEY_CURRENT_USER)
            .open_subkey("Software\\Microsoft\\Windows\\CurrentVersion\\Internet Settings")
        else {
            return ProxySettings::default();
        };
        let text = |name: &str| {
            key.get_value::<String, _>(name)
                .ok()
                .map(|value| value.trim().to_string())
                .filter(|value| !value.is_empty())
        };
        ProxySettings {
            proxy_enable: key.get_value::<u32, _>("ProxyEnable").map(|v| v != 0).unwrap_or(false),
            proxy_server: text("ProxyServer"),
            proxy_override: text("ProxyOverride"),
            auto_config_url: text("AutoConfigURL"),
        }
    }
    #[cfg(not(windows))]
    {
        ProxySettings::default()
    }
}

/// The proxy variables in the app's own environment, if any (HTTPS_PROXY,
/// then HTTP_PROXY, then ALL_PROXY; lowercase first, as Node and curl read).
pub fn env_proxy(lookup: &impl Fn(&str) -> Option<String>, https: bool) -> Option<String> {
    let names: &[&str] = if https {
        // The CLI's order (curl's, with HTTP_PROXY as the last resort).
        &["https_proxy", "HTTPS_PROXY", "all_proxy", "ALL_PROXY", "http_proxy", "HTTP_PROXY"]
    } else {
        &["http_proxy", "HTTP_PROXY", "all_proxy", "ALL_PROXY"]
    };
    names
        .iter()
        .filter_map(|name| lookup(name))
        .map(|value| value.trim().to_string())
        .find(|value| !value.is_empty())
}

/// The route for `url` under `settings`. `evaluate_pac(pac_url, target)` is
/// the WinHTTP answer (`pac_answer`): `Some("")` for direct, `Some(list)` for
/// proxies, `None` when it could not be evaluated.
pub fn route_for(
    url: &Url,
    settings: &ProxySettings,
    env: &impl Fn(&str) -> Option<String>,
    evaluate_pac: &impl Fn(&str, &str) -> Option<String>,
) -> Route {
    // The user's NO_PROXY applies whatever names the proxy (as with the old
    // reqwest system-proxy support): environment, PAC or manual settings.
    let no_proxy = ["no_proxy", "NO_PROXY"]
        .iter()
        .filter_map(|name| env(name))
        .find(|value| !value.trim().is_empty())
        .unwrap_or_default();
    if url.host_str().is_some_and(|host| no_proxy_matches(host, &no_proxy)) {
        return Route::Direct;
    }
    let https = url.scheme() == "https";
    if let Some(value) = env_proxy(env, https) {
        return route_from_entry(&value);
    }
    if let Some(pac) = &settings.auto_config_url {
        if let Some(answer) = evaluate_pac(pac, url.as_str()) {
            return route_from_pac_answer(&answer);
        }
        if !settings.proxy_enable {
            return Route::Unresolved;
        }
    }
    if !settings.proxy_enable {
        return Route::Direct;
    }
    let Some(server) = settings.proxy_server.as_deref() else {
        return Route::Direct;
    };
    if let Some(host) = url.host_str() {
        if bypassed(host, settings.proxy_override.as_deref()) {
            return Route::Direct;
        }
    }
    route_from_proxy_server(server, https)
}

/// One proxy entry (`host:port`, `http://…`, `socks5://…`, `socks=host:port`).
fn route_from_entry(entry: &str) -> Route {
    let entry = entry.trim();
    if let Some((key, value)) = entry.split_once('=') {
        if !value.contains("://") && key.eq_ignore_ascii_case("socks") {
            return socks_route(value);
        }
    }
    if let Some((scheme, rest)) = entry.split_once("://") {
        if scheme.to_ascii_lowercase().starts_with("socks") {
            return socks_route(rest);
        }
    }
    match crate::process_utils::normalize_proxy_entry(entry) {
        Some(url) => Route::Http(url),
        None => Route::Unresolved,
    }
}

fn socks_route(endpoint: &str) -> Route {
    let endpoint = endpoint.trim();
    // `socks=socks5://host:port` in a list: the scheme says nothing new there.
    let endpoint = match endpoint.split_once("://") {
        Some((scheme, rest)) if scheme.to_ascii_lowercase().starts_with("socks") => rest,
        _ => endpoint,
    };
    let Ok(mut url) = Url::parse(&format!("socks5h://{}", endpoint.trim_end_matches('/'))) else {
        return Route::Unresolved;
    };
    // No port: SOCKS's default one, as Windows and the CLI take it.
    if url.port().is_none() && url.set_port(Some(1080)).is_err() {
        return Route::Unresolved;
    }
    let named = match url.host() {
        Some(Host::Domain(name)) => crate::process_utils::is_host_name(name),
        host => host.is_some(),
    };
    if url.port() == Some(0) || !named || !client_reads(&url) {
        return Route::Unresolved;
    }
    Route::Socks(url.as_str()["socks5h://".len()..].to_string())
}

/// Whether this value of a proxy variable is an address that cannot be read
/// (`route_from_entry`): the app's own requests fail on it.
pub fn unreadable(value: &str) -> bool {
    route_from_entry(value) == Route::Unresolved
}

/// Whether the app's client can read this proxy address, asked of the matcher
/// reqwest itself reads it with: one that matcher cannot parse is dropped
/// without a word, and the request goes direct (vibe-usage-windows#206).
fn client_reads(proxy: &Url) -> bool {
    proxy.path().is_empty()
        && proxy.query().is_none()
        && proxy.fragment().is_none()
        && Matcher::builder()
            .all(proxy.to_string())
            .build()
            .intercept(&"https://example.invalid/".parse().unwrap())
            .is_some()
}

/// `ProxyServer`: one value for every scheme, or `scheme=value;…`. A list
/// only when every item is `<known protocol>=…` (a `=` inside credentials does
/// not make one, as before). For https the `https=` entry, else `http=` (what
/// the CLI injection always did, and an HTTP proxy every child can use), else
/// `socks=`; for http `http=`, else `socks=`. The first entry that parses wins,
/// so an empty or broken `https=` falls back instead of breaking the route.
/// When none does, a broken one makes the route unresolved; only a list with
/// nothing in those entries is direct.
pub(crate) fn route_from_proxy_server(server: &str, https: bool) -> Route {
    const PROTOCOLS: [&str; 5] = ["http", "https", "ftp", "socks", "gopher"];
    let parts: Vec<&str> = server.split(';').map(str::trim).filter(|p| !p.is_empty()).collect();
    let items: Vec<(&str, &str)> = parts.iter().filter_map(|p| p.split_once('=')).collect();
    let is_list = !parts.is_empty()
        && items.len() == parts.len()
        && items.iter().all(|(key, _)| PROTOCOLS.iter().any(|name| key.trim().eq_ignore_ascii_case(name)));
    if !is_list {
        return route_from_entry(server);
    }
    let order: &[&str] = if https { &["https", "http", "socks"] } else { &["http", "socks"] };
    let mut broken = false;
    for scheme in order {
        for (_, value) in items.iter().filter(|(key, _)| key.trim().eq_ignore_ascii_case(scheme)) {
            let route = if *scheme == "socks" { socks_route(value) } else { route_from_entry(value) };
            if route != Route::Unresolved {
                return route;
            }
            broken |= !value.trim().is_empty();
        }
    }
    if broken { Route::Unresolved } else { Route::Direct }
}

/// `NO_PROXY` matching as the CLI does it: `*`, an exact host or IP (a bare
/// `example.com` is that host only), a domain's subdomains (`.example.com` or
/// `*.example.com` match `api.example.com`), or an IPv4 CIDR.
pub fn no_proxy_matches(host: &str, list: &str) -> bool {
    let host = host.trim_matches(['[', ']']).to_ascii_lowercase();
    list.split([',', ' ']).map(str::trim).filter(|e| !e.is_empty()).any(|entry| {
        let entry = entry.to_ascii_lowercase();
        if entry == "*" {
            return true;
        }
        if let Some((network, bits)) = entry.split_once('/') {
            return ipv4_in_cidr(&host, network, bits);
        }
        // `*.example.com` and `.example.com`: subdomains only; a bare
        // `example.com`: that host only. Read narrowly, as the CLI and
        // Node's fetch read it, so a direct exception never grows into the
        // vendors' subdomains.
        if let Some(suffix) = entry.strip_prefix("*.").or_else(|| entry.strip_prefix('.')) {
            return host.ends_with(&format!(".{suffix}"));
        }
        host == entry.trim_matches(['[', ']'])
    })
}

fn ipv4_in_cidr(host: &str, network: &str, bits: &str) -> bool {
    let (Ok(host), Ok(network), Ok(bits)) = (
        host.parse::<std::net::Ipv4Addr>(),
        network.parse::<std::net::Ipv4Addr>(),
        bits.parse::<u32>(),
    ) else {
        return false;
    };
    if bits > 32 {
        return false;
    }
    let mask = if bits == 0 { 0 } else { u32::MAX << (32 - bits) };
    (u32::from(host) & mask) == (u32::from(network) & mask)
}

/// The PAC answer (`pac_answer`): proxies separated by `;` or spaces, the
/// first wins.
fn route_from_pac_answer(answer: &str) -> Route {
    match answer.split([';', ' ']).map(str::trim).find(|item| !item.is_empty()) {
        None => Route::Direct,
        Some(first) if first.eq_ignore_ascii_case("DIRECT") => Route::Direct,
        Some(first) => route_from_entry(first),
    }
}

/// `ProxyOverride`: `;`-separated host patterns with `*`, and `<local>` for
/// names without a dot.
pub fn bypassed(host: &str, override_list: Option<&str>) -> bool {
    let host = host.trim_matches(['[', ']']).to_ascii_lowercase();
    override_list
        .unwrap_or_default()
        .split(';')
        .map(|item| item.trim().to_ascii_lowercase())
        .filter(|item| !item.is_empty())
        .any(|pattern| {
            if pattern == "<local>" {
                !host.contains('.') && !host.contains(':')
            } else {
                wildcard_match(&pattern, &host)
            }
        })
}

fn wildcard_match(pattern: &str, text: &str) -> bool {
    let parts: Vec<&str> = pattern.split('*').collect();
    if parts.len() == 1 {
        return pattern == text;
    }
    let mut rest = text;
    for (index, part) in parts.iter().enumerate() {
        if part.is_empty() {
            continue;
        }
        if index == 0 {
            let Some(stripped) = rest.strip_prefix(part) else { return false };
            rest = stripped;
        } else if index == parts.len() - 1 {
            return rest.ends_with(part);
        } else {
            let Some(position) = rest.find(part) else { return false };
            rest = &rest[position + part.len()..];
        }
    }
    true
}

// ---------------------------------------------------------------------------
// Live resolution (registry + WinHTTP). PAC scripts and the answers worked
// out from them are kept together for 60 s, on the network they were read on
// (`pac_script::PacCache`); each request, and each batch of hosts, is one
// `PacBatch`.

/// A batch of PAC answers from the live chain: the app's read of the script,
/// and WinHTTP on the batch's copy, kept for the network the computer is on
/// (the same addresses the egress check goes by).
fn live_batch() -> crate::pac_script::PacBatch<'static> {
    crate::pac_script::PacBatch::new(
        &crate::pac_script::PAC_CACHE,
        Instant::now(),
        &crate::pac_script::read_script,
        &winhttp_answer,
        &crate::egress_check::network_fingerprint,
    )
}

/// The route for `url` right now.
pub fn live_route(url: &Url) -> Route {
    let settings = read_settings();
    let batch = live_batch();
    route_for(url, &settings, &|name| std::env::var(name).ok(), &|pac, _| batch.answer(pac, url))
}

tokio::task_local! {
    /// Whether the connection the running request opened last had no route.
    static UNROUTED: Cell<bool>;
}

/// The proxy of one connection of the app's own client (`state.rs`), noted for
/// the request that opens it (`noting_route`).
pub fn follow(route: Route) -> Option<String> {
    let _ = UNROUTED.try_with(|unrouted| unrouted.set(route == Route::Unresolved));
    route.reqwest_proxy()
}

/// Runs one request of the app's own client and tells whether its connection
/// was pointed at the closed port. The client keeps no idle connections, so
/// it asks for the proxy while this very request runs: the answer is the route
/// the request had, not a second reading.
pub async fn noting_route<F: Future>(request: F) -> (F::Output, bool) {
    UNROUTED
        .scope(Cell::new(false), async {
            let answer = request.await;
            (answer, UNROUTED.with(Cell::get))
        })
        .await
}

/// A proxy scheme in WinHTTP's PAC answer (`WINHTTP_INTERNET_SCHEME_*`).
#[cfg_attr(not(windows), allow(dead_code))]
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum PacScheme {
    Http,
    Https,
    /// `SOCKS` in the PAC (WinHTTP skips `SOCKS5` entries; the app rewrites
    /// them to `SOCKS` first).
    Socks,
    Other,
}

/// One entry of WinHTTP's PAC answer (`WINHTTP_PROXY_RESULT_ENTRY`), in the
/// PAC's order.
#[cfg_attr(not(windows), allow(dead_code))]
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum PacEntry {
    Direct,
    Proxy { scheme: PacScheme, host: String, port: u16 },
}

/// The answer `route_for` reads, from WinHTTP's entries: `""` for direct,
/// `host:port` for an HTTP proxy, `https://host:port`, `socks=host:port`.
/// Only the first entry counts (the route is the first proxy, as before). An
/// HTTP proxy the script named with `HTTPS` (`marks.tls`, rewritten to
/// `PROXY` for WinHTTP) is a TLS proxy, unless the script also names that
/// address with `PROXY`: then it cannot be told apart. When some `HTTPS`
/// address is only put together at run time (`marks.tls_unknown`), no HTTP
/// proxy can be told apart. Those, no entries, a scheme the app cannot use,
/// or no host is `None`: unresolved, never direct.
#[cfg_attr(not(windows), allow(dead_code))]
fn pac_answer(entries: &[PacEntry], marks: &crate::pac_script::PacMarks) -> Option<String> {
    let (scheme, raw_host, port) = match entries.first()? {
        PacEntry::Direct => return Some(String::new()),
        PacEntry::Proxy { scheme, host, port } => (*scheme, host.trim(), *port),
    };
    if raw_host.is_empty() {
        return None;
    }
    // An address without a port does not parse, as in the CLI's `address()`.
    if port == 0 {
        return None;
    }
    // An IPv6 literal takes brackets before its port.
    let host = if raw_host.contains(':') && !raw_host.starts_with('[') { format!("[{raw_host}]") } else { raw_host.to_string() };
    let named = |list: &[String]| list.iter().any(|token| crate::pac_script::names_address(token, raw_host, port));
    // An HTTPS entry WinHTTP reports itself is an HTTP proxy to the marks, as
    // in the CLI's helper: the script's own words decide TLS.
    match scheme {
        PacScheme::Http | PacScheme::Https if marks.tls_unknown => None,
        PacScheme::Http | PacScheme::Https if named(&marks.tls) => (!named(&marks.plain)).then(|| format!("https://{host}:{port}")),
        PacScheme::Http | PacScheme::Https => Some(format!("{host}:{port}")),
        PacScheme::Socks => Some(format!("socks={host}:{port}")),
        PacScheme::Other => None,
    }
}

/// WinHTTP's answer for `target` from the batch's copy of the script (the
/// `SOCKS5` and `HTTPS` keywords it skips rewritten, `pac_script`), read
/// with what the script said about its addresses.
#[cfg(windows)]
fn winhttp_answer(copy: &str, target: &str, marks: &crate::pac_script::PacMarks) -> Option<String> {
    pac_answer(&winhttp_pac::evaluate(copy, target)?, marks)
}

#[cfg(not(windows))]
fn winhttp_answer(_copy: &str, _target: &str, _marks: &crate::pac_script::PacMarks) -> Option<String> {
    None
}

/// One PAC answer through the live chain, as one request gets it.
#[cfg(all(windows, test))]
fn evaluate_pac(pac_url: &str, target: &str) -> Option<String> {
    live_batch().answer(pac_url, &Url::parse(target).ok()?)
}

/// PAC evaluation with `WinHttpGetProxyForUrlEx`, which reports each entry
/// with its scheme. The older `WinHttpGetProxyForUrl` drops SOCKS entries and
/// answers a SOCKS-only PAC as "no proxy" (vibe-usage-windows#203). The Ex
/// call is asynchronous: WinHTTP calls `on_status` on its own thread, which
/// copies the entries out, closes the resolver and wakes the caller
/// (Microsoft's WinhttpProxy sample).
#[cfg(windows)]
mod winhttp_pac {
    use core::ffi::c_void;
    use std::sync::atomic::{AtomicUsize, Ordering};
    use std::sync::{Arc, Condvar, Mutex};
    use std::time::Duration;

    use windows_sys::Win32::Foundation::ERROR_IO_PENDING;
    use windows_sys::Win32::Networking::WinHttp::{
        WinHttpCloseHandle, WinHttpCreateProxyResolver, WinHttpFreeProxyResult, WinHttpGetProxyForUrlEx,
        WinHttpGetProxyResult, WinHttpOpen, WinHttpSetStatusCallback, WinHttpSetTimeouts, API_GET_PROXY_FOR_URL,
        ERROR_WINHTTP_LOGIN_FAILURE, WINHTTP_ACCESS_TYPE_NO_PROXY, WINHTTP_ASYNC_RESULT,
        WINHTTP_AUTOPROXY_CONFIG_URL, WINHTTP_AUTOPROXY_OPTIONS, WINHTTP_CALLBACK_FLAG_GETPROXYFORURL_COMPLETE,
        WINHTTP_CALLBACK_FLAG_REQUEST_ERROR, WINHTTP_CALLBACK_STATUS_GETPROXYFORURL_COMPLETE,
        WINHTTP_CALLBACK_STATUS_REQUEST_ERROR, WINHTTP_FLAG_ASYNC, WINHTTP_INTERNET_SCHEME_HTTP,
        WINHTTP_INTERNET_SCHEME_HTTPS, WINHTTP_INTERNET_SCHEME_SOCKS, WINHTTP_PROXY_RESULT,
    };

    use super::{PacEntry, PacScheme};

    /// The longest one evaluation waits for WinHTTP's callback, on top of its
    /// own 3 s timeouts. Past it the PAC counts as not evaluated; a late
    /// callback still closes its resolver and finds no one waiting.
    const WAIT: Duration = Duration::from_secs(10);

    type Outcome = Result<Vec<PacEntry>, u32>;

    #[derive(Default)]
    struct Waiter {
        outcome: Mutex<Option<Outcome>>,
        ready: Condvar,
    }

    /// Evaluations in flight, by the context id WinHTTP hands the callback.
    /// The callback takes its waiter out, so a late or repeated callback never
    /// reaches memory the caller has already let go of.
    static PENDING: Mutex<Vec<(usize, Arc<Waiter>)>> = Mutex::new(Vec::new());
    static NEXT_ID: AtomicUsize = AtomicUsize::new(1);

    fn take_waiter(id: usize) -> Option<Arc<Waiter>> {
        let mut pending = PENDING.lock().unwrap_or_else(|poisoned| poisoned.into_inner());
        let index = pending.iter().position(|(key, _)| *key == id)?;
        Some(pending.swap_remove(index).1)
    }

    fn wide(text: &str) -> Vec<u16> {
        text.encode_utf16().chain(std::iter::once(0)).collect()
    }

    unsafe fn read_wide(pointer: *const u16) -> String {
        if pointer.is_null() {
            return String::new();
        }
        let mut length = 0;
        while *pointer.add(length) != 0 {
            length += 1;
        }
        String::from_utf16_lossy(std::slice::from_raw_parts(pointer, length))
    }

    /// The PAC's entries for `target`, or `None` when the PAC cannot be
    /// evaluated (unreachable, 404, a broken script, a timeout).
    pub(super) fn evaluate(pac_url: &str, target: &str) -> Option<Vec<PacEntry>> {
        let agent = wide("VibeUsage");
        let pac = wide(pac_url);
        let url = wide(target);
        unsafe {
            let session = WinHttpOpen(
                agent.as_ptr(),
                WINHTTP_ACCESS_TYPE_NO_PROXY,
                std::ptr::null(),
                std::ptr::null(),
                WINHTTP_FLAG_ASYNC,
            );
            if session.is_null() {
                return None;
            }
            if WinHttpSetTimeouts(session, 3000, 3000, 3000, 3000) == 0 {
                WinHttpCloseHandle(session);
                return None;
            }
            // Anonymous first; the Windows login is offered only when the PAC
            // server asks for it (Microsoft's documented pattern).
            let mut outcome = resolve(session, &pac, &url, false);
            if matches!(outcome, Some(Err(ERROR_WINHTTP_LOGIN_FAILURE))) {
                outcome = resolve(session, &pac, &url, true);
            }
            WinHttpCloseHandle(session);
            outcome?.ok()
        }
    }

    unsafe fn resolve(session: *mut c_void, pac: &[u16], url: &[u16], logon: bool) -> Option<Outcome> {
        let mut resolver: *mut c_void = std::ptr::null_mut();
        if WinHttpCreateProxyResolver(session, &mut resolver) != 0 || resolver.is_null() {
            return None;
        }
        let previous = WinHttpSetStatusCallback(
            resolver,
            Some(on_status),
            WINHTTP_CALLBACK_FLAG_REQUEST_ERROR | WINHTTP_CALLBACK_FLAG_GETPROXYFORURL_COMPLETE,
            0,
        );
        // WINHTTP_INVALID_STATUS_CALLBACK is -1.
        if previous.is_some_and(|callback| callback as usize == usize::MAX) {
            WinHttpCloseHandle(resolver);
            return None;
        }
        let options = WINHTTP_AUTOPROXY_OPTIONS {
            dwFlags: WINHTTP_AUTOPROXY_CONFIG_URL,
            dwAutoDetectFlags: 0,
            lpszAutoConfigUrl: pac.as_ptr(),
            lpvReserved: std::ptr::null_mut(),
            dwReserved: 0,
            fAutoLogonIfChallenged: i32::from(logon),
        };
        let id = NEXT_ID.fetch_add(1, Ordering::Relaxed);
        let waiter = Arc::new(Waiter::default());
        PENDING
            .lock()
            .unwrap_or_else(|poisoned| poisoned.into_inner())
            .push((id, waiter.clone()));
        let started = WinHttpGetProxyForUrlEx(resolver, url.as_ptr(), &options, id);
        if started != ERROR_IO_PENDING {
            take_waiter(id);
            WinHttpCloseHandle(resolver);
            return Some(Err(started));
        }
        // From here on the callback owns the resolver and closes it.
        let guard = waiter.outcome.lock().unwrap_or_else(|poisoned| poisoned.into_inner());
        let (mut guard, _) = waiter
            .ready
            .wait_timeout_while(guard, WAIT, |outcome| outcome.is_none())
            .unwrap_or_else(|poisoned| poisoned.into_inner());
        let outcome = guard.take();
        drop(guard);
        // After a timeout the callback must find no one waiting.
        take_waiter(id);
        outcome
    }

    unsafe extern "system" fn on_status(
        resolver: *mut c_void,
        context: usize,
        status: u32,
        info: *mut c_void,
        _length: u32,
    ) {
        let outcome = match status {
            WINHTTP_CALLBACK_STATUS_GETPROXYFORURL_COMPLETE => read_result(resolver),
            WINHTTP_CALLBACK_STATUS_REQUEST_ERROR => {
                let error = info as *const WINHTTP_ASYNC_RESULT;
                if error.is_null() || (*error).dwResult != API_GET_PROXY_FOR_URL as usize {
                    return;
                }
                Err((*error).dwError)
            }
            _ => return,
        };
        WinHttpCloseHandle(resolver);
        if let Some(waiter) = take_waiter(context) {
            *waiter.outcome.lock().unwrap_or_else(|poisoned| poisoned.into_inner()) = Some(outcome);
            waiter.ready.notify_all();
        }
    }

    unsafe fn read_result(resolver: *mut c_void) -> Outcome {
        let mut result: WINHTTP_PROXY_RESULT = std::mem::zeroed();
        let code = WinHttpGetProxyResult(resolver, &mut result);
        if code != 0 {
            return Err(code);
        }
        let mut entries = Vec::new();
        if !result.pEntries.is_null() {
            for index in 0..result.cEntries as usize {
                let entry = &*result.pEntries.add(index);
                entries.push(if entry.fProxy == 0 {
                    PacEntry::Direct
                } else {
                    PacEntry::Proxy {
                        scheme: match entry.ProxyScheme {
                            WINHTTP_INTERNET_SCHEME_HTTP => PacScheme::Http,
                            WINHTTP_INTERNET_SCHEME_HTTPS => PacScheme::Https,
                            WINHTTP_INTERNET_SCHEME_SOCKS => PacScheme::Socks,
                            _ => PacScheme::Other,
                        },
                        host: read_wide(entry.pwszProxy),
                        port: entry.ProxyPort,
                    }
                });
            }
        }
        WinHttpFreeProxyResult(&mut result);
        Ok(entries)
    }
}

// ---------------------------------------------------------------------------
// Environment for the processes the app starts.

/// The registry the launcher downloads the CLI from, unless `.npmrc` names one
/// it may use (`launcher_registry`).
pub const NPM_REGISTRY: &str = "registry.npmjs.org";

/// Hosts the CLI reaches. A PAC can answer per host; one `HTTPS_PROXY`
/// cannot, so hosts the PAC sends direct join `NO_PROXY`.
pub const CLI_HOSTS: [&str; 16] = [
    "vibefriends.com",
    NPM_REGISTRY,
    "api.kimi.com",
    "auth.kimi.com",
    "open.bigmodel.cn",
    "api.z.ai",
    "opencode.ai",
    "cursor.com",
    // The Cursor sign-in the CLI runs for this app (vibe-cafe/vibe-usage#210):
    // waiting for the browser confirmation and renewing the sign-in.
    "api2.cursor.sh",
    // The official `grok` the CLI starts (vibe-cafe/vibe-usage#189): billing,
    // settings and models, token refresh, and the xAI API.
    "cli-chat-proxy.grok.com",
    "auth.x.ai",
    "api.x.ai",
    "daily-cloudcode-pa.googleapis.com",
    "generativelanguage.googleapis.com",
    // The CLI's egress check asks one of these for Google, and only when its
    // own route is direct too, so a PAC answer for them must reach the CLI.
    "chatgpt.com",
    "api.anthropic.com",
];

/// Hosts the Claude Code probe reaches (Claude Code's network docs).
pub const CLAUDE_HOSTS: [&str; 3] = ["api.anthropic.com", "platform.claude.com", "claude.ai"];

pub const LOOPBACK: [&str; 3] = ["localhost", "127.0.0.1", "::1"];

/// Routes for `urls`, read now, as one batch: the PAC script is read once
/// and served once for all of them (`pac_script::PacBatch`).
pub fn live_routes(urls: &[Url]) -> Vec<(String, Route)> {
    routes_with(urls, &read_settings(), &|name| std::env::var(name).ok())
}

/// `live_routes` under given settings and environment.
fn routes_with(urls: &[Url], settings: &ProxySettings, env: &impl Fn(&str) -> Option<String>) -> Vec<(String, Route)> {
    let batch = live_batch();
    // One batch gets at most this long for PAC answers; what is left after it
    // is unresolved (and fails closed) instead of each URL waiting in turn.
    let deadline = Instant::now() + BATCH_PAC_BUDGET;
    urls.iter()
        .map(|url| {
            let route = route_for(url, settings, env, &|pac, _| {
                if Instant::now() < deadline { batch.answer(pac, url) } else { None }
            });
            (url.host_str().unwrap_or_default().to_string(), route)
        })
        .collect()
}

const BATCH_PAC_BUDGET: Duration = Duration::from_secs(6);

pub fn host_urls(hosts: &[&str]) -> Vec<Url> {
    hosts.iter().filter_map(|host| Url::parse(&format!("https://{host}/")).ok()).collect()
}

/// Whether the app's own environment names a proxy (then the system's is not
/// resolved for children; theirs wins).
pub fn has_own_proxy(lookup: &impl Fn(&str) -> Option<String>) -> bool {
    ["HTTPS_PROXY", "https_proxy", "HTTP_PROXY", "http_proxy", "ALL_PROXY", "all_proxy"]
        .iter()
        .any(|name| lookup(name).is_some_and(|value| !value.trim().is_empty()))
}

/// The routes Claude Code is held to (`egress_check::claude_route`): the
/// system's (`live`), or, when the app's own variables name a proxy, only the
/// hosts for which they name an address that cannot be read. The closed port
/// Claude Code gets in its place (`proxy_variables`) stops nothing its own
/// settings send past it.
pub fn routes_to_hold(
    hosts: &[&str],
    lookup: &impl Fn(&str) -> Option<String>,
    live: impl FnOnce(&[Url]) -> Vec<(String, Route)>,
) -> Vec<(String, Route)> {
    let urls = host_urls(hosts);
    if !has_own_proxy(lookup) {
        return live(&urls);
    }
    let own = |url: &Url| route_for(url, &ProxySettings::default(), lookup, &|_, _| None);
    urls.iter()
        .filter(|url| own(url) == Route::Unresolved)
        .map(|url| (url.host_str().unwrap_or_default().to_string(), Route::Unresolved))
        .collect()
}

/// The registry `cli-bootstrap.mjs` asks, read the same way: the last
/// `@vibe-cafe:registry`, else the last `registry`; quotes stripped; https
/// only; a registry the file holds credentials for (`//host/…:_authToken=`)
/// is skipped, as the launcher then uses the official one.
pub fn launcher_registry(npmrc: Option<&str>) -> Option<Url> {
    let text = npmrc?;
    let (mut scoped, mut plain) = (None, None);
    let mut credential_hosts: Vec<String> = Vec::new();
    for line in text.lines() {
        let Some((key, value)) = line.split_once('=') else { continue };
        // An unquoted value ends at a `#` or `;` comment, as the launcher reads it.
        let value = value.trim();
        let value = if value.starts_with(['"', '\'']) { value } else { value.split(['#', ';']).next().unwrap_or("") };
        let (key, value) = (key.trim(), value.trim().trim_matches(['"', '\'']));
        if key == "@vibe-cafe:registry" {
            scoped = Some(value.to_string());
        } else if key == "registry" {
            plain = Some(value.to_string());
        } else if let Some(rest) = key.strip_prefix("//") {
            if key.contains(':') {
                if let Some(host) = rest.split(['/', ':']).next() {
                    credential_hosts.push(host.to_ascii_lowercase());
                }
            }
        }
    }
    let url = Url::parse(&scoped.or(plain)?).ok()?;
    let host = url.host_str()?.to_ascii_lowercase();
    // The launcher never uses a registry URL that carries credentials.
    let has_userinfo = !url.username().is_empty() || url.password().is_some();
    (url.scheme() == "https" && !has_userinfo && !credential_hosts.contains(&host)).then_some(url)
}

/// Every URL the CLI reaches: the fixed hosts, plus the user's own registry
/// and server by their real URL (scheme and port matter to a PAC).
pub fn cli_urls(npmrc: Option<&str>, api_url: Option<&str>) -> Vec<Url> {
    let mut urls: Vec<Url> = CLI_HOSTS.iter().filter_map(|host| Url::parse(&format!("https://{host}/")).ok()).collect();
    if let Some(registry) = launcher_registry(npmrc) {
        urls.push(registry);
    }
    if let Some(url) = api_url.and_then(|value| Url::parse(value).ok()) {
        urls.push(url);
    }
    let mut seen: Vec<String> = Vec::new();
    urls.retain(|url| {
        let fresh = !seen.iter().any(|key| key == url.as_str());
        seen.push(url.as_str().to_string());
        fresh
    });
    urls
}

/// Variables to set on a child so it follows the system proxy, matching the
/// macOS app. Proxy variables already in the app's environment are kept as
/// they are (then only loopback and Node's switch are added), except an HTTP
/// address that cannot be read: the closed port takes its place, so the
/// failure can be told for what it is (`fails_closed`). An HTTP proxy
/// gets `NODE_USE_ENV_PROXY=1` when `node_switch`; a SOCKS-only proxy goes as
/// `socks5://` without the switch (Node's own proxy support cannot follow
/// SOCKS; the CLI tunnels SOCKS5 itself and skips what it cannot follow
/// instead of connecting directly), and only where `allow_socks`. When any
/// host's route is unresolved, every host not sent direct goes to the
/// closed port: one variable cannot tell hosts apart, and a host the PAC
/// could not answer for must not borrow another host's proxy.
pub fn proxy_variables(
    routes: &[(String, Route)],
    lookup: &impl Fn(&str) -> Option<String>,
    allow_socks: bool,
    node_switch: bool,
) -> Vec<(&'static str, String)> {
    let mut out = Vec::new();
    let own: Vec<(&'static str, String)> = ["HTTPS_PROXY", "https_proxy", "HTTP_PROXY", "http_proxy"]
        .iter()
        .chain(["ALL_PROXY", "all_proxy"].iter())
        .filter_map(|name| lookup(name).map(|value| (*name, value.trim().to_string())))
        .filter(|(_, value)| !value.is_empty())
        .collect();
    if !own.is_empty() {
        // The user's own proxy wins over the system's. Pick the proxy each
        // scheme really uses (the CLI's order: the scheme's own variable, then
        // ALL_PROXY, and for https an HTTP_PROXY last) and write those two out
        // explicitly, so Node's startup switch and older CLIs see what the CLI
        // itself would choose; a value without a scheme becomes `http://…`
        // (Node with the switch refuses to start on it). A SOCKS choice for
        // https, or a SOCKS value in the http variables themselves, gets no
        // switch (overriding an inherited one; Node's https cannot follow
        // SOCKS, and the CLI tunnels or refuses those requests). An HTTP
        // https proxy next to a SOCKS ALL_PROXY keeps the switch and its
        // HTTPS_PROXY, as before, so an older cached CLI still sends its
        // https requests through it.
        let pick = |names: &[&str]| {
            names.iter().filter_map(|name| lookup(name)).map(|v| v.trim().to_string()).find(|v| !v.is_empty())
        };
        let https = pick(&["https_proxy", "HTTPS_PROXY", "all_proxy", "ALL_PROXY", "http_proxy", "HTTP_PROXY"]);
        let http = pick(&["http_proxy", "HTTP_PROXY", "all_proxy", "ALL_PROXY"]);
        let is_socks = |value: &Option<String>| value.as_deref().is_some_and(|v| v.to_ascii_lowercase().starts_with("socks"));
        let handed_over = |value: String| {
            if unreadable(&value) {
                FAIL_CLOSED_PROXY.to_string()
            } else {
                normalize_env_url(&value)
            }
        };
        let http_own_socks = is_socks(&pick(&["http_proxy", "HTTP_PROXY"]));
        if is_socks(&https) || http_own_socks {
            if node_switch {
                out.push(("NODE_USE_ENV_PROXY", "0".to_string()));
            }
        } else {
            // http may be a SOCKS ALL_PROXY here: not written, Node's switch
            // reads only HTTP(S)_PROXY.
            let http = http.filter(|value| !value.to_ascii_lowercase().starts_with("socks"));
            // Lowercase spellings too: Node prefers them when both exist.
            if let Some(value) = https {
                let value = handed_over(value);
                if lookup("https_proxy").is_some() {
                    out.push(("https_proxy", value.clone()));
                }
                out.push(("HTTPS_PROXY", value));
            }
            if let Some(value) = http {
                let value = handed_over(value);
                if lookup("http_proxy").is_some() {
                    out.push(("http_proxy", value.clone()));
                }
                out.push(("HTTP_PROXY", value));
            }
            if node_switch {
                out.push(("NODE_USE_ENV_PROXY", "1".to_string()));
            }
        }
        push_no_proxy(&mut out, lookup, &[]);
        return out;
    }
    let http = most_common(routes.iter().filter_map(|(_, route)| match route {
        Route::Http(url) => Some(url.clone()),
        _ => None,
    }));
    let socks = most_common(routes.iter().filter_map(|(_, route)| match route {
        Route::Socks(endpoint) => Some(format!("socks5://{endpoint}")),
        _ => None,
    }));
    let unresolved = routes.iter().any(|(_, route)| *route == Route::Unresolved);
    let (proxy, is_http) = match (http, socks) {
        // A host whose PAC answer is missing right now (the PAC down, a
        // timeout, an answer the app cannot use), or a proxy address that
        // cannot be read: a closed local port, so the child fails instead of
        // connecting directly or borrowing the proxy the PAC gave another
        // host. Hosts the PAC sends direct stay direct.
        _ if unresolved => (FAIL_CLOSED_PROXY.to_string(), true),
        (Some(http), _) => (http, true),
        (None, Some(socks)) if allow_socks => {
            out.push(("ALL_PROXY", socks.clone()));
            // Override a switch the app itself may have inherited: Node's
            // https cannot follow SOCKS either way.
            if node_switch {
                out.push(("NODE_USE_ENV_PROXY", "0".to_string()));
            }
            (socks, false)
        }
        _ => {
            // Nothing to follow. Node's switch stays, as before: harmless
            // without a proxy, and it keeps an inherited proxy honoured.
            if node_switch {
                out.push(("NODE_USE_ENV_PROXY", "1".to_string()));
                push_no_proxy(&mut out, lookup, &[]);
            }
            return out;
        }
    };
    out.push(("HTTPS_PROXY", proxy.clone()));
    out.push(("HTTP_PROXY", proxy));
    if node_switch && is_http {
        out.push(("NODE_USE_ENV_PROXY", "1".to_string()));
    }
    let direct: Vec<&str> = routes
        .iter()
        .filter(|(_, route)| *route == Route::Direct)
        .map(|(host, _)| host.as_str())
        .collect();
    push_no_proxy(&mut out, lookup, &direct);
    out
}

/// The variables that send Claude Code through the relay at `relay`
/// (`claude_relay`): it takes the place of the SOCKS proxy in `routes`, and of
/// an `ALL_PROXY` of the app's own.
pub fn relay_variables(
    relay: &str,
    routes: &[(String, Route)],
    lookup: &impl Fn(&str) -> Option<String>,
) -> Vec<(&'static str, String)> {
    let routes: Vec<(String, Route)> = routes
        .iter()
        .map(|(host, route)| {
            let route = if let Route::Socks(_) = route { Route::Http(relay.to_string()) } else { route.clone() };
            (host.clone(), route)
        })
        .collect();
    let lookup = |name: &str| if name.eq_ignore_ascii_case("ALL_PROXY") { None } else { lookup(name) };
    proxy_variables(&routes, &lookup, false, false)
}

/// `host:port` of a SOCKS proxy an `ALL_PROXY` value names, when the relay can
/// follow it: SOCKS5 without a user name or password, in an address the app's
/// own requests can use (`socks_route`).
pub fn socks5_endpoint(value: &str) -> Option<String> {
    let url = Url::parse(value.trim()).ok()?;
    let plain = matches!(url.scheme(), "socks5" | "socks5h" | "socks") && url.username().is_empty() && url.password().is_none();
    match route_from_entry(value) {
        Route::Socks(endpoint) if plain => Some(endpoint),
        _ => None,
    }
}

/// Whether a child with these proxy variables (`proxy_variables`) reaches
/// `host` only through the closed local port, so nothing it asks that host can
/// be answered. False for a host the PAC sends direct and for a proxy of the
/// user's own that can be read.
pub fn fails_closed(variables: &impl Fn(&str) -> Option<String>, host: &str) -> bool {
    let set = |names: [&str; 2]| names.iter().filter_map(|name| variables(name)).find(|value| !value.trim().is_empty());
    set(["https_proxy", "HTTPS_PROXY"]).is_some_and(|proxy| proxy.trim() == FAIL_CLOSED_PROXY)
        && !set(["no_proxy", "NO_PROXY"]).is_some_and(|list| no_proxy_matches(host, &list))
}

/// The bypass list Node would use (lowercase `no_proxy` first; an empty value
/// counts as unset) plus loopback (`[::1]` too, as Node's fetch matches the
/// bracketed host) and `extra`, written to `NO_PROXY` and, when the app had
/// one, `no_proxy`. Left alone when it says `*`.
fn push_no_proxy(out: &mut Vec<(&'static str, String)>, lookup: &impl Fn(&str) -> Option<String>, extra: &[&str]) {
    let effective = ["no_proxy", "NO_PROXY"]
        .iter()
        .filter_map(|name| lookup(name))
        .find(|value| !value.trim().is_empty())
        .unwrap_or_default();
    let mut entries: Vec<String> = Vec::new();
    for entry in effective.split([',', ' ']).map(str::trim) {
        if !entry.is_empty() && !entries.iter().any(|e| e == entry) {
            entries.push(entry.to_string());
        }
    }
    if entries.iter().any(|e| e == "*") {
        return;
    }
    // Loopback hosts the CLI must reach directly: it reads agy's quota (and
    // Antigravity's legacy history) from a local port, and under
    // NODE_USE_ENV_PROXY Node sends even 127.0.0.1 through HTTPS_PROXY unless
    // NO_PROXY lists it.
    for host in LOOPBACK.iter().chain(["[::1]"].iter()).chain(extra.iter()) {
        if !entries.iter().any(|e| e.eq_ignore_ascii_case(host)) {
            entries.push(host.to_string());
        }
    }
    let merged = entries.join(",");
    if lookup("no_proxy").is_some() {
        out.push(("no_proxy", merged.clone()));
    }
    out.push(("NO_PROXY", merged));
}

/// The most frequent value, the earliest on a tie.
fn most_common(values: impl Iterator<Item = String>) -> Option<String> {
    let values: Vec<String> = values.collect();
    let mut best: Option<(&String, usize)> = None;
    for value in &values {
        let count = values.iter().filter(|other| *other == value).count();
        if best.is_none_or(|(_, best_count)| count > best_count) {
            best = Some((value, count));
        }
    }
    best.map(|(value, _)| value.clone())
}

/// The longest a login launch waits for the user's proxy, and how often it
/// looks (`wait_for_launch_proxy`).
pub const LAUNCH_PROXY_WAIT_LIMIT: Duration = Duration::from_secs(120);
pub const LAUNCH_PROXY_POLL: Duration = Duration::from_secs(2);

/// Whether a TCP connection to `host:port` opens within a second.
pub fn accepts(host: &str, port: u16) -> bool {
    use std::net::{TcpStream, ToSocketAddrs};
    let Ok(addresses) = (host, port).to_socket_addrs() else {
        return false;
    };
    addresses
        .take(4)
        .any(|address| TcpStream::connect_timeout(&address, Duration::from_secs(1)).is_ok())
}

/// Polls `route` every `interval` until it names a proxy that `accepts` a
/// connection (true), or until `limit` (false). With no proxy configured at
/// all (every route direct) it returns true at once: there is nothing to wait
/// for, and the vendor reads that would go out direct are gated by the egress
/// check instead (`egress_check`, network-privacy principle rule 3; until
/// 2026-11-24 it kept polling to the limit). A PAC that cannot be evaluated
/// yet counts as configured (the proxy client often serves it itself), and so
/// does an address that cannot be read.
pub async fn wait_for_proxy<R, RF, A, AF>(
    limit: Duration,
    interval: Duration,
    mut routes: R,
    mut accepts: A,
) -> bool
where
    R: FnMut() -> RF,
    RF: std::future::Future<Output = Vec<Route>>,
    A: FnMut(String, u16) -> AF,
    AF: std::future::Future<Output = bool>,
{
    let started = tokio::time::Instant::now();
    loop {
        let current = routes().await;
        let unresolved = current.contains(&Route::Unresolved);
        let mut endpoints: Vec<(String, u16)> = Vec::new();
        for endpoint in current.iter().filter_map(Route::proxy_endpoint) {
            if !endpoints.contains(&endpoint) {
                endpoints.push(endpoint);
            }
        }
        if endpoints.is_empty() && !unresolved {
            return true;
        }
        for (host, port) in endpoints {
            if accepts(host, port).await {
                return true;
            }
        }
        if started.elapsed() >= limit {
            return false;
        }
        tokio::time::sleep(interval).await;
    }
}

/// The URLs whose routes tell whether the user's proxy is up: the sync
/// server and every host the app, the CLI and Claude Code reach. A PAC often
/// sends the sync server direct and only some vendors through the proxy.
pub fn launch_probe_urls(server: &str) -> Vec<Url> {
    let mut urls: Vec<Url> = Url::parse(server).into_iter().collect();
    urls.extend(host_urls(&CLI_HOSTS));
    urls.extend(host_urls(&CLAUDE_HOSTS));
    urls.extend(host_urls(&["chatgpt.com"]));
    let mut seen: Vec<String> = Vec::new();
    urls.retain(|url| {
        let fresh = !seen.iter().any(|key| key == url.as_str());
        seen.push(url.as_str().to_string());
        fresh
    });
    urls
}

/// A login launch's wait for the user's proxy (network-privacy principle,
/// rules 1, 2 and 6: the proxy client may not be up yet right after login):
/// the app's own proxy variable, or the live route (PAC included) of any of
/// `urls`, must point at a proxy that accepts a connection. Returns within
/// `LAUNCH_PROXY_WAIT_LIMIT` plus a few seconds whatever DNS or PAC do.
pub async fn wait_for_launch_proxy(urls: Vec<Url>) -> bool {
    let own = env_proxy(&|name| std::env::var(name).ok(), true)
        .and_then(|value| Route::Http(normalize_env_url(&value)).proxy_endpoint());
    let waiting = wait_for_proxy(
        LAUNCH_PROXY_WAIT_LIMIT,
        LAUNCH_PROXY_POLL,
        move || {
            let urls = urls.clone();
            let own = own.clone();
            async move {
                let mut routes: Vec<Route> = own
                    .map(|(host, port)| Route::Http(format!("http://{host}:{port}")))
                    .into_iter()
                    .collect();
                let found = tokio::task::spawn_blocking(move || {
                    live_routes(&urls).into_iter().map(|(_, route)| route).collect::<Vec<_>>()
                })
                .await
                .unwrap_or_default();
                routes.extend(found);
                routes
            }
        },
        |host, port| async move {
            tokio::task::spawn_blocking(move || accepts(&host, port))
                .await
                .unwrap_or(false)
        },
    );
    tokio::time::timeout(LAUNCH_PROXY_WAIT_LIMIT + Duration::from_secs(5), waiting)
        .await
        .unwrap_or(false)
}

/// A proxy variable as a URL (a value without a scheme is `http://`).
fn normalize_env_url(value: &str) -> String {
    if value.contains("://") { value.to_string() } else { format!("http://{value}") }
}

#[cfg(test)]
mod tests {
    #[test]
    fn a_proxy_route_names_the_endpoint_to_check() {
        assert_eq!(
            Route::Http("http://127.0.0.1:7890".into()).proxy_endpoint(),
            Some(("127.0.0.1".into(), 7890))
        );
        assert_eq!(
            Route::Http("http://user:pw@proxy.lan".into()).proxy_endpoint(),
            Some(("proxy.lan".into(), 80))
        );
        assert_eq!(
            Route::Socks("[::1]:1080".into()).proxy_endpoint(),
            Some(("::1".into(), 1080))
        );
        assert_eq!(Route::Direct.proxy_endpoint(), None);
        assert_eq!(Route::Unresolved.proxy_endpoint(), None);
    }

    #[tokio::test]
    async fn a_login_launch_goes_ahead_once_the_proxy_answers() {
        let routes = std::sync::Mutex::new(vec![
            Route::Unresolved,
            Route::Unresolved,
            Route::Http("http://127.0.0.1:7890".into()),
        ]);
        let up = wait_for_proxy(
            Duration::from_secs(5),
            Duration::from_millis(1),
            || {
                let mut list = routes.lock().unwrap();
                let next = if list.len() > 1 { list.remove(0) } else { list[0].clone() };
                async move { vec![next] }
            },
            |host, port| async move { host == "127.0.0.1" && port == 7890 },
        )
        .await;
        assert!(up);
    }

    #[tokio::test]
    async fn a_split_pac_is_up_as_soon_as_the_vendor_proxy_answers() {
        let urls = launch_probe_urls("https://vibefriends.com");
        for host in ["api.anthropic.com", "chatgpt.com", "daily-cloudcode-pa.googleapis.com", "open.bigmodel.cn", "api.z.ai"] {
            assert!(urls.iter().any(|u| u.host_str() == Some(host)), "{host}");
        }
        assert_eq!(urls.iter().filter(|u| u.host_str() == Some("vibefriends.com")).count(), 1);
        let up = wait_for_proxy(
            Duration::from_secs(5),
            Duration::from_millis(1),
            || async { vec![Route::Direct, Route::Http("http://127.0.0.1:7890".into())] },
            |_, port| async move { port == 7890 },
        )
        .await;
        assert!(up);
    }

    #[test]
    fn a_bare_no_proxy_entry_is_that_host_only() {
        assert!(no_proxy_matches("kimi.com", "kimi.com"));
        assert!(!no_proxy_matches("api.kimi.com", "kimi.com"));
        assert!(no_proxy_matches("api.kimi.com", ".kimi.com"));
        assert!(no_proxy_matches("api.kimi.com", "*.kimi.com"));
    }

    #[tokio::test]
    async fn no_proxy_goes_ahead_at_once_a_silent_one_runs_out_the_limit() {
        // Nothing configured: nothing to wait for (the egress check gates the
        // vendor reads instead).
        let started = std::time::Instant::now();
        let up = wait_for_proxy(
            Duration::from_secs(5),
            Duration::from_millis(5),
            || async { vec![Route::Direct] },
            |_, _| async { false },
        )
        .await;
        assert!(up);
        assert!(started.elapsed() < Duration::from_secs(1));
        // A proxy that is set but never answers runs out the limit.
        let started = std::time::Instant::now();
        let up = wait_for_proxy(
            Duration::from_millis(30),
            Duration::from_millis(5),
            || async { vec![Route::Http("http://127.0.0.1:7890".into())] },
            |_, _| async { false },
        )
        .await;
        assert!(!up);
        assert!(started.elapsed() >= Duration::from_millis(30));
        assert!(!accepts("127.0.0.1", 1));
        let listener = std::net::TcpListener::bind("127.0.0.1:0").unwrap();
        assert!(accepts("127.0.0.1", listener.local_addr().unwrap().port()));
    }

    use super::*;

    fn no_env(_: &str) -> Option<String> {
        None
    }

    fn url(text: &str) -> Url {
        Url::parse(text).unwrap()
    }

    fn manual(server: &str, bypass: Option<&str>) -> ProxySettings {
        ProxySettings {
            proxy_enable: true,
            proxy_server: Some(server.into()),
            proxy_override: bypass.map(str::to_string),
            auto_config_url: None,
        }
    }

    fn no_pac(_: &str, _: &str) -> Option<String> {
        panic!("no PAC configured")
    }

    #[test]
    fn manual_proxy_single_value_and_disabled() {
        let target = url("https://chatgpt.com/backend-api/wham/usage");
        assert_eq!(
            route_for(&target, &manual("127.0.0.1:7890", None), &no_env, &no_pac),
            Route::Http("http://127.0.0.1:7890".into())
        );
        let mut off = manual("127.0.0.1:7890", None);
        off.proxy_enable = false;
        assert_eq!(route_for(&target, &off, &no_env, &no_pac), Route::Direct);
        assert_eq!(route_for(&target, &ProxySettings::default(), &no_env, &no_pac), Route::Direct);
    }

    /// The per-protocol form used to become an invalid proxy (direct).
    #[test]
    fn per_protocol_list_picks_the_entry_for_the_scheme() {
        let list = manual("http=127.0.0.1:7890;https=127.0.0.1:7892;socks=127.0.0.1:7891", None);
        assert_eq!(
            route_for(&url("https://cursor.com/"), &list, &no_env, &no_pac),
            Route::Http("http://127.0.0.1:7892".into())
        );
        assert_eq!(
            route_for(&url("http://example.test/"), &list, &no_env, &no_pac),
            Route::Http("http://127.0.0.1:7890".into())
        );
        let socks_only = manual("socks=127.0.0.1:7891", None);
        assert_eq!(
            route_for(&url("https://cursor.com/"), &socks_only, &no_env, &no_pac),
            Route::Socks("127.0.0.1:7891".into())
        );
        let http_only = manual("http=127.0.0.1:7890", None);
        assert_eq!(
            route_for(&url("https://cursor.com/"), &http_only, &no_env, &no_pac),
            Route::Http("http://127.0.0.1:7890".into())
        );
    }

    /// SOCKS addresses with a mistake in them.
    const UNREADABLE_SOCKS: [&str; 9] = [
        "my pc:7891",
        "127.0.0.1 :7891",
        "127.0.0.1：7891",
        "127.0.0.1;7891",
        "小明的电脑:7891",
        "127.0.0.1:7891:7891",
        "127.0.0.1:0",
        "::1:7891",
        "127.0.0.1:7891/proxy",
    ];

    #[test]
    fn socks_addresses_are_read_as_the_client_reads_them() {
        for (address, read) in [
            ("127.0.0.1:7891", "127.0.0.1:7891"),
            (" 127.0.0.1:7891// ", "127.0.0.1:7891"),
            ("Proxy.Corp:7891", "Proxy.Corp:7891"),
            ("[::1]:7891", "[::1]:7891"),
            ("user:p%40s s@proxy.corp:7891", "user:p%40s%20s@proxy.corp:7891"),
            // The default port of SOCKS.
            ("127.0.0.1", "127.0.0.1:1080"),
            ("[::1]", "[::1]:1080"),
            ("user:pw@proxy.corp", "user:pw@proxy.corp:1080"),
            // `socks=socks5://…` in a list.
            ("socks5://127.0.0.1:7891", "127.0.0.1:7891"),
            ("SOCKS://127.0.0.1", "127.0.0.1:1080"),
        ] {
            assert_eq!(socks_route(address), Route::Socks(read.into()), "{address}");
        }
        // Nor an empty one, another scheme, or one cut off before its port.
        let others = ["", ":7891", "socks5://", "http://127.0.0.1:7891", "127.0.0.1?:7891", "127.0.0.1#:7891"];
        for address in UNREADABLE_SOCKS.into_iter().chain(others) {
            assert_eq!(socks_route(address), Route::Unresolved, "{address}");
        }
    }

    #[test]
    fn the_relay_takes_the_socks_addresses_the_app_can_read() {
        for (value, endpoint) in [
            ("socks5://127.0.0.1:7891", "127.0.0.1:7891"),
            (" SOCKS5H://Proxy.Corp:7891/ ", "Proxy.Corp:7891"),
            ("socks://[::1]:7891", "[::1]:7891"),
            ("socks5://127.0.0.1", "127.0.0.1:1080"),
        ] {
            assert_eq!(socks5_endpoint(value).as_deref(), Some(endpoint), "{value}");
        }
        for value in ["socks4://127.0.0.1:7891", "socks5://user:pw@127.0.0.1:7891", "http://127.0.0.1:7890", "127.0.0.1:7891"] {
            assert_eq!(socks5_endpoint(value), None, "{value}");
        }
        for address in UNREADABLE_SOCKS {
            assert_eq!(socks5_endpoint(&format!("socks5://{address}")), None, "{address}");
        }
    }

    /// An entry that says something but cannot be read never means direct;
    /// empty ones, and those of protocols no request here uses, still do.
    #[test]
    fn a_list_nothing_can_be_read_from_is_not_direct() {
        let http = || Route::Http("http://127.0.0.1:7890".into());
        let socks = || Route::Socks("127.0.0.1:7891".into());
        // `ProxyServer`, then the route of an https and of an http address.
        for (server, https_route, http_route) in [
            ("http=my pc:7890;https=my pc:7890", Route::Unresolved, Route::Unresolved),
            ("https= ;http=my pc:7890;socks=my pc:7891", Route::Unresolved, Route::Unresolved),
            ("socks=127.0.0.1：7891", Route::Unresolved, Route::Unresolved),
            ("https=my pc:7890;ftp=127.0.0.1:21", Route::Unresolved, Route::Direct),
            // One that can be read is used, before or after a broken one.
            ("https=my pc:7890;http=127.0.0.1:7890", http(), http()),
            ("http=my pc:7890;https=my pc:7890;socks=socks5://127.0.0.1:7891", socks(), socks()),
            ("http=127.0.0.1:7890;socks=my pc:7891", http(), http()),
            ("http=;https= ;socks=", Route::Direct, Route::Direct),
            ("ftp=127.0.0.1:21", Route::Direct, Route::Direct),
            ("ftp=my pc:21;gopher=my pc:70", Route::Direct, Route::Direct),
        ] {
            let route = |target: &str| route_for(&url(target), &manual(server, None), &no_env, &no_pac);
            assert_eq!(route("https://chatgpt.com/"), https_route, "{server}");
            assert_eq!(route("http://example.test/"), http_route, "{server}");
        }
    }

    #[test]
    fn bypass_list_with_wildcards_and_local() {
        let settings = manual("127.0.0.1:7890", Some("*.bigmodel.cn;localhost;<local>;10.*"));
        for (target, expected) in [
            ("https://open.bigmodel.cn/", Route::Direct),
            ("http://localhost:3000/", Route::Direct),
            ("http://intranet/", Route::Direct),
            ("http://10.1.2.3/", Route::Direct),
            ("https://chatgpt.com/", Route::Http("http://127.0.0.1:7890".into())),
        ] {
            assert_eq!(route_for(&url(target), &settings, &no_env, &no_pac), expected, "{target}");
        }
    }

    /// PAC is evaluated by WinHTTP. The first proxy wins (no `DIRECT`
    /// fallback); a `DIRECT` answer is the user's rule; a PAC that cannot be
    /// evaluated falls back to the manual proxy when it is on, otherwise it
    /// is unresolved.
    #[test]
    fn pac_answers() {
        let pac = |answer: Option<&'static str>| ProxySettings {
            auto_config_url: Some("http://127.0.0.1:33331/pac".into()),
            ..ProxySettings::default()
        }
        .with_answer(answer);
        let target = url("https://chatgpt.com/");
        assert_eq!(pac(Some("127.0.0.1:7890;127.0.0.1:7891")).route(&target), Route::Http("http://127.0.0.1:7890".into()));
        assert_eq!(pac(Some("")).route(&target), Route::Direct);
        assert_eq!(pac(Some("socks=127.0.0.1:7891")).route(&target), Route::Socks("127.0.0.1:7891".into()));
        assert_eq!(pac(None).route(&target), Route::Unresolved);
        assert_eq!(Route::Unresolved.reqwest_proxy().as_deref(), Some(FAIL_CLOSED_PROXY));
        let mut both = pac(None);
        both.settings.proxy_enable = true;
        both.settings.proxy_server = Some("127.0.0.1:7890".into());
        assert_eq!(both.route(&target), Route::Http("http://127.0.0.1:7890".into()));
    }

    struct WithAnswer {
        settings: ProxySettings,
        answer: Option<&'static str>,
    }
    impl ProxySettings {
        fn with_answer(self, answer: Option<&'static str>) -> WithAnswer {
            WithAnswer { settings: self, answer }
        }
    }
    impl WithAnswer {
        fn route(&self, target: &Url) -> Route {
            let answer = self.answer;
            route_for(target, &self.settings, &no_env, &|_, _| answer.map(str::to_string))
        }
    }

    fn pac_proxy(scheme: PacScheme, host: &str, port: u16) -> PacEntry {
        PacEntry::Proxy { scheme, host: host.into(), port }
    }

    /// WinHTTP's entries, through the route the app uses.
    fn pac_route(target: &str, entries: &[PacEntry]) -> Route {
        let settings = ProxySettings { auto_config_url: Some("http://127.0.0.1:33331/pac".into()), ..ProxySettings::default() };
        let answer = pac_answer(entries, &Default::default());
        route_for(&url(target), &settings, &no_env, &|_, _| answer.clone())
    }

    /// vibe-usage-windows#203: a SOCKS-only PAC (`SOCKS5 a; SOCKS a`, as
    /// SwitchyOmega exports it) is a SOCKS proxy, not direct. The first entry
    /// wins; an answer the app cannot use is unresolved, never direct.
    #[test]
    fn pac_entries_become_routes() {
        use PacScheme::{Http, Https, Other, Socks};
        let target = "https://api.anthropic.com/v1/messages";
        let socks = [pac_proxy(Socks, "127.0.0.1", 7891), pac_proxy(Socks, "127.0.0.1", 7891), PacEntry::Direct];
        assert_eq!(pac_route(target, &socks), Route::Socks("127.0.0.1:7891".into()));
        assert_eq!(Route::Socks("127.0.0.1:7891".into()).reqwest_proxy().as_deref(), Some("socks5h://127.0.0.1:7891"));
        let mixed = [pac_proxy(Http, "127.0.0.1", 7890), pac_proxy(Socks, "127.0.0.1", 7891), PacEntry::Direct];
        assert_eq!(pac_route(target, &mixed), Route::Http("http://127.0.0.1:7890".into()));
        assert_eq!(pac_route(target, &[PacEntry::Direct, pac_proxy(Http, "127.0.0.1", 7890)]), Route::Direct);
        // An HTTPS entry WinHTTP reports itself is an HTTP proxy to the
        // script's marks (none here), as in the CLI.
        assert_eq!(pac_route(target, &[pac_proxy(Https, "proxy.corp", 8443)]), Route::Http("http://proxy.corp:8443".into()));
        // An IPv6 literal gets brackets.
        assert_eq!(pac_route(target, &[pac_proxy(Socks, "::1", 1080)]), Route::Socks("[::1]:1080".into()));
        // Unresolved, never direct: nothing, a scheme the app cannot use, no
        // host, or no port (the CLI's `address()` stops there too).
        for entries in [
            vec![],
            vec![pac_proxy(Other, "h", 21)],
            vec![pac_proxy(Http, " ", 7890)],
            vec![pac_proxy(Socks, "::1", 0)],
            vec![pac_proxy(Http, "proxy.corp", 0)],
        ] {
            assert_eq!(pac_route(target, &entries), Route::Unresolved, "{entries:?}");
        }
    }

    /// A SOCKS-only PAC reaches the CLI as SOCKS (it tunnels SOCKS5 itself)
    /// and gives Claude Code no proxy (the app then does not start it).
    #[test]
    fn a_socks_only_pac_is_not_direct_for_children() {
        let settings = ProxySettings { auto_config_url: Some("http://127.0.0.1:33331/pac".into()), ..ProxySettings::default() };
        let evaluate = |_: &str, target: &str| {
            let domestic = url(target).host_str().is_some_and(|host| host == "vibefriends.com" || host == "open.bigmodel.cn");
            let entries = if domestic {
                vec![PacEntry::Direct]
            } else {
                vec![pac_proxy(PacScheme::Socks, "127.0.0.1", 7891), PacEntry::Direct]
            };
            pac_answer(&entries, &Default::default())
        };
        let routes: Vec<(String, Route)> = cli_urls(None, Some("https://vibefriends.com"))
            .iter()
            .map(|u| (u.host_str().unwrap().to_string(), route_for(u, &settings, &no_env, &evaluate)))
            .collect();
        assert!(routes.iter().any(|(host, route)| host == "api.anthropic.com" && *route == Route::Socks("127.0.0.1:7891".into())));
        let cli = proxy_variables(&routes, &no_env, true, true);
        assert!(cli.contains(&("ALL_PROXY", "socks5://127.0.0.1:7891".into())));
        assert!(cli.contains(&("HTTPS_PROXY", "socks5://127.0.0.1:7891".into())));
        assert!(cli.contains(&("NODE_USE_ENV_PROXY", "0".into())));
        assert!(cli.contains(&("NO_PROXY", "localhost,127.0.0.1,::1,[::1],vibefriends.com,open.bigmodel.cn".into())));
        assert!(proxy_variables(&routes, &no_env, false, false).is_empty());
    }

    /// The PAC answered SOCKS for the registry, nothing for Cursor and Claude
    /// (a timeout) and DIRECT for the sync server. A vendor without an answer
    /// never borrows another host's proxy: everything not direct goes to the
    /// closed port this round, so it gets no request at all; the sync server
    /// stays direct.
    #[test]
    fn an_unresolved_host_never_borrows_another_hosts_proxy() {
        let settings = ProxySettings { auto_config_url: Some("http://127.0.0.1:33331/pac".into()), ..ProxySettings::default() };
        let evaluate = |_: &str, target: &str| match url(target).host_str() {
            Some("registry.npmjs.org") => pac_answer(&[pac_proxy(PacScheme::Socks, "127.0.0.1", 7891)], &Default::default()),
            Some("vibefriends.com") => pac_answer(&[PacEntry::Direct], &Default::default()),
            Some("cursor.com" | "claude.ai") => None,
            _ => pac_answer(&[pac_proxy(PacScheme::Http, "127.0.0.1", 7890), PacEntry::Direct], &Default::default()),
        };
        let routes = |urls: Vec<Url>| -> Vec<(String, Route)> {
            urls.iter()
                .map(|u| (u.host_str().unwrap().to_string(), route_for(u, &settings, &no_env, &evaluate)))
                .collect()
        };
        let cli_routes = routes(cli_urls(None, Some("https://vibefriends.com")));
        assert!(cli_routes.contains(&("cursor.com".into(), Route::Unresolved)));
        assert!(cli_routes.contains(&("registry.npmjs.org".into(), Route::Socks("127.0.0.1:7891".into()))));
        let cli = proxy_variables(&cli_routes, &no_env, true, true);
        assert_eq!(
            cli,
            vec![
                ("HTTPS_PROXY", FAIL_CLOSED_PROXY.into()),
                ("HTTP_PROXY", FAIL_CLOSED_PROXY.into()),
                ("NODE_USE_ENV_PROXY", "1".into()),
                ("NO_PROXY", "localhost,127.0.0.1,::1,[::1],vibefriends.com".into()),
            ]
        );
        // Neither the SOCKS nor the HTTP proxy is named anywhere.
        assert!(!cli.iter().any(|(_, value)| value.contains(":7890") || value.contains(":7891")));
        let claude = proxy_variables(&routes(host_urls(&CLAUDE_HOSTS)), &no_env, false, false);
        assert!(claude.contains(&("HTTPS_PROXY", FAIL_CLOSED_PROXY.into())));
        assert!(!claude.iter().any(|(_, value)| value.contains(":7890")));
    }

    /// One request to the loopback PAC server: the request line (read with a
    /// timeout), then the PAC whose `FindProxyForURL` returns `answer` for the
    /// path, or a 404. `/hang.pac` sets `hang_entered`, then takes the
    /// connection and says nothing until `release` (at most 30 s).
    #[cfg(windows)]
    fn serve_pac(
        mut stream: std::net::TcpStream,
        release: &std::sync::atomic::AtomicBool,
        hang_entered: &std::sync::atomic::AtomicBool,
        hits: &std::sync::Mutex<Vec<(String, bool)>>,
    ) {
        use std::io::{Read, Write};
        let _ = stream.set_nonblocking(false);
        let _ = stream.set_read_timeout(Some(Duration::from_secs(5)));
        let mut head = Vec::new();
        let mut chunk = [0u8; 1024];
        while !head.windows(4).any(|end| end == b"\r\n\r\n") && head.len() < 16 * 1024 {
            match stream.read(&mut chunk) {
                Ok(0) | Err(_) => break,
                Ok(read) => head.extend_from_slice(&chunk[..read]),
            }
        }
        let head = String::from_utf8_lossy(&head).to_string();
        let path = head.split_whitespace().nth(1).unwrap_or_default().to_string();
        // Only whether a request carried credentials, never what they were.
        let authorized = head.lines().any(|line| line.to_ascii_lowercase().starts_with("authorization:"));
        hits.lock().unwrap().push((path.clone(), authorized));
        if path == "/signin.pac" {
            // A server that wants a Windows sign-in and never completes one.
            let _ = stream.write_all(b"HTTP/1.1 401 Unauthorized\r\nWWW-Authenticate: NTLM\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
            return;
        }
        if path == "/proxyauth.pac" {
            let _ = stream.write_all(b"HTTP/1.1 407 Proxy Authentication Required\r\nProxy-Authenticate: NTLM\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
            return;
        }
        if path == "/hang.pac" {
            hang_entered.store(true, std::sync::atomic::Ordering::SeqCst);
            let until = Instant::now() + Duration::from_secs(30);
            while !release.load(std::sync::atomic::Ordering::SeqCst) && Instant::now() < until {
                std::thread::sleep(Duration::from_millis(20));
            }
        }
        let answer = match path.as_str() {
            "/socks.pac" => Some(r#""SOCKS5 127.0.0.1:7891; SOCKS 127.0.0.1:7891; DIRECT""#),
            "/split.pac" => Some(r#"host == "open.bigmodel.cn" ? "DIRECT" : "PROXY 127.0.0.1:7890; SOCKS5 127.0.0.1:7891; DIRECT""#),
            "/socks5-direct.pac" => Some(r#""SOCKS5 127.0.0.1:7891; DIRECT""#),
            "/socks5.pac" => Some(r#""SOCKS5 127.0.0.1:7891""#),
            "/hang.pac" => Some(r#""DIRECT""#),
            "/broken.pac" => Some("("),
            _ => None,
        };
        let response = match answer {
            Some(answer) => {
                let body = format!("function FindProxyForURL(url, host) {{ return {answer}; }}");
                format!(
                    "HTTP/1.1 200 OK\r\nContent-Type: application/x-ns-proxy-autoconfig\r\nContent-Length: {}\r\nConnection: close\r\n\r\n{body}",
                    body.len()
                )
            }
            None => "HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n".to_string(),
        };
        let _ = stream.write_all(response.as_bytes());
    }

    /// The real chain (the app's read, the rewritten copy, WinHTTP), against
    /// PAC files served on loopback: the answers the old call got wrong or
    /// could not give, and a PAC server that never answers (Windows CI only).
    #[cfg(windows)]
    #[test]
    fn winhttp_evaluates_socks_proxy_direct_and_broken_pacs() {
        use std::sync::atomic::{AtomicBool, Ordering};
        use std::sync::Arc;
        let listener = std::net::TcpListener::bind("127.0.0.1:0").unwrap();
        listener.set_nonblocking(true).unwrap();
        let port = listener.local_addr().unwrap().port();
        let (stop, release) = (Arc::new(AtomicBool::new(false)), Arc::new(AtomicBool::new(false)));
        let hang_entered = Arc::new(AtomicBool::new(false));
        let hits = Arc::new(std::sync::Mutex::new(Vec::<(String, bool)>::new()));
        let hits_of = |path: &str| hits.lock().unwrap().iter().filter(|(hit, _)| hit == path).count();
        // Whether the `nth` request for `path` carried credentials.
        let authorized = |path: &str, nth: usize| hits.lock().unwrap().iter().filter(|(hit, _)| hit == path).nth(nth).map(|(_, with)| *with);
        let server = {
            let (stop, release, hang_entered, hits) = (stop.clone(), release.clone(), hang_entered.clone(), hits.clone());
            std::thread::spawn(move || {
                let mut workers = Vec::new();
                while !stop.load(Ordering::SeqCst) {
                    match listener.accept() {
                        Ok((stream, _)) => {
                            let (release, hang_entered, hits) = (release.clone(), hang_entered.clone(), hits.clone());
                            workers.push(std::thread::spawn(move || serve_pac(stream, &release, &hang_entered, &hits)));
                        }
                        Err(error) if error.kind() == std::io::ErrorKind::WouldBlock => {
                            std::thread::sleep(Duration::from_millis(10));
                        }
                        Err(_) => break,
                    }
                }
                for worker in workers {
                    let _ = worker.join();
                }
            })
        };
        // A port nothing listens on: bound once, then let go.
        let closed = std::net::TcpListener::bind("127.0.0.1:0").unwrap().local_addr().unwrap().port();
        let pac = |name: &str| format!("http://127.0.0.1:{port}/{name}");
        let anthropic = "https://api.anthropic.com/";
        assert_eq!(evaluate_pac(&pac("socks.pac"), anthropic).as_deref(), Some("socks=127.0.0.1:7891"));
        assert_eq!(evaluate_pac(&pac("split.pac"), anthropic).as_deref(), Some("127.0.0.1:7890"));
        assert_eq!(evaluate_pac(&pac("split.pac"), "https://open.bigmodel.cn/").as_deref(), Some(""));
        assert_eq!(evaluate_pac(&pac("broken.pac"), anthropic), None);
        assert_eq!(evaluate_pac(&pac("missing.pac"), anthropic), None);
        assert_eq!(evaluate_pac(&format!("http://127.0.0.1:{closed}/closed.pac"), anthropic), None);
        // WinHTTP alone skips `SOCKS5` (#204 pinned `SOCKS5 a; DIRECT` as
        // direct and `SOCKS5 a` as no answer); the rewritten copy is SOCKS (#205).
        assert_eq!(evaluate_pac(&pac("socks5-direct.pac"), anthropic).as_deref(), Some("socks=127.0.0.1:7891"));
        assert_eq!(evaluate_pac(&pac("socks5.pac"), anthropic).as_deref(), Some("socks=127.0.0.1:7891"));
        // A PAC server that takes the connection and never answers: the app's
        // read gives up (3 s timeouts), then the server is let go.
        let started = Instant::now();
        let hung = evaluate_pac(&pac("hang.pac"), anthropic);
        let took = started.elapsed();
        // Written past the test harness's capture, so CI's log shows how long
        // the read waited.
        let _ = std::io::Write::write_all(
            &mut std::io::stderr(),
            format!("winhttp hang.pac: {hung:?} after {} ms\n", took.as_millis()).as_bytes(),
        );
        assert_eq!(hung, None);
        // The server really held the request (not a failure before it).
        assert!(hang_entered.load(Ordering::SeqCst));
        assert!(took < Duration::from_secs(12), "{took:?}");
        // Option B: a server that asks for a sign-in has WinHTTP read the
        // script at its own address (more requests than the app's one), with
        // no rewritten copy; it never signs in here, so the answer stays
        // unresolved, not direct. A 404 or a server that never answers is the
        // app's one request only.
        // The app's own read of a server asking for a sign-in (401) or a
        // proxy sign-in (407): one request, without credentials, and `SignIn`.
        for path in ["signin.pac", "proxyauth.pac"] {
            let before = hits_of(&format!("/{path}"));
            assert_eq!(crate::pac_script::read_script(&pac(path)), crate::pac_script::ScriptRead::SignIn, "{path}");
            assert_eq!(hits_of(&format!("/{path}")), before + 1, "{path}: no retry with an identity");
            assert_eq!(authorized(&format!("/{path}"), before), Some(false), "{path}: no credentials");
        }
        crate::pac_script::LAST_SERVED_PORT.with(|last| last.set(0));
        let before = hits_of("/signin.pac");
        assert_eq!(evaluate_pac(&pac("signin.pac"), anthropic), None);
        assert!(hits_of("/signin.pac") >= before + 2, "{:?}", hits.lock().unwrap());
        assert_eq!(authorized("/signin.pac", before), Some(false), "the app's own read: no credentials");
        assert_eq!(crate::pac_script::LAST_SERVED_PORT.with(|last| last.get()), 0, "no copy served");
        assert_eq!(hits_of("/missing.pac"), 1);
        assert_eq!(hits_of("/hang.pac"), 1);
        release.store(true, Ordering::SeqCst);
        std::thread::sleep(Duration::from_secs(2));
        stop.store(true, Ordering::SeqCst);
        server.join().unwrap();
    }

    /// An HTTP proxy the script named with `HTTPS` (rewritten to `PROXY` for
    /// WinHTTP) is a TLS proxy; an address named both ways cannot be told
    /// apart (the CLI's rule, vibe-cafe/vibe-usage#273).
    #[test]
    fn a_proxy_the_script_named_with_https_is_a_tls_proxy() {
        use crate::pac_script::{rewrite, PacMarks};
        let marks = rewrite("if (host == 'x') return 'HTTPS p.example:8443; PROXY q:3128'; return \"HTTPS [::1]:8443\";").marks;
        let route = |host: &str, port: u16, marks: &PacMarks| {
            let settings = ProxySettings { auto_config_url: Some("http://127.0.0.1:33331/pac".into()), ..ProxySettings::default() };
            let answer = pac_answer(&[pac_proxy(PacScheme::Http, host, port)], marks);
            route_for(&url("https://api.anthropic.com/"), &settings, &no_env, &|_, _| answer.clone())
        };
        assert_eq!(route("p.example", 8443, &marks), Route::Http("https://p.example:8443".into()));
        assert_eq!(route("::1", 8443, &marks), Route::Http("https://[::1]:8443".into()));
        assert_eq!(route("q", 3128, &marks), Route::Http("http://q:3128".into()));
        let both = PacMarks { tls: vec!["p.example:8443".into()], plain: vec!["p.example:8443".into()], tls_unknown: false };
        assert_eq!(route("p.example", 8443, &both), Route::Unresolved);
        let no_port = PacMarks { tls: vec!["p.example".into()], plain: vec![], tls_unknown: false };
        assert_eq!(route("p.example", 8443, &no_port), Route::Http("https://p.example:8443".into()));
        // An `HTTPS` address put together at run time: no HTTP proxy can be
        // told apart; SOCKS and DIRECT answers are unaffected.
        let unknown = rewrite("return \"HTTPS \" + addr;").marks;
        assert!(unknown.tls_unknown);
        assert_eq!(route("q", 3128, &unknown), Route::Unresolved);
        assert_eq!(pac_answer(&[pac_proxy(PacScheme::Socks, "127.0.0.1", 1080)], &unknown).as_deref(), Some("socks=127.0.0.1:1080"));
        assert_eq!(pac_answer(&[PacEntry::Direct], &unknown).as_deref(), Some(""));
        // An HTTPS entry WinHTTP reports itself goes through the same checks.
        assert_eq!(pac_answer(&[pac_proxy(PacScheme::Https, "q", 3128)], &unknown), None);
        assert_eq!(pac_answer(&[pac_proxy(PacScheme::Https, "p.example", 8443)], &both), None);
        assert_eq!(pac_answer(&[pac_proxy(PacScheme::Https, "p.example", 8443)], &marks).as_deref(), Some("https://p.example:8443"));
        // A TLS proxy goes to reqwest and the children as `https://`.
        assert_eq!(Route::Http("https://p.example:8443".into()).proxy_endpoint(), Some(("p.example".into(), 8443)));
    }

    /// The CLI's PAC cases (vibe-cafe/vibe-usage#273) through the real chain:
    /// the app reads the file, WinHTTP evaluates the rewritten copy, and the
    /// copy's listener is closed afterwards (Windows CI only).
    #[cfg(windows)]
    #[test]
    fn winhttp_follows_the_rewritten_keywords() {
        let dir = tempfile::tempdir().unwrap();
        let count = std::cell::Cell::new(0);
        let pac = |body: &str| {
            count.set(count.get() + 1);
            let path = dir.path().join(format!("case-{}.pac", count.get()));
            std::fs::write(&path, body).unwrap();
            Url::from_file_path(&path).unwrap().to_string()
        };
        let returns = |answer: &str| pac(&format!("function FindProxyForURL(url, host) {{ return \"{answer}\"; }}"));
        let route = |pac: &str, target: &str| {
            let settings = ProxySettings { auto_config_url: Some(pac.into()), ..ProxySettings::default() };
            route_for(&url(target), &settings, &no_env, &|pac, target| evaluate_pac(pac, target))
        };
        let a = "https://a.example/";
        let socks = || Route::Socks("127.0.0.1:1080".into());
        let http = || Route::Http("http://127.0.0.1:7890".into());
        let tls = || Route::Http("https://127.0.0.1:8443".into());
        // The CLI's KEYWORD_CASES (test/server-system-proxy.test.js), case for case.
        for (answer, expected) in [
            ("SOCKS5 127.0.0.1:1080; DIRECT", socks()),
            ("socks5 127.0.0.1:1080; DIRECT", socks()),
            ("SOCKS5 127.0.0.1:1080; SOCKS 127.0.0.1:1080; DIRECT", socks()),
            ("HTTPS 127.0.0.1:8443; DIRECT", tls()),
            ("PROXY 127.0.0.1:7890; DIRECT", http()),
            ("PROXY 127.0.0.1:7890; SOCKS5 127.0.0.1:1080; DIRECT", http()),
            ("SOCKS5 127.0.0.1:1080", socks()),
            ("https 127.0.0.1:8443; DIRECT", tls()),
            ("DIRECT", Route::Direct),
        ] {
            assert_eq!(route(&returns(answer), a), expected, "{answer}");
        }
        // The CLI's SCRIPT_CASES, case for case: keywords live in string
        // literals only, and an `HTTPS` address built at run time cannot be
        // told from a plain one.
        let proxies = r#"var proxies = { https: "PROXY 127.0.0.1:7890", socks5: "SOCKS5 127.0.0.1:1080; DIRECT" };"#;
        for (script, expected) in [
            (format!("{proxies}\nfunction FindProxyForURL(url, host) {{ return proxies.https || \"DIRECT\"; }}"), http()),
            (format!("{proxies}\nfunction FindProxyForURL(url, host) {{ return proxies.socks5 || \"DIRECT\"; }}"), socks()),
            (r#"function FindProxyForURL(url, host) { var a = "127.0.0.1:1080"; return "SOCKS5 " + a + "; DIRECT"; }"#.to_string(), socks()),
            (r#"function FindProxyForURL(url, host) { var a = "127.0.0.1:8443"; return "HTTPS " + a + "; DIRECT"; }"#.to_string(), Route::Unresolved),
            (
                r#"function FindProxyForURL(url, host) { var port = 8443; return "HTTPS 127.0.0.1:" + port + "; DIRECT"; }"#.to_string(),
                Route::Unresolved,
            ),
            ("function FindProxyForURL(url, host) { var port = 8443; return `HTTPS 127.0.0.1:${port}; DIRECT`; }".to_string(), Route::Unresolved),
            (
                "function FindProxyForURL(url, host) {\n  // HTTPS 10.0.0.1:443 in a comment is not an entry\n  if (/^https? \"x/.test(url)) return \"DIRECT\";\n  return `SOCKS5 127.0.0.1:${1000 + 80}; DIRECT`;\n}".to_string(),
                socks(),
            ),
        ] {
            assert_eq!(route(&pac(&script), a), expected, "{script}");
        }
        // A bracketed property named like a keyword keeps its name too.
        let bracket = r#"function FindProxyForURL(url, host) { var P = {"https": "PROXY 127.0.0.1:7890"}; return P["https"] || "DIRECT"; }"#;
        assert_eq!(route(&pac(bracket), a), http());
        // The copy was served on loopback, and its listener is closed now.
        let served = crate::pac_script::LAST_SERVED_PORT.with(|last| last.get());
        assert!(served > 0);
        assert!(std::net::TcpStream::connect(("127.0.0.1", served)).is_err(), "port {served} still open");
        // The same address named with HTTPS and with PROXY: unresolved.
        let both = pac(
            "function FindProxyForURL(url, host) {\n  if (host == \"a.example\") return \"HTTPS 127.0.0.1:8443; DIRECT\";\n  return \"PROXY 127.0.0.1:8443\";\n}\n",
        );
        assert_eq!(route(&both, a), Route::Unresolved);
        assert_eq!(route(&both, "https://b.example/"), Route::Unresolved);
        // `https:` in the script is not a keyword.
        let scheme = pac(
            "function FindProxyForURL(url, host) {\n  if (url.substring(0, 6) == \"https:\") return \"PROXY 127.0.0.1:7890; DIRECT\";\n  return \"DIRECT\";\n}\n",
        );
        assert_eq!(route(&scheme, a), Route::Http("http://127.0.0.1:7890".into()));
        assert_eq!(route(&scheme, "http://a.example/"), Route::Direct);
        // A script that cannot be read or is too big: unresolved, never direct.
        let missing = Url::from_file_path(dir.path().join("missing.pac")).unwrap().to_string();
        assert_eq!(route(&missing, a), Route::Unresolved);
        let big = format!("function FindProxyForURL(url, host) {{ return \"DIRECT\"; }}\n//{}\n", "x".repeat(1024 * 1024));
        assert_eq!(route(&pac(&big), a), Route::Unresolved);
    }

    /// A gfwlist-sized PAC (about 300 KB of rules, `SOCKS5 …; DIRECT` at the
    /// end of each) over one batch of 20 hosts, through the real chain, well
    /// within the batch's 6 s; the time is written past the harness's capture
    /// for CI's log (Windows CI only). CI before one copy per batch: 868 and
    /// 916 ms.
    #[cfg(windows)]
    #[test]
    fn a_gfwlist_sized_pac_over_one_batch() {
        let dir = tempfile::tempdir().unwrap();
        let mut script = String::from("function FindProxyForURL(url, host) {\n");
        let mut rules = 0;
        while script.len() < 300 * 1024 {
            script.push_str(&format!(
                "  if (dnsDomainIs(host, \".d{rules}.example\") || shExpMatch(host, \"*.s{rules}.example\")) return \"SOCKS5 127.0.0.1:1080; DIRECT\";\n"
            ));
            rules += 1;
        }
        script.push_str("  return \"DIRECT\";\n}\n");
        let path = dir.path().join("gfwlist.pac");
        std::fs::write(&path, &script).unwrap();
        let settings = ProxySettings { auto_config_url: Some(Url::from_file_path(&path).unwrap().to_string()), ..ProxySettings::default() };
        let urls: Vec<Url> = (0..20)
            .map(|i| url(&if i % 2 == 0 { format!("https://h{i}.d{}.example/", i * 100) } else { format!("https://h{i}.unlisted.example/") }))
            .collect();
        let started = Instant::now();
        let routes = routes_with(&urls, &settings, &no_env);
        let took = started.elapsed();
        let count = |wanted: fn(&Route) -> bool| routes.iter().filter(|(_, route)| wanted(route)).count();
        let _ = std::io::Write::write_all(
            &mut std::io::stderr(),
            format!(
                "winhttp gfwlist batch: {rules} rules, {} KB, {} hosts, {} ms; socks {}, direct {}, unresolved {}\n",
                script.len() / 1024,
                urls.len(),
                took.as_millis(),
                count(|route| matches!(route, Route::Socks(_))),
                count(|route| *route == Route::Direct),
                count(|route| *route == Route::Unresolved),
            )
            .as_bytes(),
        );
        assert_eq!(count(|route| *route == Route::Socks("127.0.0.1:1080".into())), 10);
        assert_eq!(count(|route| *route == Route::Direct), 10);
        // Host by host: the listed ones through SOCKS, the others direct.
        for (i, (host, route)) in routes.iter().enumerate() {
            let expected = if i % 2 == 0 { Route::Socks("127.0.0.1:1080".into()) } else { Route::Direct };
            assert_eq!(*route, expected, "{host}");
        }
        assert!(took < Duration::from_secs(4), "{took:?}");
    }

    #[test]
    fn the_apps_own_proxy_variables_come_first() {
        let env = |name: &str| (name == "HTTPS_PROXY").then(|| "http://corp:8080".to_string());
        assert_eq!(
            route_for(&url("https://chatgpt.com/"), &manual("127.0.0.1:7890", None), &env, &no_pac),
            Route::Http("http://corp:8080".into())
        );
        let socks = |name: &str| (name == "ALL_PROXY").then(|| "socks5://127.0.0.1:7891".to_string());
        assert_eq!(
            route_for(&url("https://chatgpt.com/"), &ProxySettings::default(), &socks, &no_pac),
            Route::Socks("127.0.0.1:7891".into())
        );
    }

    #[test]
    fn reqwest_proxy_urls() {
        assert_eq!(Route::Http("http://h:1".into()).reqwest_proxy().as_deref(), Some("http://h:1"));
        assert_eq!(Route::Socks("h:1".into()).reqwest_proxy().as_deref(), Some("socks5h://h:1"));
        assert_eq!(Route::Direct.reqwest_proxy(), None);
        // Fail closed: an unresolvable PAC never means direct.
        assert_eq!(Route::Unresolved.reqwest_proxy().as_deref(), Some(FAIL_CLOSED_PROXY));
    }

    /// The baseline parser's cases, through the route the app now uses.
    #[test]
    fn baseline_proxy_server_cases_still_route() {
        let https = |server: &str| route_for(&url("https://chatgpt.com/"), &manual(server, None), &no_env, &no_pac);
        assert_eq!(https("http=127.0.0.1:7890;https= ;"), Route::Http("http://127.0.0.1:7890".into()));
        assert_eq!(https("http=127.0.0.1:7890;https=bad:port"), Route::Http("http://127.0.0.1:7890".into()));
        assert_eq!(https("user:p=ss@proxy.corp:8080"), Route::Http("http://user:p%3Dss@proxy.corp:8080".into()));
        // https without its own entry takes the HTTP entry first, as before.
        assert_eq!(https("http=127.0.0.1:7890;socks=127.0.0.1:7891"), Route::Http("http://127.0.0.1:7890".into()));
        assert_eq!(https("socks=127.0.0.1:7891"), Route::Socks("127.0.0.1:7891".into()));
    }

    #[test]
    fn no_proxy_applies_to_the_apps_own_proxy_variables() {
        let env = |name: &str| match name {
            "HTTP_PROXY" => Some("http://corp:8080".to_string()),
            "NO_PROXY" => Some("127.0.0.1,.corp.example,10.0.0.0/8".to_string()),
            _ => None,
        };
        let route = |target: &str| route_for(&url(target), &ProxySettings::default(), &env, &no_pac);
        assert_eq!(route("http://127.0.0.1:8080/backend-api/wham/usage"), Route::Direct);
        assert_eq!(route("https://api.corp.example/"), Route::Direct);
        assert_eq!(route("https://10.1.2.3/"), Route::Direct);
        assert_eq!(route("https://chatgpt.com/"), Route::Http("http://corp:8080".into()));
        assert!(no_proxy_matches("anything.example", "*"));
        assert!(!no_proxy_matches("notcorp.example", "corp.example"));
    }

    fn vars(routes: &[(&str, Route)], env: &[(&str, &str)], allow_socks: bool, node_switch: bool) -> Vec<(&'static str, String)> {
        let routes: Vec<(String, Route)> = routes.iter().map(|(h, r)| (h.to_string(), r.clone())).collect();
        let env: Vec<(String, String)> = env.iter().map(|(k, v)| (k.to_string(), v.to_string())).collect();
        proxy_variables(&routes, &|name| env.iter().find(|(k, _)| k == name).map(|(_, v)| v.clone()), allow_socks, node_switch)
    }

    #[test]
    fn cli_variables_for_an_http_proxy_with_pac_direct_hosts() {
        let out = vars(
            &[
                ("cursor.com", Route::Http("http://127.0.0.1:7890".into())),
                ("open.bigmodel.cn", Route::Direct),
            ],
            &[("NO_PROXY", "corp.example")],
            true,
            true,
        );
        assert_eq!(
            out,
            vec![
                ("HTTPS_PROXY", "http://127.0.0.1:7890".into()),
                ("HTTP_PROXY", "http://127.0.0.1:7890".into()),
                ("NODE_USE_ENV_PROXY", "1".into()),
                ("NO_PROXY", "corp.example,localhost,127.0.0.1,::1,[::1],open.bigmodel.cn".into()),
            ]
        );
    }

    #[test]
    fn socks_goes_to_the_cli_without_the_switch_and_never_to_claude() {
        let routes = [("api.anthropic.com", Route::Socks("127.0.0.1:7891".into()))];
        let cli = vars(&routes, &[], true, true);
        assert!(cli.contains(&("HTTPS_PROXY", "socks5://127.0.0.1:7891".into())));
        assert!(cli.contains(&("ALL_PROXY", "socks5://127.0.0.1:7891".into())));
        assert!(cli.contains(&("NODE_USE_ENV_PROXY", "0".into())));
        assert!(vars(&routes, &[], false, false).is_empty());
    }

    /// A PAC that cannot be evaluated sends children to a closed port.
    #[test]
    fn an_unresolved_pac_fails_closed_for_children() {
        let out = vars(&[("cursor.com", Route::Unresolved), ("open.bigmodel.cn", Route::Direct)], &[], true, true);
        assert!(out.contains(&("HTTPS_PROXY", FAIL_CLOSED_PROXY.into())));
        assert!(out.contains(&("NO_PROXY", "localhost,127.0.0.1,::1,[::1],open.bigmodel.cn".into())));
    }

    #[test]
    fn an_http_proxy_alone_also_covers_https_for_children() {
        let out = vars(&[], &[("HTTP_PROXY", "127.0.0.1:7890")], true, true);
        assert!(out.contains(&("HTTP_PROXY", "http://127.0.0.1:7890".into())));
        assert!(out.contains(&("HTTPS_PROXY", "http://127.0.0.1:7890".into())));
    }

    #[test]
    fn nothing_to_follow_keeps_the_old_cli_variables() {
        assert_eq!(
            vars(&[("a", Route::Direct)], &[], true, true),
            vec![("NODE_USE_ENV_PROXY", "1".into()), ("NO_PROXY", "localhost,127.0.0.1,::1,[::1]".into())]
        );
        assert!(vars(&[("a", Route::Direct)], &[], false, false).is_empty());
    }

    #[test]
    fn the_users_scheme_less_proxy_gets_a_scheme_and_all_proxy_wins() {
        let out = vars(&[], &[("HTTPS_PROXY", "127.0.0.1:7890")], true, true);
        assert!(out.contains(&("HTTPS_PROXY", "http://127.0.0.1:7890".into())));
        assert!(out.contains(&("NODE_USE_ENV_PROXY", "1".into())));
        let all = vars(
            &[("cursor.com", Route::Direct), ("a", Route::Http("http://127.0.0.1:7890".into()))],
            &[("ALL_PROXY", "socks5://127.0.0.1:7891")],
            true,
            true,
        );
        assert_eq!(
            all,
            vec![("NODE_USE_ENV_PROXY", "0".into()), ("NO_PROXY", "localhost,127.0.0.1,::1,[::1]".into())]
        );
        assert!(has_own_proxy(&|name: &str| (name == "all_proxy").then(|| "x".to_string())));
    }

    /// HTTP proxy addresses with a mistake in them, as a variable holds them.
    const UNREADABLE_HTTP: [&str; 6] = [
        "http://127.0.0.1 :7890",
        "127.0.0.1：7890",
        "my pc:7890",
        "\"http://127.0.0.1:7890\"",
        "http://127.0.0.1:7890:7890",
        "http://user:pa#ss@127.0.0.1:7890",
    ];

    /// One of those in a variable of the user's own: the closed port takes its
    /// place wherever it would be used, and only there.
    #[test]
    fn an_http_variable_that_cannot_be_read_closes_the_port_for_children() {
        let closed = || FAIL_CLOSED_PROXY.to_string();
        for value in UNREADABLE_HTTP {
            for name in ["HTTPS_PROXY", "HTTP_PROXY", "ALL_PROXY"] {
                let out = vars(&[], &[(name, value)], true, true);
                assert!(out.contains(&("HTTPS_PROXY", closed())), "{name}={value}");
                assert_eq!(out.contains(&("HTTP_PROXY", closed())), name != "HTTPS_PROXY", "{name}={value}");
                assert!(out.contains(&("NODE_USE_ENV_PROXY", "1".into())));
                assert!(!out.iter().any(|(_, left)| left.contains("7890")), "{name}={value}");
            }
            // Node reads the lowercase spelling first.
            let lower = vars(&[], &[("https_proxy", value)], true, true);
            assert!(lower.contains(&("https_proxy", closed())) && lower.contains(&("HTTPS_PROXY", closed())), "{value}");
            // A good one next to it keeps its own requests.
            let good = "http://127.0.0.1:7899";
            let http_broken = vars(&[], &[("HTTPS_PROXY", good), ("HTTP_PROXY", value)], true, true);
            assert!(http_broken.contains(&("HTTPS_PROXY", good.into())) && http_broken.contains(&("HTTP_PROXY", closed())));
        }
    }

    #[test]
    fn the_launchers_registry_and_real_server_urls() {
        assert_eq!(
            launcher_registry(Some("registry=\"https://registry.npmmirror.com/\"\n")).map(|u| u.host_str().unwrap().to_string()),
            Some("registry.npmmirror.com".to_string())
        );
        assert_eq!(
            launcher_registry(Some("registry=https://a.example/\n@vibe-cafe:registry=https://b.example/\n"))
                .map(|u| u.host_str().unwrap().to_string()),
            Some("b.example".to_string())
        );
        assert_eq!(launcher_registry(Some("registry=https://npm.corp/\n//npm.corp/:_authToken=x\n")), None);
        assert_eq!(launcher_registry(Some("registry=http://plain.example/\n")), None);
        assert_eq!(launcher_registry(Some("registry=https://user:pass@npm.corp/\n")), None);
        assert_eq!(
            launcher_registry(Some("registry=https://m.example/ # mirror\n")).map(|u| u.host_str().unwrap().to_string()),
            Some("m.example".to_string())
        );
        let urls = cli_urls(Some("registry=https://registry.npmmirror.com/\n"), Some("http://usage.intra:8080"));
        assert!(urls.iter().any(|u| u.as_str() == "https://registry.npmmirror.com/"));
        assert!(urls.iter().any(|u| u.as_str() == "http://usage.intra:8080/"));
    }

    #[test]
    fn no_proxy_applies_to_system_proxies_and_wildcards_mean_subdomains() {
        let env = |name: &str| (name == "NO_PROXY").then(|| "127.0.0.1,*.chatgpt.com".to_string());
        let settings = manual("127.0.0.1:7890", None);
        assert_eq!(route_for(&url("http://127.0.0.1:8080/x"), &settings, &env, &no_pac), Route::Direct);
        assert_eq!(route_for(&url("https://api.chatgpt.com/"), &settings, &env, &no_pac), Route::Direct);
        // The root domain itself is not a subdomain.
        assert_eq!(
            route_for(&url("https://chatgpt.com/"), &settings, &env, &no_pac),
            Route::Http("http://127.0.0.1:7890".into())
        );
    }

    #[test]
    fn the_users_own_variables_per_scheme() {
        // HTTP proxies plus a SOCKS ALL_PROXY: both schemes have HTTP, so the switch is on.
        let mixed = vars(&[], &[("HTTP_PROXY", "http://h:1"), ("HTTPS_PROXY", "http://h:1"), ("ALL_PROXY", "socks5://h:2")], true, true);
        assert!(mixed.contains(&("NODE_USE_ENV_PROXY", "1".into())));
        // HTTP_PROXY plus a different HTTP ALL_PROXY: https takes ALL_PROXY, as the CLI does.
        let all = vars(&[], &[("HTTP_PROXY", "http://a:1"), ("ALL_PROXY", "http://b:2")], true, true);
        assert!(all.contains(&("HTTPS_PROXY", "http://b:2".into())));
        assert!(all.contains(&("HTTP_PROXY", "http://a:1".into())));
        // A SOCKS choice: nothing written, the switch off.
        let socks = vars(&[], &[("http_proxy", "http://a:1"), ("ALL_PROXY", "socks5://b:2")], true, true);
        assert!(socks.contains(&("NODE_USE_ENV_PROXY", "0".into())));
        assert!(!socks.iter().any(|(name, _)| *name == "HTTPS_PROXY"));
        // An HTTP HTTPS_PROXY next to a SOCKS ALL_PROXY: https keeps its proxy
        // and the switch (an older cached CLI relies on it); http is not written.
        let https_http = vars(&[], &[("HTTPS_PROXY", "http://a:1"), ("ALL_PROXY", "socks5://b:2")], true, true);
        assert!(https_http.contains(&("HTTPS_PROXY", "http://a:1".into())));
        assert!(https_http.contains(&("NODE_USE_ENV_PROXY", "1".into())));
        assert!(!https_http.iter().any(|(name, _)| *name == "HTTP_PROXY"));
        // A SOCKS value in HTTP_PROXY itself: the switch stays off.
        let http_socks = vars(&[], &[("HTTPS_PROXY", "http://a:1"), ("HTTP_PROXY", "socks5://b:2")], true, true);
        assert!(http_socks.contains(&("NODE_USE_ENV_PROXY", "0".into())));
    }

    #[test]
    fn the_users_own_variables_are_kept_and_both_no_proxy_spellings_merge() {
        let out = vars(
            &[("a", Route::Http("http://127.0.0.1:7890".into()))],
            &[("https_proxy", "http://corp:8080"), ("no_proxy", "corp.invalid")],
            true,
            true,
        );
        assert_eq!(
            out,
            vec![
                ("https_proxy", "http://corp:8080".into()),
                ("HTTPS_PROXY", "http://corp:8080".into()),
                ("NODE_USE_ENV_PROXY", "1".into()),
                ("no_proxy", "corp.invalid,localhost,127.0.0.1,::1,[::1]".into()),
                ("NO_PROXY", "corp.invalid,localhost,127.0.0.1,::1,[::1]".into()),
            ]
        );
    }

    /// Judged from the very variables the child gets, so what the app says
    /// about a failure cannot differ from the route it gave.
    #[test]
    fn a_child_fails_closed_only_for_hosts_without_a_route() {
        let closes = |variables: &[(&'static str, String)], host: &str| {
            fails_closed(&|name| variables.iter().find(|(key, _)| *key == name).map(|(_, value)| value.clone()), host)
        };
        let http = || Route::Http("http://127.0.0.1:7890".into());
        // The PAC is down: nothing has a route, loopback aside.
        let down = vars(&[("api.kimi.com", Route::Unresolved), ("cursor.com", Route::Unresolved)], &[], true, true);
        assert!(closes(&down, "api.kimi.com") && closes(&down, "cursor.com") && closes(&down, "vibefriends.com"));
        assert!(!closes(&down, "127.0.0.1") && !closes(&down, "localhost"));
        // One answer is missing: the hosts sent direct keep their route, one
        // sent to a proxy shares the closed port (one HTTPS_PROXY for all).
        let split = vars(
            &[("open.bigmodel.cn", Route::Direct), ("cursor.com", http()), ("opencode.ai", Route::Unresolved)],
            &[],
            true,
            true,
        );
        assert!(!closes(&split, "open.bigmodel.cn"));
        assert!(closes(&split, "cursor.com") && closes(&split, "opencode.ai"));
        // Any route that was worked out, a proxy that is not running included.
        for routes in [&[("cursor.com", http())][..], &[("cursor.com", Route::Socks("127.0.0.1:7891".into()))], &[("cursor.com", Route::Direct)]] {
            assert!(!closes(&vars(routes, &[], true, true), "cursor.com"));
        }
        // The user's own proxy variables, or their own bypass list.
        assert!(!closes(&vars(&[], &[("HTTPS_PROXY", "http://127.0.0.1:7890")], true, true), "cursor.com"));
        assert!(closes(&vars(&[], &[("HTTPS_PROXY", "http://127.0.0.1 :7890")], true, true), "cursor.com"));
        let bypass = vars(&[("opencode.ai", Route::Unresolved)], &[("no_proxy", "cursor.com")], true, true);
        assert!(!closes(&bypass, "cursor.com") && closes(&bypass, "opencode.ai"));
    }

    /// The app's client as `state.rs` builds it, with the routes given here.
    fn client(mut routes: Vec<Route>) -> reqwest::Client {
        routes.reverse();
        let routes = std::sync::Mutex::new(routes);
        reqwest::Client::builder()
            .proxy(reqwest::Proxy::custom(move |_| follow(routes.lock().unwrap().pop().expect("one route per connection"))))
            .pool_max_idle_per_host(0)
            .connect_timeout(Duration::from_secs(10))
            .build()
            .unwrap()
    }

    #[tokio::test]
    async fn a_request_is_told_apart_by_the_route_it_had() {
        let refused = Route::Http("http://127.0.0.1:1".into());
        let http = client(vec![Route::Unresolved, refused.clone(), Route::Direct, Route::Unresolved]);
        for unrouted in [true, false, false, true] {
            // `.invalid` never resolves, so the direct one fails too.
            let (answer, noted) = noting_route(http.get("https://vendor.invalid/").send()).await;
            assert!(answer.is_err());
            assert_eq!(noted, unrouted);
        }
        // Two at once keep their own answers.
        let (down, up) = (client(vec![Route::Unresolved]), client(vec![refused]));
        let (first, second) = tokio::join!(
            noting_route(down.get("https://a.invalid/").send()),
            noting_route(up.get("https://b.invalid/").send())
        );
        assert!(first.1 && !second.1);
    }

    /// Whether the app's client connects straight to the address it asks, with
    /// this proxy variable of the user's own.
    async fn goes_direct(settings: ProxySettings, own: Option<(&str, &str)>) -> bool {
        let vendor = tokio::net::TcpListener::bind("127.0.0.1:0").await.unwrap();
        let target = url(&format!("https://{}/", vendor.local_addr().unwrap()));
        let env = |name: &str| own.filter(|(key, _)| *key == name).map(|(_, value)| value.to_string());
        let http = client(vec![route_for(&target, &settings, &env, &no_pac)]);
        tokio::select! {
            _ = vendor.accept() => true,
            (answer, unrouted) = noting_route(http.get(target).send()) => {
                assert!(answer.is_err() && unrouted, "{answer:?}");
                false
            }
        }
    }

    /// vibe-usage-windows#206: reqwest drops a proxy address it cannot read
    /// and connects directly. With such an address in the system proxy or in
    /// a variable, none of the three ways out does.
    #[tokio::test]
    async fn an_address_that_cannot_be_read_sends_nothing_direct() {
        use crate::egress_check::{claude_child, claude_fails_closed, claude_route, relay_routes, ClaudeRoute};
        let mut servers: Vec<String> = UNREADABLE_SOCKS
            .iter()
            .flat_map(|address| [format!("socks={address}"), format!("socks5://{address}")])
            .collect();
        servers.push("http=my pc:7890;https=my pc:7890".into());
        servers.push("http=127.0.0.1：7890;socks=127.0.0.1：7891".into());
        let mut requests = tokio::task::JoinSet::new();
        for server in servers {
            let settings = manual(&server, None);
            // The CLI and Claude Code are pointed at the closed port, and no
            // host of Claude Code's counts as direct.
            let cli = proxy_variables(&routes_with(&cli_urls(None, None), &settings, &no_env), &no_env, true, true);
            assert!(cli.contains(&("HTTPS_PROXY", FAIL_CLOSED_PROXY.into())), "{server}");
            let routes = routes_with(&host_urls(&CLAUDE_HOSTS), &settings, &no_env);
            let claude = claude_child(&no_env, &proxy_variables(&routes, &no_env, false, false));
            assert_eq!(claude_route(&claude, &routes), ClaudeRoute::Proxied, "{server}");
            assert!(claude_fails_closed(&claude), "{server}");
            requests.spawn(async move { (goes_direct(settings, None).await, server) });
        }
        // In a variable of the user's own. The CLI is left a SOCKS one as it
        // is; Claude Code is not started on one, through the relay either.
        for address in UNREADABLE_SOCKS {
            let value = format!("socks5://{address}");
            for (name, route) in [("ALL_PROXY", ClaudeRoute::SocksUnusable), ("HTTPS_PROXY", ClaudeRoute::Unresolved)] {
                let env = |key: &str| (key == name).then(|| value.clone());
                let claude = claude_child(&env, &proxy_variables(&[], &env, false, false));
                assert_eq!(claude_route(&claude, &[]), route, "{name}={value}");
                assert_eq!(relay_routes(&claude, &[], &env), None, "{name}={value}");
                let value = value.clone();
                requests.spawn(async move { (goes_direct(ProxySettings::default(), Some((name, &value))).await, value) });
            }
        }
        // An HTTP one is the closed port for both, whatever variable it is in.
        for value in UNREADABLE_HTTP {
            for name in ["HTTPS_PROXY", "HTTP_PROXY", "ALL_PROXY"] {
                let env = |key: &str| (key == name).then(|| value.to_string());
                let claude = claude_child(&env, &proxy_variables(&[], &env, false, false));
                assert!(claude_fails_closed(&claude), "{name}={value}");
                requests.spawn(async move { (goes_direct(ProxySettings::default(), Some((name, value))).await, value.into()) });
            }
        }
        while let Some(answer) = requests.join_next().await {
            let (direct, address) = answer.unwrap();
            assert!(!direct, "{address}");
        }
        // The stand-in vendor does notice a direct connection.
        assert!(goes_direct(ProxySettings::default(), None).await);
    }
}
