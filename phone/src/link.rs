//! The phone's side of the link. It listens, Pip dials in, and TLS runs with the phone as the client,
//! so the phone can check it is talking to the paired laptop before it says anything.
use rustls::client::danger::{HandshakeSignatureValid, ServerCertVerified, ServerCertVerifier};
use rustls::pki_types::{CertificateDer, ServerName, UnixTime};
use rustls::{ClientConfig, ClientConnection, DigitallySignedStruct, Error, SignatureScheme, StreamOwned};
use crate::{away, keep, sound};
use std::io::{ErrorKind, Read, Write};
use std::net::{TcpListener, TcpStream, UdpSocket};
use std::sync::mpsc::{Receiver, Sender};
use std::sync::{Arc, Mutex};
use std::time::{Duration, Instant};

const PORT: u16 = 47615;
const PAIR: &str = "/data/data/com.deskpip.phone/files/pair";
const MAX: usize = 128 * 1024;

#[derive(Clone, Default, PartialEq)]
pub struct Agent { pub state: String, pub mins: i32, pub name: String, pub id: String }
#[derive(Clone, Default, PartialEq)]
pub struct Todo { pub id: String, pub done: bool, pub due: i64, pub text: String, pub badge: String }

#[derive(Clone, Default)]
pub struct Model {
    pub away: bool, pub seen: String, pub relay: Option<(String, String)>, pub time: u64,
    pub paired: bool, pub online: bool,
    pub clock: String, pub day: String, pub hour: f32,
    pub cpu: i32, pub mem: i32, pub bat: i32, pub plugged: bool, pub locked: bool,
    pub focus: String, pub focus_on: bool, pub focus_active: bool,
    pub music: Option<(bool, String)>,
    pub brief_id: i32, pub brief: Vec<(char, String, String)>, pub read: Vec<String>, pub fresh: bool,
    pub now: i64, pub boot: String, pub did: Vec<String>, pub listed: bool, pub known: bool, pub flip: bool, pub wispr: bool, pub mic: bool,
    pub signals: crate::signal::Signals,
    pub reply: String, pub thinking: bool, pub turn: i32,     // Pip's answer, whether more is coming, and to which question
    pub clip: Option<(String, Option<String>)>, pub call: Option<(String, String)>, pub got: Vec<String>, pub waiting: usize,
    pub post: Option<([i32; 4], String)>, pub ring: bool,
    pub open: i32, pub todos: Vec<Todo>, pub agents: Vec<Agent>,
    pub jobs: Vec<(String, String, i32, String)>,           // name, what it does, tone, time or port
    pub sounds: Vec<(String, String, bool)>, pub earmic: bool, pub eartrouble: i32,     // number, app or tab, plays here
    pub earclick: (i32, String),                             // a tab that needs a click on the laptop first; counts up
    pub said: (i32, i32),                                    // the last voice message: its number, and 1 sent, 0 failed, 2 nothing heard
}

pub fn parse(block: &[String]) -> Model {
    let mut m = Model { paired: true, online: true, ..Default::default() };
    for l in block {
        let a: Vec<&str> = l.split('\t').collect();
        let n = |i: usize| a.get(i).and_then(|s| s.parse::<i32>().ok()).unwrap_or(0);
        let s = |i: usize| a.get(i).unwrap_or(&"").to_string();
        match a[0] {
            "clock" => { m.clock = s(1); m.day = s(2); m.hour = n(3) as f32 }
            "sys" => { m.cpu = n(1); m.mem = n(2); m.bat = n(3); m.plugged = n(4) == 1; m.locked = n(5) == 1 }
            "focus" => { m.focus = s(1); m.focus_on = n(2) == 1; m.focus_active = n(3) == 1 }
            "music" => m.music = Some((n(1) == 1, s(2))),
            "post" => m.post = Some(([n(1), n(2), n(3), n(4)], s(5))),
            "brief" => m.brief_id = n(1),
            "b" => m.brief.push((s(1).chars().next().unwrap_or('d'), s(2), s(3))),
            "read" => m.read = s(1).split(',').map(String::from).collect(),
            "now" => m.now = s(1).parse().unwrap_or(0),
            "boot" => m.boot = s(1),
            "did" => m.did.push(s(1)),
            "todos" => m.listed = true,
            "ring" => m.ring = true,
            "wispr" => m.wispr = true,
            "mic" => m.mic = true,
            "reply" => { m.reply = s(1); m.thinking = n(2) == 1; m.turn = n(3) }
            "clip" => m.clip = Some((s(1), (s(2) == "1").then(|| unescape(&s(3))))),
            "call" => m.call = Some((s(1), s(2))),
            "got" => m.got.push(s(1)),
            "away" => m.away = true,
            "relay" => m.relay = Some((s(1), s(2))),
            "time" => m.time = s(1).parse().unwrap_or(0),
            "open" => m.open = n(1),
            "todo" => m.todos.push(Todo { id: s(1), done: n(2) == 1, due: s(3).parse().unwrap_or(0), text: s(4), ..Default::default() }),
            "agent" => m.agents.push(Agent { state: s(1), mins: n(2), name: s(3), id: s(4) }),
            "job" => m.jobs.push((s(1), s(2), n(3), s(4))),
            "sound" => m.sounds.push((s(1), s(2), n(3) == 1)),
            "earmic" => m.earmic = true,
            "eartrouble" => m.eartrouble = n(1),
            "earclick" => m.earclick = (n(1), s(2)),
            "said" => m.said = (n(1), n(2)),
            "box" => { let b = &mut m.signals; b.state = s(1); b.door = n(2); b.run = n(3); b.title = s(4); b.secs = n(5); b.steps = n(6); b.files = n(7); b.copy = n(8) == 1; b.id = s(9) }
            "halt" => m.signals.halts.push(s(1)),
            "word" => m.signals.word = unescape(&s(1)),
            "ask" => m.signals.ask = Some(crate::signal::Ask { n: n(1), choice: s(2) == "q", title: s(3), detail: unescape(&s(4)), picks: vec![] }),
            "pick" => if let Some(a) = &mut m.signals.ask { a.picks.push((s(1), s(2))) },
            "line" => m.signals.lines.push(crate::signal::Line { id: s(1), title: s(2), project: s(3), mins: n(4), open: n(5) == 1 }),
            "yard" => m.signals.yards.push((s(1), s(2))),
            "last" => m.signals.last = (s(1), unescape(&s(2))),
            _ => {}
        }
    }
    m
}

/// Text that may hold line breaks, on one line.
pub fn escape(s: &str) -> String { s.replace('\\', "\\\\").replace('\r', "").replace('\n', "\\n").replace('\t', "\\t") }
fn unescape(s: &str) -> String {
    let (mut out, mut it) = (String::new(), s.chars());
    while let Some(c) = it.next() { out.push(if c != '\\' { c } else { match it.next() { Some('n') => '\n', Some('t') => '\t', Some(c) => c, None => '\\' } }) }
    out
}

/// What just changed that is worth a buzz: 1 ring, 2 Claude needs you, 3 Claude finished. (4 only says the link came or went.)
pub fn news(old: &Model, new: &Model) -> Option<i32> {
    if new.ring { return Some(1) }
    if let Some(e) = crate::signal::news(&old.signals, &new.signals) { return Some(e) }
    if !old.online { return None }          // reconnecting is not news
    let turned = |s: &str| new.agents.iter().any(|a| a.state == s && a.mins < 2 && (a.id.is_empty() || !new.signals.id.starts_with(&a.id))     // the signal box tells that one
         && old.agents.iter().any(|b| b.id == a.id && b.name == a.name && b.state == "work"));
    if new.call.is_some() && new.call != old.call { return Some(2) }
    if turned("wait") { Some(2) } else if turned("done") || (new.brief_id > old.brief_id && !new.brief.is_empty()) { Some(3) } else { None }
}

fn unhex(s: &str) -> Option<Vec<u8>> {
    if !s.is_ascii() || s.len() % 2 != 0 { return None }
    (0..s.len()).step_by(2).map(|i| u8::from_str_radix(&s[i..i + 2], 16).ok()).collect()
}

fn pairing() -> Option<(String, Vec<u8>)> {
    let t = std::fs::read_to_string(PAIR).ok()?;
    let mut l = t.lines();
    let token = l.next()?.to_string();
    let cert = unhex(l.next()?)?;
    (token.len() == 64 && !cert.is_empty()).then_some((token, cert))
}

/// The byte road under the encryption: the home Wi-Fi, or the relay.
pub trait Road: Read + Write { fn block(&self, yes: bool) -> std::io::Result<()>; }
impl Road for TcpStream { fn block(&self, yes: bool) -> std::io::Result<()> { self.set_nonblocking(!yes) } }

/// Accepts exactly one certificate: the one handed over during USB pairing.
#[derive(Debug)]
struct Pinned(Vec<u8>, Arc<rustls::crypto::CryptoProvider>);
impl ServerCertVerifier for Pinned {
    fn verify_server_cert(&self, c: &CertificateDer, _: &[CertificateDer], _: &ServerName, _: &[u8], _: UnixTime) -> Result<ServerCertVerified, Error> {
        if c.as_ref() == &self.0[..] { Ok(ServerCertVerified::assertion()) } else { Err(Error::General("not the paired laptop".into())) }
    }
    fn verify_tls12_signature(&self, m: &[u8], c: &CertificateDer, d: &DigitallySignedStruct) -> Result<HandshakeSignatureValid, Error> {
        rustls::crypto::verify_tls12_signature(m, c, d, &self.1.signature_verification_algorithms)
    }
    fn verify_tls13_signature(&self, m: &[u8], c: &CertificateDer, d: &DigitallySignedStruct) -> Result<HandshakeSignatureValid, Error> {
        rustls::crypto::verify_tls13_signature(m, c, d, &self.1.signature_verification_algorithms)
    }
    fn supported_verify_schemes(&self) -> Vec<SignatureScheme> { self.1.signature_verification_algorithms.supported_schemes() }
}

#[link(name = "log")]
extern "C" { fn __android_log_write(level: i32, tag: *const std::ffi::c_char, text: *const std::ffi::c_char) -> i32; }
pub fn log(s: &str) { if let Ok(t) = std::ffi::CString::new(s) { unsafe { __android_log_write(5, c"PipLink".as_ptr(), t.as_ptr()); } } }

/// With the screen off nothing here may run: sockets close and every thread waits until the screen is back.
static OFF: (Mutex<bool>, std::sync::Condvar) = (Mutex::new(false), std::sync::Condvar::new());
pub fn power(on: bool) { *OFF.0.lock().unwrap() = !on; OFF.1.notify_all() }
pub fn off() -> bool { *OFF.0.lock().unwrap() }
fn rest() { drop(OFF.1.wait_while(OFF.0.lock().unwrap(), |off| *off)) }

pub fn start(model: Arc<Mutex<Model>>, out: Receiver<String>, events: Sender<i32>) {
    std::thread::spawn(|| loop {
        rest();
        if let Ok(u) = UdpSocket::bind(("0.0.0.0", PORT)) {
            let mut b = [0u8; 16];
            let _ = u.set_read_timeout(Some(Duration::from_secs(1)));
            while !off() {
                match u.recv_from(&mut b) {
                    Ok((n, from)) => if &b[..n] == b"PIP?" { let _ = u.send_to(b"PIP!", from); },
                    Err(e) if matches!(e.kind(), ErrorKind::WouldBlock | ErrorKind::TimedOut) => {}
                    Err(_) => break,
                }
            }
        }
        if !off() { std::thread::sleep(Duration::from_secs(2)) }
    });
    let (m, e) = (model.clone(), events.clone());
    std::thread::spawn(move || loop {
        rest();
        std::thread::sleep(Duration::from_millis(500));
        if keep::finished() && !m.lock().unwrap().online { let _ = e.send(3); }       // with the laptop there, Pip says it
    });
    std::thread::spawn(move || loop {
        rest();
        if let Ok(l) = TcpListener::bind(("0.0.0.0", PORT)) {
            let _ = l.set_nonblocking(true);
            let home = || match l.accept() { Ok((s, _)) => Some(s), _ => None };
            let (mut alone, mut wait, mut next) = (Instant::now(), 10, None);
            while !off() {
                let pair = pairing();
                model.lock().unwrap().paired = pair.is_some();
                if let Some(s) = next.take().or_else(home) {
                    if let Some(p) = pair {
                        if let Err(e) = by_wifi(s, p, &model, &out, &events) { log(&e.to_string()) }
                        if lost(&model) { (alone, wait) = (Instant::now(), 10); let _ = events.send(4); }
                    }
                } else if let (Some(p), Some(r), true) = (pair, away::address(), alone.elapsed().as_secs() >= wait) {
                    match away::visit(&r, p, &model, &out, &events, &home) { Ok(s) => next = s, Err(e) => log(&format!("relay: {e}")) }
                    wait = if lost(&model) { let _ = events.send(4); 5 } else { (wait * 2).min(120) };
                    alone = Instant::now();
                }
                while out.try_recv().is_ok() {}         // nothing typed offline is replayed later
                std::thread::sleep(Duration::from_millis(250));
            }
        }
        if !off() { std::thread::sleep(Duration::from_secs(2)) }
    });
}

/// Marks the laptop gone, remembering when it was last there. False if it never answered.
fn lost(model: &Mutex<Model>) -> bool {
    let mut m = model.lock().unwrap();
    let was = m.online;
    if was { m.seen = m.clock.clone(); }
    m.online = false;
    was
}

fn by_wifi(s: TcpStream, p: (String, Vec<u8>), model: &Mutex<Model>, out: &Receiver<String>, events: &Sender<i32>) -> Result<(), Box<dyn std::error::Error>> {
    s.set_nonblocking(false)?;
    s.set_nodelay(true)?;
    s.set_read_timeout(Some(Duration::from_secs(4)))?;
    s.set_write_timeout(Some(Duration::from_secs(4)))?;
    session(s, p, model, out, events, &mut || false)
}

/// One encrypted conversation. `leave` is asked now and then whether something better came up.
pub fn session<R: Road>(s: R, (token, cert): (String, Vec<u8>), model: &Mutex<Model>, out: &Receiver<String>, events: &Sender<i32>, leave: &mut dyn FnMut() -> bool) -> Result<(), Box<dyn std::error::Error>> {
    let p = Arc::new(rustls::crypto::ring::default_provider());
    let cfg = ClientConfig::builder_with_provider(p.clone()).with_protocol_versions(&[&rustls::version::TLS12])?
        .dangerous().with_custom_certificate_verifier(Arc::new(Pinned(cert, p))).with_no_client_auth();
    let mut c = ClientConnection::new(Arc::new(cfg), ServerName::try_from("deskpip")?)?;
    let mut s = s;
    let t0 = Instant::now();
    while c.is_handshaking() {
        if t0.elapsed() > Duration::from_secs(10) { return Err("handshake too slow".into()) }
        c.complete_io(&mut s)?;
    }
    let mut tls = StreamOwned::new(c, s);
    tls.write_all(format!("{token}\n").as_bytes())?;
    tls.flush()?;
    let _ = events.send(4);
    let (mut buf, mut block, mut chunk) = (Vec::new(), Vec::new(), [0u8; 16384]);
    keep::reconnect();
    let (mut scans, mut home) = (crate::scan::Scans::default(), false);
    let (mut heard, mut said) = (Instant::now(), Instant::now());
    loop {
        // Commands leave the moment they are made; only the once-a-second state waits, 10 ms at most.
        let mut batch = String::new();
        if let Ok(l) = out.recv_timeout(Duration::from_millis(10)) { batch.push_str(&l); batch.push('\n'); }
        while let Ok(l) = out.try_recv() { batch.push_str(&l); batch.push('\n'); }
        if home { batch.push_str(&scans.next()) }        // pictures only over the home Wi-Fi
        for l in keep::outgoing() { batch.push_str(&l); batch.push('\n'); }
        if batch.is_empty() && said.elapsed() > Duration::from_secs(3) { batch.push_str("ping\n") }
        if !batch.is_empty() { tls.write_all(batch.as_bytes())?; tls.flush()?; said = Instant::now(); }
        tls.sock.block(false)?;
        let got = tls.read(&mut chunk);
        tls.sock.block(true)?;
        match got {
            Ok(0) => return Ok(()),
            Ok(n) => {
                heard = Instant::now();
                buf.extend_from_slice(&chunk[..n]);
                while let Some(i) = buf.iter().position(|&b| b == b'\n') {
                    let line = String::from_utf8_lossy(&buf[..i]).into_owned();
                    buf.drain(..=i);
                    match line.as_str() {
                        "begin" => block.clear(),
                        l if l.starts_with("aud\t") => if sound::push(&l[4..]) { let _ = events.send(5); },
                        "end" => {
                            let new = parse(&block);
                            if let Some((host, key)) = &new.relay { away::remember(host, key, new.time); }
                            keep::absorb(&new);
                            home = !new.away;
                            for g in &new.got { scans.got(g) }
                            let mut m = model.lock().unwrap();
                            if let Some(e) = news(&m, &new) { let _ = events.send(e); }
                            let lent = m.earmic != new.earmic;
                            *m = new;
                            if lent { let _ = events.send(6); }
                        }
                        _ => block.push(line),
                    }
                }
                if buf.len() > MAX || block.len() > 400 { return Err("too much data".into()) }
            }
            Err(e) if matches!(e.kind(), ErrorKind::WouldBlock | ErrorKind::TimedOut) => {}
            Err(e) => return Err(e.into()),
        }
        if off() { return Err("screen off".into()) }
        if leave() { return Ok(()) }
        if heard.elapsed() > Duration::from_secs(12) { return Err("laptop went quiet".into()) }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    fn m(s: &[&str]) -> Model { parse(&s.iter().map(|s| s.to_string()).collect::<Vec<_>>()) }

    #[test]
    fn reads_state_and_survives_junk() {
        let a = m(&["clock\t14:20\tThu\t14", "sys\t3", "todo", "post\tx\t2", "", "agent\twork\t0\tA"]);
        assert_eq!((a.clock.as_str(), a.cpu, a.mem, a.todos.len(), a.agents.len()), ("14:20", 3, 0, 1, 1));
        assert_eq!(a.post.unwrap().0, [0, 2, 0, 0]);
    }
    #[test]
    fn text_survives_one_line() { for s in ["a\\n b\tc\\", "1\n2", ""] { assert!(!escape(s).contains(['\n', '\t'])); assert_eq!(unescape(&escape(s)), s) } }
    #[test]
    fn buzzes_once_for_real_changes() {
        let (work, wait, done) = (m(&["agent\twork\t0\tA"]), m(&["agent\twait\t0\tA"]), m(&["agent\tdone\t0\tA"]));
        assert_eq!((news(&work, &wait), news(&wait, &wait), news(&work, &done), news(&Model::default(), &done)), (Some(2), None, Some(3), None));
        assert_eq!(news(&done, &m(&["ring"])), Some(1));
        // two sessions in one folder: one at work, one just finished, is not news every second
        let two = m(&["agent\twork\t0\tA\t1", "agent\tdone\t0\tA\t2"]);
        assert_eq!((news(&two, &two), news(&two, &m(&["agent\tdone\t0\tA\t1", "agent\tdone\t0\tA\t2"]))), (None, Some(3)));
    }
    #[test]
    fn hex() { assert_eq!((unhex("00ff"), unhex("0"), unhex("zz"), unhex("é1")), (Some(vec![0, 255]), None, None, None)); }
}
