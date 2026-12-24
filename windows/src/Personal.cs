using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace DeskPip
{
    // v5.1: Pip's "brain" lives in your Obsidian vault, in its own folder (<vault>\Pip). Everything is plain
    // markdown you can read and edit. Nothing here ever leaves the laptop.
    static class Vault
    {
        // The vault Pip uses: the one set in Settings, else auto-detected from Obsidian's own list.
        public static string Root(Settings c)
        {
            if (!c.Obsidian) return null;
            if (c.VaultPath.Length > 0 && Directory.Exists(c.VaultPath)) return c.VaultPath;
            string d = Detect();
            if (d != null) { c.VaultPath = d; c.Save(); }
            return d;
        }

        public static string Pip(Settings c)
        {
            string r = Root(c);
            if (r == null) return null;
            string p = Path.Combine(r, "Pip");
            try { Directory.CreateDirectory(p); } catch { return null; }
            return p;
        }

        // %APPDATA%\obsidian\obsidian.json lists your vaults; prefer "Claude-Brain", then the open one.
        public static string Detect()
        {
            var all = Known();
            foreach (var v in all) if (v.Key.EndsWith("Claude-Brain", StringComparison.OrdinalIgnoreCase) && Directory.Exists(v.Key)) return v.Key;
            foreach (var v in all) if (v.Value && Directory.Exists(v.Key)) return v.Key;
            foreach (var v in all) if (Directory.Exists(v.Key)) return v.Key;
            return null;
        }

        public static List<KeyValuePair<string, bool>> Known()
        {
            var list = new List<KeyValuePair<string, bool>>();
            try
            {
                string f = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"obsidian\obsidian.json");
                if (!File.Exists(f)) return list;
                var root = Json.Parse(File.ReadAllText(f)) as Dictionary<string, object>;
                var vaults = Json.Get(root, "vaults") as Dictionary<string, object>;
                if (vaults == null) return list;
                foreach (var kv in vaults)
                {
                    var v = kv.Value as Dictionary<string, object>;
                    string p = Json.Get(v, "path") as string;
                    if (!string.IsNullOrEmpty(p)) list.Add(new KeyValuePair<string, bool>(p, Json.Get(v, "open") is bool && (bool)Json.Get(v, "open")));
                }
            }
            catch { }
            return list;
        }

        public static string OpenUri(string file) { return "obsidian://open?path=" + Uri.EscapeDataString(file); }

        public static string Slug(string s, int max)
        {
            string t = Regex.Replace(s ?? "", @"[\\/:*?""<>|#\^\[\]\r\n\t]", " ");
            t = Regex.Replace(t, @"\s+", " ").Trim();
            return t.Length > max ? t.Substring(0, max).Trim() : t;
        }

        static readonly object appendGate = new object();

        public static void Append(string file, string text)
        {
            lock (appendGate)
            {
                try { Directory.CreateDirectory(Path.GetDirectoryName(file)); File.AppendAllText(file, text, new UTF8Encoding(false)); } catch { }
            }
        }
    }

    // A daily note per day: Pip\Daily\2026-10-22.md, one line per thing Pip did for you.
    static class DailyLog
    {
        public static void Add(Settings c, string kind, string text)
        {
            if (!c.DailyLog) return;
            string pip = Vault.Pip(c);
            if (pip == null) return;
            string file = Path.Combine(pip, "Daily", DateTime.Now.ToString("yyyy-MM-dd") + ".md");
            var sb = new StringBuilder();
            if (!File.Exists(file))
                sb.Append("---\ntags: [pip-daily]\ndate: ").Append(DateTime.Now.ToString("yyyy-MM-dd")).Append("\n---\n# ")
                  .Append(DateTime.Now.ToString("dddd, d MMMM yyyy")).Append("\n\nWhat Pip did and saw today (written on this PC).\n\n");
            sb.Append("- ").Append(DateTime.Now.ToString("HH:mm")).Append(" · ").Append(kind).Append(" · ")
              .Append((text ?? "").Replace("\r", " ").Replace("\n", " ")).Append('\n');
            Vault.Append(file, sb.ToString());
        }
    }

    sealed class UsageRow { public DateTime At; public string Kind = "", Name = ""; public int Minutes; }

    // Machine-friendly memory for learning routines: %APPDATA%\DeskPip\usage.tsv
    // kind: app (minutes in front), open (Pip opened it), ws (workspace started), focus (minutes focused)
    static class Usage
    {
        static readonly string FilePath = Path.Combine(Settings.Dir, "usage.tsv");
        static readonly object gate = new object();

        public static void Add(string kind, string name, int minutes)
        {
            lock (gate)
            {
                try
                {
                    Directory.CreateDirectory(Settings.Dir);
                    File.AppendAllText(FilePath, DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + "\t" + kind + "\t" + name.Replace("\t", " ") + "\t" + minutes + "\r\n");
                    var fi = new FileInfo(FilePath);
                    if (fi.Length > 1500000)
                    {
                        string[] lines = File.ReadAllLines(FilePath);
                        var keep = new string[lines.Length / 2];
                        Array.Copy(lines, lines.Length - keep.Length, keep, 0, keep.Length);
                        File.WriteAllLines(FilePath, keep);
                    }
                }
                catch { }
            }
        }

        public static List<UsageRow> Read(int days)
        {
            var rows = new List<UsageRow>();
            DateTime from = DateTime.Now.Date.AddDays(-days);
            lock (gate)
            {
                try
                {
                    if (File.Exists(FilePath))
                        foreach (string line in File.ReadAllLines(FilePath))
                        {
                            string[] p = line.Split('\t');
                            DateTime at; int m;
                            if (p.Length < 4 || !DateTime.TryParseExact(p[0], "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out at) || at < from) continue;
                            int.TryParse(p[3], out m);
                            rows.Add(new UsageRow { At = at, Kind = p[1], Name = p[2], Minutes = m });
                        }
                }
                catch { }
            }
            // history.txt: everything you asked Pip to open, so routines learn from your past too
            try
            {
                if (File.Exists(Assistant.HistoryFile))
                    foreach (string line in File.ReadAllLines(Assistant.HistoryFile))
                    {
                        if (line.Length < 20 || !(line.Contains("[heard]") || line.Contains("[typed]"))) continue;
                        DateTime at;
                        if (!DateTime.TryParseExact(line.Substring(0, 16), "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out at) || at < from) continue;
                        foreach (Match m in Regex.Matches(line, @"\b(?:Open|Switch)\(([^|)]+)"))
                            rows.Add(new UsageRow { At = at, Kind = "open", Name = Matcher.Title(m.Groups[1].Value.Trim()) });
                    }
            }
            catch { }
            return rows;
        }
    }

    // Counts which app is in front, once a minute (no screenshots, just the window's app name),
    // and stores the totals every 30 minutes.
    sealed class AppSampler
    {
        readonly Dictionary<string, int> minutes = new Dictionary<string, int>();
        DateTime lastFlush = DateTime.Now;
        readonly Dictionary<string, string> nameCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public string Foreground(out string title)
        {
            title = "";
            IntPtr h = Native.GetForegroundWindow();
            if (h == IntPtr.Zero) return null;
            var sb = new StringBuilder(512);
            Native.GetWindowText(h, sb, 512);
            title = sb.ToString();
            uint pid;
            Native.GetWindowThreadProcessId(h, out pid);
            if (pid == (uint)System.Diagnostics.Process.GetCurrentProcess().Id) return null;
            string path = Native.ProcessPath(pid);
            if (path == null) return null;
            string exe = Path.GetFileNameWithoutExtension(path);
            if (exe.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase)) return title;
            if (exe.Equals("explorer", StringComparison.OrdinalIgnoreCase) && title.Length == 0) return null;
            string n;
            if (!nameCache.TryGetValue(path, out n)) { n = Apps.FriendlyName(path, exe); nameCache[path] = n; }
            return n;
        }

        public void Sample(Settings c, bool idle)
        {
            if (!idle)
            {
                string t;
                string app = Foreground(out t);
                if (app != null) { int m; minutes.TryGetValue(app, out m); minutes[app] = m + 1; }
            }
            if ((DateTime.Now - lastFlush).TotalMinutes >= 30) Flush(c);
        }

        public void Flush(Settings c)
        {
            lastFlush = DateTime.Now;
            if (minutes.Count == 0) return;
            var parts = new List<KeyValuePair<string, int>>(minutes);
            parts.Sort((a, b) => b.Value.CompareTo(a.Value));
            var sb = new StringBuilder();
            foreach (var kv in parts)
            {
                Usage.Add("app", kv.Key, kv.Value);
                if (kv.Value >= 2) { if (sb.Length > 0) sb.Append(", "); sb.Append(kv.Key).Append(' ').Append(kv.Value).Append('m'); }
            }
            if (sb.Length > 0) DailyLog.Add(c, "app time", sb.ToString());
            minutes.Clear();
        }

        public Dictionary<string, int> Pending { get { return minutes; } }
    }

    // "Pip, remember …" -> a note in Pip\Notes, found again by smart search.
    static class Notes
    {
        public static string Remember(Settings c, string text)
        {
            string pip = Vault.Pip(c);
            if (pip == null) return null;
            string title = Vault.Slug(text, 48);
            if (title.Length == 0) title = "note";
            string file = Path.Combine(pip, "Notes", DateTime.Now.ToString("yyyy-MM-dd HHmm") + " " + title + ".md");
            var sb = new StringBuilder();
            sb.Append("---\ntags: [pip-note]\ncreated: ").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm")).Append("\n---\n");
            sb.Append(char.ToUpper(text[0])).Append(text.Substring(1)).Append('\n');
            try { Directory.CreateDirectory(Path.GetDirectoryName(file)); File.WriteAllText(file, sb.ToString(), new UTF8Encoding(false)); }
            catch { return null; }
            return file;
        }
    }

    // ================================================================== workspaces
    sealed class Workspace
    {
        public string Name = "";
        public readonly List<string> Apps = new List<string>(), Sites = new List<string>();
        public string Music = "";
        public int Focus;
        public bool Guard = true;
    }

    // Pip\Workspaces.md: one "## name" section per workspace. "save this as coding mode" writes one for you.
    static class Workspaces
    {
        const string Header = "# Pip workspaces\n\nSay a workspace's name (\"coding mode\") and Pip opens all of it. Say \"save this as <name> mode\" to record the apps you have open.\n" +
            "Edit freely. Lines Pip understands under each `## name`:\n`- app: <app name>`, `- site: <url>`, `- music: <YouTube search words>`, `- focus: <minutes>`, `- guard: on/off` (focus guard while it runs).\n\n";

        public static string FilePath(Settings c) { string p = Vault.Pip(c); return p == null ? null : Path.Combine(p, "Workspaces.md"); }

        // A starter note with an example, so the format is visible in Obsidian from day one.
        public static void EnsureFile(Settings c)
        {
            string f = FilePath(c);
            if (f == null || File.Exists(f)) return;
            try
            {
                File.WriteAllText(f, Header + "## example mode\n- app: Notepad\n- site: https://www.notion.so\n- music: lofi hip hop\n- focus: 25\n- guard: on\n\n", new UTF8Encoding(false));
            }
            catch { }
        }

        public static string Canon(string name)
        {
            string n = Txt.Norm(name);
            n = Regex.Replace(n, @"^(my|the)\s+", "");
            n = Regex.Replace(n, @"\s+(mode|workspace|setup)$", "");
            return n.Trim();
        }

        public static List<Workspace> Load(Settings c)
        {
            var list = new List<Workspace>();
            string f = FilePath(c);
            if (f == null || !File.Exists(f)) return list;
            Workspace cur = null;
            try
            {
                foreach (string raw in File.ReadAllLines(f))
                {
                    string line = raw.Trim();
                    if (line.StartsWith("## ")) { cur = new Workspace { Name = line.Substring(3).Trim() }; list.Add(cur); continue; }
                    if (cur == null) continue;
                    var m = Regex.Match(line, @"^[-*]\s*(app|site|music|focus|guard)\s*:\s*(.+)$", RegexOptions.IgnoreCase);
                    if (!m.Success) continue;
                    string k = m.Groups[1].Value.ToLowerInvariant(), v = m.Groups[2].Value.Trim();
                    if (k == "app") cur.Apps.Add(v);
                    else if (k == "site") cur.Sites.Add(v);
                    else if (k == "music") cur.Music = v;
                    else if (k == "focus") { int n; if (int.TryParse(Regex.Match(v, @"\d+").Value, out n)) cur.Focus = n; }
                    else if (k == "guard") cur.Guard = !Regex.IsMatch(v, @"^(off|no|false)$", RegexOptions.IgnoreCase);
                }
            }
            catch { }
            return list;
        }

        public static Workspace Find(Settings c, string said)
        {
            string t = Canon(said);
            if (t.Length == 0) return null;
            Workspace best = null; double bs = 0;
            foreach (var w in Load(c))
            {
                double s = Txt.Score(t, Canon(w.Name));
                if (s > bs) { bs = s; best = w; }
            }
            return bs >= 0.85 ? best : null;
        }

        // Adds or replaces the "## name" section, keeping the rest of the note as you wrote it.
        public static bool Save(Settings c, Workspace w)
        {
            string f = FilePath(c);
            if (f == null) return false;
            string text = File.Exists(f) ? File.ReadAllText(f) : Header;
            var sb = new StringBuilder();
            sb.Append("## ").Append(w.Name).Append('\n');
            foreach (string a in w.Apps) sb.Append("- app: ").Append(a).Append('\n');
            foreach (string s in w.Sites) sb.Append("- site: ").Append(s).Append('\n');
            if (w.Music.Length > 0) sb.Append("- music: ").Append(w.Music).Append('\n');
            if (w.Focus > 0) sb.Append("- focus: ").Append(w.Focus).Append('\n');
            sb.Append("- guard: ").Append(w.Guard ? "on" : "off").Append("\n\n");
            var m = Regex.Match(text, @"(?ms)^## " + Regex.Escape(w.Name) + @"\s*$.*?(?=^## |\z)");
            text = m.Success ? text.Substring(0, m.Index) + sb + text.Substring(m.Index + m.Length) : text.TrimEnd('\n') + "\n\n" + sb;
            try { File.WriteAllText(f, text, new UTF8Encoding(false)); return true; } catch { return false; }
        }
    }

    // ================================================================== routines
    sealed class Routine { public string Kind = "", Name = ""; public int Days; public TimeSpan Time; }

    // Learns "around 21:00 you usually start coding mode" from usage.tsv + history.txt, and writes it as
    // Pip\Routines.md so you can see exactly what Pip believes about your habits.
    static class Routines
    {
        public static List<Routine> Find(List<UsageRow> rows, int minDays)
        {
            var byKey = new Dictionary<string, Dictionary<DateTime, TimeSpan>>();
            foreach (var r in rows)
            {
                if (r.Kind != "ws" && r.Kind != "open") continue;
                string key = r.Kind + "\t" + r.Name.ToLowerInvariant();
                Dictionary<DateTime, TimeSpan> days;
                if (!byKey.TryGetValue(key, out days)) byKey[key] = days = new Dictionary<DateTime, TimeSpan>();
                TimeSpan t;
                if (!days.TryGetValue(r.At.Date, out t) || r.At.TimeOfDay < t) days[r.At.Date] = r.At.TimeOfDay;   // first time that day
            }
            var result = new List<Routine>();
            foreach (var kv in byKey)
            {
                var times = new List<double>();
                foreach (var t in kv.Value.Values) times.Add(t.TotalMinutes);
                if (times.Count < minDays) continue;
                times.Sort();
                // the biggest cluster of days within +-45 minutes of each other
                int bestN = 0; double bestMid = 0;
                for (int i = 0; i < times.Count; i++)
                {
                    var near = new List<double>();
                    foreach (double x in times) if (Math.Abs(x - times[i]) <= 45) near.Add(x);
                    if (near.Count > bestN) { bestN = near.Count; near.Sort(); bestMid = near[near.Count / 2]; }
                }
                if (bestN < minDays) continue;
                string[] k = kv.Key.Split('\t');
                string name = k[1];
                foreach (var r in rows) if (r.Name.ToLowerInvariant() == name) { name = r.Name; break; }
                result.Add(new Routine { Kind = k[0], Name = name, Days = bestN, Time = TimeSpan.FromMinutes(bestMid) });
            }
            result.Sort((a, b) => a.Time.CompareTo(b.Time));
            return result;
        }

        public static void Write(Settings c)
        {
            string pip = Vault.Pip(c);
            if (pip == null) return;
            var rows = Usage.Read(14);
            var found = Find(rows, 3);
            var sb = new StringBuilder();
            sb.Append("---\ntags: [pip-routines]\nupdated: ").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm")).Append("\n---\n");
            sb.Append("# What Pip has learned about your days\n\nLearned on this PC from your command history and which apps are in front (last 14 days). ")
              .Append("Pip rewrites this note once a day, so keep your own notes elsewhere.\n\n## Workspaces you start\n");
            int n = 0;
            foreach (var r in found) if (r.Kind == "ws") { sb.Append("- **").Append(r.Name).Append("** around ").Append(Fmt(r.Time)).Append(" (").Append(r.Days).Append(" of the last 14 days)\n"); n++; }
            if (n == 0) sb.Append("- nothing regular yet\n");
            sb.Append("\n## Things you ask Pip to open\n");
            n = 0;
            foreach (var r in found) if (r.Kind == "open") { sb.Append("- ").Append(r.Name).Append(" around ").Append(Fmt(r.Time)).Append(" (").Append(r.Days).Append(" days)\n"); n++; }
            if (n == 0) sb.Append("- nothing regular yet\n");
            // where the time goes
            var total = new Dictionary<string, int>();
            var hours = new int[24];
            foreach (var r in rows)
            {
                if (r.Kind != "app" || r.At < DateTime.Now.Date.AddDays(-7)) continue;
                int m; total.TryGetValue(r.Name, out m); total[r.Name] = m + r.Minutes;
                hours[r.At.Hour] += r.Minutes;
            }
            var tl = new List<KeyValuePair<string, int>>(total);
            tl.Sort((a, b) => b.Value.CompareTo(a.Value));
            sb.Append("\n## Where your screen time went (last 7 days)\n");
            if (tl.Count == 0) sb.Append("- not enough data yet\n");
            for (int i = 0; i < tl.Count && i < 8; i++) sb.Append("- ").Append(tl[i].Key).Append(": ").Append(tl[i].Value / 60).Append("h ").Append(tl[i].Value % 60).Append("m\n");
            int busiest = 0; for (int h = 1; h < 24; h++) if (hours[h] > hours[busiest]) busiest = h;
            if (hours[busiest] > 0) sb.Append("\nBusiest hour: ").Append(busiest.ToString("00")).Append(":00–").Append(((busiest + 1) % 24).ToString("00")).Append(":00\n");
            try { File.WriteAllText(Path.Combine(pip, "Routines.md"), sb.ToString(), new UTF8Encoding(false)); } catch { }
        }

        static string Fmt(TimeSpan t) { return ((int)t.TotalHours).ToString("00") + ":" + t.Minutes.ToString("00"); }

        // A workspace you usually start about now, that you haven't started today.
        public static string Suggest(List<UsageRow> rows)
        {
            DateTime now = DateTime.Now;
            foreach (var r in Find(rows, 3))
            {
                if (r.Kind != "ws") continue;
                double diff = (now.TimeOfDay - r.Time).TotalMinutes;
                if (diff < -10 || diff > 25) continue;
                bool today = false;
                foreach (var u in rows) if (u.Kind == "ws" && u.At.Date == now.Date && string.Equals(u.Name, r.Name, StringComparison.OrdinalIgnoreCase)) { today = true; break; }
                if (!today) return r.Name;
            }
            return null;
        }
    }

    // ================================================================== focus guard
    // While a focus timer or a work workspace runs: YouTube/Instagram in front, or music that isn't
    // focus music (lofi, noise, ambient, instrumental…) gets the "eyes" look and a nudge.
    sealed class FocusGuard
    {
        public string Workspace;          // the work workspace keeping the guard on
        public DateTime Until = DateTime.MinValue;
        public int DistractionsToday;
        public int FocusMinutesToday;
        DateTime day = DateTime.Now.Date;
        readonly Dictionary<string, DateTime> lastAlert = new Dictionary<string, DateTime>();

        public bool WorkActive { get { return Workspace != null && DateTime.Now < Until; } }

        public void StartWork(string name) { Workspace = name; Until = DateTime.Now.AddHours(2); }
        public void StopWork() { Workspace = null; Until = DateTime.MinValue; }

        void Roll() { if (DateTime.Now.Date != day) { day = DateTime.Now.Date; DistractionsToday = 0; FocusMinutesToday = 0; } }

        public void AddFocus(int minutes) { Roll(); FocusMinutesToday += minutes; }

        // Returns a nudge to show, or null.
        public string Check(Settings c, bool focusRunning, string fgApp, string fgTitle)
        {
            Roll();
            if (!c.Guard || !(focusRunning || WorkActive)) return null;
            string title = (fgTitle ?? "").ToLowerInvariant();
            // 1) a distracting site/app in front (YouTube is fine when it's playing focus music)
            foreach (string d in List(c.Distractions))
            {
                if (!(Word(title, d) || Word(fgApp, d))) continue;
                if (IsFocusMusic(c, fgTitle)) break;
                return Alert(d, "Eyes on the prize: " + Nice(d) + " during " + (focusRunning ? "focus time" : Workspace) + "?");
            }
            // 2) music that isn't focus music
            var t = Media.Now();
            if (t != null && !t.Paused && !string.IsNullOrEmpty(t.Title) && t.Title != "Paused" && !IsFocusMusic(c, t.Title))
                return Alert("music:" + t.Title, "That doesn't sound like focus music (" + ReminderScheduler.Short(t.Title, 40) + "). Lofi instead?");
            return null;
        }

        string Alert(string key, string msg)
        {
            DateTime last;
            if (lastAlert.TryGetValue(key, out last) && (DateTime.Now - last).TotalSeconds < 120) return null;
            lastAlert[key] = DateTime.Now;
            DistractionsToday++;
            return msg;
        }

        static string Nice(string d) { return d == "x.com" ? "X" : char.ToUpper(d[0]) + d.Substring(1); }

        public static bool IsFocusMusic(Settings c, string text)
        {
            string t = (text ?? "").ToLowerInvariant();
            foreach (string k in List(c.FocusMusic)) if (Word(t, k)) return true;
            foreach (string k in List(c.FocusMusicAllow)) if (Word(t, k)) return true;
            return false;
        }

        // whole-word match, so "ost" doesn't fire inside "most"
        public static bool Word(string text, string k)
        {
            return Regex.IsMatch(text ?? "", @"(?<![a-z0-9])" + Regex.Escape(k) + @"(?![a-z0-9])", RegexOptions.IgnoreCase);
        }

        public static List<string> List(string csv)
        {
            var l = new List<string>();
            foreach (string p in (csv ?? "").Split(',')) { string x = p.Trim().ToLowerInvariant(); if (x.Length > 0) l.Add(x); }
            return l;
        }
    }
    // v5.2: compact system-prompt prefix injected into every local AI query so Pip is personalised.
    // Reads Routines.md (learned habits) + today's daily log + recent note headings.
    // Plain file reads only: ~5 ms, no model call, no indexing. Nothing leaves the laptop.
    static class PersonaContext
    {
        public static string Build(Settings c, int maxChars)
        {
            string pip = Vault.Pip(c);
            var sb = new StringBuilder();
            sb.Append("You are Pip, a friendly personal desk buddy on the user's Windows taskbar. ");
            sb.Append("Answer clearly and briefly (under 100 words). Plain text, no markdown headings.");
            if (pip == null) return sb.ToString();

            // 1) Routines.md – learned habits and screen time (written by Routines.Write once a day)
            string routines = Path.Combine(pip, "Routines.md");
            if (File.Exists(routines))
            {
                try
                {
                    string[] lines = File.ReadAllLines(routines);
                    int took = 0;
                    sb.Append("\n\nWhat Pip knows about you:\n");
                    foreach (string line in lines)
                    {
                        if (line.StartsWith("---") || line.StartsWith("tags:") || line.StartsWith("updated:")) continue;
                        if (took >= 12 || sb.Length > maxChars - 300) break;
                        string t = line.Trim();
                        if (t.Length > 0 && !t.StartsWith("#")) { sb.Append(t).Append('\n'); took++; }
                    }
                }
                catch { }
            }

            // 2) Today's daily log – what Pip did for you so far today (last 8 lines)
            string daily = Path.Combine(pip, "Daily", DateTime.Now.ToString("yyyy-MM-dd") + ".md");
            if (File.Exists(daily))
            {
                try
                {
                    string[] lines = File.ReadAllLines(daily);
                    int took = 0;
                    sb.Append("\nToday so far:\n");
                    for (int i = lines.Length - 1; i >= 0 && took < 8; i--)
                    {
                        string t = lines[i].Trim();
                        if (t.StartsWith("- ") && t.Length > 4) { sb.Append(t).Append('\n'); took++; }
                    }
                }
                catch { }
            }

            // 3) Recent note headings – so Pip knows what the user has been noting
            string notesDir = Path.Combine(pip, "Notes");
            if (Directory.Exists(notesDir))
            {
                try
                {
                    string[] files = Directory.GetFiles(notesDir, "*.md");
                    Array.Sort(files, delegate(string a, string b) { return File.GetLastWriteTime(b).CompareTo(File.GetLastWriteTime(a)); });
                    if (files.Length > 0)
                    {
                        sb.Append("\nRecent notes: ");
                        int n = 0;
                        foreach (string f in files)
                        {
                            if (n >= 3 || sb.Length > maxChars - 50) break;
                            string name = Path.GetFileNameWithoutExtension(f);
                            // strip "2026-10-22 1430 " style date prefix if present
                            if (name.Length > 16 && name[4] == '-' && name[7] == '-') name = name.Substring(16).Trim();
                            if (name.Length > 0) { if (n > 0) sb.Append(", "); sb.Append(name); n++; }
                        }
                        sb.Append('\n');
                    }
                }
                catch { }
            }

            if (sb.Length > maxChars) return sb.ToString().Substring(0, maxChars);
            return sb.ToString();
        }
    }
}