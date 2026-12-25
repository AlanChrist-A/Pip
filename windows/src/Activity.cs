using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace DeskPip
{
    // What else the laptop is busy with, for the phone's Workshop: chats that are answering, servers, builds, downloads.
    // Runs only while someone looks at the Workshop. App names and port numbers leave this class; titles and file names don't.
    sealed class Activity
    {
        [DllImport("iphlpapi.dll")] static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool sort, int family, int kind, uint reserved);

        static readonly HashSet<string> Windows_ = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "System", "svchost", "lsass", "services", "wininit", "spoolsv", "jhi_service", "adb", "DeskPip", "Idle" };
        static readonly Dictionary<string, string> Jobs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "docker-build", "Docker build" }, { "com.docker.build", null }, { "cargo", "Rust build" }, { "MSBuild", "Visual Studio build" }, { "cl", "C++ build" }, { "javac", "Java build" },
            { "gradle", "Gradle build" }, { "go", "Go build" }, { "ffmpeg", "Video convert" }, { "robocopy", "File copy" }, { "7z", "Zip" }, { "msiexec", null }, { "winget", "App install" }, { "pip", "Python install" }, { "yt-dlp", "Video download" }
        };
        static readonly string[] Chats = { "ChatGPT", "Claude", "Gemini", "Copilot", "Perplexity" };
        static readonly string Downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");

        sealed class Chat { public bool Busy; public DateTime Done; }
        readonly Dictionary<string, Chat> chats = new Dictionary<string, Chat>();
        volatile string text = "";
        int running;
        DateTime next = DateTime.MinValue;

        // Returns the last answer at once and looks again in the background, at most every 4 s.
        public string Read()
        {
            if (DateTime.UtcNow >= next && Interlocked.CompareExchange(ref running, 1, 0) == 0)
            {
                next = DateTime.UtcNow.AddSeconds(4);
                new Thread(delegate () { try { text = Look(); } catch (Exception) { text = ""; } finally { running = 0; } }) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "Activity" }.Start();
            }
            return text;
        }

        // tone: 0 grey, 1 amber (busy), 2 green
        public static string Line(string name, string word, int tone, string right) { return "job\t" + PhoneLink.Clean(name, 18) + "\t" + word + "\t" + tone + "\t" + right + "\n"; }
        static string Age(DateTime since) { int m = (int)(DateTime.Now - since).TotalMinutes; return m < 1 ? "now" : m < 60 ? m + " min" : m / 60 + " hr"; }

        string Look()
        {
            var sb = new StringBuilder();
            Talk(sb);
            var names = new Dictionary<int, string>();
            var began = new Dictionary<string, DateTime>();
            foreach (var p in Process.GetProcesses())
                using (p)
                {
                    names[p.Id] = p.ProcessName;
                    string job;
                    if (!Jobs.TryGetValue(p.ProcessName, out job) || job == null) continue;
                    DateTime t;
                    try { t = p.StartTime; } catch (System.ComponentModel.Win32Exception) { continue; } catch (InvalidOperationException) { continue; }
                    if (!began.ContainsKey(job) || t < began[job]) began[job] = t;
                }
            foreach (var j in began) sb.Append(Line(j.Key, "RUNNING", 1, Age(j.Value)));
            int files = Loading();
            if (files > 0) sb.Append(Line(files == 1 ? "Download" : files + " downloads", "LOADING", 1, "now"));
            foreach (var s in Servers(Listening(), names)) sb.Append(Line(s.Value, "SERVING", 2, ":" + s.Key));
            if (names.ContainsValue("code-tunnel")) sb.Append(Line("VS Code tunnel", "OPEN", 2, ""));
            else if (names.ContainsValue("Code")) sb.Append(Line("VS Code", "OPEN", 0, ""));
            return sb.ToString();
        }

        // Ports a person would care about: not Windows' own, and not the random high ones apps use to talk to themselves.
        public static SortedDictionary<int, string> Servers(Dictionary<int, int> ports, Dictionary<int, string> names)
        {
            var r = new SortedDictionary<int, string>();
            foreach (var p in ports)
            {
                string n;
                if (p.Key < 1024 || p.Key >= 49152 || !names.TryGetValue(p.Value, out n) || Windows_.Contains(n)) continue;
                r[p.Key] = n == "Code" ? "VS Code" : n.StartsWith("com.docker") ? "Docker" : char.ToUpperInvariant(n[0]) + n.Substring(1);
            }
            return r;
        }

        static Dictionary<int, int> Listening()
        {
            var r = new Dictionary<int, int>();
            foreach (int family in new[] { 2, 23 })
            {
                int size = 0, row = family == 2 ? 24 : 56, port = family == 2 ? 8 : 20, pid = family == 2 ? 20 : 52;
                GetExtendedTcpTable(IntPtr.Zero, ref size, false, family, 3, 0);
                size += 4096;
                IntPtr t = Marshal.AllocHGlobal(size);
                try
                {
                    if (GetExtendedTcpTable(t, ref size, false, family, 3, 0) != 0) continue;
                    for (int i = 0, n = Marshal.ReadInt32(t); i < n; i++)
                    {
                        int at = 4 + i * row, raw = Marshal.ReadInt32(t, at + port);
                        r[(raw & 0xFF) << 8 | raw >> 8 & 0xFF] = Marshal.ReadInt32(t, at + pid);
                    }
                }
                finally { Marshal.FreeHGlobal(t); }
            }
            return r;
        }

        static int Loading()
        {
            int n = 0;
            try
            {
                foreach (var f in new DirectoryInfo(Downloads).EnumerateFiles())
                    if ((f.Extension == ".crdownload" || f.Extension == ".part" || f.Extension == ".partial") && (DateTime.UtcNow - f.LastWriteTimeUtc).TotalSeconds < 60) n++;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return n;
        }

        // A chat page shows a Stop button while it answers. Only the tab in front of a window can be seen.
        void Talk(StringBuilder sb)
        {
            var open = new Dictionary<string, IntPtr>();
            Native.EnumWindows(delegate (IntPtr h, IntPtr l)
            {
                if (!Native.IsWindowVisible(h) || Native.IsIconic(h)) return true;
                var t = new StringBuilder(256);
                Native.GetWindowText(h, t, 256);
                string c = ChatIn(t.ToString());
                if (c == null || open.ContainsKey(c) || open.Count == 3) return true;
                uint pid; Native.GetWindowThreadProcessId(h, out pid);
                string exe = Path.GetFileNameWithoutExtension(Native.ProcessPath(pid) ?? "");
                if (!exe.Equals("Code", StringComparison.OrdinalIgnoreCase) && !exe.Equals("explorer", StringComparison.OrdinalIgnoreCase)) open[c] = h;
                return true;
            }, IntPtr.Zero);
            foreach (var o in open)
            {
                Chat k;
                if (!chats.TryGetValue(o.Key, out k)) chats[o.Key] = k = new Chat();
                bool busy = UiAuto.HasButton(o.Value, "Stop ", 1500);
                if (k.Busy && !busy) k.Done = DateTime.Now;
                k.Busy = busy;
                bool fresh = (DateTime.Now - k.Done).TotalMinutes < 10;
                sb.Append(Line(o.Key, busy ? "ANSWERING" : fresh ? "ANSWERED" : "OPEN", busy ? 1 : fresh ? 2 : 0, fresh && !busy ? Age(k.Done) : ""));
            }
        }

        public static string ChatIn(string title)
        {
            foreach (string c in Chats) if (title == c || title.StartsWith(c + " ") || title.Contains("- " + c) || title.Contains("| " + c)) return c;
            return null;
        }
    }
}
