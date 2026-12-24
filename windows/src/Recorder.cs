using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using FormsTimer = System.Windows.Forms.Timer;

namespace DeskPip
{
    // Records the microphone directly (16 kHz mono, plain winmm, no libraries) and stops by itself
    // when you pause. The whole clip then goes to Whisper, which is far more accurate than
    // Windows' own recognizer.
    sealed class MicRecorder : IDisposable
    {
        public event Action<float> Level;          // 0..1, ~10 times a second
        public event Action<byte[]> Finished;      // WAV bytes, or null if nothing was said
        public event Action<byte[]> Chunk;         // raw 16 kHz PCM every 100 ms (for live transcription)
        public bool Recording { get; private set; }
        public bool HeardSpeech { get { return speechAt >= 0; } }
        public double SilenceSeconds = 1.0;        // pause that ends a sentence
        public string Problem = "";

        const int Rate = 16000, FrameMs = 100, FrameBytes = Rate * 2 * FrameMs / 1000, Buffers = 6;
        const int MaxSeconds = 20, NoSpeechSeconds = 7;

        [StructLayout(LayoutKind.Sequential, Pack = 2)]
        struct WAVEFORMATEX { public short wFormatTag, nChannels; public int nSamplesPerSec, nAvgBytesPerSec; public short nBlockAlign, wBitsPerSample, cbSize; }
        [StructLayout(LayoutKind.Sequential)]
        struct WAVEHDR { public IntPtr lpData; public uint dwBufferLength, dwBytesRecorded; public IntPtr dwUser; public uint dwFlags, dwLoops; public IntPtr lpNext, reserved; }

        [DllImport("winmm.dll")] static extern int waveInOpen(out IntPtr h, int device, ref WAVEFORMATEX fmt, IntPtr cb, IntPtr inst, int flags);
        [DllImport("winmm.dll")] static extern int waveInPrepareHeader(IntPtr h, IntPtr hdr, int size);
        [DllImport("winmm.dll")] static extern int waveInUnprepareHeader(IntPtr h, IntPtr hdr, int size);
        [DllImport("winmm.dll")] static extern int waveInAddBuffer(IntPtr h, IntPtr hdr, int size);
        [DllImport("winmm.dll")] static extern int waveInStart(IntPtr h);
        [DllImport("winmm.dll")] static extern int waveInStop(IntPtr h);
        [DllImport("winmm.dll")] static extern int waveInReset(IntPtr h);
        [DllImport("winmm.dll")] static extern int waveInClose(IntPtr h);

        static readonly int HdrSize = Marshal.SizeOf(typeof(WAVEHDR));
        static readonly int OffFlags = (int)Marshal.OffsetOf(typeof(WAVEHDR), "dwFlags");
        static readonly int OffRecorded = (int)Marshal.OffsetOf(typeof(WAVEHDR), "dwBytesRecorded");

        IntPtr dev;
        readonly IntPtr[] hdrs = new IntPtr[Buffers], bufs = new IntPtr[Buffers];
        readonly FormsTimer poll = new FormsTimer { Interval = 30 };
        readonly Vad vad = new Vad();
        MemoryStream pcm;
        int frames, speechAt = -1, startFrame;

        public MicRecorder() { poll.Tick += delegate { Poll(); }; }

        public bool Start()
        {
            if (Recording) return true;
            var fmt = new WAVEFORMATEX { wFormatTag = 1, nChannels = 1, nSamplesPerSec = Rate, nAvgBytesPerSec = Rate * 2, nBlockAlign = 2, wBitsPerSample = 16, cbSize = 0 };
            int r;
            try { r = waveInOpen(out dev, -1, ref fmt, IntPtr.Zero, IntPtr.Zero, 0); }
            catch (Exception ex) { Problem = ex.Message; return false; }
            if (r != 0) { Problem = r == 2 ? "No microphone found." : "Couldn't open the microphone (error " + r + "). Check Settings → Privacy → Microphone."; return false; }
            for (int i = 0; i < Buffers; i++)
            {
                bufs[i] = Marshal.AllocHGlobal(FrameBytes);
                hdrs[i] = Marshal.AllocHGlobal(HdrSize);
                var h = new WAVEHDR { lpData = bufs[i], dwBufferLength = FrameBytes };
                Marshal.StructureToPtr(h, hdrs[i], false);
                waveInPrepareHeader(dev, hdrs[i], HdrSize);
                waveInAddBuffer(dev, hdrs[i], HdrSize);
            }
            pcm = new MemoryStream();
            frames = 0; speechAt = -1; startFrame = 0;
            vad.Reset();
            Recording = true;
            waveInStart(dev);
            poll.Start();
            return true;
        }

        void Poll()
        {
            if (!Recording) return;
            for (int k = 0; k < Buffers; k++)
            {
                int flags = Marshal.ReadInt32(hdrs[k], OffFlags);
                if ((flags & 1) == 0) continue;                       // WHDR_DONE
                int n = Marshal.ReadInt32(hdrs[k], OffRecorded);
                if (n > 0)
                {
                    var chunk = new byte[n];
                    Marshal.Copy(bufs[k], chunk, 0, n);
                    Frame(chunk);
                    if (!Recording) return;
                }
                Marshal.WriteInt32(hdrs[k], OffFlags, flags & ~1);
                waveInAddBuffer(dev, hdrs[k], HdrSize);
            }
        }

        void Frame(byte[] chunk)
        {
            pcm.Write(chunk, 0, chunk.Length);
            frames++;
            var c = Chunk; if (c != null) c(chunk);
            Vad.Result v = vad.Push(chunk);
            var h = Level; if (h != null) h(v.Level);
            if (v.SpeechStarted && speechAt < 0) { speechAt = frames; startFrame = Math.Max(0, frames - 4); }
            double secs = frames * FrameMs / 1000.0;
            if (speechAt >= 0 && v.SilentFrames * FrameMs / 1000.0 >= SilenceSeconds) Stop(true);
            else if (speechAt < 0 && secs >= NoSpeechSeconds) Stop(true);
            else if (secs >= MaxSeconds) Stop(true);
        }

        // deliver = true: hand the clip to Whisper. false: throw it away (Esc).
        public void Stop(bool deliver)
        {
            if (!Recording) return;
            Recording = false;
            poll.Stop();
            try
            {
                waveInStop(dev);
                waveInReset(dev);
                for (int i = 0; i < Buffers; i++)
                {
                    waveInUnprepareHeader(dev, hdrs[i], HdrSize);
                    Marshal.FreeHGlobal(hdrs[i]);
                    Marshal.FreeHGlobal(bufs[i]);
                }
                waveInClose(dev);
            }
            catch { }
            byte[] wav = null;
            if (deliver && speechAt >= 0)
            {
                byte[] all = pcm.ToArray();
                int from = Math.Min(all.Length, startFrame * FrameBytes);   // drop leading silence (keeps 0.4 s)
                var clip = new byte[all.Length - from];
                Array.Copy(all, from, clip, 0, clip.Length);
                wav = Wav(clip, Rate);
            }
            pcm = null;
            var f = Finished; if (f != null) f(wav);
        }

        public static byte[] Wav(byte[] pcm, int rate)
        {
            var ms = new MemoryStream();
            var w = new BinaryWriter(ms);
            w.Write(Encoding.ASCII.GetBytes("RIFF")); w.Write(36 + pcm.Length); w.Write(Encoding.ASCII.GetBytes("WAVE"));
            w.Write(Encoding.ASCII.GetBytes("fmt ")); w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16);
            w.Write(Encoding.ASCII.GetBytes("data")); w.Write(pcm.Length); w.Write(pcm);
            w.Flush();
            return ms.ToArray();
        }

        public void Dispose() { Stop(false); poll.Dispose(); }
    }

    // Tiny energy-based voice detector that adapts to your room's background noise.
    sealed class Vad
    {
        public struct Result { public float Level; public bool SpeechStarted; public int SilentFrames; }
        double floor = -1;
        int frame, loud, silent;
        bool speaking;

        public void Reset() { floor = -1; frame = 0; loud = 0; silent = 0; speaking = false; }

        public Result Push(byte[] chunk)
        {
            int n = chunk.Length / 2;
            double sum = 0;
            for (int i = 0; i < n; i++) { short s = (short)(chunk[2 * i] | (chunk[2 * i + 1] << 8)); sum += (double)s * s; }
            double rms = n > 0 ? Math.Sqrt(sum / n) : 0;
            frame++;
            if (floor < 0) floor = rms;
            else if (!speaking || rms < floor * 1.5) floor = floor * 0.92 + Math.Min(rms, floor * 1.5) * 0.08;    // track background noise
            double threshold = Math.Max(floor * 2.6, 260);
            bool isLoud = rms > threshold && frame > 2;
            if (isLoud) { loud++; silent = 0; } else { loud = 0; if (speaking) silent++; }
            if (!speaking && loud >= 2) speaking = true;
            return new Result
            {
                Level = (float)Math.Min(1.0, Math.Log10(1 + rms) / 4.0),
                SpeechStarted = speaking,
                SilentFrames = speaking ? silent : 0,
            };
        }
    }
}
