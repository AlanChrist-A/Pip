using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

namespace DeskPip
{
    sealed class AppRef
    {
        public string Name, Key, AppId, Path;
        public override string ToString() { return Name; }
    }

    // Every app in your Start menu (desktop + Store apps), cached to disk and refreshed in the background.
    sealed class AppIndex
    {
        public List<AppRef> Apps = new List<AppRef>();
        public event Action Changed;
        static readonly string Cache = System.IO.Path.Combine(Settings.Dir, "apps.txt");
        bool refreshing;

        public AppIndex()
        {
            try
            {
                if (File.Exists(Cache))
                    foreach (string line in File.ReadAllLines(Cache))
                    {
                        string[] p = line.Split('\t');
                        if (p.Length >= 3) Apps.Add(Make(p[0], p[1], p[2]));
                    }
            }
            catch { }
        }

        static AppRef Make(string name, string appId, string path)
        {
            return new AppRef { Name = name, AppId = appId, Path = path, Key = Txt.Norm(name) };
        }

        public bool Stale { get { try { return !File.Exists(Cache) || (DateTime.Now - File.GetLastWriteTime(Cache)).TotalHours > 6; } catch { return true; } } }

        public void RefreshAsync(Action<Action> ui)
        {
            if (refreshing) return;
            refreshing = true;
            ThreadPool.QueueUserWorkItem(delegate
            {
                var list = new List<AppRef>();
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    // Get-StartApps lists Store apps too, with an id that "shell:AppsFolder" can launch.
                    var psi = new ProcessStartInfo("powershell.exe",
                        "-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"[Console]::OutputEncoding=[Text.Encoding]::UTF8; Get-StartApps | ForEach-Object { $_.Name + [char]9 + $_.AppID }\"");
                    psi.UseShellExecute = false;
                    psi.RedirectStandardOutput = true;
                    psi.CreateNoWindow = true;
                    psi.StandardOutputEncoding = Encoding.UTF8;
                    using (var p = Process.Start(psi))
                    {
                        string all = p.StandardOutput.ReadToEnd();
                        p.WaitForExit(20000);
                        foreach (string line in all.Split('\n'))
                        {
                            string[] parts = line.TrimEnd('\r').Split('\t');
                            if (parts.Length < 2 || parts[0].Trim().Length == 0) continue;
                            string name = parts[0].Trim();
                            if (Skip(name) || !seen.Add(name)) continue;
                            list.Add(Make(name, parts[1].Trim(), ""));
                        }
                    }
                }
                catch { }
                // Fallback / extra: Start menu shortcuts
                foreach (var root in new[] {
                    Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu),
                    Environment.GetFolderPath(Environment.SpecialFolder.StartMenu) })
                {
                    try
                    {
                        foreach (string f in Directory.GetFiles(root, "*.lnk", SearchOption.AllDirectories))
                        {
                            string name = System.IO.Path.GetFileNameWithoutExtension(f);
                            if (Skip(name) || !seen.Add(name)) continue;
                            list.Add(Make(name, "", f));
                        }
                    }
                    catch { }
                }
                if (list.Count > 0)
                {
                    try
                    {
                        Directory.CreateDirectory(Settings.Dir);
                        var sb = new StringBuilder();
                        foreach (var a in list) sb.Append(a.Name).Append('\t').Append(a.AppId).Append('\t').Append(a.Path).Append("\r\n");
                        File.WriteAllText(Cache, sb.ToString());
                    }
                    catch { }
                }
                ui(delegate
                {
                    refreshing = false;
                    if (list.Count > 0) { Apps = list; var h = Changed; if (h != null) h(); }
                });
            });
        }

        static bool Skip(string name)
        {
            string n = name.ToLowerInvariant();
            return n.Contains("uninstall") || n.Contains("readme") || n.Contains("release notes") || n.Contains("documentation")
                || n.Contains("help") && n.Length > 12 || n.EndsWith(" website") || n.StartsWith("visit ");
        }

        public static void Launch(AppRef a)
        {
            if (!string.IsNullOrEmpty(a.AppId))
                Process.Start(new ProcessStartInfo("explorer.exe", "shell:AppsFolder\\" + a.AppId) { UseShellExecute = true });
            else
                Process.Start(new ProcessStartInfo(a.Path) { UseShellExecute = true });
        }
    }

    // Text helpers shared by the parser and matcher.
    static class Txt
    {
        public static string Norm(string s)
        {
            if (s == null) return "";
            var sb = new StringBuilder();
            foreach (char c in s.ToLowerInvariant())
            {
                if (char.IsLetterOrDigit(c) || c == '.') sb.Append(c);
                else if (c == '+' ) sb.Append(" plus ");
                else sb.Append(' ');
            }
            string r = " " + sb.ToString() + " ";
            foreach (string junk in new[] { " x64 ", " x86 ", " 64 bit ", " 32 bit ", " preview ", " beta " }) r = r.Replace(junk, " ");
            r = System.Text.RegularExpressions.Regex.Replace(r, @"\s+", " ");
            return r.Trim().Trim('.');
        }

        public static int Lev(string a, string b)
        {
            if (a.Length == 0) return b.Length;
            if (b.Length == 0) return a.Length;
            var d = new int[b.Length + 1];
            for (int j = 0; j <= b.Length; j++) d[j] = j;
            for (int i = 1; i <= a.Length; i++)
            {
                int prev = d[0];
                d[0] = i;
                for (int j = 1; j <= b.Length; j++)
                {
                    int tmp = d[j];
                    d[j] = Math.Min(Math.Min(d[j] + 1, d[j - 1] + 1), prev + (a[i - 1] == b[j - 1] ? 0 : 1));
                    prev = tmp;
                }
            }
            return d[b.Length];
        }

        // 0..1 similarity between what was said and an app/site name.
        public static double Score(string said, string name)
        {
            if (said.Length == 0 || name.Length == 0) return 0;
            if (said == name) return 1.0;
            string sNo = said.Replace(" ", ""), nNo = name.Replace(" ", "");
            if (sNo == nNo) return 0.98;
            string[] st = said.Split(' '), nt = name.Split(' ');
            // every spoken word starts a word of the name ("visual code", "studio")
            int hit = 0;
            foreach (string w in st) foreach (string x in nt) if (x.StartsWith(w) && w.Length >= 2) { hit++; break; }
            double tokenScore = st.Length > 0 ? (double)hit / st.Length : 0;
            double coverage = (double)hit / nt.Length;
            double s1 = tokenScore >= 1 ? 0.80 + 0.15 * coverage : tokenScore * 0.7;
            // the spoken words contain the whole app name ("brave browser" -> "Brave")
            int back = 0;
            foreach (string x in nt) foreach (string w in st) if (w == x) { back++; break; }
            if (back == nt.Length && nt.Length > 0) s1 = Math.Max(s1, 0.84);
            if (name.StartsWith(said + " ") || nNo.StartsWith(sNo) && sNo.Length >= 3) s1 = Math.Max(s1, 0.86 + 0.1 * coverage);
            // acronym ("vsc")
            var acr = new StringBuilder();
            foreach (string x in nt) if (x.Length > 0) acr.Append(x[0]);
            if (sNo.Length >= 2 && acr.ToString() == sNo) s1 = Math.Max(s1, 0.85);
            double lev = 1.0 - (double)Lev(sNo, nNo) / Math.Max(sNo.Length, nNo.Length);
            return Math.Max(s1, lev * 0.92);
        }
    }
}
