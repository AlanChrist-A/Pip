using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Threading;
using System.Windows.Forms;
using FormsTimer = System.Windows.Forms.Timer;

namespace DeskPip
{
    // ======================================================================= hover bubble
    sealed class BubbleForm : Form
    {
        string msg = "";
        readonly float k;
        readonly Font fHead, fText;
        readonly FormsTimer fade = new FormsTimer();
        readonly FormsTimer life = new FormsTimer();
        double target;

        public bool Showing { get { return Visible && target > 0; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                // TOOLWINDOW | NOACTIVATE | TOPMOST | TRANSPARENT (click-through) | LAYERED
                cp.ExStyle |= 0x80 | 0x08000000 | 0x8 | 0x20 | 0x80000;
                return cp;
            }
        }
        protected override bool ShowWithoutActivation { get { return true; } }

        public BubbleForm(float k)
        {
            this.k = k;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            AllowTransparency = true;
            Opacity = 0;
            BackColor = Theme.Card;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
            fHead = new Font("Segoe UI Semibold", 7.5f);
            fText = new Font("Segoe UI", 9f);
            fade.Interval = 20;
            fade.Tick += OnFade;
            life.Tick += delegate { life.Stop(); target = 0; fade.Start(); };
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Native.RoundCorners(Handle, true, Theme.BorderRgb);
        }

        int S(float v) { return (int)Math.Round(v * k); }

        public void Say(string text, int anchorX, int anchorTop, int ms)
        {
            msg = text;
            int maxW = S(240);
            Size ts = TextRenderer.MeasureText(text, fText, new Size(maxW, 1000), TextFormatFlags.WordBreak | TextFormatFlags.NoPadding);
            Size hs = TextRenderer.MeasureText("PIP", fHead);
            int w = Math.Max(ts.Width, S(90)) + S(28);
            int h = ts.Height + hs.Height + S(22);
            Rectangle wa = Screen.FromPoint(new Point(anchorX, anchorTop)).Bounds;
            int x = Math.Max(wa.Left + S(6), Math.Min(wa.Right - w - S(6), anchorX - w / 2));
            int y = anchorTop - h - S(6);
            Bounds = new Rectangle(x, y, w, h);
            Invalidate();
            if (!Visible) { Opacity = 0; Show(); }
            Native.SetWindowPos(Handle, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
            target = 1;
            fade.Start();
            life.Stop();
            life.Interval = Math.Max(500, ms);
            life.Start();
        }

        public void Extend(int ms)
        {
            if (!Visible) return;
            target = 1; fade.Start();
            life.Stop(); life.Interval = Math.Max(500, ms); life.Start();
        }

        public void HideSoon(int ms)
        {
            if (!Visible) return;
            life.Stop(); life.Interval = Math.Max(100, ms); life.Start();
        }

        public void HideNow()
        {
            life.Stop(); fade.Stop(); target = 0;
            Opacity = 0;
            if (Visible) Hide();
        }

        void OnFade(object sender, EventArgs e)
        {
            double o = Opacity + (target > Opacity ? 0.2 : -0.2);
            o = Math.Max(0, Math.Min(1, o));
            Opacity = o;
            if (Math.Abs(o - target) < 0.001)
            {
                fade.Stop();
                if (target == 0) Hide();
            }
        }

        protected override void OnPaintBackground(PaintEventArgs e) { }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Theme.Card);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var b = new SolidBrush(Theme.Accent))
            {
                g.FillRectangle(b, 0, S(10), S(3), Height - S(20));
                g.FillEllipse(b, S(14), S(12), S(6), S(6));
            }
            TextRenderer.DrawText(g, "PIP", fHead, new Point(S(24), S(8)), Theme.Accent, Theme.Card, TextFormatFlags.NoPadding);
            Size hs = TextRenderer.MeasureText("PIP", fHead);
            Rectangle r = new Rectangle(S(14), S(8) + hs.Height + S(4), Width - S(26), Height);
            TextRenderer.DrawText(g, msg, fText, r, Theme.Text, Theme.Card, TextFormatFlags.WordBreak | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
        }
    }

    // ======================================================================= Notion setup dialog
    sealed class NotionSetupForm : Form
    {
        readonly App app;
        readonly TextBox token, page;
        readonly Label status;
        readonly Button save, disconnect, cancel;

        public NotionSetupForm(App app, float k)
        {
            this.app = app;
            Text = "DeskPip · Notion setup";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ShowInTaskbar = true;
            TopMost = true;
            Font = new Font("Segoe UI", 9f);
            AutoScaleMode = AutoScaleMode.None;
            Func<float, int> S = v => (int)Math.Round(v * k);
            ClientSize = new Size(S(480), S(392));
            int x = S(18), w = S(444);
            int y = S(16);

            var title = new Label { Text = "Connect Pip to your Notion to-do page", Font = new Font("Segoe UI Semibold", 11f), AutoSize = false, Bounds = new Rectangle(x, y, w, S(26)) };
            y += S(32);
            var step1 = new Label
            {
                Text = "1.  Create a token. Easiest: a personal access token (Notion developer portal → Personal access tokens → New token, pick the Notion API capability). An internal connection token also works.",
                AutoSize = false, Bounds = new Rectangle(x, y, w, S(48))
            };
            y += S(48);
            var link = new LinkLabel { Text = "Open the Notion developer portal", AutoSize = true, Location = new Point(x + S(18), y) };
            link.LinkClicked += delegate { Open("https://www.notion.so/developers/tokens"); };
            y += S(26);
            token = new TextBox { UseSystemPasswordChar = true, Bounds = new Rectangle(x + S(18), y, w - S(18), S(24)), Text = app.Cfg.NotionToken };
            y += S(36);
            var step2 = new Label
            {
                Text = "2.  Paste the link of the page that holds your to-do checkboxes (Share → Copy link).",
                AutoSize = false, Bounds = new Rectangle(x, y, w, S(36))
            };
            y += S(36);
            page = new TextBox { Bounds = new Rectangle(x + S(18), y, w - S(18), S(24)), Text = app.Cfg.NotionPage };
            y += S(34);
            var tip = new Label
            {
                Text = "Tip: type @ and a date inside a to-do in Notion (e.g. @22 Oct 2026 or @tomorrow 5pm) and Pip will remind you before it's due.",
                AutoSize = false, Bounds = new Rectangle(x, y, w, S(36)), ForeColor = Color.DimGray
            };
            y += S(40);
            status = new Label { AutoSize = false, Bounds = new Rectangle(x, y, w, S(40)), ForeColor = Color.DimGray, Text = "Your token is stored encrypted for your Windows account only." };

            int by = ClientSize.Height - S(46);
            save = new Button { Text = "Test && Save", Bounds = new Rectangle(ClientSize.Width - S(214), by, S(110), S(30)) };
            cancel = new Button { Text = "Cancel", Bounds = new Rectangle(ClientSize.Width - S(96), by, S(78), S(30)), DialogResult = DialogResult.Cancel };
            disconnect = new Button { Text = "Disconnect", Bounds = new Rectangle(x, by, S(96), S(30)), Enabled = app.Cfg.NotionToken.Length > 0 };
            save.Click += delegate { Test(); };
            disconnect.Click += delegate
            {
                app.Cfg.NotionToken = ""; app.Cfg.NotionPage = ""; app.Cfg.Save();
                app.Notion.Items.Clear(); app.Notion.Error = null;
                Close();
            };
            AcceptButton = save;
            CancelButton = cancel;
            Controls.AddRange(new Control[] { title, step1, link, token, step2, page, tip, status, save, cancel, disconnect });
        }

        static void Open(string url)
        {
            try { System.Diagnostics.Process.Start(url); } catch { }
        }

        void Test()
        {
            string t = token.Text.Trim(), p = page.Text.Trim();
            string id = NotionApi.PageIdFrom(p);
            if (t.Length < 20) { Fail("That token looks too short. Copy the whole thing."); return; }
            if (id == null) { Fail("That doesn't look like a Notion page link."); return; }
            save.Enabled = false;
            status.ForeColor = Color.DimGray;
            status.Text = "Checking with Notion…";
            ThreadPool.QueueUserWorkItem(delegate
            {
                string err = null;
                int count = 0;
                System.Collections.Generic.List<TodoItem> items = null;
                try { items = NotionApi.Fetch(t, id); count = items.Count; }
                catch (Exception ex) { err = ex.Message; }
                try
                {
                    BeginInvoke((Action)delegate
                    {
                        save.Enabled = true;
                        if (err != null) { Fail(err); return; }
                        app.Cfg.NotionToken = t;
                        app.Cfg.NotionPage = p;
                        app.Cfg.Save();
                        app.Notion.Items = items;
                        app.Notion.Error = null;
                        app.Notion.LastOk = DateTime.Now;
                        Close();
                        app.Say(count == 0 ? "Connected! The page has no to-do blocks yet though."
                                           : "Connected! I can see " + count + " to-do" + (count == 1 ? "" : "s") + ".", 5000);
                    });
                }
                catch { }
            });
        }

        void Fail(string m)
        {
            status.ForeColor = Color.Firebrick;
            status.Text = m;
        }
    }

    // ======================================================================= add reminder dialog
    sealed class AddReminderForm : Form
    {
        readonly TextBox what;
        readonly DateTimePicker date, time;
        readonly CheckBox endOfDay;
        public string ResultText;
        public DateTime? ResultDue;
        public bool ResultAllDay;

        public AddReminderForm(float k)
        {
            Text = "DeskPip · New reminder";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            TopMost = true;
            Font = new Font("Segoe UI", 9f);
            AutoScaleMode = AutoScaleMode.None;
            Func<float, int> S = v => (int)Math.Round(v * k);
            ClientSize = new Size(S(380), S(222));
            int x = S(16), w = S(348), y = S(14);

            var l1 = new Label { Text = "What do you need to do?", AutoSize = true, Location = new Point(x, y) };
            y += S(22);
            what = new TextBox { Bounds = new Rectangle(x, y, w, S(24)) };
            y += S(38);
            var l2 = new Label { Text = "Deadline", AutoSize = true, Location = new Point(x, y) };
            y += S(22);
            DateTime def = DateTime.Today.AddDays(1).AddHours(17);
            date = new DateTimePicker { Format = DateTimePickerFormat.Custom, CustomFormat = "ddd, d MMM yyyy", Bounds = new Rectangle(x, y, S(190), S(24)), Value = def };
            time = new DateTimePicker { Format = DateTimePickerFormat.Custom, CustomFormat = "HH:mm", ShowUpDown = true, Bounds = new Rectangle(x + S(200), y, S(80), S(24)), Value = def };
            y += S(32);
            endOfDay = new CheckBox { Text = "No specific time (by end of day)", AutoSize = true, Location = new Point(x, y) };
            endOfDay.CheckedChanged += delegate { time.Enabled = !endOfDay.Checked; };

            int by = ClientSize.Height - S(44);
            var ok = new Button { Text = "Add", Bounds = new Rectangle(ClientSize.Width - S(186), by, S(80), S(30)) };
            var cancel = new Button { Text = "Cancel", Bounds = new Rectangle(ClientSize.Width - S(96), by, S(80), S(30)), DialogResult = DialogResult.Cancel };
            ok.Click += delegate
            {
                string t = what.Text.Trim();
                if (t.Length == 0) { what.Focus(); return; }
                ResultText = t;
                ResultAllDay = endOfDay.Checked;
                DateTime d = date.Value.Date;
                ResultDue = ResultAllDay ? d.AddDays(1).AddSeconds(-1) : d.AddHours(time.Value.Hour).AddMinutes(time.Value.Minute);
                DialogResult = DialogResult.OK;
                Close();
            };
            AcceptButton = ok;
            CancelButton = cancel;
            Controls.AddRange(new Control[] { l1, what, l2, date, time, endOfDay, ok, cancel });
        }
    }

    // ======================================================================= dark context menu
    sealed class DarkColors : ProfessionalColorTable
    {
        static readonly Color Bg = Theme.Card;
        static readonly Color Sel = Theme.Track;
        public override Color ToolStripDropDownBackground { get { return Bg; } }
        public override Color ImageMarginGradientBegin { get { return Bg; } }
        public override Color ImageMarginGradientMiddle { get { return Bg; } }
        public override Color ImageMarginGradientEnd { get { return Bg; } }
        public override Color MenuBorder { get { return Theme.Border; } }
        public override Color MenuItemBorder { get { return Sel; } }
        public override Color MenuItemSelected { get { return Sel; } }
        public override Color MenuItemSelectedGradientBegin { get { return Sel; } }
        public override Color MenuItemSelectedGradientEnd { get { return Sel; } }
        public override Color MenuItemPressedGradientBegin { get { return Sel; } }
        public override Color MenuItemPressedGradientEnd { get { return Sel; } }
        public override Color SeparatorDark { get { return Theme.Border; } }
        public override Color SeparatorLight { get { return Bg; } }
        public override Color CheckBackground { get { return Theme.Accent; } }
        public override Color CheckSelectedBackground { get { return Theme.AccentHover; } }
        public override Color CheckPressedBackground { get { return Theme.AccentHover; } }
        public override Color ButtonCheckedHighlight { get { return Theme.Accent; } }
    }
}
