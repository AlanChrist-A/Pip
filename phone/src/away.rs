//! The road through the relay: a WebSocket over ordinary web encryption, carrying the same sealed conversation as at home.
use crate::link::{session, Model, Road};
use rustls::pki_types::{ServerName, UnixTime};
use rustls::{ClientConfig, ClientConnection, RootCertStore, StreamOwned};
use std::cell::RefCell;
use std::io::{Error, ErrorKind, Read, Result, Write};
use std::net::{TcpStream, ToSocketAddrs};
use std::sync::mpsc::{Receiver, Sender};
use std::sync::{Arc, Mutex};
use std::time::{Duration, Instant, SystemTime};

const FILE: &str = "/data/data/com.deskpip.phone/files/relay";
/// The laptop's clock when last heard. This phone's own clock can be years off, which would make every web certificate look invalid.
static CLOCK: Mutex<Option<(Instant, u64)>> = Mutex::new(None);

fn good(host: &str, key: &str) -> bool {
    key.len() == 64 && key.bytes().all(|b| b.is_ascii_hexdigit()) && host.contains('.') && host.len() < 100 && host.bytes().all(|b| b.is_ascii_alphanumeric() || b == b'.' || b == b'-')
}

/// Called with every state from home; writes only when something changed or a day has passed.
pub fn remember(host: &str, key: &str, time: u64) {
    *CLOCK.lock().unwrap() = Some((Instant::now(), time));
    if !good(host, key) { let _ = std::fs::remove_file(FILE); return }
    if let Some((h, k, t)) = read() { if h == host && k == key && time.abs_diff(t) < 86400 { return } }
    let _ = std::fs::write(FILE, format!("{host}\n{key}\n{time}\n"));
}
fn read() -> Option<(String, String, u64)> {
    let t = std::fs::read_to_string(FILE).ok()?;
    let mut l = t.lines();
    let (h, k, t) = (l.next()?.to_string(), l.next()?.to_string(), l.next()?.parse().ok()?);
    good(&h, &k).then_some((h, k, t))
}
pub fn address() -> Option<(String, String)> { read().map(|(h, k, _)| (h, k)) }

#[derive(Debug)]
struct Clock;
impl rustls::time_provider::TimeProvider for Clock {
    fn current_time(&self) -> Option<UnixTime> {
        let own = SystemTime::now().duration_since(SystemTime::UNIX_EPOCH).map_or(0, |d| d.as_secs());
        let heard = CLOCK.lock().unwrap().map_or(0, |(at, t)| t + at.elapsed().as_secs());
        let saved = read().map_or(0, |r| r.2);
        Some(UnixTime::since_unix_epoch(Duration::from_secs(own.max(heard).max(saved))))
    }
}

/// Takes one whole frame off the front: its kind and contents. The relay never sends split or masked frames.
fn frame(raw: &mut Vec<u8>) -> Result<Option<(u8, Vec<u8>)>> {
    if raw.len() < 2 { return Ok(None) }
    let (at, len) = match raw[1] {
        n if n & 128 != 0 => return Err(ErrorKind::InvalidData.into()),
        126 if raw.len() < 4 => return Ok(None),
        126 => (4, u16::from_be_bytes([raw[2], raw[3]]) as usize),
        127 => return Err(ErrorKind::InvalidData.into()),       // over 64 KB: never ours
        n => (2, n as usize),
    };
    if raw.len() < at + len { return Ok(None) }
    let (kind, body) = (raw[0], raw[at..at + len].to_vec());
    raw.drain(..at + len);
    if kind & 128 == 0 { return Err(ErrorKind::InvalidData.into()) }
    Ok(Some((kind & 15, body)))
}

struct Wire { tls: StreamOwned<ClientConnection, TcpStream>, raw: Vec<u8>, data: Vec<u8>, peer: Option<bool> }
impl Wire {
    fn send(&mut self, kind: u8, body: &[u8]) -> Result<()> {
        let mut mask = [0u8; 4];
        std::fs::File::open("/dev/urandom")?.read_exact(&mut mask)?;
        let mut f = vec![128 | kind];
        if body.len() < 126 { f.push(128 | body.len() as u8) } else { f.push(128 | 126); f.extend((body.len() as u16).to_be_bytes()) }
        f.extend(mask);
        f.extend(body.iter().enumerate().map(|(i, b)| b ^ mask[i % 4]));
        self.tls.write_all(&f)?;
        self.tls.flush()
    }
    /// Reads once and sorts what came.
    fn pump(&mut self) -> Result<()> {
        let mut b = [0u8; 4096];
        let n = self.tls.read(&mut b)?;
        if n == 0 { return Err(ErrorKind::UnexpectedEof.into()) }
        self.raw.extend_from_slice(&b[..n]);
        self.sort()
    }
    fn sort(&mut self) -> Result<()> {
        while let Some((kind, body)) = frame(&mut self.raw)? {
            match kind {
                1 => { self.peer = Some(body == b"peer"); self.data.clear() }
                2 => self.data.extend(body),
                8 => return Err(ErrorKind::ConnectionAborted.into()),
                9 => { self.tls.sock.set_nonblocking(false)?; self.send(10, &body)? }
                _ => {}
            }
        }
        Ok(())
    }
}

struct Relay<'a>(&'a RefCell<Wire>);
impl Read for Relay<'_> {
    fn read(&mut self, b: &mut [u8]) -> Result<usize> {
        let mut w = self.0.borrow_mut();
        while w.data.is_empty() {
            if w.peer.is_some() { return Ok(0) }        // the laptop left or came back: this conversation is over
            w.pump()?;
        }
        let n = b.len().min(w.data.len());
        b[..n].copy_from_slice(&w.data[..n]);
        w.data.drain(..n);
        Ok(n)
    }
}
impl Write for Relay<'_> {
    fn write(&mut self, b: &[u8]) -> Result<usize> { let n = b.len().min(16384); self.0.borrow_mut().send(2, &b[..n])?; Ok(n) }
    fn flush(&mut self) -> Result<()> { Ok(()) }
}
impl Road for Relay<'_> { fn block(&self, yes: bool) -> Result<()> { self.0.borrow().tls.sock.set_nonblocking(!yes) } }

fn dial(host: &str, key: &str) -> std::result::Result<Wire, Box<dyn std::error::Error>> {
    let to = (host, 443).to_socket_addrs()?.find(|a| a.is_ipv4()).ok_or("no address")?;
    let s = TcpStream::connect_timeout(&to, Duration::from_secs(8))?;
    s.set_nodelay(true)?;
    s.set_read_timeout(Some(Duration::from_secs(6)))?;
    s.set_write_timeout(Some(Duration::from_secs(6)))?;
    let roots = RootCertStore { roots: webpki_roots::TLS_SERVER_ROOTS.to_vec() };
    let cfg = ClientConfig::builder_with_details(Arc::new(rustls::crypto::ring::default_provider()), Arc::new(Clock))
        .with_safe_default_protocol_versions()?.with_root_certificates(roots).with_no_client_auth();
    let mut tls = StreamOwned::new(ClientConnection::new(Arc::new(cfg), ServerName::try_from(host.to_string())?)?, s);
    write!(tls, "GET /phone HTTP/1.1\r\nHost: {host}\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Version: 13\r\nSec-WebSocket-Key: cGlwIHBob25lIHJlbGF5IQ==\r\nX-Pip-Key: {key}\r\n\r\n")?;
    tls.flush()?;
    let (mut raw, mut b) = (Vec::new(), [0u8; 2048]);
    let end = loop {
        if let Some(i) = raw.windows(4).position(|w| w == b"\r\n\r\n") { break i + 4 }
        if raw.len() > 16384 { return Err("odd answer".into()) }
        let n = tls.read(&mut b)?;
        if n == 0 { return Err("closed".into()) }
        raw.extend_from_slice(&b[..n]);
    };
    if !raw.starts_with(b"HTTP/1.1 101") { return Err("turned away".into()) }
    raw.drain(..end);
    let mut w = Wire { tls, raw, data: vec![], peer: None };
    w.sort()?;          // the first message often arrives together with the answer
    Ok(w)
}

/// Waits at the relay for the laptop and talks to it. Comes back with a socket if the laptop turns up on this Wi-Fi.
pub fn visit(at: &(String, String), pair: (String, Vec<u8>), model: &Mutex<Model>, out: &Receiver<String>, events: &Sender<i32>, home: &dyn Fn() -> Option<TcpStream>)
    -> std::result::Result<Option<TcpStream>, Box<dyn std::error::Error>> {
    let wire = RefCell::new(dial(&at.0, &at.1)?);
    let mut found = None;
    let mut quiet = Instant::now();
    loop {
        if crate::link::off() { return Err("screen off".into()) }
        let came = wire.borrow_mut().peer.take();
        if came == Some(true) {
            let r = session(Relay(&wire), pair.clone(), model, out, events, &mut || { found = home(); found.is_some() });
            if found.is_some() { return Ok(found) }
            { let mut m = model.lock().unwrap(); if m.online { m.seen = m.clock.clone(); m.online = false; } }
            if wire.borrow().peer.is_none() { r?; return Ok(None) }
            continue;
        }
        if let Some(s) = home() { return Ok(Some(s)) }
        let mut w = wire.borrow_mut();
        w.tls.sock.set_nonblocking(true)?;
        let r = w.pump();
        w.tls.sock.set_nonblocking(false)?;
        match r {
            Err(e) if e.kind() != ErrorKind::WouldBlock => return Err(e.into()),
            Err(_) => std::thread::sleep(Duration::from_millis(100)),
            Ok(()) => {}
        }
        if quiet.elapsed() > Duration::from_secs(30) { quiet = Instant::now(); w.send(9, b"")? }     // notices a dead connection
        while out.try_recv().is_ok() {}
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn frames() {
        let mut r = vec![0x81, 4, b'p', b'e', b'e', b'r', 0x82, 126, 0, 200];
        assert_eq!(frame(&mut r).unwrap(), Some((1, b"peer".to_vec())));
        assert_eq!(frame(&mut r).unwrap(), None);
        r.extend([7; 200]);
        assert_eq!(frame(&mut r).unwrap(), Some((2, vec![7; 200])));
        assert!(r.is_empty() && frame(&mut vec![0x82, 127, 0]).is_err() && frame(&mut vec![0x82, 0x81, 0]).is_err() && frame(&mut vec![2, 1, 0]).is_err());
    }
    #[test]
    fn addresses() {
        let k = "a".repeat(64);
        assert!(good("pip-relay.someone.workers.dev", &k));
        assert!(!good("x.dev/\r\nHost: y", &k) && !good("x.dev", "short") && !good("", &k));
    }
}
