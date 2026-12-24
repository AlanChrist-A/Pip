using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;

namespace DeskPip
{
    enum EyeMode { Open, Blink, Closed, Happy, Wide }

    // Everything needed to draw one frame of Pip.
    sealed class Pose
    {
        public float JumpY, Rot, JitterX;
        public float SX = 1f, SY = 1f;
        public int Facing = 1, Look, ArmL, ArmR, Antenna;   // arms: 0 down, 1 up, 2 out
        public EyeMode Eyes = EyeMode.Open;
        public bool LiftL, LiftR, SpeedLines;
        public int SpeedPhase;
        public int Zzz = -1;
        public float Sparkle = -1f;
        public Color Bulb = Palette.Bulb;

        public Pose Clone() { return (Pose)MemberwiseClone(); }

        public bool Same(Pose o)
        {
            return o != null && JumpY == o.JumpY && Rot == o.Rot && JitterX == o.JitterX && SX == o.SX && SY == o.SY
                && Facing == o.Facing && Look == o.Look && ArmL == o.ArmL && ArmR == o.ArmR && Antenna == o.Antenna
                && Eyes == o.Eyes && LiftL == o.LiftL && LiftR == o.LiftR && SpeedLines == o.SpeedLines
                && SpeedPhase == o.SpeedPhase && Zzz == o.Zzz && Sparkle == o.Sparkle && Bulb.ToArgb() == o.Bulb.ToArgb();
        }
    }

    static class Palette
    {
        public static readonly Color Outline = Color.FromArgb(0xA8, 0x4A, 0x1C);
        public static readonly Color Body = Color.FromArgb(0xF0, 0x8A, 0x3C);
        public static readonly Color Light = Color.FromArgb(0xFF, 0xB8, 0x78);
        public static readonly Color Visor = Color.FromArgb(0x22, 0x23, 0x38);
        public static readonly Color Belly = Color.FromArgb(0xFF, 0xD3, 0xA6);
        public static readonly Color Cheek = Color.FromArgb(0xFF, 0x86, 0x86);
        public static readonly Color Eye = Color.FromArgb(0x6E, 0xF2, 0xFF);
        public static readonly Color EyeDim = Color.FromArgb(0x3A, 0x9F, 0xB0);
        public static readonly Color Glint = Color.FromArgb(0xFF, 0xFF, 0xFF);
        public static readonly Color Feet = Color.FromArgb(0x7A, 0x33, 0x12);
        public static readonly Color Stalk = Color.FromArgb(0x70, 0x74, 0x88);
        public static readonly Color Bulb = Color.FromArgb(0xFF, 0xDD, 0x4A);
        public static readonly Color BulbFlash = Color.FromArgb(0xFF, 0xF8, 0xD0);
        public static readonly Color BulbDim = Color.FromArgb(0x9C, 0x86, 0x3A);
        public static readonly Color Zzz = Color.FromArgb(0xD6, 0xDC, 0xFF);
        public static readonly Color Speed = Color.FromArgb(0xB4, 0xBA, 0xCC);
        public static readonly Color Spark = Color.FromArgb(0xFF, 0xF2, 0xA8);

        public static Color Hue(float deg)
        {
            deg = ((deg % 360f) + 360f) % 360f;
            float c = 1f, x = 1f - Math.Abs((deg / 60f) % 2f - 1f);
            float r = 0, g = 0, b = 0;
            if (deg < 60) { r = c; g = x; } else if (deg < 120) { r = x; g = c; }
            else if (deg < 180) { g = c; b = x; } else if (deg < 240) { g = x; b = c; }
            else if (deg < 300) { r = x; b = c; } else { r = c; b = x; }
            // pastel-ish so it never hits the transparency key colour
            return Color.FromArgb(90 + (int)(r * 160), 90 + (int)(g * 160), 90 + (int)(b * 160));
        }
    }

    // Pip: an original chunky-pixel blob robot. 16 x 17 "pixels", drawn as rectangles so it
    // can squash, stretch, spin and flip without any image files.
    static class Sprite
    {
        public const int W = 16, H = 17;

        static readonly string[] BodyRows =
        {
            "....DDDDDDDD....",
            "..DDOOOOOOOODD..",
            ".DOLLOOOOOOOOOD.",
            ".DOLOOOOOOOOOOD.",
            ".DOOVVVVVVVVOOD.",
            ".DOOVVVVVVVVOOD.",
            ".DOOVVVVVVVVOOD.",
            ".DOOOOOOOOOOOOD.",
            ".DOOOOCCCCOOOOD.",
            "..DOOOOOOOOOOD..",
            "...DDDDDDDDDD...",
        };
        const int BodyTop = 4;
        static readonly char[] Slots = { 'D', 'O', 'L', 'V', 'C' };
        static readonly Color[] SlotColors = { Palette.Outline, Palette.Body, Palette.Light, Palette.Visor, Palette.Belly };
        static readonly RectangleF[][] bodyTight = new RectangleF[5][];
        static readonly RectangleF[][] bodyPadded = new RectangleF[5][];
        static readonly Dictionary<int, SolidBrush> brushes = new Dictionary<int, SolidBrush>();
        static readonly string[] ZGlyph = { "####", "..#.", ".#..", "####" };
        static float pad;

        static Sprite()
        {
            for (int k = 0; k < Slots.Length; k++)
            {
                var tight = new List<RectangleF>();
                var padded = new List<RectangleF>();
                for (int r = 0; r < BodyRows.Length; r++)
                {
                    string row = BodyRows[r];
                    for (int c = 0; c < row.Length; c++)
                    {
                        if (row[c] != Slots[k]) continue;
                        float x = c - W / 2f, y = BodyTop + r - H;
                        tight.Add(new RectangleF(x, y, 1f, 1f));
                        padded.Add(new RectangleF(x - 0.04f, y - 0.04f, 1.08f, 1.08f));
                    }
                }
                bodyTight[k] = tight.ToArray();
                bodyPadded[k] = padded.ToArray();
            }
        }

        static SolidBrush Br(Color c)
        {
            int key = c.ToArgb();
            SolidBrush b;
            if (!brushes.TryGetValue(key, out b))
            {
                if (brushes.Count > 48)
                {
                    foreach (var old in brushes.Values) old.Dispose();
                    brushes.Clear();
                }
                b = new SolidBrush(c);
                brushes[key] = b;
            }
            return b;
        }

        static void Px(Graphics g, Color c, float col, float row, float w, float h)
        {
            g.FillRectangle(Br(c), col - W / 2f - pad, row - H - pad, w + pad * 2, h + pad * 2);
        }
        static void Px(Graphics g, Color c, float col, float row) { Px(g, c, col, row, 1f, 1f); }

        // cx = horizontal centre, groundY = where the feet touch (window coordinates)
        public static void Draw(Graphics g, Pose p, float s, float cx, float groundY)
        {
            float sx = p.SX, sy = p.SY;
            if (Math.Abs(sx) < 0.05f) sx = sx < 0 ? -0.05f : 0.05f;
            if (sy < 0.05f) sy = 0.05f;
            bool tiny = Math.Abs(p.SX) < 0.06f && p.SY < 0.06f;

            GraphicsState st = g.Save();
            g.SmoothingMode = SmoothingMode.None;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.TranslateTransform(cx + p.JitterX, groundY - p.JumpY);
            if (p.Rot != 0f)
            {
                float mid = -H * s * sy / 2f;
                g.TranslateTransform(0, mid);
                g.RotateTransform(p.Rot);
                g.TranslateTransform(0, -mid);
            }
            g.ScaleTransform(s * sx * p.Facing, s * sy);
            bool warped = p.Rot != 0f || sx != 1f || sy != 1f;
            pad = warped ? 0.04f : 0f;

            if (!tiny)
            {
                if (p.SpeedLines)
                {
                    int[] rows = { 7, 10, 13 };
                    for (int i = 0; i < rows.Length; i++)
                    {
                        int len = 3 + ((rows[i] + p.SpeedPhase) % 3);
                        float start = -1 - ((p.SpeedPhase + i * 2) % 4) - len;
                        Px(g, Palette.Speed, start, rows[i], len, 1);
                    }
                }

                var set = warped ? bodyPadded : bodyTight;
                for (int k = 0; k < set.Length; k++)
                    if (set[k].Length > 0) g.FillRectangles(Br(SlotColors[k]), set[k]);

                Px(g, Palette.Cheek, 3, 11);
                Px(g, Palette.Cheek, 12, 11);
                DrawEyes(g, p);

                // legs
                if (p.LiftL) Px(g, Palette.Feet, 4, 15, 2, 1); else Px(g, Palette.Feet, 4, 15, 2, 2);
                if (p.LiftR) Px(g, Palette.Feet, 10, 15, 2, 1); else Px(g, Palette.Feet, 10, 15, 2, 2);

                DrawArm(g, p.ArmL, false);
                DrawArm(g, p.ArmR, true);

                // antenna
                int w = Math.Max(-1, Math.Min(1, p.Antenna));
                Px(g, Palette.Stalk, 8, 3);
                Px(g, Palette.Stalk, 8 + w, 2);
                Px(g, p.Bulb, 7 + w, 0, 2, 2);
                Px(g, Palette.Glint, 7 + w, 0);
            }
            g.Restore(st);

            if (p.Sparkle >= 0f) DrawSparkles(g, p, s, cx, groundY);
            if (p.Zzz >= 0) DrawZzz(g, p, s, cx, groundY);
        }

        static void DrawEyes(Graphics g, Pose p)
        {
            int look = Math.Max(-1, Math.Min(1, p.Look));
            int lx = 5 + look, rx = 9 + look;
            switch (p.Eyes)
            {
                case EyeMode.Open:
                    Px(g, Palette.Eye, lx, 8, 2, 2); Px(g, Palette.Eye, rx, 8, 2, 2);
                    Px(g, Palette.Glint, lx, 8); Px(g, Palette.Glint, rx, 8);
                    break;
                case EyeMode.Wide:
                    Px(g, Palette.Eye, lx, 8, 2, 3); Px(g, Palette.Eye, rx, 8, 2, 3);
                    Px(g, Palette.Glint, lx, 8); Px(g, Palette.Glint, rx, 8);
                    break;
                case EyeMode.Blink:
                    Px(g, Palette.Eye, lx, 9, 2, 1); Px(g, Palette.Eye, rx, 9, 2, 1);
                    break;
                case EyeMode.Closed:
                    Px(g, Palette.EyeDim, lx, 9, 2, 1); Px(g, Palette.EyeDim, rx, 9, 2, 1);
                    break;
                case EyeMode.Happy:
                    Px(g, Palette.Eye, 4, 9); Px(g, Palette.Eye, 5, 8); Px(g, Palette.Eye, 6, 9);
                    Px(g, Palette.Eye, 9, 9); Px(g, Palette.Eye, 10, 8); Px(g, Palette.Eye, 11, 9);
                    break;
            }
        }

        static void DrawArm(Graphics g, int mode, bool right)
        {
            int col = right ? 15 : 0;
            if (mode == 1)
            {
                Px(g, Palette.Outline, col, 6, 1, 3);
                Px(g, Palette.Body, col, 5);
            }
            else if (mode == 2)
            {
                Px(g, Palette.Outline, right ? 15 : -1, 9, 2, 1);
                Px(g, Palette.Body, right ? 17 : -2, 9);
            }
            else
            {
                Px(g, Palette.Outline, col, 10, 1, 2);
            }
        }

        static void DrawZzz(Graphics g, Pose p, float s, float cx, float groundY)
        {
            GraphicsState st = g.Save();
            g.SmoothingMode = SmoothingMode.None;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.TranslateTransform(cx, groundY);
            float u = Math.Max(1f, s * 0.5f);   // the z's are drawn at half size
            for (int n = 0; n < 2; n++)
            {
                int ph = (p.Zzz + n * 6) % 12;
                float lx = (5f + ph * 0.35f) * s * p.Facing;
                float ty = (-H + 3.5f - ph * 0.55f) * s;
                for (int r = 0; r < 4; r++)
                    for (int c = 0; c < 4; c++)
                        if (ZGlyph[r][c] == '#')
                            g.FillRectangle(Br(Palette.Zzz), lx + c * u, ty + r * u, u, u);
            }
            g.Restore(st);
        }

        static void DrawSparkles(Graphics g, Pose p, float s, float cx, float groundY)
        {
            float q = Math.Max(0f, Math.Min(1f, p.Sparkle));
            int arm = (int)Math.Round(Math.Sin(q * Math.PI) * 2.0);
            float[,] spots = { { -7, -12 }, { 7, -15 }, { -6, -3 }, { 8, -5 }, { 0, -18 } };
            GraphicsState st = g.Save();
            g.SmoothingMode = SmoothingMode.None;
            g.TranslateTransform(cx, groundY);
            SolidBrush b = Br(Palette.Spark);
            for (int i = 0; i < spots.GetLength(0); i++)
            {
                float x = spots[i, 0] * s * (1f - 0.3f * q), y = spots[i, 1] * s;
                g.FillRectangle(b, x, y, s, s);
                for (int a = 1; a <= arm; a++)
                {
                    g.FillRectangle(b, x + a * s, y, s, s); g.FillRectangle(b, x - a * s, y, s, s);
                    g.FillRectangle(b, x, y + a * s, s, s); g.FillRectangle(b, x, y - a * s, s, s);
                }
            }
            g.Restore(st);
        }
    }
}
