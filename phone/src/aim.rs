//! Pointing the phone at the screen. This phone has no gyroscope; the one Android offers is guessed from the compass, late and noisy.
//! So the compass and gravity are used as they are. They say where the phone points, not how fast it turns, so errors don't add up.
use std::f32::consts::{PI, TAU};

/// One direction, smoothed: strongly while slow, hardly while fast (a "one euro" filter), then with a little slack so a still hand stays still.
#[derive(Clone, Copy, Default)]
struct Axis { on: bool, raw: f32, sum: f32, x: f32, speed: f32, out: f32 }

impl Axis {
    fn step(&mut self, raw: f32, dt: f32, slack: f32) -> f32 {
        let d = (raw - self.raw + PI).rem_euclid(TAU) - PI;
        self.raw = raw;
        if !self.on { self.on = true; return 0.0 }
        if d.abs() > 0.5 { return 0.0 }             // no hand does that in a hundredth of a second: the compass corrected itself
        let part = |hz: f32| dt / (dt + 1.0 / (TAU * hz));
        self.sum += d;
        self.speed += (d / dt - self.speed) * part(1.5);
        self.x += (self.sum - self.x) * part(0.9 + 7.0 * self.speed.abs());
        let was = self.out;
        self.out = self.out.clamp(self.x - slack, self.x + slack);
        self.out - was
    }
}

#[derive(Clone, Copy, Default)]
pub struct Aim { up: Option<[f32; 3]>, side: Axis, tip: Axis }

impl Aim {
    /// Gravity: how far the top of the phone is lifted. Gives pixels down.
    pub fn gravity(&mut self, a: [f32; 3], dt: f32) -> f32 {
        let u = self.up.get_or_insert(a);
        for (u, v) in u.iter_mut().zip(a) { *u += (v - *u) * 0.4 }
        let (y, z) = (u[1], u[2]);
        if y.hypot(z) < 2.0 { return 0.0 }          // lying on its side, this says nothing
        -self.tip.step(y.atan2(z), dt, 0.0012) * self.gain()
    }
    /// The compass: which way the phone's right edge points. That edge stays level however far the top is lifted. Gives pixels to the right.
    pub fn compass(&mut self, m: [f32; 3], dt: f32) -> f32 {
        let Some(u) = self.up else { return 0.0 };
        let (east, north) = level(u, m);
        if east.hypot(north) < 0.2 { return 0.0 }
        self.side.step(east.atan2(north), dt, 0.0025) * self.gain()
    }
    /// The compass was corrected: its next reading is a new start, not a movement.
    pub fn again(&mut self) { self.side.on = false }
    /// Slow turns are for aiming, quick ones for crossing the screen. Pixels for each radian.
    fn gain(&self) -> f32 { 700.0 + 1900.0 * (self.side.speed.hypot(self.tip.speed) / 1.5).min(1.0) }
}

/// How far the phone's right edge points east and north.
fn level(u: [f32; 3], m: [f32; 3]) -> (f32, f32) {
    let unit = |v: [f32; 3]| { let n = v.iter().map(|c| c * c).sum::<f32>().sqrt().max(1e-3); v.map(|c| c / n) };
    let cross = |a: [f32; 3], b: [f32; 3]| [a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0]];
    let u = unit(u);
    let e = unit(cross(m, u));
    (e[0], cross(u, e)[0])
}

#[cfg(test)]
mod tests {
    use super::*;
    /// What the sensors say when the phone points `head` radians clockwise from north with its top lifted by `lift`.
    fn sense(head: f32, lift: f32) -> ([f32; 3], [f32; 3]) {
        let (sh, ch, sl, cl) = (head.sin(), head.cos(), lift.sin(), lift.cos());
        let (x, y, z) = ([ch, -sh, 0.0], [sh * cl, ch * cl, sl], [-sh * sl, -ch * sl, cl]);       // the phone's edges as east, north, up
        let on = |v: [f32; 3]| [x, y, z].map(|e| e[0] * v[0] + e[1] * v[1] + e[2] * v[2]);
        (on([0.0, 0.0, 9.8]), on([0.0, 39.0, -12.0]))
    }
    struct Hand { aim: Aim, seed: u32, noise: f32, x: f32, y: f32, far: f32 }
    impl Hand {
        fn new(noise: f32) -> Hand { Hand { aim: Aim::default(), seed: 7, noise, x: 0.0, y: 0.0, far: 0.0 } }
        fn shake(&mut self, v: [f32; 3], by: f32) -> [f32; 3] {
            v.map(|c| { self.seed = self.seed.wrapping_mul(1664525).wrapping_add(1013904223); c + ((self.seed >> 16) as f32 / 32768.0 - 1.0) * by * self.noise })
        }
        fn hold(&mut self, head: f32, lift: f32) {
            let (a, m) = sense(head, lift);
            let (a, m) = (self.shake(a, 0.08), self.shake(m, 0.6));
            self.y += self.aim.gravity(a, 0.01); self.x += self.aim.compass(m, 0.01);
            self.far = self.far.max(self.x.hypot(self.y));
        }
        fn go(&mut self, from: (f32, f32), to: (f32, f32), steps: usize) {
            for i in 1..=steps { let t = i as f32 / steps as f32; self.hold(from.0 + (to.0 - from.0) * t, from.1 + (to.1 - from.1) * t) }
            for _ in 0..150 { self.hold(to.0, to.1) }
        }
    }
    #[test]
    fn it_goes_where_the_phone_points() {
        for lift in [0.0, 0.6, 1.4] {
            for head in [0.0, 1.5, 3.1] {           // 3.1 crosses south, where the compass wraps round
                let mut h = Hand::new(0.0);
                h.go((head, lift), (head + 0.2, lift), 40);
                assert!(h.x > 120.0 && h.y.abs() < h.x * 0.05, "right, held {lift} towards {head}: {} {}", h.x, h.y);
                let mut h = Hand::new(0.0);
                h.go((head, lift), (head, lift + 0.2), 40);
                assert!(h.y < -120.0 && h.x.abs() < -h.y * 0.05, "up, held {lift} towards {head}: {} {}", h.x, h.y);
            }
        }
    }
    #[test]
    fn a_still_hand_keeps_the_pointer_still() {
        let mut h = Hand::new(1.0);
        for _ in 0..100 { h.hold(0.4, 0.5) }
        (h.x, h.y, h.far) = (0.0, 0.0, 0.0);
        for _ in 0..1000 { h.hold(0.4, 0.5) }
        assert!(h.far < 4.0, "wandered {} pixels in ten seconds", h.far);
    }
    #[test]
    fn small_and_slow_still_moves_and_comes_back() {
        let mut h = Hand::new(1.0);
        for _ in 0..100 { h.hold(0.4, 0.5) }
        (h.x, h.y) = (0.0, 0.0);
        h.go((0.4, 0.5), (0.45, 0.5), 200);         // three degrees in two seconds
        assert!(h.x > 20.0, "only {} pixels", h.x);
        h.go((0.45, 0.5), (0.4, 0.5), 200);
        assert!(h.x.abs() < 8.0, "came back {} pixels off", h.x);
    }
}
