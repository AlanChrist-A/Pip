using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Text;

namespace DeskPip
{
    // CPU % from GetSystemTimes deltas: no PerformanceCounter (those are slow and memory-hungry).
    sealed class CpuMeter
    {
        ulong lastIdle, lastTotal;
        public float Value = -1f;

        static ulong U(Native.FILETIME f) { return ((ulong)f.High << 32) | f.Low; }

        public void Sample()
        {
            Native.FILETIME idle, kernel, user;
            if (!Native.GetSystemTimes(out idle, out kernel, out user)) return;
            ulong i = U(idle), total = U(kernel) + U(user);
            if (lastTotal != 0 && total > lastTotal)
            {
                ulong dt = total - lastTotal, di = i - lastIdle;
                Value = Math.Max(0f, Math.Min(100f, 100f * (dt - di) / dt));
            }
            lastIdle = i;
            lastTotal = total;
        }
    }

    sealed class PowerInfo
    {
        public bool HasBattery, OnAC, Charging, Saver;
        public int Percent = -1;
        public int SecondsLeft = -1;

        public static PowerInfo Read()
        {
            var r = new PowerInfo();
            Native.SYSTEM_POWER_STATUS s;
            if (!Native.GetSystemPowerStatus(out s)) return r;
            r.OnAC = s.ACLineStatus == 1;
            r.HasBattery = (s.BatteryFlag & 128) == 0 && s.BatteryFlag != 255;
            r.Charging = (s.BatteryFlag & 8) != 0;
            r.Saver = s.SystemStatusFlag == 1;
            r.Percent = s.BatteryLifePercent <= 100 ? s.BatteryLifePercent : -1;
            r.SecondsLeft = s.BatteryLifeTime;
            return r;
        }

        public string BatteryText()
        {
            if (!HasBattery) return "No battery";
            string p = Percent >= 0 ? Percent + "%" : "?";
            if (Charging) return p + " · Charging";
            if (OnAC && Percent >= 99) return p + " · Full";
            if (OnAC) return p + " · Not charging";
            return p;
        }

        public string PowerText()
        {
            string src;
            if (OnAC) src = "Plugged in";
            else if (SecondsLeft > 0) src = "On battery · " + Fmt.Duration(SecondsLeft) + " left";
            else src = "On battery";
            return Saver ? src + " · Saver on" : src;
        }
    }

    static class MemInfo
    {
        public static void Read(out float percent, out double usedGb, out double totalGb)
        {
            var m = new Native.MEMORYSTATUSEX();
            percent = -1; usedGb = 0; totalGb = 0;
            if (!Native.GlobalMemoryStatusEx(m)) return;
            totalGb = m.ullTotalPhys / 1073741824.0;
            usedGb = (m.ullTotalPhys - m.ullAvailPhys) / 1073741824.0;
            percent = m.dwMemoryLoad;
        }
    }

    static class Fmt
    {
        public static string Duration(long seconds)
        {
            long h = seconds / 3600, m = (seconds % 3600) / 60;
            if (h > 0) return h + " h " + m + " m";
            return m + " m";
        }
    }

    sealed class AppEntry
    {
        public string Name, Title, Key;
        public IntPtr Hwnd;
        public int Windows = 1;
        public Bitmap Icon;
    }

    // Lists the "real" app windows the way Alt+Tab does: visible, unowned, not tool windows, not cloaked.
    static class Apps
    {
        static readonly Dictionary<string, string> names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        static readonly Dictionary<string, Bitmap> icons = new Dictionary<string, Bitmap>(StringComparer.OrdinalIgnoreCase);
        static readonly HashSet<string> skipClasses = new HashSet<string> { "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd" };

        public static List<AppEntry> List(int iconSize)
        {
            var result = new List<AppEntry>();
            var byKey = new Dictionary<string, AppEntry>();
            uint self = (uint)Process.GetCurrentProcess().Id;

            Native.EnumWindows(delegate (IntPtr h, IntPtr l)
            {
                if (!Native.IsWindowVisible(h)) return true;
                if (Native.GetWindow(h, Native.GW_OWNER) != IntPtr.Zero) return true;
                int ex = Native.GetWindowLong(h, Native.GWL_EXSTYLE);
                if ((ex & 0x80) != 0) return true;                 // tool window
                if ((ex & 0x08000000) != 0) return true;           // no-activate overlays
                int len = Native.GetWindowTextLength(h);
                if (len == 0) return true;
                int cloaked;
                if (Native.DwmGetWindowAttribute(h, Native.DWMWA_CLOAKED, out cloaked, 4) == 0 && cloaked != 0) return true;
                if (skipClasses.Contains(Native.ClassOf(h))) return true;
                uint pid;
                Native.GetWindowThreadProcessId(h, out pid);
                if (pid == self) return true;

                var sb = new StringBuilder(len + 1);
                Native.GetWindowText(h, sb, sb.Capacity);
                string title = sb.ToString();
                string path = Native.ProcessPath(pid);
                string exe = path != null ? Path.GetFileNameWithoutExtension(path) : "";

                // Store apps (Settings, Calculator…) all live inside ApplicationFrameHost: use the title as the name
                bool frameHost = exe.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase);
                string key = frameHost ? "afh:" + title : (path ?? ("pid:" + pid));

                AppEntry e;
                if (byKey.TryGetValue(key, out e)) { e.Windows++; return true; }
                e = new AppEntry { Key = key, Hwnd = h, Title = title };
                e.Name = frameHost ? title : FriendlyName(path, exe);
                if (frameHost) e.Title = "Windows app";
                e.Icon = path != null && !frameHost ? IconFor(path, iconSize) : null;
                byKey[key] = e;
                result.Add(e);
                return true;
            }, IntPtr.Zero);
            return result;
        }

        internal static string FriendlyName(string path, string exe)
        {
            if (path == null) return string.IsNullOrEmpty(exe) ? "App" : exe;
            string n;
            if (names.TryGetValue(path, out n)) return n;
            try
            {
                var v = FileVersionInfo.GetVersionInfo(path);
                n = !string.IsNullOrWhiteSpace(v.FileDescription) ? v.FileDescription.Trim()
                  : !string.IsNullOrWhiteSpace(v.ProductName) ? v.ProductName.Trim() : exe;
            }
            catch { n = exe; }
            if (n.Length > 40) n = n.Substring(0, 40);
            names[path] = n;
            return n;
        }

        static Bitmap IconFor(string path, int size)
        {
            Bitmap b;
            if (icons.TryGetValue(path, out b)) return b;
            b = null;
            try
            {
                using (Icon ic = Icon.ExtractAssociatedIcon(path))
                {
                    if (ic != null)
                    {
                        b = new Bitmap(size, size);
                        using (var g = Graphics.FromImage(b))
                        using (var big = ic.ToBitmap())
                        {
                            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                            g.DrawImage(big, 0, 0, size, size);
                        }
                    }
                }
            }
            catch { b = null; }
            if (icons.Count > 80) { foreach (var old in icons.Values) if (old != null) old.Dispose(); icons.Clear(); }
            icons[path] = b;
            return b;
        }

        public static void SwitchTo(IntPtr h)
        {
            if (Native.IsIconic(h)) Native.ShowWindow(h, Native.SW_RESTORE);
            Native.SetForegroundWindow(h);
        }
    }
}
