using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Timer = System.Threading.Timer;

namespace DeskPip
{
    // The phone's microphone for Wispr Flow. Sound from the phone is played into VB-CABLE, whose other end is a
    // microphone. Wispr listens to Windows' "communications" microphone, so that points at the cable only while the
    // phone talks and is put back right after (also after a crash, from the note in phone-mic.txt).
    sealed class PhoneMic : IDisposable
    {
        const string CableMic = "CABLE Output", CableSpeaker = "CABLE Input";
        const int Rate = 16000, FrameBytes = Rate * 2 / 10, MaxBytes = Rate * 2 * 120;
        static readonly string NotePath = Path.Combine(Settings.Dir, "phone-mic.txt");

        readonly Action<Action> ui;
        readonly Func<Assistant> pip;
        readonly object gate = new object();
        readonly Timer timer;
        readonly WavePlayer player = new WavePlayer();
        readonly Vad vad = new Vad();
        readonly MemoryStream frame = new MemoryStream();
        List<byte[]> waiting;               // sound that came before Wispr was listening
        bool type, playing, ending, cancel, spoke;
        int total;
        DateTime started, heard;
        DateTime restUntil = DateTime.MinValue, checkedAt = DateTime.MinValue;
        bool ready;
        public volatile bool On;
        public volatile string Said = "";       // what became of the last recording, for the phone: a number, then 1 sent, 0 failed, 2 nothing heard
        int said;
        public void Tell(int how) { Said = "said\t" + ++said + "\t" + how + "\n"; }

        public PhoneMic(Action<Action> ui, Func<Assistant> pip)
        {
            this.ui = ui; this.pip = pip;
            timer = new Timer(delegate { Tick(); }, null, System.Threading.Timeout.Infinite, System.Threading.Timeout.Infinite);
        }

        // Looks at most every 5 s. Not for the UI thread.
        public bool Ready(Settings c)
        {
            if ((c.VoiceProvider ?? "wisprf") != "wisprf" || DateTime.Now < restUntil) return false;
            if ((DateTime.Now - checkedAt).TotalSeconds < 5) return ready;
            checkedAt = DateTime.Now;
            Process[] all = Process.GetProcessesByName("Wispr Flow");
            foreach (var p in all) p.Dispose();
            return ready = all.Length > 0 && AudioDevices.Find(AudioDevices.Capture, CableMic) != null;
        }

        // UI thread. toCursor: type where the cursor is; otherwise the words are for Pip.
        public void Start(bool toCursor)
        {
            if (On || pip() == null) return;
            string cable = AudioDevices.Find(AudioDevices.Capture, CableMic), before = AudioDevices.Default(AudioDevices.Capture, AudioDevices.Communications);
            if (cable == null || before == null || !player.Open(CableSpeaker)) return;
            if (!pip().PhoneTalk(toCursor)) { player.Close(); Rest(); return; }
            if (before != cable) File.WriteAllText(NotePath, before);
            if (!AudioDevices.SetDefault(cable, AudioDevices.Communications)) { player.Close(); pip().PhoneTalkEnd(toCursor, true, null); PutBack(); Rest(); return; }
            lock (gate)
            {
                type = toCursor; waiting = new List<byte[]>(); playing = ending = cancel = spoke = false; total = 0;
                vad.Reset(); frame.SetLength(0);
                started = heard = DateTime.Now;
                On = true;
            }
            timer.Change(100, 50);
            After(250, delegate { if (On) pip().PhoneTalkListen(); });
        }

        static void After(int ms, Action a)
        {
            var t = new System.Windows.Forms.Timer { Interval = ms };
            t.Tick += delegate { t.Stop(); t.Dispose(); a(); };
            t.Start();
        }

        void Rest() { restUntil = DateTime.Now.AddMinutes(5); }     // the phone uses its own speech service meanwhile

        public void Push(string base64)
        {
            byte[] b;
            try { b = Convert.FromBase64String(base64); } catch (FormatException) { return; }
            lock (gate)
            {
                if (!On || ending || b.Length == 0 || b.Length % 2 != 0) return;
                heard = DateTime.Now;
                total += b.Length;
                if (playing) player.Play(b); else waiting.Add(b);
                frame.Write(b, 0, b.Length);
                if (frame.Length >= FrameBytes)
                {
                    Vad.Result v = vad.Push(frame.ToArray());
                    frame.SetLength(0);
                    if (v.SpeechStarted) spoke = true;
                    if (total >= MaxBytes) ending = true;       // otherwise it ends when the user says so: a pause to think isn't the end
                }
            }
        }

        public void Stop(bool throwAway) { lock (gate) { if (On && !ending) { ending = true; cancel = throwAway || !spoke; } } }

        void Tick()
        {
            bool drop, toCursor;
            lock (gate)
            {
                if (!On) return;
                player.Sweep();
                if (!playing && (DateTime.Now - started).TotalMilliseconds > 750)
                {
                    playing = true;
                    foreach (var b in waiting) player.Play(b);
                    waiting.Clear();
                }
                if (!ending && (DateTime.Now - heard).TotalSeconds > 2) { ending = true; cancel = !spoke; }     // the phone went away
                if (!ending || !cancel && (!playing || player.Busy)) return;
                On = false; drop = cancel; toCursor = type;
                timer.Change(System.Threading.Timeout.Infinite, System.Threading.Timeout.Infinite);
            }
            ui(delegate
            {
                After(drop ? 1 : 300, delegate
                {
                    if (drop) Tell(2); else if (toCursor) Tell(1);
                    pip().PhoneTalkEnd(toCursor, drop, delegate (bool ok) { Tell(ok ? 1 : 0); if (!ok) Rest(); });
                    After(700, delegate { if (On) return; player.Close(); PutBack(); });
                });
            });
        }

        // Gives the communications microphone back, unless the user picked another one in the meantime.
        public static void PutBack()
        {
            try
            {
                if (!File.Exists(NotePath)) return;
                string before = File.ReadAllText(NotePath).Trim(), cable = AudioDevices.Find(AudioDevices.Capture, CableMic);
                if (cable == null || AudioDevices.Default(AudioDevices.Capture, AudioDevices.Communications) == cable) AudioDevices.SetDefault(before, AudioDevices.Communications);
                File.Delete(NotePath);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        public void Dispose() { On = false; timer.Dispose(); player.Close(); PutBack(); }
    }

    // Plays 16 kHz mono sound on one named device.
    sealed class WavePlayer
    {
        [StructLayout(LayoutKind.Sequential, Pack = 2)]
        struct Format { public short Tag, Channels; public int Rate, BytesPerSec; public short Align, Bits, Size; }
        [StructLayout(LayoutKind.Sequential)]
        struct Header { public IntPtr Data; public int Length, Recorded; public IntPtr User; public int Flags, Loops; public IntPtr Next, Reserved; }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct Caps { public short Mid, Pid; public int Version; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name; public int Formats; public short Channels, Reserved; public int Support; }
        [DllImport("winmm.dll")] static extern int waveOutGetNumDevs();
        [DllImport("winmm.dll", CharSet = CharSet.Unicode, EntryPoint = "waveOutGetDevCapsW")] static extern int waveOutGetDevCaps(IntPtr id, out Caps c, int size);
        [DllImport("winmm.dll")] static extern int waveOutOpen(out IntPtr h, int device, ref Format f, IntPtr cb, IntPtr inst, int flags);
        [DllImport("winmm.dll")] static extern int waveOutPrepareHeader(IntPtr h, IntPtr hdr, int size);
        [DllImport("winmm.dll")] static extern int waveOutUnprepareHeader(IntPtr h, IntPtr hdr, int size);
        [DllImport("winmm.dll")] static extern int waveOutWrite(IntPtr h, IntPtr hdr, int size);
        [DllImport("winmm.dll")] static extern int waveOutReset(IntPtr h);
        [DllImport("winmm.dll")] static extern int waveOutClose(IntPtr h);
        static readonly int Size = Marshal.SizeOf(typeof(Header));

        readonly object gate = new object();
        readonly Queue<IntPtr> sent = new Queue<IntPtr>();
        IntPtr dev;

        public bool Open(string name)
        {
            lock (gate)
            {
                if (dev != IntPtr.Zero) return true;
                for (int i = 0; i < waveOutGetNumDevs(); i++)
                {
                    Caps c;
                    if (waveOutGetDevCaps((IntPtr)i, out c, Marshal.SizeOf(typeof(Caps))) != 0 || !c.Name.StartsWith(name, StringComparison.OrdinalIgnoreCase)) continue;
                    var f = new Format { Tag = 1, Channels = 1, Rate = 16000, BytesPerSec = 32000, Align = 2, Bits = 16 };
                    if (waveOutOpen(out dev, i, ref f, IntPtr.Zero, IntPtr.Zero, 0) == 0) return true;
                    dev = IntPtr.Zero;
                }
                return false;
            }
        }

        public void Play(byte[] pcm)
        {
            lock (gate)
            {
                if (dev == IntPtr.Zero) return;
                IntPtr h = Marshal.AllocHGlobal(Size + pcm.Length), data = h + Size;       // header and sound in one block
                Marshal.Copy(pcm, 0, data, pcm.Length);
                Marshal.StructureToPtr(new Header { Data = data, Length = pcm.Length }, h, false);
                if (waveOutPrepareHeader(dev, h, Size) != 0) { Marshal.FreeHGlobal(h); return; }
                if (waveOutWrite(dev, h, Size) != 0) { waveOutUnprepareHeader(dev, h, Size); Marshal.FreeHGlobal(h); return; }
                sent.Enqueue(h);
            }
        }

        public int Waiting { get { lock (gate) { return sent.Count; } } }
        public bool Busy { get { lock (gate) { return sent.Count > 0; } } }

        public void Sweep()
        {
            lock (gate)
                while (sent.Count > 0 && (((Header)Marshal.PtrToStructure(sent.Peek(), typeof(Header))).Flags & 1) != 0)
                {
                    IntPtr h = sent.Dequeue();
                    waveOutUnprepareHeader(dev, h, Size);
                    Marshal.FreeHGlobal(h);
                }
        }

        public void Close()
        {
            lock (gate)
            {
                if (dev == IntPtr.Zero) return;
                waveOutReset(dev);          // marks everything as played
                Sweep();
                waveOutClose(dev);
                dev = IntPtr.Zero;
            }
        }
    }
}
