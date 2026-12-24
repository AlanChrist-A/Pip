//! Pictures from the camera on their way to the laptop. Each stays on the phone until the laptop says it has it.
use std::time::{Duration, Instant};

const DIR: &str = "/data/data/com.deskpip.phone/files";
const PIECE: usize = 4500;      // 6000 characters a line; the laptop accepts 8192

#[derive(Default)]
pub struct Scans { looked: Option<Instant>, now: Option<(String, String, Vec<u8>, usize, Instant)> }

pub fn base64(b: &[u8]) -> String {
    const T: &[u8; 64] = b"ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
    let mut s = String::with_capacity(b.len() * 4 / 3 + 4);
    for c in b.chunks(3) {
        let n = (c[0] as u32) << 16 | (*c.get(1).unwrap_or(&0) as u32) << 8 | *c.get(2).unwrap_or(&0) as u32;
        for i in 0..4 { s.push(if i <= c.len() { T[(n >> (18 - 6 * i) & 63) as usize] as char } else { '=' }) }
    }
    s
}

impl Scans {
    /// The next few lines to send. Small helpings, so the mouse never waits behind a picture.
    pub fn next(&mut self) -> String {
        let mut out = String::new();
        match &mut self.now {
            None => {
                if self.looked.is_some_and(|t| t.elapsed() < Duration::from_secs(1)) { return out }
                self.looked = Some(Instant::now());
                let Some(file) = std::fs::read_dir(DIR).ok().and_then(|d| d.flatten().filter_map(|e| e.file_name().into_string().ok()).filter(|n| n.starts_with("scan-") && n.ends_with(".jpg")).min()) else { return out };
                let Ok(data) = std::fs::read(format!("{DIR}/{file}")) else { return out };
                out = format!("scan\t{}\n", data.len());
                let id = file[5..file.len() - 4].replace('-', "\t");
                self.now = Some((file, id, data, 0, Instant::now()));
            }
            Some((_, id, data, at, since)) => {
                if *at < data.len() {
                    for _ in 0..6 {
                        let end = (*at + PIECE).min(data.len());
                        if *at < end { out += &format!("part\t{}\n", base64(&data[*at..end])) }
                        *at = end;
                    }
                    if *at == data.len() { out += &format!("scanned\t{id}\n"); *since = Instant::now() }
                } else if since.elapsed() > Duration::from_secs(20) { self.now = None }       // no answer: start over
            }
        }
        out
    }
    pub fn got(&mut self, name: &str) {
        if let Some((file, id, ..)) = &self.now { if id.split('\t').next() == Some(name) { let _ = std::fs::remove_file(format!("{DIR}/{file}")); self.now = None; self.looked = None } }
    }
}

#[cfg(test)]
#[test]
fn encodes() { assert_eq!(["", "f", "fo", "foo", "foob"].map(|s| base64(s.as_bytes())), ["", "Zg==", "Zm8=", "Zm9v", "Zm9vYg=="]); }
