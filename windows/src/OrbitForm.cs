using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using FormsTimer = System.Windows.Forms.Timer;

namespace DeskPip
{
    // A per-pixel-alpha window (no rectangle around it) that hosts the orbit cards.
    // Fully transparent pixels are click-through, so only the cards themselves catch the mouse.
    sealed class OrbitForm : Form
    {
        public readonly OrbitView View;
        readonly App app;
        readonly FormsTimer anim = new FormsTimer();
        readonly FormsTimer clock = new FormsTimer();
        Bitmap frame;
        float openTarget;
        int ticks;
        string lastHover = "";

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x80000 | 0x80 | 0x8;     // LAYERED | TOOLWINDOW | TOPMOST
                return cp;
            }
        }

        public OrbitForm(App app, float k)
        {
            this.app = app;
            View = new OrbitView(k);
            View.Focus = app.Focus;
            Text = "DeskPip";
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            KeyPreview = true;
            Size = new Size(View.W, View.H);
            anim.Interval = 15;
            anim.Tick += OnAnim;
            clock.Interval = 1000;
            clock.Tick += delegate { ticks++; RefreshData(false); Render(); };
        }

        public bool IsOpen { get { return Visible && openTarget > 0; } }

        public void ShowAt(int pipCenterX, int laneTop)
        {
            Rectangle sb = Screen.FromPoint(new Point(pipCenterX, laneTop)).Bounds;
            int left = Math.Max(sb.Left, Math.Min(sb.Right - View.W, pipCenterX - View.W / 2));
            View.Cx = (pipCenterX - left) / View.K;
            View.Selected = -1;
            View.Expand = 0;
            View.Open = 0;
            View.wasMoving = false;        // or the time since the last close would count as animation time
            View.AppsView = false;
            View.Mouse = new PointF(-1, -1);
            for (int i = 0; i < 3; i++) View.Ang[i] = new[] { 205f, 270f, 335f }[i];
            Bounds = new Rectangle(left, laneTop - View.H, View.W, View.H);
            RefreshData(true);
            openTarget = 1;
            Render();
            Show();
            Activate();
            anim.Start();
            clock.Start();
        }

        public void CloseAnimated()
        {
            if (!Visible) return;
            openTarget = 0;
            clock.Stop();
            anim.Start();
        }

        void OnAnim(object sender, EventArgs e)
        {
            bool moving = View.Step(openTarget);
            Render();
            if (!moving) anim.Stop();
            if (openTarget == 0 && View.Open < 0.02f)
            {
                anim.Stop();
                Hide();
                app.OnOrbitHidden();
            }
        }

        public void RefreshData(bool force)
        {
            View.Todos = app.AllTodos();
            View.NotionConfigured = app.Notion.Configured;
            View.NotionLoading = app.Notion.Loading;
            View.NotionError = app.Notion.Error;
            View.NotionLastOk = app.Notion.LastOk;
            View.Power = PowerInfo.Read();
            View.Cpu = app.Cpu.Value;
            float m; double used, total;
            MemInfo.Read(out m, out used, out total);
            View.Mem = m; View.MemUsed = used; View.MemTotal = total;
            View.UptimeSec = (long)(Native.GetTickCount64() / 1000UL);
            if (force || ticks % 3 == 0)
            {
                View.Track = Media.Now();
                if (View.AppsView) View.AppList = Apps.List((int)Math.Round(16 * View.K));
            }
        }

        // ------------------------------------------------------------- per-pixel alpha
        public void Render()
        {
            if (frame == null || frame.Width != View.W || frame.Height != View.H)
            {
                if (frame != null) frame.Dispose();
                frame = new Bitmap(View.W, View.H, PixelFormat.Format32bppArgb);
            }
            using (Graphics g = Graphics.FromImage(frame))
            {
                g.ScaleTransform(View.K, View.K);
                View.Paint(g);
            }
            if (IsHandleCreated) Push(frame);
        }

        [StructLayout(LayoutKind.Sequential)] struct PT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)] struct SZ { public int W, H; }
        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        struct BLEND { public byte Op, Flags, Alpha, Format; }
        [DllImport("user32.dll")] static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr dst, ref PT pos, ref SZ size, IntPtr src, ref PT srcPos, int key, ref BLEND blend, int flags);
        [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);

        void Push(Bitmap bmp)
        {
            IntPtr screen = GetDC(IntPtr.Zero), mem = CreateCompatibleDC(screen);
            IntPtr hbmp = IntPtr.Zero, old = IntPtr.Zero;
            try
            {
                hbmp = bmp.GetHbitmap(Color.FromArgb(0));
                old = SelectObject(mem, hbmp);
                var size = new SZ { W = bmp.Width, H = bmp.Height };
                var src = new PT();
                var pos = new PT { X = Left, Y = Top };
                var blend = new BLEND { Op = 0, Flags = 0, Alpha = 255, Format = 1 };
                UpdateLayeredWindow(Handle, screen, ref pos, ref size, mem, ref src, 0, ref blend, 2);
            }
            finally
            {
                ReleaseDC(IntPtr.Zero, screen);
                if (hbmp != IntPtr.Zero) { SelectObject(mem, old); DeleteObject(hbmp); }
                DeleteDC(mem);
            }
        }

        protected override void OnPaint(PaintEventArgs e) { }
        protected override void OnPaintBackground(PaintEventArgs e) { }

        // ------------------------------------------------------------- input
        PointF Logical(Point p) { return new PointF(p.X / View.K, p.Y / View.K); }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            View.Mouse = Logical(e.Location);
            Hit h = View.HitTest(View.Mouse);
            string key = h == null ? "" : h.Kind + ":" + (h.Tag == null ? "" : h.Tag.GetHashCode().ToString());
            Cursor = h != null ? Cursors.Hand : Cursors.Default;
            if (key != lastHover) { lastHover = key; if (!anim.Enabled) Render(); }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            View.Mouse = new PointF(-1, -1);
            lastHover = "";
            if (!anim.Enabled) Render();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            View.Wheel(e.Delta);
            anim.Start();
            Render();
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (e.Button == MouseButtons.Right)
            {
                Hit rh = View.HitTest(Logical(e.Location));
                if (rh != null && rh.Kind == "i_mail") Menu(new KeyValuePair<string, Action>("Mark as read", delegate { MarkMailRead((Mail)rh.Tag); }));
                else if (rh != null && rh.Kind == "i_chat") Menu(new KeyValuePair<string, Action>("Mark as read", delegate { MarkChatRead((Toast)rh.Tag); }));
                return;
            }
            if (e.Button != MouseButtons.Left) return;
            Hit h = View.HitTest(Logical(e.Location));
            if (h == null) return;
            switch (h.Kind)
            {
                case "chip": Select((int)h.Tag); break;
                case "close": View.Selected = -1; break;
                case "todo": app.ToggleTodo((TodoItem)h.Tag); break;
                case "del": app.DeleteReminder((TodoItem)h.Tag); break;
                case "del_notion": app.DeleteNotionTodo((TodoItem)h.Tag); break;

                case "add": app.AddReminder(); break;
                case "i_markall": if (View.InboxTab == 1) MarkAllChatsRead(); else MarkAllMailRead(); break;
                case "refresh": app.Notion.Refresh(); break;
                case "setup": app.OpenNotionSetup(); break;
                case "pg": View.FlowPage = (int)h.Tag; break;
                case "i_tab": View.InboxTab = (int)h.Tag; View.InboxScroll = 0; break;
                case "i_refresh": LoadInbox(true); break;
                case "i_setup": app.HideOrbit(); app.OpenBriefSetup(); return;
                case "i_mail": OpenMail((Mail)h.Tag); return;
                case "i_chat": ChatMenu((Toast)h.Tag); return;
                case "apps":
                    View.AppsView = true; View.AppScroll = 0;
                    View.AppList = Apps.List((int)Math.Round(16 * View.K));
                    break;
                case "back": View.AppsView = false; break;
                case "app": app.HideOrbit(); Apps.SwitchTo(((AppEntry)h.Tag).Hwnd); return;
                case "f_play": app.Focus.StartPause(); app.OnFocusChanged(); break;
                case "f_reset": app.Focus.Reset(); app.OnFocusChanged(); break;
                case "f_plus": app.Focus.Adjust(5); app.OnFocusChanged(); break;
                case "f_minus": app.Focus.Adjust(-5); app.OnFocusChanged(); break;
                case "m_prev": Media.Send(Media.Prev); RefreshTrackSoon(); break;
                case "m_play": Media.Send(Media.PlayPause); RefreshTrackSoon(); break;
                case "m_next": Media.Send(Media.Next); RefreshTrackSoon(); break;
            }
            RefreshData(false);
            anim.Start();
            Render();
        }

        void Select(int i)
        {
            View.Select(i);
            if (i == 2 && app.Notion.Configured) app.Notion.RefreshIfStale(60);
            if (i == 0) LoadInbox(false);
        }

        // ---- inbox actions
        void Menu(params KeyValuePair<string, Action>[] items)
        {
            var m = new ContextMenuStrip { ShowImageMargin = false };
            foreach (var it in items) { var act = it.Value; m.Items.Add(it.Key, null, delegate { act(); }); }
            app.MenuOpen = true;
            m.Closed += delegate { app.MenuOpen = false; BeginInvoke((Action)delegate { m.Dispose(); }); };
            m.Show(Cursor.Position);
        }

        void OpenMail(Mail m)
        {
            app.HideOrbit();
            Open("https://mail.google.com/mail/u/0/#inbox" + (m.GmId.Length > 0 ? "/" + m.GmId : ""));
        }

        void MarkMailRead(Mail m)
        {
            Settings c = app.Cfg;
            View.Mails.Remove(m);
            Render();
            string user = c.GmailUser, pw = c.GmailPassword;
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                try { Gmail.MarkRead(user, pw, m.Uid); }
                catch (Exception ex) { app.Ui(delegate { app.Say("Couldn't mark that email read: " + ex.Message, 5000); }); }
            });
        }

        // Marks every currently listed unread Gmail as read in one background pass.
        void MarkAllMailRead()
        {
            var toMark = new System.Collections.Generic.List<Mail>(View.Mails);
            View.Mails.Clear();
            Render();
            Settings c = app.Cfg;
            string user = c.GmailUser, pw = c.GmailPassword;
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                foreach (Mail m in toMark)
                {
                    try { Gmail.MarkRead(user, pw, m.Uid); }
                    catch { }   // best-effort; individual failures are silent to avoid spamming
                }
                app.Ui(delegate { app.Say("All " + toMark.Count + " mails marked as read.", 3500); });
            });
        }

        // WhatsApp Desktop can't be told "mark read" from outside, so Pip hides the message from its inbox.
        static readonly string WaReadFile = System.IO.Path.Combine(Settings.Dir, "wa_read.txt");
        static HashSet<long> waRead;
        static HashSet<long> WaRead()
        {
            if (waRead != null) return waRead;
            waRead = new HashSet<long>();
            try { if (System.IO.File.Exists(WaReadFile)) foreach (string l in System.IO.File.ReadAllLines(WaReadFile)) { long id; if (long.TryParse(l, out id)) waRead.Add(id); } } catch { }
            return waRead;
        }

        void MarkChatRead(Toast t)
        {
            View.Chats.Remove(t);
            Render();
            WaRead().Add(t.Id);
            SaveWaRead();
        }

        // Same limit as above: this clears them from Pip's inbox; WhatsApp itself keeps its unread badges.
        void MarkAllChatsRead()
        {
            int n = View.Chats.Count;
            var set = WaRead();
            foreach (Toast t in View.Chats) set.Add(t.Id);
            View.Chats.Clear();
            View.InboxScroll = 0;
            Render();
            SaveWaRead();
            app.Say(n + " WhatsApp message" + (n == 1 ? "" : "s") + " marked as read in Pip.", 3500);
        }

        static void SaveWaRead()
        {
            var keep = new List<string>();
            foreach (long id in WaRead()) keep.Add(id.ToString());
            if (keep.Count > 500) keep.RemoveRange(0, keep.Count - 500);
            try { System.IO.File.WriteAllLines(WaReadFile, keep.ToArray()); } catch { }
        }

        void ChatMenu(Toast t)
        {
            Menu(new KeyValuePair<string, Action>("View full message", delegate { ViewChat(t); }),
                 new KeyValuePair<string, Action>("Open chat", delegate { OpenChat(t); }));
        }

        void ViewChat(Toast t)
        {
            app.HideOrbit();
            var rows = new List<CardRow>();
            for (int i = 1; i < t.Texts.Count; i++) rows.Add(new CardRow { Head = t.Texts[i] });
            if (rows.Count == 0) rows.Add(new CardRow { Head = "(no text)" });
            app.ShowCard(t.Title, Theme.Green, rows, 30000, new KeyValuePair<string, Action>("Open chat", delegate { OpenChat(t); }));
        }

        // The notification has no chat link, so Pip opens WhatsApp and searches the sender's name.
        void OpenChat(Toast t)
        {
            app.HideOrbit();
            string name = System.Text.RegularExpressions.Regex.Replace(t.Title ?? "", @"\s*\(\d+ messages?\)\s*$", "").Trim();
            Open("whatsapp:");
            if (name.Length == 0) return;
            string keys = System.Text.RegularExpressions.Regex.Replace(name, @"[+^%~(){}\[\]]", "{$0}");
            var timer = new FormsTimer { Interval = 1800 };
            timer.Tick += delegate
            {
                timer.Stop(); timer.Dispose();
                try
                {
                    SendKeys.SendWait("^f");
                    System.Threading.Thread.Sleep(300);
                    SendKeys.SendWait(keys);
                    System.Threading.Thread.Sleep(900);
                    SendKeys.SendWait("{DOWN}{ENTER}");
                }
                catch { }
            };
            timer.Start();
        }

        static void Open(string url) { try { System.Diagnostics.Process.Start(url); } catch { } }

        // Inbox card: unread Gmail (last 2 days) and today's WhatsApp notifications, fetched off the UI thread.
        DateTime inboxAt = DateTime.MinValue;
        void LoadInbox(bool force)
        {
            Settings c = app.Cfg;
            View.GmailConfigured = c.GmailUser.Length > 0 && c.GmailPassword.Length > 0;
            if (View.InboxLoading || (!force && (DateTime.Now - inboxAt).TotalSeconds < 90)) return;
            View.InboxLoading = true;
            View.InboxError = null;
            bool gm = View.GmailConfigured;
            string user = c.GmailUser, pw = c.GmailPassword;
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                List<Mail> mails = null; var chats = new List<Toast>(); string err = null;
                try { if (gm) mails = Gmail.Unread(user, pw, DateTime.Now.AddDays(-2), 25); }
                catch (Exception ex) { err = "Gmail: " + ex.Message; }
                try
                {
                    foreach (var t in NotifDb.Since(DateTime.Today))
                        if (t.App == "whatsapp" && !t.IsCall) chats.Add(t);
                    chats.Sort((x, y) => y.Arrival.CompareTo(x.Arrival));
                }
                catch (Exception ex) { if (err == null) err = "WhatsApp: " + ex.Message; }
                app.Ui(delegate
                {
                    if (mails != null) { mails.Sort((x, y) => y.Date.CompareTo(x.Date)); View.Mails = mails; }
                    // filtered here, on the UI thread, so a load already running can't bring back just-cleared chats
                    var hidden = WaRead();
                    chats.RemoveAll(t => hidden.Contains(t.Id));
                    View.Chats = chats;
                    View.InboxError = err;
                    View.InboxLoading = false;
                    inboxAt = DateTime.Now;
                    if (Visible) Render();
                });
            });
        }

        void RefreshTrackSoon()
        {
            var t = new FormsTimer { Interval = 700 };
            Media.Changed();
            t.Tick += delegate { t.Stop(); t.Dispose(); if (Visible) { View.Track = Media.Now(); Render(); } };
            t.Start();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Escape) { if (View.Selected >= 0) View.Selected = -1; else app.HideOrbit(); }
            else if (e.KeyCode == Keys.D1 || e.KeyCode == Keys.NumPad1) Select(0);
            else if (e.KeyCode == Keys.D2 || e.KeyCode == Keys.NumPad2) Select(1);
            else if (e.KeyCode == Keys.D3 || e.KeyCode == Keys.NumPad3) Select(2);
            else return;
            anim.Start();
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            if (!app.MenuOpen && !app.DialogOpen) app.HideOrbit();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { anim.Dispose(); clock.Dispose(); if (frame != null) frame.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
