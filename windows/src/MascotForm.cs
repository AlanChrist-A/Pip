using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace DeskPip
{
    // The little transparent window Pip lives in. It is exactly as tall as the taskbar and
    // always sits inside the taskbar strip, so it never covers your actual screen.
    sealed class MascotForm : Form
    {
        public readonly Brain Brain = new Brain();
        readonly App app;
        readonly Timer timer = new Timer();
        Pose last;
        Rectangle lane;                        // the taskbar strip Pip is standing in right now
        Rectangle[] lanes = new Rectangle[0];  // every strip he can walk through, left to right
        float[] starts = new float[0];         // where each strip begins on that path (Brain.X counts along the path)
        int atX, atY, clip;
        float s, groundY;
        bool down, dragging, hovering, goneHandled;
        Point downPt;
        int grabOffset;

        public Rectangle Lane { get { return lane; } }
        public int CenterX { get { return Math.Min(Left + Width / 2, lane.Right - 1); } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x80 | 0x08000000 | 0x8;   // TOOLWINDOW (no Alt+Tab) | NOACTIVATE | TOPMOST
                return cp;
            }
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        public MascotForm(App app)
        {
            this.app = app;
            Text = "DeskPip";
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            BackColor = Color.Magenta;
            TransparencyKey = Color.Magenta;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
            Brain.Wander = app.Cfg.Wander;
            Relayout(true);
            timer.Interval = 33;
            timer.Tick += OnTick;
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            Brain.Greet();
            timer.Start();
            HookTaskbar();
            app.OnMascotReady();
        }

        // ------------------------------------------------------------- staying above the taskbar
        // Clicking the taskbar (or an app on it) makes Windows raise the taskbar above every other
        // "always on top" window, which hid Pip until the next 1-second check. Now Pip listens for
        // those moments and pops straight back on top (a few times, because the taskbar re-raises
        // itself during its click animation).
        delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int obj, int child, uint thread, uint time);
        [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc proc, uint pid, uint tid, uint flags);
        [DllImport("user32.dll")] static extern bool UnhookWinEvent(IntPtr hook);
        const uint EVENT_SYSTEM_FOREGROUND = 0x0003, EVENT_OBJECT_REORDER = 0x8004, EVENT_SYSTEM_MINIMIZEEND = 0x0017;
        WinEventProc proc;                     // kept in a field so it isn't garbage-collected
        IntPtr hookFg, hookReorder, hookMin;
        readonly Timer burst = new Timer { Interval = 40 };
        int burstLeft;
        const uint GW_HWNDPREV = 3, SWP_NOZORDER = 0x4;

        void HookTaskbar()
        {
            proc = OnWinEvent;
            hookFg = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, proc, 0, 0, 2);   // 2 = skip our own windows
            hookMin = SetWinEventHook(EVENT_SYSTEM_MINIMIZEEND, EVENT_SYSTEM_MINIMIZEEND, IntPtr.Zero, proc, 0, 0, 2);
            // z-order changes of the taskbar itself (filtered to the taskbar's process below)
            uint tbPid = 0;
            IntPtr tray = FindWindow("Shell_TrayWnd", null);
            if (tray != IntPtr.Zero) Native.GetWindowThreadProcessId(tray, out tbPid);
            if (tbPid != 0) hookReorder = SetWinEventHook(EVENT_OBJECT_REORDER, EVENT_OBJECT_REORDER, IntPtr.Zero, proc, tbPid, 0, 0);
            burst.Tick += delegate
            {
                KeepOnTop();
                if (--burstLeft <= 0) burst.Stop();
            };
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string cls, string title);

        void OnWinEvent(IntPtr hook, uint ev, IntPtr hwnd, int obj, int child, uint thread, uint time)
        {
            if (hwnd == Handle) return;
            KeepOnTop();
            burstLeft = 12;                    // re-assert for ~0.5 s while the taskbar animates
            if (!burst.Enabled) burst.Start();
        }

        // Finds the taskbar and sizes/places the window inside it.
        public void Relayout(bool first)
        {
            Rectangle home = FindLane();
            Rectangle[] found = FindLanes(home);
            if (!first && System.Linq.Enumerable.SequenceEqual(found, lanes)) return;
            lanes = found;
            s = Math.Max(2f, (float)Math.Round(home.Height * 0.72f / Sprite.H));
            int w = (int)(28 * s);
            int h = home.Height;
            groundY = h - (float)Math.Round((h - Sprite.H * s) * 0.3f);
            Brain.S = s;
            Brain.Headroom = Math.Max(4f, groundY - Sprite.H * s - 1f);
            // The home strip keeps its real position; its neighbours follow on from it without gaps. (Screens with
            // different scaling look far apart to this process even when they touch.)
            starts = new float[lanes.Length];
            int hm = Array.IndexOf(lanes, home);
            starts[hm] = home.Left;
            for (int i = hm + 1; i < lanes.Length; i++) starts[i] = starts[i - 1] + lanes[i - 1].Width;
            for (int i = hm - 1; i >= 0; i--) starts[i] = starts[i + 1] - lanes[i].Width;
            Brain.LaneL = starts[0];
            Brain.LaneR = Math.Max(starts[0], starts[lanes.Length - 1] + lanes[lanes.Length - 1].Width - w);
            if (first)
            {
                float x = app.Cfg.LastX;
                Brain.X = (x >= Brain.LaneL && x <= Brain.LaneR) ? x : home.Left + home.Width * 0.68f;
            }
            Brain.X = Math.Max(Brain.LaneL, Math.Min(Brain.LaneR, Brain.X));
            int k = LaneAt(Brain.X);
            lane = lanes[k];
            atX = lane.Left + (int)Math.Round(Brain.X - starts[k]);
            atY = lane.Bottom - h;
            Bounds = new Rectangle(atX, atY, w, h);
            Clip();
            last = null;
            Invalidate();
        }

        // The home taskbar plus the matching strip of every screen beside it, left to right.
        static Rectangle[] FindLanes(Rectangle home)
        {
            var all = new System.Collections.Generic.List<Rectangle>();
            all.Add(home);
            Screen[] screens = Screen.AllScreens;
            Array.Sort(screens, delegate(Screen a, Screen b) { return a.Bounds.Left.CompareTo(b.Bounds.Left); });
            int left = 0;
            foreach (Screen sc in screens)
            {
                if (sc.Primary) continue;
                int th = sc.Bounds.Bottom - sc.WorkingArea.Bottom;
                if (th < 24) th = home.Height;
                var r = new Rectangle(sc.Bounds.Left, sc.Bounds.Bottom - th, sc.Bounds.Width, th);
                if (r.Right <= home.Left) all.Insert(left++, r);
                else if (r.Left >= all[all.Count - 1].Right) all.Add(r);      // screens above or below are left out
            }
            return all.ToArray();
        }

        // Which strip a point on the path belongs to.
        int LaneAt(float x)
        {
            for (int i = lanes.Length - 1; i > 0; i--) if (x >= starts[i]) return i;
            return 0;
        }

        // Screen position to path position, for dragging.
        float ToPath(int x)
        {
            for (int i = lanes.Length - 1; i > 0; i--) if (x >= lanes[i].Left) return starts[i] + x - lanes[i].Left;
            return starts[0] + Math.Min(x - lanes[0].Left, lanes[0].Width);
        }

        // While Pip steps off one screen, the part of him past its edge is hidden, or it would show at the wrong
        // height on the next one.
        void Clip()
        {
            int show = Math.Max(0, Math.Min(Width, lane.Right - atX));
            if (show == clip) return;
            clip = show;
            Region old = Region;
            Region = show < Width && lane != lanes[lanes.Length - 1] ? new Region(new Rectangle(0, 0, show, Height)) : null;
            if (old != null) old.Dispose();
        }

        static Rectangle FindLane()
        {
            Screen pr = Screen.PrimaryScreen;
            Rectangle bounds = pr.Bounds;
            var abd = new Native.APPBARDATA();
            abd.cbSize = Marshal.SizeOf(typeof(Native.APPBARDATA));
            try
            {
                if (Native.SHAppBarMessage(Native.ABM_GETTASKBARPOS, ref abd) != IntPtr.Zero && abd.uEdge == Native.ABE_BOTTOM)
                {
                    Rectangle r = Rectangle.FromLTRB(abd.rc.Left, abd.rc.Top, abd.rc.Right, abd.rc.Bottom);
                    r.Intersect(bounds);
                    if (r.Height >= 24 && r.Width > 200) return r;
                }
            }
            catch { }
            int th = bounds.Bottom - pr.WorkingArea.Bottom;
            if (th < 24) th = 48;    // auto-hide taskbar or unusual layout
            return new Rectangle(bounds.Left, bounds.Bottom - th, bounds.Width, th);
        }

        // Keeps Pip just above the taskbar and no higher. Other always-on-top overlays (such as the
        // Wispr Flow capsule, which never takes focus) keep their place, and nothing is touched at
        // all while Pip is already above the taskbar.
        public void KeepOnTop()
        {
            if (!Visible) return;
            bool home = Screen.PrimaryScreen.Bounds.Contains(lane.Left, lane.Top);
            IntPtr tray = FindWindow(home ? "Shell_TrayWnd" : "Shell_SecondaryTrayWnd", null);
            if (tray == IntPtr.Zero) return;
            IntPtr above = Native.GetWindow(tray, GW_HWNDPREV);
            IntPtr justAboveTray = above;
            for (int i = 0; i < 256 && above != IntPtr.Zero; i++)
            {
                if (above == Handle) return;
                above = Native.GetWindow(above, GW_HWNDPREV);
            }
            Native.SetWindowPos(Handle, justAboveTray == IntPtr.Zero ? Native.HWND_TOPMOST : justAboveTray, 0, 0, 0, 0,
                Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        }

        void OnTick(object sender, EventArgs e)
        {
            if (hovering && !dragging) Brain.CursorDX = Cursor.Position.X - CenterX;
            Brain.Tick();
            int k = LaneAt(Brain.X);
            int nx = lanes[k].Left + (int)Math.Round(Brain.X - starts[k]);
            int ny = lanes[k].Bottom - Height;
            bool crossed = lanes[k] != lane;
            lane = lanes[k];
            if (nx != atX || ny != atY)
            {
                atX = nx; atY = ny;
                Native.SetWindowPos(Handle, IntPtr.Zero, nx, ny, 0, 0,
                    Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | SWP_NOZORDER);   // walking never changes the layer
                Clip();
            }
            if (crossed) KeepOnTop();                                            // now standing on another screen's taskbar
            if (!Brain.P.Same(last))
            {
                last = Brain.P.Clone();
                Invalidate();
            }
            int iv = Brain.Interval;
            if (timer.Interval != iv) timer.Interval = iv;
            if (Brain.Gone && !goneHandled) { goneHandled = true; app.OnGone(); }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Color.Magenta);
            Sprite.Draw(e.Graphics, Brain.P, s, Width / 2f, groundY);
        }

        protected override void OnPaintBackground(PaintEventArgs e) { }

        // ------------------------------------------------------------- mouse
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            down = true;
            downPt = Cursor.Position;
            grabOffset = Cursor.Position.X - Left;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (down && !dragging && Math.Abs(Cursor.Position.X - downPt.X) > 5)
            {
                dragging = true;
                Brain.StartDrag();
                app.HideBubble();
                timer.Interval = 33;
            }
            if (dragging) Brain.DragTo(ToPath(Cursor.Position.X) - grabOffset);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Left)
            {
                if (dragging)
                {
                    dragging = false;
                    Brain.Drop();
                    app.Cfg.LastX = Brain.X;
                    app.Cfg.Save();
                }
                else if (down)
                {
                    Brain.OnClick();
                    app.TogglePanel();
                }
                down = false;
                timer.Interval = Brain.Interval;
            }
            else if (e.Button == MouseButtons.Right)
            {
                app.ShowMenu(Cursor.Position);
            }
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            hovering = true;
            Brain.OnHover(true, Cursor.Position.X - CenterX);
            timer.Interval = Brain.Interval;
            if (!dragging) app.OnHoverStart();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            hovering = false;
            Brain.OnHover(false, 0);
            app.OnHoverEnd();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                timer.Dispose();
                burst.Dispose();
                if (hookFg != IntPtr.Zero) UnhookWinEvent(hookFg);
                if (hookMin != IntPtr.Zero) UnhookWinEvent(hookMin);
                if (hookReorder != IntPtr.Zero) UnhookWinEvent(hookReorder);
            }
            base.Dispose(disposing);
        }
    }
}
