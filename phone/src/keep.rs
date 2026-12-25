//! What the phone knows by itself: to-dos, the last briefing, the focus timer and the time.
//! Changes made here are saved and wait in line until the laptop confirms them, so they survive either side being off.
use crate::link::{Model, Todo};
use std::sync::Mutex;
use std::time::{Duration, Instant, SystemTime};

const FILE: &str = "/data/data/com.deskpip.phone/files/keep";
pub const LONGEST: usize = 400;
pub const NOTE: usize = 1500;

/// How the Garage is set up. Places are centres: wheel, brake, go, handbrake.
#[derive(Clone, PartialEq, Debug)]
pub struct Drive { pub touch: bool, pub hand: bool, pub wasd: bool, pub range: i32, pub at: [(f32, f32); 4] }
impl Default for Drive { fn default() -> Drive { Drive { touch: false, hand: false, wasd: false, range: 34, at: [(427.0, 282.0), (120.0, 289.0), (734.0, 289.0), (120.0, 182.0)] } } }
impl Drive {
    fn text(&self) -> String { self.at.iter().fold(format!("{}\t{}\t{}\t{}", self.touch as i32, self.hand as i32, self.wasd as i32, self.range), |s, p| format!("{s}\t{}\t{}", p.0, p.1)) }
    fn read(a: &[&str]) -> Option<Drive> {
        let n: Vec<f32> = a.iter().map(|s| s.parse().ok().filter(|v: &f32| v.is_finite())).collect::<Option<_>>()?;
        (n.len() == 12).then(|| Drive { touch: n[0] == 1.0, hand: n[1] == 1.0, wasd: n[2] == 1.0, range: (n[3] as i32).clamp(20, 60), at: std::array::from_fn(|i| (n[4 + i * 2].clamp(0.0, 854.0), n[5 + i * 2].clamp(0.0, 480.0))) })
    }
}

struct Op { id: String, what: String, sent: Option<Instant> }

pub struct Keep {
    offset: Option<i64>,        // the laptop's local time minus this phone's clock, which is wrong
    todos: Vec<Todo>, ops: Vec<Op>,
    brief_id: i32, seen: i32, brief: Vec<(char, String, String)>, read: Vec<String>,
    left: f32, full: f32, at: Instant, running: bool, active: bool, boot: String,
    drive: Drive, tilt: bool,       // tilt: the air mouse follows leaning instead of pointing
    flip: bool,         // lying face down starts a focus session
}

static KEEP: Mutex<Option<Keep>> = Mutex::new(None);
fn with<R>(f: impl FnOnce(&mut Keep) -> R) -> R {
    let mut k = KEEP.lock().unwrap();
    f(k.get_or_insert_with(|| Keep::load(&std::fs::read_to_string(FILE).unwrap_or_default())))
}
fn change(f: impl FnOnce(&mut Keep)) { with(|k| { f(k); k.save() }) }

pub fn absorb(m: &Model) { with(|k| if k.take(m) { k.save() }) }
pub fn view(m: &mut Model) { with(|k| k.show(m)) }
pub fn outgoing() -> Vec<String> { with(|k| k.send()) }
pub fn reconnect() { with(|k| for o in &mut k.ops { o.sent = None }) }
pub fn opened() { change(|k| k.seen = k.brief_id) }
pub fn tick(id: &str, done: bool) { change(|k| k.tick(id, done)) }
pub fn write(id: Option<&str>, text: &str) { change(|k| k.write(id, text)) }
pub fn mail(uids: &str) { change(|k| { k.read.extend(uids.split(',').map(String::from)); k.queue("", format!("read\t{uids}")) }) }
pub fn flip() { change(|k| k.flip = !k.flip) }
pub fn note(text: &str) { change(|k| if !text.trim().is_empty() { let t: String = text.trim().chars().map(|c| if c.is_control() { ' ' } else { c }).take(NOTE).collect(); k.queue("", format!("note\t{t}")) }) }
pub fn drive() -> Drive { with(|k| k.drive.clone()) }
pub fn set_drive(d: &Drive) { change(|k| k.drive = d.clone()) }
pub fn tilting() -> bool { with(|k| k.tilt) }
pub fn set_tilting(t: bool) { change(|k| k.tilt = t) }
pub fn timer() { change(|k| k.press()) }
pub fn counting() -> bool { with(|k| k.running) }
/// True once, when a focus session running here reaches zero.
pub fn finished() -> bool { with(|k| { let d = k.running && k.left() <= 0.0; if d { k.running = false; k.active = false; k.left = k.full; k.save() } d }) }

fn unix() -> i64 { SystemTime::now().duration_since(SystemTime::UNIX_EPOCH).map_or(0, |d| d.as_secs() as i64) }
fn new_id() -> String {
    let mut b = [0u8; 8];
    if let Ok(mut f) = std::fs::File::open("/dev/urandom") { let _ = std::io::Read::read_exact(&mut f, &mut b); }
    b.iter().map(|b| format!("{b:02x}")).collect()
}
fn secs(s: &str) -> f32 { s.split_once(':').map_or(0.0, |(m, s)| m.parse::<f32>().unwrap_or(0.0) * 60.0 + s.parse::<f32>().unwrap_or(0.0)) }

/// Same words as on the laptop: late, 12m, 5h, 2d.
fn badge(due: i64, now: i64) -> String {
    let l = due - now;
    match l { _ if due == 0 || now == 0 => String::new(), i64::MIN..=-1 => "late".into(), 0..=3599 => format!("{}m", (l + 59).max(60) / 60), 3600..=86399 => format!("{}h", l / 3600), _ => format!("{}d", (l + 86399) / 86400) }
}
/// Clock and day from local seconds.
fn date(t: i64) -> (String, String, f32) {
    let (d, s) = (t.div_euclid(86400), t.rem_euclid(86400));
    let z = d + 719468; let o = z.rem_euclid(146097);
    let y = (o - o / 1460 + o / 36524 - o / 146096) / 365; let n = o - (365 * y + y / 4 - y / 100); let p = (5 * n + 2) / 153;
    let (day, month) = (n - (153 * p + 2) / 5 + 1, (p + 2) % 12);
    let w = ["Thu", "Fri", "Sat", "Sun", "Mon", "Tue", "Wed"][d.rem_euclid(7) as usize];
    let m = ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"][month as usize];
    (format!("{:02}:{:02}", s / 3600, s / 60 % 60), format!("{w} {day} {m}"), (s / 3600) as f32)
}

impl Keep {
    fn load(t: &str) -> Keep {
        let mut k = Keep { offset: None, todos: vec![], ops: vec![], brief_id: 0, seen: 0, brief: vec![], read: vec![], left: 1500.0, full: 1500.0, at: Instant::now(), running: false, active: false, boot: String::new(), drive: Drive::default(), tilt: false, flip: true };
        for l in t.lines() {
            let (head, rest) = l.split_once('\t').unwrap_or((l, ""));
            let a: Vec<&str> = rest.split('\t').collect();
            match (head, a.len()) {
                ("focus", 6) => {
                    // it kept counting while the app was closed; one that ended long ago is simply over
                    let gone = if a[2] == "1" { (unix() - a[4].parse().unwrap_or(0)).max(0) as f32 } else { 0.0 };
                    k.left = a[0].parse().unwrap_or(1500.0) - gone; k.full = a[1].parse().unwrap_or(1500.0);
                    k.running = a[2] == "1"; k.active = a[3] == "1"; k.boot = a[5].into();
                    if k.left < -300.0 { k.running = false; k.active = false; k.left = k.full }
                    k.left = k.left.max(0.0);
                }
                ("drive", _) => k.drive = Drive::read(&a).unwrap_or_default(),
                ("tilt", _) => k.tilt = rest == "1",
                ("flip", _) => k.flip = rest == "1",
                ("offset", _) => k.offset = rest.parse().ok(),
                ("brief", 2) => { k.brief_id = a[0].parse().unwrap_or(0); k.seen = a[1].parse().unwrap_or(0) }
                ("b", 3) => k.brief.push((a[0].chars().next().unwrap_or('d'), a[1].into(), a[2].into())),
                ("read", _) => k.read.push(rest.into()),
                ("todo", 4) => k.todos.push(Todo { id: a[0].into(), done: a[1] == "1", due: a[2].parse().unwrap_or(0), text: a[3].into(), ..Default::default() }),
                ("op", n) if n > 1 => { let (id, what) = rest.split_once('\t').unwrap(); k.ops.push(Op { id: id.into(), what: what.into(), sent: None }) }
                _ => {}
            }
        }
        k
    }
    fn text(&self) -> String {
        let mut s = format!("brief\t{}\t{}\nflip\t{}\ntilt\t{}\ndrive\t{}\n", self.brief_id, self.seen, self.flip as i32, self.tilt as i32, self.drive.text());
        s += &format!("focus\t{}\t{}\t{}\t{}\t{}\t{}\n", self.left(), self.full, self.running as i32, self.active as i32, unix(), self.boot);
        if let Some(o) = self.offset { s += &format!("offset\t{o}\n") }
        for b in &self.brief { s += &format!("b\t{}\t{}\t{}\n", b.0, b.1, b.2) }
        for r in &self.read { s += &format!("read\t{r}\n") }
        for t in &self.todos { s += &format!("todo\t{}\t{}\t{}\t{}\n", t.id, t.done as i32, t.due, t.text) }
        for o in &self.ops { s += &format!("op\t{}\t{}\n", o.id, o.what) }
        s
    }
    fn save(&self) {
        // whole file or nothing: a flat battery must not leave half a list
        let part = format!("{FILE}.part");
        if std::fs::write(&part, self.text()).is_ok() { let _ = std::fs::rename(&part, FILE); }
    }

    /// Takes in a state from the laptop. True if something worth saving changed.
    fn take(&mut self, m: &Model) -> bool {
        let mut new = false;
        if m.now != 0 {
            let o = m.now - unix();
            if self.offset.map_or(true, |p| (p - o).abs() > 5) { self.offset = Some(o); new = true }
        }
        let n = self.ops.len();
        self.ops.retain(|o| !m.did.contains(&o.id));
        new |= n != self.ops.len();
        if m.listed && self.todos != m.todos { self.todos = m.todos.clone(); new = true }
        if m.brief_id != 0 && m.brief_id != self.brief_id && !m.brief.is_empty() { self.brief_id = m.brief_id; self.brief = m.brief.clone(); self.read.clear(); new = true }
        for u in &m.read { if !self.read.contains(u) { self.read.push(u.clone()); new = true } }
        // The laptop was switched off during a focus session that went on here: this side knows better.
        if !m.boot.is_empty() && m.boot != self.boot {
            if !self.boot.is_empty() && self.active && !m.focus_active { self.queue("timer", "timer".into()) }
            self.boot = m.boot.clone(); new = true;
        }
        if !self.ops.iter().any(|o| o.what == "timer") {
            new |= (self.running, self.active) != (m.focus_on, m.focus_active) || (self.left() - secs(&m.focus)).abs() > 5.0;
            self.left = secs(&m.focus); self.at = Instant::now(); self.running = m.focus_on; self.active = m.focus_active;
            if !self.active && self.left > 0.0 { self.full = self.left }
        }
        new
    }

    /// Lays what is known here, and what is still waiting to be sent, over the laptop's last state.
    fn show(&self, m: &mut Model) {
        let now = self.offset.map_or(0, |o| unix() + o);
        if !m.online && now != 0 { (m.clock, m.day, m.hour) = date(now); m.known = true }
        let mut t = self.todos.clone();
        for o in &self.ops {
            let a: Vec<&str> = o.what.split('\t').collect();
            match a[..] {
                ["add", text, done] => t.insert(0, Todo { id: format!("+{}", o.id), done: done == "1", text: text.into(), ..Default::default() }),
                ["tick", id, done] => if let Some(x) = t.iter_mut().find(|x| x.id == id) { x.done = done == "1" },
                ["edit", id, text] => if let Some(x) = t.iter_mut().find(|x| x.id == id) { x.text = text.into() },
                _ => {}
            }
        }
        t.sort_by_key(|x| x.done);
        for x in &mut t { x.badge = badge(x.due, now) }
        if t.len() < 30 { m.open = t.iter().filter(|x| !x.done).count() as i32 }
        m.waiting = self.ops.len();
        m.flip = self.flip;
        m.todos = t;
        m.fresh = !self.brief.is_empty() && self.brief_id != self.seen;
        (m.brief, m.read) = (self.brief.clone(), self.read.clone());
        let s = self.left().ceil() as i32;
        m.focus = format!("{:02}:{:02}", s / 60, s % 60);
        (m.focus_on, m.focus_active) = (self.running, self.active);
    }

    fn send(&mut self) -> Vec<String> {
        if self.ops.is_empty() { return vec![] }
        let timer = format!("timer\t{}\t{}", if self.active { self.left().ceil() as i32 } else { 0 }, self.running as i32);
        self.ops.iter_mut().filter(|o| o.sent.map_or(true, |t| t.elapsed() > Duration::from_secs(5))).map(|o| {
            o.sent = Some(Instant::now());
            format!("op\t{}\t{}", o.id, if o.what == "timer" { &timer } else { &o.what })
        }).collect()
    }

    /// Adds a change, dropping an older one it makes pointless.
    fn queue(&mut self, over: &str, what: String) {
        if !over.is_empty() { self.ops.retain(|o| !o.what.starts_with(over)) }
        self.ops.push(Op { id: new_id(), what, sent: None });
    }
    /// A to-do that hasn't reached the laptop yet is changed where it waits.
    /// shortcut: a change in the second between sending and the laptop's answer is lost; give it its own id chain if it's ever noticed
    fn waiting(&mut self, id: &str, f: impl FnOnce(&str, &str) -> String) {
        if let Some(o) = self.ops.iter_mut().find(|o| id[1..] == o.id) {
            if let ["add", text, done] = o.what.split('\t').collect::<Vec<_>>()[..] { o.what = f(text, done) }
        }
    }
    fn tick(&mut self, id: &str, done: bool) {
        if id.starts_with('+') { return self.waiting(id, |t, _| format!("add\t{t}\t{}", done as i32)) }
        self.queue(&format!("tick\t{id}\t"), format!("tick\t{id}\t{}", done as i32));
    }
    fn write(&mut self, id: Option<&str>, text: &str) {
        let text: String = text.trim().chars().map(|c| if c.is_control() { ' ' } else { c }).take(LONGEST).collect();
        if text.is_empty() { return }
        match id {
            Some(id) if id.starts_with('+') => self.waiting(id, |_, d| format!("add\t{text}\t{d}")),
            Some(id) => self.queue(&format!("edit\t{id}\t"), format!("edit\t{id}\t{text}")),
            None => self.queue("", format!("add\t{text}\t0")),
        }
    }
    fn left(&self) -> f32 { if self.running { (self.left - self.at.elapsed().as_secs_f32()).max(0.0) } else { self.left } }
    fn press(&mut self) {
        self.left = if self.active { self.left() } else { self.full };
        self.at = Instant::now();
        self.running = !self.running; self.active = true;
        self.queue("timer", "timer".into());
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    fn home() -> Model { Model { online: true, listed: true, now: unix() + 1000, focus: "25:00".into(), boot: "a".into(), todos: vec![Todo { id: "n1".into(), text: "Call the bank".into(), ..Default::default() }], ..Default::default() } }
    fn seen(k: &Keep) -> Model { let mut m = Model::default(); k.show(&mut m); m }

    #[test]
    fn changes_wait_and_survive_a_restart() {
        let mut k = Keep::load("");
        k.take(&home());
        k.tick("n1", true); k.tick("n1", false); k.tick("n1", true);
        k.write(None, "Buy milk"); k.write(Some("n1"), "Call the bank\tat nine");
        let mut k = Keep::load(&k.text());
        assert_eq!(k.ops.len(), 3);                 // three taps on one box are one change
        let v = seen(&k);
        assert_eq!((v.open, v.todos[0].text.as_str(), v.todos[1].text.as_str(), v.todos[1].done), (1, "Buy milk", "Call the bank at nine", true));
        let new = v.todos[0].id.clone();
        k.write(Some(&new), "Buy oat milk"); k.tick(&new, true);
        assert_eq!(k.ops.len(), 3);
        let sent = k.send();
        assert!(sent.len() == 3 && sent.iter().any(|s| s.ends_with("add\tBuy oat milk\t1")) && k.send().is_empty());
        let mut m = home(); m.did = k.ops.iter().map(|o| o.id.clone()).collect();
        k.take(&m);
        assert!(k.ops.is_empty() && seen(&k).todos.len() == 1);
        m.listed = false; m.todos.clear(); k.take(&m);
        assert_eq!(seen(&k).todos.len(), 1);        // the laptop hasn't loaded its list yet: keep ours
    }
    #[test]
    fn timer_goes_on_alone() {
        let mut k = Keep::load("");
        k.take(&home()); k.press();
        assert!(k.running && k.send()[0].contains("timer\t1500\t1"));
        k.take(&home()); assert!(k.running);        // not confirmed yet, so an older state doesn't undo it
        let mut m = home(); m.did = vec![k.ops[0].id.clone()]; m.focus_on = true; m.focus_active = true; m.focus = "24:59".into();
        k.take(&m); assert!(k.ops.is_empty() && k.running);
        m.did.clear(); m.boot = "b".into(); m.focus_on = false; m.focus_active = false; m.focus = "25:00".into();
        k.take(&m); assert!(k.running && k.ops.len() == 1);     // laptop restarted: the session carries on
        k.ops.clear(); k.take(&m); assert!(!k.active);          // reset on the laptop: the laptop wins
    }
    #[test]
    fn timer_survives_the_app_being_closed() {
        let mut k = Keep::load(""); k.take(&home()); k.press();
        let back = |ago: i64| Keep::load(&k.text().replace(&format!("\t{}\ta\n", unix()), &format!("\t{}\ta\n", unix() - ago)));
        let b = back(600); assert!(b.running && b.active && (b.left() - 900.0).abs() < 3.0 && b.ops.len() == 1 && b.boot == "a");
        let b = back(1600); assert!(b.running && b.left() == 0.0);       // just ended: still announced
        let b = back(9000); assert!(!b.running && !b.active && b.left() == 1500.0);
    }
    #[test]
    fn garage_is_remembered() {
        let mut k = Keep::load("");
        k.drive = Drive { touch: true, hand: true, range: 26, ..Default::default() }; k.drive.at[3] = (300.5, 200.0); k.tilt = true;
        let b = Keep::load(&k.text()); assert!(b.drive == k.drive && b.tilt);
        for bad in ["drive\tx", "drive\t1\t1", "drive\t0\t0\t0\t34\tNaN\t1\t1\t1\t1\t1\t1\t1"] { assert_eq!(Keep::load(bad).drive, Drive::default()) }
    }
    #[test]
    fn dates() {
        assert_eq!(date(1798208580), ("14:23".into(), "Fri 25 Dec".into(), 14.0));
        assert_eq!(date(1709164800).1, "Thu 29 Feb");
        assert_eq!([badge(100, 200), badge(200, 100), badge(7300, 100), badge(100000, 100), badge(0, 9)], ["late", "2m", "2h", "2d", ""]);
    }
}
