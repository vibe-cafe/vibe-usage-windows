//! Lets Claude Code follow a SOCKS5 proxy when that is all the user has: the
//! system's, or an `ALL_PROXY` alone (vibe-usage-windows#134). Claude Code
//! speaks only to HTTP proxies and would go direct past a SOCKS one with the
//! user's login (network-privacy principle, rules 1, 2 and 6). The Windows
//! counterpart of macOS `ClaudeSOCKSRelay`, for one quota read:
//!
//! - It listens on 127.0.0.1 only, at a port the system picks. Dropping it
//!   closes the port and every connection.
//! - It carries only `CONNECT` to Anthropic's own domains on port 443, for a
//!   process that has the random credential made for this read (Claude Code
//!   gets it inside `HTTPS_PROXY`). It never sees inside TLS.
//! - It sends them through the SOCKS5 proxy the read started with, the host by
//!   name: this computer looks up no address.
//! - There is no other way out of it: nothing here connects direct. A proxy
//!   that is down, refuses or drops the connection fails the read.

use std::io;
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::Arc;

use base64::engine::general_purpose::STANDARD;
use base64::Engine;
use tokio::io::{copy_bidirectional, AsyncReadExt, AsyncWriteExt, BufReader};
use tokio::net::{TcpListener, TcpStream};
use tokio::task::{JoinHandle, JoinSet};

use crate::system_proxy::Route;

const DOMAINS: [&str; 3] = ["anthropic.com", "claude.com", "claude.ai"];
const MAX_HEADER_BYTES: usize = 8 * 1024;

pub struct ClaudeRelay {
    url: String,
    shared: Arc<Shared>,
    task: JoinHandle<()>,
}

impl Drop for ClaudeRelay {
    fn drop(&mut self) {
        // Takes the listener and its connections with it.
        self.task.abort();
    }
}

struct Shared {
    /// The `Proxy-Authorization` value to expect.
    authorization: String,
    /// The SOCKS proxy (`host:port`) of each host that has one.
    proxies: Vec<(String, String)>,
    tried: AtomicBool,
    reached: AtomicBool,
}

impl ClaudeRelay {
    /// `routes`: Claude Code's hosts, as `egress_check::relay_routes` gives them.
    pub async fn start(routes: Vec<(String, Route)>) -> io::Result<Self> {
        let mut secret = [0u8; 24];
        getrandom::fill(&mut secret).map_err(|_| io::Error::other("no random credential"))?;
        let credential = format!("vibe-usage:{}", hex::encode(secret));
        let listener = TcpListener::bind(("127.0.0.1", 0)).await?;
        let url = format!("http://{credential}@{}", listener.local_addr()?);
        let proxies = routes
            .into_iter()
            .filter_map(|(host, route)| if let Route::Socks(proxy) = route { Some((host, proxy)) } else { None })
            .collect();
        let shared = Arc::new(Shared {
            authorization: format!("Basic {}", STANDARD.encode(credential)),
            proxies,
            tried: AtomicBool::new(false),
            reached: AtomicBool::new(false),
        });
        let task = tokio::spawn({
            let shared = shared.clone();
            async move {
                let mut connections = JoinSet::new();
                loop {
                    if let Ok((client, _)) = listener.accept().await {
                        connections.spawn(serve(client, shared.clone()));
                    }
                }
            }
        });
        Ok(Self { url, shared, task })
    }

    /// The HTTP proxy to hand to Claude Code, credential included.
    pub fn url(&self) -> &str {
        &self.url
    }

    /// Claude Code asked for a connection and the SOCKS proxy never accepted one.
    pub fn proxy_down(&self) -> bool {
        self.shared.tried.load(Ordering::SeqCst) && !self.shared.reached.load(Ordering::SeqCst)
    }
}

async fn serve(client: TcpStream, shared: Arc<Shared>) -> io::Result<()> {
    // What the client sends right behind its header stays in the reader.
    let mut client = BufReader::new(client);
    let mut header = Vec::new();
    while !header.ends_with(b"\r\n\r\n") {
        if header.len() == MAX_HEADER_BYTES {
            return Ok(());
        }
        header.push(client.read_u8().await?);
    }
    let upstream = match shared.target(&String::from_utf8_lossy(&header)) {
        Ok(host) => shared.connect(&host).await.map_err(|_| "502 Bad Gateway"),
        Err(status) => Err(status),
    };
    match upstream {
        Ok(mut upstream) => {
            client.write_all(b"HTTP/1.1 200 Connection Established\r\n\r\n").await?;
            copy_bidirectional(&mut client, &mut upstream).await?;
        }
        Err(status) => {
            let reply = format!("HTTP/1.1 {status}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
            client.write_all(reply.as_bytes()).await?;
        }
    }
    Ok(())
}

impl Shared {
    /// The host a request may be carried to, or the status it is refused with.
    fn target(&self, header: &str) -> Result<String, &'static str> {
        let mut lines = header.split("\r\n");
        let mut request = lines.next().unwrap_or_default().split(' ');
        if request.next() != Some("CONNECT") {
            return Err("405 Method Not Allowed");
        }
        let authorized = lines.filter_map(|line| line.split_once(':')).any(|(name, value)| {
            name.trim().eq_ignore_ascii_case("proxy-authorization") && value.trim() == self.authorization
        });
        if !authorized {
            return Err("407 Proxy Authentication Required");
        }
        request
            .next()
            .and_then(|target| target.strip_suffix(":443"))
            .map(str::to_ascii_lowercase)
            .filter(|host| allowed(host))
            .ok_or("403 Forbidden")
    }

    /// SOCKS5 without a password, the host by name (address type 3).
    async fn connect(&self, host: &str) -> io::Result<TcpStream> {
        // A host the routes do not list, or send direct (it came here past
        // `NO_PROXY`), goes through the proxy as well.
        let named = self.proxies.iter().find(|(name, _)| name == host);
        let (_, proxy) = named.or(self.proxies.first()).ok_or(io::ErrorKind::NotFound)?;
        self.tried.store(true, Ordering::SeqCst);
        let mut stream = TcpStream::connect(proxy).await?;
        self.reached.store(true, Ordering::SeqCst);

        stream.write_all(&[5, 1, 0]).await?;
        let mut method = [0; 2];
        stream.read_exact(&mut method).await?;
        if method != [5, 0] {
            return Err(io::ErrorKind::PermissionDenied.into());
        }
        let mut request = vec![5, 1, 0, 3, host.len() as u8];
        request.extend_from_slice(host.as_bytes());
        request.extend_from_slice(&443u16.to_be_bytes());
        stream.write_all(&request).await?;
        let mut reply = [0; 4];
        stream.read_exact(&mut reply).await?;
        if reply[..2] != [5, 0] {
            return Err(io::ErrorKind::ConnectionRefused.into());
        }
        // The address the proxy bound, and its port.
        let bound = match reply[3] {
            1 => 4,
            3 => stream.read_u8().await? as usize,
            4 => 16,
            _ => return Err(io::ErrorKind::InvalidData.into()),
        };
        stream.read_exact(&mut vec![0; bound + 2]).await?;
        Ok(stream)
    }
}

/// One of Anthropic's own domains or a name under it.
fn allowed(host: &str) -> bool {
    host.len() <= 253
        && host.bytes().all(|byte| byte.is_ascii_alphanumeric() || byte == b'-' || byte == b'.')
        && DOMAINS.iter().any(|domain| {
            host.strip_suffix(domain).is_some_and(|prefix| prefix.is_empty() || prefix.ends_with('.'))
        })
}

/// Stand-ins on loopback, shared with the quota read's tests.
#[cfg(test)]
pub mod fixtures {
    use super::*;
    use std::sync::Mutex;
    use std::time::{Duration, Instant};

    /// What the stand-in SOCKS5 proxy does with a connection.
    #[derive(Clone, Copy, Debug, PartialEq)]
    pub enum Behavior {
        /// Grants it and answers each line the client sends with this one.
        Answer(&'static str),
        /// Wants a user name and password.
        WantsPassword,
        /// Reports that it could not connect.
        Refuses,
        /// Hangs up in the middle of the handshake.
        HangsUp,
        /// Grants it, then hangs up as soon as the client sends something.
        Breaks,
    }

    pub struct SocksServer {
        /// `host:port`.
        pub address: String,
        /// Every host asked for, by name.
        pub hosts: Arc<Mutex<Vec<String>>>,
        task: JoinHandle<()>,
    }

    impl Drop for SocksServer {
        fn drop(&mut self) {
            self.task.abort();
        }
    }

    impl SocksServer {
        pub async fn start(behavior: Behavior) -> Self {
            let listener = TcpListener::bind(("127.0.0.1", 0)).await.unwrap();
            let address = listener.local_addr().unwrap().to_string();
            let hosts = Arc::new(Mutex::new(Vec::new()));
            let seen = hosts.clone();
            let task = tokio::spawn(async move {
                let mut connections = JoinSet::new();
                while let Ok((stream, _)) = listener.accept().await {
                    connections.spawn(answer(stream, behavior, seen.clone()));
                }
            });
            Self { address, hosts, task }
        }

        pub fn hosts(&self) -> Vec<String> {
            self.hosts.lock().unwrap().clone()
        }
    }

    async fn answer(stream: TcpStream, behavior: Behavior, seen: Arc<Mutex<Vec<String>>>) -> io::Result<()> {
        let mut stream = BufReader::new(stream);
        let mut greeting = [0; 3];
        stream.read_exact(&mut greeting).await?;
        assert_eq!(greeting, [5, 1, 0]);
        if behavior == Behavior::WantsPassword {
            return stream.write_all(&[5, 0xff]).await;
        }
        stream.write_all(&[5, 0]).await?;
        let mut head = [0; 5];
        stream.read_exact(&mut head).await?;
        // The host comes by name, never as an address looked up here.
        assert_eq!(head[..4], [5, 1, 0, 3]);
        let mut name = vec![0; head[4] as usize];
        stream.read_exact(&mut name).await?;
        assert_eq!(stream.read_u16().await?, 443);
        seen.lock().unwrap().push(String::from_utf8(name).unwrap());
        match behavior {
            Behavior::Refuses => return stream.write_all(&[5, 5, 0, 1, 0, 0, 0, 0, 0, 0]).await,
            Behavior::HangsUp => return Ok(()),
            _ => stream.write_all(&[5, 0, 0, 1, 127, 0, 0, 1, 0, 1]).await?,
        }
        loop {
            while stream.read_u8().await? != b'\n' {}
            let Behavior::Answer(line) = behavior else { return Ok(()) };
            stream.write_all(format!("{line}\n").as_bytes()).await?;
        }
    }

    /// An address nothing listens on, held so that nothing else can.
    pub fn closed_port() -> (tokio::net::TcpSocket, String) {
        let socket = tokio::net::TcpSocket::new_v4().unwrap();
        socket.bind("127.0.0.1:0".parse().unwrap()).unwrap();
        let address = socket.local_addr().unwrap().to_string();
        (socket, address)
    }

    /// Waits until nothing accepts at the port in `url` any more.
    pub async fn closes(url: &str) {
        let address = url.rsplit_once('@').unwrap().1.to_string();
        let since = Instant::now();
        while TcpStream::connect(&address).await.is_ok() {
            assert!(since.elapsed() < Duration::from_secs(20), "the relay still listens");
            tokio::time::sleep(Duration::from_millis(20)).await;
        }
    }
}

#[cfg(test)]
mod tests {
    use super::fixtures::{closes, Behavior, SocksServer};
    use super::*;

    fn socks(host: &str, server: &SocksServer) -> (String, Route) {
        (host.to_string(), Route::Socks(server.address.clone()))
    }

    fn authorization(relay: &ClaudeRelay) -> String {
        let credential = relay.url().strip_prefix("http://").unwrap().rsplit_once('@').unwrap().0;
        format!("Proxy-Authorization: Basic {}\r\n", STANDARD.encode(credential))
    }

    /// Sends `request` (then `payload`) to the relay: its status, and the connection.
    async fn ask(relay: &ClaudeRelay, request: &str, headers: &str, payload: &[u8]) -> (u16, BufReader<TcpStream>) {
        let address = relay.url().rsplit_once('@').unwrap().1;
        assert!(address.starts_with("127.0.0.1:"));
        let mut client = BufReader::new(TcpStream::connect(address).await.unwrap());
        let mut bytes = format!("{request} HTTP/1.1\r\n{headers}\r\n").into_bytes();
        bytes.extend_from_slice(payload);
        client.write_all(&bytes).await.unwrap();
        let mut reply = Vec::new();
        while !reply.ends_with(b"\r\n\r\n") {
            reply.push(client.read_u8().await.unwrap());
        }
        let status = String::from_utf8(reply).unwrap().split(' ').nth(1).unwrap().parse().unwrap();
        (status, client)
    }

    #[tokio::test]
    async fn only_anthropic_over_tls_with_the_credential_of_this_read() {
        let server = SocksServer::start(Behavior::Answer("ok")).await;
        let routes = vec![socks("api.anthropic.com", &server)];
        let relay = ClaudeRelay::start(routes.clone()).await.unwrap();
        let other = ClaudeRelay::start(routes).await.unwrap();
        let own = authorization(&relay);
        for wrong in [String::new(), authorization(&other), "Proxy-Authorization: Basic dmliZS11c2FnZTo=\r\n".into()] {
            assert_eq!(ask(&relay, "CONNECT api.anthropic.com:443", &wrong, b"").await.0, 407, "{wrong}");
        }
        for target in [
            "example.com:443",
            "evilclaude.ai:443",
            "claude.ai.example.com:443",
            "example.com/.claude.ai:443",
            "example.com@claude.ai:443",
            "127.0.0.1:443",
            "api.anthropic.com:80",
            "api.anthropic.com",
        ] {
            assert_eq!(ask(&relay, &format!("CONNECT {target}"), &own, b"").await.0, 403, "{target}");
        }
        assert_eq!(ask(&relay, "GET http://api.anthropic.com/", &own, b"").await.0, 405);
        assert!(server.hosts().is_empty(), "refused requests never reach the proxy");
        assert!(!relay.proxy_down());
    }

    #[tokio::test]
    async fn carries_bytes_through_the_proxy_of_each_host_until_dropped() {
        let first = SocksServer::start(Behavior::Answer("first")).await;
        let second = SocksServer::start(Behavior::Answer("second")).await;
        let relay = ClaudeRelay::start(vec![
            ("platform.claude.com".into(), Route::Direct),
            socks("api.anthropic.com", &first),
            socks("claude.ai", &second),
        ])
        .await
        .unwrap();
        let own = authorization(&relay);
        let mut open = Vec::new();
        for (target, line) in [
            ("api.anthropic.com:443", "first\n"),
            ("CLAUDE.AI:443", "second\n"),
            // Not listed, and sent direct by its route: through the proxy
            // too, as nothing here connects direct.
            ("statsig.anthropic.com:443", "first\n"),
            ("platform.claude.com:443", "first\n"),
        ] {
            // The first bytes may come right behind the request.
            let (status, mut client) = ask(&relay, &format!("CONNECT {target}"), &own, b"\x16\x03\x01\n").await;
            assert_eq!(status, 200, "{target}");
            let mut answer = vec![0; line.len()];
            client.read_exact(&mut answer).await.unwrap();
            assert_eq!(answer, line.as_bytes(), "{target}");
            open.push(client);
        }
        assert_eq!(first.hosts(), ["api.anthropic.com", "statsig.anthropic.com", "platform.claude.com"]);
        assert_eq!(second.hosts(), ["claude.ai"]);
        assert!(!relay.proxy_down());

        let url = relay.url().to_string();
        drop(relay);
        closes(&url).await;
        for mut client in open {
            assert!(!matches!(client.read(&mut [0; 1]).await, Ok(1..)), "a connection outlived the relay");
        }
    }
}
