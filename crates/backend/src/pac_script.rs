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
//!   with WinHTTP (3 s timeouts, and 3 s for the whole body), file URLs from
//!   disk; at most 1 MiB. A script that cannot be read, is empty, too big or
//!   late gives no answer, so the route is unresolved, never direct. A script
//!   read is kept 60 s, as the answers are.
//! - Served to WinHTTP from 127.0.0.1, at a random port and name (`Served`),
//!   only while one evaluation runs: dropping it stops the listener.
#![cfg_attr(not(windows), allow(dead_code))]

use std::collections::HashMap;
use std::io::{Read, Write};
use std::net::{Ipv4Addr, TcpListener, TcpStream};
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Arc, LazyLock, Mutex};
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
static ADDRESS: LazyLock<Regex> = LazyLock::new(|| Regex::new(r"^(?:\[([^\]]+)\]|([^:]+))(?::(\d+))?$").unwrap());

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
/// host and port; without a port, any port of that host.
pub fn names_address(token: &str, host: &str, port: u16) -> bool {
    let Some(parts) = ADDRESS.captures(token) else { return false };
    let name = parts.get(1).or_else(|| parts.get(2)).map(|m| m.as_str()).unwrap_or_default();
    if !name.eq_ignore_ascii_case(host.trim_matches(['[', ']'])) {
        return false;
    }
    parts.get(3).is_none_or(|given| given.as_str().parse::<u32>().is_ok_and(|given| given == u32::from(port)))
}

/// The script behind a PAC address, read directly (no proxy), or `None`.
pub fn read_script(pac_url: &str) -> Option<String> {
    let url = Url::parse(pac_url).ok()?;
    let bytes = match url.scheme() {
        "file" => read_file(&url)?,
        "http" | "https" => read_http(&url)?,
        _ => return None,
    };
    let text = String::from_utf8_lossy(&bytes).into_owned();
    (!text.trim().is_empty()).then_some(text)
}

fn read_file(url: &Url) -> Option<Vec<u8>> {
    let path = url.to_file_path().ok()?;
    let mut bytes = Vec::new();
    std::fs::File::open(path).ok()?.take(MAX_SCRIPT_BYTES as u64 + 1).read_to_end(&mut bytes).ok()?;
    (bytes.len() <= MAX_SCRIPT_BYTES).then_some(bytes)
}

/// http and https with WinHTTP, never through a proxy (`NO_PROXY` session),
/// following redirects as WinHTTP does; 200 only.
#[cfg(windows)]
fn read_http(url: &Url) -> Option<Vec<u8>> {
    use core::ffi::c_void;
    use windows_sys::Win32::Networking::WinHttp::{
        WinHttpCloseHandle, WinHttpConnect, WinHttpOpen, WinHttpOpenRequest, WinHttpQueryHeaders, WinHttpReadData,
        WinHttpReceiveResponse, WinHttpSendRequest, WinHttpSetTimeouts, WINHTTP_ACCESS_TYPE_NO_PROXY,
        WINHTTP_FLAG_SECURE, WINHTTP_QUERY_FLAG_NUMBER, WINHTTP_QUERY_STATUS_CODE,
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
    let host = url.host_str()?.trim_matches(['[', ']']).to_string();
    let port = url.port_or_known_default()?;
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
            return None;
        }
        WinHttpSetTimeouts(session.0, 3000, 3000, 3000, 3000);
        let connection = Handle(WinHttpConnect(session.0, host.as_ptr(), port, 0));
        if connection.0.is_null() {
            return None;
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
        if request.0.is_null()
            || WinHttpSendRequest(request.0, std::ptr::null(), 0, std::ptr::null(), 0, 0, 0) == 0
            || WinHttpReceiveResponse(request.0, std::ptr::null_mut()) == 0
        {
            return None;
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
        if queried == 0 || status != 200 {
            return None;
        }
        let mut body = Vec::new();
        let mut chunk = vec![0u8; 16 * 1024];
        loop {
            let mut read: u32 = 0;
            if WinHttpReadData(request.0, chunk.as_mut_ptr().cast(), chunk.len() as u32, &mut read) == 0 {
                return None;
            }
            if read == 0 {
                return Some(body);
            }
            body.extend_from_slice(&chunk[..read as usize]);
            if body.len() > MAX_SCRIPT_BYTES || started.elapsed() > READ_LIMIT {
                return None;
            }
        }
    }
}

#[cfg(not(windows))]
fn read_http(_url: &Url) -> Option<Vec<u8>> {
    None
}

static SCRIPTS: Mutex<Option<HashMap<String, (Instant, Arc<Rewritten>)>>> = Mutex::new(None);

/// The rewritten script behind a PAC address, read at most once a minute.
/// A script that cannot be read is not remembered: the next request tries again.
pub fn cached_script(pac_url: &str) -> Option<Arc<Rewritten>> {
    if let Some((at, script)) = SCRIPTS
        .lock()
        .unwrap_or_else(|poisoned| poisoned.into_inner())
        .get_or_insert_with(HashMap::new)
        .get(pac_url)
        .cloned()
    {
        if at.elapsed() < SCRIPT_CACHE {
            return Some(script);
        }
    }
    let script = Arc::new(rewrite(&read_script(pac_url)?));
    SCRIPTS
        .lock()
        .unwrap_or_else(|poisoned| poisoned.into_inner())
        .get_or_insert_with(HashMap::new)
        .insert(pac_url.to_string(), (Instant::now(), script.clone()));
    Some(script)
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
        assert!(read_script(&small).unwrap().contains("SOCKS5 a:1"));
        let big = format!("function FindProxyForURL(u, h) {{ return \"DIRECT\"; }}\n//{}\n", "x".repeat(MAX_SCRIPT_BYTES));
        assert_eq!(read_script(&file("big.pac", &big)), None);
        assert_eq!(read_script(&file("empty.pac", " \n")), None);
        assert_eq!(read_script(&Url::from_file_path(dir.path().join("missing.pac")).unwrap().to_string()), None);
        assert_eq!(read_script("ftp://127.0.0.1/proxy.pac"), None);
        // Remembered once read; a missing one is not.
        let cached = cached_script(&small).unwrap();
        assert_eq!(cached.script, "function FindProxyForURL(u, h) { return \"SOCKS a:1; DIRECT\"; }");
        std::fs::remove_file(dir.path().join("small.pac")).unwrap();
        assert!(Arc::ptr_eq(&cached_script(&small).unwrap(), &cached));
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
}
