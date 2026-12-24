using System;
using System.Collections.Generic;
using System.IO;
using System.Media;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
#if !NOVOICE
using System.Speech.Synthesis;
#endif

namespace DeskPip
{
    // Pip's voice.
    //  - "pip" / "robot" / "normal": a Windows voice run through a small effect, fully offline, instant.
    //  - "gemini": one of Google's 30 natural voices (free tier, online), cached on disk per sentence.
    sealed class Speaker
    {
        readonly Func<Settings> cfg;
        SoundPlayer player;
        int generation;
        readonly object gate = new object();
        static readonly string CacheDir = Path.Combine(Settings.Dir, "voice-cache");

        public static readonly string[] Styles = { "normal", "gemini", "pip", "robot" };
        public static readonly string[] StyleNames = {
            "Standard Windows voice (offline, instant)", "Gemini natural voice (online, free tier)", "Pip cartoon (offline)", "Robot (offline)" };
        public static readonly string[] GeminiVoices = {
            "Puck", "Fenrir", "Leda", "Zephyr", "Kore", "Charon", "Orus", "Aoede", "Callirrhoe", "Autonoe", "Enceladus", "Iapetus",
            "Umbriel", "Algieba", "Despina", "Erinome", "Algenib", "Rasalgethi", "Laomedeia", "Achernar", "Alnilam", "Schedar",
            "Gacrux", "Pulcherrima", "Achird", "Zubenelgenubi", "Vindemiatrix", "Sadachbia", "Sadaltager", "Sulafat" };

        static readonly bool SpeechEnabled = false;

        public Speaker(Func<Settings> cfg) { this.cfg = cfg; }

        public static List<string> WindowsVoices()
        {
            var list = new List<string>();
#if !NOVOICE
            try
            {
                using (var s = new SpeechSynthesizer())
                    foreach (InstalledVoice v in s.GetInstalledVoices())
                        if (v.Enabled) list.Add(v.VoiceInfo.Name);
            }
            catch { }
#endif
            return list;
        }

        public void Say(string text) { Say(text, null); }

        // onError gets a short message if an online voice failed (Pip then falls back to the offline voice).
        public void Say(string text, Action<string> onError)
        {
            // Spoken output is permanently off: Pip never talks, whatever the saved settings say.
            if (!SpeechEnabled || string.IsNullOrWhiteSpace(text)) return;
            Settings c = cfg();
            int my;
            lock (gate) { my = ++generation; }
            Stop(false);
            string style = c.VoiceStyle, wv = c.WindowsVoice, gk = c.GeminiKey, gv = c.GeminiVoice, gm = c.GeminiTtsModel;
            ThreadPool.QueueUserWorkItem(delegate
            {
                byte[] wav = null;
                if (style == "gemini" && gk.Length > 0)
                {
                    try { wav = Gemini(text, gk, gv, gm); }
                    catch (Exception ex) { if (onError != null) onError(ex.Message); }
                }
                if (wav == null) wav = Windows(text, wv, style == "gemini" ? "normal" : style);
                if (wav == null) return;
                lock (gate)
                {
                    if (my != generation) return;
                    try
                    {
                        player = new SoundPlayer(new MemoryStream(wav));
                        player.Play();
                    }
                    catch { }
                }
            });
        }

        public void Stop() { Stop(true); }

        void Stop(bool bump)
        {
            lock (gate)
            {
                if (bump) generation++;
                try { if (player != null) player.Stop(); } catch { }
                player = null;
            }
        }

        // ------------------------------------------------------------------ offline voice + effects
        static byte[] Windows(string text, string voice, string style)
        {
#if NOVOICE
            return null;
#else
            byte[] raw;
            try
            {
                using (var s = new SpeechSynthesizer())
                using (var ms = new MemoryStream())
                {
                    bool picked = false;
                    if (!string.IsNullOrEmpty(voice)) try { s.SelectVoice(voice); picked = true; } catch { }
                    if (!picked)
                    {
                        // prefer an Indian-English voice (Heera), then UK/US English, female first
                        string best = null; int bestScore = -1;
                        foreach (InstalledVoice v in s.GetInstalledVoices())
                        {
                            if (!v.Enabled) continue;
                            string c = v.VoiceInfo.Culture.Name;
                            if (!c.StartsWith("en")) continue;
                            int sc = (c == "en-IN" ? 30 : c == "en-GB" ? 20 : c == "en-US" ? 15 : 10) + (v.VoiceInfo.Gender == VoiceGender.Female ? 5 : 0);
                            if (sc > bestScore) { bestScore = sc; best = v.VoiceInfo.Name; }
                        }
                        if (best != null) try { s.SelectVoice(best); } catch { }
                    }
                    s.Rate = 0;
                    s.SetOutputToWaveStream(ms);
                    s.Speak(text);
                    s.SetOutputToNull();
                    raw = ms.ToArray();
                }
            }
            catch { return null; }
            return Effect(raw, style);
#endif
        }

        // "pip": speed the voice up ~32% (which also raises the pitch) -> cartoon-robot buddy.
        // "robot": a little faster plus 55 Hz ring modulation for a metallic sound.
        // Resampled in place so the file keeps a standard sample rate.
        public static byte[] Effect(byte[] wav, string style)
        {
            int fmt, dataPos, dataLen;
            if (style == "normal" || !Find(wav, out fmt, out dataPos, out dataLen)) return wav;
            int channels = BitConverter.ToInt16(wav, fmt + 2);
            int rate = BitConverter.ToInt32(wav, fmt + 4);
            int bits = BitConverter.ToInt16(wav, fmt + 14);
            if (bits != 16 || channels != 1) return wav;
            double speed = style == "robot" ? 1.12 : 1.32;
            int n = dataLen / 2;
            int m = (int)(n / speed);
            var outPcm = new byte[m * 2];
            for (int i = 0; i < m; i++)
            {
                double src = i * speed;
                int j = (int)src;
                double f = src - j;
                double a0 = BitConverter.ToInt16(wav, dataPos + Math.Min(j, n - 1) * 2);
                double a1 = BitConverter.ToInt16(wav, dataPos + Math.Min(j + 1, n - 1) * 2);
                double v = a0 + (a1 - a0) * f;
                if (style == "robot") v *= 1.25 * (0.55 + 0.45 * Math.Sin(2 * Math.PI * 55 * i / rate));
                short sv = (short)Math.Max(short.MinValue, Math.Min(short.MaxValue, v));
                outPcm[i * 2] = (byte)(sv & 0xFF);
                outPcm[i * 2 + 1] = (byte)((sv >> 8) & 0xFF);
            }
            return WrapPcm(outPcm, rate);
        }

        static bool Find(byte[] w, out int fmt, out int dataPos, out int dataLen)
        {
            fmt = dataPos = dataLen = -1;
            if (w == null || w.Length < 44 || Encoding.ASCII.GetString(w, 0, 4) != "RIFF") return false;
            int p = 12;
            while (p + 8 <= w.Length)
            {
                string id = Encoding.ASCII.GetString(w, p, 4);
                int len = BitConverter.ToInt32(w, p + 4);
                if (id == "fmt ") fmt = p + 8;
                if (id == "data") { dataPos = p + 8; dataLen = Math.Min(len, w.Length - dataPos); break; }
                p += 8 + len + (len & 1);
            }
            return fmt > 0 && dataPos > 0;
        }

        // ------------------------------------------------------------------ Gemini voices (online)
        static byte[] Gemini(string text, string key, string voice, string model)
        {
            if (text.Length > 600) text = text.Substring(0, 600);
            string id = Hash(model + "|" + voice + "|" + text);
            string file = Path.Combine(CacheDir, id + ".wav");
            try { if (File.Exists(file)) return File.ReadAllBytes(file); } catch { }

            string body = "{\"model\":" + Ai.Q(model) +
                ",\"input\":[{\"type\":\"user_input\",\"content\":[{\"type\":\"text\",\"text\":" + Ai.Q(text) +
                ",\"annotations\":[{\"type\":\"speech_metadata\",\"style\":\"friendly, clear and natural, like a helpful assistant\"}]}]}]" +
                ",\"response_format\":{\"type\":\"audio\"},\"generation_config\":{\"speech_config\":[{\"voice\":" + Ai.Q(voice) + "}]}}";
            var req = (HttpWebRequest)WebRequest.Create("https://generativelanguage.googleapis.com/v1beta/interactions");
            req.Method = "POST";
            req.ContentType = "application/json";
            req.Headers["x-goog-api-key"] = key;
            req.Timeout = 20000;
            req.ReadWriteTimeout = 20000;
            string resp;
            try
            {
                byte[] b = Encoding.UTF8.GetBytes(body);
                req.ContentLength = b.Length;
                using (Stream s = req.GetRequestStream()) s.Write(b, 0, b.Length);
                using (var r = (HttpWebResponse)req.GetResponse())
                using (var rd = new StreamReader(r.GetResponseStream(), Encoding.UTF8)) resp = rd.ReadToEnd();
            }
            catch (WebException ex)
            {
                var hr = ex.Response as HttpWebResponse;
                if (hr == null) throw new Exception("Gemini voice: no connection.");
                int code = (int)hr.StatusCode;
                if (code == 429) throw new Exception("Gemini voice: free quota used up for today, using the offline voice.");
                if (code == 400 || code == 401 || code == 403) throw new Exception("Gemini voice: key or model rejected (check AI & voice setup).");
                throw new Exception("Gemini voice error " + code + ".");
            }
            string b64 = LongestString(Json.Parse(resp));
            if (b64 == null || b64.Length < 1000) throw new Exception("Gemini voice: no audio came back.");
            byte[] audio = Convert.FromBase64String(b64);
            if (audio.Length < 4 || Encoding.ASCII.GetString(audio, 0, 4) != "RIFF") audio = WrapPcm(audio, 24000);
            try { Directory.CreateDirectory(CacheDir); File.WriteAllBytes(file, audio); Trim(); } catch { }
            return audio;
        }

        // The audio is the one big base64 string in the response; find it without depending on the exact shape.
        static string LongestString(object node)
        {
            string best = null;
            var d = node as Dictionary<string, object>;
            if (d != null) foreach (var kv in d) { string s = kv.Value as string ?? LongestString(kv.Value); if (s != null && (best == null || s.Length > best.Length)) best = s; }
            var l = node as List<object>;
            if (l != null) foreach (var x in l) { string s = x as string ?? LongestString(x); if (s != null && (best == null || s.Length > best.Length)) best = s; }
            return best;
        }

        static byte[] WrapPcm(byte[] pcm, int rate)
        {
            var ms = new MemoryStream();
            var w = new BinaryWriter(ms);
            w.Write(Encoding.ASCII.GetBytes("RIFF")); w.Write(36 + pcm.Length); w.Write(Encoding.ASCII.GetBytes("WAVE"));
            w.Write(Encoding.ASCII.GetBytes("fmt ")); w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16);
            w.Write(Encoding.ASCII.GetBytes("data")); w.Write(pcm.Length); w.Write(pcm);
            w.Flush();
            return ms.ToArray();
        }

        static string Hash(string s)
        {
            using (var sha = SHA1.Create())
            {
                byte[] h = sha.ComputeHash(Encoding.UTF8.GetBytes(s));
                var sb = new StringBuilder();
                for (int i = 0; i < 10; i++) sb.Append(h[i].ToString("x2"));
                return sb.ToString();
            }
        }

        // keep the cache small (newest 300 clips)
        static void Trim()
        {
            var files = new DirectoryInfo(CacheDir).GetFiles("*.wav");
            if (files.Length <= 300) return;
            Array.Sort(files, (a, b) => a.LastWriteTime.CompareTo(b.LastWriteTime));
            for (int i = 0; i < files.Length - 300; i++) try { files[i].Delete(); } catch { }
        }
    }
}
