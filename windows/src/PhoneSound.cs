using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;

namespace DeskPip
{
    // Plays one of the laptop's apps on the phone, and lends the phone's microphone to the laptop.
    // The app keeps running here, turned down to a whisper nobody hears; the recording of it is turned back up.
    // Volumes and microphones that were changed are noted in files first, so a crash can't leave them that way.
    sealed class PhoneSound : IDisposable
    {
        const float Quiet = 0.001f, Boost = 1f / (1.914f * Quiet * Quiet);       // measured: a recording of one app has its volume squared, times 1.914
        static readonly string VolumeNote = Path.Combine(Settings.Dir, "phone-volume.txt"), MicNote = Path.Combine(Settings.Dir, "phone-mics.txt");

        readonly Action<string> send;
        readonly object gate = new object();
        readonly WavePlayer mic = new WavePlayer();
        uint target;
        string name = "";
        ManualResetEvent done;
        DateTime listed = DateTime.MinValue;
        string list = "";
        public volatile bool MicOn;
        volatile int trouble;           // counts up each time Windows refuses

        const uint IsTab = 0x80000000;  // targets with this bit are browser tabs; Windows' process numbers never get there
        readonly TabSound tabs = new TabSound();
        readonly Action<string> tell;
        Func<bool> near = delegate { return false; };
        int clicks; string click = "";  // a tab that needs the user's click first, for the phone

        public PhoneSound(Action<string> send, Action<string> tell) { this.send = send; this.tell = tell; tabs.Told = Tab; tabs.Heard = delegate (byte[] x) { if ((target & IsTab) != 0) send("aud\t" + Convert.ToBase64String(x) + "\n"); }; }

        public void Open(Func<bool> near) { this.near = near; tabs.Open(47616); }

        // The extension did something: it took a tab's sound, needs a click first, or lost it.
        void Tab(string what, int id)
        {
            string say = null;
            lock (gate)
            {
                uint t = (uint)id | IsTab;
                listed = DateTime.MinValue;
                if (what == "took")
                {
                    if (t == target) return;
                    if (!near()) { tabs.Say("give"); say = "Your phone isn't connected, so the sound stays here."; }
                    else { Release(false); target = t; }        // the user clicked Pip's button on that tab
                }
                else if (what == "click")
                {
                    if (t == target) target = 0;
                    click = "that tab"; clicks++;
                    foreach (var x in tabs.Tabs) if (x.Id == id) click = x.Name;
                    say = "Click Pip's button on the " + click + " tab once. After that your phone can take its sound by itself.";
                }
                else if (id == 0 ? (target & IsTab) != 0 : t == target) target = 0;
            }
            if (say != null) tell(say);
        }

        static string PathOf(uint pid) { return Native.ProcessPath(pid) ?? ""; }
        static string NameOf(string path)
        {
            string n = "";
            try { n = FileVersionInfo.GetVersionInfo(path).FileDescription; } catch (IOException) { } catch (ArgumentException) { }
            return PhoneLink.Clean(string.IsNullOrWhiteSpace(n) ? Path.GetFileNameWithoutExtension(path) : n, 22);
        }

        // What the phone shows. Looks at most every 2 s, and only while the phone asks or has the sound.
        public string Report(bool asked)
        {
            lock (gate)
            {
                bool owed = File.Exists(VolumeNote);
                if (!asked && target == 0 && !owed) return MicOn ? "earmic\n" : "";
                if (asked || (target & IsTab) != 0) tabs.Look();
                if ((DateTime.UtcNow - listed).TotalSeconds >= 2)
                {
                    listed = DateTime.UtcNow;
                    var all = AppSound.All();
                    if (target != 0 && (target & IsTab) == 0 && !all.Exists(delegate (AppSound.Session s) { return s.Pid == target; })) Give();      // the app was closed
                    Settle(all);
                    var sb = new System.Text.StringBuilder();
                    var seen = new HashSet<uint>();
                    var mine = tabs.Tabs;
                    foreach (var x in mine) sb.Append("sound\t").Append((uint)x.Id | IsTab).Append('\t').Append(PhoneLink.Clean(x.Name, 22)).Append('\t').Append(((uint)x.Id | IsTab) == target ? 1 : 0).Append('\n');
                    foreach (var s in all)
                        if (mine.Length > 0 && Path.GetFileNameWithoutExtension(PathOf(s.Pid)).Equals(tabs.Browser, StringComparison.OrdinalIgnoreCase) && s.Pid != target) continue;     // its tabs are listed instead
                        else if ((s.Playing || s.Pid == target) && s.Pid != Process.GetCurrentProcess().Id && seen.Add(s.Pid) && seen.Count <= 6)
                            sb.Append("sound\t").Append(s.Pid).Append('\t').Append(NameOf(PathOf(s.Pid))).Append('\t').Append(s.Pid == target ? 1 : 0).Append('\n');
                    list = sb.ToString();
                }
                return list + (MicOn ? "earmic\n" : "") + (trouble > 0 ? "eartrouble\t" + trouble + "\n" : "") + (clicks > 0 ? "earclick\t" + clicks + "\t" + PhoneLink.Clean(click, 22) + "\n" : "");
            }
        }

        // Keeps the borrowed app quiet here, and gives every other app in the note its own volume back.
        void Settle(List<AppSound.Session> all)
        {
            if (!File.Exists(VolumeNote)) return;
            var left = new List<string>();
            string mine = target == 0 || (target & IsTab) != 0 ? null : PathOf(target);
            foreach (string l in File.ReadAllLines(VolumeNote))
            {
                string[] p = l.Split('\t'); float v;
                if (p.Length != 2 || !float.TryParse(p[1], NumberStyles.Float, CultureInfo.InvariantCulture, out v)) continue;
                bool back = false;
                foreach (var s in all)
                    if (PathOf(s.Pid) == p[0])
                    {
                        if (s.Pid == target) { if (s.Volume > Quiet * 1.5f) s.Volume = Quiet; }
                        else { if (s.Volume <= Quiet * 1.5f) s.Volume = v; back = true; }
                    }
                if (!back || p[0] == mine) left.Add(l);
            }
            if (left.Count == 0) File.Delete(VolumeNote); else File.WriteAllLines(VolumeNote, left.ToArray());
        }

        public void Take(uint pid)
        {
            lock (gate)
            {
                if (pid == target) return;
                if ((pid & IsTab) != 0)
                {
                    int id = (int)(pid & ~IsTab);
                    if (!Array.Exists(tabs.Tabs, delegate (TabSound.Tab x) { return x.Id == id; })) return;
                    Release(false);         // the extension swaps tabs itself
                    target = pid; listed = DateTime.MinValue;
                    tabs.Say("take\t" + id);
                    return;
                }
                Give();
                var mine = AppSound.All().FindAll(delegate (AppSound.Session s) { return s.Pid == pid; });
                string path = PathOf(pid);
                if (mine.Count == 0 || path == "" || pid == Process.GetCurrentProcess().Id) return;
                float v = mine[0].Volume;
                if (v <= Quiet * 1.5f) v = 1f;
                string keep = File.Exists(VolumeNote) ? File.ReadAllText(VolumeNote) : "";
                if (!keep.Contains(path + "\t")) File.WriteAllText(VolumeNote, keep + path + "\t" + v.ToString(CultureInfo.InvariantCulture) + "\r\n");
                target = pid; name = NameOf(path); listed = DateTime.MinValue;
                var over = done = new ManualResetEvent(false);
                foreach (var s in mine) s.Volume = Quiet;
                var t = new Thread(delegate ()
                {
                    var part = new List<float>(7680);
                    float gain = Boost;
                    bool ok = AppSound.Record(pid, over, delegate (float[] x)
                    {
                        part.AddRange(x);
                        while (part.Count >= 1920)          // 20 ms
                        {
                            send("aud\t" + Convert.ToBase64String(Pack(part.GetRange(0, 1920).ToArray(), ref gain)) + "\n");
                            part.RemoveRange(0, 1920);
                        }
                    });
                    if (!ok) lock (gate) { if (done == over) { trouble++; Give(); } }
                }) { IsBackground = true, Name = "PhoneSound", Priority = ThreadPriority.AboveNormal };
                t.SetApartmentState(ApartmentState.MTA);
                t.Start();
            }
        }

        // Turned up as far as `gain`, but never into distortion: a peak lowers the gain, which then climbs back in a few seconds.
        public static byte[] Pack(float[] x, ref float gain)
        {
            float peak = 0;
            foreach (float f in x) peak = Math.Max(peak, Math.Abs(f));
            gain = Math.Min(Boost, Math.Max(Boost / 10, gain * 1.01f));      // the floor: one loud moment before the app went quiet must not silence the next minute
            if (peak * gain > 0.98f) gain = 0.98f / peak;
            var b = new byte[x.Length * 2];
            for (int i = 0; i < x.Length; i++)
            {
                short v = (short)Math.Max(-32768f, Math.Min(32767f, x[i] * gain * 32767f));
                b[i * 2] = (byte)v; b[i * 2 + 1] = (byte)(v >> 8);
            }
            return b;
        }

        // The app plays here again.
        public void Give() { Release(true); }

        void Release(bool tab)
        {
            lock (gate)
            {
                if (target == 0) return;
                if ((target & IsTab) != 0) { target = 0; listed = DateTime.MinValue; if (tab) tabs.Say("give"); return; }
                done.Set();
                target = 0; listed = DateTime.MinValue;
                Settle(AppSound.All());
            }
        }

        // ------------------------------------------------------------- the phone's microphone, as the laptop's
        // Calls listen to the default microphone, so that points at VB-CABLE while the phone's is lent.
        public void Lend(bool on)
        {
            lock (gate)
            {
                if (on == MicOn) return;
                if (!on) { MicOn = false; mic.Close(); PutBack(); return; }
                string cable = AudioDevices.Find(AudioDevices.Capture, "CABLE Output");
                if (cable == null || !mic.Open("CABLE Input")) { trouble++; return; }
                var old = new List<string>();
                for (int role = 0; role < 3; role++) { string id = AudioDevices.Default(AudioDevices.Capture, role); if (id != null && id != cable) old.Add(role + "\t" + id); }
                File.WriteAllLines(MicNote, old.ToArray());
                for (int role = 0; role < 3; role++) if (!AudioDevices.SetDefault(cable, role)) { trouble++; mic.Close(); PutBack(); return; }
                MicOn = true;
            }
        }

        public void Hear(string base64)
        {
            byte[] b;
            try { b = Convert.FromBase64String(base64); } catch (FormatException) { return; }
            if (!MicOn || b.Length == 0 || b.Length % 2 != 0) return;
            mic.Sweep();
            if (mic.Waiting < 8) mic.Play(b);       // further behind than that, catching up beats completeness
        }

        static void PutBack()
        {
            try
            {
                if (!File.Exists(MicNote)) return;
                string cable = AudioDevices.Find(AudioDevices.Capture, "CABLE Output");
                foreach (string l in File.ReadAllLines(MicNote))
                {
                    string[] p = l.Split('\t'); int role;
                    if (p.Length == 2 && int.TryParse(p[0], out role) && (cable == null || AudioDevices.Default(AudioDevices.Capture, role) == cable)) AudioDevices.SetDefault(p[1], role);
                }
                File.Delete(MicNote);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        // At start: what a crash may have left behind.
        public void Recover() { PutBack(); lock (gate) Settle(AppSound.All()); }

        public void Dispose() { Give(); Lend(false); tabs.Dispose(); }
    }
}
