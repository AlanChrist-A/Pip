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
        Rectangle lane;
        float s, groundY;
        bool down, dragging, hovering, goneHandled;
        Point downPt;
        int grabOffset;

        public Rectangle Lane { get { return lane; } }
        public int CenterX { get { return Left + Width / 2; } }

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
            Rectangle l = FindLane();
            if (!first && l == lane) return;
            lane = l;
            s = Math.Max(2f, (float)Math.Round(lane.Height * 0.72f / Sprite.H));
            int w = (int)(28 * s);
            int h = lane.Height;
            groundY = h - (float)Math.Round((h - Sprite.H * s) * 0.3f);
            Brain.S = s;
            Brain.Headroom = Math.Max(4f, groundY - Sprite.H * s - 1f);
            Brain.LaneL = lane.Left;
            Brain.LaneR = Math.Max(lane.Left, lane.Right - w);
            if (first)
            {
                float x = app.Cfg.LastX;
                Brain.X = (x >= Brain.LaneL && x <= Brain.LaneR) ? x : lane.Left + lane.Width * 0.68f;
            }
            Brain.X = Math.Max(Brain.LaneL, Math.Min(Brain.LaneR, Brain.X));
            Bounds = new Rectangle((int)Math.Round(Brain.X), lane.Top, w, h);
            last = null;
            Invalidate();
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
            IntPtr tray = FindWindow("Shell_TrayWnd", null);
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
            int nx = (int)Math.Round(Brain.X);
            if (nx != Left)
                Native.SetWindowPos(Handle, IntPtr.Zero, nx, lane.Top, 0, 0,
                    Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | SWP_NOZORDER);   // walking never changes the layer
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
            if (dragging) Brain.DragTo(Cursor.Position.X - grabOffset);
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
