//! The signal box: Claude Code on the laptop as a railway. A chat is a line, a working Claude is a train, and a
//! permission request is a red signal that only a lever clears.
use crate::gfx::{mix, Gfx, H, W};
use crate::{AMBER, CREAM, GREEN, INK, RED};

#[derive(Clone, Default, PartialEq)]
pub struct Ask { pub n: i32, pub choice: bool, pub title: String, pub detail: String, pub picks: Vec<(String, String)> }
#[derive(Clone, Default, PartialEq)]
pub struct Line { pub id: String, pub title: String, pub project: String, pub mins: i32, pub open: bool }
#[derive(Clone, Default)]
pub struct Signals {
    pub state: String, pub door: i32, pub run: i32, pub title: String, pub secs: i32, pub steps: i32, pub files: i32, pub copy: bool, pub id: String,
    pub halts: Vec<String>, pub word: String, pub ask: Option<Ask>, pub lines: Vec<Line>, pub yards: Vec<(String, String)>, pub last: (String, String),
}

/// 8 Claude needs a yes, 9 it finished, 10 it failed. Compared with the last state heard, so news from a gap in the connection still counts.
pub fn news(old: &Signals, new: &Signals) -> Option<i32> {
    if old.state.is_empty() || new.state == old.state && new.run == old.run && new.ask.as_ref().map(|a| a.n) == old.ask.as_ref().map(|a| a.n) { return None }
    match new.state.as_str() { "held" => Some(8), "done" => Some(9), "failed" => Some(10), _ => None }
}

#[derive(Clone, Copy, PartialEq)]
pub enum View { Board, Pin, Line, Work, Held, Pick, Ticket }

/// What the user has in hand here.
#[derive(Default)]
pub struct Desk {
    pub line: Option<(String, String, String, bool)>,      // the chosen chat: id (or + and a folder), title, project, open on the laptop
    pub page: usize, pub pages: usize,
    pub grab: Option<(i32, f32, i32)>, pub pull: f32,       // finger, where it began, which request
    pub pin: String, pub tried: Option<std::time::Instant>,
    laid: (String, u32, Vec<String>),
    speed: f32, way: f32,
}

pub fn view(s: &Signals, d: &Desk) -> View {
    if s.state.is_empty() || s.door > 1 { return View::Board }
    if s.door == 1 { return View::Pin }
    match s.state.as_str() {
        "work" => View::Work,
        "held" => if s.ask.as_ref().is_some_and(|a| a.choice) { View::Pick } else { View::Held },
        "done" | "failed" | "stopped" => View::Ticket,
        _ => if d.line.is_some() { View::Line } else { View::Board },
    }
}

pub const PULL: f32 = 104.0;
pub const LEVER: (f32, f32, f32, f32) = (672.0, 88.0, 151.0, 380.0);
pub const CORD: (f32, f32, f32, f32) = (706.0, 88.0, 117.0, 330.0);
const L: f32 = 31.0;
pub const PICKS: (f32, f32) = (190.0, 68.0);
pub const PAD: (f32, f32, f32, f32) = (262.0, 176.0, 110.0, 73.0);     // first key's corner, and the step to the next
pub const KEYS: [&str; 12] = ["1", "2", "3", "4", "5", "6", "7", "8", "9", "Clear", "0", "OK"];

/// Breaks text to a width in pixels, keeping its own line breaks. A long word (a path, a command) is cut rather than lost.
pub fn lay(g: &mut Gfx, s: &str, size: u16, room: f32) -> Vec<String> {
    let mut out = vec![];
    for para in s.split('\n') {
        let (mut row, mut w) = (String::new(), 0.0);
        for word in para.split_inclusive(' ') {
            let ww = g.width(word.trim_end(), size);
            if w > 0.0 && w + ww > room { out.push(std::mem::take(&mut row)); w = 0.0 }
            for c in word.chars() {
                let cw = g.width(c.encode_utf8(&mut [0; 4]), size);
                if w + cw > room && c != ' ' { out.push(std::mem::take(&mut row)); w = 0.0 }
                row.push(c); w += cw;
            }
        }
        out.push(row);
    }
    while out.last().is_some_and(|r| r.trim().is_empty()) { out.pop(); }
    out
}

impl Desk {
    /// A page of text, laid out once.
    fn page(&mut self, g: &mut Gfx, s: &str, (x, y, w, h): (f32, f32, f32, f32), c: u32) {
        g.rect(x, y, w, h, INK);
        let key = w as u32;
        if self.laid.1 != key || self.laid.0 != s { self.laid = (s.into(), key, lay(g, s, 26, w - 40.0)) }
        let rows = (((h - 20.0) / 32.0) as usize).max(2);
        self.pages = self.laid.2.len().max(1).div_ceil(rows);
        self.page = self.page.min(self.pages - 1);
        for (i, r) in self.laid.2.iter().skip(self.page * rows).take(rows).enumerate() { g.text(x + 20.0, y + 36.0 + i as f32 * 32.0, 26, r, c); }
    }

    pub fn draw(&mut self, g: &mut Gfx, s: &Signals, t: f32, dt: f32, deep: u32) {
        let v = view(s, self);
        if self.grab.is_none() { self.pull *= (-dt * 14.0).exp() }
        let head = |g: &mut Gfx, a: &str| { g.text(106.0, 58.0, 38, a, deep); };
        let right = |g: &mut Gfx, a: &str| { let w = g.width(a, 26); g.text(W - L - w, 56.0, 26, a, deep); };
        let mins = |n: i32| if n < 60 { format!("{n} s") } else { format!("{} min", n / 60) };
        let pages = |d: &Desk| if d.pages > 1 { format!("Swipe for more   {}/{}", d.page + 1, d.pages) } else { String::new() };
        match v {
            View::Board => {}
            View::Pin => {
                head(g, "Your PIN");
                g.rect(L, 88.0, W - 2.0 * L, 380.0, INK);
                for i in 0..self.pin.len().max(4) { let on = i < self.pin.len(); g.rect(W / 2.0 - self.pin.len().max(4) as f32 * 15.0 + i as f32 * 30.0, 122.0, 18.0, 18.0, if on { AMBER } else { 0x45434F }) }
                for (i, k) in KEYS.iter().enumerate() {
                    let (x, y) = (PAD.0 + (i % 3) as f32 * PAD.2, PAD.1 + (i / 3) as f32 * PAD.3);
                    let ok = i == 11;
                    g.rect(x, y, PAD.2 - 8.0, PAD.3 - 8.0, if ok { GREEN } else { 0x2F2E38 });
                    let z = if k.len() > 2 { 28 } else { 38 };
                    let w = g.width(k, z); g.text(x + (PAD.2 - 8.0 - w) / 2.0, y + 45.0, z, k, if ok { INK } else { CREAM });
                }
                if self.tried.is_some_and(|q| q.elapsed().as_secs() > 4) { right(g, "That PIN is wrong") }
            }
            View::Work => {
                head(g, "Claude is working"); right(g, &mins(s.secs));
                self.work(g, s, t, dt);
            }
            View::Held => {
                let Some(a) = &s.ask else { return };
                head(g, &a.title);
                self.page(g, &a.detail, (L, 88.0, 626.0, 380.0), CREAM);
                let p = pages(self);
                if !p.is_empty() { let w = g.width(&p, 24); g.rect(L + 626.0 - w - 32.0, 432.0, w + 32.0, 36.0, 0x35333F); g.text(L + 610.0 - w, 458.0, 24, &p, AMBER); }
                lever(g, self.pull);
                semaphore(g, 760.0, 82.0, (self.pull / PULL).clamp(0.0, 1.0), 1.0);
            }
            View::Pick => {
                let Some(a) = &s.ask else { return };
                head(g, "Claude asks you");
                g.rect(L, 88.0, W - 2.0 * L, 380.0, INK);
                for (i, r) in lay(g, &a.title, 30, W - 2.0 * L - 40.0).iter().take(2).enumerate() { g.text(L + 20.0, 126.0 + i as f32 * 36.0, 30, r, CREAM); }
                for (i, (name, more)) in a.picks.iter().take(4).enumerate() {
                    let y = PICKS.0 + i as f32 * PICKS.1;
                    g.rect(L + 12.0, y, W - 2.0 * L - 24.0, PICKS.1 - 8.0, 0x35333F); g.rect(L + 12.0, y, 8.0, PICKS.1 - 8.0, AMBER);
                    for (z, at, s, c) in [(28, 26.0, name, CREAM), (22, 50.0, more, 0xA9A3A0)] { if let Some(r) = lay(g, s, z, W - 2.0 * L - 70.0).first() { g.text(L + 34.0, y + at, z, r, c); } }
                }
            }
            View::Ticket => {
                let (word, c) = match s.state.as_str() { "done" => ("Finished", 0x2E7D4F), "stopped" => ("Stopped", 0x8A5A00), _ => ("Failed", 0xB3261E) };
                let many = |n: i32, one: &str| if n == 1 { format!("1 {one}") } else { format!("{n} {one}s") };
                ticket(g, &s.title, &format!("{}, {}, {} changed", mins(s.secs), many(s.steps, "step"), many(s.files, "file")), Some((word, c)));
                let words = if s.word.is_empty() { "Claude said nothing more." } else { &s.word };
                self.page(g, words, (L, 196.0, W - 2.0 * L, 272.0), CREAM);
                let p = pages(self); if !p.is_empty() { let w = g.width(&p, 24); g.text(W - L - 16.0 - w, 458.0, 24, &p, AMBER); }
            }
            View::Line => {
                let Some((id, title, project, open)) = self.line.clone() else { return };
                let fresh = id.starts_with('+');
                ticket(g, if fresh { "New chat" } else { &title }, &if open { format!("{project}. Open on the laptop, so your words go to a copy.") } else { project }, None);
                let words = if fresh { "Say or type what Claude should do in this folder. It asks you here before it changes a file or runs a command." } else if s.last.0 == id { &s.last.1 } else { "Fetching Claude's last words." };
                self.page(g, words, (L, 196.0, W - 2.0 * L, 272.0), if s.last.0 == id { CREAM } else { 0xA9A3A0 });
                let p = pages(self); if !p.is_empty() { let w = g.width(&p, 24); g.text(W - L - 16.0 - w, 458.0, 24, &p, AMBER); }
            }
        }
    }

    fn work(&mut self, g: &mut Gfx, s: &Signals, t: f32, dt: f32) {
        self.speed += (1.0 - self.speed) * (dt * 1.5).min(1.0);
        self.way += dt * 130.0 * self.speed;
        let (x0, w, ground) = (L, W - 2.0 * L, 338.0);
        g.rect(x0, 88.0, w, 380.0, 0x1D2440);
        // hills far away, poles close by, sleepers under the wheels: three speeds make the distance
        let clip = |x: f32, ww: f32| { let a = x.max(x0); (a, (x + ww).min(x0 + w) - a) };
        for i in 0..14 { let (a, b) = clip(x0 + (i as f32 * 70.0 - self.way * 0.12).rem_euclid(980.0) - 90.0, 74.0); let h = 26.0 + (i * 37 % 40) as f32; if b > 0.0 { g.rect(a, ground - h, b, h, 0x27305A) } }
        for i in 0..5 { let x = x0 + (i as f32 * 200.0 - self.way * 0.7).rem_euclid(1000.0) - 100.0; let (a, b) = clip(x, 5.0); if b > 0.0 { g.rect(a, ground - 74.0, b, 74.0, 0x3B3556) } let (a, b) = clip(x - 14.0, 33.0); if b > 0.0 { g.rect(a, ground - 66.0, b, 4.0, 0x3B3556) } }
        g.rect(x0, ground, w, 468.0 - ground, 0x15182B);
        for i in 0..32 { let (a, b) = clip(x0 + (i as f32 * 28.0 - self.way).rem_euclid(896.0) - 40.0, 16.0); if b > 0.0 { g.rect(a, ground + 5.0, b, 6.0, 0x5E3719) } }
        g.rect(x0, ground, w, 4.0, 0xA9A3A0);
        train(g, 300.0, ground, t, true, 1.0);
        let n = s.halts.len();
        for (i, h) in s.halts.iter().rev().take(3).enumerate() {
            let (z, c, y) = [(32, CREAM, 200.0), (24, 0x9A97B0, 160.0), (24, 0x66647E, 128.0)][i];
            if let Some(r) = lay(g, h, z, 640.0).first() { g.text(x0 + 20.0, y, z, r, c); }
        }
        if n == 0 { g.text(x0 + 20.0, 200.0, 32, "Getting up steam", CREAM); }
        if !s.word.is_empty() {
            let rows = lay(g, s.word.lines().rev().find(|l| !l.trim().is_empty()).unwrap_or(""), 26, w - 40.0);
            for (i, r) in rows.iter().take(3).enumerate() { g.text(x0 + 20.0, ground + 48.0 + i as f32 * 32.0, 26, r, CREAM); }
        }
        // the cord
        let p = self.pull.clamp(0.0, 150.0);
        g.rect(762.0, 88.0, 5.0, 66.0 + p, 0xCDBB94);
        let hot = p >= PULL;
        g.rect(724.0, 154.0 + p, 80.0, 26.0, if hot { AMBER } else { RED }); g.rect(732.0, 160.0 + p, 64.0, 5.0, 0xFFFFFF);
        let s = if hot { "Let go" } else { "Pull to stop" };
        let tw = g.width(s, 24); g.text(764.0 - tw / 2.0, 208.0 + p, 24, s, CREAM);
    }
}

/// A card ticket with bitten edges.
fn ticket(g: &mut Gfx, title: &str, small: &str, stamp: Option<(&str, u32)>) {
    let (x, y, w, h) = (L, 88.0, W - 2.0 * L, 100.0);
    g.rect(x, y, w, h, CREAM);
    for i in 0..6 { let yy = y + 8.0 + i as f32 * 16.0; g.rect(x, yy, 6.0, 8.0, INK); g.rect(x + w - 6.0, yy, 6.0, 8.0, INK) }
    let room = if stamp.is_some() { w - 230.0 } else { w - 50.0 };
    for (z, at, s, c) in [(32, 42.0, title, INK), (24, 78.0, small, 0x5B5560)] { if let Some(r) = lay(g, s, z, room).first() { g.text(x + 24.0, y + at, z, r, c); } }
    if let Some((s, c)) = stamp {
        g.rect(x + w - 196.0, y + 22.0, 172.0, 56.0, c); g.rect(x + w - 192.0, y + 26.0, 164.0, 48.0, CREAM);
        let tw = g.width(s, 34); g.text(x + w - 110.0 - tw / 2.0, y + 62.0, 34, s, c);
    }
}

fn lever(g: &mut Gfx, pull: f32) {
    let (x, y, w, h) = LEVER;
    let p = pull.clamp(-118.0, 118.0);
    g.rect(x, y, w, h, INK);
    for (s, at, c, on) in [("Refuse", y + 36.0, RED, p <= -PULL), ("Allow", y + h - 16.0, GREEN, p >= PULL)] {
        if on { g.rect(x + 6.0, at - 30.0, w - 12.0, 42.0, c) }
        let tw = g.width(s, 32); g.text(x + (w - tw) / 2.0, at, 32, s, if on { INK } else { c });
    }
    let (cx, mid) = (x + w / 2.0, y + h / 2.0);
    g.rect(cx - 9.0, mid - 122.0, 18.0, 244.0, 0x35333F);
    for i in -4..5 { g.rect(cx - 30.0, mid + i as f32 * 27.0, 12.0, 3.0, 0x45434F) }
    let c = if p <= -PULL { RED } else if p >= PULL { GREEN } else { AMBER };
    g.rect(cx - 6.0, mid.min(mid + p), 12.0, p.abs(), 0xA9A3A0);
    g.rect(cx - 52.0, mid + p - 23.0, 104.0, 46.0, mix(c, INK, 0.45)); g.rect(cx - 52.0, mid + p - 23.0, 104.0, 38.0, c);
    for i in 0..3 { g.recta(cx - 34.0, mid + p - 14.0 + i as f32 * 9.0, 68.0, 3.0, INK, 0.45) }
}

/// A railway signal: the arm level is stop, dropped is go. `x` is the post, `y` its foot.
pub fn semaphore(g: &mut Gfx, x: f32, y: f32, down: f32, k: f32) {
    g.rect(x - 3.0 * k, y - 70.0 * k, 6.0 * k, 70.0 * k, INK);
    let a = down * 0.8; let (c, s) = (a.cos(), a.sin());
    let at = |u: f32, v: f32| (x - (u * c - v * s) * k, y + (-60.0 + u * s + v * c) * k);
    let col = if down > 0.9 { GREEN } else { RED };
    g.poly([at(0.0, -7.0), at(52.0, -7.0), at(52.0, 7.0), at(0.0, 7.0)], col, 1.0);
    g.poly([at(38.0, -7.0), at(44.0, -7.0), at(44.0, 7.0), at(38.0, 7.0)], CREAM, 1.0);
    g.rect(x + 4.0 * k, y - 66.0 * k, 12.0 * k, 12.0 * k, col);
}

/// A small engine with Pip at the regulator. `x` is its middle, `y` the rail.
pub fn train(g: &mut Gfx, x: f32, y: f32, t: f32, on: bool, k: f32) {
    let bob = if on { (t * 14.0).sin().abs() * 1.5 } else { 0.0 };
    let mut r = |a: f32, b: f32, w: f32, h: f32, c: u32| g.rect(x + a * k, y + (b - bob) * k, w * k, h * k, c);
    r(-150.0, -42.0, 62.0, 30.0, 0x7D3F63); r(-154.0, -46.0, 70.0, 6.0, 0x94506F);         // the tender
    for i in 0..4 { r(-144.0 + i as f32 * 13.0, -54.0 - (i % 2) as f32 * 4.0, 12.0, 12.0, 0x24232C) }
    r(-88.0, -20.0, 12.0, 5.0, 0x55525E);
    r(-76.0, -22.0, 150.0, 10.0, 0x3B3944);
    r(-76.0, -74.0, 54.0, 54.0, 0xD8473C); r(-68.0, -66.0, 38.0, 24.0, 0xBFE3EE); r(-82.0, -82.0, 66.0, 9.0, 0xB93A31);
    r(-22.0, -52.0, 86.0, 32.0, 0xD8473C); r(-22.0, -52.0, 86.0, 7.0, 0xE9776C); r(64.0, -48.0, 7.0, 26.0, 0x3B3944);
    r(38.0, -76.0, 14.0, 26.0, 0x3B3944); r(34.0, -82.0, 22.0, 8.0, AMBER); r(4.0, -62.0, 16.0, 11.0, AMBER);
    r(68.0, -40.0, 9.0, 9.0, 0xFFF2A8); r(72.0, -14.0, 16.0, 8.0, 0x55525E);
    // Pip at the window
    r(-62.0, -62.0, 26.0, 20.0, 0xF08A3C); r(-57.0, -58.0, 18.0, 10.0, 0x222338); r(-54.0, -56.0, 4.0, 5.0, 0x6EF2FF); r(-46.0, -56.0, 4.0, 5.0, 0x6EF2FF);
    for (cx, rr) in [(-136.0, 9.0), (-102.0, 9.0), (-54.0, 14.0), (-20.0, 14.0), (20.0, 10.0), (48.0, 10.0)] {
        let (cx, cy) = (x + cx * k, y - rr * k);
        crate::house::disc(g, cx, cy, rr * k, INK);
        let a = if on { t * 9.0 } else { 0.7 };
        g.rect(cx + a.cos() * rr * k * 0.5 - 2.0 * k, cy + a.sin() * rr * k * 0.5 - 2.0 * k, 4.0 * k, 4.0 * k, CREAM);
    }
    if on { for i in 0..5 { let q = (t * 0.7 + i as f32 / 5.0).fract(); let s = (8.0 + q * 20.0) * k; g.recta(x + 45.0 * k - q * 120.0 * k - s / 2.0, y - 86.0 * k - q * 34.0 * k - s / 2.0, s, s, 0xE9E4DA, (1.0 - q) * 0.55) } }
}

/// The railway on the lawn under Pip's house.
pub fn lawn(g: &mut Gfx, s: &Signals, t: f32) {
    let y = H - 12.0;
    g.rect(0.0, y, W, 3.0, 0x55525E);
    for i in 0..36 { g.rect(i as f32 * 24.0 + 4.0, y + 3.0, 12.0, 4.0, 0x5E3719) }
    let (word, c) = match s.state.as_str() { "held" => ("Claude needs you", RED), "work" => ("Claude is working", CREAM), "done" => ("Claude finished", CREAM), "failed" => ("Claude failed", RED), _ => ("Claude", CREAM) };
    let w = g.width(word, 23);
    g.rect(W - w - 30.0, H - 38.0, w + 20.0, 28.0, INK); g.text(W - w - 20.0, H - 17.0, 23, word, c);
    let at = W - w - 56.0;
    let held = s.state == "held";
    if held && (t * 3.0).fract() < 0.5 { g.recta(at - 30.0, H - 46.0, 60.0, 40.0, RED, 0.35) }
    match s.state.as_str() { "work" => train(g, (t * 70.0) % (W + 260.0) - 110.0, y, t, true, 0.42), "held" => train(g, at - 80.0, y, t, false, 0.42), _ => {} }
    semaphore(g, at, y, if held || s.state == "failed" { 0.0 } else { 1.0 }, 0.42);
}

#[cfg(test)]
mod tests {
    use super::*;
    fn s(state: &str, run: i32, ask: i32) -> Signals { Signals { state: state.into(), run, ask: (ask > 0).then(|| Ask { n: ask, ..Default::default() }), ..Default::default() } }
    #[test]
    fn bells() {
        assert_eq!((news(&s("work", 1, 0), &s("held", 1, 1)), news(&s("held", 1, 1), &s("held", 1, 1)), news(&s("held", 1, 1), &s("held", 1, 2))), (Some(8), None, Some(8)));
        assert_eq!((news(&s("work", 1, 0), &s("done", 1, 0)), news(&s("done", 1, 0), &s("done", 2, 0)), news(&Signals::default(), &s("done", 1, 0)), news(&s("work", 1, 0), &s("stopped", 1, 0))), (Some(9), Some(9), None, None));
    }
    #[test]
    fn a_locked_door_shows_nothing() {
        let d = Desk { line: Some(Default::default()), ..Default::default() };
        for (door, v) in [(1, View::Pin), (2, View::Board), (3, View::Board), (0, View::Held)] { assert!(view(&Signals { door, ..s("held", 1, 1) }, &d) == v) }
        assert!(view(&s("idle", 0, 0), &d) == View::Line && view(&s("idle", 0, 0), &Desk::default()) == View::Board && view(&Signals::default(), &d) == View::Board);
    }
}
