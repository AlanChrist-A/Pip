//! Pip's house on a phone. The house is home; tapping a room flies in and its departure board takes over.
mod away;
mod gfx;
mod house;
mod keep;
mod link;
mod scan;

use gfx::{mix, Gfx, H, W};
use house::{Room, ROOMS};
use link::Model;
use std::collections::HashMap;
use std::ffi::c_void;
use std::sync::atomic::{AtomicBool, Ordering::Relaxed};
use std::sync::mpsc::{channel, Receiver, Sender};
use std::sync::{Arc, Mutex, OnceLock};
use std::time::{Duration, Instant};

pub const INK: u32 = 0x1B1A21;
pub const CREAM: u32 = 0xF7ECD3;
pub const AMBER: u32 = 0xFFB52E;
pub const GREEN: u32 = 0x7FD48A;
pub const RED: u32 = 0xFF6B5E;
const FLAP: u32 = 0x2A2932;
const DIM: u32 = 0xA9A3A0;

const COLS: usize = 36;
const ROWS: usize = 7;
const CELL: f32 = 22.0;
const ROW_H: f32 = 55.0;
const LEFT: f32 = (W - COLS as f32 * CELL) / 2.0;
const TOP: f32 = 88.0;

// ------------------------------------------------------------------ split-flap board
#[derive(Clone, Copy)]
struct Cell { now: char, to: char, was: char, fg: u32, t: f32, left: u8 }
pub struct Board { cells: Vec<Cell> }

/// One line of a board, and what tapping it does.
#[derive(Default, Clone)]
struct Line { text: String, colors: Vec<(usize, u32)>, act: Option<String> }

fn fit(s: &str, n: usize) -> String {
    let up: String = s.to_uppercase().chars().filter(|c| !c.is_control()).collect();
    if up.chars().count() <= n { return format!("{up:<n$}") }
    let mut t: String = up.chars().take(n.saturating_sub(1)).collect();
    t.push('…');
    t
}

/// Breaks on spaces; a word longer than the board is cut.
fn wrap(s: &str, n: usize) -> Vec<String> {
    let mut out = vec![String::new()];
    for w in s.split_whitespace() {
        let last = out.last_mut().unwrap();
        if last.is_empty() { *last = w.into() }
        else if last.chars().count() + 1 + w.chars().count() <= n { last.push(' '); last.push_str(w) }
        else { out.push(w.into()) }
    }
    out
}

impl Board {
    fn new() -> Board { Board { cells: vec![Cell { now: ' ', to: ' ', was: ' ', fg: CREAM, t: 1.0, left: 0 }; COLS * ROWS] } }

    fn set(&mut self, lines: &[Line], still: bool) {
        for r in 0..ROWS {
            let mut chars = lines.get(r).map(|l| l.text.chars().collect::<Vec<_>>()).unwrap_or_default();
            chars.resize(COLS, ' ');
            for c in 0..COLS {
                let fg = lines.get(r).and_then(|l| l.colors.iter().rev().find(|k| k.0 <= c)).map_or(CREAM, |k| k.1);
                let k = &mut self.cells[r * COLS + c];
                k.fg = fg;
                if k.to != chars[c] {
                    k.to = chars[c];
                    if still { k.now = k.to; k.t = 1.0; } else { k.left = 3; k.was = k.now; k.now = '–'; k.t = -(c as f32) * 0.22 - r as f32 * 0.5; }
                }
            }
        }
    }

    fn draw(&mut self, g: &mut Gfx, dt: f32, pressed: Option<usize>) {
        const STEPS: [char; 4] = ['•', 'X', '8', 'N'];
        for (i, k) in self.cells.iter_mut().enumerate() {
            if k.t < 1.0 {
                k.t += dt * 13.0;
                if k.t >= 1.0 && k.left > 0 {
                    k.left -= 1;
                    k.was = k.now;
                    k.now = if k.left == 0 { k.to } else { STEPS[(i + k.left as usize) % 4] };
                    k.t = 0.0;
                }
            }
            let (r, c) = (i / COLS, i % COLS);
            let bg = if pressed == Some(r) { 0x45434F } else { FLAP };
            let (x, y, w, h) = (LEFT + c as f32 * CELL, TOP + r as f32 * ROW_H, CELL - 1.0, ROW_H - 7.0);
            let t = k.t.clamp(0.0, 1.0);
            let mut half = |ch, top, open| g.flap(ch, 34, x, y, w, h, top, open, k.fg, bg);
            if t >= 1.0 { half(k.now, true, 1.0); half(k.now, false, 1.0); }
            else {
                half(k.now, true, 1.0);
                half(k.was, false, 1.0);
                if t < 0.5 { half(k.was, true, 1.0 - t * 2.0) } else { half(k.now, false, t * 2.0 - 1.0) }
            }
            g.rect(x, y + h / 2.0 - 0.5, w, 1.0, 0x111016);
        }
    }
}

// ------------------------------------------------------------------ app
struct Finger { x: f32, y: f32, x0: f32, y0: f32, at: Instant, last: Instant, speed: f32, moving: bool, moved: bool }

pub struct App {
    g: Gfx,
    model: Arc<Mutex<Model>>,
    tx: Sender<String>,
    still: bool,
    size: (f32, f32),
    time: f32,
    last: Instant,
    awake: Instant,
    room: usize,
    open: bool,
    zoom: f32,
    board: Board,
    acts: Vec<Option<String>>,
    page: usize,
    pip: house::Pip,
    fingers: HashMap<i32, Finger>,
    pressed: Option<usize>,
    buzz: bool,
    // trackpad
    rest: (f32, f32),
    scroll: f32,
    most: usize,
    drag: bool,
    tapped: Option<Instant>,
    trail: Vec<(f32, f32, f32)>,
    // driving
    grav: (f32, f32),
    centre: f32,
    steer: f32,
    wasd: bool,
    sent: Instant,
    // keyboard
    keys: bool,
    mods: u8,
    ime: i32,
    // briefing
    reading: bool,
    writing: Option<(Option<String>, String)>,      // which to-do (none = new), and its words so far
    asked: Option<Instant>,
    bubble: Option<(f32, f32, f32, f32)>,
    bubble_opens: bool,
    nap: u64,           // milliseconds to rest after this frame
    // talking
    listen: u8,         // 1 to Pip, 2 to type on the laptop
    heard: String,
    wispr: Option<Instant>,     // the voice is going to Wispr on the laptop since then
    wispr_on: bool,             // and the laptop has said it is listening
    inbox: String,
    reply: String,
    reply_at: Option<Instant>,
    answer: bool,       // the board shows Pip's reply
    toast: Option<(String, Instant)>,
    clip: String,
    clip_seen: String,
    // slides, calls, night, lying face down
    slides: Option<Instant>,
    call: Option<(String, String, bool)>,
    call_hidden: Option<(String, String)>,
    dim: bool,
    deaf: bool,
    down: Option<Instant>,
    flipped: bool,
    flip_began: bool,
    flip_on: bool,
    focus_on: bool,
    born: Instant,
}

const MODS: [&str; 3] = ["ctrl", "alt", "win"];
const KEYS: [(&str, &str); 9] = [("Esc", "esc"), ("Tab", "tab"), ("Ctrl", ""), ("Alt", ""), ("Win", ""), ("◀", "left"), ("▲", "up"), ("▼", "down"), ("▶", "right")];
const KEY_X: f32 = 98.0;
const KEY_W: f32 = 74.0;
const KEYS_AT: f32 = 690.0;
const SLIDES_AT: f32 = 562.0;
const SPEAK_AT: f32 = 434.0;
const NOTE_AT: f32 = 290.0;
const SCAN_AT: f32 = 402.0;
const HOME: (f32, f32, f32, f32) = (12.0, 8.0, 76.0, 72.0);
fn inside(p: (f32, f32), r: (f32, f32, f32, f32)) -> bool { p.0 >= r.0 && p.0 < r.0 + r.2 && p.1 >= r.1 && p.1 < r.1 + r.3 }

impl App {
    fn say(&self, s: String) { let _ = self.tx.send(s); }

    /// Opens the finished briefing on an empty board, so every line flips in.
    fn read(&mut self) {
        self.enter(ROOMS.iter().position(|r| r.kind == Room::Post).unwrap());
        self.reading = true; keep::opened(); self.asked = None;
    }

    fn enter(&mut self, room: usize) {
        self.room = room; self.reading = false; self.answer = false; self.open = true; self.page = 0; self.board = Board::new(); self.buzz = true;
        self.centre = if self.held() { self.angle() } else { 0.0 }; self.steer = 0.0;
    }
    fn leave(&mut self) {
        if self.keys { self.toggle_keys(); }
        self.stop_writing();
        self.slides = None;
        if self.listen != 0 { self.hush(true) }
        self.open = false; self.fingers.clear(); self.pressed = None; self.buzz = true;
        self.release();
    }
    fn release(&mut self) {
        if self.drag { self.drag = false; self.say("button\t0\t0".into()); }
        self.most = 0;
    }

    fn stop_writing(&mut self) { if self.writing.take().is_some() { self.ime = 4 } }
    fn save_writing(&mut self) {
        let Some((id, t)) = &self.writing else { return };
        if id.as_deref() == Some("*note") { keep::note(t); if !t.trim().is_empty() { self.toast("Note saved") } } else { keep::write(id.as_deref(), t) }
        self.stop_writing();
    }
    fn toast(&mut self, s: &str) { self.toast = Some((s.into(), Instant::now())) }

    fn listen(&mut self, to: u8) {
        self.buzz = true; self.reply_at = None;
        if self.listen != 0 { return self.hush(false) }
        self.listen = to; self.heard.clear();
        let wispr = { let m = self.model.lock().unwrap(); m.wispr && m.online && !m.away && !m.locked };
        if wispr { self.wispr = Some(Instant::now()); self.wispr_on = false; self.ime |= 512; self.say(format!("mic\t{to}")) } else { self.ime |= 64 }
    }
    /// Stops listening. What Wispr has heard so far is used, unless it is thrown away.
    fn hush(&mut self, away: bool) {
        let to = std::mem::take(&mut self.listen);
        if self.wispr.take().is_none() { self.ime |= 128; return }
        self.ime |= 1024;
        self.say(if away { "mic\t-1" } else { "mic\t0" }.into());
        if !away && to == 1 { self.reply.clear(); self.reply_at = Some(Instant::now()) }
    }
    /// Follows the laptop: it notices the end of the sentence, and if it never starts, the phone's own speech service takes over.
    fn wispr(&mut self, m: &Model) {
        let Some(t) = self.wispr else { return };
        if !m.online || m.locked { self.hush(true); return self.toast("The laptop stopped listening") }
        if m.mic { self.wispr_on = true }
        else if self.wispr_on { self.hush(false) }
        else if t.elapsed() > Duration::from_secs(3) { self.wispr = None; self.say("mic\t-1".into()); self.ime |= 1024 | 64 }
    }

    /// Text from Android, one character at a time: 1 its clipboard, 2 what was said, 3 what is being said, 4 nothing heard.
    fn receive(&mut self, what: i32, c: Option<char>) {
        if let Some(c) = c { self.inbox.push(c); return }
        let t = std::mem::take(&mut self.inbox);
        self.awake = Instant::now();
        match what {
            1 if t.is_empty() => self.toast("Nothing copied here yet"),
            1 => { self.say(format!("clip\t{}", link::escape(&t))); self.toast("Sent to the laptop") }
            3 => self.heard = t,
            _ => {
                if self.wispr.is_some() { self.hush(true); return self.toast("The microphone is busy") }
                let to = std::mem::take(&mut self.listen);
                if to == 0 { return }
                if what == 4 { return self.toast("I didn't catch that") }
                let m = self.model.lock().unwrap().clone();
                if m.online && !m.away && !m.locked {
                    if to == 2 { return self.say(format!("text\t{t} ")) }
                    self.toast(&format!("“{t}”"));
                    self.reply.clear(); self.reply_at = Some(Instant::now());
                    self.say(format!("say\t{t}"));
                } else if to == 1 { keep::note(&t); self.toast("Saved as a note") }
            }
        }
    }

    /// What a tap on a board line does. Held down, a to-do opens for editing.
    fn act(&mut self, a: String, held: bool) {
        self.buzz = true;
        let p: Vec<&str> = a.split('\t').collect();
        match p[..] {
            ["read"] => self.read(),
            ["add"] => { self.writing = Some((None, String::new())); self.ime = 2 }
            ["tick", id, _] if held => {
                let mut m = Model::default();
                keep::view(&mut m);
                // the laptop cuts longer ones, so saving here would lose the end
                if let Some(t) = m.todos.iter().find(|t| t.id == id && t.text.chars().count() < keep::LONGEST) { self.writing = Some((Some(id.into()), t.text.clone())); self.ime = 2 }
            }
            ["tick", id, on] => keep::tick(id, on == "1"),
            ["mail", uids] => keep::mail(uids),
            ["timer"] => keep::timer(),
            ["flip"] => keep::flip(),
            ["clipget"] => self.say("clip".into()),
            ["clipput"] => self.ime |= 16,
            _ => { if a == "run\tbrief" { self.asked = Some(Instant::now()) } self.say(a) }
        }
    }

    fn toggle_keys(&mut self) { self.keys = !self.keys; self.mods = 0; self.ime = if self.keys { 2 } else { 4 }; }

    /// One key, with whatever Ctrl, Alt or Win is waiting.
    fn key(&mut self, name: &str) {
        let held: String = MODS.iter().enumerate().filter(|(i, _)| self.mods & 1 << i != 0).map(|(_, s)| format!("{s}+")).collect();
        self.mods = 0;
        self.say(format!("key\t{held}{name}"));
    }
    fn typed(&mut self, c: char) {
        self.awake = Instant::now();
        if let Some((id, t)) = &mut self.writing {
            match c { '\u{8}' => { t.pop(); } '\n' => self.save_writing(), c if c.is_control() => {} c => if t.chars().count() < if id.as_deref() == Some("*note") { keep::NOTE } else { keep::LONGEST } - 1 { t.push(c) } }
            return
        }
        if !self.keys { return }
        match c {
            '\u{8}' => self.key("back"),
            '\n' => self.key("enter"),
            '\t' => self.key("tab"),
            c if c.is_control() => {}
            c if self.mods != 0 => self.key(&c.to_lowercase().to_string()),
            c => self.say(format!("text\t{c}")),
        }
    }

    /// Roll of the phone in degrees, from gravity. In landscape, level is gravity along x.
    /// Lying flat, gravity says nothing about roll, so the wheel must not guess.
    fn held(&self) -> bool { self.grav.0.hypot(self.grav.1) > 4.0 }
    fn angle(&self) -> f32 { self.grav.1.atan2(self.grav.0).to_degrees() }

    fn lines(&self, m: &Model) -> (Vec<Line>, usize) {
        let l = |t: String, c: Vec<(usize, u32)>, a: Option<String>| Line { text: t, colors: c, act: a };
        let note = |a: &str, b: &str| vec![l(fit(a, COLS), vec![], None), l(fit(b, COLS), vec![(0, DIM)], None)];
        if !m.paired { return (note("Not paired yet", "Plug in USB, then right-click Pip"), 1) }
        if let Some((id, t)) = &self.writing {
            let skip = (t.chars().count() + 1).saturating_sub(COLS);
            let shown: String = t.chars().skip(skip).chain(['_']).collect();
            return (vec![if t.is_empty() { l(fit(if id.as_deref() == Some("*note") { "Type your note" } else { "Type your to-do" }, COLS), vec![(0, DIM)], None) } else { l(fit(&shown, COLS), vec![(0, CREAM)], None) }], 1)
        }
        if !m.online && matches!(ROOMS[self.room].kind, Room::Workshop | Room::Roof) { return (note("Looking for your laptop", &if m.seen.is_empty() { "It must be awake and online".into() } else { format!("Last seen {}, awake and online", m.seen) }), 1) }
        let all: Vec<Line> = match ROOMS[self.room].kind {
            Room::Workshop if m.agents.is_empty() => note("No agents today", "Start Claude Code and it shows here"),
            Room::Workshop => m.agents.iter().map(|a| {
                let (s, c) = house::agent_word(&a.state);
                let age = if a.mins < 1 { "NOW".into() } else if a.mins < 60 { format!("{} MIN", a.mins) } else { format!("{} HR", a.mins / 60) };
                l(format!("{} {:<10}{:>7}", fit(&a.name, 18), s, age), vec![(0, CREAM), (19, c), (29, DIM)], None)
            }).collect(),
            Room::Study => {
                let mut v = vec![l(format!("{:<22}{:>14}", fit("Add a to-do", 22), if m.todos.is_empty() { "" } else { "HOLD TO EDIT" }), vec![(0, AMBER), (22, DIM)], Some("add".into()))];
                if m.todos.is_empty() { v.extend(note("Nothing to do", if m.online || m.known { "Enjoy it" } else { "Your list comes from the laptop once" })) }
                v.extend(m.todos.iter().map(|t| {
                    let c = if t.done { 0x77727A } else { CREAM };
                    let due = if t.done { "DONE".to_string() } else { t.badge.to_uppercase() };
                    let dc = if t.done { GREEN } else if t.badge == "late" { RED } else { AMBER };
                    l(format!("{} {:>6}", fit(&t.text, 29), due), vec![(0, c), (29, dc)], Some(format!("tick\t{}\t{}", t.id, !t.done as i32)))
                }));
                v
            }
            Room::Den => {
                let (s, c) = if m.focus_on { ("PAUSE", AMBER) } else if m.focus_active { ("RESUME", GREEN) } else { ("START", GREEN) };
                let mut v = vec![l(format!("{:<8}{:<18}{:>10}", "FOCUS", m.focus, s), vec![(0, DIM), (8, CREAM), (26, c)], Some("timer".into())),
                    l(format!("{:<26}{:>10}", "FACE DOWN STARTS IT", if m.flip { "ON" } else { "OFF" }), vec![(0, DIM), (26, if m.flip { GREEN } else { AMBER })], Some("flip".into())), Line::default()];
                match &m.music {
                    _ if !m.online => v.extend(note("Music", "It plays from the laptop")),
                    _ if m.locked => v.extend(note("Music", "Unlock the laptop to see the track")),
                    None => v.extend(note("Nothing playing", "Start music on the laptop")),
                    Some((on, t)) => {
                        v.push(l(fit(t, COLS), vec![], None));
                        v.push(l(fit(if *on { "Pause" } else { "Play" }, COLS), vec![(0, GREEN)], Some("media\tplay".into())));
                        v.push(l(fit("Next track", COLS), vec![(0, AMBER)], Some("media\tnext".into())));
                        v.push(l(fit("Previous track", COLS), vec![(0, AMBER)], Some("media\tprev".into())));
                    }
                }
                v
            }
            Room::Roof => {
                let pct = |n: &str, v: i32, hot: i32| l(format!("{:<12}{:>4}  {:<18}", n, format!("{v}%"), "▮".repeat((v.clamp(0, 100) as usize * 18 + 50) / 100)), vec![(0, DIM), (12, CREAM), (18, if v >= hot { RED } else { GREEN })], None);
                let mut v = vec![pct("PROCESSOR", m.cpu, 85), pct("MEMORY", m.mem, 90)];
                if m.bat >= 0 {
                    let mut b = pct("BATTERY", m.bat, 101);
                    if m.bat <= 20 && !m.plugged { b.colors[2].1 = RED }
                    v.push(b);
                }
                if m.locked { v.push(l(fit("Laptop is locked", COLS), vec![(0, DIM)], None)); } else {
                    for (s, a) in [("Lock the laptop", "run\tlock"), ("Start coding mode", "run\tcode"), ("Take a screenshot", "run\tshot"), ("Mute or unmute", "run\tmute"), ("Copy the laptop's clipboard here", "clipget"), ("Send this phone's clipboard", "clipput")].into_iter().take(if m.away { 1 } else { 6 }) { v.push(l(fit(s, COLS), vec![(0, AMBER)], Some(a.into()))); }
                }
                v
            }
            Room::Post if self.answer => wrap(&self.reply, COLS).iter().map(|r| l(fit(r, COLS), vec![(0, CREAM)], None)).collect(),
            Room::Post if self.reading => {
                let mut v: Vec<Line> = vec![];
                let unread: Vec<&str> = m.brief.iter().filter(|b| b.0 == 'm' && !b.2.is_empty() && !m.read.contains(&b.2)).map(|b| b.2.as_str()).collect();
                for (i, (k, t, uid)) in m.brief.iter().enumerate() {
                    let rows: Vec<Line> = match k {
                        'm' if !uid.is_empty() => {
                            let new = unread.contains(&uid.as_str());
                            vec![l(format!("{} {:>10}", fit(t, 25), if new { "MARK READ" } else { "READ" }), vec![(0, CREAM), (26, if new { AMBER } else { GREEN })], new.then(|| format!("mail\t{uid}")))]
                        }
                        's' if t == "Email" && unread.len() > 1 => vec![l(format!("{} {:>15}", fit(t, 20), "MARK ALL READ"), vec![(0, AMBER)], Some(format!("mail\t{}", unread.join(","))))],
                        _ => {
                            let (c, pad) = match k { 's' => (AMBER, ""), 'h' | 'm' => (CREAM, ""), _ => (DIM, "  ") };
                            wrap(t, COLS - pad.len()).iter().map(|r| l(fit(&format!("{pad}{r}"), COLS), vec![(0, c)], None)).collect()
                        }
                    };
                    // a heading never sits alone at the foot of a page
                    let keep = rows.len() + if *k == 'd' { 0 } else { (m.brief.len() - i - 1).min(if *k == 's' { 2 } else { 1 }) };
                    let left = ROWS - v.len() % ROWS;
                    if *k != 'd' && keep > left && keep <= ROWS { v.resize(v.len() + left, Line::default()) }
                    v.extend(rows);
                }
                v
            }
            Room::Post if !m.online => {
                let mut v = note("Your laptop is offline", "It writes new briefings when it's on");
                if !m.brief.is_empty() { v.insert(0, l(fit("Read the last briefing", COLS), vec![(0, AMBER)], Some("read".into()))) }
                v
            }
            Room::Post => {
                let busy = self.asked.is_some_and(|t| t.elapsed() < Duration::from_secs(90));
                let brief = if busy { l(fit("Writing your briefing", COLS), vec![(0, GREEN)], None) } else { l(fit("Brief me now", COLS), vec![(0, AMBER)], Some("run\tbrief".into())) };
                match &m.post {
                    None => { let mut v = note("No briefing yet", "Pip counts your messages in a briefing"); v.push(brief); v }
                    Some((n, at)) => {
                        let mut v: Vec<Line> = ["WHATSAPP", "TEXTS", "MISSED CALLS", "MAIL"].iter().zip(n)
                            .map(|(s, n)| l(format!("{s:<28}{:>8}", if *n == 0 { "NONE".into() } else { format!("{n} NEW") }), vec![(0, CREAM), (28, if *n == 0 { DIM } else { AMBER })], None)).collect();
                        v.push(l(fit(&format!("Counted at {at}"), COLS), vec![(0, DIM)], None));
                        if !m.brief.is_empty() { v.push(l(fit("Read the briefing", COLS), vec![(0, AMBER)], Some("read".into()))); }
                        v.push(brief);
                        v
                    }
                }
            }
            Room::Desk | Room::Garage => vec![],
        };
        let pages = all.len().max(1).div_ceil(ROWS);
        (all.into_iter().skip(self.page.min(pages - 1) * ROWS).take(ROWS).collect(), pages)
    }

    // -------------------------------------------------------------- touch
    fn touch(&mut self, kind: i32, id: i32, x: f32, y: f32) {
        self.awake = Instant::now();
        if RINGING.load(Relaxed) { if kind == 0 { event(0) } return }
        if self.dim && kind == 0 { self.deaf = true }          // the touch that wakes it does nothing else
        if self.deaf { if kind >= 2 { self.deaf = false } return }
        let (x, y) = (x * W / self.size.0, y * H / self.size.1);
        if let Some((who, how, away)) = &self.call {
            if kind == 2 {
                self.call_hidden = Some((who.clone(), how.clone()));
                if y > 366.0 && !away { let yes = x > W / 2.0; self.say(format!("call\t{}", yes as i32)); }
                self.call = None; self.buzz = true; self.fingers.clear();
            }
            return
        }
        let r = ROOMS[self.room].kind;
        let pad = self.open && r == Room::Desk;
        if kind == 2 && self.bubble.is_some_and(|b| inside((x, y), b)) && self.fingers.get(&id).is_some_and(|f| !f.moved && inside((f.x0, f.y0), self.bubble.unwrap())) {
            self.fingers.clear(); self.pressed = None;
            if !self.bubble_opens { return }
            if self.reply_at.is_some() { self.read(); self.answer = true; self.reply_at = None } else { self.read() }
            return
        }
        if pad && self.slides.is_some() && kind != 3 {
            match kind {
                0 => { self.fingers.insert(id, Finger { x, y, x0: x, y0: y, at: Instant::now(), last: Instant::now(), speed: 0.0, moving: false, moved: false }); }
                1 => if let Some(f) = self.fingers.get_mut(&id) { f.x = x; f.y = y }
                _ => if let Some(f) = self.fingers.remove(&id) {
                    self.buzz = true;
                    if inside((f.x0, f.y0), HOME) { return self.leave() }
                    match (f.y0 < TOP, f.x0) {
                        (true, x) if x > KEYS_AT => self.slides = None,
                        (true, x) if x > SLIDES_AT => self.say("key\tb".into()),
                        (true, x) if x > SPEAK_AT => { self.slides = Some(Instant::now()); self.say("key\tf5".into()) }
                        (true, _) => {}
                        (_, x) => self.say(if x < W * 0.34 { "key\tpgup" } else { "key\tpgdn" }.into()),
                    }
                }
            }
            return
        }
        match kind {
            0 => {
                self.fingers.insert(id, Finger { x, y, x0: x, y0: y, at: Instant::now(), last: Instant::now(), speed: 0.0, moving: false, moved: false });
                self.most = self.most.max(self.fingers.len());
                if self.open && y >= TOP && !pad && r != Room::Garage {
                    let row = ((y - TOP) / ROW_H) as usize;
                    if self.acts.get(row).is_some_and(|a| a.is_some()) { self.pressed = Some(row); }
                }
                if pad && y >= TOP && self.fingers.len() == 1 && self.tapped.is_some_and(|t| t.elapsed() < Duration::from_millis(250)) {
                    self.drag = true; self.tapped = None; self.buzz = true;
                    self.say("button\t0\t1".into());
                }
            }
            1 => {
                let n = self.fingers.len();
                let Some(f) = self.fingers.get_mut(&id) else { return };
                let (dx, dy) = (x - f.x, y - f.y);
                let ms = f.last.elapsed().as_secs_f32() * 1000.0;
                f.x = x; f.y = y; f.last = Instant::now();
                let far = (x - f.x0).hypot(y - f.y0);
                if far > 10.0 { f.moved = true; self.pressed = None; }      // no longer a tap
                if far > 3.0 { f.moving = true }                            // the pointer starts sooner than that
                if !pad || !f.moving || f.y0 < TOP { return }
                // speed in units per 60 Hz frame, so the feel doesn't depend on how often the screen reports
                f.speed += (dx.hypot(dy) / ms.clamp(4.0, 50.0) * 16.7 - f.speed) * 0.5;
                if n == 1 && (self.most == 1 || self.drag) {
                    let gain = 1.5 + (f.speed * 0.14).min(2.6);             // slow is precise, fast crosses the screen
                    self.rest.0 += dx * gain; self.rest.1 += dy * gain;
                    self.trail.push((x, y, 1.0));
                } else if n == 2 { self.scroll += dy * 3.2; }
                self.point();
            }
            2 => {
                let Some(f) = self.fingers.remove(&id) else { return };
                let still = !f.moved && f.at.elapsed() < Duration::from_millis(350);
                if pad && f.y0 < TOP && !inside((f.x0, f.y0), HOME) {
                    if self.fingers.is_empty() { self.most = 0 }
                    if f.moved || y >= TOP { return }
                    if !self.keys {
                        if x > KEYS_AT { self.toggle_keys(); self.buzz = true } else if x > SLIDES_AT { self.slides = Some(Instant::now()); self.buzz = true } else if x > SPEAK_AT { self.listen(2) }
                        return
                    }
                    let i = ((x - KEY_X) / KEY_W) as usize;
                    self.buzz = true;
                    match KEYS.get(i) { Some(k) if (2..5).contains(&i) => { let _ = k; self.mods ^= 1 << (i - 2) } Some(k) => self.key(k.1), None => self.toggle_keys() }
                    return;
                }
                if pad && !inside((f.x0, f.y0), HOME) {
                    if self.drag { if self.fingers.is_empty() { self.release(); } return }
                    if self.fingers.is_empty() {
                        if still {
                            let right = self.most >= 2;
                            self.say(format!("button\t{0}\t1\nbutton\t{0}\t0", right as i32));
                            self.buzz = true;
                            self.tapped = (!right).then(Instant::now);
                            self.trail.push((x, y, 1.6));
                        }
                        self.most = 0;
                    }
                    return;
                }
                if self.fingers.is_empty() { self.most = 0 }
                let row = self.pressed.take();
                if self.open {
                    if !f.moved && inside((x, y), HOME) { self.leave(); return }
                    if r == Room::Garage {
                        self.wheel();
                        if !f.moved && y < TOP { if x > W - 200.0 { self.wasd = !self.wasd; } else if x > 300.0 { self.centre = self.angle(); } self.buzz = true; }
                        return;
                    }
                    if self.writing.is_some() {
                        if !f.moved && y < TOP && x > KEYS_AT { self.save_writing(); self.buzz = true } else if !f.moved && y < TOP && x > KEYS_AT - 154.0 { self.stop_writing(); self.buzz = true }
                        return
                    }
                    if r == Room::Study && !f.moved && y < TOP {
                        if (NOTE_AT..SCAN_AT).contains(&x) { self.writing = Some((Some("*note".into()), String::new())); self.ime = 2; self.buzz = true }
                        else if (SCAN_AT..SCAN_AT + 112.0).contains(&x) { self.ime |= 256; self.buzz = true }
                        return
                    }
                    if f.moved && (x - f.x0) > 140.0 && (y - f.y0).abs() < 90.0 { self.page = self.page.saturating_sub(1); return }
                    if f.moved && (x - f.x0) < -140.0 && (y - f.y0).abs() < 90.0 { self.page += 1; return }
                    if !f.moved { if let Some(Some(a)) = row.and_then(|i| self.acts.get(i).cloned()) { 
                        self.act(a, f.at.elapsed() > Duration::from_millis(500));
                    } }
                } else if !f.moved && (self.listen == 1 || f.at.elapsed() > Duration::from_millis(400)) && { let p = self.pip.top();   // held: he walks about, so a tap meant for a room must not open the microphone
                    inside((x, y), (p.0 - 36.0, p.1, 72.0, 76.0)) } {
                    self.listen(1);
                } else if !f.moved {
                    if let Some(i) = ROOMS.iter().position(|q| inside((x, y), q.at)) { self.enter(i) }
                }
            }
            _ => { self.fingers.clear(); self.pressed = None; self.release(); }
        }
        if self.open && r == Room::Garage { self.wheel() }
    }

    // -------------------------------------------------------------- frame
    fn frame(&mut self) -> i32 {
        let mut m = self.model.lock().unwrap().clone();
        keep::view(&mut m);
        let dt = self.last.elapsed().as_secs_f32().min(0.05);
        self.last = Instant::now();
        self.time += dt;

        if RINGING.load(Relaxed) { self.nap = 0; self.dim = false; self.found(); return 0 }
        (self.flip_on, self.focus_on) = (m.flip, m.focus_on);
        self.wispr(&m);
        if !m.got.is_empty() { self.toast("The laptop has your picture") }
        if let Some((n, t)) = &m.clip { if *n != self.clip_seen {
            self.clip_seen = n.clone();
            match t {
                Some(t) if !t.is_empty() => { self.clip = t.clone(); self.ime |= 8; self.toast("Copied to this phone") }
                Some(_) => self.toast("Nothing copied there yet"),
                None => self.toast("That one is marked private"),
            }
        } }
        if self.reply_at.is_some() && !m.reply.is_empty() && m.reply != self.reply { self.reply = m.reply.clone(); self.reply_at = Some(Instant::now()) }
        if self.reply_at.is_some_and(|t| t.elapsed() > Duration::from_secs(20)) { self.reply_at = None }
        if m.call.is_none() || !m.online { self.call_hidden = None }
        self.call = m.call.clone().filter(|c| m.online && self.call_hidden.as_ref() != Some(c)).map(|(a, b)| (a, b, m.away));
        if self.call.is_some() { self.awake = Instant::now(); self.dim = false; self.nap = 0; self.ringing_call(); return std::mem::take(&mut self.buzz) as i32 }

        // Dark when it lies on its face, and late at night when nobody has touched it for two minutes.
        let night = (m.online || m.known) && (m.hour >= 23.0 || m.hour < 6.0) && self.awake.elapsed() > Duration::from_secs(120) && !(self.open && matches!(ROOMS[self.room].kind, Room::Desk | Room::Garage));
        self.dim = self.flipped || night;
        if self.dim { self.nap = 200; self.bedside(&m); return 32 | std::mem::take(&mut self.buzz) as i32 }


        let goal = if self.open { 1.0 } else { 0.0 };
        if self.still { self.zoom = goal } else {
            self.zoom += (goal - self.zoom) * (1.0 - (-dt * 9.0).exp());
            if (goal - self.zoom).abs() < 0.002 { self.zoom = goal }
        }
        let z = self.zoom;
        self.bubble = None;
        let ready = m.fresh;
        if ready { self.asked = None }
        let r = ROOMS[self.room].at;
        let wall = ROOMS[self.room].wall;
        if z < 1.0 {
            let s = 1.0 + (W / r.2 - 1.0) * z;
            let (cx, cy) = (r.0 + r.2 / 2.0, r.1 + r.3 / 2.0);
            let (px, py) = (W / 2.0 + (cx - W / 2.0) * z, H / 2.0 + (cy - H / 2.0) * z);
            self.g.cam = (s, W / 2.0 - px * s, H / 2.0 - py * s);
            let t = if self.still { 0.0 } else { self.time };
            self.pip.step(&m, if self.still { 10.0 } else { dt });
            house::draw(&mut self.g, &m, &self.pip, t);
            if z == 0.0 {
                let toast = self.toast.as_ref().filter(|t| t.1.elapsed() < Duration::from_secs(4)).map(|t| t.0.clone());
                let (text, opens) = if self.listen == 1 { (if self.wispr.is_some() { "Listening with Wispr".into() } else if self.heard.is_empty() { "Listening".into() } else { self.heard.clone() }, false) }
                    else if self.reply_at.is_some() && !self.reply.is_empty() { (self.reply.clone(), true) }
                    else if let Some(t) = toast { (t, false) }
                    else if ready { ("Your briefing is ready".into(), true) }
                    else if self.born.elapsed() < Duration::from_secs(7) { ("Hold me to talk".into(), false) }
                    else { (String::new(), false) };
                if !text.is_empty() { self.bubble = Some(house::bubble(&mut self.g, self.pip.top(), t, &text)); self.bubble_opens = opens; }
            }
            self.g.cam = (1.0, 0.0, 0.0);
        }
        if z > 0.45 {
            self.g.alpha = ((z - 0.45) / 0.35).min(1.0);
            self.g.rect(0.0, 0.0, W, H, wall);
            self.inside(&m, dt);
            self.g.alpha = 1.0;
        }
        // Nobody touching and nothing opening: half the frames, half the heat.
        self.nap = if self.awake.elapsed() > Duration::from_secs(6) && z == goal { 18 } else { 0 };
        std::mem::take(&mut self.buzz) as i32 | std::mem::take(&mut self.ime)
    }

    /// Someone is calling the laptop.
    fn ringing_call(&mut self) {
        let Some((who, how, away)) = self.call.clone() else { return };
        self.g.cam = (1.0, 0.0, 0.0);
        self.g.rect(0.0, 0.0, W, H, 0x2F5D50);
        house::waving(&mut self.g, if self.still { 0.0 } else { self.time });
        let mut size = 46;
        while size > 28 && self.g.width(&who, size) > W - 60.0 { size -= 6 }
        for (s, z, y, c) in [(who.as_str(), size, 328.0, CREAM), (&format!("{how}. Tap here to hide it."), 24, 358.0, 0xC9DDD2)] { let w = self.g.width(s, z); self.g.text((W - w) / 2.0, y, z, s, c) ; }
        for (x, s, c) in [(24.0, "Decline", RED), (W / 2.0 + 12.0, "Answer", GREEN)] {
            if away { continue }
            self.g.rect(x, 372.0, W / 2.0 - 36.0, 92.0, c);
            let w = self.g.width(s, 42);
            self.g.text(x + (W / 2.0 - 36.0 - w) / 2.0, 432.0, 42, s, INK);
        }
    }

    /// A dim clock for the night. It wanders a little, so nothing burns into the screen.
    fn bedside(&mut self, m: &Model) {
        self.g.cam = (1.0, 0.0, 0.0);
        self.g.rect(0.0, 0.0, W, H, 0x000000);
        if self.flipped { return }
        let min: f32 = m.clock.get(3..5).and_then(|s| s.parse().ok()).unwrap_or(0.0);
        let (dx, dy) = ((min * 0.7).sin() * 60.0, (min * 1.1).cos() * 40.0);
        let w = self.g.width(&m.clock, 130);
        self.g.text((W - w) / 2.0 + dx, 270.0 + dy, 130, &m.clock, 0x8A6420);
        let s = match m.agents.first() { Some(a) if m.online && a.state == "work" => "Claude is building", Some(a) if m.online && a.state == "wait" => "Claude needs you", _ => m.day.as_str() };
        let w = self.g.width(s, 30);
        self.g.text((W - w) / 2.0 + dx, 325.0 + dy, 30, s, 0x5E5A66);
    }

    fn found(&mut self) {
        let on = self.still || (self.time * 3.0).fract() < 0.5;
        self.g.cam = (1.0, 0.0, 0.0);
        self.g.rect(0.0, 0.0, W, H, if on { AMBER } else { INK });
        house::waving(&mut self.g, self.time);
        let c = if on { INK } else { CREAM };
        for (s, z, y) in [("Here I am", 72, 380.0), ("Tap anywhere to stop", 30, 432.0)] { let w = self.g.width(s, z); self.g.text((W - w) / 2.0, y, z, s, c); }
    }

    /// Sends the pointer and scroll at once, from the touch itself.
    fn point(&mut self) {
        let (x, y) = (self.rest.0.trunc(), self.rest.1.trunc());
        if x != 0.0 || y != 0.0 {
            self.rest.0 -= x; self.rest.1 -= y;
            self.say(format!("move\t{}\t{}", x.clamp(-400.0, 400.0), y.clamp(-400.0, 400.0)));
        }
        let s = self.scroll.trunc();
        if s.abs() >= 8.0 { self.scroll -= s; self.say(format!("scroll\t{}", s.clamp(-1200.0, 1200.0))); }
    }

    /// A new gravity reading, about 100 a second.
    fn tilt(&mut self, x: f32, y: f32, z: f32) {
        self.grav = (x, y);
        if z < -8.5 && self.flip_on {
            let since = *self.down.get_or_insert_with(Instant::now);
            if !self.flipped && since.elapsed() > Duration::from_millis(1500) {
                self.flipped = true; self.flip_began = !self.focus_on; self.buzz = true;
                if self.flip_began { keep::timer() }
            }
        } else if z > -4.0 {
            self.down = None;
            if self.flipped {
                self.flipped = false; self.awake = Instant::now(); self.buzz = true;
                if self.flip_began && self.focus_on { keep::timer() }       // picked up: paused, not lost
            }
        }
        if !self.open || ROOMS[self.room].kind != Room::Garage || RINGING.load(Relaxed) { return }
        let mut a = self.angle() - self.centre;
        if a > 180.0 { a -= 360.0 } else if a < -180.0 { a += 360.0 }
        let goal = if self.held() { (a / 45.0).clamp(-1.0, 1.0) } else { 0.0 };
        let gap = goal - self.steer;
        self.steer += gap * (0.25 + gap.abs() * 3.0).min(1.0);      // smooths a trembling hand, follows a real turn at once
        self.awake = Instant::now();
        if self.sent.elapsed() > Duration::from_millis(9) { self.wheel() }
    }
    fn wheel(&mut self) {
        self.sent = Instant::now();
        let (gas, brake) = self.pedals();
        self.say(format!("wheel\t{}\t{}\t{}\t{}", (self.steer * 100.0) as i32, gas as i32, brake as i32, self.wasd as i32));
    }

    fn pedals(&self) -> (bool, bool) {
        let on = |right: bool| self.fingers.values().any(|f| f.y > TOP && (f.x > W / 2.0) == right);
        (on(true), on(false))
    }

    fn inside(&mut self, m: &Model, dt: f32) {
        let room = &ROOMS[self.room];
        let deep = mix(room.wall, INK, 0.72);
        let held = self.held();
        let ready = m.fresh;
        let g = &mut self.g;
        // the way home: a small house, big enough to hit without looking
        let hot = self.fingers.values().any(|f| inside((f.x, f.y), HOME));
        g.rect(HOME.0, HOME.1, HOME.2, HOME.3, if hot { mix(deep, CREAM, 0.25) } else { deep });
        house::icon_home(g, HOME.0 + 20.0, HOME.1 + 16.0, CREAM);
        if !(self.keys && room.kind == Room::Desk) { g.text(106.0, 58.0, 42, match &self.writing { Some((Some(n), _)) if n == "*note" => "New note", Some((Some(_), _)) => "Change to-do", Some(_) => "New to-do", _ if self.answer => "Pip says", _ if self.reading => "Your briefing", _ => room.name }, deep); }
        if ready && self.writing.is_none() && !matches!(room.kind, Room::Desk | Room::Garage) { self.bubble = Some(house::bubble(g, (W - LEFT - 150.0, 80.0), 0.0, "Your briefing is ready")); self.bubble_opens = true; }

        match room.kind {
            Room::Desk => {
                if self.keys {
                    for (i, k) in KEYS.iter().enumerate() {
                        let on = (2..5).contains(&i) && self.mods & 1 << (i - 2) != 0;
                        let down = self.fingers.values().any(|f| f.y0 < TOP && inside((f.x, f.y), (KEY_X + i as f32 * KEY_W, 0.0, KEY_W, TOP)));
                        house::key(g, KEY_X + i as f32 * KEY_W, KEY_W - 4.0, k.0, if on { AMBER } else if down { mix(deep, CREAM, 0.25) } else { deep }, if on { INK } else { CREAM });
                    }
                    house::key(g, KEY_X + KEYS.len() as f32 * KEY_W, KEY_W - 4.0, "Hide", CREAM, INK);
                } else if self.slides.is_some() {
                    house::key(g, SPEAK_AT, 120.0, "Start", deep, CREAM); house::key(g, SLIDES_AT, 120.0, "Black", deep, CREAM); house::key(g, KEYS_AT, W - LEFT - KEYS_AT, "Done", CREAM, INK);
                } else {
                    house::key(g, SPEAK_AT, 120.0, "Speak", if self.listen == 2 { AMBER } else { deep }, if self.listen == 2 { INK } else { CREAM });
                    house::key(g, SLIDES_AT, 120.0, "Slides", deep, CREAM); house::key(g, KEYS_AT, W - LEFT - KEYS_AT, "Keyboard", deep, CREAM);
                }
                if let Some(t) = self.slides {
                    let split = W * 0.34;
                    for (x, w, s, a) in [(LEFT, split - LEFT - 4.0, "Back", "◀"), (split + 4.0, W - LEFT - split - 4.0, "Next", "▶")] {
                        let hot = self.fingers.values().any(|f| f.y0 >= TOP && f.x0 >= x && f.x0 < x + w);
                        g.rect(x, TOP, w, H - TOP - 12.0, if hot { 0x45434F } else { INK });
                        house::arrow(g, x + w / 2.0, 250.0, a, 4.0, if s == "Next" { AMBER } else { CREAM });
                        let tw = g.width(s, 42); g.text(x + (w - tw) / 2.0, 380.0, 42, s, CREAM);
                    }
                    let s = t.elapsed().as_secs(); let s = format!("{:02}:{:02}", s / 60, s % 60);
                    let tw = g.width(&s, 28); g.text(W - LEFT - tw - 16.0, H - 30.0, 28, &s, DIM);
                    return
                }
                g.rect(LEFT, TOP, COLS as f32 * CELL, H - TOP - 12.0, INK);
                for i in 0..12 { for j in 0..6 { g.rect(LEFT + 34.0 + i as f32 * 66.0, TOP + 30.0 + j as f32 * 64.0, 3.0, 3.0, 0x3A3843); } }
                for t in &mut self.trail {
                    t.2 -= dt * 2.6;
                    let s = 6.0 + (1.6 - t.2).max(0.0) * 14.0;
                    g.recta(t.0 - s / 2.0, t.1 - s / 2.0, s, s, if t.2 > 0.8 { CREAM } else { AMBER }, t.2.clamp(0.0, 1.0) * 0.8);
                }
                self.trail.retain(|t| t.2 > 0.0);
                if self.listen == 2 {
                    let s = if self.heard.is_empty() { "Listening. It types where your cursor is." } else { &self.heard };
                    let w = g.width(s, 28); g.text((W - w) / 2.0, 280.0, 28, s, AMBER);
                } else if self.fingers.is_empty() && self.trail.is_empty() && !self.keys {
                    let c = if m.online && !m.away { DIM } else { RED };
                    for (i, s) in (if m.away { ["The trackpad only works at home,", "on the same Wi-Fi as the laptop."] } else if m.online { ["Tap to click. Two fingers to scroll.", "Two-finger tap to right-click. Double-tap and hold to drag."] } else { ["The laptop isn't connected.", "It must be awake, on the same Wi-Fi."] }).iter().enumerate() {
                        let w = g.width(s, 24);
                        g.text((W - w) / 2.0, 270.0 + i as f32 * 36.0, 24, s, c);
                    }
                }
            }
            Room::Garage => {
                let (gas, brake) = { let on = |right: bool| self.fingers.values().any(|f| f.y > TOP && (f.x > W / 2.0) == right); (on(true), on(false)) };
                for (x, y, s) in [(330.0, 50.0, "Centre the wheel"), (W - 178.0, 50.0, if self.wasd { "Keys: WASD" } else { "Keys: arrows" })] {
                    let w = g.width(s, 26);
                    g.rect(x - 14.0, 12.0, w + 28.0, 60.0, deep);
                    g.text(x, y, 26, s, CREAM);
                }
                house::pedal(g, 40.0, "BRAKE", RED, brake, deep);
                house::pedal(g, W - 200.0, "GO", GREEN, gas, deep);
                house::wheel(g, W / 2.0, 282.0, 158.0, self.steer * 90.0, deep);
                if !m.online || m.away || !held { let s = if m.away { "Steering only works at home" } else if m.online { "Hold the phone up to steer" } else { "The laptop isn't connected" }; let w = g.width(s, 26); g.text((W - w) / 2.0, 470.0, 26, s, deep); }
            }
            _ => {
                let (lines, pages) = self.lines(m);
                self.page = self.page.min(pages - 1);
                self.acts = lines.iter().map(|l| l.act.clone()).collect();
                self.board.set(&lines, self.still);
                let g = &mut self.g;
                g.rect(LEFT - 9.0, TOP - 9.0, COLS as f32 * CELL + 17.0, ROWS as f32 * ROW_H + 11.0, INK);
                self.board.draw(g, dt, self.pressed);
                if self.writing.is_some() {
                    house::key(g, KEYS_AT - 150.0, 142.0, "Cancel", deep, CREAM);
                    house::key(g, KEYS_AT, W - LEFT - KEYS_AT, "Save", CREAM, INK);
                }
                if room.kind == Room::Study && self.writing.is_none() { house::key(g, NOTE_AT, 104.0, "Note", deep, CREAM); house::key(g, SCAN_AT, 104.0, "Scan", deep, CREAM); }
                let toast = self.toast.as_ref().filter(|t| t.1.elapsed() < Duration::from_secs(4));
                let end = if self.writing.is_some() { String::new() } else if let (Some(t), false) = (toast, ready) { t.0.clone() } else if ready { String::new() } else if pages > 1 { format!("Swipe for more   {}/{}", self.page + 1, pages) } else { m.clock.clone() };
                let w = g.width(&end, 26);
                g.text(W - LEFT - w, 56.0, 26, &end, deep);
            }
        }
    }
}

// ------------------------------------------------------------------ JNI. Only plain numbers cross, so no JNI crate is needed.
static APP: Mutex<Option<App>> = Mutex::new(None);
static RINGING: AtomicBool = AtomicBool::new(false);
type Link = (Arc<Mutex<Model>>, Mutex<Sender<String>>, Mutex<Sender<i32>>, Mutex<Receiver<i32>>);
static LINK: OnceLock<Link> = OnceLock::new();

/// The link outlives the screen: the background service may open it before anything is drawn.
fn wire() -> &'static Link {
    LINK.get_or_init(|| {
        let model = Arc::new(Mutex::new(Model::default()));
        let ((tx, rx), (etx, erx)) = (channel(), channel());
        link::start(model.clone(), rx, etx.clone());
        (model, Mutex::new(tx), Mutex::new(etx), Mutex::new(erx))
    })
}
fn event(e: i32) { let _ = wire().2.lock().unwrap().send(e); }

#[no_mangle]
pub extern "C" fn Java_com_deskpip_phone_Core_listen(_: *mut c_void, _: *mut c_void) { wire(); }
#[no_mangle]
pub extern "C" fn Java_com_deskpip_phone_Core_next(_: *mut c_void, _: *mut c_void) -> i32 {
    let e = wire().3.lock().unwrap().recv().unwrap_or(0);
    if e == 1 { RINGING.store(true, Relaxed) }
    e
}
#[no_mangle]
pub extern "C" fn Java_com_deskpip_phone_Core_busy(_: *mut c_void, _: *mut c_void) -> u8 { (wire().0.lock().unwrap().online || keep::counting()) as u8 }
#[no_mangle]
pub extern "C" fn Java_com_deskpip_phone_Core_hushed(_: *mut c_void, _: *mut c_void) { RINGING.store(false, Relaxed) }

#[no_mangle]
pub extern "C" fn Java_com_deskpip_phone_Core_init(_: *mut c_void, _: *mut c_void, w: i32, h: i32, still: u8) {
    let mut slot = APP.lock().unwrap();
    let g = Gfx::new(w, h);
    let size = (w as f32, h as f32);
    if let Some(a) = slot.as_mut() { a.g = g; a.size = size; a.still = still != 0; return }
    let (model, tx) = (wire().0.clone(), wire().1.lock().unwrap().clone());
    let now = Instant::now();
    *slot = Some(App {
        g, model, tx, still: still != 0, size, time: 0.0, last: now, awake: now, room: 0, open: false, zoom: 0.0, board: Board::new(), acts: vec![], page: 0,
        pip: house::Pip::new(), fingers: HashMap::new(), pressed: None, buzz: false, rest: (0.0, 0.0), scroll: 0.0, most: 0, drag: false, tapped: None,
        trail: vec![], grav: (9.8, 0.0), centre: 0.0, steer: 0.0, wasd: false, sent: now, keys: false, mods: 0, ime: 0, reading: false, writing: None, asked: None, bubble: None, bubble_opens: false, nap: 0, listen: 0, heard: String::new(), wispr: None, wispr_on: false, inbox: String::new(), reply: String::new(), reply_at: None, answer: false, toast: None, clip: String::new(), clip_seen: String::new(), slides: None, call: None, call_hidden: None, dim: false, deaf: false, down: None, flipped: false, flip_began: false, flip_on: false, focus_on: false, born: now,
    });
}
#[no_mangle]
pub extern "C" fn Java_com_deskpip_phone_Core_frame(_: *mut c_void, _: *mut c_void) -> i32 {
    // Built under the lock, drawn and rested outside it: a touch must never wait for the screen.
    let Some((out, batch, nap)) = APP.lock().unwrap().as_mut().map(|a| (a.frame(), a.g.take(), a.nap)) else { return 0 };
    batch.draw();
    if nap > 0 { std::thread::sleep(Duration::from_millis(nap)) }
    out
}
#[no_mangle]
pub extern "C" fn Java_com_deskpip_phone_Core_type(_: *mut c_void, _: *mut c_void, c: i32) {
    if let (Some(a), Some(c)) = (APP.lock().unwrap().as_mut(), char::from_u32(c as u32)) { a.typed(c) }
}
#[no_mangle]
pub extern "C" fn Java_com_deskpip_phone_Core_typed(_: *mut c_void, _: *mut c_void) {
    if let Some(a) = APP.lock().unwrap().as_mut() { a.keys = false; a.mods = 0; a.writing = None; }
}
#[no_mangle]
pub extern "C" fn Java_com_deskpip_phone_Core_touch(_: *mut c_void, _: *mut c_void, kind: i32, id: i32, x: f32, y: f32) {
    if let Some(a) = APP.lock().unwrap().as_mut() { a.touch(kind, id, x, y) }
}
#[no_mangle]
pub extern "C" fn Java_com_deskpip_phone_Core_tilt(_: *mut c_void, _: *mut c_void, x: f32, y: f32, z: f32) { if let Some(a) = APP.lock().unwrap().as_mut() { a.tilt(x, y, z) } }
#[no_mangle]
pub extern "C" fn Java_com_deskpip_phone_Core_clip(_: *mut c_void, _: *mut c_void, i: i32) -> i32 { APP.lock().unwrap().as_ref().and_then(|a| a.clip.chars().nth(i as usize)).map_or(-1, |c| c as i32) }
#[no_mangle]
pub extern "C" fn Java_com_deskpip_phone_Core_text(_: *mut c_void, _: *mut c_void, what: i32, c: i32) { if let Some(a) = APP.lock().unwrap().as_mut() { a.receive(what, char::from_u32(c as u32)) } }
#[no_mangle]
pub extern "C" fn Java_com_deskpip_phone_Core_back(_: *mut c_void, _: *mut c_void) -> u8 {
    APP.lock().unwrap().as_mut().map_or(0, |a| { let was = a.open; if was { a.leave() } was as u8 })
}
/// 16 kHz sound from Android's recorder, in a direct ByteBuffer.
#[no_mangle]
pub extern "C" fn Java_com_deskpip_phone_Core_sound(env: *mut *const [*const c_void; 232], _: *mut c_void, buf: *mut c_void, n: i32) {
    // JNI's function table: 230 is GetDirectBufferAddress, 231 GetDirectBufferCapacity
    let (at, room) = unsafe {
        let address: extern "C" fn(*mut *const [*const c_void; 232], *mut c_void) -> *const u8 = std::mem::transmute((**env)[230]);
        let capacity: extern "C" fn(*mut *const [*const c_void; 232], *mut c_void) -> i64 = std::mem::transmute((**env)[231]);
        (address(env, buf), capacity(env, buf))
    };
    if at.is_null() || n <= 0 || n as i64 > room { return }
    let line = format!("pcm\t{}", scan::base64(unsafe { std::slice::from_raw_parts(at, n as usize) }));
    if let Some(a) = APP.lock().unwrap().as_ref() { if a.wispr.is_some() { a.say(line) } }
}
