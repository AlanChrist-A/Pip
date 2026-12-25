using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace DeskPip
{
    // Neutral grey/black palette (same family as the Claude desktop app's dark mode).
    static class Theme
    {
        public static readonly Color Bg = Color.FromArgb(0x26, 0x26, 0x24);
        public static readonly Color Card = Color.FromArgb(0x30, 0x30, 0x2E);
        public static readonly Color CardHover = Color.FromArgb(0x3A, 0x3A, 0x37);
        public static readonly Color Track = Color.FromArgb(0x3D, 0x3D, 0x3A);
        public static readonly Color Border = Color.FromArgb(0x4A, 0x49, 0x44);
        public static readonly Color Text = Color.FromArgb(0xFA, 0xF9, 0xF5);
        public static readonly Color Sub = Color.FromArgb(0xA8, 0xA6, 0x9C);
        public static readonly Color Faint = Color.FromArgb(0x75, 0x73, 0x6C);
        public static readonly Color Accent = Color.FromArgb(0xD9, 0x77, 0x57);
        public static readonly Color AccentHover = Color.FromArgb(0xE5, 0x8A, 0x6C);
        public static readonly Color Green = Color.FromArgb(0x7D, 0xC4, 0x8A);
        public static readonly Color Yellow = Color.FromArgb(0xE3, 0xB3, 0x5B);
        public static readonly Color Red = Color.FromArgb(0xE5, 0x67, 0x5F);
        public static readonly Color Purple = Color.FromArgb(0xB0, 0x9C, 0xE8);
        public const int BorderRgb = 0x4A4944;
    }

    sealed class Hit
    {
        public RectangleF R;
        public string Kind;
        public object Tag;
    }

    // Draws the orbit popup: three mini cards on an arc above Pip; the chosen one grows into a panel.
    // All coordinates are logical pixels (96 dpi); the window scales them with a transform.
    sealed class OrbitView
    {
        public const float LW = 276, LH = 296, R = 104, CW = 74, CH = 36, PW = 200, PB = 70;
        static readonly float[] Slots = { 205f, 270f, 335f };
        static readonly string[] Names = { "Inbox", "System", "Flow" };
        static readonly Color[] Dots = { Theme.Accent, Theme.Green, Theme.Purple };

        public readonly float K;
        public float Cx = LW / 2;
        public float Open, Expand;
        public int Selected = -1;
        public bool AppsView;
        public readonly float[] Ang = { 205f, 270f, 335f };
        public PointF Mouse = new PointF(-1, -1);
        public int TodoScroll, AppScroll;

        // data (filled by the window)
        public List<TodoItem> Todos = new List<TodoItem>();
        public bool NotionConfigured, NotionLoading;
        public string NotionError;
        public DateTime NotionLastOk = DateTime.MinValue;
        public PowerInfo Power = new PowerInfo();
        public float Cpu = -1, Mem = -1;
        public double MemUsed, MemTotal;
        public long UptimeSec;
        public List<AppEntry> AppList = new List<AppEntry>();
        public FocusTimer Focus = new FocusTimer();
        public Media.Track Track;

        // v5.3 Inbox card (Gmail | WhatsApp) and Flow card pages (0 = focus & music, 1 = to-dos)
        public int InboxTab, InboxScroll, FlowPage;
        public float FlowAnim;
        float flowFrom; int flowTarget;
        readonly System.Diagnostics.Stopwatch flowClock = new System.Diagnostics.Stopwatch();
        public List<Mail> Mails = new List<Mail>();
        public List<Toast> Chats = new List<Toast>();
        public bool GmailConfigured, InboxLoading;
        public string InboxError;

        readonly List<Hit> hits = new List<Hit>();
        readonly Font fTitle, fSub, fHead, fBody, fBodyB, fSmall, fBig, fIcon, fIconBig;
        readonly bool fluent;
        readonly StringFormat sfL, sfC, sfR;
        float ga = 1f;                                  // global alpha while flying in/out
        const int TodoRows = 5, AppRows = 6;
        const float TodoRowH = 24, AppRowH = 28;

        public int W { get { return (int)Math.Ceiling(LW * K); } }
        public int H { get { return (int)Math.Ceiling(LH * K); } }

        public OrbitView(float k)
        {
            K = k;
            fTitle = Px("Segoe UI Semibold", 11f, FontStyle.Regular);
            fSub = Px("Segoe UI", 9.5f, FontStyle.Regular);
            fHead = Px("Segoe UI Semibold", 9f, FontStyle.Regular);
            fBody = Px("Segoe UI", 11f, FontStyle.Regular);
            fBodyB = Px("Segoe UI Semibold", 11f, FontStyle.Regular);
            fSmall = Px("Segoe UI", 9.5f, FontStyle.Regular);
            fBig = Px("Segoe UI Light", 27f, FontStyle.Regular);
            fIcon = Px("Segoe Fluent Icons", 10f, FontStyle.Regular);
            fluent = fIcon.Name == "Segoe Fluent Icons";
            if (!fluent)
            {
                fIcon.Dispose();
                fIcon = Px("Segoe MDL2 Assets", 10f, FontStyle.Regular);
                fluent = fIcon.Name == "Segoe MDL2 Assets";
            }
            fIconBig = new Font(fIcon.FontFamily, 12f, FontStyle.Regular, GraphicsUnit.Pixel);
            sfL = MakeFmt(StringAlignment.Near);
            sfC = MakeFmt(StringAlignment.Center);
            sfR = MakeFmt(StringAlignment.Far);
        }

        static Font Px(string family, float px, FontStyle st) { return new Font(family, px, st, GraphicsUnit.Pixel); }

        static StringFormat MakeFmt(StringAlignment a)
        {
            var f = new StringFormat(StringFormatFlags.NoWrap);
            f.Alignment = a;
            f.LineAlignment = StringAlignment.Center;
            f.Trimming = StringTrimming.EllipsisCharacter;
            return f;
        }

        // ================================================================== animation
        float TargetAngle(int i)
        {
            if (Selected < 0) return Slots[i];
            if (i == Selected) return 270f;
            int order = 0;
            for (int j = 0; j < i; j++) if (j != Selected) order++;
            return order == 0 ? 205f : 335f;
        }

        // Moves everything one frame toward its target. Returns true while still moving.
        public bool Step(float openTarget)
        {
            // By the clock, not by frame count: on a busy laptop frames are skipped instead of the menus closing slowly.
            steps = wasMoving ? Math.Min(30f, stepClock.ElapsedMilliseconds / 16f) : 1f;
            stepClock.Restart();
            bool moving = false;
            Open = Approach(Open, openTarget, openTarget > Open ? 0.22f : 0.3f, ref moving);
            for (int i = 0; i < 3; i++) Ang[i] = Approach(Ang[i], TargetAngle(i), 0.28f, ref moving);
            Expand = Approach(Expand, Selected >= 0 ? 1f : 0f, 0.26f, ref moving);
            // page slide: fixed 340 ms ease-in-out driven by the clock, not by frame count, so it stays smooth
            if (FlowPage != flowTarget) { flowFrom = FlowAnim; flowTarget = FlowPage; flowClock.Restart(); }
            if (FlowAnim != flowTarget)
            {
                float t = Math.Min(1f, flowClock.ElapsedMilliseconds / 340f);
                float e = t < 0.5f ? 4 * t * t * t : 1 - (float)Math.Pow(-2 * t + 2, 3) / 2;
                FlowAnim = t >= 1f ? flowTarget : flowFrom + (flowTarget - flowFrom) * e;
                if (t < 1f) moving = true;
            }
            return wasMoving = moving;
        }

        readonly System.Diagnostics.Stopwatch stepClock = new System.Diagnostics.Stopwatch();
        float steps = 1f;           // how many 16 ms steps have passed since the last frame
        public bool wasMoving;

        float Approach(float v, float t, float k, ref bool moving)
        {
            float d = t - v;
            if (Math.Abs(d) < 0.004f * Math.Max(1f, Math.Abs(t))) return t;
            moving = true;
            return v + d * (1f - (float)Math.Pow(1f - k, steps));
        }

        public void Select(int i)
        {
            if (Selected == i) { Selected = -1; return; }
            if (Selected >= 0) Expand = 0;
            Selected = i;
            AppsView = false;
            TodoScroll = 0;
            InboxScroll = 0;
        }

        static float Ease(float t) { t = Math.Max(0, Math.Min(1, t)); return 1 - (1 - t) * (1 - t) * (1 - t); }

        // ================================================================== geometry
        RectangleF ChipRect(int i)
        {
            float r = R * Ease(Open);
            double a = Ang[i] * Math.PI / 180.0;
            float x = Cx + r * (float)Math.Cos(a), y = LH + r * (float)Math.Sin(a);
            x = Math.Max(CW / 2 + 5, Math.Min(LW - CW / 2 - 5, x));
            return new RectangleF(x - CW / 2, y - CH / 2, CW, CH);
        }

        public float PanelHeight(int sec)
        {
            if (sec == 1) return AppsView ? 32 + AppRows * AppRowH + 10 : 32 + 3 * 30 + 32;
            return 196;
        }

        RectangleF PanelRect(int sec)
        {
            float h = PanelHeight(sec);
            float x = Math.Max(PW / 2 + 5, Math.Min(LW - PW / 2 - 5, Cx));
            return new RectangleF(x - PW / 2, LH - PB - h, PW, h);
        }

        // ================================================================== painting helpers
        Color A(Color c) { return Color.FromArgb((int)(c.A * ga), c); }
        Color A(Color c, float a) { return Color.FromArgb((int)Math.Max(0, Math.Min(255, c.A * ga * a)), c); }

        static GraphicsPath Round(RectangleF r, float rad)
        {
            var p = new GraphicsPath();
            float d = Math.Max(0.5f, Math.Min(rad * 2, Math.Min(r.Width, r.Height)));
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        void Fill(Graphics g, RectangleF r, float rad, Color c)
        {
            using (var p = Round(r, rad)) using (var b = new SolidBrush(c)) g.FillPath(b, p);
        }

        void Card(Graphics g, RectangleF r, float rad, Color bg, Color border)
        {
            // soft shadow so the cards read on any wallpaper
            Fill(g, new RectangleF(r.X - 1, r.Y + 1, r.Width + 2, r.Height + 3), rad + 1, A(Color.FromArgb(40, 0, 0, 0)));
            Fill(g, new RectangleF(r.X, r.Y + 1.5f, r.Width, r.Height + 1), rad, A(Color.FromArgb(70, 0, 0, 0)));
            Fill(g, r, rad, bg);
            using (var p = Round(new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1), rad))
            using (var pen = new Pen(border, 1f)) g.DrawPath(pen, p);
        }

        void Text(Graphics g, string s, Font f, Color c, RectangleF r, StringFormat sf)
        {
            if (string.IsNullOrEmpty(s) || c.A == 0) return;
            using (var b = new SolidBrush(c)) g.DrawString(s, f, b, r, sf);
        }

        bool Hover(RectangleF r) { return r.Contains(Mouse); }
        void AddHit(RectangleF r, string kind, object tag) { hits.Add(new Hit { R = r, Kind = kind, Tag = tag }); }

        void Icon(Graphics g, RectangleF r, string glyph, string fallback, string kind, object tag, float a, bool big)
        {
            bool hov = Hover(r);
            if (hov) using (var b = new SolidBrush(A(Theme.CardHover, a))) g.FillEllipse(b, r);
            Font f = fluent ? (big ? fIconBig : fIcon) : (big ? fBodyB : fBody);
            Text(g, fluent ? glyph : fallback, f, A(hov ? Theme.Text : Theme.Sub, a), r, sfC);
            if (a > 0.5f) AddHit(r, kind, tag);
        }

        void Check(Graphics g, RectangleF box, Color c, float w)
        {
            using (var pen = new Pen(c, w))
            {
                pen.StartCap = pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;
                g.DrawLines(pen, new[] {
                    new PointF(box.X + box.Width * 0.24f, box.Y + box.Height * 0.53f),
                    new PointF(box.X + box.Width * 0.43f, box.Y + box.Height * 0.71f),
                    new PointF(box.X + box.Width * 0.77f, box.Y + box.Height * 0.31f) });
            }
        }

        // ================================================================== paint
        public void Paint(Graphics g)
        {
            hits.Clear();
            g.Clear(Color.Transparent);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            ga = Ease(Open);
            if (ga <= 0.01f) return;

            // the orbit line
            float r = R * Ease(Open);
            using (var pen = new Pen(A(Color.FromArgb(150, Theme.Border)), 1f))
            {
                pen.DashPattern = new[] { 2f, 3f };
                g.DrawArc(pen, Cx - r, LH - r, 2 * r, 2 * r, 180, 180);
            }

            for (int i = 0; i < 3; i++) if (i != Selected) PaintChip(g, i, ChipRect(i), 1f);

            if (Selected >= 0)
            {
                float e = Ease(Expand);
                RectangleF c = ChipRect(Selected), p = PanelRect(Selected);
                var rr = new RectangleF(c.X + (p.X - c.X) * e, c.Y + (p.Y - c.Y) * e,
                                        c.Width + (p.Width - c.Width) * e, c.Height + (p.Height - c.Height) * e);
                if (e < 0.5f) PaintChip(g, Selected, rr, 1f - e * 2f);
                else
                {
                    Card(g, rr, 10f + 4f * e, A(Theme.Bg), A(Theme.Border));
                    float a = (e - 0.5f) * 2f;
                    if (Selected == 0) PaintInbox(g, rr, a);
                    else if (Selected == 1) { if (AppsView) PaintApps(g, rr, a); else PaintSystem(g, rr, a); }
                    else PaintFlow(g, rr, a);
                }
            }
        }

        void PaintChip(Graphics g, int i, RectangleF r, float a)
        {
            bool hov = Hover(r) && a > 0.9f;
            Card(g, r, 10f, A(hov ? Theme.CardHover : Theme.Card), A(i == Selected ? Theme.Accent : Theme.Border, a < 1 ? 1 : 1));
            using (var b = new SolidBrush(A(Dots[i], a))) g.FillEllipse(b, r.X + 10, r.Y + 8.5f, 6, 6);
            Text(g, Names[i], fTitle, A(Theme.Text, a), new RectangleF(r.X + 20, r.Y + 3, r.Width - 24, 16), sfL);
            Color sc;
            string sub = ChipSub(i, out sc);
            Text(g, sub, fSub, A(sc, a), new RectangleF(r.X + 9, r.Y + 18, r.Width - 13, 14), sfL);
            if (a > 0.9f) AddHit(r, "chip", i);
        }

        string ChipSub(int i, out Color c)
        {
            c = Theme.Sub;
            if (i == 0)
            {
                if (!GmailConfigured) return Chats.Count > 0 ? Chats.Count + " chats" : "gmail · chats";
                return InboxLoading && Mails.Count == 0 ? "checking…" : Mails.Count + " unread";
            }
            if (i == 2 && !Focus.Active && (Track == null || Track.Paused))
            {
                int open = 0;
                TodoItem soon = null;
                foreach (var t in Todos)
                {
                    if (t.Checked) continue;
                    open++;
                    if (t.Due.HasValue && t.Left.TotalHours < 24 && (soon == null || t.Left < soon.Left)) soon = t;
                }
                if (soon != null) { c = soon.Left.TotalSeconds < 0 ? Theme.Red : Theme.Accent; return "⏰ " + soon.Badge + " · " + open + " left"; }
                if (Todos.Count == 0) return "focus · to-dos";
                return open == 0 ? "all done ✓" : open + " to-dos left";
            }
            if (i == 1) return Cpu < 0 ? "CPU …" : "CPU " + (int)Math.Round(Cpu) + "%";
            if (Focus.Active) { c = Focus.Running ? Theme.Accent : Theme.Sub; return "⏱ " + Focus.Text; }
            if (Track != null && !Track.Paused) return "♪ playing";
            return "focus · music";
        }

        void Header(Graphics g, RectangleF p, string title, float a, bool back)
        {
            float x = p.X + 12;
            if (back)
            {
                Icon(g, new RectangleF(p.X + 6, p.Y + 6, 20, 20), "", "‹", "back", null, a, false);
                x = p.X + 30;
            }
            Text(g, title, fHead, A(Theme.Accent, a), new RectangleF(x, p.Y + 7, 120, 18), sfL);
            Icon(g, new RectangleF(p.Right - 26, p.Y + 6, 20, 20), "", "×", "close", null, a, false);
        }

        // ------------------------------------------------------------------ to-dos
        void PaintTodos(Graphics g, RectangleF p, float a)
        {
            Header(g, p, "TO-DOS", a, false);
            Icon(g, new RectangleF(p.Right - 48, p.Y + 6, 20, 20), "", "+", "add", null, a, false);
            if (NotionConfigured) Icon(g, new RectangleF(p.Right - 70, p.Y + 6, 20, 20), "", "↻", "refresh", null, a, false);

            RectangleF list = new RectangleF(p.X + 4, p.Y + 30, p.Width - 8, p.Height - 54);
            if (Todos.Count == 0)
            {
                string msg = NotionLoading ? "Fetching your to-dos…"
                           : NotionError ?? (NotionConfigured ? "Nothing on your Notion page yet." : "Tap + for a quick reminder, or connect Notion below.");
                using (var sf = new StringFormat()) { sf.Alignment = StringAlignment.Center; sf.LineAlignment = StringAlignment.Center;
                    Text(g, msg, fSmall, A(NotionError != null ? Theme.Red : Theme.Sub, a), RectangleF.Inflate(list, -14, -4), sf); }
            }
            else
            {
                int max = Math.Max(0, Todos.Count - TodoRows);
                TodoScroll = Math.Max(0, Math.Min(TodoScroll, max));
                float y = list.Y;
                for (int i = TodoScroll; i < Todos.Count && i < TodoScroll + TodoRows; i++)
                {
                    TodoItem it = Todos[i];
                    var row = new RectangleF(list.X, y, list.Width, TodoRowH);
                    bool hov = Hover(row) && a > 0.9f;
                    if (hov) Fill(g, row, 6, A(Theme.Card, a));
                    float ind = 12 * Math.Min(it.Depth, 2);
                    var box = new RectangleF(row.X + 9 + ind, row.Y + 6, 12, 12);
                    if (it.Checked)
                    {
                        Fill(g, box, 3, A(it.Pending ? Theme.Faint : Theme.Accent, a));
                        Check(g, box, A(Color.White, a), 1.6f);
                    }
                    else
                        using (var pth = Round(box, 3)) using (var pen = new Pen(A(it.Pending ? Theme.Faint : Theme.Sub, a), 1.3f)) g.DrawPath(pen, pth);

                    if (a > 0.9f) AddHit(row, "todo", it);  // register row FIRST so delete (added after) wins
                    float right = row.Right - 6;
                    if (hov)
                    {
                        // Show delete for all todos - local reminders and Notion items alike.
                        string delKind = it.Local ? "del" : "del_notion";
                        var del = new RectangleF(right - 18, row.Y + 3, 18, 18);
                        Icon(g, del, "", "×", delKind, it, a, false);
                        right = del.X - 2;
                    }
                    else if (it.Due.HasValue && !it.Checked)
                    {
                        string bt = it.Badge;
                        float bw = g.MeasureString(bt, fSmall).Width + 6;
                        var badge = new RectangleF(right - bw, row.Y + 5, bw, 14);
                        Color bc = it.Left.TotalSeconds < 0 ? Theme.Red : it.Left.TotalHours < 24 ? Theme.Accent : Theme.Sub;
                        Fill(g, badge, 7, A(Theme.Track, a));
                        Text(g, bt, fSmall, A(bc, a), badge, sfC);
                        right = badge.X - 4;
                    }
                    var tr = new RectangleF(box.Right + 7, row.Y, right - box.Right - 7, row.Height);
                    using (var f = it.Checked ? new Font(fBody, FontStyle.Strikeout) : null)
                        Text(g, it.Text, f ?? fBody, A(it.Checked ? Theme.Faint : Theme.Text, a), tr, sfL);
                    y += TodoRowH;
                }
            }

            // footer
            var foot = new RectangleF(p.X + 12, p.Bottom - 22, p.Width - 24, 16);
            string status; Color sc = Theme.Faint; string link = null;
            if (!NotionConfigured) { status = "Notion not connected · "; link = "Connect"; }
            else if (NotionLoading) status = "syncing…";
            else if (NotionError != null && Todos.Count > 0) { status = "sync failed · "; sc = Theme.Red; link = "Retry"; }
            else if (NotionLastOk != DateTime.MinValue) status = "Notion synced " + Ago(NotionLastOk);
            else status = "";
            Text(g, status, fSmall, A(sc, a), foot, sfL);
            if (link != null)
            {
                float sw = g.MeasureString(status, fSmall).Width - 2;
                var lr = new RectangleF(foot.X + sw, foot.Y, g.MeasureString(link, fSmall).Width + 2, foot.Height);
                Text(g, link, fSmall, A(Hover(lr) ? Theme.AccentHover : Theme.Accent, a), lr, sfL);
                if (a > 0.9f) AddHit(lr, link == "Retry" ? "refresh" : "setup", null);
            }
        }

        static string Ago(DateTime t)
        {
            TimeSpan d = DateTime.Now - t;
            if (d.TotalSeconds < 60) return "just now";
            if (d.TotalMinutes < 60) return (int)d.TotalMinutes + "m ago";
            return (int)d.TotalHours + "h ago";
        }

        void Scroll(Graphics g, RectangleF list, int pos, int max, int visible, int total, float a)
        {
            float trackH = list.Height - 6;
            float thumb = Math.Max(14, trackH * visible / total);
            float ty = list.Y + 3 + (trackH - thumb) * pos / max;
            // Track background (full-height, subtle)
            Fill(g, new RectangleF(list.Right - 8, list.Y + 3, 6f, trackH), 3f, A(Theme.Track, a * 0.5f));
            // Thumb (wider and clearly clickable)
            Fill(g, new RectangleF(list.Right - 8, ty, 6f, thumb), 3f, A(Theme.Border, a));
        }

        // ------------------------------------------------------------------ system
        void PaintSystem(Graphics g, RectangleF p, float a)
        {
            Header(g, p, "SYSTEM", a, false);
            float y = p.Y + 32;

            string bv; float bf; Color bc;
            if (!Power.HasBattery) { bv = "No battery"; bf = 1; bc = Theme.Green; }
            else
            {
                bv = Power.Percent + "%" + (Power.OnAC ? " · plugged in" : "") + (Power.Saver ? " · saver" : "");
                bf = Math.Max(0, Power.Percent) / 100f;
                bc = Power.Percent <= 20 ? Theme.Red : Power.Percent <= 45 ? Theme.Yellow : Theme.Green;
            }
            Row(g, p, ref y, "Battery", bv, bf, bc, a);
            string cs = Cpu < 0 ? "…" : (int)Math.Round(Cpu) + "%  " + (Cpu < 25 ? "chilling" : Cpu < 60 ? "working" : Cpu < 85 ? "busy" : "sweating");
            Row(g, p, ref y, "CPU", cs, Math.Max(0, Cpu) / 100f, Theme.Accent, a);
            string ms = Mem < 0 ? "…" : MemUsed.ToString("0.0") + " / " + MemTotal.ToString("0.0") + " GB";
            Row(g, p, ref y, "Memory", ms, Math.Max(0, Mem) / 100f, Theme.Purple, a);
            Text(g, "Up " + Fmt.Duration(UptimeSec), fSmall, A(Theme.Faint, a), new RectangleF(p.X + 12, p.Bottom - 26, 100, 18), sfL);
            var btn = new RectangleF(p.Right - 70, p.Bottom - 27, 58, 20);
            bool hov = Hover(btn);
            Fill(g, btn, 10, A(hov ? Theme.CardHover : Theme.Card, a));
            Text(g, "Apps", fSmall, A(Theme.Text, a), new RectangleF(btn.X + 10, btn.Y, 30, btn.Height), sfL);
            Text(g, fluent ? "" : "›", fluent ? fIcon : fSmall, A(Theme.Sub, a), new RectangleF(btn.Right - 20, btn.Y, 14, btn.Height), sfC);
            if (a > 0.9f) AddHit(btn, "apps", null);
        }

        void Row(Graphics g, RectangleF p, ref float y, string label, string value, float frac, Color c, float a)
        {
            Text(g, label, fSmall, A(Theme.Sub, a), new RectangleF(p.X + 12, y, 60, 16), sfL);
            Text(g, value, fBodyB, A(Theme.Text, a), new RectangleF(p.X + 60, y, p.Width - 72, 16), sfR);
            if (frac >= 0)
            {
                var tr = new RectangleF(p.X + 12, y + 19, p.Width - 24, 3);
                Fill(g, tr, 1.5f, A(Theme.Track, a));
                float w = tr.Width * Math.Max(0, Math.Min(1, frac));
                if (w > 1) Fill(g, new RectangleF(tr.X, tr.Y, w, tr.Height), 1.5f, A(c, a));
            }
            else using (var b = new SolidBrush(A(c, a))) g.FillEllipse(b, p.X + 12, y + 18.5f, 5, 5);
            y += 30;
        }

        // ------------------------------------------------------------------ running apps
        void PaintApps(Graphics g, RectangleF p, float a)
        {
            Header(g, p, "RUNNING APPS", a, true);
            Text(g, AppList.Count.ToString(), fSmall, A(Theme.Faint, a), new RectangleF(p.Right - 60, p.Y + 7, 30, 18), sfR);
            var list = new RectangleF(p.X + 4, p.Y + 30, p.Width - 8, AppRows * AppRowH);
            if (AppList.Count == 0)
            {
                Text(g, "No apps open. Suspiciously productive.", fSmall, A(Theme.Sub, a), list, sfC);
                return;
            }
            int max = Math.Max(0, AppList.Count - AppRows);
            AppScroll = Math.Max(0, Math.Min(AppScroll, max));
            float y = list.Y;
            for (int i = AppScroll; i < AppList.Count && i < AppScroll + AppRows; i++)
            {
                AppEntry e = AppList[i];
                var row = new RectangleF(list.X, y, list.Width, AppRowH);
                bool hov = Hover(row) && a > 0.9f;
                if (hov) Fill(g, row, 6, A(Theme.Card, a));
                var ir = new RectangleF(row.X + 8, row.Y + 6, 16, 16);
                if (e.Icon != null && a > 0.98f) g.DrawImage(e.Icon, ir);
                else if (e.Icon == null)
                {
                    Fill(g, ir, 4, A(Theme.Track, a));
                    Text(g, e.Name.Length > 0 ? e.Name.Substring(0, 1).ToUpperInvariant() : "?", fSmall, A(Theme.Text, a), ir, sfC);
                }
                float right = row.Right - 8;
                if (e.Windows > 1)
                {
                    string bt = "×" + e.Windows;
                    float bw = g.MeasureString(bt, fSmall).Width + 6;
                    var badge = new RectangleF(right - bw, row.Y + 7, bw, 14);
                    Fill(g, badge, 7, A(Theme.Track, a));
                    Text(g, bt, fSmall, A(Theme.Sub, a), badge, sfC);
                    right = badge.X - 4;
                }
                Text(g, e.Name, fBodyB, A(Theme.Text, a), new RectangleF(ir.Right + 8, row.Y + 1, right - ir.Right - 8, 14), sfL);
                Text(g, e.Title, fSmall, A(Theme.Sub, a), new RectangleF(ir.Right + 8, row.Y + 14, right - ir.Right - 8, 13), sfL);
                if (a > 0.9f) AddHit(row, "app", e);
                y += AppRowH;
            }
            if (max > 0) Scroll(g, list, AppScroll, max, AppRows, AppList.Count, a);
        }

        // ------------------------------------------------------------------ focus + music
        void PaintExtras(Graphics g, RectangleF p, float a)
        {
            Header(g, p, "FOCUS & MUSIC", a, false);

            float y = p.Y + 28;
            Text(g, Focus.Text, fBig, A(Focus.Running ? Theme.Text : Focus.Active ? Theme.Sub : Theme.Text, a), new RectangleF(p.X + 9, y, 110, 36), sfL);
            string fs = Focus.Running ? "Pip is focusing with you" : Focus.Active ? "Paused" : Focus.Minutes + "-minute session";
            Text(g, fs, fSmall, A(Theme.Sub, a), new RectangleF(p.X + 12, y + 35, 130, 14), sfL);

            var play = new RectangleF(p.Right - 42, y + 8, 30, 30);
            bool hp = Hover(play);
            using (var b = new SolidBrush(A(hp ? Theme.AccentHover : Theme.Accent, a))) g.FillEllipse(b, play);
            Text(g, fluent ? (Focus.Running ? "" : "") : (Focus.Running ? "❚❚" : "▶"), fluent ? fIconBig : fSmall, A(Color.White, a), play, sfC);
            if (a > 0.9f) AddHit(play, "f_play", null);
            if (Focus.Active)
                Icon(g, new RectangleF(play.X - 26, y + 13, 20, 20), "", "↺", "f_reset", null, a, false);
            else
            {
                Icon(g, new RectangleF(play.X - 26, y + 13, 20, 20), "", "+", "f_plus", null, a, false);
                Icon(g, new RectangleF(play.X - 48, y + 13, 20, 20), "", "−", "f_minus", null, a, false);
            }

            float dy = y + 58;
            using (var pen = new Pen(A(Theme.Card, a), 1f)) g.DrawLine(pen, p.X + 12, dy, p.Right - 12, dy);

            float my = dy + 8;
            Text(g, "NOW PLAYING", fHead, A(Theme.Sub, a), new RectangleF(p.X + 12, my, 120, 14), sfL);
            string title = Track == null ? "Nothing detected" : Track.Title;
            string src = Track == null ? "media keys still work" : Track.Source + (Track.Paused ? " · paused" : "");
            Text(g, title, fBodyB, A(Track == null ? Theme.Sub : Theme.Text, a), new RectangleF(p.X + 12, my + 15, p.Width - 24, 16), sfL);
            Text(g, src, fSmall, A(Theme.Faint, a), new RectangleF(p.X + 12, my + 31, p.Width - 24, 14), sfL);

            float cy = my + 50, cx = p.X + p.Width / 2;
            Icon(g, new RectangleF(cx - 46, cy + 3, 22, 22), "", "⏮", "m_prev", null, a, false);
            var mp = new RectangleF(cx - 14, cy, 28, 28);
            bool hm = Hover(mp);
            using (var b = new SolidBrush(A(hm ? Theme.CardHover : Theme.Card, a))) g.FillEllipse(b, mp);
            bool playing = Track != null && !Track.Paused;
            Text(g, fluent ? (playing ? "" : "") : "▶", fluent ? fIconBig : fSmall, A(Theme.Text, a), mp, sfC);
            if (a > 0.9f) AddHit(mp, "m_play", null);
            Icon(g, new RectangleF(cx + 24, cy + 3, 22, 22), "", "⏭", "m_next", null, a, false);
        }

        // ------------------------------------------------------------------ flow (focus & music / to-dos), paged
        void PaintFlow(Graphics g, RectangleF p, float a)
        {
            var inner = new RectangleF(p.X, p.Y, p.Width - 10, p.Height);
            int before = hits.Count;
            var st = g.Save();
            using (var clip = Round(p, 12)) g.SetClip(clip);
            float off = FlowAnim * p.Height;
            if (FlowAnim < 0.999f) PaintExtras(g, new RectangleF(inner.X, inner.Y - off, inner.Width, inner.Height), a);
            if (FlowAnim > 0.001f) PaintTodos(g, new RectangleF(inner.X, inner.Y - off + p.Height, inner.Width, inner.Height), a);
            g.Restore(st);
            // drop hit areas that slid outside the card
            for (int i = hits.Count - 1; i >= before; i--)
            {
                RectangleF h = hits[i].R;
                if (h.Y + h.Height / 2 < p.Y || h.Y + h.Height / 2 > p.Bottom) hits.RemoveAt(i);
            }

            // pager, like Windows quick settings: arrow, two dots, arrow
            float px = p.Right - 9, cy = p.Y + p.Height / 2;
            PagerArrow(g, new RectangleF(px - 5, cy - 26, 10, 10), true, FlowPage == 1, a);
            for (int i = 0; i < 2; i++)
            {
                bool on = FlowPage == i;
                float d = on ? 5.5f : 4f;
                var dr = new RectangleF(px - d / 2, cy - 8 + i * 12 - d / 2, d, d);
                using (var b = new SolidBrush(A(on ? Theme.Text : Theme.Faint, a))) g.FillEllipse(b, dr);
                if (a > 0.9f) AddHit(RectangleF.Inflate(dr, 4, 3), "pg", i);
            }
            PagerArrow(g, new RectangleF(px - 5, cy + 14, 10, 10), false, FlowPage == 0, a);
        }

        void PagerArrow(Graphics g, RectangleF r, bool up, bool enabled, float a)
        {
            bool hov = enabled && Hover(r);
            Color c = A(!enabled ? Theme.Track : hov ? Theme.Text : Theme.Sub, a);
            float mx = r.X + r.Width / 2;
            PointF[] tri = up
                ? new[] { new PointF(mx, r.Y + 2), new PointF(r.Right - 1, r.Bottom - 2), new PointF(r.X + 1, r.Bottom - 2) }
                : new[] { new PointF(r.X + 1, r.Y + 2), new PointF(r.Right - 1, r.Y + 2), new PointF(mx, r.Bottom - 2) };
            using (var b = new SolidBrush(c)) g.FillPolygon(b, tri);
            if (enabled && a > 0.9f) AddHit(RectangleF.Inflate(r, 3, 3), "pg", up ? 0 : 1);
        }

        // ------------------------------------------------------------------ inbox: Gmail | WhatsApp
        const int InboxRows = 4;
        const float InboxRowH = 30;

        void PaintInbox(Graphics g, RectangleF p, float a)
        {
            Header(g, p, "INBOX", a, false);
            Icon(g, new RectangleF(p.Right - 48, p.Y + 6, 20, 20), "", "↻", "i_refresh", null, a, false);
            // Mark all as read — shown on either tab whenever it has messages
            if ((InboxTab == 0 && GmailConfigured && Mails.Count > 0) || (InboxTab == 1 && Chats.Count > 0))
                Icon(g, new RectangleF(p.Right - 70, p.Y + 6, 20, 20), "", "✓✓", "i_markall", null, a, false);
            // pill toggle
            var pill = new RectangleF(p.X + 12, p.Y + 30, p.Width - 24, 22);
            Fill(g, pill, 11, A(Theme.Card, a));
            string[] tabs = { "Gmail", "WhatsApp" };
            for (int i = 0; i < 2; i++)
            {
                var tr = new RectangleF(pill.X + 2 + i * (pill.Width - 4) / 2, pill.Y + 2, (pill.Width - 4) / 2, pill.Height - 4);
                bool on = InboxTab == i;
                if (on) Fill(g, tr, 9, A(Theme.Accent, a));
                else if (Hover(tr)) Fill(g, tr, 9, A(Theme.CardHover, a));
                Text(g, tabs[i], fSmall, A(on ? Color.White : Theme.Sub, a), tr, sfC);
                if (a > 0.9f && !on) AddHit(tr, "i_tab", i);
            }

            var list = new RectangleF(p.X + 4, pill.Bottom + 6, p.Width - 8, InboxRows * InboxRowH);
            if (InboxTab == 0 && !GmailConfigured)
            {
                Text(g, "Gmail isn't connected yet.", fSmall, A(Theme.Sub, a), new RectangleF(list.X, list.Y + 30, list.Width, 16), sfC);
                var lr = new RectangleF(list.X + list.Width / 2 - 45, list.Y + 50, 90, 18);
                Text(g, "Connect Gmail", fSmall, A(Hover(lr) ? Theme.AccentHover : Theme.Accent, a), lr, sfC);
                if (a > 0.9f) AddHit(lr, "i_setup", null);
                return;
            }
            int count = InboxTab == 0 ? Mails.Count : Chats.Count;
            if (count == 0)
            {
                bool err = InboxError != null && !InboxLoading;
                string msg = InboxLoading ? "Checking…" : err ? InboxError : InboxTab == 0 ? "No unread mail. Inbox zero!" : "No WhatsApp messages today.";
                Text(g, msg, fSmall, A(err ? Theme.Red : Theme.Sub, a), new RectangleF(list.X, list.Y + 40, list.Width, 16), sfC);
                return;
            }
            int max = Math.Max(0, count - InboxRows);
            InboxScroll = Math.Max(0, Math.Min(InboxScroll, max));
            float y = list.Y;
            for (int i = InboxScroll; i < count && i < InboxScroll + InboxRows; i++)
            {
                string top, sub, when; object tag;
                if (InboxTab == 0)
                {
                    Mail m = Mails[i];
                    top = Sender(m.From);
                    // Show subject + a very short snippet on the sub line (≤ 60 chars)
                    string snip = m.Snippet.Length > 0
                        ? (m.Snippet.Length > 60 ? m.Snippet.Substring(0, 60) + "…" : m.Snippet)
                        : "";
                    sub = m.Subject + (snip.Length > 0 ? " · " + snip : "");
                    when = Short(m.Date); tag = m;
                }
                else
                {
                    Toast t = Chats[i];
                    top = t.Title;
                    sub = t.Texts.Count > 1 ? string.Join(" · ", t.Texts.GetRange(1, t.Texts.Count - 1).ToArray()) : "";
                    when = Short(t.Arrival); tag = t;
                }
                var row = new RectangleF(list.X, y, list.Width, InboxRowH);
                if (Hover(row) && a > 0.9f) Fill(g, row, 6, A(Theme.Card, a));
                Text(g, when, fSmall, A(Theme.Faint, a), new RectangleF(row.Right - 46, row.Y + 1, 40, 14), sfR);
                Text(g, top, fBodyB, A(Theme.Text, a), new RectangleF(row.X + 8, row.Y + 1, row.Width - 56, 14), sfL);
                Text(g, sub, fSmall, A(Theme.Sub, a), new RectangleF(row.X + 8, row.Y + 15, row.Width - 14, 13), sfL);
                if (a > 0.9f) AddHit(row, InboxTab == 0 ? "i_mail" : "i_chat", tag);
                y += InboxRowH;
            }
            if (max > 0) Scroll(g, list, InboxScroll, max, InboxRows, count, a);
        }

        static string Sender(string from)
        {
            if (string.IsNullOrEmpty(from)) return "(unknown)";
            int lt = from.IndexOf('<');
            string n = lt > 0 ? from.Substring(0, lt) : from;
            n = n.Trim().Trim('"').Trim();
            return n.Length > 0 ? n : from.Trim('<', '>', ' ');
        }

        static string Short(DateTime t)
        {
            if (t == DateTime.MinValue) return "";
            return t.Date == DateTime.Today ? t.ToString("HH:mm") : t.ToString("d MMM");
        }

        // ================================================================== input
        public Hit HitTest(PointF pt)
        {
            for (int i = hits.Count - 1; i >= 0; i--) if (hits[i].R.Contains(pt)) return hits[i];
            return null;
        }

        public void Wheel(int delta)
        {
            int step = delta > 0 ? -1 : 1;
            if (Selected == 0) InboxScroll = Math.Max(0, InboxScroll + step);
            else if (Selected == 2)
            {
                if (FlowPage == 0)
                {
                    // On Focus & Music page: scroll down flips to To-dos.
                    if (step > 0) FlowPage = 1;
                }
                else
                {
                    // On To-dos page: scroll through the list naturally.
                    // When the list is already at the top and user scrolls UP again,
                    // flip back to Focus & Music -- natural, no button click needed.
                    int newScroll = TodoScroll + step;
                    if (newScroll < 0) { FlowPage = 0; TodoScroll = 0; }
                    else
                    {
                        int tdMax = Math.Max(0, Todos.Count - TodoRows);
                        TodoScroll = Math.Min(tdMax, newScroll);
                    }
                }
            }
            else if (Selected == 1 && AppsView) AppScroll = Math.Max(0, AppScroll + step);
        }
    }
}
