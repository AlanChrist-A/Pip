//! The house: rooms, their props, and Pip acting out what the laptop reports.
use crate::gfx::{mix, Gfx, H, W};
use crate::link::Model;
use crate::{AMBER, CREAM, GREEN, INK, RED};

#[derive(Clone, Copy, PartialEq)]
pub enum Room { Workshop, Study, Post, Garage, Den, Desk, Roof, Signals }
pub struct Place { pub kind: Room, pub name: &'static str, pub at: (f32, f32, f32, f32), pub wall: u32 }

const UP: f32 = 120.0;
const LOW: f32 = 286.0;
const RH: f32 = 154.0;          // room height, sign included
const SIGN: f32 = 32.0;
const SHAFT: f32 = 283.0;
const X: [f32; 3] = [20.0, 312.0, 580.0];
const WID: [f32; 3] = [242.0, 258.0, 254.0];

pub const ROOMS: [Place; 8] = [
    Place { kind: Room::Workshop, name: "Workshop", at: (X[0], UP, WID[0], RH), wall: 0xE9A23B },
    Place { kind: Room::Study, name: "Study", at: (X[1], UP, WID[1], RH), wall: 0x5FB8A5 },
    Place { kind: Room::Post, name: "Inbox", at: (X[2], UP, WID[2], RH), wall: 0xE8836B },
    Place { kind: Room::Garage, name: "Garage", at: (X[0], LOW, WID[0], RH), wall: 0x8FA9C9 },
    Place { kind: Room::Den, name: "Den", at: (X[1], LOW, WID[1], RH), wall: 0xB58BC4 },
    Place { kind: Room::Desk, name: "Trackpad", at: (X[2], LOW, WID[2], RH), wall: 0x9DBE6A },
    Place { kind: Room::Roof, name: "Roof", at: (0.0, 0.0, W, UP - 2.0), wall: 0x86B9DB },
    Place { kind: Room::Signals, name: "Signal box", at: (0.0, H - 40.0, W, 40.0), wall: 0x8CC274 },
];

pub fn agent_word(s: &str) -> (&'static str, u32) {
    match s { "work" => ("BUILDING", AMBER), "wait" => ("NEEDS YOU", RED), "done" => ("FINISHED", GREEN), _ => ("QUIET", 0xA9A3A0) }
}

/// The state that should win the room: someone waiting beats someone working.
fn crew(m: &Model) -> &str {
    for s in ["wait", "work", "quiet", "done"] { if m.agents.iter().any(|a| a.state == s) { return s } }
    ""
}

// ------------------------------------------------------------------ Pip
#[derive(Clone, Copy, PartialEq)]
enum Act { Hammer, Sign, Read, Nap, Idle, Cheer, Search }
pub struct Pip { x: f32, y: f32, walk: f32, face: f32, act: Act }

const FLOOR: [f32; 2] = [UP + RH - SIGN, LOW + RH - SIGN];

impl Pip {
    pub fn new() -> Pip { Pip { x: X[1] + 150.0, y: FLOOR[0], walk: 0.0, face: 1.0, act: Act::Search } }

    /// Just above the antenna.
    pub fn top(&self) -> (f32, f32) { (self.x, self.y - 72.0) }

    fn plan(m: &Model) -> (f32, usize, Act) {
        if !m.online && !m.known { return (X[1] + 190.0, 0, Act::Search) }
        match if m.online { crew(m) } else { "" } {
            "wait" => return (X[0] + 60.0, 0, Act::Sign),
            "work" => return (X[0] + 88.0, 0, Act::Hammer),
            _ => {}
        }
        if m.focus_on { return (X[1] + 66.0, 1, Act::Read) }
        if m.hour < 6.0 || m.hour >= 23.0 { return (X[1] + 66.0, 1, Act::Nap) }
        if m.agents.first().is_some_and(|a| a.state == "done" && a.mins < 5) { return (X[0] + 60.0, 0, Act::Cheer) }
        (X[1] + 190.0, 0, Act::Idle)
    }

    pub fn step(&mut self, m: &Model, dt: f32) {
        let (tx, floor, act) = Pip::plan(m);
        self.act = act;
        let ty = FLOOR[floor];
        let v = 95.0 * dt;
        let go = |a: f32, b: f32| if (b - a).abs() <= v { b } else { a + v * (b - a).signum() };
        self.walk = 0.0;
        let lift = SHAFT + 6.0;
        if self.y != ty {
            if self.x != lift { self.face = (lift - self.x).signum(); self.x = go(self.x, lift); self.walk = 1.0 } else { self.y = go(self.y, ty) }
        } else if self.x != tx { self.face = (tx - self.x).signum(); self.x = go(self.x, tx); self.walk = 1.0 }
        else { self.face = if act == Act::Hammer { 1.0 } else { self.face } }
    }
}

const BODY: [&str; 11] = ["....DDDDDDDD....", "..DDOOOOOOOODD..", ".DOLLOOOOOOOOOD.", ".DOLOOOOOOOOOOD.", ".DOOVVVVVVVVOOD.", ".DOOVVVVVVVVOOD.",
    ".DOOVVVVVVVVOOD.", ".DOOOOOOOOOOOOD.", ".DOOOOCCCCOOOOD.", "..DOOOOOOOOOOD..", "...DDDDDDDDDD..."];

/// The same 16x17 sprite DeskPip draws in the taskbar. `arms`: 0 down, 1 up. `eyes`: 0 open, 1 blink, 2 closed, 3 happy, 4 wide.
#[allow(clippy::too_many_arguments)]
fn sprite(g: &mut Gfx, cx: f32, ground: f32, s: f32, face: f32, eyes: u8, look: f32, arms: (u8, u8), lift: (bool, bool), bulb: u32) {
    let mut px = |x: f32, y: f32, w: f32, h: f32, c: u32| {
        let l = if face < 0.0 { 8.0 - x - w } else { x - 8.0 };
        g.rect(cx + l * s, ground + (y - 17.0) * s, w * s, h * s, c)
    };
    for (r, row) in BODY.iter().enumerate() {
        let b = row.as_bytes();
        let mut i = 0;
        while i < 16 {
            let mut j = i;
            while j < 16 && b[j] == b[i] { j += 1 }
            let c = match b[i] { b'D' => 0xA84A1C, b'O' => 0xF08A3C, b'L' => 0xFFB878, b'V' => 0x222338, b'C' => 0xFFD3A6, _ => 0 };
            if c != 0 { px(i as f32, r as f32 + 4.0, (j - i) as f32, 1.0, c) }
            i = j;
        }
    }
    px(3.0, 11.0, 1.0, 1.0, 0xFF8686); px(12.0, 11.0, 1.0, 1.0, 0xFF8686);
    const E: u32 = 0x6EF2FF;
    for x in [5.0 + look, 9.0 + look] {
        match eyes {
            1 => px(x, 9.0, 2.0, 1.0, E),
            2 => px(x, 9.0, 2.0, 1.0, 0x3A9FB0),
            3 => { px(x - 0.5, 9.0, 1.0, 1.0, E); px(x + 0.5, 8.0, 1.0, 1.0, E); px(x + 1.5, 9.0, 1.0, 1.0, E) }
            _ => { px(x, 8.0, 2.0, if eyes == 4 { 3.0 } else { 2.0 }, E); px(x, 8.0, 1.0, 1.0, 0xFFFFFF) }
        }
    }
    px(4.0, 15.0, 2.0, if lift.0 { 1.0 } else { 2.0 }, 0x7A3312);
    px(10.0, 15.0, 2.0, if lift.1 { 1.0 } else { 2.0 }, 0x7A3312);
    for (x, up) in [(0.0, arms.0), (15.0, arms.1)] {
        if up == 1 { px(x, 6.0, 1.0, 3.0, 0xA84A1C); px(x, 5.0, 1.0, 1.0, 0xF08A3C) } else { px(x, 10.0, 1.0, 2.0, 0xA84A1C) }
    }
    px(8.0, 2.0, 1.0, 2.0, 0x707488); px(7.0, 0.0, 2.0, 2.0, bulb); px(7.0, 0.0, 1.0, 1.0, 0xFFFFFF);
}

fn draw_pip(g: &mut Gfx, p: &Pip, m: &Model, t: f32) {
    const S: f32 = 4.0;
    let blink = (t % 4.3) < 0.13;
    let mut bulb = 0xFFDD4A;
    let (mut y, mut eyes, mut arms, mut lift) = (p.y, blink as u8, (0, 0), (false, false));
    if p.walk > 0.0 {
        let a = (t * 9.0).sin() > 0.0;
        lift = (a, !a);
        y -= (t * 9.0).sin().abs() * 2.0;
        sprite(g, p.x, y, S, p.face, eyes, 1.0, arms, lift, bulb);
        return;
    }
    match p.act {
        Act::Hammer => {
            let k = (t * 2.2).fract();                   // slow lift, quick strike
            let up = k < 0.62;
            arms = (0, up as u8);
            eyes = if k > 0.62 && k < 0.8 { 1 } else { 0 };
            sprite(g, p.x, y, S, 1.0, eyes, 1.0, arms, lift, bulb);
            let (hx, hy) = (p.x + 34.0, if up { y - 60.0 } else { y - 36.0 });
            if up { g.rect(hx - 4.0, hy, 4.0, 22.0, 0x7B4A22); g.rect(hx - 12.0, hy - 8.0, 20.0, 12.0, 0x55525E) }
            else { g.rect(hx - 6.0, hy, 22.0, 4.0, 0x7B4A22); g.rect(hx + 12.0, hy - 6.0, 12.0, 18.0, 0x55525E) }
            if k > 0.62 {
                let q = (k - 0.62) / 0.38;
                for i in 0..6 {
                    let a = -0.4 - i as f32 * 0.46;
                    let d = 8.0 + q * 34.0;
                    g.recta(hx + 20.0 + a.cos() * d, y - 34.0 + a.sin() * d + q * q * 18.0, 4.0, 4.0, if i % 2 == 0 { 0xFFF2A8 } else { AMBER }, 1.0 - q);
                }
            }
        }
        Act::Sign => {
            let hop = (t * 3.4).sin().max(0.0) * 7.0;
            bulb = if (t * 3.0).fract() < 0.5 { RED } else { 0xFFF8D0 };
            sprite(g, p.x, y - hop, S, 1.0, 4, 0.0, (1, 1), lift, bulb);
            let (sx, sy) = (p.x + 34.0, y - 84.0 - hop);
            g.rect(sx + 44.0, sy + 34.0, 4.0, 50.0, 0x7B4A22);
            g.rect(sx, sy, 92.0, 36.0, CREAM);
            g.rect(sx, sy + 32.0, 92.0, 4.0, 0xCDBB94);
            g.text(sx + 9.0, sy + 25.0, 22, "YOUR GO", INK);
        }
        Act::Nap => {
            y += (t * 1.4).sin() * 1.0;
            sprite(g, p.x, y - 22.0, S, 1.0, 2, 0.0, arms, lift, 0x9C863A);
            for i in 0..2 { let q = (t * 0.35 + i as f32 * 0.5).fract(); g.alpha *= 1.0 - q; g.text(p.x + 26.0 + q * 16.0, y - 74.0 - q * 26.0, 22, "z", CREAM); g.alpha /= (1.0 - q).max(0.001); }
        }
        Act::Read => {
            sprite(g, p.x, y - 22.0, S, 1.0, eyes, (t * 0.9).sin().signum() * 0.5, arms, lift, bulb);
            g.rect(p.x - 20.0, y - 42.0, 19.0, 15.0, CREAM); g.rect(p.x + 1.0, y - 42.0, 19.0, 15.0, CREAM); g.rect(p.x - 1.0, y - 43.0, 2.0, 17.0, 0xA84A1C);
        }
        Act::Cheer => {
            let hop = (t * 5.0).sin().abs() * 12.0;
            sprite(g, p.x, y - hop, S, 1.0, 3, 0.0, (1, 1), lift, 0xFFF2A8);
        }
        Act::Search => {
            let look = (t * 0.8).sin().signum();
            bulb = if !m.paired { 0x9C863A } else if (t * 1.2).fract() < 0.5 { 0xFFDD4A } else { 0x9C863A };
            sprite(g, p.x, y, S, p.face, eyes, look, arms, lift, bulb);
        }
        Act::Idle => {
            let look = [0.0, 1.0, 0.0, -1.0][(t * 0.5) as usize % 4];
            let wave = (t % 14.0) < 1.6;
            if wave { eyes = 3; arms = (0, ((t * 6.0).sin() > 0.0) as u8) }
            sprite(g, p.x, y, S, p.face, eyes, look, arms, lift, bulb);
        }
    }
}

/// Pip, big, for when the phone is being looked for.
pub fn waving(g: &mut Gfx, t: f32) {
    let up = (t * 6.0).sin() > 0.0;
    sprite(g, W / 2.0, 300.0 - (t * 5.0).sin().abs() * 16.0, 14.0, 1.0, 3, 0.0, (up as u8, !up as u8), (false, false), 0xFFF2A8);
}

// ------------------------------------------------------------------ house
fn sky(h: f32) -> (u32, u32) {
    const K: [(f32, u32, u32); 7] = [(0.0, 0x1A1F45, 0x343A6E), (5.0, 0x2B2F63, 0x7A5C8E), (7.0, 0x7FA9D6, 0xF7C9A0), (11.0, 0x5FA8DC, 0xBFE3EE), (16.0, 0x6AAAD6, 0xF3DDB0), (18.5, 0x54508F, 0xF2936A), (21.0, 0x1A1F45, 0x3A3F78)];
    for w in K.windows(2) { if h >= w[0].0 && h < w[1].0 { let t = (h - w[0].0) / (w[1].0 - w[0].0); return (mix(w[0].1, w[1].1, t), mix(w[0].2, w[1].2, t)) } }
    (K[6].1, K[6].2)
}

pub fn draw(g: &mut Gfx, m: &Model, pip: &Pip, t: f32) {
    let night = m.hour >= 19.0 || m.hour < 6.0;
    let (a, b) = sky(m.hour);
    for i in 0..12 { g.rect(0.0, i as f32 * 10.0, W, 10.5, mix(a, b, i as f32 / 11.0)) }
    if night { for i in 0..26 { let (x, y) = ((i * 149 % 854) as f32, (i * 37 % 78) as f32); g.recta(x, y, 2.0, 2.0, CREAM, 0.45 + 0.45 * (t * 1.3 + i as f32).sin().abs()) } }
    else { for i in 0..3 { let x = (i as f32 * 330.0 + t * 5.0) % 1000.0 - 90.0; let y = 18.0 + i as f32 * 14.0; g.recta(x, y, 70.0, 10.0, 0xFFFFFF, 0.75); g.recta(x + 14.0, y - 8.0, 36.0, 8.0, 0xFFFFFF, 0.75) } }

    // chimney: the harder the processor works, the more it smokes
    let load = m.cpu.clamp(0, 100) as f32 / 100.0;
    g.rect(700.0, 40.0, 34.0, 44.0, 0x9B4B3A); g.rect(694.0, 36.0, 46.0, 9.0, 0x7C3A2E);
    if m.online {
        let n = 1 + (load * 9.0) as i32;
        for i in 0..n {
            let q = (t * (0.18 + load * 0.35) + i as f32 / n as f32).fract();
            let s = 8.0 + q * 18.0;
            g.recta(712.0 + q * 46.0 + (q * 6.0 + i as f32).sin() * 5.0 - s / 2.0, 34.0 - q * 44.0, s, s, mix(0xE9E4DA, 0x5B5560, load), (1.0 - q) * 0.75);
        }
    }
    // roof
    g.poly([(58.0, 78.0), (W - 58.0, 78.0), (W - 4.0, 114.0), (4.0, 114.0)], 0xB4533F, 1.0);
    for i in 0..3 { let y = 86.0 + i as f32 * 10.0; let k = 46.0 - i as f32 * 15.0; g.rect(k, y, W - 2.0 * k, 2.5, 0x8F3E30) }
    g.rect(4.0, 112.0, W - 8.0, 8.0, 0x7C3A2E);
    // water tank: the battery
    if m.online && m.bat >= 0 {
        let f = m.bat.clamp(0, 100) as f32 / 100.0;
        g.rect(580.0, 34.0, 72.0, 46.0, 0x3B3A47); g.rect(584.0, 38.0, 64.0, 38.0, 0x24232C);
        let c = if m.bat <= 20 && !m.plugged { RED } else if m.plugged { 0x5BC8E8 } else { GREEN };
        let wob = if m.plugged { (t * 3.0).sin() * 1.5 } else { 0.0 };
        g.rect(584.0, 38.0 + 38.0 * (1.0 - f) + wob, 64.0, 38.0 * f - wob, c);
        let s = format!("{}%", m.bat); let w = g.width(&s, 22);
        g.text(616.0 - w / 2.0 + 1.0, 66.0, 22, &s, INK); g.text(616.0 - w / 2.0, 65.0, 22, &s, 0xFFFFFF);
    }
    // clock
    let light = if night || m.hour == 0.0 { CREAM } else { 0x1D2A4A };
    let lost = format!("Laptop last seen {}", m.seen);
    let head = if m.online || m.known { m.clock.as_str() } else if m.paired && !m.seen.is_empty() { &lost } else if m.paired { "Looking for your laptop" } else { "Not paired yet" };
    let x = g.text(26.0, 58.0, if m.online || m.known { 58 } else { 34 }, head, light);
    if m.online || m.known { g.text(x + 18.0, 56.0, 28, &if !m.online { format!("{}, laptop offline", m.day) } else if m.away { format!("{}, away from home", m.day) } else { m.day.clone() }, light); }

    // walls and floors
    g.rect(0.0, 120.0, W, H - 120.0, b);
    g.rect(8.0, 118.0, W - 16.0, H - 118.0 - 34.0, 0x4A3328);
    g.rect(0.0, H - 36.0, W, 36.0, if night { 0x33503F } else { 0x6FA45C }); g.rect(0.0, H - 36.0, W, 5.0, if night { 0x456B54 } else { 0x8CC274 });
    // lift
    g.rect(SHAFT - 15.0, UP, 38.0, LOW + RH - UP, 0x2C2430);
    for i in 0..19 { g.rect(SHAFT - 9.0, UP + 8.0 + i as f32 * 17.0, 26.0, 3.0, 0x57475A) }
    g.rect(SHAFT - 11.0, UP, 3.0, LOW + RH - UP, 0x6B5A6E); g.rect(SHAFT + 16.0, UP, 3.0, LOW + RH - UP, 0x6B5A6E);

    for r in &ROOMS[..6] {
        let (x, y, w, h) = r.at;
        let f = y + h - SIGN;
        let wall = if night { mix(r.wall, 0x2A2350, 0.28) } else { r.wall };
        g.rect(x, y, w, h - SIGN, wall);
        for i in 0..(w / 24.0) as i32 { g.recta(x + 10.0 + i as f32 * 24.0, y, 10.0, h - SIGN - 10.0, 0xFFFFFF, 0.055) }
        g.rect(x, f - 9.0, w, 9.0, mix(wall, INK, 0.45));
        let (word, col) = prop(g, r.kind, m, x, f - 9.0, w, t, mix(wall, INK, 0.5));
        // sign: name on the left, live value on the right
        g.rect(x, f, w, SIGN, INK);
        g.text(x + 10.0, f + 23.0, 23, r.name, CREAM);
        let tw = g.width(&word, 23);
        g.text(x + w - 10.0 - tw, f + 23.0, 23, &word, col);
    }
    if !m.signals.state.is_empty() && m.online { crate::signal::lawn(g, &m.signals, t) }
    draw_pip(g, pip, m, t);
}

/// Draws a room's furniture on floor `f` and returns its live value.
fn prop(g: &mut Gfx, k: Room, m: &Model, x: f32, f: f32, w: f32, t: f32, dark: u32) -> (String, u32) {
    let dim = 0xA9A3A0;
    let off = || ("offline".to_string(), dim);
    match k {
        Room::Workshop => {
            let s = crew(m);
            for (i, (dx, h)) in [(12.0, 26.0), (28.0, 34.0), (44.0, 22.0)].iter().enumerate() { g.rect(x + dx, f - 104.0, 5.0, *h, if i == 1 { 0x7B4A22 } else { 0x55525E }); g.rect(x + dx - 4.0, f - 108.0, 13.0, 6.0, dark) }
            // the job on the anvil grows with the number of agents at it
            let ax = x + 140.0;
            g.rect(ax, f - 26.0, 58.0, 10.0, 0x4B4955); g.rect(ax + 14.0, f - 16.0, 30.0, 8.0, 0x3B3944); g.rect(ax + 6.0, f - 8.0, 46.0, 8.0, 0x4B4955);
            let n = m.agents.iter().filter(|a| a.state == "work").count().min(3);
            for i in 0..n { let glow = 0.5 + 0.5 * (t * 5.0 + i as f32).sin(); g.rect(ax + 8.0 + i as f32 * 14.0, f - 34.0, 12.0, 8.0, mix(0xD9482B, 0xFFD36B, glow)) }
            // alarm lamp
            let on = s == "wait" && (t * 3.0).fract() < 0.5;
            g.rect(x + w - 34.0, f - 108.0, 20.0, 6.0, dark); g.rect(x + w - 31.0, f - 102.0, 14.0, 13.0, if on { RED } else { mix(RED, INK, 0.55) });
            if on { g.recta(x + w - 60.0, f - 104.0, 72.0_f32.min(60.0), 40.0, RED, 0.22) }
            if !m.online { return off() }
            if s.is_empty() { return ("quiet".into(), dim) }
            let (wd, c) = agent_word(s);
            (wd.to_lowercase(), c)
        }
        Room::Study => {
            g.rect(x + 14.0, f - 104.0, 130.0, 66.0, 0x7B4A22); g.rect(x + 18.0, f - 100.0, 122.0, 58.0, 0xD3A56B);
            for i in 0..m.open.clamp(0, 12) {
                let (cx, cy) = (x + 24.0 + (i % 6) as f32 * 19.0, f - 94.0 + (i / 6) as f32 * 25.0);
                g.rect(cx, cy, 15.0, 18.0, [0xFFF1A8, 0xFFC4B0, 0xBDE7DA][i as usize % 3]); g.rect(cx + 6.0, cy - 2.0, 3.0, 4.0, RED);
            }
            g.rect(x + 18.0, f - 24.0, 88.0, 6.0, 0x7B4A22); g.rect(x + 24.0, f - 18.0, 5.0, 18.0, 0x5E3719); g.rect(x + 94.0, f - 18.0, 5.0, 18.0, 0x5E3719);
            g.rect(x + 80.0, f - 34.0, 14.0, 10.0, dark);
            if !m.online && !m.known { return off() }
            if m.open == 0 { ("all done".into(), GREEN) } else { (format!("{} to do", m.open), CREAM) }
        }
        Room::Post => {
            for r in 0..3 { for c in 0..5 { g.rect(x + 16.0 + c as f32 * 30.0, f - 102.0 + r as f32 * 25.0, 27.0, 22.0, dark) } }
            g.rect(x + 186.0, f - 58.0, 42.0, 58.0, 0xC23B33); g.rect(x + 182.0, f - 64.0, 50.0, 9.0, 0xE0574A); g.rect(x + 194.0, f - 46.0, 26.0, 5.0, INK);
            let n: i32 = m.post.as_ref().map_or(0, |p| p.0.iter().sum());
            for i in 0..n.clamp(0, 15) { let (cx, cy) = (x + 19.0 + (i % 5) as f32 * 30.0, f - 96.0 + (i / 5) as f32 * 25.0); g.rect(cx, cy, 21.0, 14.0, CREAM); g.rect(cx + 8.0, cy + 5.0, 5.0, 4.0, RED) }
            if !m.online { return if m.brief.is_empty() { off() } else { ("last briefing".into(), dim) } }
            match m.post { None => ("no briefing".into(), dim), _ if n == 0 => ("empty".into(), GREEN), _ => (format!("{n} new"), AMBER) }
        }
        Room::Garage => {
            for i in 0..5 { g.rect(x + 10.0, f - 104.0 + i as f32 * 13.0, w - 20.0, 2.0, dark) }
            let cx = x + 52.0;
            g.rect(cx, f - 34.0, 140.0, 24.0, 0xD8473C); g.rect(cx + 30.0, f - 56.0, 72.0, 24.0, 0xB93A31); g.rect(cx + 36.0, f - 51.0, 28.0, 17.0, 0xBFE3EE); g.rect(cx + 68.0, f - 51.0, 28.0, 17.0, 0xBFE3EE);
            for wx in [cx + 18.0, cx + 98.0] { g.rect(wx, f - 20.0, 24.0, 20.0, INK); g.rect(wx + 8.0, f - 14.0, 8.0, 8.0, 0xA9A3A0) }
            g.rect(cx + 134.0, f - 30.0, 8.0, 9.0, 0xFFF2A8);
            ("steering wheel".into(), CREAM)
        }
        Room::Den => {
            // armchair, and a record that turns only when music plays
            g.rect(x + 28.0, f - 52.0, 76.0, 34.0, 0x7D3F63); g.rect(x + 20.0, f - 32.0, 92.0, 24.0, 0x94506F); g.rect(x + 26.0, f - 8.0, 8.0, 8.0, INK); g.rect(x + 98.0, f - 8.0, 8.0, 8.0, INK);
            g.rect(x + 166.0, f - 26.0, 70.0, 26.0, 0x7B4A22); g.rect(x + 170.0, f - 34.0, 62.0, 8.0, 0x3B3A47);
            let play = m.online && m.music.as_ref().is_some_and(|q| q.0);
            let a = if play { t * 4.0 } else { 0.6 };
            disc(g, x + 201.0, f - 62.0, 25.0, INK); disc(g, x + 201.0, f - 62.0, 9.0, AMBER);
            g.rect(x + 199.0 + a.cos() * 17.0, f - 64.0 + a.sin() * 17.0, 4.0, 4.0, 0x77727A);
            if play { for i in 0..3 { let q = (t * 0.5 + i as f32 / 3.0).fract(); g.recta(x + 226.0 + (q * 7.0).sin() * 6.0, f - 78.0 - q * 26.0, 6.0, 6.0, CREAM, 1.0 - q) } }
            if !m.online && !m.focus_active { return ("focus timer".into(), CREAM) }
            if m.focus_active { (m.focus.clone(), if m.focus_on { AMBER } else { dim }) } else if play { ("playing".into(), GREEN) } else { ("quiet".into(), dim) }
        }
        Room::Desk => {
            g.rect(x + 40.0, f - 22.0, 174.0, 7.0, 0x7B4A22); g.rect(x + 50.0, f - 15.0, 7.0, 15.0, 0x5E3719); g.rect(x + 196.0, f - 15.0, 7.0, 15.0, 0x5E3719);
            g.rect(x + 72.0, f - 98.0, 110.0, 66.0, INK); g.rect(x + 77.0, f - 93.0, 100.0, 56.0, 0x35506B); g.rect(x + 119.0, f - 32.0, 16.0, 10.0, INK);
            let (cx, cy) = (x + 112.0 + (t * 0.7).sin() * 24.0, f - 82.0 + (t * 1.1).cos() * 12.0);
            for (i, n) in [2, 4, 6, 8, 10, 6, 4].iter().enumerate() { g.rect(cx, cy + i as f32 * 3.0, *n as f32 * 1.5, 3.0, 0xFFFFFF) }
            ("mouse".into(), CREAM)
        }
        Room::Roof | Room::Signals => off(),
    }
}

/// Pip saying something short. Returns where to tap.
pub fn bubble(g: &mut Gfx, tip: (f32, f32), t: f32, s: &str) -> (f32, f32, f32, f32) {
    let mut s: String = s.split_whitespace().collect::<Vec<_>>().join(" ");
    if s.chars().count() > 48 { s = s.chars().take(47).collect::<String>() + "…" }
    let s = s.as_str();
    let w = g.width(s, 28) + 36.0;
    let x = (tip.0 - w / 3.0).clamp(12.0, W - w - 12.0);
    let y = (tip.1 - 62.0 + (t * 3.0).sin() * 3.0).max(8.0);
    g.rect(x + 4.0, y + 4.0, w, 54.0, INK);
    g.rect(x, y, w, 54.0, CREAM);
    let cx = tip.0.clamp(x + 14.0, x + w - 14.0);
    for i in 0..3 { let i = i as f32; g.rect(cx - 9.0 + i * 3.0, y + 54.0 + i * 4.0, 18.0 - i * 6.0, 4.0, CREAM) }
    g.text(x + 18.0, y + 37.0, 28, s, INK);
    (x - 6.0, y - 6.0, w + 12.0, 72.0)
}

pub fn key(g: &mut Gfx, x: f32, w: f32, name: &str, bg: u32, fg: u32) {
    g.rect(x, 12.0, w, 64.0, bg);
    let (cx, cy) = (x + w / 2.0, 44.0);
    if ["◀", "▶", "▲", "▼"].contains(&name) { return arrow(g, cx, cy, name, 1.0, fg) }
    let tw = g.width(name, 28);
    g.text(cx - tw / 2.0, cy + 10.0, 28, name, fg);
}

pub fn arrow(g: &mut Gfx, cx: f32, cy: f32, way: &str, k: f32, fg: u32) {
    let (dx, dy) = match way { "◀" => (-k, 0.0), "▶" => (k, 0.0), "▲" => (0.0, -k), _ => (0.0, k) };
    let p = |a: f32, b: f32| (cx + dx * a - dy * b, cy + dy * a + dx * b);
    g.poly([p(12.0, 0.0), p(-8.0, 13.0), p(-8.0, -13.0), p(12.0, 0.0)], fg, 1.0);
}

pub fn disc(g: &mut Gfx, x: f32, y: f32, r: f32, c: u32) {
    let n = (r / 2.0).ceil() as i32;
    for i in -n..n { let dy = (i as f32 + 0.5) * r / n as f32; let hw = (r * r - dy * dy).max(0.0).sqrt(); g.rect(x - hw, y + i as f32 * r / n as f32, hw * 2.0, r / n as f32 + 0.3, c) }
}

pub fn icon_home(g: &mut Gfx, x: f32, y: f32, c: u32) {
    for i in 0..5 { let i = i as f32; g.rect(x + 16.0 - i * 4.0, y + i * 4.0, 4.0 + i * 8.0, 4.0, c) }
    g.rect(x + 4.0, y + 20.0, 28.0, 20.0, c); g.rect(x + 14.0, y + 28.0, 8.0, 12.0, INK);
}

pub fn pedal(g: &mut Gfx, (x, y, w, h): (f32, f32, f32, f32), name: &str, c: u32, on: bool, deep: u32) {
    let d = if on { 14.0_f32.min(h * 0.08) } else { 0.0 };
    g.rect(x, y, w, h, deep);
    g.rect(x + 12.0, y + 12.0 + d, w - 24.0, h - 24.0 - d, if on { c } else { mix(c, deep, 0.45) });
    for i in 0..((h - 120.0) / 34.0).max(0.0) as i32 { g.recta(x + 26.0, y + 36.0 + d + i as f32 * 30.0, w - 52.0, 10.0, INK, 0.28) }
    let size = if name.len() > 5 { 23 } else { 38 };
    let tw = g.width(name, size);
    g.text(x + w / 2.0 - tw / 2.0, y + h - if h < 150.0 { h / 2.0 - 10.0 } else { 44.0 }, size, name, INK);
}

/// A microphone, 24 wide.
pub fn icon_mic(g: &mut Gfx, x: f32, y: f32, c: u32) {
    g.rect(x + 7.0, y, 10.0, 18.0, c); g.rect(x + 1.0, y + 12.0, 3.0, 9.0, c); g.rect(x + 20.0, y + 12.0, 3.0, 9.0, c);
    g.rect(x + 4.0, y + 21.0, 16.0, 3.0, c); g.rect(x + 10.0, y + 24.0, 4.0, 6.0, c); g.rect(x + 5.0, y + 30.0, 14.0, 3.0, c);
}

pub fn wheel(g: &mut Gfx, cx: f32, cy: f32, r: f32, deg: f32, deep: u32) {
    let a0 = deg.to_radians();
    let at = |a: f32, r: f32| (cx + a.cos() * r, cy + a.sin() * r);
    const N: usize = 48;
    for i in 0..N {
        let (a, b) = (a0 + i as f32 / N as f32 * std::f32::consts::TAU, a0 + (i + 1) as f32 / N as f32 * std::f32::consts::TAU);
        let grip = (i + 3) % (N / 2) < 6;
        g.poly([at(a, r), at(b, r), at(b, r - 26.0), at(a, r - 26.0)], if grip { AMBER } else { INK }, 1.0);
        g.poly([at(a, r - 26.0), at(b, r - 26.0), at(b, r - 31.0), at(a, r - 31.0)], deep, 1.0);
    }
    for s in [0.0, std::f32::consts::FRAC_PI_2, std::f32::consts::PI] {
        let a = a0 + s;
        let (nx, ny) = (-a.sin() * 13.0, a.cos() * 13.0);
        let (p, q) = (at(a, 20.0), at(a, r - 24.0));
        g.poly([(p.0 + nx, p.1 + ny), (q.0 + nx, q.1 + ny), (q.0 - nx, q.1 - ny), (p.0 - nx, p.1 - ny)], INK, 1.0);
    }
    disc(g, cx, cy, 46.0, INK);
    disc(g, cx, cy, 36.0, deep);
    let s = format!("{}°", deg.abs().round() as i32);
    let w = g.width(&s, 34);
    g.text(cx - w / 2.0, cy + 12.0, 34, &s, CREAM);
}
