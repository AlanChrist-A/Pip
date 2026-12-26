using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

namespace DeskPip
{
    // Claude Code, worked from the phone. Pip runs the user's own claude.exe, hands it their words, and passes each
    // permission request to the phone. It never answers one itself. One run at a time, one process per message.
    sealed class SignalBox : IDisposable
    {
        [DllImport("kernel32.dll")] static extern uint SetThreadExecutionState(uint flags);
        static readonly string Home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        static readonly string PinPath = Path.Combine(Settings.Dir, "phone-pin.dat");
        static readonly byte[] Entropy = Encoding.UTF8.GetBytes("DeskPip.phone.pin");
        static readonly Regex Guid_ = new Regex("^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}\\z");
        const int MostWords = 4000, MostShown = 3000, Tries = 5;

        sealed class Line { public string Id, Title, Cwd, Last; public DateTime At; }
        sealed class Ask { public int N; public string Request, Title, Detail; public object Input; public List<object> Questions; public int At; public readonly List<string> Answers = new List<string>(); }

        readonly object gate = new object();
        readonly Action<string, bool> told;         // a sentence for the user at the laptop; true when the run is over
        readonly string exe;
        readonly Dictionary<string, Line> cache = new Dictionary<string, Line>();
        string lines = "";
        long lookAt;
        int reading;
        string wanted = "";                         // the line whose last answer the phone is looking at

        // the run
        Process proc;
        string state = "idle", id = "", title = "", cwd = "", word = "";
        int runs, steps, asks;
        DateTime began, ended;
        bool stopping, copied;
        readonly List<string> halts = new List<string>();
        readonly Dictionary<string, string> writing = new Dictionary<string, string>();
        readonly HashSet<string> files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly List<Ask> waiting = new List<Ask>();

        // the PIN, asked for away from home or while the laptop is locked
        string pin;
        int wrong;
        DateTime openUntil = DateTime.MinValue;

        public SignalBox(Action<string, bool> told, string exe)
        {
            this.told = told;
            this.exe = exe ?? Find();
            try { if (File.Exists(PinPath)) pin = Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(PinPath), Entropy, DataProtectionScope.CurrentUser)); }
            catch (CryptographicException) { }
            catch (IOException) { }
        }

        static string Find()
        {
            string own = Path.Combine(Home, @".local\bin\claude.exe");
            if (File.Exists(own)) return own;
            foreach (string d in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
                try { string f = Path.Combine(d.Trim(), "claude.exe"); if (File.Exists(f)) return f; } catch (ArgumentException) { }
            return null;
        }

        public bool Busy { get { lock (gate) return proc != null; } }
        public bool HasPin { get { return pin != null; } }
        public string LastId { get { lock (gate) return id; } }
        public string LastFolder { get { lock (gate) return cwd; } }

        // ------------------------------------------------------------- the PIN
        public static bool GoodPin(string s) { return Regex.IsMatch(s ?? "", "^[0-9]{4,8}\\z"); }
        public void SetPin(string s)
        {
            if (!GoodPin(s)) throw new ArgumentException("pin");
            Directory.CreateDirectory(Settings.Dir);
            File.WriteAllBytes(PinPath, ProtectedData.Protect(Encoding.UTF8.GetBytes(s), Entropy, DataProtectionScope.CurrentUser));
            UsePin(s);
        }
        public void UsePin(string s) { lock (gate) { pin = s; wrong = 0; openUntil = DateTime.MinValue; } }

        // 0 open, 1 the PIN is needed, 2 none was ever set, 3 too many wrong ones: only the unlocked laptop at home opens it again
        int Door(bool guarded)
        {
            if (!guarded) { wrong = 0; return 0; }
            return pin == null ? 2 : wrong >= Tries ? 3 : DateTime.UtcNow < openUntil ? 0 : 1;
        }
        void Try(string s)
        {
            if (pin == null || wrong >= Tries) return;
            if (PhoneLink.Same(s, pin)) { wrong = 0; openUntil = DateTime.UtcNow.AddMinutes(15); }
            else wrong++;
        }

        // ------------------------------------------------------------- what the phone asks for
        // guarded: the phone is away from home, or the laptop is locked
        public void Take(string[] a, bool guarded)
        {
            if (a.Length < 2) return;
            lock (gate)
            {
                if (a[1] == "pin") { if (a.Length == 3 && guarded) Try(a[2]); return; }
                if (a[1] == "cord") { Stop_(); return; }            // stopping is always allowed
                if (Door(guarded) != 0) return;
                if (guarded) openUntil = DateTime.UtcNow.AddMinutes(15);
                int n, k;
                switch (a[1])
                {
                    case "look": wanted = a.Length > 2 && Guid_.IsMatch(a[2]) ? a[2] : ""; lookAt = DateTime.UtcNow.Ticks; break;
                    case "go": if (a.Length == 4) Go(a[2], PhoneLink.Unescape(a[3]).Replace("\r\n", "\n").Trim()); break;
                    case "lever": if (a.Length == 4 && int.TryParse(a[2], out n)) Lever(n, a[3] == "1"); break;
                    case "pick": if (a.Length == 4 && int.TryParse(a[2], out n) && int.TryParse(a[3], out k)) Pick(n, k); break;
                    case "clear": if (proc == null) state = "idle"; break;
                }
            }
        }

        // where: a chat's id, or + and a folder's number for a new chat. The phone never names a path itself.
        void Go(string where, string words)
        {
            if (proc != null || words.Length == 0 || words.Length > MostWords) return;
            Line l = null;
            foreach (var x in cache.Values) if (x.Id == where || where == "+" + Number(x.Cwd)) { l = x; break; }
            if (l == null) return;
            bool fresh = where[0] == '+';
            copied = !fresh && Open().Contains(l.Id);       // two writers in one chat would tangle it, so the phone gets a copy
            runs++; steps = 0; word = ""; halts.Clear(); files.Clear(); writing.Clear(); waiting.Clear(); stopping = false;
            id = fresh ? "" : l.Id; title = fresh ? PhoneLink.Clean(words, 60) : l.Title; cwd = l.Cwd; began = DateTime.Now; state = "work";
            if (exe == null) { End("failed", "Claude Code isn't installed on the laptop."); return; }
            var p = new Process { StartInfo = new ProcessStartInfo(exe, Args(fresh ? null : l.Id, copied)) { WorkingDirectory = cwd, UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, StandardOutputEncoding = new UTF8Encoding(false) } };
            foreach (string k in new[] { "CLAUDECODE", "CLAUDE_CODE_CHILD_SESSION", "CLAUDE_CODE_SIMPLE" }) p.StartInfo.EnvironmentVariables.Remove(k);
            try { p.Start(); }
            catch (Win32Exception) { End("failed", "Claude Code didn't start on the laptop."); return; }
            proc = p;
            new Thread(delegate () { Follow(p); }) { IsBackground = true, Name = "SignalBox" }.Start();
            Send("{\"type\":\"user\",\"message\":{\"role\":\"user\",\"content\":" + Ai.Q(words) + "}}");
        }

        public static string Args(string resume, bool copy)
        {
            return "-p --input-format stream-json --output-format stream-json --verbose --permission-prompt-tool stdio --permission-mode manual"
                + (resume == null ? "" : " --resume " + resume + (copy ? " --fork-session" : ""));
        }

        void Send(string json)
        {
            if (proc == null) return;
            byte[] b = Encoding.UTF8.GetBytes(json + "\n");
            try { proc.StandardInput.BaseStream.Write(b, 0, b.Length); proc.StandardInput.BaseStream.Flush(); }
            catch (IOException) { }                     // it is gone; Follow() says so
            catch (InvalidOperationException) { }
        }

        void Stop_()
        {
            if (proc == null || stopping) return;
            stopping = true; waiting.Clear(); state = "work";
            var p = proc;
            Send("{\"type\":\"control_request\",\"request_id\":\"cord\",\"request\":{\"subtype\":\"interrupt\"}}");
            ThreadPool.QueueUserWorkItem(delegate { try { if (!p.WaitForExit(6000)) Kill(p); } catch (InvalidOperationException) { } });
        }
        public void Stop() { lock (gate) Stop_(); }

        static void Kill(Process p)         // with whatever it started
        {
            try { using (var k = Process.Start(new ProcessStartInfo("taskkill", "/PID " + p.Id + " /T /F") { UseShellExecute = false, CreateNoWindow = true })) k.WaitForExit(5000); }
            catch (Win32Exception) { }
            catch (InvalidOperationException) { }
        }

        // ------------------------------------------------------------- levers and questions
        void Lever(int n, bool yes)
        {
            Ask q = First(n);
            if (q == null || q.Questions != null) return;
            Reply(q, yes ? "{\"behavior\":\"allow\",\"updatedInput\":" + Write(q.Input) + "}" : "{\"behavior\":\"deny\",\"message\":\"The user refused this from their phone.\"}");
        }
        void Pick(int n, int k)
        {
            Ask q = First(n);
            if (q == null || q.Questions == null) return;
            var options = Json.Get(q.Questions[q.At] as Dictionary<string, object>, "options") as List<object>;
            if (options == null || k < 0 || k >= options.Count) return;
            q.Answers.Add(Json.Get(options[k] as Dictionary<string, object>, "label") as string ?? "");
            if (++q.At < q.Questions.Count) { q.N = ++asks; return; }
            var sb = new StringBuilder();
            for (int i = 0; i < q.Questions.Count; i++) sb.Append(i == 0 ? "" : ",").Append(Ai.Q(Json.Get(q.Questions[i] as Dictionary<string, object>, "question") as string)).Append(':').Append(Ai.Q(q.Answers[i]));
            string input = Write(q.Input);
            Reply(q, "{\"behavior\":\"allow\",\"updatedInput\":" + input.Substring(0, input.Length - 1) + ",\"answers\":{" + sb + "}}}");
        }
        // Only the request the phone is showing can be answered, so a late pull can't land on the next one.
        Ask First(int n) { return waiting.Count > 0 && waiting[0].N == n ? waiting[0] : null; }
        void Reply(Ask q, string answer)
        {
            waiting.Remove(q);
            if (waiting.Count == 0) state = "work";
            Send("{\"type\":\"control_response\",\"response\":{\"subtype\":\"success\",\"request_id\":" + Ai.Q(q.Request) + ",\"response\":" + answer + "}}");
        }

        // ------------------------------------------------------------- what Claude says
        void Follow(Process p)
        {
            SetThreadExecutionState(0x80000001);        // the laptop stays awake for as long as this thread lives
            string line;
            try { while ((line = p.StandardOutput.ReadLine()) != null) lock (gate) if (proc == p) Hear(line); }
            catch (IOException) { }
            lock (gate) if (proc == p) End(stopping ? "stopped" : "failed", stopping ? null : "Claude Code closed before it finished.");
        }

        public void Hear(string line)
        {
            Dictionary<string, object> o;
            try { o = Json.Parse(line) as Dictionary<string, object>; } catch (Exception) { return; }       // not its protocol: a warning, or half a line
            if (o == null) return;
            string sid = Json.Get(o, "session_id") as string;
            if (sid != null && Guid_.IsMatch(sid)) id = sid;
            var m = Json.Get(o, "message") as Dictionary<string, object>;
            var parts = Json.Get(m, "content") as List<object>;
            bool helper = Json.Get(o, "parent_tool_use_id") is string;
            switch (Json.Get(o, "type") as string)
            {
                case "assistant":
                    if (parts == null) break;
                    foreach (object x in parts)
                    {
                        var c = x as Dictionary<string, object>;
                        string kind = Json.Get(c, "type") as string;
                        if (kind == "text" && !helper) { string t = Json.Get(c, "text") as string; if (!string.IsNullOrEmpty(t)) word = t; }
                        if (kind != "tool_use") continue;
                        var input = Json.Get(c, "input") as Dictionary<string, object>;
                        string tool = Json.Get(c, "name") as string ?? "", file = Json.Get(input, "file_path") as string;
                        steps++;
                        halts.Add(Halt(tool, input));
                        if (halts.Count > 5) halts.RemoveAt(0);
                        if (file != null && tool != "Read") writing[Json.Get(c, "id") as string ?? ""] = file;
                    }
                    break;
                case "user":
                    if (parts == null) break;
                    foreach (object x in parts)
                    {
                        var c = x as Dictionary<string, object>;
                        string f, k = Json.Get(c, "tool_use_id") as string;
                        if (k == null || !writing.TryGetValue(k, out f)) continue;
                        writing.Remove(k);
                        if (!true.Equals(Json.Get(c, "is_error"))) files.Add(f);
                    }
                    break;
                case "control_request":
                    var r = Json.Get(o, "request") as Dictionary<string, object>;
                    string rid = Json.Get(o, "request_id") as string;
                    if (rid == null) break;
                    if (Json.Get(r, "subtype") as string != "can_use_tool") { Send("{\"type\":\"control_response\",\"response\":{\"subtype\":\"error\",\"request_id\":" + Ai.Q(rid) + ",\"error\":\"not supported\"}}"); break; }
                    if (stopping) break;
                    string name = Json.Get(r, "tool_name") as string ?? "";
                    var i = Json.Get(r, "input") as Dictionary<string, object>;
                    var q = new Ask { N = ++asks, Request = rid, Input = i ?? new Dictionary<string, object>(), Title = Heading(name), Detail = Detail(name, i) };
                    if (name == "AskUserQuestion") { q.Questions = Json.Get(i, "questions") as List<object>; if (q.Questions != null && q.Questions.Count == 0) q.Questions = null; }
                    waiting.Add(q);
                    state = "held";
                    break;
                case "control_cancel_request":
                    string gone = Json.Get(o, "request_id") as string;
                    waiting.RemoveAll(delegate (Ask w) { return w.Request == gone; });
                    if (waiting.Count == 0 && state == "held") state = "work";
                    break;
                case "result":
                    string said = Json.Get(o, "result") as string;
                    bool bad = true.Equals(Json.Get(o, "is_error"));
                    if (stopping) End("stopped", null);
                    else if (bad && said != null && said.Contains("/login")) End("failed", "Claude Code is signed out on the laptop. Open a terminal there and run: claude auth login");
                    else End(bad ? "failed" : "done", string.IsNullOrEmpty(said) ? null : said);
                    break;
            }
        }

        void End(string how, string words)
        {
            state = how; ended = DateTime.Now; waiting.Clear();
            if (words != null) word = words;
            var p = proc; proc = null;
            if (p != null)
                ThreadPool.QueueUserWorkItem(delegate
                {
                    try { p.StandardInput.Close(); } catch (IOException) { } catch (InvalidOperationException) { }
                    try { if (!p.WaitForExit(8000)) Kill(p); } catch (InvalidOperationException) { }
                    p.Dispose();
                });
            if (told != null) told(how == "done" ? "Claude finished what you asked from your phone. Click me to open it." : how == "stopped" ? "Claude stopped, as you asked from your phone." : "Claude couldn't finish what you asked from your phone.", how != "failed" && id.Length > 0);
        }

        // ------------------------------------------------------------- words for the phone
        static string File_(Dictionary<string, object> i) { string f = Json.Get(i, "file_path") as string ?? Json.Get(i, "notebook_path") as string; return f == null ? "" : f.Substring(f.LastIndexOfAny(new[] { '\\', '/' }) + 1); }

        public static string Halt(string tool, Dictionary<string, object> i)
        {
            string what = Json.Get(i, "description") as string ?? Json.Get(i, "command") as string ?? "";
            switch (tool)
            {
                case "Read": return "Read " + File_(i);
                case "Write": return "Write " + File_(i);
                case "Edit": case "MultiEdit": case "NotebookEdit": return "Edit " + File_(i);
                case "Bash": case "PowerShell": return "Run " + what;
                case "Grep": case "Glob": return "Search " + (Json.Get(i, "pattern") as string);
                case "WebSearch": return "Look up " + (Json.Get(i, "query") as string);
                case "WebFetch": return "Open " + (Json.Get(i, "url") as string);
                case "Task": case "Agent": return "Helper " + what;
                case "AskUserQuestion": return "Ask you";
                default: return tool.StartsWith("mcp__") ? tool.Substring(5).Replace("__", " ").Replace('_', ' ') : tool;
            }
        }
        static string Heading(string tool)
        {
            switch (tool)
            {
                case "Write": return "Write a file?";
                case "Edit": case "MultiEdit": case "NotebookEdit": return "Change a file?";
                case "Bash": case "PowerShell": return "Run this command?";
                case "WebFetch": return "Open a web page?";
                case "ExitPlanMode": return "Follow this plan?";
                default: return "Use " + PhoneLink.Clean(Halt(tool, null), 40) + "?";
            }
        }
        // Everything a yes would allow. If it is cut, it says so.
        public static string Detail(string tool, Dictionary<string, object> i)
        {
            if (i == null) return "";
            string s, path = Json.Get(i, "file_path") as string;
            if (tool == "Write") s = path + "\n\n" + Json.Get(i, "content");
            else if (tool == "Edit") s = path + (true.Equals(Json.Get(i, "replace_all")) ? "\n(everywhere in the file)" : "") + "\n\nOLD\n" + Json.Get(i, "old_string") + "\n\nNEW\n" + Json.Get(i, "new_string");
            else if (tool == "Bash" || tool == "PowerShell") s = Json.Get(i, "command") + (Json.Get(i, "description") == null ? "" : "\n\n" + Json.Get(i, "description"));
            else if (tool == "ExitPlanMode" && Json.Get(i, "plan") is string) s = (string)Json.Get(i, "plan");
            else
            {
                var sb = new StringBuilder();
                foreach (var kv in i) sb.Append(kv.Key).Append(": ").Append(kv.Value as string ?? Write(kv.Value)).Append('\n');
                s = sb.ToString();
            }
            return Cut(s);
        }
        static string Cut(string s) { return s.Length <= MostShown ? s : "NOT ALL OF IT FITS HERE: " + (s.Length - MostShown) + " more characters are on the laptop.\n\n" + s.Substring(0, MostShown); }

        public static string Write(object v)
        {
            if (v == null) return "null";
            if (v is string) return Ai.Q((string)v);
            if (v is bool) return (bool)v ? "true" : "false";
            if (v is double) return ((double)v).ToString("R", CultureInfo.InvariantCulture);
            var sb = new StringBuilder();
            var d = v as Dictionary<string, object>;
            if (d != null)
            {
                foreach (var kv in d) sb.Append(sb.Length == 0 ? "" : ",").Append(Ai.Q(kv.Key)).Append(':').Append(Write(kv.Value));
                return "{" + sb + "}";
            }
            var l = v as List<object>;
            if (l == null) return Ai.Q(Convert.ToString(v, CultureInfo.InvariantCulture));
            foreach (object x in l) sb.Append(sb.Length == 0 ? "" : ",").Append(Write(x));
            return "[" + sb + "]";
        }

        // box: state, door, run number, title, seconds, steps, files, copy, chat id. Titles and words only go through an open door.
        public string Report(bool guarded)
        {
            lock (gate)
            {
                int door = Door(guarded);
                var sb = new StringBuilder("box\t" + state + "\t" + door + "\t" + runs + "\t");
                if (door != 0) return sb.Append("\t0\t0\t0\t0\t\n").ToString();
                sb.Append(PhoneLink.Clean(title, 60)).Append('\t').Append((int)((proc != null ? DateTime.Now : ended) - began).TotalSeconds).Append('\t').Append(steps).Append('\t').Append(files.Count).Append('\t').Append(copied ? 1 : 0).Append('\t').Append(id).Append('\n');
                if (state != "idle")
                {
                    foreach (string h in halts) sb.Append("halt\t").Append(PhoneLink.Clean(h, 60)).Append('\n');
                    if (word.Length > 0) sb.Append("word\t").Append(PhoneLink.Escape(Cut(word))).Append('\n');
                    if (waiting.Count > 0) Show(sb, waiting[0]);
                }
                if (lookAt != 0 && DateTime.UtcNow.Ticks - lookAt < TimeSpan.TicksPerSecond * 12)
                {
                    if (Interlocked.CompareExchange(ref reading, 1, 0) == 0) ThreadPool.QueueUserWorkItem(delegate { try { Read(); } finally { reading = 0; } });
                    sb.Append(lines);
                    foreach (var l in cache.Values) if (l.Id == wanted && !string.IsNullOrEmpty(l.Last)) { sb.Append("last\t").Append(l.Id).Append('\t').Append(PhoneLink.Escape(Cut(l.Last))).Append('\n'); break; }
                }
                return sb.ToString();
            }
        }
        static void Show(StringBuilder sb, Ask q)
        {
            if (q.Questions == null) { sb.Append("ask\t").Append(q.N).Append("\ty\t").Append(q.Title).Append('\t').Append(PhoneLink.Escape(q.Detail)).Append('\n'); return; }
            var d = q.Questions[q.At] as Dictionary<string, object>;
            sb.Append("ask\t").Append(q.N).Append("\tq\t").Append(PhoneLink.Clean(Json.Get(d, "question") as string, 300)).Append("\t\n");
            foreach (object x in Json.Get(d, "options") as List<object> ?? new List<object>())
                sb.Append("pick\t").Append(PhoneLink.Clean(Json.Get(x as Dictionary<string, object>, "label") as string, 60)).Append('\t').Append(PhoneLink.Clean(Json.Get(x as Dictionary<string, object>, "description") as string, 120)).Append('\n');
        }

        // ------------------------------------------------------------- the chats on this laptop
        static uint Number(string cwd) { uint h = 2166136261; foreach (char c in cwd.ToLowerInvariant()) h = (h ^ c) * 16777619; return h; }

        void Read()
        {
            var found = new List<FileInfo>();
            try { foreach (var d in new DirectoryInfo(Path.Combine(Home, @".claude\projects")).GetDirectories()) found.AddRange(d.GetFiles("*.jsonl")); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            found.Sort(delegate (FileInfo a, FileInfo b) { return b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc); });
            var list = new List<Line>();
            string temp = Path.GetTempPath().TrimEnd('\\');
            for (int i = 0; i < found.Count && i < 40 && list.Count < 18; i++)
            {
                FileInfo f = found[i];
                Line l;
                lock (gate) cache.TryGetValue(f.FullName, out l);
                if (l == null || l.At != f.LastWriteTimeUtc)
                {
                    try { l = Parse(AgentWatch.Tail(f.FullName)); } catch (IOException) { continue; } catch (UnauthorizedAccessException) { continue; }
                    l.Id = Path.GetFileNameWithoutExtension(f.Name); l.At = f.LastWriteTimeUtc;
                    if (l.Cwd != null && Guid_.IsMatch(l.Id)) lock (gate) cache[f.FullName] = l;
                }
                if (l.Cwd == null || !Guid_.IsMatch(l.Id) || l.Cwd.StartsWith(temp, StringComparison.OrdinalIgnoreCase) || !Directory.Exists(l.Cwd)) continue;
                list.Add(l);
            }
            var open = Open();
            var sb = new StringBuilder(); var yards = new HashSet<string>(StringComparer.OrdinalIgnoreCase); var tail = new StringBuilder();
            foreach (var l in list)
            {
                string project = PhoneLink.Clean(Path.GetFileName(l.Cwd.TrimEnd('\\')), 40);
                sb.Append("line\t").Append(l.Id).Append('\t').Append(PhoneLink.Clean(l.Title ?? project, 60)).Append('\t').Append(project).Append('\t').Append((int)(DateTime.UtcNow - l.At).TotalMinutes).Append('\t').Append(open.Contains(l.Id) ? 1 : 0).Append('\n');
                if (yards.Add(l.Cwd) && yards.Count <= 7) tail.Append("yard\t").Append(Number(l.Cwd)).Append('\t').Append(project).Append('\n');
            }
            lock (gate) lines = sb.ToString() + tail;
        }

        // The end of a chat's log: its title, folder and Claude's last words.
        static Line Parse(string tail)
        {
            var l = new Line(); string last = null;
            string[] rows = tail.Split('\n');
            for (int i = rows.Length - 1; i >= 0 && (l.Title == null || l.Cwd == null || l.Last == null); i--)
            {
                string s = rows[i];
                bool name = l.Title == null && (s.Contains("\"custom-title\"") || s.Contains("\"ai-title\"")), end = last == null && s.Contains("\"last-prompt\"");
                if (!name && !end && !s.Contains("\"cwd\"")) continue;
                Dictionary<string, object> d;
                try { d = Json.Parse(s) as Dictionary<string, object>; } catch (Exception) { continue; }     // cut in half by the tail
                string type = Json.Get(d, "type") as string;
                if (type == "custom-title") l.Title = Json.Get(d, "customTitle") as string;
                else if (type == "ai-title" && l.Title == null) l.Title = Json.Get(d, "aiTitle") as string;
                else if (type == "last-prompt") last = Json.Get(d, "lastPrompt") as string;
                if (l.Cwd == null) l.Cwd = Json.Get(d, "cwd") as string;
                if (l.Last != null || type != "assistant" || true.Equals(Json.Get(d, "isSidechain"))) continue;
                foreach (object x in Json.Get(Json.Get(d, "message") as Dictionary<string, object>, "content") as List<object> ?? new List<object>())
                    if (Json.Get(x as Dictionary<string, object>, "type") as string == "text") l.Last = Json.Get(x as Dictionary<string, object>, "text") as string;
            }
            if (l.Title == null) l.Title = last;
            return l;
        }
        public static string TitleOf(string tail) { var l = Parse(tail); return l.Title + "|" + l.Cwd + "|" + l.Last; }

        // Chats some Claude window or terminal on this laptop has open right now.
        static HashSet<string> Open()
        {
            var r = new HashSet<string>();
            try
            {
                foreach (string f in Directory.GetFiles(Path.Combine(Home, @".claude\sessions"), "*.json"))
                {
                    Dictionary<string, object> d;
                    try { d = Json.Parse(File.ReadAllText(f)) as Dictionary<string, object>; } catch (Exception) { continue; }
                    object n = Json.Get(d, "pid"); string s = Json.Get(d, "sessionId") as string;
                    if (!(n is double) || s == null) continue;
                    try { using (Process.GetProcessById((int)(double)n)) r.Add(s); } catch (ArgumentException) { }
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return r;
        }

        // The phone's chat, in a terminal on this laptop.
        public void OpenHere()
        {
            string s, d;
            lock (gate) { s = id; d = cwd; }
            if (exe == null || !Guid_.IsMatch(s) || !Directory.Exists(d)) return;
            try { Process.Start(new ProcessStartInfo(exe, "--resume " + s) { WorkingDirectory = d, UseShellExecute = true }); } catch (Win32Exception) { }
        }

        public void Dispose() { Process p; lock (gate) { p = proc; proc = null; } if (p != null) Kill(p); }
    }

    sealed class PinForm : Form
    {
        readonly TextBox box = new TextBox { UseSystemPasswordChar = true, MaxLength = 8, Left = 20, Top = 76, Width = 140, Font = new Font("Segoe UI", 14f) };
        public string Pin { get { return box.Text; } }
        public PinForm(bool change)
        {
            Text = change ? "Change the phone's PIN" : "Set a PIN for the phone";
            AutoScaleMode = AutoScaleMode.Dpi; Font = new Font("Segoe UI", 9f);
            FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = MinimizeBox = false; StartPosition = FormStartPosition.CenterScreen; ClientSize = new Size(380, 172);
            var say = new Label { Left = 20, Top = 16, Width = 340, Height = 52, Text = "Away from home, or while this laptop is locked, the phone asks for this PIN before it can use Claude. 4 to 8 digits." };
            var ok = new Button { Text = "Save", Left = 190, Top = 126, Width = 80, DialogResult = DialogResult.OK, Enabled = false };
            var no = new Button { Text = "Cancel", Left = 280, Top = 126, Width = 80, DialogResult = DialogResult.Cancel };
            box.TextChanged += delegate { ok.Enabled = SignalBox.GoodPin(box.Text); };
            Controls.AddRange(new Control[] { say, box, ok, no });
            AcceptButton = ok; CancelButton = no;
        }
    }
}
