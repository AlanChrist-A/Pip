using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
#if !NOVOICE
using System.Speech.Recognition;
using System.Speech.Synthesis;
#endif
using System.Windows.Forms;

namespace DeskPip
{
#if !NOVOICE
    // Windows' own offline speech recognizer (no download, almost no RAM).
    // A small grammar of "open/switch/close + your app names" lets it lock onto commands while you're
    // still talking; a dictation grammar catches everything else. The recorded audio of free-form
    // sentences can then be re-transcribed by Groq Whisper for accuracy.
    sealed class VoiceInput : IDisposable
    {
        public event Action<string, bool, float> Partial;            // text, matched command grammar, confidence
        public event Action<string, bool, float, byte[]> Final;      // text, command grammar, confidence, wav audio (may be null)
        public event Action Ended;
        public event Action WakeHeard;

        public bool Available { get { return cmd != null; } }
        public string Problem = "";
        public bool Listening { get; private set; }

        SpeechRecognitionEngine cmd, wake;
        bool wakeWanted, wakeRunning, gotFinal;
        readonly Action<Action> ui;
        List<string> vocab = new List<string>();
        bool grammarDirty = true;

        static readonly string[] OpenVerbs = { "open", "launch", "start", "switch to", "go to", "show", "close", "bring up" };
        static readonly string[] Fixed = {
            "pause", "pause the music", "play", "resume", "next song", "next", "skip", "previous song", "volume up", "volume down", "mute",
            "take a screenshot", "lock the screen", "close this", "minimize this", "what time is it", "what's my battery", "cancel",
            "louder", "quieter", "turn it up", "turn it down", "play pause", "next track", "previous track", "stop the music",
            "start focus", "stop focus", "start a focus timer", "stop the focus timer",
            "lock", "lock my laptop", "lock my screen", "screenshot" };

        public VoiceInput(Action<Action> ui)
        {
            this.ui = ui;
            try
            {
                RecognizerInfo pick = null;
                foreach (RecognizerInfo r in SpeechRecognitionEngine.InstalledRecognizers())
                {
                    if (!r.Culture.Name.StartsWith("en", StringComparison.OrdinalIgnoreCase)) continue;
                    if (pick == null || r.Culture.Name == CultureInfo.CurrentCulture.Name || (pick.Culture.Name != CultureInfo.CurrentCulture.Name && r.Culture.Name == "en-US")) pick = r;
                }
                if (pick == null) { Problem = "No English speech recognizer is installed. Settings → Time & language → Speech → add English."; return; }
                cmd = new SpeechRecognitionEngine(pick);
                cmd.SetInputToDefaultAudioDevice();
                cmd.InitialSilenceTimeout = TimeSpan.FromSeconds(6);
                cmd.BabbleTimeout = TimeSpan.FromSeconds(0);
                cmd.EndSilenceTimeout = TimeSpan.FromMilliseconds(650);
                cmd.EndSilenceTimeoutAmbiguous = TimeSpan.FromMilliseconds(900);
                cmd.SpeechHypothesized += OnHypothesis;
                cmd.SpeechRecognized += OnRecognized;
                cmd.SpeechRecognitionRejected += OnRejected;
                cmd.RecognizeCompleted += OnCompleted;

                wake = new SpeechRecognitionEngine(pick);
                wake.SetInputToDefaultAudioDevice();
                var wg = new Grammar(new GrammarBuilder(new Choices("hey pip", "okay pip", "hi pip", "yo pip")));
                wg.Name = "wake";
                wake.LoadGrammar(wg);
                wake.SpeechRecognized += delegate (object s, SpeechRecognizedEventArgs e)
                {
                    if (e.Result.Confidence < 0.72f || Listening) return;
                    ui(delegate { var h = WakeHeard; if (h != null) h(); });
                };
                wake.RecognizeCompleted += delegate { wakeRunning = false; ui(delegate { if (wakeWanted && !Listening) StartWake(); }); };
            }
            catch (Exception ex)
            {
                cmd = null;
                Problem = "Microphone or speech engine unavailable: " + ex.Message;
            }
        }

        public void SetVocabulary(IEnumerable<string> names)
        {
            var list = new List<string>();
            var seen = new HashSet<string>();
            foreach (string n in names)
            {
                string k = Txt.Norm(n);
                if (k.Length < 2 || k.Length > 40 || !seen.Add(k)) continue;
                list.Add(k);
                if (list.Count >= 450) break;
            }
            vocab = list;
            grammarDirty = true;
        }

        void BuildGrammars()
        {
            cmd.UnloadAllGrammars();
            if (vocab.Count > 0)
            {
                var gb = new GrammarBuilder(new Choices(OpenVerbs));
                gb.Append(new Choices(vocab.ToArray()));
                var tail = new GrammarBuilder(new Choices("and", "then", "and then"));
                tail.AppendDictation();
                gb.Append(tail, 0, 1);
                var g = new Grammar(gb);
                g.Name = "cmd";
                g.Priority = 10;
                cmd.LoadGrammar(g);
            }
            var fx = new Grammar(new GrammarBuilder(new Choices(Fixed)));
            fx.Name = "fixed";
            fx.Priority = 5;
            cmd.LoadGrammar(fx);
            var d = new DictationGrammar();
            d.Name = "dict";
            cmd.LoadGrammar(d);
            grammarDirty = false;
        }

        public void Listen()
        {
            if (cmd == null || Listening) return;
            try
            {
                if (wakeRunning) { wake.RecognizeAsyncCancel(); }
                if (grammarDirty) BuildGrammars();
                gotFinal = false;
                Listening = true;
                cmd.RecognizeAsync(RecognizeMode.Single);
            }
            catch (Exception ex)
            {
                Listening = false;
                Problem = ex.Message;
                var h = Ended; if (h != null) h();
            }
        }

        public void Cancel()
        {
            if (cmd != null && Listening) try { cmd.RecognizeAsyncCancel(); } catch { }
        }

        public void SetWake(bool on)
        {
            wakeWanted = on;
            if (wake == null) return;
            if (on && !Listening) StartWake();
            else if (!on && wakeRunning) try { wake.RecognizeAsyncCancel(); } catch { }
        }

        void StartWake()
        {
            if (wakeRunning || wake == null) return;
            try { wake.RecognizeAsync(RecognizeMode.Multiple); wakeRunning = true; } catch { }
        }

        void OnHypothesis(object sender, SpeechHypothesizedEventArgs e)
        {
            string text = e.Result.Text;
            bool isCmd = e.Result.Grammar != null && e.Result.Grammar.Name != "dict";
            float conf = e.Result.Confidence;
            ui(delegate { var h = Partial; if (h != null) h(text, isCmd, conf); });
        }

        void OnRecognized(object sender, SpeechRecognizedEventArgs e)
        {
            gotFinal = true;
            string text = e.Result.Text;
            bool isCmd = e.Result.Grammar != null && e.Result.Grammar.Name != "dict";
            float conf = e.Result.Confidence;
            byte[] wav = Wav(e.Result);
            ui(delegate { var h = Final; if (h != null) h(text, isCmd, conf, wav); });
        }

        void OnRejected(object sender, SpeechRecognitionRejectedEventArgs e)
        {
            gotFinal = true;
            byte[] wav = Wav(e.Result);
            string text = e.Result != null ? e.Result.Text : "";
            ui(delegate { var h = Final; if (h != null) h(text ?? "", false, 0f, wav); });
        }

        void OnCompleted(object sender, RecognizeCompletedEventArgs e)
        {
            ui(delegate
            {
                Listening = false;
                if (!gotFinal) { var f = Final; if (f != null) f("", false, 0f, null); }
                var h = Ended; if (h != null) h();
                if (wakeWanted) StartWake();
            });
        }

        static byte[] Wav(RecognitionResult r)
        {
            try
            {
                if (r == null || r.Audio == null) return null;
                using (var ms = new MemoryStream())
                {
                    r.Audio.WriteToWaveStream(ms);
                    return ms.ToArray();
                }
            }
            catch { return null; }
        }

        public void Dispose()
        {
            try { if (cmd != null) cmd.Dispose(); } catch { }
            try { if (wake != null) wake.Dispose(); } catch { }
        }
    }

#else
    sealed class VoiceInput : IDisposable
    {
        public event Action<string, bool, float> Partial;
        public event Action<string, bool, float, byte[]> Final;
        public event Action Ended;
        public event Action WakeHeard;
        public bool Available { get { return false; } }
        public string Problem = "This copy was built without Windows speech support (System.Speech.dll wasn't found when building). Typing still works.";
        public bool Listening { get { return false; } }
        public VoiceInput(Action<Action> ui) { }
        public void SetVocabulary(IEnumerable<string> names) { }
        public void Listen() { }
        public void Cancel() { }
        public void SetWake(bool on) { }
        public void Dispose() { }
        void Quiet() { Partial(null, false, 0); Final(null, false, 0, null); Ended(); WakeHeard(); }
    }

#endif

    // System-wide hotkeys (RegisterHotKey: no keyboard hook, zero CPU).
    sealed class Hotkeys : NativeWindow, IDisposable
    {
        [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint vk);
        [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr h, int id);
        public event Action<int> Pressed;
        readonly List<int> ids = new List<int>();

        public Hotkeys() { CreateHandle(new CreateParams()); }

        public bool Register(int id, string combo)
        {
            uint mods, vk;
            if (!Parse(combo, out mods, out vk)) return false;
            UnregisterHotKey(Handle, id);
            bool ok = RegisterHotKey(Handle, id, mods | 0x4000 /* MOD_NOREPEAT */, vk);
            if (ok && !ids.Contains(id)) ids.Add(id);
            return ok;
        }

        public void Unregister(int id) { UnregisterHotKey(Handle, id); ids.Remove(id); }

        // For keys with no modifier (Escape while Pip's box is open).
        public bool RegisterRaw(int id, uint mods, uint vk)
        {
            UnregisterHotKey(Handle, id);
            bool ok = RegisterHotKey(Handle, id, mods | 0x4000, vk);
            if (ok && !ids.Contains(id)) ids.Add(id);
            return ok;
        }

        public static bool Parse(string combo, out uint mods, out uint vk)
        {
            mods = 0; vk = 0;
            if (string.IsNullOrEmpty(combo)) return false;
            foreach (string raw in combo.Split('+'))
            {
                string p = raw.Trim().ToLowerInvariant();
                if (p == "ctrl" || p == "control") mods |= 2;
                else if (p == "alt") mods |= 1;
                else if (p == "shift") mods |= 4;
                else if (p == "win") mods |= 8;
                else if (p == "space") vk = 0x20;
                else if (p == "enter") vk = 0x0D;
                else if (p.Length == 1 && char.IsLetterOrDigit(p[0])) vk = (uint)char.ToUpperInvariant(p[0]);
                else if (p.StartsWith("f") && p.Length <= 3) { int n; if (int.TryParse(p.Substring(1), out n) && n >= 1 && n <= 12) vk = (uint)(0x70 + n - 1); }
                else return false;
            }
            return vk != 0 && mods != 0;
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x0312) { var h = Pressed; if (h != null) h(m.WParam.ToInt32()); }
            base.WndProc(ref m);
        }

        public void Dispose()
        {
            foreach (int id in ids.ToArray()) UnregisterHotKey(Handle, id);
            DestroyHandle();
        }
    }
}
