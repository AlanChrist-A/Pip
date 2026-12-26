//! The laptop's sound on its way to this phone's speaker or earphones: 48 kHz, stereo, 16 bit.
use std::collections::VecDeque;
use std::sync::{Condvar, Mutex};
use std::time::Duration;

const SECOND: usize = 192_000;
struct Q { b: VecDeque<u8>, on: bool, ready: bool }
static Q: Mutex<Q> = Mutex::new(Q { b: VecDeque::new(), on: false, ready: false });
static MORE: Condvar = Condvar::new();

pub fn unbase64(s: &str) -> Vec<u8> {
    let mut out = Vec::with_capacity(s.len() * 3 / 4);
    let (mut n, mut bits) = (0u32, 0);
    for c in s.bytes() {
        let v = match c { b'A'..=b'Z' => c - b'A', b'a'..=b'z' => c - b'a' + 26, b'0'..=b'9' => c - b'0' + 52, b'+' => 62, b'/' => 63, _ => break };
        n = n << 6 | v as u32; bits += 6;
        if bits >= 8 { bits -= 8; out.push((n >> bits) as u8) }
    }
    out
}

/// Adds sound. True when somebody has to start playing it.
pub fn push(line: &str) -> bool {
    let b = unbase64(line);
    if b.is_empty() || b.len() % 4 != 0 { return false }
    let mut q = Q.lock().unwrap();
    q.b.extend(b);
    // after a Wi-Fi hiccup it all comes at once: skip ahead, or the sound would stay late for good
    if q.b.len() > SECOND * 9 / 20 { let cut = (q.b.len() - SECOND * 3 / 20) / 4 * 4; q.b.drain(..cut); }
    MORE.notify_one();
    !std::mem::replace(&mut q.on, true)
}

pub fn playing() -> bool { Q.lock().unwrap().on }

/// Waits for sound and hands it over. 0 means it stopped, and the caller is done.
pub fn pull(out: &mut [u8]) -> usize {
    let mut q = Q.lock().unwrap();
    let want = if q.ready { out.len() } else { SECOND / 10 };       // a small head start, so the Wi-Fi's hiccups aren't heard
    let (mut g, t) = MORE.wait_timeout_while(q, Duration::from_secs(3), |q| q.b.len() < want).unwrap();
    q = { if t.timed_out() && g.b.len() < 4 { g.b.clear(); g.on = false; g.ready = false; return 0 } g };
    q.ready = q.b.len() >= want;
    let n = out.len().min(q.b.len()) / 4 * 4;
    for (o, b) in out.iter_mut().zip(q.b.drain(..n)) { *o = b }
    n
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn sound_arrives_in_order_and_never_piles_up() {
        let b: Vec<u8> = (0..=255).collect();
        for n in [0, 1, 2, 3, 256] { assert_eq!(unbase64(&crate::scan::base64(&b[..n])), &b[..n]) }
        assert!(!push("AAAA"));                     // not whole samples
        let piece = |v: u8| crate::scan::base64(&vec![v; 3840]);
        assert!(push(&piece(1)) && !push(&piece(1)));
        for _ in 0..100 { push(&piece(2)); }        // two seconds at once
        let mut o = [0u8; 3840];
        assert!(pull(&mut o) == 3840 && o == [2; 3840]);
        assert!(Q.lock().unwrap().b.len() < SECOND / 2);
        let mut last = 3840; while last > 0 { last = pull(&mut o) }
        assert!(push(&piece(3)));                   // it ended, so the next sound starts a new player
    }
}
