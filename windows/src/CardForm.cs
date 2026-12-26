using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using FormsTimer = System.Windows.Forms.Timer;

namespace DeskPip
{
    sealed class CardRow
    {
        public string Head = "", Sub = "";
        public Color Dot = Color.Empty;
        public string Uid;               // email rows: lets the phone mark it read
        public Action Click;              // optional: clicking the row (e.g. open the article)
        public bool Section;              // a small grey section label ("WHATSAPP", "EMAIL")
    }

    // v5: a small card the size of the Extras panel (200 x 196) for the briefing, tech news and
    // incoming calls. Longer content scrolls inside it; the card never grows.
    sealed class CardForm : Form
    {
        public const float LW = 200, LH = 196;
        readonly float k;
        readonly Font fTitle, fHead, fSub, fSection, fBtn;
        string title = "";
        Color titleDot = Theme.Accent;
        readonly List<CardRow> rows = new List<CardRow>();
        readonly List<KeyValuePair<string, Action>> buttons = new List<KeyValuePair<string, Action>>();
        readonly List<KeyValuePair<RectangleF, Action>> hits = new List<KeyValuePair<RectangleF, Action>>();
        readonly FormsTimer life = new FormsTimer();
        float scroll, contentH;
        Point mouse = new Point(-1, -1);
        public event Action Dismissed;

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x80 | 0x8 | 0x08000000;     // TOOLWINDOW | TOPMOST | NOACTIVATE
                return cp;
            }
        }
        protected override bool ShowWithoutActivation { get { return true; } }

        int S(float v) { return (int)Math.Round(v * k); }

        public CardForm(float k)
        {
            this.k = k;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            BackColor = Theme.Bg;
            AutoScaleMode = AutoScaleMode.None;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            fTitle = Px("Segoe UI Semibold", 11.5f);
            fHead = Px("Segoe UI Semibold", 11f);
            fSub = Px("Segoe UI", 10f);
            fSection = Px("Segoe UI Semibold", 8.5f);
            fBtn = Px("Segoe UI Semibold", 10f);
            Size = new Size(S(LW), S(LH));
            life.Tick += delegate
            {
                life.Stop();
                if (Bounds.Contains(Cursor.Position)) { life.Start(); return; }
                Close_();
            };
        }

        // logical pixels: painting uses a k-scale transform (like the orbit popup)
        static Font Px(string f, float px) { return new Font(f, px, FontStyle.Regular, GraphicsUnit.Pixel); }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Native.RoundCorners(Handle, false, Theme.BorderRgb);
        }

        public bool Showing { get { return Visible; } }

        // ms <= 0: stays until you close it
        public void ShowCard(string heading, Color dot, List<CardRow> content, int anchorX, int anchorTop, int ms, params KeyValuePair<string, Action>[] btns)
        {
            title = heading;
            titleDot = dot;
            rows.Clear(); rows.AddRange(content);
            buttons.Clear(); buttons.AddRange(btns);
            scroll = 0;
            Rectangle wa = Screen.FromPoint(new Point(anchorX, anchorTop)).Bounds;
            int w = S(LW), h = S(LH);
            int x = Math.Max(wa.Left + S(8), Math.Min(wa.Right - w - S(8), anchorX - w / 2));
            Bounds = new Rectangle(x, anchorTop - h - S(10), w, h);
            if (!Visible) Show();
            Native.SetWindowPos(Handle, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
            Invalidate();
            life.Stop();
            if (ms > 0) { life.Interval = ms; life.Start(); }
        }

        public void Close_()
        {
            life.Stop();
            if (Visible) Hide();
            var h = Dismissed; if (h != null) h();
        }

        // ------------------------------------------------------------- layout helpers
        RectangleF BodyRect
        {
            get
            {
                float bottom = buttons.Count > 0 ? LH - 34 : LH - 8;
                return new RectangleF(10, 30, LW - 20, bottom - 30);
            }
        }

        float Measure(Graphics g, string text, Font f, float width)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            SizeF s = g.MeasureString(text, f, new SizeF(width, 2000));
            return s.Height;
        }

        protected override void OnPaintBackground(PaintEventArgs e) { }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Theme.Bg);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            g.ScaleTransform(k, k);
            hits.Clear();
            var mp = new PointF(mouse.X / k, mouse.Y / k);

            // header: dot, title, close
            using (var b = new SolidBrush(titleDot)) g.FillEllipse(b, 11, 11, 7, 7);
            using (var b = new SolidBrush(Theme.Text))
            using (var sf = new StringFormat(StringFormatFlags.NoWrap) { Trimming = StringTrimming.EllipsisCharacter, LineAlignment = StringAlignment.Center })
                g.DrawString(title, fTitle, b, new RectangleF(23, 4, LW - 50, 22), sf);
            var x = new RectangleF(LW - 24, 5, 18, 18);
            if (x.Contains(mp)) using (var b = new SolidBrush(Theme.CardHover)) g.FillEllipse(b, x);
            using (var pen = new Pen(Theme.Sub, 1.3f))
            {
                g.DrawLine(pen, x.X + 5.5f, x.Y + 5.5f, x.Right - 5.5f, x.Bottom - 5.5f);
                g.DrawLine(pen, x.Right - 5.5f, x.Y + 5.5f, x.X + 5.5f, x.Bottom - 5.5f);
            }
            hits.Add(new KeyValuePair<RectangleF, Action>(x, Close_));

            // body (clipped, scrollable)
            RectangleF body = BodyRect;
            GraphicsState st = g.Save();
            g.SetClip(body);
            float y = body.Y - scroll, tw = body.Width - 14;
            foreach (var r in rows)
            {
                if (r.Section)
                {
                    using (var b = new SolidBrush(Theme.Faint)) g.DrawString(r.Head.ToUpperInvariant(), fSection, b, new RectangleF(body.X + 2, y + 3, tw, 14));
                    y += 18;
                    continue;
                }
                float hh = Measure(g, r.Head, fHead, tw), sh = Measure(g, r.Sub, fSub, tw);
                float rowH = hh + (sh > 0 ? sh + 1 : 0) + 8;
                var rr = new RectangleF(body.X, y, body.Width - 4, rowH);
                if (r.Click != null && rr.Contains(mp) && body.Contains(mp))
                    using (var p = Round(rr, 6)) using (var b = new SolidBrush(Theme.Card)) g.FillPath(b, p);
                float tx = body.X + 4;
                if (r.Dot != Color.Empty) { using (var b = new SolidBrush(r.Dot)) g.FillEllipse(b, body.X + 3, y + 7, 6, 6); tx = body.X + 13; }
                using (var b = new SolidBrush(Theme.Text)) g.DrawString(r.Head, fHead, b, new RectangleF(tx, y + 3, tw - (tx - body.X) + 4, hh + 2));
                if (sh > 0) using (var b = new SolidBrush(Theme.Sub)) g.DrawString(r.Sub, fSub, b, new RectangleF(tx, y + 3 + hh + 1, tw - (tx - body.X) + 4, sh + 2));
                if (r.Click != null) { var rc = new RectangleF(rr.X, Math.Max(rr.Y, body.Y), rr.Width, Math.Min(rr.Bottom, body.Bottom) - Math.Max(rr.Y, body.Y)); if (rc.Height > 0) hits.Add(new KeyValuePair<RectangleF, Action>(rc, r.Click)); }
                y += rowH + 2;
            }
            contentH = y + scroll - body.Y;
            g.Restore(st);

            // scrollbar
            if (contentH > body.Height + 1)
            {
                float trackH = body.Height, thumbH = Math.Max(18, trackH * body.Height / contentH);
                float thumbY = body.Y + (trackH - thumbH) * (scroll / (contentH - body.Height));
                using (var b = new SolidBrush(Theme.Track)) g.FillRectangle(b, body.Right - 3, body.Y, 3, trackH);
                using (var b = new SolidBrush(Theme.Sub)) g.FillRectangle(b, body.Right - 3, thumbY, 3, thumbH);
            }

            // buttons
            if (buttons.Count > 0)
            {
                float gap = 6, bw = (LW - 20 - gap * (buttons.Count - 1)) / buttons.Count;
                for (int i = 0; i < buttons.Count; i++)
                {
                    var br = new RectangleF(10 + i * (bw + gap), LH - 29, bw, 22);
                    bool hot = br.Contains(mp);
                    Color bg = i == 0 ? (hot ? Theme.AccentHover : Theme.Accent) : (hot ? Theme.CardHover : Theme.Card);
                    using (var p = Round(br, 6)) using (var b = new SolidBrush(bg)) g.FillPath(b, p);
                    using (var b = new SolidBrush(i == 0 ? Color.White : Theme.Text))
                    using (var sf = new StringFormat(StringFormatFlags.NoWrap) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter })
                        g.DrawString(buttons[i].Key, fBtn, b, br, sf);
                    hits.Add(new KeyValuePair<RectangleF, Action>(br, buttons[i].Value));
                }
            }
        }

        static GraphicsPath Round(RectangleF r, float rad)
        {
            var p = new GraphicsPath();
            float d = rad * 2;
            p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        // ------------------------------------------------------------- input
        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); mouse = e.Location; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); mouse = new Point(-1, -1); Invalidate(); }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            ScrollBy(-e.Delta / 120f * 36);
        }

        void ScrollBy(float d)
        {
            float max = Math.Max(0, contentH - BodyRect.Height);
            scroll = Math.Max(0, Math.Min(max, scroll + d));
            Invalidate();
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            var p = new PointF(e.X / k, e.Y / k);
            for (int i = hits.Count - 1; i >= 0; i--)
                if (hits[i].Key.Contains(p)) { hits[i].Value(); return; }
        }

        // the card doesn't take focus, so the mouse wheel arrives via the window under the cursor (Windows 10+)
        protected override void WndProc(ref Message m)
        {
            const int WM_MOUSEACTIVATE = 0x21, MA_NOACTIVATE = 3;
            if (m.Msg == WM_MOUSEACTIVATE) { m.Result = (IntPtr)MA_NOACTIVATE; return; }
            base.WndProc(ref m);
        }
    }
}
