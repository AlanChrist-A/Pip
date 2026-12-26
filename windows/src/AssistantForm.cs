using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using FormsTimer = System.Windows.Forms.Timer;

namespace DeskPip
{
    // The small capsule above Pip: shows what Pip hears, lets you type a command, and shows replies.
    sealed class AssistantForm : Form
    {
        public event Action<string> Submitted;
        public event Action Dismissed;
        public Func<bool> SwallowM;                   // true while Ctrl+M is held down for Wispr push-to-talk
        public event Action<bool> ModeToggled;
        public bool CloudMode = true;
        readonly Button btnMode;

        readonly float k;
        readonly TextBox input;
        readonly TextBox body;
        readonly FlowLayoutPanel buttons;
        readonly FormsTimer pulse = new FormsTimer();
        readonly FormsTimer hideTimer = new FormsTimer();
        string state = "PIP";
        Color stateColor = Theme.Accent;
        bool activateOnShow;
        int pulseTick;
        int anchorX, anchorTop;
        readonly Font fState, fInput, fBody, fBtn;

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, string l);

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x80 | 0x8;                 // TOOLWINDOW | TOPMOST
                return cp;
            }
        }
        protected override bool ShowWithoutActivation { get { return !activateOnShow; } }

        int S(float v) { return (int)Math.Round(v * k); }

        public AssistantForm(float k)
        {
            this.k = k;
            Text = "DeskPip assistant";
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            KeyPreview = true;
            BackColor = Theme.Bg;
            AutoScaleMode = AutoScaleMode.None;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            fState = new Font("Segoe UI Semibold", 7.5f);
            fInput = new Font("Segoe UI", 11f);
            fBody = new Font("Segoe UI", 9.5f);
            fBtn = new Font("Segoe UI Semibold", 8.5f);

            input = new TextBox
            {
                BorderStyle = BorderStyle.None,
                BackColor = Theme.Card,
                ForeColor = Theme.Text,
                Font = fInput,
            };
            input.KeyPress += delegate (object s, KeyPressEventArgs e)
            {
                var sw = SwallowM;
                if (sw != null && sw() && (e.KeyChar == 'm' || e.KeyChar == 'M')) e.Handled = true;
            };
            input.KeyDown += delegate (object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter)
                {
                    e.SuppressKeyPress = true;
                    string t = input.Text.Trim();
                    if (t.Length > 0) { var h = Submitted; if (h != null) h(t); }
                }
            };
            body = new TextBox
            {
                Multiline = true,
                ReadOnly = true,
                BorderStyle = BorderStyle.None,
                BackColor = Theme.Bg,
                ForeColor = Theme.Sub,
                Font = fBody,
                TabStop = false,
                Visible = false,
                ScrollBars = ScrollBars.None,
            };
            buttons = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = true,
                BackColor = Theme.Bg,
                Visible = false,
                Padding = new Padding(0),
                Margin = new Padding(0),
            };
btnMode = new Button
            {
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(32, 32, 38),
                ForeColor = Theme.Accent,
                Font = new Font("Segoe UI Semibold", 8f),
                Cursor = Cursors.Hand,
                TabStop = false,
            };
            btnMode.FlatAppearance.BorderSize = 1;
            btnMode.FlatAppearance.BorderColor = Color.FromArgb(55, 55, 68);
            btnMode.FlatAppearance.MouseOverBackColor = Color.FromArgb(48, 48, 58);
            btnMode.Click += delegate
            {
                CloudMode = !CloudMode;
                UpdateModeButton();
                var h = ModeToggled;
                if (h != null) h(CloudMode);
            };
            UpdateModeButton();
            Controls.Add(input);
            Controls.Add(body);
            Controls.Add(buttons);
            Controls.Add(btnMode);

            pulse.Interval = 120;
            pulse.Tick += delegate { pulseTick++; Invalidate(new Rectangle(0, 0, Width, S(30))); };
            hideTimer.Tick += delegate
            {
                hideTimer.Stop();
                if (Bounds.Contains(Cursor.Position) || input.Focused && input.Text.Length > 0 && !input.ReadOnly) { hideTimer.Start(); return; }
                Close_();
            };
            Width = S(380);
            Layout_();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Native.RoundCorners(Handle, false, Theme.BorderRgb);
            try { SendMessage(input.Handle, 0x1501, (IntPtr)1, "Type a command or ask anything\u2026"); } catch { }   // placeholder
        }

        public void Anchor_(int x, int top) { anchorX = x; anchorTop = top; }

        // ------------------------------------------------------------- modes
        float level = -1;

        // live microphone level shown as a thin bar under the header while listening
        public void SetLevel(float l)
        {
            level = l;
            Invalidate(new Rectangle(0, S(22), Width, S(8)));
        }

        public void ShowListening() { ShowListening("LISTENING\u2026 (pause to finish)"); }

        public void ShowListening(string label)
        {
            level = 0;
            SetState(label, Theme.Accent, true);
            input.ReadOnly = true;
            input.Text = "";
            ClearBody();
            Present(false);
        }

        public void SetPartial(string text)
        {
            input.Text = text;
            input.SelectionStart = input.Text.Length;
        }

        public void ShowTyping()
        {
            level = -1;
            try { SendMessage(input.Handle, 0x1501, (IntPtr)1, "Type a command or ask anything\u2026"); } catch { }
            SetState("ASK PIP", Theme.Accent, false);
            input.ReadOnly = false;
            input.Text = "";
            ClearBody();
            Present(true);
            input.Focus();
        }

        // For words from the phone: visible, but the keyboard stays with whatever the user is typing in.
        public void ShowQuiet()
        {
            level = -1;
            input.ReadOnly = false;
            ClearBody();
            Present(false);
        }

        public void SetCommandText(string t) { input.Text = t; }

        // Returns the current text-box content -- used by Wispr auto-submit.
        public string GetInputText() { return input.Text ?? ""; }

        // after an answer: the box becomes a "follow-up" field (click it to type)
        public void AllowFollowUp()
        {
            level = -1;
            input.ReadOnly = false;
            input.Text = "";
            try { SendMessage(input.Handle, 0x1501, (IntPtr)1, "Ask a follow-up\u2026 (or press the talk shortcut)"); } catch { }
            if (activateOnShow) input.Focus();
        }

        public void SetState(string s, Color c, bool pulsing)
        {
            if (!pulsing) level = -1;
            state = s;
            stateColor = c;
            if (pulsing) pulse.Start(); else pulse.Stop();
            Invalidate();
        }

        public void Log(string line)
        {
            body.Text = body.Text.Length == 0 ? line : body.Text + "\r\n" + line;
            body.ForeColor = Theme.Sub;
            body.Visible = true;
            Layout_();
        }

        public string Body { get { return body.Text; } }        // also after closing: the phone may still be reading

        public void ShowReply(string text)
        {
            body.Text = text.Replace("\r\n", "\n").Replace("\n", "\r\n");
            body.ForeColor = Theme.Text;
            body.Visible = true;
            Layout_();
        }

        public void ClearBody()
        {
            body.Text = "";
            body.Visible = false;
            SetButtons();
        }

        public void SetButtons(params KeyValuePair<string, Action>[] items)
        {
            buttons.SuspendLayout();
            foreach (Control c in buttons.Controls) c.Dispose();
            buttons.Controls.Clear();
            foreach (var it in items)
            {
                var b = new Button
                {
                    Text = it.Key,
                    FlatStyle = FlatStyle.Flat,
                    BackColor = buttons.Controls.Count == 0 ? Theme.Accent : Theme.Card,
                    ForeColor = buttons.Controls.Count == 0 ? Color.White : Theme.Text,
                    Font = fBtn,
                    AutoSize = true,
                    AutoSizeMode = AutoSizeMode.GrowAndShrink,
                    Padding = new Padding(S(6), S(1), S(6), S(1)),
                    Margin = new Padding(0, 0, S(6), S(4)),
                    Cursor = Cursors.Hand,
                    TabStop = false,
                };
                b.FlatAppearance.BorderSize = 0;
                b.FlatAppearance.MouseOverBackColor = buttons.Controls.Count == 0 ? Theme.AccentHover : Theme.CardHover;
                Action act = it.Value;
                b.Click += delegate { act(); };
                buttons.Controls.Add(b);
            }
            buttons.ResumeLayout();
            buttons.Visible = items.Length > 0;
            Layout_();
        }

        public void HideAfter(int ms)
        {
            hideTimer.Stop();
            if (ms <= 0) return;
            hideTimer.Interval = ms;
            hideTimer.Start();
        }

        public void Close_()
        {
            hideTimer.Stop();
            pulse.Stop();
            if (Visible) Hide();
            var h = Dismissed; if (h != null) h();
        }

        void Present(bool activate)
        {
            hideTimer.Stop();
            activateOnShow = activate;
            Layout_();
            if (!Visible) Show();
            Native.SetWindowPos(Handle, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | (activate ? 0u : Native.SWP_NOACTIVATE));
            if (activate) { Activate(); }
        }

public void UpdateModeButton()
        {
            btnMode.Text = CloudMode ? "⚡ Cloud" : "💻 Local";
            btnMode.ForeColor = CloudMode ? Theme.Accent : Theme.Green;
        }

        // ------------------------------------------------------------- layout + paint
        void Layout_()
        {
            int pad = S(12);
            int w = S(380);
            int y = S(30);
int mbw = S(72), mbh = S(20);
            btnMode.SetBounds(w - S(88) - mbw, S(5), mbw, mbh);
            input.SetBounds(pad + S(8), y + S(7), w - 2 * pad - S(16), S(22));
            y += S(36) + S(8);
            if (body.Visible)
            {
                Size need = TextRenderer.MeasureText(body.Text, fBody, new Size(w - 2 * pad - S(4), 4000), TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl);
                int h = Math.Min(S(260), need.Height + S(6));
                body.ScrollBars = need.Height + S(6) > S(260) ? ScrollBars.Vertical : ScrollBars.None;
                body.SetBounds(pad + S(2), y, w - 2 * pad - S(2), h);
                y += h + S(8);
            }
            if (buttons.Visible)
            {
                buttons.SetBounds(pad, y, w - 2 * pad, S(60));
                Size pref = buttons.GetPreferredSize(new Size(w - 2 * pad, 0));
                buttons.Height = Math.Max(S(26), pref.Height);
                y += buttons.Height + S(4);
            }
            int height = y + S(4);
            Rectangle wa = Screen.FromPoint(new Point(anchorX, anchorTop)).Bounds;
            int x = Math.Max(wa.Left + S(8), Math.Min(wa.Right - w - S(8), anchorX - w / 2));
            Bounds = new Rectangle(x, anchorTop - height - S(10), w, height);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Theme.Bg);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float a = state.StartsWith("LISTEN") || state.StartsWith("THINK") ? 0.45f + 0.55f * (float)Math.Abs(Math.Sin(pulseTick * 0.35)) : 1f;
            using (var b = new SolidBrush(Color.FromArgb((int)(255 * a), stateColor))) g.FillEllipse(b, S(14), S(12), S(7), S(7));
            TextRenderer.DrawText(g, state, fState, new Point(S(26), S(9)), stateColor, Theme.Bg, TextFormatFlags.NoPadding);
            if (level >= 0)
            {
                int bw = Width - S(28);
                using (var b = new SolidBrush(Theme.Track)) g.FillRectangle(b, S(14), S(24), bw, S(3));
                using (var b = new SolidBrush(Theme.Accent)) g.FillRectangle(b, S(14), S(24), (int)(bw * Math.Max(0.02f, Math.Min(1f, level))), S(3));
            }
            TextRenderer.DrawText(g, "Esc to close", fState, new Rectangle(0, S(9), Width - S(14), S(14)), Theme.Faint, Theme.Bg, TextFormatFlags.Right | TextFormatFlags.NoPadding);
            var r = new Rectangle(S(12), S(30), Width - S(24), S(36));
            using (var p = new GraphicsPath())
            {
                int d = S(16);
                p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
                p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
                p.CloseFigure();
                using (var b = new SolidBrush(Theme.Card)) g.FillPath(b, p);
            }
        }

        protected override void OnPaintBackground(PaintEventArgs e) { }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Escape) { e.Handled = true; e.SuppressKeyPress = true; Close_(); }
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            // Clicking elsewhere on the screen does NOT close the popup.
            // Only pressing Escape closes it (see OnKeyDown).
            // This prevents accidental dismissal when the user mistouches while recording.
        }
    }
}
