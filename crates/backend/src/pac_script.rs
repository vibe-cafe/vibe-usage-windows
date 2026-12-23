//! The PAC script itself, for the system's evaluator (vibe-usage-windows#205).
//!
//! WinHTTP skips two keywords browsers know, `SOCKS5` and `HTTPS` (a proxy
//! spoken to over TLS): `SOCKS5 a; DIRECT`, genpac's template, answers DIRECT,
//! so a vendor request went direct. The app reads the script itself and hands
//! WinHTTP a rewritten copy, with the CLI's rules (vibe-cafe/vibe-usage#273):
//! `SOCKS5 ` becomes `SOCKS `, `HTTPS a` becomes `PROXY a` with `a` remembered
//! as a TLS proxy (`PacMarks`).
//!
//! Only inside string literals (`'…'`, `"…"`, and the text of `` `…` ``),
//! where a PAC script writes its answers: names, properties, comments,
//! regular expressions and expressions stay as written, so
//! `proxies.https || "DIRECT"` keeps reading the `https` property (#273
//! cross-review). An `HTTPS` whose address the literal does not hold whole --
//! nothing after it (`"HTTPS " + addr`), an address ending in `:`
//! (`"HTTPS 127.0.0.1:" + port`, `` `HTTPS 127.0.0.1:${port}` ``), or one that
//! ends a literal the script adds to -- is still rewritten, but leaves the TLS
//! address unknown: any HTTP proxy the system answers is then unresolved. The
//! scanner and the rewrite follow the CLI's `pacStringLiterals()` and
//! `rewritePacScript()` step for step. A keyword the script puts together at
//! run time (`"SOCKS" + "5 "`) or writes with escapes is not rewritten.
//!
//! - Read directly, never through a proxy, as Windows reads it: http and https
//!   with WinHTTP (3 s for each step and 3 s for the body; longer in all,
//!   about 5.7 s for a server that never answers in CI), file URLs from disk;
//!   at most 1 MiB. A script that cannot be read, is empty, too big or late
//!   gives no answer, so the route is unresolved, never direct. The app never
//!   offers the Windows identity; a server that asks for a sign-in (401 /
//!   407) has WinHTTP read the script at its own address instead, not
//!   rewritten, as before (option B, approved 2026-12-16).
//! - Kept 60 s with the answers worked out from it (`PacCache`): both go
//!   together, and count only on the network they were read on
//!   (vibe-usage-windows#134). Read at most once per batch of route
//!   decisions, a failure included, and once for callers that ask while a
//!   read is in flight.
//! - Served to WinHTTP from 127.0.0.1, at a random port and name (`Served`),
//!   one copy per batch (`PacBatch`): dropping the batch stops the listener.
#![cfg_attr(not(windows), allow(dead_code))]

use std::collections::HashMap;
use std::io::{Read, Write};
use std::net::{Ipv4Addr, TcpListener, TcpStream};
use std::sync::atomic::{AtomicBool, Ordering};
use std::cell::{OnceCell, RefCell};
use std::sync::{Arc, LazyLock, Mutex, OnceLock};
use std::thread::JoinHandle;
use std::time::{Duration, Instant};

use regex::{Captures, Regex};
use url::Url;

pub const MAX_SCRIPT_BYTES: usize = 1024 * 1024;
const READ_LIMIT: Duration = Duration::from_secs(3);
const SCRIPT_CACHE: Duration = Duration::from_secs(60);

/// What the original script's string literals say about addresses: named
/// after `HTTPS` (`tls`) and after `PROXY` (`plain`), as written (`host`,
/// `host:port`, `[v6]:port`); and whether some `HTTPS` address is only put
/// together at run time (`tls_unknown`).
#[derive(Debug, Clone, Default, PartialEq, Eq)]
pub struct PacMarks {
    pub tls: Vec<String>,
    pub plain: Vec<String>,
    pub tls_unknown: bool,
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Rewritten {
    pub script: String,
    pub marks: PacMarks,
}

// The CLI's `PAC_PATTERNS` (vibe-cafe/vibe-usage src/pac.js), matched inside
// one string literal. JavaScript's `\b` is an ASCII word boundary, its `i`
// folds ASCII only, and its `\s` is `JS_SPACE`: written so here. An entry's
// address: anything up to whitespace or `;`. `HTTPS` only before whitespace,
// so `https:` in a URL is left alone; `HTTPS ` at the end of a literal
// (`"HTTPS " + address`) names an address the app cannot see.
const JS_SPACE: &str = r"\t\n\x0B\x0C\r \u{00A0}\u{1680}\u{2000}-\u{200A}\u{2028}\u{2029}\u{202F}\u{205F}\u{3000}\u{FEFF}";
static SOCKS5: LazyLock<Regex> = LazyLock::new(|| Regex::new(&format!(r"(?-u:\b)(?i-u:SOCKS5)([{JS_SPACE}])")).unwrap());
static HTTPS: LazyLock<Regex> =
    LazyLock::new(|| Regex::new(&format!(r"(?-u:\b)(?i-u:HTTPS)([{JS_SPACE}]+)([^{JS_SPACE};]+)")).unwrap());
static HTTPS_OPEN: LazyLock<Regex> = LazyLock::new(|| Regex::new(&format!(r"(?-u:\b)(?i-u:HTTPS)([{JS_SPACE}]+)$")).unwrap());
static PROXY: LazyLock<Regex> = LazyLock::new(|| Regex::new(&format!(r"(?-u:\b)(?i-u:PROXY)[{JS_SPACE}]+([^{JS_SPACE};]+)")).unwrap());
// The CLI's `namesAddress()` pattern (`\d` there is ASCII).
static ADDRESS: LazyLock<Regex> = LazyLock::new(|| Regex::new(r"^(?:\[([^\]]+)\]|([^:]+))(?::([0-9]+))?$").unwrap());

/// JavaScript's `\s`: WhiteSpace and LineTerminator.
fn js_space(c: char) -> bool {
    matches!(
        c,
        '\t' | '\n' | '\u{0B}' | '\u{0C}' | '\r' | ' ' | '\u{00A0}' | '\u{1680}' | '\u{2000}'..='\u{200A}'
            | '\u{2028}' | '\u{2029}' | '\u{202F}' | '\u{205F}' | '\u{3000}' | '\u{FEFF}'
    )
}

/// The CLI's `rewritePacScript()`, step for step: the script with the
/// `SOCKS5` and `HTTPS` entries in its string literals rewritten for WinHTTP
/// (an identifier such as `proxies.https` is never touched), and what the
/// original said: the addresses named after `HTTPS` (`tls`) and `PROXY`
/// (`plain`), and whether an `HTTPS` address is built at run time
/// (`tls_unknown`): an `HTTPS` with nothing after it in the literal, an
/// address ending in `:` (`"HTTPS 127.0.0.1:" + port`), or one that ends the
/// literal while the script adds to it.
pub fn rewrite(text: &str) -> Rewritten {
    let mut marks = PacMarks::default();
    let mut script = String::with_capacity(text.len());
    let mut at = 0;
    for (start, end, continued) in string_literals(text) {
        let literal = &text[start..end];
        marks.plain.extend(PROXY.captures_iter(literal).map(|found| found[1].to_string()));
        let with_socks = SOCKS5.replace_all(literal, "SOCKS${1}");
        let rewritten = HTTPS
            .replace_all(&with_socks, |found: &Captures| {
                let address = &found[2];
                let ends_literal = found.get(0).is_some_and(|whole| whole.end() == with_socks.len());
                if address.ends_with(':') || (continued && ends_literal) {
                    marks.tls_unknown = true;
                } else {
                    marks.tls.push(address.to_string());
                }
                format!("PROXY{}{}", &found[1], address)
            })
            .into_owned();
        let rewritten = HTTPS_OPEN.replace(&rewritten, |found: &Captures| {
            marks.tls_unknown = true;
            format!("PROXY{}", &found[1])
        });
        script.push_str(&text[at..start]);
        script.push_str(&rewritten);
        at = end;
    }
    script.push_str(&text[at..]);
    Rewritten { script, marks }
}

/// Punctuation after which a `/` starts a regular expression, not a division
/// (the CLI's list, character for character).
const REGEX_AFTER_PUNCTUATION: &str = "(,=:[!&|?{};+-*%<>~^";
/// Words after which a `/` starts a regular expression (`REGEX_AFTER_WORDS`).
const REGEX_AFTER_WORDS: [&str; 12] =
    ["return", "typeof", "case", "do", "else", "in", "of", "new", "delete", "void", "throw", "instanceof"];

/// The string literals of a JavaScript source: `(start, end, continued)`,
/// byte offsets of each one's contents ('…', "…", and the text parts of `…`
/// around `${…}`); `continued` when the script adds something right after it
/// (a `${…}` in a template, or a `+` after the literal). Comments,
/// regular-expression literals, identifiers, property names and expressions
/// are skipped.
///
/// The CLI's `pacStringLiterals()`, step for step. It walks UTF-16 code
/// units, this walks characters: every character either one tests is in the
/// Basic Multilingual Plane, and an astral character is no more than a
/// non-space, non-punctuation step in both.
pub fn string_literals(source: &str) -> Vec<(usize, usize, bool)> {
    let chars: Vec<(usize, char)> = source.char_indices().collect();
    let n = chars.len();
    let char_at = |k: usize| chars.get(k).map(|&(_, c)| c);
    let offset = |k: usize| chars.get(k).map_or(source.len(), |&(byte, _)| byte);
    let identifier = |c: char| c.is_ascii_alphanumeric() || c == '_' || c == '$';
    // Whether the next character that is not a space, after `from`, is a `+`.
    let plus_after = |from: usize| {
        let mut k = from;
        while k < n && js_space(chars[k].1) {
            k += 1;
        }
        char_at(k) == Some('+')
    };
    let mut literals = Vec::new();
    let mut templates: Vec<usize> = Vec::new(); // brace depth inside each open `${`
    let mut in_template = false;
    let mut start = 0;
    let mut last = String::new(); // the last token of code: a punctuation character or a word
    let mut i = 0;
    while i < n {
        let c = chars[i].1;
        if in_template {
            if c == '\\' {
                i += 2;
                continue;
            }
            if c == '`' {
                literals.push((offset(start), offset(i), plus_after(i + 1)));
                in_template = false;
                last = "`".into();
                i += 1;
                continue;
            }
            if c == '$' && char_at(i + 1) == Some('{') {
                literals.push((offset(start), offset(i), true));
                templates.push(0);
                in_template = false;
                last = "{".into();
                i += 2;
                continue;
            }
            i += 1;
            continue;
        }
        if c == '/' && char_at(i + 1) == Some('/') {
            while i < n && chars[i].1 != '\n' {
                i += 1;
            }
            continue;
        }
        if c == '/' && char_at(i + 1) == Some('*') {
            // `text.indexOf('*/', i + 2)`
            let mut k = i + 2;
            while k + 1 < n && !(chars[k].1 == '*' && chars[k + 1].1 == '/') {
                k += 1;
            }
            i = if k + 1 < n { k + 2 } else { n };
            continue;
        }
        if c == '"' || c == '\'' {
            let mut j = i + 1;
            while j < n && chars[j].1 != c && chars[j].1 != '\n' {
                j += if chars[j].1 == '\\' { 2 } else { 1 };
            }
            literals.push((offset(i + 1), offset(j.min(n)), plus_after(j + 1)));
            last = c.to_string();
            i = j + 1;
            continue;
        }
        if c == '`' {
            in_template = true;
            start = i + 1;
            i += 1;
            continue;
        }
        if c == '/'
            && (last.is_empty() || REGEX_AFTER_PUNCTUATION.contains(last.as_str()) || REGEX_AFTER_WORDS.contains(&last.as_str()))
        {
            let mut j = i + 1;
            let mut in_class = false;
            while j < n && chars[j].1 != '\n' {
                match chars[j].1 {
                    '\\' => {
                        j += 2;
                        continue;
                    }
                    '[' => in_class = true,
                    ']' => in_class = false,
                    '/' if !in_class => break,
                    _ => {}
                }
                j += 1;
            }
            last = "/".into();
            i = j + 1;
            continue;
        }
        if identifier(c) {
            let mut j = i + 1;
            while j < n && identifier(chars[j].1) {
                j += 1;
            }
            last = source[offset(i)..offset(j)].to_string();
            i = j;
            continue;
        }
        if c == '{' {
            if let Some(depth) = templates.last_mut() {
                *depth += 1;
            }
        }
        if c == '}' {
            match templates.last_mut() {
                Some(0) => {
                    templates.pop();
                    in_template = true;
                    start = i + 1;
                    i += 1;
                    continue;
                }
                Some(depth) => *depth -= 1,
                None => {}
            }
        }
        if !js_space(c) {
            last = c.to_string();
        }
        i += 1;
    }
    if in_template {
        literals.push((offset(start), source.len(), false));
    }
    literals
}

/// Whether a script's address (`host`, `host:port`, `[v6]:port`) names this
/// host and port; without a port, any port of that host. The CLI's
/// `namesAddress()`: both names lowercased as JavaScript's `toLowerCase()`
/// does (Unicode), one bracket stripped from each end of the host.
pub fn names_address(token: &str, host: &str, port: u16) -> bool {
    let Some(parts) = ADDRESS.captures(token) else { return false };
    let name = parts.get(1).or_else(|| parts.get(2)).map(|m| m.as_str()).unwrap_or_default().to_lowercase();
    let host = host.to_lowercase();
    let host = host.strip_prefix('[').unwrap_or(&host);
    if name != host.strip_suffix(']').unwrap_or(host) {
        return false;
    }
    parts.get(3).is_none_or(|given| given.as_str().parse::<u32>().is_ok_and(|given| given == u32::from(port)))
}

/// What reading a PAC script gave.
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum ScriptRead {
    Script(String),
    /// The server asks for a sign-in (401 / 407). The app never offers the
    /// Windows identity itself, so WinHTTP reads this script as it always
    /// did, not rewritten (vibe-usage-windows#205, option B, approved
    /// 2026-12-16).
    SignIn,
    Failed,
}

/// The script behind a PAC address, read directly (no proxy).
pub fn read_script(pac_url: &str) -> ScriptRead {
    let bytes = match Url::parse(pac_url) {
        Ok(url) if url.scheme() == "file" => read_file(&url).ok_or(ScriptRead::Failed),
        Ok(url) if matches!(url.scheme(), "http" | "https") => read_http(&url),
        _ => Err(ScriptRead::Failed),
    };
    match bytes {
        Ok(bytes) => {
            let text = String::from_utf8_lossy(&bytes).into_owned();
            if text.trim().is_empty() { ScriptRead::Failed } else { ScriptRead::Script(text) }
        }
        Err(unread) => unread,
    }
}

fn read_file(url: &Url) -> Option<Vec<u8>> {
    let path = url.to_file_path().ok()?;
    let mut bytes = Vec::new();
    std::fs::File::open(path).ok()?.take(MAX_SCRIPT_BYTES as u64 + 1).read_to_end(&mut bytes).ok()?;
    (bytes.len() <= MAX_SCRIPT_BYTES).then_some(bytes)
}

/// http and https with WinHTTP, never through a proxy (`NO_PROXY` session),
/// following redirects as WinHTTP does; 200 only. The Windows identity is
/// never offered: automatic logon is off (`WINHTTP_AUTOLOGON_SECURITY_LEVEL_HIGH`)
/// and so is authentication altogether (`WINHTTP_DISABLE_AUTHENTICATION`; the
/// logon policy alone does not cover localhost or IP addresses, where most
/// PAC addresses point). A server that asks for a sign-in gets none, and is
/// `SignIn`.
#[cfg(windows)]
fn read_http(url: &Url) -> Result<Vec<u8>, ScriptRead> {
    use core::ffi::c_void;
    use windows_sys::Win32::Networking::WinHttp::{
        WinHttpCloseHandle, WinHttpConnect, WinHttpOpen, WinHttpOpenRequest, WinHttpQueryHeaders, WinHttpReadData,
        WinHttpReceiveResponse, WinHttpSendRequest, WinHttpSetOption, WinHttpSetTimeouts, HTTP_STATUS_DENIED,
        HTTP_STATUS_PROXY_AUTH_REQ, WINHTTP_ACCESS_TYPE_NO_PROXY, WINHTTP_AUTOLOGON_SECURITY_LEVEL_HIGH,
        WINHTTP_DISABLE_AUTHENTICATION, WINHTTP_FLAG_SECURE, WINHTTP_OPTION_AUTOLOGON_POLICY, WINHTTP_OPTION_DISABLE_FEATURE,
        WINHTTP_QUERY_FLAG_NUMBER, WINHTTP_QUERY_STATUS_CODE,
    };
    struct Handle(*mut c_void);
    impl Drop for Handle {
        fn drop(&mut self) {
            if !self.0.is_null() {
                unsafe { WinHttpCloseHandle(self.0) };
            }
        }
    }
    fn wide(text: &str) -> Vec<u16> {
        text.encode_utf16().chain(std::iter::once(0)).collect()
    }
    let failed = Err(ScriptRead::Failed);
    let Some(host) = url.host_str().map(|host| host.trim_matches(['[', ']']).to_string()) else { return failed };
    let Some(port) = url.port_or_known_default() else { return failed };
    let mut target = url.path().to_string();
    if let Some(query) = url.query() {
        target.push('?');
        target.push_str(query);
    }
    let started = Instant::now();
    let (agent, host, verb, target) = (wide("VibeUsage"), wide(&host), wide("GET"), wide(&target));
    unsafe {
        // Dropped in reverse: request, connection, session.
        let session = Handle(WinHttpOpen(
            agent.as_ptr(),
            WINHTTP_ACCESS_TYPE_NO_PROXY,
            std::ptr::null(),
            std::ptr::null(),
            0,
        ));
        if session.0.is_null() {
            return failed;
        }
        if WinHttpSetTimeouts(session.0, 3000, 3000, 3000, 3000) == 0 {
            return failed;
        }
        let connection = Handle(WinHttpConnect(session.0, host.as_ptr(), port, 0));
        if connection.0.is_null() {
            return failed;
        }
        let flags = if url.scheme() == "https" { WINHTTP_FLAG_SECURE } else { 0 };
        let request = Handle(WinHttpOpenRequest(
            connection.0,
            verb.as_ptr(),
            target.as_ptr(),
            std::ptr::null(),
            std::ptr::null(),
            std::ptr::null(),
            flags,
        ));
        let (policy, disabled): (u32, u32) = (WINHTTP_AUTOLOGON_SECURITY_LEVEL_HIGH, WINHTTP_DISABLE_AUTHENTICATION);
        if request.0.is_null()
            || WinHttpSetOption(request.0, WINHTTP_OPTION_AUTOLOGON_POLICY, (&policy as *const u32).cast(), 4) == 0
            || WinHttpSetOption(request.0, WINHTTP_OPTION_DISABLE_FEATURE, (&disabled as *const u32).cast(), 4) == 0
            || WinHttpSendRequest(request.0, std::ptr::null(), 0, std::ptr::null(), 0, 0, 0) == 0
            || WinHttpReceiveResponse(request.0, std::ptr::null_mut()) == 0
        {
            return failed;
        }
        let mut status: u32 = 0;
        let mut size = std::mem::size_of::<u32>() as u32;
        let queried = WinHttpQueryHeaders(
            request.0,
            WINHTTP_QUERY_STATUS_CODE | WINHTTP_QUERY_FLAG_NUMBER,
            std::ptr::null(),
            (&mut status as *mut u32).cast(),
            &mut size,
            std::ptr::null_mut(),
        );
        if queried != 0 && (status == HTTP_STATUS_DENIED || status == HTTP_STATUS_PROXY_AUTH_REQ) {
            return Err(ScriptRead::SignIn);
        }
        if queried == 0 || status != 200 {
            return failed;
        }
        let mut body = Vec::new();
        let mut chunk = vec![0u8; 16 * 1024];
        loop {
            let mut read: u32 = 0;
            if WinHttpReadData(request.0, chunk.as_mut_ptr().cast(), chunk.len() as u32, &mut read) == 0 {
                return failed;
            }
            if read == 0 {
                return Ok(body);
            }
            body.extend_from_slice(&chunk[..read as usize]);
            if body.len() > MAX_SCRIPT_BYTES || started.elapsed() > READ_LIMIT {
                return failed;
            }
        }
    }
}

#[cfg(not(windows))]
fn read_http(_url: &Url) -> Result<Vec<u8>, ScriptRead> {
    Err(ScriptRead::Failed)
}

/// A script read, with the answers worked out from it: they live and die
/// together, so an answer never outlives the script it came from (#208
/// review: separate 60 s timers let a DIRECT from replaced rules run on for
/// nearly two minutes, and past a script already read again).
struct Cached {
    read_at: Instant,
    script: Arc<Rewritten>,
    answers: HashMap<String, String>,
}

/// What a batch has for one PAC address.
#[derive(Clone)]
enum Found {
    Script(Arc<Rewritten>),
    SignIn,
    Failed,
}

/// Scripts by network and PAC address (`PacBatch::cache_key`), and the reads
/// in flight.
#[derive(Default)]
pub struct PacCache {
    scripts: Mutex<HashMap<String, Cached>>,
    // Callers that ask while a read is in flight wait for that same read.
    reading: Mutex<HashMap<String, Arc<OnceLock<Found>>>>,
}

pub static PAC_CACHE: LazyLock<PacCache> = LazyLock::new(PacCache::default);

fn fresh(read_at: Instant, now: Instant) -> bool {
    now.saturating_duration_since(read_at) < SCRIPT_CACHE
}

impl PacCache {
    fn lock_scripts(&self) -> std::sync::MutexGuard<'_, HashMap<String, Cached>> {
        self.scripts.lock().unwrap_or_else(|poisoned| poisoned.into_inner())
    }

    /// An answer worked out from the script still in use for `pac`.
    fn answer(&self, pac: &str, key: &str, now: Instant) -> Option<String> {
        let scripts = self.lock_scripts();
        let cached = scripts.get(pac).filter(|cached| fresh(cached.read_at, now))?;
        cached.answers.get(key).cloned()
    }

    /// The script in use for `pac`, read when there is none: at most once a
    /// minute, and once for every caller that asks while it is being read. A
    /// script that cannot be read, or asks for a sign-in, is not kept.
    fn script(&self, pac: &str, now: Instant, read: &dyn Fn(&str) -> ScriptRead) -> Found {
        let cached = || {
            self.lock_scripts()
                .get(pac)
                .filter(|cached| fresh(cached.read_at, now))
                .map(|cached| Found::Script(cached.script.clone()))
        };
        if let Some(found) = cached() {
            return found;
        }
        let cell = self
            .reading
            .lock()
            .unwrap_or_else(|poisoned| poisoned.into_inner())
            .entry(pac.to_string())
            .or_default()
            .clone();
        // Only the caller that reads runs this, and only it keeps what it
        // read: a waiter that wakes late never puts an older script back.
        let found = cell
            .get_or_init(|| {
                // A read that finished between the first look and now.
                if let Some(found) = cached() {
                    return found;
                }
                match read(pac) {
                    ScriptRead::Script(text) => {
                        let script = Arc::new(rewrite(&text));
                        let mut scripts = self.lock_scripts();
                        // A changing address (`?t=…`) must not leave old scripts behind.
                        scripts.retain(|_, cached| fresh(cached.read_at, now));
                        scripts.insert(pac.to_string(), Cached { read_at: now, script: script.clone(), answers: HashMap::new() });
                        Found::Script(script)
                    }
                    ScriptRead::SignIn => Found::SignIn,
                    ScriptRead::Failed => Found::Failed,
                }
            })
            .clone();
        let mut reading = self.reading.lock().unwrap_or_else(|poisoned| poisoned.into_inner());
        if reading.get(pac).is_some_and(|current| Arc::ptr_eq(current, &cell)) {
            reading.remove(pac);
        }
        found
    }

    /// Keeps an answer with the script it came from, if that is still the one in use.
    fn remember(&self, pac: &str, script: &Arc<Rewritten>, key: String, answer: String) {
        if let Some(cached) = self.lock_scripts().get_mut(pac).filter(|cached| Arc::ptr_eq(&cached.script, script)) {
            cached.answers.insert(key, answer);
        }
    }
}

/// What a PAC answer depends on: the scheme, host and port (rarely the path).
fn target_key(target: &Url) -> String {
    format!("{}://{}:{}", target.scheme(), target.host_str().unwrap_or_default(), target.port_or_known_default().unwrap_or(0))
}

/// One batch of route decisions: one request, or the hosts a CLI run, a
/// Claude probe or a launch check reaches. The script is read at most once
/// per batch, a failure included (the next batch tries again), and WinHTTP
/// evaluates every host against one copy served for the batch, so it keeps
/// the compiled script between hosts (868 / 916 ms for a 300 KB script over
/// 20 hosts in CI with a copy per host, 210 / 259 ms with one per batch).
/// The copy closes with the batch; the next batch serves a new one at a new
/// address. A script whose server asks for a sign-in is evaluated by WinHTTP
/// at its own address, as before the rewrite: WinHTTP offers the Windows
/// identity if asked, and the script's `SOCKS5` and `HTTPS` entries are
/// skipped as Windows skips them (option B).
pub struct PacBatch<'a> {
    cache: &'a PacCache,
    now: Instant,
    read: &'a dyn Fn(&str) -> ScriptRead,
    // WinHTTP's answer for a target from the script at a URL (the batch's
    // copy, or the PAC address itself), with the script's marks.
    evaluate: &'a dyn Fn(&str, &str, &PacMarks) -> Option<String>,
    // The network the computer is on, asked once, when a PAC is first needed.
    network: &'a dyn Fn() -> String,
    on_network: OnceCell<String>,
    scripts: RefCell<HashMap<String, Found>>,
    copies: RefCell<HashMap<String, Option<Served>>>,
}

impl<'a> PacBatch<'a> {
    pub fn new(
        cache: &'a PacCache,
        now: Instant,
        read: &'a dyn Fn(&str) -> ScriptRead,
        evaluate: &'a dyn Fn(&str, &str, &PacMarks) -> Option<String>,
        network: &'a dyn Fn() -> String,
    ) -> Self {
        PacBatch {
            cache,
            now,
            read,
            evaluate,
            network,
            on_network: OnceCell::new(),
            scripts: RefCell::default(),
            copies: RefCell::default(),
        }
    }

    /// The cache's key for `pac` on this network. The same address may serve
    /// other rules on another one, and a script may look at the computer's own
    /// address, so after a change of network nothing kept from the old one
    /// counts, not even a read still in flight there.
    fn cache_key(&self, pac: &str) -> String {
        format!("{} {pac}", self.on_network.get_or_init(self.network))
    }

    /// The PAC's answer for `target` (`""` for direct), or `None` when it
    /// cannot be worked out.
    pub fn answer(&self, pac: &str, target: &Url) -> Option<String> {
        let key = target_key(target);
        if let Some(answer) = self.cache.answer(&self.cache_key(pac), &key, self.now) {
            return Some(answer);
        }
        let script = match self.script(pac) {
            Found::Script(script) => script,
            Found::SignIn => return (self.evaluate)(pac, target.as_str(), &PacMarks::default()),
            Found::Failed => return None,
        };
        let copy = self.copy(pac, &script)?;
        let answer = (self.evaluate)(&copy, target.as_str(), &script.marks)?;
        self.cache.remember(&self.cache_key(pac), &script, key, answer.clone());
        Some(answer)
    }

    fn script(&self, pac: &str) -> Found {
        if let Some(known) = self.scripts.borrow().get(pac) {
            return known.clone();
        }
        let script = self.cache.script(&self.cache_key(pac), self.now, &|_| (self.read)(pac));
        self.scripts.borrow_mut().insert(pac.to_string(), script.clone());
        script
    }

    fn copy(&self, pac: &str, script: &Rewritten) -> Option<String> {
        if let Some(served) = self.copies.borrow().get(pac) {
            return served.as_ref().map(|served| served.url.clone());
        }
        let served = serve(&script.script);
        let url = served.as_ref().map(|served| served.url.clone());
        self.copies.borrow_mut().insert(pac.to_string(), served);
        url
    }
}

// The port this thread last served a copy on, for the test that checks it
// closes (per thread: tests run side by side).
#[cfg(test)]
thread_local! {
    pub static LAST_SERVED_PORT: std::cell::Cell<u16> = const { std::cell::Cell::new(0) };
}

/// A copy of a script served on 127.0.0.1 at a random port and name, until
/// dropped.
pub struct Served {
    pub url: String,
    stop: Arc<AtomicBool>,
    thread: Option<JoinHandle<()>>,
}

impl Drop for Served {
    fn drop(&mut self) {
        self.stop.store(true, Ordering::SeqCst);
        if let Some(thread) = self.thread.take() {
            let _ = thread.join();
        }
    }
}

/// Serves `script` at `/<random>.pac` on 127.0.0.1 (any other path: 404).
pub fn serve(script: &str) -> Option<Served> {
    let listener = TcpListener::bind((Ipv4Addr::LOCALHOST, 0)).ok()?;
    listener.set_nonblocking(true).ok()?;
    let port = listener.local_addr().ok()?.port();
    let path = format!("/{}.pac", random_name());
    let body = script.as_bytes().to_vec();
    let stop = Arc::new(AtomicBool::new(false));
    let thread = {
        let (stop, path) = (stop.clone(), path.clone());
        std::thread::Builder::new()
            .name("pac-copy".into())
            .spawn(move || {
                while !stop.load(Ordering::SeqCst) {
                    match listener.accept() {
                        Ok((stream, _)) => answer(stream, &path, &body),
                        Err(_) => std::thread::sleep(Duration::from_millis(5)),
                    }
                }
                // The listener is dropped here: the port is closed.
            })
            .ok()?
    };
    #[cfg(test)]
    LAST_SERVED_PORT.with(|last| last.set(port));
    Some(Served { url: format!("http://127.0.0.1:{port}{path}"), stop, thread: Some(thread) })
}

fn answer(mut stream: TcpStream, path: &str, body: &[u8]) {
    let _ = stream.set_nonblocking(false);
    let _ = stream.set_read_timeout(Some(Duration::from_secs(2)));
    let _ = stream.set_write_timeout(Some(Duration::from_secs(2)));
    let mut head = Vec::new();
    let mut chunk = [0u8; 1024];
    while !head.windows(4).any(|end| end == b"\r\n\r\n") && head.len() < 8 * 1024 {
        match stream.read(&mut chunk) {
            Ok(0) | Err(_) => break,
            Ok(read) => head.extend_from_slice(&chunk[..read]),
        }
    }
    let found = head.starts_with(format!("GET {path} ").as_bytes());
    let payload: &[u8] = if found { body } else { &[] };
    let reply = format!(
        "HTTP/1.1 {}\r\nContent-Type: application/x-ns-proxy-autoconfig\r\nContent-Length: {}\r\nConnection: close\r\n\r\n",
        if found { "200 OK" } else { "404 Not Found" },
        payload.len()
    );
    let _ = stream.write_all(reply.as_bytes()).and_then(|()| stream.write_all(payload));
}

/// 32 hex digits from the standard library's randomly keyed hasher.
fn random_name() -> String {
    use std::hash::{BuildHasher, Hasher};
    let nanos = std::time::SystemTime::now()
        .duration_since(std::time::UNIX_EPOCH)
        .map(|elapsed| elapsed.as_nanos())
        .unwrap_or_default();
    (0..2)
        .map(|round| {
            let mut hasher = std::collections::hash_map::RandomState::new().build_hasher();
            hasher.write_u128(nanos);
            hasher.write_u8(round);
            format!("{:016x}", hasher.finish())
        })
        .collect()
}

#[cfg(test)]
mod tests {
    use super::*;

    fn marks(tls: &[&str], plain: &[&str], tls_unknown: bool) -> PacMarks {
        PacMarks {
            tls: tls.iter().map(|token| token.to_string()).collect(),
            plain: plain.iter().map(|token| token.to_string()).collect(),
            tls_unknown,
        }
    }

    /// The CLI's test, case for case (vibe-cafe/vibe-usage test/server-system-proxy.test.js,
    /// 'the keyword rewrite'): both keywords, `https:` left alone, addresses
    /// remembered; only string literals; addresses built at run time.
    #[test]
    fn the_keyword_rewrite() {
        let Rewritten { script, marks: found } = rewrite(
            &[
                "function FindProxyForURL(url, host) {",
                r#"  if (url.substring(0, 6) == "https:") return "SOCKS5 a:1080; socks5 b:1080; DIRECT";"#,
                "  if (host == 'x') return 'HTTPS p.example:443; PROXY q:3128';",
                r#"  return "HTTPS [::1]:8443";"#,
                "}",
            ]
            .join("\n"),
        );
        assert!(script.contains(r#""https:""#));
        assert!(script.contains(r#""SOCKS a:1080; SOCKS b:1080; DIRECT""#));
        assert!(script.contains("'PROXY p.example:443; PROXY q:3128'"));
        assert!(script.contains(r#""PROXY [::1]:8443""#));
        let upper = script.to_ascii_uppercase();
        assert!(!upper.contains("SOCKS5") && !upper.contains("HTTPS "));
        assert_eq!(found, marks(&["p.example:443", "[::1]:8443"], &["q:3128"], false));
        // Only string literals: identifiers, property names, comments and
        // regular expressions are left as they are; template text is
        // rewritten around `${…}`.
        let code = [
            r#"var proxies = { https: "PROXY 127.0.0.1:7890", socks5: 'SOCKS5 a:1' };"#,
            "/* HTTPS b:1 */ // SOCKS5 c:1",
            "function FindProxyForURL(url, host) {",
            r#"  if (/HTTPS d:1"/.test(url)) return proxies.https || proxies.socks5 || "DIRECT";"#,
            r#"  if (typeof /SOCKS5 e:1/ == "object") return `HTTPS ${host}:443`;"#,
            r#"  return "say \"SOCKS5 f:1\"" && "HTTPS " + host;"#,
            "}",
        ]
        .join("\n");
        let kept = rewrite(&code);
        let expected = code
            .replacen("'SOCKS5 a:1'", "'SOCKS a:1'", 1)
            .replacen("`HTTPS ${host}", "`PROXY ${host}", 1)
            .replacen(r#"\"SOCKS5 f:1"#, r#"\"SOCKS f:1"#, 1)
            .replacen(r#""HTTPS " + host"#, r#""PROXY " + host"#, 1);
        assert_eq!(kept.script, expected);
        assert_eq!(kept.marks, marks(&[], &["127.0.0.1:7890"], true));
        // An address ending in `:`, or one that ends the literal while the
        // script adds to it, is not whole.
        for source in [
            r#"return "HTTPS 127.0.0.1:" + port;"#,
            "return `HTTPS 127.0.0.1:${port}; DIRECT`;",
            r#"return "HTTPS proxy" + ".example:443";"#,
        ] {
            assert_eq!(rewrite(source).marks, marks(&[], &[], true), "{source}");
        }
        // A whole address, or one without a port that ends the script's
        // answer: as written.
        assert_eq!(rewrite(r#"return "HTTPS proxy.example";"#).marks, marks(&["proxy.example"], &[], false));
        assert_eq!(rewrite(r#"return "HTTPS p:443; DIRECT" + x;"#).marks, marks(&["p:443"], &[], false));
    }

    /// More of the same rules: the keyword only before whitespace and at a
    /// word's start; prose after `HTTPS` is remembered as written (it names
    /// no answer, so it changes nothing); quotes inside a regular expression,
    /// a division, a bracketed property, and `of` before a regular expression.
    #[test]
    fn more_literal_cases() {
        assert_eq!(rewrite(r#""SOCKS5 a:1; SOCKS a:1; DIRECT""#).script, r#""SOCKS a:1; SOCKS a:1; DIRECT""#);
        let words = r#""MYSOCKS5 a; SOCKS5; HTTPSX b; https://c""#;
        assert_eq!(rewrite(words).script, words);
        let prose = rewrite(r#"alert("Use HTTPS for login");"#);
        assert_eq!(prose.script, r#"alert("Use PROXY for login");"#);
        assert_eq!(prose.marks, marks(&["for"], &[], false));
        assert_eq!(rewrite(r#"return "HTTPS proxy.example; DIRECT";"#).marks, marks(&["proxy.example"], &[], false));
        assert_eq!(rewrite(r#"return "HTTPS 127.0.0.1:84" + "43";"#).marks, marks(&[], &[], true));
        let bracket = r#"var P = {"https": "PROXY 127.0.0.1:7890"}; return P["https"] || "DIRECT";"#;
        assert_eq!(rewrite(bracket).script, bracket);
        assert_eq!(
            rewrite(r#"if (/"/.test(url)) return "SOCKS5 a:1"; return 'x"y';"#).script,
            r#"if (/"/.test(url)) return "SOCKS a:1"; return 'x"y';"#
        );
        assert_eq!(rewrite(r#"var n = a / 2; return "SOCKS5 a:1" / "x";"#).script, r#"var n = a / 2; return "SOCKS a:1" / "x";"#);
        assert_eq!(
            rewrite(r#"for (var m of /"/.exec(u)) return "SOCKS5 a:1";"#).script,
            r#"for (var m of /"/.exec(u)) return "SOCKS a:1";"#
        );
        let socks = rewrite(r#"return "SOCKS5 " + addr;"#);
        assert_eq!(socks.script, r#"return "SOCKS " + addr;"#);
        assert_eq!(socks.marks, PacMarks::default());
    }

    /// The scanner's ranges and `continued`: a `+` after a literal, a `${`
    /// in a template; nothing after the last part.
    #[test]
    fn the_string_literals_of_a_script() {
        let source = r#"x = "a" + 'b' + `c${d}e` /* "f" */; // 'g'"#;
        let found: Vec<(&str, bool)> =
            string_literals(source).into_iter().map(|(start, end, continued)| (&source[start..end], continued)).collect();
        assert_eq!(found, vec![("a", true), ("b", true), ("c", true), ("e", false)]);
        // Unclosed: a quote ends at the line, a template at the end.
        let open = "x = \"a\nb = `c";
        let found: Vec<&str> = string_literals(open).into_iter().map(|(start, end, _)| &open[start..end]).collect();
        assert_eq!(found, vec!["a", "c"]);
    }

    #[test]
    fn a_scripts_address_names_a_host_and_port() {
        assert!(names_address("p.example:443", "P.Example", 443));
        assert!(!names_address("p.example:443", "p.example", 8443));
        assert!(names_address("p.example", "p.example", 8443), "no port: any port of that host");
        assert!(names_address("[::1]:8443", "::1", 8443));
        assert!(names_address("[::1]:8443", "[::1]", 8443));
        assert!(!names_address("::1", "::1", 8443), "a bare IPv6 address is not an address token");
        assert!(!names_address("q.example:3128", "p.example", 3128));
        // Lowercased as JavaScript does, beyond ASCII too; ASCII digits only.
        assert!(names_address("ÄRGER.example:8443", "ärger.EXAMPLE", 8443));
        assert!(!names_address("p.example:８４４３", "p.example", 8443));
        assert!(names_address("p.example:08443", "p.example", 8443));
    }

    /// Read from disk at most 1 MiB; empty or missing: none.
    #[test]
    fn a_script_file_is_read_up_to_one_mebibyte() {
        let dir = tempfile::tempdir().unwrap();
        let file = |name: &str, body: &str| {
            let path = dir.path().join(name);
            std::fs::write(&path, body).unwrap();
            Url::from_file_path(&path).unwrap().to_string()
        };
        let small = file("small.pac", "function FindProxyForURL(u, h) { return \"SOCKS5 a:1; DIRECT\"; }");
        assert!(matches!(read_script(&small), ScriptRead::Script(text) if text.contains("SOCKS5 a:1")));
        let big = format!("function FindProxyForURL(u, h) {{ return \"DIRECT\"; }}\n//{}\n", "x".repeat(MAX_SCRIPT_BYTES));
        assert_eq!(read_script(&file("big.pac", &big)), ScriptRead::Failed);
        assert_eq!(read_script(&file("empty.pac", " \n")), ScriptRead::Failed);
        assert_eq!(read_script(&Url::from_file_path(dir.path().join("missing.pac")).unwrap().to_string()), ScriptRead::Failed);
        assert_eq!(read_script("ftp://127.0.0.1/proxy.pac"), ScriptRead::Failed);
    }

    fn get(port: u16, path: &str) -> std::io::Result<String> {
        let mut stream = TcpStream::connect((Ipv4Addr::LOCALHOST, port))?;
        stream.set_read_timeout(Some(Duration::from_secs(5)))?;
        stream.write_all(format!("GET {path} HTTP/1.1\r\nHost: 127.0.0.1\r\n\r\n").as_bytes())?;
        let mut reply = String::new();
        stream.read_to_string(&mut reply)?;
        Ok(reply)
    }

    /// The copy is served under its random name only, and the port closes
    /// when the copy is dropped.
    #[test]
    fn the_copy_is_served_on_loopback_until_dropped() {
        let served = serve("function FindProxyForURL(u, h) { return \"SOCKS a:1\"; }").unwrap();
        let url = Url::parse(&served.url).unwrap();
        assert_eq!(url.host_str(), Some("127.0.0.1"));
        let port = url.port().unwrap();
        assert!(url.path().len() > 30 && url.path().ends_with(".pac"));
        let reply = get(port, url.path()).unwrap();
        assert!(reply.starts_with("HTTP/1.1 200 OK"), "{reply}");
        assert!(reply.ends_with("return \"SOCKS a:1\"; }"));
        assert!(get(port, "/proxy.pac").unwrap().starts_with("HTTP/1.1 404"));
        assert_ne!(serve("x").unwrap().url, served.url);
        drop(served);
        assert!(get(port, url.path()).is_err(), "the listener is closed once dropped");
    }

    fn target(host: &str) -> Url {
        Url::parse(&format!("https://{host}.example/")).unwrap()
    }

    const PAC: &str = "http://127.0.0.1:33331/proxy.pac";

    fn one_network() -> String {
        "net-a".to_string()
    }

    /// An answer lives and dies with the script it came from (#208 review):
    /// replaced rules are used as soon as the script is read again, never an
    /// answer kept from the old one.
    #[test]
    fn answers_live_and_die_with_their_script() {
        use std::sync::atomic::{AtomicUsize, Ordering::SeqCst};
        let cache = PacCache::default();
        let rule = Mutex::new("DIRECT");
        let (reads, evaluations) = (AtomicUsize::new(0), AtomicUsize::new(0));
        let read = |_: &str| {
            reads.fetch_add(1, SeqCst);
            ScriptRead::Script(format!("function FindProxyForURL(u, h) {{ return \"{}\"; }}", rule.lock().unwrap()))
        };
        // Reads the batch's copy, as WinHTTP would.
        let evaluate = |copy: &str, _: &str, _: &PacMarks| {
            evaluations.fetch_add(1, SeqCst);
            let copy = Url::parse(copy).ok()?;
            let body = get(copy.port()?, copy.path()).ok()?;
            Some(if body.contains("\"DIRECT\"") { String::new() } else { "127.0.0.1:7890".to_string() })
        };
        let start = Instant::now();
        let at = |seconds: u64| PacBatch::new(&cache, start + Duration::from_secs(seconds), &read, &evaluate, &one_network);
        assert_eq!(at(0).answer(PAC, &target("a")).as_deref(), Some(""));
        assert_eq!(at(30).answer(PAC, &target("a")).as_deref(), Some(""));
        assert_eq!(at(59).answer(PAC, &target("b")).as_deref(), Some(""));
        assert_eq!((reads.load(SeqCst), evaluations.load(SeqCst)), (1, 2));
        *rule.lock().unwrap() = "PROXY 127.0.0.1:7890";
        // Read again at 60 s: b's answer from 59 s went with the old script.
        assert_eq!(at(61).answer(PAC, &target("b")).as_deref(), Some("127.0.0.1:7890"));
        assert_eq!(at(61).answer(PAC, &target("a")).as_deref(), Some("127.0.0.1:7890"));
        assert_eq!(reads.load(SeqCst), 2);
    }

    /// vibe-usage-windows#134: a script and its answers count only on the
    /// network they came from. A batch asks for the network once; one that
    /// began on the old network leaves nothing for the new one.
    #[test]
    fn a_change_of_network_reads_the_script_again() {
        use std::sync::atomic::{AtomicUsize, Ordering::SeqCst};
        let cache = PacCache::default();
        // The rules of the network the computer is on, by the same address.
        let network = Mutex::new("home");
        let (reads, asked) = (AtomicUsize::new(0), AtomicUsize::new(0));
        let read = |pac: &str| {
            assert_eq!(pac, PAC);
            reads.fetch_add(1, SeqCst);
            let rule = if *network.lock().unwrap() == "home" { "DIRECT" } else { "PROXY 127.0.0.1:7890" };
            ScriptRead::Script(format!("function FindProxyForURL(u, h) {{ return \"{rule}\"; }}"))
        };
        let evaluate = |copy: &str, _: &str, _: &PacMarks| {
            let copy = Url::parse(copy).ok()?;
            let body = get(copy.port()?, copy.path()).ok()?;
            Some(if body.contains("\"DIRECT\"") { String::new() } else { "127.0.0.1:7890".to_string() })
        };
        let on = || {
            asked.fetch_add(1, SeqCst);
            network.lock().unwrap().to_string()
        };
        let start = Instant::now();
        let at = |seconds: u64| PacBatch::new(&cache, start + Duration::from_secs(seconds), &read, &evaluate, &on);
        let home = at(0);
        assert_eq!(asked.load(SeqCst), 0, "not asked before a PAC is needed");
        assert_eq!(home.answer(PAC, &target("a")).as_deref(), Some(""));
        assert_eq!(home.answer(PAC, &target("b")).as_deref(), Some(""));
        assert_eq!((reads.load(SeqCst), asked.load(SeqCst)), (1, 1));
        // Another network, well within the 60 s.
        *network.lock().unwrap() = "office";
        assert_eq!(at(5).answer(PAC, &target("a")).as_deref(), Some("127.0.0.1:7890"));
        assert_eq!(reads.load(SeqCst), 2);
        // The batch from home still has its own script; what it works out now
        // is not the office's answer.
        assert_eq!(home.answer(PAC, &target("c")).as_deref(), Some(""));
        assert_eq!(at(6).answer(PAC, &target("c")).as_deref(), Some("127.0.0.1:7890"));
        assert_eq!(reads.load(SeqCst), 2, "the office's own script is reused as before");
    }

    /// A read that fails is shared by every host of the batch, and the next
    /// batch tries again.
    #[test]
    fn a_failed_read_is_shared_by_one_batch_only() {
        use std::sync::atomic::{AtomicUsize, Ordering::SeqCst};
        let cache = PacCache::default();
        let reads = AtomicUsize::new(0);
        let read = |_: &str| {
            reads.fetch_add(1, SeqCst);
            ScriptRead::Failed
        };
        let evaluate = |_: &str, _: &str, _: &PacMarks| -> Option<String> { panic!("no script to evaluate") };
        let batch = PacBatch::new(&cache, Instant::now(), &read, &evaluate, &one_network);
        for host in ["a", "b", "c", "d", "e"] {
            assert_eq!(batch.answer(PAC, &target(host)), None);
        }
        assert_eq!(reads.load(SeqCst), 1);
        assert_eq!(PacBatch::new(&cache, Instant::now(), &read, &evaluate, &one_network).answer(PAC, &target("a")), None);
        assert_eq!(reads.load(SeqCst), 2);
    }

    /// Holds a read until all eight callers hold the same read in flight (the
    /// table's own reference plus theirs), at most 5 s: no timing guess.
    fn all_eight_waiting(cache: &PacCache) {
        let deadline = Instant::now() + Duration::from_secs(5);
        while Instant::now() < deadline && cache.reading.lock().unwrap().get(PAC).map_or(0, Arc::strong_count) < 9 {
            std::thread::sleep(Duration::from_millis(2));
        }
    }

    /// Callers that ask while the script is being read wait for that read.
    #[test]
    fn reads_in_flight_are_shared() {
        use std::sync::atomic::{AtomicUsize, Ordering::SeqCst};
        let cache = PacCache::default();
        let reads = AtomicUsize::new(0);
        let read = |_: &str| {
            reads.fetch_add(1, SeqCst);
            all_eight_waiting(&cache);
            ScriptRead::Script("function FindProxyForURL(u, h) { return \"DIRECT\"; }".to_string())
        };
        let now = Instant::now();
        let start = std::sync::Barrier::new(8);
        let found: Vec<Found> = std::thread::scope(|scope| {
            let callers: Vec<_> = (0..8)
                .map(|_| {
                    scope.spawn(|| {
                        start.wait();
                        cache.script(PAC, now, &read)
                    })
                })
                .collect();
            callers.into_iter().map(|caller| caller.join().unwrap()).collect()
        });
        assert_eq!(reads.load(SeqCst), 1);
        let Found::Script(first) = found[0].clone() else { panic!("no script") };
        assert!(found.iter().all(|script| matches!(script, Found::Script(script) if Arc::ptr_eq(script, &first))));
    }

    /// One copy serves the whole batch and closes with it, whatever the
    /// evaluation did (here it fails without fetching the copy, as WinHTTP
    /// failing, timing out or never asking would); the next batch serves a
    /// new copy at a new address.
    #[test]
    fn one_copy_per_batch_closed_with_it() {
        let cache = PacCache::default();
        let read = |_: &str| ScriptRead::Script("function FindProxyForURL(u, h) { return \"SOCKS5 a:1\"; }".to_string());
        let copies = Mutex::new(Vec::new());
        let evaluate = |copy: &str, _: &str, _: &PacMarks| -> Option<String> {
            copies.lock().unwrap().push(copy.to_string());
            None
        };
        let batch = PacBatch::new(&cache, Instant::now(), &read, &evaluate, &one_network);
        for host in ["a", "b", "c"] {
            assert_eq!(batch.answer(PAC, &target(host)), None);
        }
        let first = copies.lock().unwrap().clone();
        assert_eq!(first.len(), 3);
        assert!(first.iter().all(|copy| *copy == first[0]), "{first:?}");
        let copy = Url::parse(&first[0]).unwrap();
        assert!(get(copy.port().unwrap(), copy.path()).unwrap().contains("\"SOCKS a:1\""));
        drop(batch);
        assert!(get(copy.port().unwrap(), copy.path()).is_err(), "closed with the batch");
        assert_eq!(PacBatch::new(&cache, Instant::now(), &read, &evaluate, &one_network).answer(PAC, &target("a")), None);
        assert_ne!(copies.lock().unwrap().last(), Some(&first[0]));
    }

    /// A server that asks for a sign-in (option B): the batch asks WinHTTP
    /// about the PAC address itself, with no marks and no copy (WinHTTP
    /// offers the Windows identity, the app does not), once per host; the
    /// read is not repeated within the batch, and the next batch reads again.
    #[test]
    fn a_sign_in_falls_back_to_winhttp_at_the_pac_address() {
        use std::sync::atomic::{AtomicUsize, Ordering::SeqCst};
        let cache = PacCache::default();
        let reads = AtomicUsize::new(0);
        let read = |_: &str| {
            reads.fetch_add(1, SeqCst);
            ScriptRead::SignIn
        };
        let asked = Mutex::new(Vec::new());
        let evaluate = |url: &str, target: &str, marks: &PacMarks| {
            asked.lock().unwrap().push((url.to_string(), target.to_string(), marks.clone()));
            Some("127.0.0.1:7890".to_string())
        };
        let batch = PacBatch::new(&cache, Instant::now(), &read, &evaluate, &one_network);
        assert_eq!(batch.answer(PAC, &target("a")).as_deref(), Some("127.0.0.1:7890"));
        assert_eq!(batch.answer(PAC, &target("b")).as_deref(), Some("127.0.0.1:7890"));
        assert_eq!(reads.load(SeqCst), 1);
        assert_eq!(
            *asked.lock().unwrap(),
            vec![
                (PAC.to_string(), "https://a.example/".to_string(), PacMarks::default()),
                (PAC.to_string(), "https://b.example/".to_string(), PacMarks::default()),
            ]
        );
        assert!(batch.copies.borrow().is_empty(), "no rewritten copy");
        drop(batch);
        PacBatch::new(&cache, Instant::now(), &read, &evaluate, &one_network).answer(PAC, &target("a"));
        assert_eq!(reads.load(SeqCst), 2);
    }

    /// A read in flight that fails is shared too (one read for every caller
    /// waiting on it), and the next batch reads again and recovers.
    #[test]
    fn a_failed_read_in_flight_is_shared_and_the_next_batch_recovers() {
        use std::sync::atomic::{AtomicUsize, Ordering::SeqCst};
        let cache = PacCache::default();
        let reads = AtomicUsize::new(0);
        let failing = |_: &str| {
            reads.fetch_add(1, SeqCst);
            all_eight_waiting(&cache);
            ScriptRead::Failed
        };
        let now = Instant::now();
        let start = std::sync::Barrier::new(8);
        let found: Vec<Found> = std::thread::scope(|scope| {
            let callers: Vec<_> = (0..8)
                .map(|_| {
                    scope.spawn(|| {
                        start.wait();
                        cache.script(PAC, now, &failing)
                    })
                })
                .collect();
            callers.into_iter().map(|caller| caller.join().unwrap()).collect()
        });
        assert_eq!(reads.load(SeqCst), 1);
        assert!(found.iter().all(|found| matches!(found, Found::Failed)));
        let working = |_: &str| ScriptRead::Script("function FindProxyForURL(u, h) { return \"DIRECT\"; }".to_string());
        assert!(matches!(cache.script(PAC, now, &working), Found::Script(_)));
    }

    /// Two batches alive at once serve their own copies at their own
    /// addresses; dropping one closes only its own.
    #[test]
    fn two_live_batches_have_their_own_copies() {
        let cache = PacCache::default();
        let read = |_: &str| ScriptRead::Script("function FindProxyForURL(u, h) { return \"SOCKS5 a:1\"; }".to_string());
        let copies = Mutex::new(Vec::new());
        let evaluate = |copy: &str, _: &str, _: &PacMarks| -> Option<String> {
            copies.lock().unwrap().push(Url::parse(copy).unwrap());
            None
        };
        let first = PacBatch::new(&cache, Instant::now(), &read, &evaluate, &one_network);
        let second = PacBatch::new(&cache, Instant::now(), &read, &evaluate, &one_network);
        first.answer(PAC, &target("a"));
        second.answer(PAC, &target("a"));
        let (one, two) = {
            let copies = copies.lock().unwrap();
            (copies[0].clone(), copies[1].clone())
        };
        assert_ne!(one, two);
        let served = |copy: &Url| get(copy.port().unwrap(), copy.path()).is_ok_and(|reply| reply.starts_with("HTTP/1.1 200"));
        assert!(served(&one) && served(&two));
        drop(first);
        assert!(!served(&one), "the first batch's copy closed with it");
        assert!(served(&two), "the second batch's copy is still served");
        drop(second);
        assert!(!served(&two));
    }
}
