//! The PAC script itself, for the system's evaluator (vibe-usage-windows#205).
//!
//! WinHTTP skips two keywords browsers know, `SOCKS5` and `HTTPS` (a proxy
//! spoken to over TLS): `SOCKS5 a; DIRECT`, genpac's template, answers DIRECT,
//! so a vendor request went direct. The app reads the script itself and hands
//! WinHTTP a rewritten copy, the CLI's rule (vibe-cafe/vibe-usage#273):
//! `SOCKS5 ` becomes `SOCKS `, `HTTPS a` becomes `PROXY a` with `a` remembered
//! as a TLS proxy (`PacMarks`). Only those two keywords change, never the
//! script's rules. A keyword the script puts together at run time
//! (`"SOCKS" + "5 "`) is not rewritten.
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

/// The addresses the original script names after `HTTPS` (`tls`) and after
/// `PROXY` (`plain`), as written (`host`, `host:port`, `[v6]:port`).
#[derive(Debug, Clone, Default, PartialEq, Eq)]
pub struct PacMarks {
    pub tls: Vec<String>,
    pub plain: Vec<String>,
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Rewritten {
    pub script: String,
    pub marks: PacMarks,
}

// The CLI's patterns (`PAC_PATTERNS` in its src/pac.js). An entry's address:
// anything up to a space, `;` or a quote. `HTTPS` only before a space, so
// `https:` in a script is left alone.
static SOCKS5: LazyLock<Regex> = LazyLock::new(|| Regex::new(r"(?i)\bSOCKS5(\s)").unwrap());
static HTTPS: LazyLock<Regex> = LazyLock::new(|| Regex::new(r#"(?i)\bHTTPS(\s+)([^\s;"'`]+)"#).unwrap());
static PROXY: LazyLock<Regex> = LazyLock::new(|| Regex::new(r#"(?i)\bPROXY\s+([^\s;"'`]+)"#).unwrap());
static ADDRESS: LazyLock<Regex> = LazyLock::new(|| Regex::new(r"^(?:\[([^\]]+)\]|([^:]+))(?::(\d+))?$").unwrap());

/// The script with its `SOCKS5` and `HTTPS` entries rewritten for WinHTTP,
/// and the addresses named after `HTTPS` and `PROXY` in the original.
pub fn rewrite(text: &str) -> Rewritten {
    let plain = PROXY.captures_iter(text).map(|found| found[1].to_string()).collect();
    let socks = SOCKS5.replace_all(text, "SOCKS${1}");
    let mut tls = Vec::new();
    let script = HTTPS
        .replace_all(&socks, |found: &Captures| {
            tls.push(found[2].to_string());
            format!("PROXY{}{}", &found[1], &found[2])
        })
        .into_owned();
    Rewritten { script, marks: PacMarks { tls, plain } }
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

    /// The CLI's case: both keywords, `https:` left alone, addresses remembered.
    #[test]
    fn the_keyword_rewrite() {
        let Rewritten { script, marks } = rewrite(
            &[
                "function FindProxyForURL(url, host) {",
                "  if (url.substring(0, 6) == \"https:\") return \"SOCKS5 a:1080; socks5 b:1080; DIRECT\";",
                "  if (host == 'x') return 'HTTPS p.example:443; PROXY q:3128';",
                "  return \"HTTPS [::1]:8443\";",
                "}",
            ]
            .join("\n"),
        );
        assert!(script.contains("\"https:\""));
        assert!(script.contains("\"SOCKS a:1080; SOCKS b:1080; DIRECT\""));
        assert!(script.contains("'PROXY p.example:443; PROXY q:3128'"));
        assert!(script.contains("\"PROXY [::1]:8443\""));
        assert!(!script.to_ascii_uppercase().contains("SOCKS5") && !script.contains("HTTPS "));
        assert_eq!(
            marks,
            PacMarks { tls: vec!["p.example:443".into(), "[::1]:8443".into()], plain: vec!["q:3128".into()] }
        );
        // `SOCKS5 a; SOCKS a; DIRECT` keeps its order; only the keyword changes.
        assert_eq!(rewrite("SOCKS5 a:1; SOCKS a:1; DIRECT").script, "SOCKS a:1; SOCKS a:1; DIRECT");
        // Not a keyword: part of a longer word, or not followed by a space.
        assert_eq!(rewrite("MYSOCKS5 a; SOCKS5; HTTPSX b; https://c").script, "MYSOCKS5 a; SOCKS5; HTTPSX b; https://c");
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
