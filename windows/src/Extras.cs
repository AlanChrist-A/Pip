using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace DeskPip
{
    // ======================================================================= reminders you add from Pip
    sealed class LocalReminders
    {
        public readonly List<TodoItem> Items = new List<TodoItem>();
        static readonly string FilePath = Path.Combine(Settings.Dir, "reminders.txt");

        public LocalReminders() { Load(); }

        void Load()
        {
            if (!File.Exists(FilePath)) return;
            try
            {
                foreach (string line in File.ReadAllLines(FilePath))
                {
                    string[] p = line.Split('\t');
                    if (p.Length < 5 || line.StartsWith("#")) continue;
                    var it = new TodoItem { Id = p[0], Local = true };
                    long ticks;
                    if (p[1].Length > 0 && long.TryParse(p[1], out ticks)) it.Due = new DateTime(ticks, DateTimeKind.Local);
                    it.AllDay = p[2] == "1";
                    it.Checked = p[3] == "1";
                    it.Text = p[4];
                    // tidy up: ticked reminders whose deadline passed over a week ago disappear
                    if (it.Checked && it.Due.HasValue && (DateTime.Now - it.Due.Value).TotalDays > 7) continue;
                    Items.Add(it);
                }
            }
            catch { }
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Settings.Dir);
                var sb = new StringBuilder("# id\tdue-ticks\tall-day\tdone\ttext\r\n");
                foreach (var it in Items)
                    sb.Append(it.Id).Append('\t')
                      .Append(it.Due.HasValue ? it.Due.Value.Ticks.ToString(CultureInfo.InvariantCulture) : "").Append('\t')
                      .Append(it.AllDay ? "1" : "0").Append('\t')
                      .Append(it.Checked ? "1" : "0").Append('\t')
                      .Append(it.Text.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ')).Append("\r\n");
                File.WriteAllText(FilePath, sb.ToString());
            }
            catch { }
        }

        public void Add(string text, DateTime? due, bool allDay)
        {
            Items.Add(new TodoItem { Id = "local:" + Guid.NewGuid().ToString("N"), Text = text, Due = due, AllDay = allDay, Local = true });
            Save();
        }

        public void Remove(TodoItem it) { Items.Remove(it); Save(); }
    }

    // ======================================================================= nagging schedule
    // The closer the deadline, the more often Pip speaks up. Last-reminded times survive restarts.
    sealed class ReminderScheduler
    {
        readonly Dictionary<string, DateTime> last = new Dictionary<string, DateTime>();
        static readonly string FilePath = Path.Combine(Settings.Dir, "reminded.txt");
        DateTime lastAny = DateTime.MinValue;

        public ReminderScheduler()
        {
            try
            {
                if (File.Exists(FilePath))
                    foreach (string line in File.ReadAllLines(FilePath))
                    {
                        string[] p = line.Split('\t');
                        long t;
                        if (p.Length == 2 && long.TryParse(p[1], out t)) last[p[0]] = new DateTime(t);
                    }
            }
            catch { }
        }

        void Save()
        {
            try
            {
                Directory.CreateDirectory(Settings.Dir);
                var sb = new StringBuilder();
                foreach (var kv in last)
                    if ((DateTime.Now - kv.Value).TotalDays < 30) sb.Append(kv.Key).Append('\t').Append(kv.Value.Ticks).Append("\r\n");
                File.WriteAllText(FilePath, sb.ToString());
            }
            catch { }
        }

        public static TimeSpan Interval(TimeSpan left)
        {
            double h = left.TotalHours;
            if (h < 0) return TimeSpan.FromHours(2);            // overdue: every 2 h until ticked
            if (left.TotalMinutes <= 10) return TimeSpan.FromMinutes(3);
            if (h <= 1) return TimeSpan.FromMinutes(10);
            if (h <= 6) return TimeSpan.FromMinutes(30);
            if (h <= 24) return TimeSpan.FromHours(2);
            if (h <= 48) return TimeSpan.FromHours(6);
            if (h <= 24 * 7) return TimeSpan.FromHours(12);
            return TimeSpan.FromHours(24);
        }

        // Returns the single most urgent reminder that is due to be announced now (or null).
        public TodoItem Next(IEnumerable<TodoItem> items)
        {
            if ((DateTime.Now - lastAny).TotalSeconds < 45) return null;    // never two in a row
            TodoItem best = null;
            foreach (var it in items)
            {
                if (it.Checked || !it.Due.HasValue || it.Id == null) continue;
                TimeSpan left = it.Left;
                if (left.TotalDays < -3) continue;                           // long overdue: give up nagging
                DateTime prev;
                if (last.TryGetValue(it.Id, out prev) && DateTime.Now - prev < Interval(left)) continue;
                if (best == null || left < best.Left) best = it;
            }
            return best;
        }

        public void Mark(TodoItem it)
        {
            last[it.Id] = DateTime.Now;
            lastAny = DateTime.Now;
            Save();
        }

        public static string Message(TodoItem it)
        {
            TimeSpan l = it.Left;
            string t = "“" + Short(it.Text, 48) + "”";
            if (l.TotalSeconds < 0)
            {
                TimeSpan ago = -l;
                string a = ago.TotalHours < 1 ? (int)Math.Max(1, ago.TotalMinutes) + " min"
                         : ago.TotalDays < 1 ? (int)ago.TotalHours + " h" : (int)ago.TotalDays + " days";
                return t + " was due " + a + " ago. Done yet? Tick it off and I'll stop.";
            }
            if (l.TotalMinutes <= 10) return "⏰ " + t + ": only " + Math.Max(1, (int)Math.Ceiling(l.TotalMinutes)) + " min left!";
            if (l.TotalHours < 1) return t + " is due in " + (int)Math.Ceiling(l.TotalMinutes) + " min. Wrap it up!";
            if (l.TotalHours < 24)
            {
                int h = (int)Math.Round(l.TotalHours);
                return t + " is due in " + h + (h == 1 ? " hour" : " hours") + " (" + it.Due.Value.ToString("HH:mm") + ").";
            }
            int d = (int)Math.Ceiling(l.TotalDays - 0.0001);
            string when = it.Due.Value.ToString("ddd d MMM") + (it.AllDay ? "" : ", " + it.Due.Value.ToString("HH:mm"));
            return "Heads up: " + t + " is due in " + d + (d == 1 ? " day" : " days") + " (" + when + ").";
        }

        public static string Short(string s, int n) { return s.Length <= n ? s : s.Substring(0, n - 1) + "…"; }
    }

    // ======================================================================= focus timer
    sealed class FocusTimer
    {
        public int Minutes = 25;
        public bool Running;
        DateTime end;
        TimeSpan pausedLeft = TimeSpan.Zero;

        public bool Active { get { return Running || pausedLeft > TimeSpan.Zero; } }

        public TimeSpan Left
        {
            get
            {
                if (Running) { TimeSpan l = end - DateTime.Now; return l > TimeSpan.Zero ? l : TimeSpan.Zero; }
                return pausedLeft > TimeSpan.Zero ? pausedLeft : TimeSpan.FromMinutes(Minutes);
            }
        }

        public string Text
        {
            get
            {
                TimeSpan l = Left;
                int secs = (int)Math.Ceiling(l.TotalSeconds);
                return (secs / 60).ToString("00") + ":" + (secs % 60).ToString("00");
            }
        }

        public void StartPause()
        {
            if (Running) { pausedLeft = Left; Running = false; return; }
            end = DateTime.Now + Left;
            pausedLeft = TimeSpan.Zero;
            Running = true;
        }

        // From the phone, which may have run the timer on its own for a while.
        public void Set(int secs, bool run)
        {
            Reset();
            if (secs <= 0) return;
            if (run) { end = DateTime.Now.AddSeconds(secs); Running = true; }
            else pausedLeft = TimeSpan.FromSeconds(secs);
        }

        public void Reset() { Running = false; pausedLeft = TimeSpan.Zero; }

        public void Adjust(int delta)
        {
            if (Active) return;
            Minutes = Math.Max(5, Math.Min(120, Minutes + delta));
        }

        // true exactly once, when a running session reaches zero
        public bool CheckDone()
        {
            if (!Running || DateTime.Now < end) return false;
            Running = false;
            pausedLeft = TimeSpan.Zero;
            return true;
        }
    }

    // ======================================================================= media
    // Controls whatever is playing with the standard media keys (works for Spotify, browsers,
    // Media Player, VLC...), and guesses the current track from window titles. No extra libraries.
    static class Media
    {
        [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
        const uint KEYEVENTF_EXTENDEDKEY = 1, KEYEVENTF_KEYUP = 2;
        public const byte Next = 0xB0, Prev = 0xB1, PlayPause = 0xB3;

        public static void Send(byte vk)
        {
            keybd_event(vk, 0, KEYEVENTF_EXTENDEDKEY, UIntPtr.Zero);
            keybd_event(vk, 0, KEYEVENTF_EXTENDEDKEY | KEYEVENTF_KEYUP, UIntPtr.Zero);
        }

        public sealed class Track { public string Title, Source; public bool Paused; }

        static readonly string[] BrowserSuffixes = {
            " - Google Chrome", " - Microsoft​ Edge", " - Microsoft Edge", " - Brave", " - Mozilla Firefox", " - Opera", " — Mozilla Firefox" };

        public static Track Now()
        {
#if GSMTC
            // Best source: Windows' media sessions (sees background browser tabs too).
            Track session = MediaSession.Get();
            if (session != null) return session;
#endif
            return FromTitles();
        }

        public static void Changed()
        {
#if GSMTC
            MediaSession.Invalidate();
#endif
        }

        static Track FromTitles()
        {
            Track spotify = null, other = null;
            Native.EnumWindows(delegate (IntPtr h, IntPtr l)
            {
                if (!Native.IsWindowVisible(h) && !Native.IsIconic(h)) return true;
                int len = Native.GetWindowTextLength(h);
                if (len == 0) return true;
                var sb = new StringBuilder(len + 1);
                Native.GetWindowText(h, sb, sb.Capacity);
                string title = sb.ToString();
                uint pid;
                Native.GetWindowThreadProcessId(h, out pid);

                if (title.Contains(" - ") || title.StartsWith("Spotify"))
                {
                    string path = Native.ProcessPath(pid);
                    if (path != null && Path.GetFileNameWithoutExtension(path).Equals("Spotify", StringComparison.OrdinalIgnoreCase))
                    {
                        if (title.StartsWith("Spotify")) { if (spotify == null) spotify = new Track { Title = "Paused", Source = "Spotify", Paused = true }; }
                        else spotify = new Track { Title = title, Source = "Spotify" };
                        return true;
                    }
                }
                if (other != null) return true;
                string t = title;
                foreach (string suf in BrowserSuffixes) if (t.EndsWith(suf)) { t = t.Substring(0, t.Length - suf.Length); break; }
                // Spotify Web Player shows "Song • Artist" as the tab title while playing
                if (t.Contains(" \u2022 ") && !t.Contains(" - ")) other = new Track { Title = t.Replace(" \u2022 ", " \u2014 "), Source = "Spotify Web" };
                else if (t == "Spotify \u2013 Web Player" || t == "Spotify - Web Player") other = new Track { Title = "Paused", Source = "Spotify Web", Paused = true };
                else if (t.EndsWith(" - YouTube Music")) other = new Track { Title = Clean(t.Substring(0, t.Length - 16)), Source = "YouTube Music" };
                else if (t.EndsWith(" - YouTube")) other = new Track { Title = Clean(t.Substring(0, t.Length - 10)), Source = "YouTube" };
                else if (t.EndsWith(" - VLC media player")) other = new Track { Title = t.Substring(0, t.Length - 19), Source = "VLC" };
                else if (t.Contains("SoundCloud") && t.Contains(" by ")) other = new Track { Title = t.Replace(" | Listen online for free on SoundCloud", ""), Source = "SoundCloud" };
                return true;
            }, IntPtr.Zero);
            if (spotify != null && !spotify.Paused) return spotify;
            return other ?? spotify;
        }

        static string Clean(string s)
        {
            // YouTube puts "(3) " notification counts in front of titles
            if (s.StartsWith("(") && s.IndexOf(") ") > 0 && s.IndexOf(") ") < 6) s = s.Substring(s.IndexOf(") ") + 2);
            return s;
        }
    }
}
