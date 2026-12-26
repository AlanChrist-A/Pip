using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;
using Timer = System.Threading.Timer;

namespace DeskPip
{
    // The phone companion's link. The phone listens and Pip dials out, so Windows Firewall needs no opening.
    // TLS 1.2: the phone pins Pip's certificate, then proves itself with the 256-bit token from pairing.
    // Lines are tab-separated text. Down: a state block. Up: one short command per line.
    sealed class PhoneLink
    {
        const int Port = 47615, MaxLine = 8192;
        const string Package = "com.deskpip.phone";
        static readonly string RelayPath = Path.Combine(Settings.Dir, "phone-relay.dat");
        static readonly string FilePath = Path.Combine(Settings.Dir, "phone.dat");
        static readonly string LastPath = Path.Combine(Settings.Dir, "phone-ip.txt");     // a sleeping phone misses the broadcast; its certificate still decides
        static readonly byte[] Entropy = Encoding.UTF8.GetBytes("DeskPip.phone");

        readonly App app;
        readonly Action<Action> ui;
        readonly object gate = new object();
        string token;                       // null = not paired
        X509Certificate2 cert;
        bool met;                               // the last attempt reached the phone
        IPAddress last, refused;            // refused: answered, but couldn't prove it is the phone
        TcpClient live;
        ClientWebSocket away;
        string relayHost, relayKey;         // null = no relay set up
        public volatile bool ConnectedAway;
        volatile bool stop, locked, ring;
        public volatile bool Connected;
        readonly PhoneInput input = new PhoneInput();
        readonly AgentWatch agents = new AgentWatch();
        readonly PhoneMic mic;
        readonly PhoneSound sound;
        readonly Activity activity = new Activity();
        public readonly SignalBox Box;
        readonly object pen = new object();     // one writer at a time: the state each second, and sound in between
        SslStream home;
        long shopAt, denAt;                     // when the phone last showed the Workshop or the sound board

        public PhoneLink(App app, Action<Action> ui) { this.app = app; this.ui = ui; Box = new SignalBox(delegate (string s, bool open) { ui(delegate { app.Say(s, 9000); if (open && app.PendingBrief == null) { app.PendingBrief = Box.OpenHere; app.PendingBriefAt = DateTime.Now; } }); }, null); mic = new PhoneMic(ui, delegate { return app.Assistant; }); sound = new PhoneSound(SendHome, delegate (string s) { ui(delegate { app.Say(s, 9000); }); }); }
        public bool Ring() { ring = Connected || ConnectedAway; return ring; }

        // The only things the phone can ask Pip to run, whatever it sends.
        public static string Phrase(string button)
        {
            switch (button)
            {
                case "lock": return "lock";
                case "shot": return "take a screenshot";
                case "mute": return "mute";
                case "code": return "coding mode";
                case "brief": return "brief me";
                default: return null;
            }
        }

        public bool Paired { get { return token != null; } }

        public void Start()
        {
            PhoneMic.PutBack();
            ThreadPool.QueueUserWorkItem(delegate { sound.Recover(); sound.Open(delegate { return Near && !locked; }); });
            LoadPairing();
            SystemEvents.SessionSwitch += OnSession;
            new Thread(Loop) { IsBackground = true, Name = "PhoneLink" }.Start();
            LoadRelay();
            if (relayHost != null) new Thread(AwayLoop) { IsBackground = true, Name = "PhoneLink.away" }.Start();
        }

        public void Stop()
        {
            stop = true;
            SystemEvents.SessionSwitch -= OnSession;
            Drop();
            input.Dispose();
            mic.Dispose();
            sound.Dispose();
            Box.Dispose();
        }

        void OnSession(object s, SessionSwitchEventArgs e)
        {
            if (e.Reason == SessionSwitchReason.SessionLock) locked = true;
            else if (e.Reason == SessionSwitchReason.SessionUnlock) locked = false;
        }

        void Drop() { lock (gate) { if (live != null) { try { live.Close(); } catch { } live = null; } if (away != null) { try { away.Abort(); } catch { } away = null; } } }

        // ------------------------------------------------------------- pairing (over USB, once)
        // Returns null on success, or a sentence to show.
        public string Pair()
        {
            string adb = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Android\Sdk\platform-tools\adb.exe");
            if (!File.Exists(adb)) return "I can't find adb, so I can't reach the phone over USB.";
            byte[] key = new byte[32];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(key);
            string newToken = Hex(key);
            byte[] pfx, der;
            using (var c = NewCert()) { pfx = c.Export(X509ContentType.Pfx); der = c.RawData; }
            // An unguessable name: other apps on the phone can't list /data/local/tmp.
            string tmp = Path.GetTempFileName(), remote = "/data/local/tmp/" + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllText(tmp, newToken + "\n" + Hex(der) + "\n");
                string o;
                if (!Adb(adb, "-d push \"" + tmp + "\" " + remote, out o)) return "I couldn't reach the phone. Plug it in over USB and allow debugging.";
                Adb(adb, "-d shell chmod 644 " + remote, out o);
                Adb(adb, "-d shell \"run-as " + Package + " sh -c 'mkdir -p files; cat " + remote + " > files/pair.new && mv files/pair.new files/pair && echo PAIRED'; rm " + remote + "\"", out o);
                if (!o.Contains("PAIRED")) return "The phone didn't accept the key. Is PipPhone installed?";
            }
            finally { try { File.Delete(tmp); } catch { } }
            Directory.CreateDirectory(Settings.Dir);
            byte[] plain = Encoding.UTF8.GetBytes(newToken + "\n" + Convert.ToBase64String(pfx));
            File.WriteAllBytes(FilePath, ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser));
            LoadPairing();
            Drop();
            return null;
        }

        // RSACng, because RSA.Create() here ignores KeySize and makes a weak 1024-bit key.
        public static X509Certificate2 NewCert()
        {
            using (var rsa = new RSACng(2048))
            {
                var req = new CertificateRequest("CN=DeskPip", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                return req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(20));
            }
        }

        public void Unpair()
        {
            token = null;
            try { File.Delete(FilePath); } catch { }
            Drop();
        }

        void LoadPairing()
        {
            try
            {
                if (!File.Exists(FilePath)) return;
                string[] p = Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(FilePath), Entropy, DataProtectionScope.CurrentUser)).Split('\n');
                cert = new X509Certificate2(Convert.FromBase64String(p[1]), "", X509KeyStorageFlags.UserKeySet);
                token = p[0];
            }
            catch { token = null; }
        }

        static bool Adb(string exe, string args, out string output)
        {
            var i = new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
            using (var p = Process.Start(i))
            {
                var read = p.StandardOutput.ReadToEndAsync();
                if (!p.WaitForExit(10000)) { p.Kill(); output = ""; return false; }
                output = read.Wait(2000) ? read.Result : "";
                return p.ExitCode == 0;
            }
        }

        static string Hex(byte[] b) { return BitConverter.ToString(b).Replace("-", "").ToLowerInvariant(); }

        // ------------------------------------------------------------- connection
        void Loop()
        {
            try { IPAddress.TryParse(File.ReadAllText(LastPath).Trim(), out last); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            int misses = 0;
            while (!stop)
            {
                if (token != null)
                {
                    met = false;
                    try { Session(); } catch { }
                    Connected = false;
                    input.ReleaseAll();
                    lock (gate) if (live != null) { try { live.Close(); } catch { } live = null; }      // not Drop(): the away line must survive this
                }
                misses = met || ConnectedAway ? 0 : misses + 1;
                Thread.Sleep(token == null ? 2000 : misses < 20 ? 3000 : 10000);       // every knock wakes a sleeping phone and costs it battery
            }
        }

        TcpClient Dial()
        {
            if (last != null) { var c = Try(last); if (c != null) return c; }
            var all = Discover();
            if (all.Count > 1) all.Remove(refused);
            foreach (IPAddress found in all)
            {
                var c = Try(found);
                if (c != null) return c;
            }
            return null;
        }

        static TcpClient Try(IPAddress ip)
        {
            var c = new TcpClient();
            try { if (c.ConnectAsync(ip, Port).Wait(1500) && c.Connected) return c; } catch { }
            c.Close();
            return null;
        }

        static List<IPAddress> Discover()
        {
            var found = new List<IPAddress>();
            byte[] ask = Encoding.ASCII.GetBytes("PIP?");
            foreach (IPAddress local in Dns.GetHostAddresses(Dns.GetHostName()))
            {
                if (local.AddressFamily != AddressFamily.InterNetwork) continue;
                try
                {
                    using (var u = new UdpClient(new IPEndPoint(local, 0)))
                    {
                        u.EnableBroadcast = true;
                        u.Client.ReceiveTimeout = 400;
                        u.Send(ask, ask.Length, new IPEndPoint(IPAddress.Broadcast, Port));
                        var from = new IPEndPoint(IPAddress.Any, 0);
                        for (int n = 0; n < 4; n++)
                            if (Encoding.ASCII.GetString(u.Receive(ref from)) == "PIP!" && !found.Contains(from.Address)) found.Add(from.Address);
                    }
                }
                catch (SocketException) { }
            }
            return found;
        }

        void Session()
        {
            string expect = token;
            TcpClient c = Dial();
            if (c == null) return;
            lock (gate) live = c;
            IPAddress peer = ((IPEndPoint)c.Client.RemoteEndPoint).Address;
            last = null; refused = peer;        // until it proves itself
            c.NoDelay = true;
            c.ReceiveTimeout = 10000;           // the phone pings every 3 s
            c.SendTimeout = 5000;
            Serve(c.GetStream(), false, delegate { try { c.Close(); } catch { } }, delegate { last = peer; refused = null; met = Connected = true; try { File.WriteAllText(LastPath, peer.ToString()); } catch (IOException) { } catch (UnauthorizedAccessException) { } });
        }

        // One conversation with the phone, at home or through the relay. Nothing is sent until it proves itself.
        void Serve(Stream pipe, bool remote, Action close, Action proven)
        {
            string expect = token;
            using (var over = new ManualResetEvent(false))
            using (var tls = new SslStream(pipe, false))
            {
                Thread writer = null;
                try
                {
                    tls.AuthenticateAsServer(cert, false, SslProtocols.Tls12, false);
                    var reader = new LineReader(tls);
                    if (!Same(reader.Next(), expect) || token != expect) return;
                    proven();
                    if (!remote) Thread.CurrentThread.Priority = ThreadPriority.AboveNormal;     // the mouse shouldn't wait behind a busy laptop
                    writer = new Thread(delegate () { Push(tls, remote, over, close); }) { IsBackground = true, Name = "PhoneLink.push" };
                    writer.Start();
                    string line;
                    while (!stop && token == expect && (line = reader.Next()) != null) if (!remote || AwayOk(line)) Command(line, remote);
                }
                finally { over.Set(); if (writer != null) writer.Join(6000); }
            }
        }

        // ------------------------------------------------------------- away from home
        // From outside, the phone can look and press a few harmless things. No mouse, no typing, no driving, no screenshots.
        public static bool AwayOk(string line)
        {
            string head = line.Split('\t')[0];
            return head == "ping" || head == "op" || head == "media" || head == "box" || line == "run\tlock" || line == "run\tbrief";
        }

        public static void SaveRelay(string host, string key)
        {
            Directory.CreateDirectory(Settings.Dir);
            File.WriteAllBytes(RelayPath, ProtectedData.Protect(Encoding.UTF8.GetBytes(host + "\n" + key), Entropy, DataProtectionScope.CurrentUser));
        }

        void LoadRelay()
        {
            try
            {
                if (!File.Exists(RelayPath)) return;
                string[] p = Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(RelayPath), Entropy, DataProtectionScope.CurrentUser)).Split('\n');
                relayKey = p[1];
                relayHost = p[0];
            }
            catch { relayHost = null; }
        }

        public bool HasRelay { get { return relayHost != null; } }

        void AwayLoop()
        {
            int wait = 5;
            while (!stop)
            {
                if (token != null && app.Cfg.PhoneAway)
                {
                    DateTime t0 = DateTime.UtcNow;
                    try { AwaySession(); } catch { }
                    ConnectedAway = false;
                    wait = (DateTime.UtcNow - t0).TotalMinutes > 1 ? 5 : Math.Min(wait * 2, 120);
                }
                for (int i = 0; i < wait && !stop; i++) Thread.Sleep(1000);
            }
        }

        void AwaySession()
        {
            using (var ws = new ClientWebSocket())
            {
                ws.Options.SetRequestHeader("X-Pip-Key", relayKey);
                ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(30);
                if (!ws.ConnectAsync(new Uri("wss://" + relayHost + "/laptop"), CancellationToken.None).Wait(15000)) return;
                lock (gate) away = ws;
                var pipe = new RelayStream(ws);
                while (!stop && app.Cfg.PhoneAway && pipe.WaitForPeer())
                {
                    try { Serve(pipe, true, delegate { }, delegate { ConnectedAway = true; }); }
                    catch (IOException) { }
                    catch (AuthenticationException) { }
                    ConnectedAway = false;
                }
            }
        }

        // The relay's messages as a plain stream. Text is the relay talking ("peer" or "alone") and ends the conversation; bytes are the phone.
        sealed class RelayStream : Stream
        {
            readonly ClientWebSocket ws;
            readonly byte[] buf = new byte[16384];
            int at, len;
            string note;
            public RelayStream(ClientWebSocket ws) { this.ws = ws; }

            bool Fill()
            {
                var r = ws.ReceiveAsync(new ArraySegment<byte>(buf), CancellationToken.None).Result;
                if (r.MessageType == WebSocketMessageType.Close) throw new EndOfStreamException();
                at = 0; len = r.Count;
                if (r.MessageType == WebSocketMessageType.Binary) return true;
                note = Encoding.UTF8.GetString(buf, 0, len);
                len = 0;
                return false;
            }

            public bool WaitForPeer()
            {
                at = len = 0;
                while (note != "peer") Fill();
                note = null;
                return true;
            }

            public override int Read(byte[] b, int off, int n)
            {
                while (at == len) if (note != null || !Fill()) return 0;
                n = Math.Min(n, len - at);
                Buffer.BlockCopy(buf, at, b, off, n);
                at += n;
                return n;
            }
            public override void Write(byte[] b, int off, int n)
            {
                lock (ws) if (!ws.SendAsync(new ArraySegment<byte>(b, off, n), WebSocketMessageType.Binary, true, CancellationToken.None).Wait(10000)) throw new IOException();
            }
            public override void Flush() { }
            public override bool CanRead { get { return true; } }
            public override bool CanWrite { get { return true; } }
            public override bool CanSeek { get { return false; } }
            public override long Length { get { throw new NotSupportedException(); } }
            public override long Position { get { throw new NotSupportedException(); } set { throw new NotSupportedException(); } }
            public override long Seek(long o, SeekOrigin s) { throw new NotSupportedException(); }
            public override void SetLength(long v) { throw new NotSupportedException(); }
        }

        // Compares without revealing how many characters matched.
        public static bool Same(string a, string b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            int d = 0;
            for (int i = 0; i < a.Length; i++) d |= a[i] ^ b[i];
            return d == 0;
        }

        // Bounded, so a broken peer can't fill memory.
        public sealed class LineReader
        {
            readonly Stream s;
            readonly byte[] buf = new byte[1024];
            int at, len;
            public LineReader(Stream s) { this.s = s; }
            public string Next()
            {
                var line = new MemoryStream();
                while (true)
                {
                    if (at == len) { len = s.Read(buf, 0, buf.Length); at = 0; if (len <= 0) return null; }
                    byte b = buf[at++];
                    if (b == '\n') return Encoding.UTF8.GetString(line.ToArray());
                    if (line.Length >= MaxLine) throw new InvalidDataException();
                    line.WriteByte(b);
                }
            }
        }

        // Sound goes out as it is recorded, only over the home Wi-Fi.
        void SendHome(string line)
        {
            byte[] b = Encoding.ASCII.GetBytes(line);
            lock (pen)
            {
                if (home == null) return;
                try { home.Write(b, 0, b.Length); } catch (IOException) { home = null; } catch (ObjectDisposedException) { home = null; } catch (InvalidOperationException) { home = null; }
            }
        }

        static bool Lately(ref long at) { long t = Interlocked.Read(ref at); return t != 0 && DateTime.UtcNow.Ticks - t < TimeSpan.TicksPerSecond * 8; }

        bool Near { get { lock (pen) return home != null; } }

        // The phone went away: its sound comes back here after 10 s, unless it returns first.
        void Gone(SslStream was)
        {
            lock (pen) { if (home != was) return; home = null; }
            sound.Lend(false);
            Thread.Sleep(10000);
            lock (pen) if (home != null) return;
            sound.Give();
        }

        // ------------------------------------------------------------- state, laptop to phone
        void Push(SslStream tls, bool remote, ManualResetEvent over, Action close)
        {
            try
            {
                while (!stop)
                {
                    if (remote && !app.Cfg.PhoneAway) break;
                    string crew = agents.Read();
                    if (!remote) crew += sound.Report(!locked && Lately(ref denAt)) + (!locked && Lately(ref shopAt) ? activity.Read() : "") + mic.Said;
                    if (app.Cfg.PhoneClaude) crew += Box.Report(remote || locked);
                    string state = null;
                    using (var ready = new ManualResetEvent(false))
                    {
                        ui(delegate { try { state = Snapshot(); } catch { } try { ready.Set(); } catch (ObjectDisposedException) { } });
                        ready.WaitOne(3000);
                    }
                    byte[] b = Encoding.UTF8.GetBytes("begin\n" + (remote ? "away\n" : "relay\t" + (app.Cfg.PhoneAway && relayHost != null ? relayHost + "\t" + relayKey : "\t") + "\ntime\t" + (long)(DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalSeconds + "\n") + state + crew + (remote || locked ? "" : (!sound.MicOn && mic.Ready(app.Cfg) ? "wispr\n" : "") + (mic.On ? "mic\n" : "")) + (ring ? "ring\n" : "") + "end\n");
                    ring = false;
                    lock (pen) { tls.Write(b, 0, b.Length); if (!remote) home = tls; }
                    if (over.WaitOne(remote && !Box.Busy ? 3000 : 1000)) return;
                }
            }
            catch { }
            finally { if (!remote) ThreadPool.QueueUserWorkItem(delegate { Gone(tls); }); }
            close();
        }

        public static string Clean(string s, int max)
        {
            if (s == null) return "";
            var sb = new StringBuilder();
            foreach (char ch in s) sb.Append(char.IsControl(ch) ? ' ' : ch);
            string t = sb.ToString().Trim();
            return t.Length <= max ? t : t.Substring(0, max);
        }

        readonly PhoneScan scans = new PhoneScan();
        string gotScan, clipOut;
        DateTime askedAt;
        string lastTold = "";

        // The laptop's clipboard, only when the phone asks. What a password manager marked private stays here.
        void CopyOut()
        {
            string text = null;
            try
            {
                var d = Clipboard.GetDataObject();
                if (d != null && !d.GetDataPresent("ExcludeClipboardContentFromMonitorProcessing") && !d.GetDataPresent("Clipboard Viewer Ignore")) text = d.GetData(DataFormats.UnicodeText) as string ?? "";
            }
            catch (ExternalException) { text = ""; }
            clipOut = "clip\t" + (Environment.TickCount & 0x7FFFFFFF) + "\t" + (text == null ? "0\t" : "1\t" + Escape(text.Length > 4000 ? text.Substring(0, 4000) : text)) + "\n";
        }

        public static string Escape(string s) { return s.Replace("\\", "\\\\").Replace("\r", "").Replace("\n", "\\n").Replace("\t", "\\t"); }
        public static string Unescape(string s)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < s.Length; i++)
            {
                if (s[i] != '\\' || i + 1 == s.Length) { sb.Append(s[i]); continue; }
                char c = s[++i];
                sb.Append(c == 'n' ? "\r\n" : c == 't' ? "\t" : c.ToString());
            }
            return sb.ToString();
        }

        static readonly string Boot = DateTime.UtcNow.Ticks.ToString(CultureInfo.InvariantCulture);
        PhoneOps opsMade;
        PhoneOps Ops        // UI thread
        {
            get
            {
                return opsMade ?? (opsMade = new PhoneOps(app.Notion, app.Local, delegate { return app.Cfg; }, ui, app.RefreshOrbit,
                    delegate (int secs, bool run) { app.Focus.Set(secs, run); app.OnFocusChanged(); }));
            }
        }

        static long Secs(DateTime local) { return (long)(local - new DateTime(1970, 1, 1)).TotalSeconds; }

        string Snapshot()           // UI thread
        {
            var sb = new StringBuilder();
            DateTime now = DateTime.Now;
            sb.Append("clock\t").Append(now.ToString("HH:mm\tddd d MMM\tHH", CultureInfo.InvariantCulture)).Append('\n');
            sb.Append("now\t").Append(Secs(now)).Append("\nboot\t").Append(Boot).Append('\n');
            float mem; double used, total;
            MemInfo.Read(out mem, out used, out total);
            PowerInfo p = PowerInfo.Read();
            sb.Append("sys\t").Append((int)Math.Max(0, app.Cpu.Value)).Append('\t').Append((int)mem).Append('\t')
              .Append(p.HasBattery ? p.Percent : -1).Append('\t').Append(p.OnAC ? 1 : 0).Append('\t').Append(locked ? 1 : 0).Append('\n');
            sb.Append("focus\t").Append(app.Focus.Text).Append('\t').Append(app.Focus.Running ? 1 : 0).Append('\t').Append(app.Focus.Active ? 1 : 0).Append('\n');
            var todos = app.AllTodos();
            int open = 0;
            foreach (var t in todos) if (!t.Checked) open++;
            sb.Append("open\t").Append(open).Append('\n');
            int[] post = app.Brief == null ? null : app.Brief.Counts;
            if (post != null) sb.Append("post\t").Append(post[0]).Append('\t').Append(post[1]).Append('\t').Append(post[2]).Append('\t').Append(post[3]).Append('\t').Append(app.Brief.CountsAt.ToString("HH:mm", CultureInfo.InvariantCulture)).Append('\n');
            KeyValuePair<int, string> brief = app.Brief == null ? new KeyValuePair<int, string>() : app.Brief.ForPhone;
            if (brief.Key != 0) sb.Append("brief\t").Append(brief.Key).Append('\n');
            sb.Append(brief.Value);
            if (app.Brief != null && app.Brief.MarkedRead.Count > 0) sb.Append("read\t").Append(string.Join(",", app.Brief.MarkedRead.ToArray())).Append('\n');
            // The phone keeps its own copy of to-dos and the briefing for when this laptop is off, so a lock here doesn't hide them.
            if (app.Notion.Configured) app.Notion.RefreshIfStale(Ops.Ready ? 300 : 30);
            if (Ops.Ready)
            {
                sb.Append("todos\n");
                int n = 0;
                foreach (var t in todos)
                {
                    if (string.IsNullOrEmpty(t.Id)) continue;       // still on its way to Notion
                    if (n++ == 30) break;
                    sb.Append("todo\t").Append(Clean(t.Id, 80)).Append('\t').Append(t.Checked ? 1 : 0).Append('\t').Append(t.Due.HasValue ? Secs(t.Due.Value) : 0).Append('\t').Append(Clean(t.Text, PhoneOps.Longest)).Append('\n');
                }
            }
            Ops.Report(sb);
            if (gotScan != null) { sb.Append("got\t").Append(gotScan).Append('\n'); gotScan = null; }
            if (locked) return sb.ToString();
            if (clipOut != null) { sb.Append(clipOut); clipOut = null; }
            if (mic.On) askedAt = DateTime.Now;
            if ((DateTime.Now - askedAt).TotalSeconds < 90 && app.Assistant != null)
            {
                string told = Clean(app.Assistant.Shown, 1500); bool on = app.Assistant.PhoneBusy;
                if (on || told != lastTold) { askedAt = DateTime.Now; lastTold = told; }      // a slow answer still gets there
                sb.Append("reply\t").Append(told).Append('\t').Append(on ? 1 : 0).Append('\t').Append(app.Assistant.PhoneTurn).Append('\n');
            }
            if (app.Brief != null && app.Brief.Calling != null) sb.Append("call\t").Append(app.Brief.Calling).Append('\n');
            var tr = Media.Now();
            if (tr != null) sb.Append("music\t").Append(tr.Paused ? 0 : 1).Append('\t').Append(Clean(tr.Title, 80)).Append('\n');
            return sb.ToString();
        }

        // ------------------------------------------------------------- commands, phone to laptop
        void Command(string line, bool remote)
        {
            string[] a = line.Split('\t');
            int x, y, z;
            if (locked && a[0] != "box" && a[0] != "media" && a[0] != "op" && a[0] != "scan" && a[0] != "part" && a[0] != "scanned") return;
            switch (a[0])
            {
                case "move": if (a.Length == 3 && Int(a[1], 400, out x) && Int(a[2], 400, out y)) input.Move(x, y); break;
                case "scroll": if (a.Length == 2 && Int(a[1], 1200, out x)) input.Scroll(x); break;
                case "button": if (a.Length == 3 && Int(a[1], 1, out x) && Int(a[2], 1, out y)) input.Button(x == 1, y == 1); break;
                case "text": if (a.Length == 2) PhoneInput.Type(a[1]); break;
                case "key": if (a.Length == 2) PhoneInput.Press(a[1]); break;
                case "wheel": if (a.Length == 6 && Int(a[1], 100, out x) && Int(a[2], 1, out y) && Int(a[3], 1, out z)) input.Drive(x, y == 1, z == 1, a[4] == "1", a[5] == "1"); break;
                case "look": if (a.Length == 2) { if (a[1] == "shop") Interlocked.Exchange(ref shopAt, DateTime.UtcNow.Ticks); else if (a[1] == "den") Interlocked.Exchange(ref denAt, DateTime.UtcNow.Ticks); } break;
                case "ear":     // with an app's number: play it on the phone; alone: play it here again
                    uint pid = 0;
                    if (a.Length == 1 || a.Length == 2 && uint.TryParse(a[1], NumberStyles.None, CultureInfo.InvariantCulture, out pid)) ThreadPool.QueueUserWorkItem(delegate { if (pid == 0) sound.Give(); else sound.Take(pid); });
                    break;
                case "earmic": if (a.Length == 2 && !mic.On) ThreadPool.QueueUserWorkItem(delegate { sound.Lend(a[1] == "1"); }); break;
                case "run":
                    string say = a.Length == 2 ? Phrase(a[1]) : null;
                    if (say != null) ui(delegate { if (app.Assistant != null) app.Assistant.Run(say); });
                    break;
                case "say":     // spoken to the phone; the same as typing it to Pip
                    if (a.Length != 2 || a[1].Length > 1000) break;
                    ui(delegate { if (app.Assistant != null) { askedAt = DateTime.Now; app.Assistant.FromPhone(Clean(a[1], 1000)); mic.Tell(1); } else mic.Tell(0); });
                    break;
                case "mic":     // 1 for Pip, 2 for the cursor, 0 done, -1 never mind
                    if (a.Length != 2 || !Int(a[1], 2, out x)) break;
                    if (x < 1) mic.Stop(x < 0);
                    else ui(delegate { if (x == 1) askedAt = DateTime.Now.AddSeconds(30); mic.Start(x == 2); });
                    break;
                case "pcm": if (a.Length == 2) { if (sound.MicOn) sound.Hear(a[1]); else mic.Push(a[1]); } break;
                case "clip": ui(delegate { if (a.Length == 1) CopyOut(); else if (a[1].Length > 0) { try { Clipboard.SetText(Unescape(a[1])); app.Say("Copied from your phone.", 3000); } catch (ExternalException) { } } }); break;
                case "call": if (a.Length == 2) ui(delegate { if (app.Brief != null) app.Brief.CallFromPhone(a[1] == "1"); }); break;
                case "scan": scans.Begin(a); break;
                case "part": scans.Part(a); break;
                case "scanned":
                    string file = scans.End(a);
                    if (file == null) break;
                    ui(delegate
                    {
                        gotScan = a[1];
                        if (app.PendingBrief == null) { app.PendingBrief = delegate { try { Process.Start(file); } catch (System.ComponentModel.Win32Exception) { } }; app.PendingBriefAt = DateTime.Now; app.Say("Your scan is here. Click me to open it.", 8000); }
                        else app.Say("Your scan is in Pictures\\Pip.", 6000);
                    });
                    break;
                case "op": ui(delegate { Ops.Take(a); }); break;
                case "box": if (app.Cfg.PhoneClaude) Box.Take(a, remote || locked); break;
                case "media":
                    if (a.Length != 2) break;
                    if (a[1] == "next") Media.Send(Media.Next); else if (a[1] == "prev") Media.Send(Media.Prev); else if (a[1] == "play") Media.Send(Media.PlayPause);
                    Media.Changed();
                    break;
            }
        }

        static bool Int(string s, int limit, out int v)
        {
            return int.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out v) && v >= -limit && v <= limit;
        }
    }

    // Mouse and driving keys. Every key it presses is released if the phone goes quiet.
    sealed class PhoneInput : IDisposable
    {
        [DllImport("user32.dll")] static extern void mouse_event(uint flags, int dx, int dy, int data, UIntPtr extra);
        [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
        [DllImport("user32.dll")] static extern uint MapVirtualKey(uint code, uint type);
        const byte Left = 0x25, Up = 0x26, Right = 0x27, Down = 0x28;

        readonly object gate = new object();
        readonly HashSet<byte> held = new HashSet<byte>();
        readonly Timer timer;
        bool leftDown, rightDown, gas, brake, hand, wasd;
        int steer, lastDrive;
        bool driving, turning;
        readonly Stopwatch turn = new Stopwatch();

        public PhoneInput() { timer = new Timer(delegate { Tick(); }, null, Timeout.Infinite, Timeout.Infinite); }

        public void Move(int dx, int dy) { mouse_event(1, dx, dy, 0, UIntPtr.Zero); }
        public void Scroll(int d) { mouse_event(0x800, 0, 0, d, UIntPtr.Zero); }

        public void Button(bool right, bool down)
        {
            lock (gate)
            {
                if ((right ? rightDown : leftDown) == down) return;
                if (right) rightDown = down; else leftDown = down;
                mouse_event(right ? (down ? 8u : 16u) : (down ? 2u : 4u), 0, 0, 0, UIntPtr.Zero);
            }
        }

        [DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint ms);
        [DllImport("winmm.dll")] static extern uint timeEndPeriod(uint ms);

        public void Drive(int s, bool g, bool b, bool useWasd, bool h)
        {
            lock (gate)
            {
                if (useWasd != wasd) { ReleaseKeys(); wasd = useWasd; }
                bool flip = s < 0 != steer < 0;
                steer = s; gas = g; brake = b; hand = h; lastDrive = Environment.TickCount;
                bool now = Math.Abs(s) >= DeadZone;
                if (now && (!turning || flip)) { turn.Reset(); turn.Start(); }      // a new turn presses its key at once
                turning = now;
                if (!driving) { driving = true; timeBeginPeriod(1); timer.Change(5, 5); }
                Apply();
            }
        }

        const int DeadZone = 6, Beat = 90;

        // Keyboard games only know left or right, so a gentle turn becomes short taps and a hard turn a steady hold.
        public static bool SteerOn(int amount, long ms)
        {
            int a = Math.Abs(amount);
            if (a < DeadZone) return false;
            if (a > 85) return true;
            return ms % Beat < Math.Max(18, a * Beat / 100);        // under 18 ms a game's frame can miss the tap
        }

        void Tick()
        {
            lock (gate)
            {
                if (!driving) return;
                if (unchecked(Environment.TickCount - lastDrive) > 400) { Park(); return; }
                Apply();
            }
        }

        void Park()
        {
            ReleaseKeys();
            turning = false;
            if (!driving) return;
            driving = false;
            timer.Change(Timeout.Infinite, Timeout.Infinite);
            timeEndPeriod(1);
        }

        void Apply()
        {
            bool on = SteerOn(steer, turn.ElapsedMilliseconds);
            Key(wasd ? (byte)'A' : Left, on && steer < 0);
            Key(wasd ? (byte)'D' : Right, on && steer > 0);
            Key(wasd ? (byte)'W' : Up, gas);
            Key(wasd ? (byte)'S' : Down, brake);
            Key(0x20, hand);
        }

        // ---------------- the phone's keyboard. What is typed is never logged.
        [StructLayout(LayoutKind.Sequential)] struct KeyIn { public uint Type; public Ki Ki; }
        [StructLayout(LayoutKind.Sequential)] struct Ki { public ushort Vk, Scan; public uint Flags, Time; public IntPtr Extra; public uint Pad1, Pad2; }
        [DllImport("user32.dll")] static extern uint SendInput(uint n, KeyIn[] keys, int size);

        static void Send(List<KeyIn> k) { if (k.Count > 0) SendInput((uint)k.Count, k.ToArray(), Marshal.SizeOf(typeof(KeyIn))); }
        static KeyIn Stroke(ushort vk, ushort scan, uint flags) { return new KeyIn { Type = 1, Ki = new Ki { Vk = vk, Scan = scan, Flags = flags } }; }

        public static void Type(string s)
        {
            var k = new List<KeyIn>();
            foreach (char c in s) if (!char.IsControl(c)) { k.Add(Stroke(0, c, 4)); k.Add(Stroke(0, c, 6)); }
            Send(k);
        }

        // "enter", "ctrl+c", "alt+tab". Null when it isn't a key this keyboard has. Modifiers first, key last.
        public static List<byte> Chord(string s)
        {
            var vks = new List<byte>();
            string[] p = s.Split('+');
            for (int i = 0; i < p.Length; i++)
            {
                byte vk;
                switch (p[i])
                {
                    case "ctrl": vk = 0x11; break;
                    case "alt": vk = 0x12; break;
                    case "win": vk = 0x5B; break;
                    case "back": vk = 8; break;
                    case "tab": vk = 9; break;
                    case "enter": vk = 13; break;
                    case "esc": vk = 27; break;
                    case "pgup": vk = 0x21; break;
                    case "pgdn": vk = 0x22; break;
                    case "f5": vk = 0x74; break;
                    case "left": vk = Left; break;
                    case "up": vk = Up; break;
                    case "right": vk = Right; break;
                    case "down": vk = Down; break;
                    default:
                        if (p[i].Length != 1 || !(p[i][0] >= 'a' && p[i][0] <= 'z' || p[i][0] >= '0' && p[i][0] <= '9' || p[i][0] == ' ')) return null;
                        vk = (byte)char.ToUpperInvariant(p[i][0]);
                        break;
                }
                if (vks.Contains(vk) || vks.Count == 4) return null;
                vks.Add(vk);
            }
            return vks;
        }

        public static void Press(string chord)
        {
            var vks = Chord(chord);
            if (vks == null) return;
            var k = new List<KeyIn>();
            foreach (byte vk in vks) k.Add(Stroke(vk, (ushort)MapVirtualKey(vk, 0), Ext(vk)));
            for (int i = vks.Count - 1; i >= 0; i--) k.Add(Stroke(vks[i], (ushort)MapVirtualKey(vks[i], 0), Ext(vks[i]) | 2u));
            Send(k);
        }

        static uint Ext(byte vk) { return vk >= 0x21 && vk <= Down || vk == 0x5B ? 1u : 0u; }

        void Key(byte vk, bool down)
        {
            if (down ? !held.Add(vk) : !held.Remove(vk)) return;
            keybd_event(vk, (byte)MapVirtualKey(vk, 0), Ext(vk) | (down ? 0u : 2u), UIntPtr.Zero);
        }

        void ReleaseKeys() { foreach (byte vk in new List<byte>(held)) Key(vk, false); }

        public void ReleaseAll()
        {
            lock (gate) Park();
            Button(false, false);
            Button(true, false);
        }

        public void Dispose() { ReleaseAll(); timer.Dispose(); }
    }

    // Changes made on the phone, maybe while this laptop was off. Each has an id, and the phone keeps sending it
    // until Pip confirms it really happened, so nothing is lost and nothing is done twice. UI thread only.
    sealed class PhoneOps
    {
        public const int Longest = 400;
        const int Patience = 60;            // tries, about 5 s apart, before giving up on a change Notion or Gmail keeps refusing
        static readonly string DonePath = Path.Combine(Settings.Dir, "phone-done.txt");     // ids only
        readonly NotionStore notion;
        readonly LocalReminders local;
        readonly Func<Settings> cfg;
        readonly Action<Action> ui;
        readonly Action changed;
        readonly Action<int, bool> timer;
        readonly List<string> done = new List<string>(), acks = new List<string>();
        readonly Dictionary<string, Func<bool?>> waiting = new Dictionary<string, Func<bool?>>();     // null = not known yet
        readonly Dictionary<string, int> tries = new Dictionary<string, int>();

        public PhoneOps(NotionStore notion, LocalReminders local, Func<Settings> cfg, Action<Action> ui, Action changed, Action<int, bool> timer)
        {
            this.notion = notion; this.local = local; this.cfg = cfg; this.ui = ui; this.changed = changed; this.timer = timer;
            try { if (File.Exists(DonePath)) done.AddRange(File.ReadAllLines(DonePath)); } catch (IOException) { }
        }

        // Until Notion has answered once, "not in the list" means nothing.
        public bool Ready { get { return !notion.Configured || notion.LastOk != DateTime.MinValue; } }

        public static bool Uids(string s) { return Regex.IsMatch(s, @"^[0-9]{1,10}(,[0-9]{1,10}){0,99}\z"); }

        // op, id, kind, ...
        public void Take(string[] a)
        {
            if (a.Length < 4 || !Regex.IsMatch(a[1], @"^[0-9a-f]{16}\z")) return;
            string id = a[1];
            if (done.Contains(id)) { acks.Add(id); return; }
            if (waiting.ContainsKey(id)) return;
            string kind = a[2];
            if (kind != "timer" && kind != "read" && kind != "note" && !Ready) return;        // the phone asks again
            int n;
            tries.TryGetValue(id, out n);
            tries[id] = n + 1;
            bool giveUp = n >= Patience;
            switch (kind)
            {
                case "timer":
                    int secs;
                    if (a.Length == 5 && int.TryParse(a[3], NumberStyles.None, CultureInfo.InvariantCulture, out secs) && secs <= 7200) timer(secs, a[4] == "1");
                    Finish(id);
                    break;
                case "note":
                    string note = PhoneLink.Clean(a[3], 1500);
                    if (note.Length == 0 || Notes.Remember(cfg(), note) != null) { Finish(id); break; }
                    if (giveUp) { local.Add(note.Length > Longest ? note.Substring(0, Longest) : note, null, false); changed(); Finish(id); }      // no vault: a reminder is better than nothing
                    break;
                case "read": Read(id, a[3], giveUp); break;
                case "add":
                    string text = PhoneLink.Clean(a[3], Longest);
                    bool ticked = a.Length == 5 && a[4] == "1";
                    if (text.Length == 0) { Finish(id); break; }
                    if (!notion.Configured || ticked || giveUp)
                    {
                        local.Add(text, null, false);
                        if (ticked) { local.Items[local.Items.Count - 1].Checked = true; local.Save(); }
                        changed();
                        Finish(id);
                        break;
                    }
                    notion.CreateTodo(text, null, false);
                    TodoItem made = notion.Items[notion.Items.Count - 1];
                    waiting[id] = delegate { return made.Pending ? (bool?)null : made.Id != null; };
                    break;
                case "tick":
                case "edit":
                    TodoItem it = local.Items.Find(t => t.Id == a[3]) ?? notion.Items.Find(t => t.Id == a[3]);
                    if (it == null || a.Length != 5 || giveUp) { Finish(id); break; }       // deleted here in the meantime
                    if (it.Pending) break;
                    bool want = a[4] == "1";
                    string words = PhoneLink.Clean(a[4], Longest);
                    if (kind == "tick" ? it.Checked == want : words.Length == 0 || it.Text == words && it.Local) { Finish(id); break; }
                    if (it.Local)
                    {
                        if (kind == "tick") it.Checked = want; else it.Text = words;
                        local.Save();
                        changed();
                        Finish(id);
                    }
                    else if (kind == "tick") { notion.Toggle(it); waiting[id] = delegate { return it.Pending ? (bool?)null : it.Checked == want; }; }
                    else { notion.UpdateText(it, words); waiting[id] = delegate { return it.Pending ? (bool?)null : notion.Error == null; }; }
                    break;
                default: Finish(id); break;
            }
        }

        void Read(string id, string uids, bool giveUp)
        {
            string user = cfg().GmailUser, pw = cfg().GmailPassword;
            if (giveUp || !Uids(uids) || user.Length == 0 || pw.Length == 0) { Finish(id); return; }
            bool? result = null;
            waiting[id] = delegate { return result; };
            ThreadPool.QueueUserWorkItem(delegate
            {
                bool ok = false;
                try { Gmail.MarkRead(user, pw, uids); ok = true; } catch { }
                ui(delegate { result = ok; });
            });
        }

        void Finish(string id)
        {
            tries.Remove(id);
            acks.Add(id);
            done.Add(id);
            if (done.Count > 300) done.RemoveRange(0, done.Count - 300);
            try { Directory.CreateDirectory(Path.GetDirectoryName(DonePath)); File.WriteAllLines(DonePath, done.ToArray()); } catch (IOException) { }
        }

        public void Report(StringBuilder sb)
        {
            foreach (string id in new List<string>(waiting.Keys))
            {
                bool? r = waiting[id]();
                if (r == null) continue;
                waiting.Remove(id);
                if (r.Value) Finish(id);
            }
            foreach (string id in acks) sb.Append("did\t").Append(id).Append('\n');
            acks.Clear();
        }
    }

    // Reads what Claude Code is doing from its own session logs. Only the project folder's name and a state leave this class.
    sealed class AgentWatch
    {
        static readonly string Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), @".claude\projects");
        sealed class Seen { public DateTime At; public string Name, State, Id; }
        readonly Dictionary<string, Seen> cache = new Dictionary<string, Seen>();

        public string Read()
        {
            var found = new List<Seen>();
            try
            {
                foreach (string dir in Directory.GetDirectories(Root))
                    foreach (var f in new DirectoryInfo(dir).GetFiles("*.jsonl"))
                    {
                        if ((DateTime.UtcNow - f.LastWriteTimeUtc).TotalHours > 12) continue;
                        Seen s;
                        if (!cache.TryGetValue(f.FullName, out s) || s.At != f.LastWriteTimeUtc)
                        {
                            s = Look(Tail(f.FullName));
                            s.At = f.LastWriteTimeUtc;
                            s.Id = f.Name.Substring(0, Math.Min(8, f.Name.Length));      // two sessions can share a folder
                            cache[f.FullName] = s;
                        }
                        if (s.Name != null) found.Add(s);
                    }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            Codex(found);
            found.Sort(delegate (Seen a, Seen b) { return b.At.CompareTo(a.At); });
            var sb = new StringBuilder();
            for (int i = 0; i < found.Count && i < 6; i++)
            {
                double min = (DateTime.UtcNow - found[i].At).TotalMinutes;
                // An unfinished turn that stopped writing may be a long command or an approval prompt: say "quiet", not a guess.
                string st = found[i].State == "work" && min > 2 ? "quiet" : found[i].State;
                sb.Append("agent\t").Append(st).Append('\t').Append((int)min).Append('\t').Append(found[i].Name).Append('\t').Append(found[i].Id).Append('\n');
            }
            return sb.ToString();
        }

        // OpenAI's Codex keeps its sessions in a folder per day.
        void Codex(List<Seen> found)
        {
            try
            {
                for (int back = 0; back < 2; back++)
                {
                    var day = new DirectoryInfo(Path.Combine(CodexRoot, DateTime.Now.AddDays(-back).ToString(@"yyyy\\MM\\dd", CultureInfo.InvariantCulture)));
                    if (!day.Exists) continue;
                    foreach (var f in day.GetFiles("*.jsonl"))
                    {
                        if ((DateTime.UtcNow - f.LastWriteTimeUtc).TotalHours > 12) continue;
                        Seen s;
                        if (!cache.TryGetValue(f.FullName, out s) || s.At != f.LastWriteTimeUtc)
                        {
                            s = LookCodex(Tail(f.FullName));
                            s.At = f.LastWriteTimeUtc;
                            s.Id = "x" + f.Name.GetHashCode().ToString("x8");
                            cache[f.FullName] = s;
                        }
                        found.Add(s);
                    }
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        static readonly string CodexRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), @".codex\sessions");

        public static string CodexState(string tail) { var s = LookCodex(tail); return s.State + " " + s.Name; }
        static Seen LookCodex(string tail)
        {
            var s = new Seen { Name = "Codex" };
            string[] lines = tail.Split('\n');
            for (int i = lines.Length - 1; i >= 0; i--)
            {
                if (s.State == null)
                {
                    if (lines[i].Contains("\"type\":\"task_complete\"") || lines[i].Contains("\"type\":\"turn_aborted\"")) s.State = "done";
                    else if (lines[i].Contains("\"type\":\"task_started\"")) s.State = "work";
                }
                if (!lines[i].Contains("\"turn_context\"")) continue;
                Dictionary<string, object> d;
                try { d = Json.Parse(lines[i]) as Dictionary<string, object>; } catch { continue; }
                string cwd = Json.Get(Json.Get(d, "payload") as Dictionary<string, object>, "cwd") as string;
                if (string.IsNullOrEmpty(cwd)) continue;
                s.Name = PhoneLink.Clean("Codex " + Path.GetFileName(cwd.TrimEnd('\\', '/')), 40);
                break;
            }
            if (s.State == null) s.State = "work";
            return s;
        }

        public static string Tail(string path)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                const int Max = 512 * 1024;     // shortcut: a single log line over 512 KB hides that session until its next line
                if (fs.Length > Max) fs.Seek(-Max, SeekOrigin.End);
                using (var r = new StreamReader(fs, Encoding.UTF8)) return r.ReadToEnd();
            }
        }

        public static string StateOf(string tail) { return Look(tail).State; }
        public static string NameOf(string tail) { return Look(tail).Name; }

        static Seen Look(string tail)
        {
            var s = new Seen();
            string[] lines = tail.Split('\n');
            for (int i = lines.Length - 1; i >= 0; i--)
            {
                Dictionary<string, object> d;
                if (lines[i].IndexOf("\"cwd\"", StringComparison.Ordinal) < 0) continue;
                try { d = Json.Parse(lines[i]) as Dictionary<string, object>; } catch { continue; }
                if (d == null) continue;
                string type = d.ContainsKey("type") ? d["type"] as string : null;
                if (type != "assistant" && type != "user") continue;
                object side;
                if (d.TryGetValue("isSidechain", out side) && side is bool && (bool)side) continue;
                string cwd = d.ContainsKey("cwd") ? d["cwd"] as string : null;
                if (string.IsNullOrEmpty(cwd)) continue;
                string name = Path.GetFileName(cwd.TrimEnd('\\', '/'));
                var clean = new StringBuilder();
                foreach (char c in name) if (!char.IsControl(c) && clean.Length < 40) clean.Append(c);
                s.Name = clean.ToString();
                s.State = "work";
                if (type == "assistant")
                {
                    var m = d.ContainsKey("message") ? d["message"] as Dictionary<string, object> : null;
                    if (m != null && m.ContainsKey("stop_reason") && (m["stop_reason"] as string) == "end_turn") s.State = "done";
                    else if (lines[i].Contains("\"name\":\"AskUserQuestion\"") || lines[i].Contains("\"name\":\"ExitPlanMode\"")) s.State = "wait";
                }
                return s;
            }
            return s;
        }
    }
}
