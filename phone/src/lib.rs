//! Pip's house on a phone. The house is home; tapping a room flies in and its departure board takes over.
mod away;
mod gfx;
mod house;
mod keep;
mod link;
mod scan;
mod aim;
mod sound;
mod signal;

use gfx::{mix, Gfx, H, W};
use house::{Room, ROOMS};
use keep::Drive;
use link::Model;
use std::collections::HashMap;
use std::ffi::c_void;
use std::sync::atomic::{AtomicBool, AtomicU32, Ordering::Relaxed};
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
/// A voice message from the first word to the answer. Nothing ends it but the user, the laptop leaving, or two minutes.
enum Stage { Hear, Finish(Instant), Send(Instant), Over(&'static str, String, u32, Instant) }
struct Talk {
    to: u8,                     // 1 to Pip, 2 to type on the laptop, 3 to Claude
    at: Instant, stage: Stage,
    words: String,              // finished sentences from the phone's own speech service
    again: Option<Instant>,     // it stops after each sentence, so it is started again
    wispr: Option<Instant>, on: bool,       // the voice goes to Wispr on the laptop since then, and the laptop is listening
    said: i32, turn: i32,       // the laptop's last message number and question before this one
    busy: bool,                 // Pip is still at it
}
static LEVEL: AtomicU32 = AtomicU32::new(0);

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
    drive: Drive,
    setup: bool,                        // things in the Garage can be dragged
    grab: Option<(i32, usize, f32, f32)>,
    spin: Option<(i32, f32)>,           // the finger on the wheel, and where it was
    turned: f32,
    sent: Instant,
    // air mouse, held upright
    air: bool,
    lean: bool,
    up: [f32; 3],
    flat: Option<f32>,
    aim: aim::Aim, sensed: [Instant; 2], sure: i32,        // sure: how far Android trusts the compass, 0 to 3
    recent: Vec<(Instant, f32, f32)>,       // the last moment of pointing: a finger landing on a button shakes the phone, so that much is taken back
    nudge: (f32, f32), haul: bool,
    felt: Instant,
    click: [Option<i32>; 2],
    clicked: Instant,
    // the laptop's sound
    ear: bool,
    trouble: Option<i32>, wants: Option<i32>,
    look: Option<Instant>,
    // Claude on the laptop
    sig: signal::Desk,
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
    talk: Option<Talk>,
    heard: String,
    wave: Vec<f32>,
    inbox: String,
    reply: String,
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

const ASKED: &str = "Sent to Pip";
const MODS: [&str; 3] = ["ctrl", "alt", "win"];
const KEYS: [(&str, &str); 9] = [("Esc", "esc"), ("Tab", "tab"), ("Ctrl", ""), ("Alt", ""), ("Win", ""), ("◀", "left"), ("▲", "up"), ("▼", "down"), ("▶", "right")];
const KEY_X: f32 = 98.0;
const KEY_W: f32 = 74.0;
const KEYS_AT: f32 = 690.0;
const SLIDES_AT: f32 = 562.0;
const SPEAK_AT: f32 = 434.0;
const AIR_AT: f32 = 306.0;
const TALK: (f32, f32, f32, f32) = (744.0, 6.0, 104.0, 68.0);
const SEND_Y: f32 = 360.0;
const SETUP: [(f32, f32); 6] = [(98.0, 138.0), (240.0, 172.0), (416.0, 112.0), (532.0, 100.0), (636.0, 100.0), (740.0, 106.0)];
const PAD_Y: (f32, f32) = (92.0, 566.0);
const RANGES: [i32; 5] = [20, 26, 34, 45, 60];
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
        self.room = room; self.reading = false; self.answer = false; self.ear = false; self.setup = false; self.open = true; self.page = 0; self.board = Board::new(); self.buzz = true;
        self.look = None; self.sig = Default::default(); self.spin = None; self.turned = 0.0; self.drive = keep::drive();
        self.centre = if self.held() { self.angle() } else { 0.0 }; self.steer = 0.0;
    }
    fn leave(&mut self) {
        if self.keys { self.toggle_keys(); }
        self.stop_writing();
        self.slides = None;
        self.cancel();
        self.fly(false);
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
        if id.as_deref() == Some("*claude") { let t = t.clone(); self.stop_writing(); return self.claude(&t) }
        if id.as_deref() == Some("*note") { keep::note(t); if !t.trim().is_empty() { self.toast("Note saved") } } else { keep::write(id.as_deref(), t) }
        self.stop_writing();
    }
    fn toast(&mut self, s: &str) { self.toast = Some((s.into(), Instant::now())) }

    /// Starts a voice message. It runs until the user taps Send or Throw away.
    fn listen(&mut self, to: u8) {
        self.buzz = true; self.heard.clear(); self.reply.clear(); self.wave.clear();
        let (near, wispr, lent, said, turn) = {        // for Claude the phone listens by itself: Wispr writes to Pip or the cursor only
            let m = self.model.lock().unwrap(); (m.online && !m.away && !m.locked, m.wispr && to != 3, m.earmic, m.said.0, m.turn) };
        let now = Instant::now();
        self.talk = Some(Talk { to, at: now, stage: Stage::Hear, words: String::new(), again: None, wispr: (near && wispr).then_some(now), on: false, said, turn, busy: true });
        if lent && near { return self.over("Microphone in use", "A call on the laptop has it. Take it back in the Den.", AMBER) }
        if near && wispr { self.ime |= 512; self.say(format!("mic\t{to}")) } else { self.ime |= 64 }
    }
    fn over(&mut self, big: &'static str, small: &str, c: u32) {
        self.buzz = true;
        if let Some(t) = &mut self.talk { t.stage = Stage::Over(big, small.into(), c, Instant::now()) }
    }
    fn cancel(&mut self) {
        let Some(t) = self.talk.take() else { return };
        self.buzz = true;
        if !matches!(t.stage, Stage::Hear | Stage::Finish(_)) { return }
        if t.wispr.is_some() { self.ime |= 1024; self.say("mic\t-1".into()) } else { self.ime |= 8192 }
    }
    /// The user is done speaking.
    fn finish(&mut self) {
        let Some(t) = &mut self.talk else { return };
        if !matches!(t.stage, Stage::Hear) { return }
        self.buzz = true;
        if t.wispr.is_some() { t.stage = Stage::Send(Instant::now()); self.ime |= 1024; self.say("mic\t0".into()) }
        else { t.stage = Stage::Finish(Instant::now()); self.ime |= 128 }
    }
    /// Sends what the phone's own speech service heard.
    fn deliver(&mut self) {
        let Some(t) = &mut self.talk else { return };
        let (to, text) = (t.to, format!("{} {}", t.words, self.heard).trim().chars().take(1000).collect::<String>());
        if text.is_empty() { return self.over("Nothing heard", "Nothing was sent. Try again, closer to the phone.", AMBER) }
        let near = { let m = self.model.lock().unwrap(); m.online && !m.away && !m.locked };
        self.heard = text.clone();
        if to == 3 && self.model.lock().unwrap().online { self.talk = None; return self.claude(&text) }
        match (near, to) {
            (true, 2) => { self.say(format!("text\t{text} ")); self.over("Typed on the laptop", &text, GREEN) }
            (true, _) => { t.stage = Stage::Send(Instant::now()); self.say(format!("say\t{text}")) }
            _ => { keep::note(&text); self.over("Kept as a note", "The laptop can't be reached. The words go to your notes when it's back.", AMBER) }
        }
    }
    /// Follows a voice message along, so its end is always shown.
    fn follow(&mut self, m: &Model) {
        let Some(t) = &mut self.talk else { return };
        self.awake = Instant::now();
        let near = m.online && !m.away && !m.locked;
        match &t.stage {
            Stage::Hear => if let Some(s) = t.wispr {
                if !near { self.ime |= 1024; return self.over("Not sent", "The laptop went away while you spoke.", RED) }
                if m.mic { t.on = true }
                else if t.on { self.finish() }          // two minutes are up
                else if s.elapsed() > Duration::from_secs(3) { t.wispr = None; t.at = Instant::now(); self.ime |= 1024 | 64; self.say("mic\t-1".into()) }
            } else if t.again.is_some_and(|a| a.elapsed() > Duration::from_millis(250)) { t.again = None; self.ime |= 64 },
            Stage::Finish(s) => if s.elapsed() > Duration::from_millis(2500) { self.deliver() },
            Stage::Send(s) => {
                let s = s.elapsed().as_secs();
                if m.said.0 != t.said { match (m.said.1, t.to) {
                    (1, 2) => self.over("Typed on the laptop", "It went where the cursor is.", GREEN),
                    (1, _) => self.over(ASKED, "", GREEN),
                    (2, _) => self.over("Nothing heard", "Nothing was sent. Try again, closer to the phone.", AMBER),
                    _ => self.over("Not sent", "Wispr didn't answer. Try again: the phone will listen by itself.", RED),
                } } else if !m.online { self.over("Maybe not sent", "The laptop went away before it answered.", RED) }
                else if s > 70 { self.over("Not sent", "The laptop didn't answer.", RED) }
            }
            Stage::Over(big, _, _, s) => {
                let (mut since, asked) = (*s, *big == ASKED);
                if asked && m.turn != t.turn {
                    if m.reply != self.reply || t.busy && !m.thinking { self.reply = m.reply.clone(); since = Instant::now() }     // time to read starts now
                    t.busy = m.thinking;
                }
                let stay = if !asked { 6 } else if t.busy { 200 } else if self.reply.is_empty() { 6 } else { 60 };
                if let Stage::Over(_, _, _, s) = &mut t.stage { *s = since }
                if since.elapsed().as_secs() > stay || asked && !m.online { self.talk = None }
            }
        }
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
            6 => self.cancel(),             // the app left the screen
            _ => {
                let Some(k) = &mut self.talk else { return };
                if k.wispr.is_some() { if matches!(k.stage, Stage::Hear) { self.say("mic\t-1".into()); self.over("Microphone busy", "Another app is using it. Nothing was sent.", RED) } return }
                let t = if what == 2 { t } else { std::mem::take(&mut self.heard) };
                if !t.is_empty() { k.words = format!("{} {t}", k.words).trim().into() }
                self.heard.clear();
                match k.stage {
                    Stage::Finish(_) => self.deliver(),
                    Stage::Hear if what == 5 => {
                        let kept = !k.words.is_empty();
                        if kept { keep::note(&k.words) }
                        self.over("Can't listen now", if kept { "The speech service stopped. Your words are kept as a note." } else { "The phone's speech service isn't working. It needs the internet." }, RED)
                    }
                    Stage::Hear if k.at.elapsed() < Duration::from_secs(120) => k.again = Some(Instant::now()),
                    Stage::Hear => self.deliver(),
                    _ => {}
                }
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
            ["line", id] => {
                let m = self.model.lock().unwrap().clone();
                self.sig.line = if id.starts_with('+') { m.signals.yards.iter().find(|y| id[1..] == y.0).map(|y| (id.into(), String::new(), y.1.clone(), false)) }
                    else { m.signals.lines.iter().find(|l| l.id == id).map(|l| (id.into(), l.title.clone(), l.project.clone(), l.open)) };
                self.sig.page = 0; self.look = None;
            }
            ["sounds"] => { self.ear = true; self.page = 0; self.board = Board::new() }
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
            match c { '\u{8}' => { t.pop(); } '\n' => self.save_writing(), c if c.is_control() => {} c => if t.chars().count() < if matches!(id.as_deref(), Some("*note" | "*claude")) { keep::NOTE } else { keep::LONGEST } - 1 { t.push(c) } }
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
            return (vec![if t.is_empty() { l(fit(if id.as_deref() == Some("*note") { "Type your note" } else if id.as_deref() == Some("*claude") { "Type to Claude" } else { "Type your to-do" }, COLS), vec![(0, DIM)], None) } else { l(fit(&shown, COLS), vec![(0, CREAM)], None) }], 1)
        }
        if !m.online && matches!(ROOMS[self.room].kind, Room::Workshop | Room::Roof | Room::Signals) { return (note("Looking for your laptop", &if m.seen.is_empty() { "It must be awake and online".into() } else { format!("Last seen {}, awake and online", m.seen) }), 1) }
        let all: Vec<Line> = match ROOMS[self.room].kind {
            Room::Workshop if m.agents.is_empty() && m.jobs.is_empty() => note("Nothing running", "Claude, Codex, chats, servers, builds"),
            Room::Workshop => m.agents.iter().map(|a| {
                let (s, c) = house::agent_word(&a.state);
                let age = if a.mins < 1 { "NOW".into() } else if a.mins < 60 { format!("{} MIN", a.mins) } else { format!("{} HR", a.mins / 60) };
                l(format!("{} {:<10}{:>7}", fit(&a.name, 18), s, age), vec![(0, CREAM), (19, c), (29, DIM)], None)
            }).chain(m.jobs.iter().map(|j| l(format!("{} {:<10}{:>7}", fit(&j.0, 18), fit(&j.1, 10), fit(&j.3, 7).trim()), vec![(0, CREAM), (19, [DIM, AMBER, GREEN][j.2.clamp(0, 2) as usize]), (29, DIM)], None))).collect(),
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
            Room::Den if self.ear => {
                let here = m.sounds.iter().any(|s| s.2);
                let mut v: Vec<Line> = m.sounds.iter().map(|s| l(format!("{} {:>12}", fit(&s.1, 23), if s.2 { "SEND BACK" } else { "BRING HERE" }), vec![(0, if s.2 { GREEN } else { CREAM }), (24, AMBER)], Some(if s.2 { "ear".into() } else { format!("ear\t{}", s.0) }))).collect();
                if !m.online || m.away || m.locked { return (note("Sound", if m.locked { "Unlock the laptop first" } else { "Only at home, with the laptop on" }), 1) }
                if v.is_empty() { v = note("Nothing is playing", "Start a song or a call on the laptop") }
                v.push(Line::default());
                v.push(l(format!("{:<20}{:>16}", "MICROPHONE FOR CALLS", if m.earmic { "THIS PHONE" } else { "LAPTOP" }), vec![(0, DIM), (20, if m.earmic { RED } else { AMBER })], Some(format!("earmic\t{}", !m.earmic as i32))));
                v.push(l(fit(if here { "Volume: this phone's side keys" } else { "Earphones: plug them in here" }, COLS), vec![(0, DIM)], None));
                v
            }
            Room::Den => {
                let (s, c) = if m.focus_on { ("PAUSE", AMBER) } else if m.focus_active { ("RESUME", GREEN) } else { ("START", GREEN) };
                let mut v = vec![l(format!("{:<8}{:<18}{:>10}", "FOCUS", m.focus, s), vec![(0, DIM), (8, CREAM), (26, c)], Some("timer".into())),
                    l(format!("{:<26}{:>10}", "FACE DOWN STARTS IT", if m.flip { "ON" } else { "OFF" }), vec![(0, DIM), (26, if m.flip { GREEN } else { AMBER })], Some("flip".into())),
                    if !m.online || m.away || m.locked { Line::default() } else {
                        let here = m.sounds.iter().find(|s| s.2);
                        l(format!("{:<8}{} {:>10}", "SOUND", fit(here.map_or("On the laptop", |s| &s.1), 17), if here.is_some() { "SEND BACK" } else { "BRING HERE" }), vec![(0, DIM), (8, if here.is_some() { GREEN } else { CREAM }), (26, AMBER)], Some("sounds".into()))
                    }];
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
            Room::Signals => {
                let s = &m.signals;
                match s.door {
                    _ if s.state.is_empty() => note("Switched off on the laptop", "Pip, Settings, Use Claude from phone"),
                    2 => note("Set a PIN on the laptop first", "Right-click Pip, then Settings"),
                    3 => note("Too many wrong PINs", "Unlock the laptop at home to go on"),
                    _ if s.lines.is_empty() => note("Looking for your chats", "Claude Code on the laptop"),
                    _ => {
                        let age = |n: i32| if n < 60 { format!("{n} MIN") } else if n < 1440 { format!("{} HR", n / 60) } else { format!("{} D", n / 1440) };
                        let mut v: Vec<Line> = s.lines.iter().map(|k| l(format!("{} {:>7}", fit(&k.title, 28), if k.open { "OPEN".into() } else { age(k.mins) }), vec![(0, CREAM), (29, if k.open { AMBER } else { DIM })], Some(format!("line\t{}", k.id)))).collect();
                        v.extend(s.yards.iter().map(|y| l(format!("{:<9}{}", "NEW CHAT", fit(&y.1, 27)), vec![(0, GREEN), (9, CREAM)], Some(format!("line\t+{}", y.0)))));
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
        if let Some(t) = &self.talk {
            if kind != 2 { return }
            self.fingers.clear(); self.pressed = None;
            match t.stage {
                Stage::Hear if y > SEND_Y => if x < 300.0 { self.cancel() } else { self.finish() },
                Stage::Over(..) => {
                    self.talk = None; self.buzz = true;
                    if self.reply.chars().count() > 200 { self.read(); self.answer = true }
                }
                _ => {}
            }
            return
        }
        let r = ROOMS[self.room].kind;
        if self.open && self.air { return self.air_touch(kind, id, H - y, x) }
        if self.open && r == Room::Garage && kind != 3 && !inside(self.fingers.get(&id).map_or((x, y), |f| (f.x0, f.y0)), HOME) { return self.garage(kind, id, x, y) }
        if self.open && r == Room::Signals {
            if kind == 3 { self.sig.grab = None }
            else if self.signals() != signal::View::Board && !inside(self.fingers.get(&id).map_or((x, y), |f| (f.x0, f.y0)), HOME) { return self.signal_touch(kind, id, x, y) }
        }
        let pad = self.open && r == Room::Desk;
        if kind == 2 && self.bubble.is_some_and(|b| inside((x, y), b)) && self.fingers.get(&id).is_some_and(|f| !f.moved && inside((f.x0, f.y0), self.bubble.unwrap())) {
            self.fingers.clear(); self.pressed = None;
            if !self.bubble_opens { return }
            self.read();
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
                        if x > KEYS_AT { self.toggle_keys(); self.buzz = true } else if x > SLIDES_AT { self.slides = Some(Instant::now()); self.buzz = true } else if x > SPEAK_AT { self.listen(2) } else if x > AIR_AT { self.fly(true) }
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
                } else if !f.moved && inside((x, y), TALK) { self.listen(1);
                } else if !f.moved && f.at.elapsed() > Duration::from_millis(400) && { let p = self.pip.top();   // held: he walks about, so a tap meant for a room must not open the microphone
                    inside((x, y), (p.0 - 36.0, p.1, 72.0, 76.0)) } {
                    self.listen(1);
                } else if !f.moved {
                    if let Some(i) = ROOMS.iter().position(|q| inside((x, y), q.at)) { self.enter(i) }
                }
            }
            _ => { self.fingers.clear(); self.pressed = None; self.release(); self.spin = None; self.grab = None; if self.open && r == Room::Garage { self.wheel() } }
        }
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
        self.follow(&m);
        if !m.got.is_empty() { self.toast("The laptop has your picture") }
        if let Some((n, t)) = &m.clip { if *n != self.clip_seen {
            self.clip_seen = n.clone();
            match t {
                Some(t) if !t.is_empty() => { self.clip = t.clone(); self.ime |= 8; self.toast("Copied to this phone") }
                Some(_) => self.toast("Nothing copied there yet"),
                None => self.toast("That one is marked private"),
            }
        } }
        if self.trouble.is_some_and(|t| t != m.eartrouble) && m.eartrouble > 0 { self.toast("Windows refused, sound stays there") }
        if self.wants.is_some_and(|t| t != m.earclick.0) && m.earclick.0 > 0 { self.toast(&format!("On the laptop, click Pip's button on {}", m.earclick.1)) }
        if m.online { self.trouble = Some(m.eartrouble); self.wants = Some(m.earclick.0) }
        let show = match ROOMS[self.room].kind { Room::Workshop => "shop", Room::Den => "den", _ => "" };
        if self.open && !show.is_empty() && m.online && !m.away && self.look.map_or(true, |t| t.elapsed() > Duration::from_secs(2)) { self.look = Some(Instant::now()); self.say(format!("look\t{show}")) }
        if self.open && ROOMS[self.room].kind == Room::Signals && m.online && m.signals.door == 0 && self.look.map_or(true, |t| t.elapsed() > Duration::from_secs(4)) {
            self.look = Some(Instant::now());
            self.say(format!("box\tlook\t{}", self.sig.line.as_ref().map_or("", |l| &l.0)))
        }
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
            let hot = z == 0.0 && self.fingers.values().any(|f| inside((f.x, f.y), TALK));
            self.g.rect(TALK.0, TALK.1, TALK.2, TALK.3, if hot { AMBER } else { INK });
            house::icon_mic(&mut self.g, TALK.0 + 12.0, TALK.1 + 17.0, if hot { INK } else { AMBER });
            self.g.text(TALK.0 + 44.0, TALK.1 + 44.0, 28, "Talk", if hot { INK } else { CREAM });
            if z == 0.0 {
                let toast = self.toast.as_ref().filter(|t| t.1.elapsed() < Duration::from_secs(4)).map(|t| t.0.clone());
                let (text, opens) = if let Some(t) = toast { (t, false) }
                    else if ready { ("Your briefing is ready".into(), true) }
                    else if self.born.elapsed() < Duration::from_secs(7) { ("Tap Talk to speak to me".into(), false) }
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
        if self.talk.is_some() { self.talking(); self.nap = 0; return std::mem::take(&mut self.buzz) as i32 | std::mem::take(&mut self.ime) }
        // Nobody touching and nothing opening: half the frames, half the heat.
        self.nap = if self.awake.elapsed() > Duration::from_secs(6) && z == goal { 18 } else { 0 };
        std::mem::take(&mut self.buzz) as i32 | std::mem::take(&mut self.ime)
    }

    /// The voice message, over everything else.
    fn talking(&mut self) {
        let Some(t) = &self.talk else { return };
        let g = &mut self.g;
        g.recta(0.0, 0.0, W, H, INK, 0.97);
        let mid = |g: &mut Gfx, y: f32, z: u16, s: &str, c: u32| { let w = g.width(s, z); g.text((W - w) / 2.0, y, z, s, c); };
        let fold = |g: &mut Gfx, s: &str, y: f32, n: usize, end: bool, c: u32| {
            let rows = wrap(s, 58);
            let skip = if end { rows.len().saturating_sub(n) } else { 0 };
            for (i, r) in rows.iter().skip(skip).take(n).enumerate() { mid(g, y + i as f32 * 36.0, 30, r, c) }
        };
        g.text(30.0, 50.0, 30, if t.to == 1 { "To Pip" } else if t.to == 3 { "To Claude" } else { "To the laptop, where the cursor is" }, DIM);
        match &t.stage {
            Stage::Hear => {
                let s = t.at.elapsed().as_secs(); let s = format!("{}:{:02}", s / 60, s % 60);
                let w = g.width(&s, 30); g.text(W - 30.0 - w, 50.0, 30, &s, DIM);
                let ready = t.wispr.is_none() || t.on;
                mid(g, 128.0, 60, if ready { "Listening" } else { "One moment" }, if ready { AMBER } else { DIM });
                self.wave.push(if ready { LEVEL.load(Relaxed) as f32 / 100.0 } else { 0.0 });
                if self.wave.len() > 48 { self.wave.remove(0); }
                for (i, v) in self.wave.iter().enumerate() { let h = 6.0 + v * 70.0; g.rect(W / 2.0 - 336.0 + i as f32 * 14.0, 196.0 - h / 2.0, 9.0, h, AMBER) }
                let words = format!("{} {}", t.words, self.heard);
                if words.trim().is_empty() { mid(g, 290.0, 26, "Pause as long as you like. It goes when you tap Send.", DIM) } else { fold(g, &words, 270.0, 2, true, CREAM) }
                for (x, w, s, bg, fg) in [(24.0, 262.0, "Throw away", 0x45434F, CREAM), (300.0, W - 324.0, "Send", GREEN, INK)] {
                    g.rect(x, SEND_Y + 10.0, w, H - SEND_Y - 30.0, bg);
                    let tw = g.width(s, 42); g.text(x + (w - tw) / 2.0, SEND_Y + 74.0, 42, s, fg);
                }
            }
            Stage::Finish(_) | Stage::Send(_) => {
                mid(g, 210.0, 60, "Sending", AMBER);
                let dots = (self.time * 3.0) as usize % 4;
                for i in 0..3 { g.rect(W / 2.0 - 34.0 + i as f32 * 28.0, 244.0, 12.0, 12.0, if i < dots || self.still { AMBER } else { 0x45434F }) }
                fold(g, &self.heard, 320.0, 3, false, CREAM);
            }
            Stage::Over(big, small, c, _) => {
                let said = *big == ASKED;
                let (big, c) = if !said { (*big, *c) } else if t.busy { ("Pip is thinking", AMBER) } else if self.reply.is_empty() { ("Done", GREEN) } else { ("Pip says", GREEN) };
                mid(g, 130.0, 60, big, c);
                if !self.reply.is_empty() { fold(g, &self.reply, 200.0, 5, false, CREAM) }
                else if said { fold(g, &self.heard, 200.0, 3, false, CREAM); mid(g, 340.0, 26, if t.busy { "The answer comes here. Tap to stop waiting." } else { "Look at the laptop." }, DIM) }
                else { fold(g, small, 210.0, 4, false, CREAM) }
                if !(said && t.busy && self.reply.is_empty()) { mid(g, 440.0, 26, if self.reply.chars().count() > 200 { "Tap to read it all" } else { "Tap to close" }, DIM) }
            }
        }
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
        let s = match m.agents.first() { _ if m.online && m.signals.state == "held" => "Claude needs you", Some(a) if m.online && a.state == "work" => "Claude is building", Some(a) if m.online && a.state == "wait" => "Claude needs you", _ => m.day.as_str() };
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
        for (u, v) in self.up.iter_mut().zip([x, y, z]) { *u += (v - *u) * 0.2 }
        if self.air && self.open { if self.lean { self.leaning() } else { self.pointing(false, [x, y, z]) } return }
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
        if self.setup { return }
        let goal = if self.drive.touch {
            if self.spin.is_none() { self.turned *= 0.88 }          // let go, and it swings back
            self.turned / self.lock()
        } else if self.held() { (a / self.drive.range as f32).clamp(-1.0, 1.0) } else { 0.0 };
        let gap = goal - self.steer;
        self.steer += gap * (0.25 + gap.abs() * 3.0).min(1.0);      // smooths a trembling hand, follows a real turn at once
        self.awake = Instant::now();
        if self.sent.elapsed() > Duration::from_millis(9) { self.wheel() }
    }
    fn wheel(&mut self) {
        self.sent = Instant::now();
        let [_, brake, gas, hand] = self.pedals();
        self.say(format!("wheel\t{}\t{}\t{}\t{}\t{}", if self.setup { 0 } else { (self.steer * 100.0) as i32 }, gas as i32, brake as i32, self.drive.wasd as i32, hand as i32));
    }
    /// How far the wheel on the screen turns for full lock, in degrees.
    fn lock(&self) -> f32 { 90.0 * self.drive.range as f32 / 34.0 }

    /// Wheel, brake, go, handbrake. A handbrake that is off has no size.
    fn boxes(&self) -> [(f32, f32, f32, f32); 4] {
        let d = &self.drive;
        let size = [(316.0, 316.0), (160.0, if d.hand { 196.0 } else { 318.0 }), (160.0, 318.0), if d.hand { (160.0, 108.0) } else { (0.0, 0.0) }];
        std::array::from_fn(|i| (d.at[i].0 - size[i].0 / 2.0, d.at[i].1 - size[i].1 / 2.0, size[i].0, size[i].1))
    }
    /// What the fingers press. A finger beside the pedals counts for the nearest one, so nobody has to look down.
    fn pedals(&self) -> [bool; 4] {
        let (mut on, b) = ([false; 4], self.boxes());
        if self.setup { return on }
        for (id, f) in &self.fingers {
            if f.y0 < TOP || self.spin.is_some_and(|s| s.0 == *id) { continue }
            let far = |r: &(f32, f32, f32, f32)| (f.x - f.x.clamp(r.0, r.0 + r.2)).hypot(f.y - f.y.clamp(r.1, r.1 + r.3));
            if let Some(i) = (1..4).filter(|i| b[*i].2 > 0.0).min_by(|i, j| far(&b[*i]).total_cmp(&far(&b[*j]))) { on[i] = true }
        }
        on
    }

    fn garage(&mut self, kind: i32, id: i32, x: f32, y: f32) {
        let now = Instant::now();
        let c = self.drive.at[0];
        let (angle, far) = ((y - c.1).atan2(x - c.0).to_degrees(), (x - c.0).hypot(y - c.1));
        match kind {
            0 => {
                self.fingers.insert(id, Finger { x, y, x0: x, y0: y, at: now, last: now, speed: 0.0, moving: false, moved: false });
                if y < TOP { return }
                if self.setup {
                    let b = self.boxes();
                    if let Some(i) = [3, 1, 2, 0].into_iter().find(|i| inside((x, y), b[*i])) { self.grab = Some((id, i, self.drive.at[i].0 - x, self.drive.at[i].1 - y)); self.buzz = true }
                } else if self.drive.touch && self.spin.is_none() && far < 185.0 { self.spin = Some((id, angle)) }
            }
            1 => {
                let Some(f) = self.fingers.get_mut(&id) else { return };
                f.x = x; f.y = y;
                f.moved |= (x - f.x0).hypot(y - f.y0) > 10.0;
                if let Some((g, i, dx, dy)) = self.grab { if g == id {
                    let b = self.boxes()[i];
                    self.drive.at[i] = ((x + dx).clamp(b.2 / 2.0, W - b.2 / 2.0), (y + dy).clamp((TOP + b.3 / 2.0).min(H - b.3 / 2.0), H - b.3 / 2.0));
                } }
                if let Some((s, was)) = self.spin { if s == id && far > 30.0 {
                    let d = (angle - was + 540.0).rem_euclid(360.0) - 180.0;
                    self.turned = (self.turned + d).clamp(-self.lock(), self.lock());
                    self.spin = Some((id, angle));
                } }
            }
            _ => {
                let Some(f) = self.fingers.remove(&id) else { return };
                if self.spin.is_some_and(|s| s.0 == id) { self.spin = None }
                if self.grab.is_some_and(|g| g.0 == id) { self.grab = None; keep::set_drive(&self.drive) }
                if !f.moved && f.y0 < TOP {
                    self.buzz = true;
                    let d = &mut self.drive;
                    if self.setup {
                        match SETUP.iter().position(|k| x >= k.0 && x < k.0 + k.1) {
                            Some(0) => d.touch = !d.touch,
                            Some(1) => { d.hand = !d.hand; let home = Drive::default().at; d.at[3] = home[3]; d.at[1] = if d.hand { (home[1].0, 350.0) } else { home[1] } }
                            Some(2) => d.range = RANGES[(RANGES.iter().position(|r| *r == d.range).unwrap_or(1) + RANGES.len() - 1) % RANGES.len()],
                            Some(3) => d.wasd = !d.wasd,
                            Some(4) => *d = Drive::default(),
                            Some(_) => self.setup = false,
                            None => {}
                        }
                        keep::set_drive(&self.drive);
                    } else if x > W - 170.0 { self.setup = true; self.spin = None }
                    else if x > 300.0 && !d.touch { self.centre = self.angle() }
                }
            }
        }
        self.wheel()
    }

    // -------------------------------------------------------------- the signal box
    fn signals(&self) -> signal::View {
        let m = self.model.lock().unwrap();
        if !m.online || self.writing.is_some() { signal::View::Board } else { signal::view(&m.signals, &self.sig) }
    }
    /// Words for Claude: the chat on the screen, or the one that just finished.
    fn claude(&mut self, t: &str) {
        let run = { let m = self.model.lock().unwrap(); (m.signals.state != "idle").then(|| m.signals.id.clone()) };
        let Some(to) = run.or(self.sig.line.as_ref().map(|l| l.0.clone())).filter(|i| !i.is_empty()) else { return };
        if t.trim().is_empty() { return }
        self.say(format!("box\tgo\t{to}\t{}", link::escape(t)));
        self.sig.page = 0; self.toast("Sent to Claude");
    }
    fn signal_touch(&mut self, kind: i32, id: i32, x: f32, y: f32) {
        use signal::*;
        let (v, now) = (self.signals(), Instant::now());
        let ask = self.model.lock().unwrap().signals.ask.clone();
        let n = ask.as_ref().map_or(0, |a| a.n);
        match kind {
            0 => {
                self.fingers.insert(id, Finger { x, y, x0: x, y0: y, at: now, last: now, speed: 0.0, moving: false, moved: false });
                let on = v == View::Held && inside((x, y), LEVER) || v == View::Work && inside((x, y), CORD);
                if on && self.sig.grab.is_none() { self.sig.grab = Some((id, y, n)); self.buzz = true }
            }
            1 => {
                let Some(f) = self.fingers.get_mut(&id) else { return };
                f.x = x; f.y = y; f.moved |= (x - f.x0).hypot(y - f.y0) > 10.0;
                if let Some((g, y0, _)) = self.sig.grab { if g == id {
                    let was = self.sig.pull.abs() >= PULL;
                    self.sig.pull = if v == View::Work { (y - y0).max(0.0) } else { y - y0 };
                    if (self.sig.pull.abs() >= PULL) != was { self.buzz = true }       // the click of the catch
                } }
            }
            _ => {
                let Some(f) = self.fingers.remove(&id) else { return };
                if let Some((g, _, was)) = self.sig.grab { if g == id {
                    self.sig.grab = None;
                    if self.sig.pull.abs() < PULL { return }
                    self.buzz = true;
                    // only for the request that was on the screen when the lever was taken
                    if v == View::Held && was == n { self.say(format!("box\tlever\t{n}\t{}", (self.sig.pull > 0.0) as i32)) } else if v == View::Work && was == n { self.say("box\tcord".into()) }
                    self.sig.page = 0;
                    return
                } }
                if f.moved {
                    if (y - f.y0).abs() < 90.0 { if x - f.x0 > 140.0 { self.sig.page = self.sig.page.saturating_sub(1) } else if x - f.x0 < -140.0 { self.sig.page += 1 } }
                    return
                }
                match v {
                    View::Line | View::Ticket if y < TOP => {
                        if x > KEYS_AT { self.writing = Some((Some("*claude".into()), String::new())); self.ime = 2; self.buzz = true }
                        else if x > SLIDES_AT { self.listen(3) }
                        else if x > SPEAK_AT { self.buzz = true; self.sig = Default::default(); if v == View::Ticket { self.say("box\tclear".into()) } }
                    }
                    View::Pick if y >= PICKS.0 => {
                        let i = ((y - PICKS.0) / PICKS.1) as usize;
                        if ask.is_some_and(|a| i < a.picks.len().min(4)) { self.buzz = true; self.say(format!("box\tpick\t{n}\t{i}")) }
                    }
                    View::Pin if x >= PAD.0 && x < PAD.0 + 3.0 * PAD.2 && y >= PAD.1 => {
                        let i = ((y - PAD.1) / PAD.3) as usize * 3 + ((x - PAD.0) / PAD.2) as usize;
                        self.buzz = true;
                        match i { 9 => self.sig.pin.clear(), 11 if self.sig.pin.len() >= 4 => { let p = std::mem::take(&mut self.sig.pin); self.sig.tried = Some(now); self.say(format!("box\tpin\t{p}")) } 11 => {}
                            _ => if let (Some(k), true) = (KEYS.get(i), self.sig.pin.len() < 8) { self.sig.pin.push_str(k); self.sig.tried = None } }
                    }
                    _ => {}
                }
            }
        }
    }

    // -------------------------------------------------------------- air mouse: the phone upright, 480 wide and 854 high
    fn fly(&mut self, on: bool) {
        if on == self.air { return }
        for (i, c) in std::mem::take(&mut self.click).iter().enumerate() { if c.is_some() { self.say(format!("button\t{i}\t0")) } }
        self.air = on; self.buzz = true; self.fingers.clear(); self.flat = None; self.aim = Default::default(); self.recent.clear(); self.rest = (0.0, 0.0); self.scroll = 0.0;
        self.lean = keep::tilting();
        self.ime |= if on { 2048 } else { 4096 };
    }
    fn air_touch(&mut self, kind: i32, id: i32, x: f32, y: f32) {
        let now = Instant::now();
        match kind {
            0 => {
                self.fingers.insert(id, Finger { x, y, x0: x, y0: y, at: now, last: now, speed: 0.0, moving: false, moved: false });
                let i = (x > 240.0) as usize;
                if y > PAD_Y.1 && self.click[i].is_none() {
                    let (x, y) = self.recent.drain(..).filter(|r| r.0.elapsed() < Duration::from_millis(120)).fold((0.0, 0.0), |s: (f32, f32), r| (s.0 + r.1, s.1 + r.2));
                    if x.hypot(y) < 40.0 { self.rest.0 -= x; self.rest.1 -= y; self.point() }
                    self.nudge = (0.0, 0.0); self.haul = false;
                    self.click[i] = Some(id); self.clicked = now; self.buzz = true; self.say(format!("button\t{i}\t1"))
                }
            }
            1 => {
                let n = self.fingers.values().filter(|f| f.y0 >= PAD_Y.0 && f.y0 <= PAD_Y.1).count().max(1);
                let Some(f) = self.fingers.get_mut(&id) else { return };
                let dy = y - f.y;
                f.x = x; f.y = y;
                f.moved |= (x - f.x0).hypot(y - f.y0) > 10.0;
                if f.y0 >= PAD_Y.0 && f.y0 <= PAD_Y.1 { self.scroll += dy * 3.2 / n as f32; self.point() }
            }
            2 => {
                let Some(f) = self.fingers.remove(&id) else { return };
                if let Some(i) = self.click.iter().position(|c| *c == Some(id)) { self.click[i] = None; self.say(format!("button\t{i}\t0")) }
                else if f.y0 < PAD_Y.0 && !f.moved { if x < 100.0 { self.fly(false) } else if x > 300.0 { self.lean = !self.lean; self.flat = None; self.aim = Default::default(); self.buzz = true; keep::set_tilting(self.lean) } }
            }
            _ => { self.fly(false); self.fly(true) }
        }
    }
    /// The pointer rests while a finger is on the scroll area, and for a moment as a button goes down, so clicks land.
    fn steady(&self) -> bool { self.clicked.elapsed() < Duration::from_millis(180) || self.fingers.values().any(|f| f.y0 >= PAD_Y.0 && f.y0 <= PAD_Y.1) }

    /// Pointing: `side` is the compass, otherwise gravity.
    fn pointing(&mut self, side: bool, v: [f32; 3]) {
        if !self.air || !self.open || self.lean || RINGING.load(Relaxed) { return }
        let now = Instant::now();
        let dt = now.duration_since(std::mem::replace(&mut self.sensed[side as usize], now)).as_secs_f32().clamp(0.004, 0.05);
        let (x, y) = if side { (self.aim.compass(v, dt), 0.0) } else { (0.0, self.aim.gravity(v, dt)) };
        self.awake = now;
        if self.steady() || x == 0.0 && y == 0.0 { return }
        if self.click.iter().any(|c| c.is_some()) && !self.haul {       // a click must land where it was aimed; only a real move drags
            self.nudge.0 += x; self.nudge.1 += y;
            if self.nudge.0.hypot(self.nudge.1) < 14.0 { return }
            self.haul = true;
        }
        self.recent.retain(|r| r.0.elapsed() < Duration::from_millis(120));
        self.recent.push((now, x, y));
        self.rest.0 += x; self.rest.1 += y;
        self.point();
    }
    /// Leaning: the further it leans from how it was held at first, the faster the pointer goes.
    fn leaning(&mut self) {
        let dt = self.felt.elapsed().as_secs_f32().min(0.05);
        if !self.lean || RINGING.load(Relaxed) { return }
        self.felt = Instant::now();
        let flat = *self.flat.get_or_insert(self.up[1]);
        self.awake = Instant::now();
        if self.steady() { return }
        let v = |a: f32| (a.abs() - 0.07).max(0.0).powf(1.4) * a.signum() * 2600.0 * dt;
        self.rest.0 += v(-self.up[0] / 9.8); self.rest.1 += v((flat - self.up[1]) / 9.8);
        self.point();
    }
    fn air_screen(&mut self, m: &Model) {
        let (wall, deep) = (ROOMS[self.room].wall, mix(ROOMS[self.room].wall, INK, 0.72));
        let g = &mut self.g;
        g.rect(0.0, 0.0, W, H, wall);
        g.upright = true;
        g.rect(12.0, 10.0, 80.0, 70.0, deep); house::arrow(g, 52.0, 45.0, "◀", 1.6, CREAM);
        g.text(108.0, 58.0, 38, "Air mouse", deep);
        house::key(g, 322.0, 146.0, if self.lean { "Lean" } else { "Point" }, deep, CREAM);
        g.rect(12.0, PAD_Y.0, 456.0, PAD_Y.1 - PAD_Y.0 - 8.0, INK);
        for i in 0..7 { for j in 0..7 { g.rect(46.0 + i as f32 * 64.0, PAD_Y.0 + 38.0 + j as f32 * 64.0, 3.0, 3.0, 0x3A3843) } }
        let held = self.fingers.values().any(|f| f.y0 >= PAD_Y.0 && f.y0 <= PAD_Y.1);
        let lines: [&str; 3] = if !m.online || m.away { ["The laptop isn't connected.", "Both must be on the same Wi-Fi.", ""] } else if held { ["", "Pointer held still", ""] }
            else if self.lean { ["Lean the phone to move the pointer.", "Swipe here to scroll.", "Touch here to hold it still."] } else if self.sure < 2 { ["The compass needs a moment.", "Draw a big 8 in the air with the phone,", "away from magnets and speakers."] } else { ["Point the phone to move the pointer.", "Swipe here to scroll.", "Touch here to hold it still."] };
        for (i, s) in lines.iter().enumerate() { let w = g.width(s, 26); g.text(240.0 - w / 2.0, 300.0 + i as f32 * 36.0, 26, s, if m.online { DIM } else { RED }); }
        for (i, s) in ["Left", "Right"].iter().enumerate() {
            let x = 12.0 + i as f32 * 232.0;
            let on = self.click[i].is_some();
            g.rect(x, PAD_Y.1, 224.0, 276.0, if on { AMBER } else { deep });
            let w = g.width(s, 46); g.text(x + 112.0 - w / 2.0, 720.0, 46, s, if on { INK } else { CREAM });
        }
        g.upright = false;
    }

    fn inside(&mut self, m: &Model, dt: f32) {
        if self.air { return self.air_screen(m) }
        let room = &ROOMS[self.room];
        let deep = mix(room.wall, INK, 0.72);
        let custom = if room.kind == Room::Signals { self.signals() } else { signal::View::Board };
        let held = self.held();
        let ready = m.fresh;
        let (boxes, on) = (self.boxes(), self.pedals());
        let shown = self.steer * if self.drive.touch { self.lock() } else { 90.0 };
        let g = &mut self.g;
        // the way home: a small house, big enough to hit without looking
        let hot = self.fingers.values().any(|f| inside((f.x, f.y), HOME));
        g.rect(HOME.0, HOME.1, HOME.2, HOME.3, if hot { mix(deep, CREAM, 0.25) } else { deep });
        house::icon_home(g, HOME.0 + 20.0, HOME.1 + 16.0, CREAM);
        if custom != signal::View::Board {
            let g = &mut self.g;
            self.sig.draw(g, &m.signals, if self.still { 0.0 } else { self.time }, dt, deep);
            if matches!(custom, signal::View::Line | signal::View::Ticket) {
                g.text(106.0, 58.0, 38, "Claude", deep);
                house::key(g, SPEAK_AT, 120.0, "Chats", deep, CREAM); house::key(g, SLIDES_AT, 120.0, "Speak", deep, CREAM); house::key(g, KEYS_AT, W - LEFT - KEYS_AT, "Type", deep, CREAM);
            }
            return
        }
        if !(self.keys && room.kind == Room::Desk || self.setup && room.kind == Room::Garage) { g.text(106.0, 58.0, 42, match &self.writing { Some((Some(n), _)) if n == "*note" => "New note", Some((Some(n), _)) if n == "*claude" => "To Claude", Some((Some(_), _)) => "Change to-do", Some(_) => "New to-do", _ if self.answer => "Pip says", _ if self.reading => "Your briefing", _ if self.ear => "Sound", _ => room.name }, deep); }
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
                    house::key(g, AIR_AT, 120.0, "Air", deep, CREAM); house::key(g, SPEAK_AT, 120.0, "Speak", deep, CREAM);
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
                if self.fingers.is_empty() && self.trail.is_empty() && !self.keys {
                    let c = if m.online && !m.away { DIM } else { RED };
                    for (i, s) in (if m.away { ["The trackpad only works at home,", "on the same Wi-Fi as the laptop."] } else if m.online { ["Tap to click. Two fingers to scroll.", "Two-finger tap to right-click. Double-tap and hold to drag."] } else { ["The laptop isn't connected.", "It must be awake, on the same Wi-Fi."] }).iter().enumerate() {
                        let w = g.width(s, 24);
                        g.text((W - w) / 2.0, 270.0 + i as f32 * 36.0, 24, s, c);
                    }
                }
            }
            Room::Garage => {
                let d = &self.drive;
                if self.setup {
                    let names = [if d.touch { "By touch" } else { "By tilt" }, if d.hand { "Handbrake on" } else { "Handbrake off" }, &format!("Turn {}°", d.range), if d.wasd { "WASD" } else { "Arrows" }, "Reset", "Done"];
                    for (k, n) in SETUP.iter().zip(names) { house::key(g, k.0, k.1, n, if n == "Done" { CREAM } else { deep }, if n == "Done" { INK } else { CREAM }) }
                } else {
                    if !d.touch { house::key(g, 300.0, 200.0, "Centre the wheel", deep, CREAM) }
                    house::key(g, W - 158.0, 146.0, "Set up", deep, CREAM);
                }
                house::wheel(g, d.at[0].0, d.at[0].1, 158.0, shown, deep);
                for (i, n, c) in [(1, "BRAKE", RED), (2, "GO", GREEN), (3, "HANDBRAKE", AMBER)] { if boxes[i].2 > 0.0 { house::pedal(g, boxes[i], n, c, on[i], deep); } }
                let s = if self.setup { "Drag anything where you want it. A smaller turn is more sensitive." } else if m.away { "Steering only works at home" } else if !m.online { "The laptop isn't connected" } else if !held && !d.touch { "Hold the phone up to steer" } else { "" };
                let w = g.width(s, 26); g.text((W - w) / 2.0, 470.0, 26, s, deep);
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
                    house::key(g, KEYS_AT, W - LEFT - KEYS_AT, if room.kind == Room::Signals { "Send" } else { "Save" }, CREAM, INK);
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
pub extern "C" fn Java_com_deskpip_phone_Core_listen(_: *mut c_void, _: *mut c_void) { link::power(true); wire(); }
#[no_mangle]
pub extern "C" fn Java_com_deskpip_phone_Core_rest(_: *mut c_void, _: *mut c_void) { link::power(false) }
#[no_mangle]
pub extern "C" fn Java_com_deskpip_phone_Core_next(_: *mut c_void, _: *mut c_void) -> i32 {
    let e = wire().3.lock().unwrap().recv().unwrap_or(0);
    if e == 1 { RINGING.store(true, Relaxed) }
    e
}
#[no_mangle]
pub extern "C" fn Java_com_deskpip_phone_Core_busy(_: *mut c_void, _: *mut c_void) -> u8 { (keep::counting() || sound::playing() || lent()) as u8 }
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
        trail: vec![], grav: (9.8, 0.0), centre: 0.0, steer: 0.0, drive: keep::drive(), setup: false, grab: None, spin: None, turned: 0.0, sent: now, air: false, lean: false, up: [0.0, 0.0, 9.8], flat: None, aim: Default::default(), sensed: [now; 2], sure: 3, recent: vec![], nudge: (0.0, 0.0), haul: false, felt: now, click: [None; 2], clicked: now, ear: false, trouble: None, wants: None, look: None, sig: Default::default(), keys: false, mods: 0, ime: 0, reading: false, writing: None, asked: None, bubble: None, bubble_opens: false, nap: 0, talk: None, heard: String::new(), wave: vec![], inbox: String::new(), reply: String::new(), answer: false, toast: None, clip: String::new(), clip_seen: String::new(), slides: None, call: None, call_hidden: None, dim: false, deaf: false, down: None, flipped: false, flip_began: false, flip_on: false, focus_on: false, born: now,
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
    APP.lock().unwrap().as_mut().map_or(0, |a| { let was = a.open || a.talk.is_some(); if a.talk.is_some() { a.cancel() } else if a.air { a.fly(false) } else if was { a.leave() } was as u8 })
}
type Env = *mut *const [*const c_void; 232];
/// The memory behind a direct ByteBuffer. JNI's function table: 230 is GetDirectBufferAddress, 231 GetDirectBufferCapacity.
unsafe fn buffer<'a>(env: Env, buf: *mut c_void) -> Option<&'a mut [u8]> {
    let address: extern "C" fn(Env, *mut c_void) -> *mut u8 = std::mem::transmute((**env)[230]);
    let capacity: extern "C" fn(Env, *mut c_void) -> i64 = std::mem::transmute((**env)[231]);
    let (at, n) = (address(env, buf), capacity(env, buf));
    (!at.is_null() && n > 0).then(|| std::slice::from_raw_parts_mut(at, n as usize))
}
fn lent() -> bool { let m = wire().0.lock().unwrap(); m.online && m.earmic }
#[no_mangle]
pub extern "C" fn Java_com_deskpip_phone_Core_lent(_: *mut c_void, _: *mut c_void) -> u8 { lent() as u8 }
#[no_mangle]
pub extern "C" fn Java_com_deskpip_phone_Core_play(env: Env, _: *mut c_void, buf: *mut c_void) -> i32 { unsafe { buffer(env, buf) }.map_or(0, |b| sound::pull(b) as i32) }
#[no_mangle]
pub extern "C" fn Java_com_deskpip_phone_Core_turn(_: *mut c_void, _: *mut c_void, x: f32, y: f32, z: f32, sure: i32) {
    if let Some(a) = APP.lock().unwrap().as_mut() { if a.sure != sure { a.sure = sure; a.aim.again() } a.pointing(true, [x, y, z]) }
}
#[no_mangle]
pub extern "C" fn Java_com_deskpip_phone_Core_level(_: *mut c_void, _: *mut c_void, db: f32) { LEVEL.store((db.clamp(0.0, 10.0) * 10.0) as u32, Relaxed) }

/// 16 kHz sound from Android's recorder, in a direct ByteBuffer.
#[no_mangle]
pub extern "C" fn Java_com_deskpip_phone_Core_sound(env: Env, _: *mut c_void, buf: *mut c_void, n: i32) {
    let whole = unsafe { buffer(env, buf) };
    let Some(b) = whole.as_deref().and_then(|b| b.get(..n.max(0) as usize)).filter(|b| !b.is_empty()) else { return };
    if !lent() && !APP.lock().unwrap().as_ref().is_some_and(|a| a.talk.as_ref().is_some_and(|t| t.wispr.is_some() && matches!(t.stage, Stage::Hear))) { return }
    let peak = b.chunks_exact(2).map(|c| i16::from_le_bytes([c[0], c[1]]).unsigned_abs()).max().unwrap_or(0) as f32;
    LEVEL.store((peak / 12000.0).sqrt().min(1.0).mul_add(100.0, 0.0) as u32, Relaxed);
    let _ = wire().1.lock().unwrap().send(format!("pcm\t{}", scan::base64(b)));
}
