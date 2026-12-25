//! One batched textured-quad renderer. Everything on screen is quads in 854x480 units.
use std::collections::HashMap;
use std::ffi::{c_char, c_void};
use std::ptr::null;

#[link(name = "GLESv2")]
extern "C" {
    fn glCreateShader(t: u32) -> u32; fn glShaderSource(s: u32, n: i32, src: *const *const c_char, len: *const i32); fn glCompileShader(s: u32);
    fn glCreateProgram() -> u32; fn glAttachShader(p: u32, s: u32); fn glLinkProgram(p: u32); fn glUseProgram(p: u32);
    fn glBindAttribLocation(p: u32, i: u32, n: *const c_char);
    fn glGenBuffers(n: i32, b: *mut u32); fn glBindBuffer(t: u32, b: u32); fn glBufferData(t: u32, n: isize, d: *const c_void, u: u32);
    fn glGenTextures(n: i32, t: *mut u32); fn glBindTexture(t: u32, x: u32); fn glTexParameteri(t: u32, p: u32, v: i32);
    fn glTexImage2D(t: u32, l: i32, i: i32, w: i32, h: i32, b: i32, f: u32, ty: u32, d: *const c_void);
    fn glVertexAttribPointer(i: u32, n: i32, t: u32, norm: u8, stride: i32, p: *const c_void); fn glEnableVertexAttribArray(i: u32);
    fn glDrawElements(m: u32, n: i32, t: u32, p: *const c_void); fn glViewport(x: i32, y: i32, w: i32, h: i32);
    fn glEnable(c: u32); fn glBlendFunc(a: u32, b: u32); fn glClearColor(r: f32, g: f32, b: f32, a: f32); fn glClear(m: u32); fn glPixelStorei(p: u32, v: i32);
}

pub const W: f32 = 854.0;
pub const H: f32 = 480.0;
const AT: usize = 1024;
const MAXQ: usize = 16000;

#[repr(C)] #[derive(Clone, Copy)]
struct V { x: f32, y: f32, u: f32, v: f32, c: [u8; 4] }
#[derive(Clone, Copy)]
struct Glyph { x: f32, y: f32, w: f32, h: f32, dx: f32, dy: f32, adv: f32 }

pub struct Gfx {
    v: Vec<V>, fonts: Vec<fontdue::Font>, glyphs: HashMap<(char, u16), Glyph>,
    atlas: Vec<u8>, pen: (usize, usize, usize), dirty: bool,
    pub cam: (f32, f32, f32),      // scale, then offset
    pub alpha: f32,
    pub upright: bool,             // drawn for a phone held upright: 480 wide, 854 high
}

pub fn mix(a: u32, b: u32, t: f32) -> u32 {
    let t = t.clamp(0.0, 1.0);
    let f = |s: u32| { let (x, y) = ((a >> s & 255) as f32, (b >> s & 255) as f32); ((x + (y - x) * t) as u32) << s };
    f(16) | f(8) | f(0)
}

fn load(name: &str) -> Option<fontdue::Font> {
    fontdue::Font::from_bytes(std::fs::read(format!("/system/fonts/{name}")).ok()?, fontdue::FontSettings::default()).ok()
}

pub struct Batch { v: Vec<V>, atlas: Option<Vec<u8>> }
impl Batch {
    /// Needs a current GL context.
    pub fn draw(self) {
        unsafe {
            if let Some(a) = &self.atlas { glTexImage2D(0x0DE1, 0, 0x1906, AT as i32, AT as i32, 0, 0x1906, 0x1401, a.as_ptr() as _) }
            glClearColor(0.0, 0.0, 0.0, 1.0); glClear(0x4000);
            glBufferData(0x8892, (self.v.len() * 20) as isize, self.v.as_ptr() as _, 0x88E0);
            glDrawElements(4, (self.v.len() / 4 * 6) as i32, 0x1403, null());
        }
    }
}

impl Gfx {
    /// Needs a current GL context.
    pub fn new(w: i32, h: i32) -> Gfx {
        let mut atlas = vec![0u8; AT * AT];
        for y in 0..4 { for x in 0..4 { atlas[y * AT + x] = 255 } }
        let fonts = load("RobotoCondensed-Bold.ttf").into_iter().collect();
        unsafe {
            let sh = |t: u32, s: &str| { let id = glCreateShader(t); let p = s.as_ptr() as *const c_char; let n = s.len() as i32; glShaderSource(id, 1, &p, &n); glCompileShader(id); id };
            let p = glCreateProgram();
            glAttachShader(p, sh(0x8B31, "attribute vec2 p;attribute vec2 t;attribute vec4 c;varying vec2 vt;varying vec4 vc;void main(){vt=t;vc=c;gl_Position=vec4(p.x/427.0-1.0,1.0-p.y/240.0,0.0,1.0);}"));
            glAttachShader(p, sh(0x8B30, "precision mediump float;uniform sampler2D s;varying vec2 vt;varying vec4 vc;void main(){gl_FragColor=vec4(vc.rgb,vc.a*texture2D(s,vt).a);}"));
            for (i, n) in [c"p", c"t", c"c"].iter().enumerate() { glBindAttribLocation(p, i as u32, n.as_ptr()) }
            glLinkProgram(p); glUseProgram(p);
            let mut b = [0u32; 2]; glGenBuffers(2, b.as_mut_ptr());
            glBindBuffer(0x8892, b[0]); glBindBuffer(0x8893, b[1]);
            let idx: Vec<u16> = (0..MAXQ).flat_map(|q| [0, 1, 2, 0, 2, 3].map(|k| (q * 4 + k) as u16)).collect();
            glBufferData(0x8893, (idx.len() * 2) as isize, idx.as_ptr() as _, 0x88E4);
            for (i, n, t, norm, off) in [(0, 2, 0x1406, 0, 0usize), (1, 2, 0x1406, 0, 8), (2, 4, 0x1401, 1, 16)] {
                glVertexAttribPointer(i, n, t, norm, 20, off as *const c_void); glEnableVertexAttribArray(i);
            }
            let mut t = 0; glGenTextures(1, &mut t); glBindTexture(0x0DE1, t);
            for (k, v) in [(0x2801, 0x2601), (0x2800, 0x2601), (0x2802, 0x812F), (0x2803, 0x812F)] { glTexParameteri(0x0DE1, k, v) }
            glPixelStorei(0x0CF5, 1);
            glEnable(0x0BE2); glBlendFunc(0x0302, 0x0303);
            glViewport(0, 0, w, h);
        }
        Gfx { v: Vec::with_capacity(16384), fonts, glyphs: HashMap::new(), atlas, pen: (8, 0, 0), dirty: true, cam: (1.0, 0.0, 0.0), alpha: 1.0, upright: false }
    }

    /// Hands over the finished frame, so it can be drawn without holding up touches.
    pub fn take(&mut self) -> Batch {
        let atlas = std::mem::take(&mut self.dirty).then(|| self.atlas.clone());
        let next = Vec::with_capacity(self.v.len() + 256);
        Batch { v: std::mem::replace(&mut self.v, next), atlas }
    }

    fn quad(&mut self, p: [(f32, f32); 4], t: [(f32, f32); 4], c: u32, a: f32) {
        if self.v.len() >= MAXQ * 4 { return }
        let (s, ox, oy) = self.cam;
        let col = [(c >> 16) as u8, (c >> 8) as u8, c as u8, (a * self.alpha * 255.0) as u8];
        for i in 0..4 { let (x, y) = (p[i].0 * s + ox, p[i].1 * s + oy); let (x, y) = if self.upright { (y, H - x) } else { (x, y) }; self.v.push(V { x, y, u: t[i].0 / AT as f32, v: t[i].1 / AT as f32, c: col }) }
    }
    pub fn poly(&mut self, p: [(f32, f32); 4], c: u32, a: f32) { self.quad(p, [(2.0, 2.0); 4], c, a) }
    pub fn rect(&mut self, x: f32, y: f32, w: f32, h: f32, c: u32) { self.recta(x, y, w, h, c, 1.0) }
    pub fn recta(&mut self, x: f32, y: f32, w: f32, h: f32, c: u32, a: f32) { self.poly([(x, y), (x + w, y), (x + w, y + h), (x, y + h)], c, a) }

    fn glyph(&mut self, ch: char, size: u16) -> Glyph {
        if let Some(g) = self.glyphs.get(&(ch, size)) { return *g }
        // shortcut: one glyph per character, so scripts that join letters look broken; add a shaper if that matters
        if self.fonts.len() == 1 && self.fonts[0].lookup_glyph_index(ch) == 0 {
            self.fonts.extend(load("DroidSansFallback.ttf"));      // tens of MB once parsed, so only if a title needs it
        }
        let f = self.fonts.iter().find(|f| f.lookup_glyph_index(ch) != 0).or(self.fonts.first());
        let Some(f) = f else { return Glyph { x: 0.0, y: 0.0, w: 0.0, h: 0.0, dx: 0.0, dy: 0.0, adv: size as f32 * 0.5 } };
        let (m, px) = f.rasterize(ch, size as f32);
        if self.pen.0 + m.width + 2 > AT { self.pen = (0, self.pen.1 + self.pen.2, 0) }
        if self.pen.1 + m.height + 2 > AT {       // atlas full: start again
            self.glyphs.clear(); self.atlas[AT * 4..].fill(0); self.pen = (0, 4, 0);
        }
        let (x, y) = (self.pen.0 + 1, self.pen.1 + 1);
        for r in 0..m.height { self.atlas[(y + r) * AT + x..][..m.width].copy_from_slice(&px[r * m.width..][..m.width]) }
        self.pen = (x + m.width + 1, self.pen.1, self.pen.2.max(m.height + 2));
        self.dirty = true;
        let g = Glyph { x: x as f32, y: y as f32, w: m.width as f32, h: m.height as f32, dx: m.xmin as f32, dy: -(m.ymin as f32 + m.height as f32), adv: m.advance_width };
        self.glyphs.insert((ch, size), g);
        g
    }

    pub fn width(&mut self, s: &str, size: u16) -> f32 { s.chars().map(|c| self.glyph(c, size).adv).sum() }

    /// `y` is the baseline.
    pub fn text(&mut self, x: f32, y: f32, size: u16, s: &str, c: u32) -> f32 {
        let mut x = x;
        for ch in s.chars() {
            let g = self.glyph(ch, size);
            let (l, t) = (x + g.dx, y + g.dy);
            self.quad([(l, t), (l + g.w, t), (l + g.w, t + g.h), (l, t + g.h)], [(g.x, g.y), (g.x + g.w, g.y), (g.x + g.w, g.y + g.h), (g.x, g.y + g.h)], c, 1.0);
            x += g.adv;
        }
        x
    }

    /// Half of a split-flap cell, folded towards the middle by `open` (1 = flat, 0 = edge on).
    pub fn flap(&mut self, ch: char, size: u16, x: f32, y: f32, w: f32, h: f32, top: bool, open: f32, fg: u32, bg: u32) {
        let mid = y + h / 2.0;
        let (y0, y1) = if top { (y, mid) } else { (mid, y + h) };
        let f = |v: f32| mid + (v - mid) * open;
        let shade = (1.0 - open) * 0.55;
        let bg = mix(bg, 0, shade);
        self.poly([(x, f(y0)), (x + w, f(y0)), (x + w, f(y1)), (x, f(y1))], bg, 1.0);
        if ch == ' ' { return }
        if ch == '▮' {                 // meter block, drawn: the phone's fonts have no such glyph
            let (b0, b1) = (y0.max(y + 9.0), y1.min(y + h - 9.0));
            self.poly([(x + 3.0, f(b0)), (x + w - 3.0, f(b0)), (x + w - 3.0, f(b1)), (x + 3.0, f(b1))], mix(fg, 0, shade), 1.0);
            return
        }
        let g = self.glyph(ch, size);
        let (l, t) = (x + ((w - g.w) / 2.0).round(), (mid + size as f32 * 0.355).round() + g.dy);
        let (c0, c1) = (t.max(y0), (t + g.h).min(y1));
        if c1 <= c0 { return }
        let (v0, v1) = (g.y + c0 - t, g.y + c1 - t);
        self.quad([(l, f(c0)), (l + g.w, f(c0)), (l + g.w, f(c1)), (l, f(c1))], [(g.x, v0), (g.x + g.w, v0), (g.x + g.w, v1), (g.x, v1)], mix(fg, 0, shade), 1.0);
    }
}
