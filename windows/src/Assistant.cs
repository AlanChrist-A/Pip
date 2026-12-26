using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using FormsTimer = System.Windows.Forms.Timer;

namespace DeskPip
{
    // The brain of the voice/typed assistant. Fast lane: plain code (+ a tiny fast-AI pick when unsure).
    // Smart lane: questions go to your smart model, multi-step jobs go to Hermes or Claude Code.
    sealed partial class Assistant
    {
        readonly App app;
        public readonly AppIndex Index = new AppIndex();
        public VoiceInput Voice;
        readonly Speaker speaker;
        AssistantForm ui;
        Hotkeys keys;

        IntPtr target;                         // the window you were using before talking to Pip
        bool fromVoice, spoke, busy;
        readonly HashSet<string> done = new HashSet<string>();
        readonly Queue<Step> queue = new Queue<Step>();
        int session;

        const int HK_VOICE = 1, HK_TYPE = 2, HK_DICTATE = 3, HK_ESC = 4;

        readonly MicRecorder mic = new MicRecorder { SilenceSeconds = 1.1 };
        bool whisperMode, dictating;
        LiveStt live;
        bool liveFailed, recordingDone;
        byte[] lastWav;
        string lastGuessKey = "", lastInterim = "";
        DateTime hotkeyAt = DateTime.MinValue;   // R1: hotkey -> first action latency goes to history.txt
        bool latencyLogged = true;
        LiveStt spare;                           // R1: a pre-connected live session kept warm for a minute
        DateTime spareAt;
        FormsTimer spareTimer;
        readonly List<KeyValuePair<string, string>> history = new List<KeyValuePair<string, string>>();
        readonly Dictionary<string, string> learned = new Dictionary<string, string>();
        static readonly string LearnedFile = Path.Combine(Settings.Dir, "learned.txt");
        public static readonly string HistoryFile = Path.Combine(Settings.Dir, "history.txt");

        // v5.3: Wispr Flow — simulate its global hotkey by sending the keystrokes to the OS
        [DllImport("user32.dll")] static extern bool LockWorkStation();
        [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
        [DllImport("user32.dll")] static extern short VkKeyScan(char ch);

        // True when Wispr Flow is the selected provider
        bool WisprActive { get { return (Cfg.VoiceProvider ?? "wisprf") == "wisprf"; } }

        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
        static bool Down(int vk) { return (GetAsyncKeyState(vk) & 0x8000) != 0; }
        static void Key(byte vk, bool up) { keybd_event(vk, 0, up ? 2u : 0u, UIntPtr.Zero); }

        // Wispr Flow is driven through its default Caps Lock key (double-tap = hands-free, tap = stop):
        //   Ctrl+M        -> Pip's box opens, then (once you let go of Ctrl and M) Pip double-taps Caps Lock: Wispr records
        //   Ctrl+M again  -> Pip taps Caps Lock: Wispr stops and pastes the words into Pip's box
        // Enter runs them, Esc throws them away. Keys are sent only after Ctrl/M are released, so Wispr
        // never sees Ctrl+Caps Lock, and one press is never mistaken for two.
        bool wisprHolding, wisprLocked;
        DateTime wisprLockedAt, wisprLastPress;
        FormsTimer wisprPoll;
        const string WisprCheck = "CHECK IT \u2014 Enter to run \u00b7 Esc to cancel";

        // Hold Ctrl+M  -> Pip holds Caps Lock for Wispr (push-to-talk); let go -> Wispr stops and pastes (no Enter).
        // Press Ctrl+M twice quickly -> Wispr hands-free lock; Ctrl+M again stops it.
        // While you hold the keys, a short-lived keyboard hook watches for the real M key-up and eats M's
        // auto-repeat, so nothing types "mmmm". The hook exists only during the hold (no idle cost).
        DateTime wisprTapUpAt = DateTime.MinValue;
        DateTime wisprDownAt;
        FormsTimer wisprArm;
        KeyHook hook;

        void WisprPress()
        {
            if ((DateTime.Now - wisprLastPress).TotalMilliseconds < 120) return;     // key bounce
            wisprLastPress = DateTime.Now;
            if (wisprLocked)
            {
                ReleaseCtrl(); KeyUpIfDown(0x4D);
                Key(0x14, false); Key(0x14, true);                                  // one tap = Wispr stops and pastes
                wisprLocked = false;
                StopWisprWatch();
                ui.SetState(WisprCheck, Theme.Accent, false);
                return;
            }
            if ((DateTime.Now - wisprTapUpAt).TotalMilliseconds < 450)               // second quick press = lock
            {
                wisprTapUpAt = DateTime.MinValue;
                ReleaseCtrl(); KeyUpIfDown(0x4D);
                WisprDoubleTap();
                wisprLocked = true; wisprLockedAt = DateTime.Now;
                ui.SetState("MIC LOCKED (Wispr) \u2014 Ctrl+M to stop", Theme.Accent, true);
                StartWisprWatch();
                return;
            }
            if (!ui.Visible) Listen(); else ui.SetState("WISPR\u2026 (hold Ctrl+M to talk)", Theme.Accent, true);
            wisprDownAt = DateTime.Now;
            ReleaseCtrl(); KeyUpIfDown(0x4D);                                         // Windows now sees Ctrl and M up
            if (hook == null) hook = new KeyHook();
            hook.Start(0x4D, OnWisprKeyUp);
            // Wait a moment before holding Caps Lock: a quick tap may be the first half of a double press.
            if (wisprArm != null) wisprArm.Dispose();
            wisprArm = new FormsTimer { Interval = 220 };
            wisprArm.Tick += delegate
            {
                wisprArm.Stop(); wisprArm.Dispose(); wisprArm = null;
                wisprHolding = true;
                StartWisprMaxHold();
                Key(0x14, false);
                ui.SetState("WISPR LISTENING\u2026 (let go to pause)", Theme.Accent, true);
            };
            wisprArm.Start();
        }

        void OnWisprKeyUp()
        {
            hook.Stop();
            StopWisprMaxHold();
            if (wisprArm != null) { wisprArm.Stop(); wisprArm.Dispose(); wisprArm = null; wisprTapUpAt = DateTime.Now; ui.SetState("WISPR\u2026 (hold Ctrl+M to talk, press twice to lock)", Theme.Accent, false); return; }
            if (wisprHolding) { Key(0x14, true); wisprHolding = false; ui.SetState(WisprCheck, Theme.Accent, false); WisprAutoSubmit(); }
        }

        // After Wispr pastes its transcription into the input box, poll until text appears
        // then auto-submit -- no manual Enter press required.
        // Polls every 150 ms, giving up after 3 s (20 attempts).
        void WisprAutoSubmit(int tries = 20, Action<bool> done = null)
        {
            int attempts = 0;
            var t = new FormsTimer { Interval = 150 };
            t.Tick += delegate
            {
                string txt = ui.GetInputText().Trim();
                bool isPlaceholder = txt.Equals(WisprCheck, StringComparison.OrdinalIgnoreCase);
                if (txt.Length > 0 && !isPlaceholder)
                {
                    t.Stop(); t.Dispose();
                    if (done != null) done(true);
                    fromVoice = true;
                    Run(txt);
                    return;
                }
                attempts++;
                if (attempts >= tries || done != null && !ui.Visible) { t.Stop(); t.Dispose(); if (done != null) done(!ui.Visible); }  // give up silently; a closed box is not Wispr's fault
            };
            t.Start();
        }

        // If you stop Wispr yourself with Caps Lock, Pip notices so the next Ctrl+M starts a new recording.
        FormsTimer wisprWatch;
        void StartWisprWatch()
        {
            StopWisprWatch();
            wisprWatch = new FormsTimer { Interval = 50 };
            wisprWatch.Tick += delegate
            {
                if (!wisprLocked) { StopWisprWatch(); return; }
                if ((DateTime.Now - wisprLockedAt).TotalMilliseconds > 400 && Down(0x14))
                {
                    wisprLocked = false;
                    StopWisprWatch();
                    ui.SetState(WisprCheck, Theme.Accent, false);
                }
            };
            wisprWatch.Start();
        }
        void StopWisprWatch() { if (wisprWatch != null) { wisprWatch.Stop(); wisprWatch.Dispose(); wisprWatch = null; } }

        static void WisprDoubleTap()
        {
            Key(0x14, false); Key(0x14, true);
            System.Threading.Thread.Sleep(60);
            Key(0x14, false); Key(0x14, true);
        }

        void StopWisprPoll() { if (wisprPoll != null) { wisprPoll.Stop(); wisprPoll.Dispose(); wisprPoll = null; } }

        // The user is still holding Ctrl from Ctrl+M; without this Wispr would see Ctrl+Caps Lock.
        static void ReleaseCtrl()
        {
            KeyUpIfDown(0xA2); KeyUpIfDown(0xA3);
        }

        // Only release keys that are really down, so other apps' keyboard listeners never see stray key-ups.
        static void KeyUpIfDown(byte vk) { if (Down(vk)) Key(vk, true); }

        // Safety net: Caps Lock can never stay held for Wispr if the real key-up is ever missed.
        const int WisprMaxHoldMs = 120000;
        FormsTimer wisprMaxHold;
        void StopWisprMaxHold() { if (wisprMaxHold != null) { wisprMaxHold.Stop(); wisprMaxHold.Dispose(); wisprMaxHold = null; } }
        void StartWisprMaxHold()
        {
            StopWisprMaxHold();
            wisprMaxHold = new FormsTimer { Interval = WisprMaxHoldMs };
            wisprMaxHold.Tick += delegate { StopWisprMaxHold(); if (wisprHolding) OnWisprKeyUp(); };
            wisprMaxHold.Start();
        }

        // ---- the phone's microphone (PhoneMic). Wispr pastes into whatever window is in front, so for a command
        // Pip's own box must really be in front before and after, or nothing is recorded or kept.
        public bool PhoneTalk(bool toCursor)
        {
            if (wisprHolding || wisprLocked) return false;
            if (toCursor) return true;
            Listen();
            phoneSession = session; PhoneTurn++;
            Key(0xE8, false); Key(0xE8, true);          // an unused key: Windows lets a program come forward only right after input
            Native.SetForegroundWindow(ui.Handle);
            if (Native.GetForegroundWindow() == ui.Handle) return true;
            ui.Close_();
            return false;
        }

        public void PhoneTalkListen()
        {
            ReleaseCtrl();
            WisprDoubleTap();
            if (ui.Visible) ui.SetState("LISTENING TO YOUR PHONE\u2026", Theme.Accent, true);
        }

        public void PhoneTalkEnd(bool toCursor, bool cancel, Action<bool> done)
        {
            bool away = !toCursor && (!ui.Visible || Native.GetForegroundWindow() != ui.Handle);
            if (cancel || away)
            {
                keys.Unregister(HK_ESC); Key(0x1B, false); Key(0x1B, true);         // Wispr throws the recording away
                if (ui.Visible && !toCursor) ui.Close_();
                return;
            }
            Key(0x14, false); Key(0x14, true);
            if (toCursor) return;
            ui.SetState("UNDERSTANDING\u2026", Theme.Purple, true);
            WisprAutoSubmit(60, delegate (bool ok) { if (!ok) ui.Log("\u2717 Wispr didn't answer. Hold me and try again: I'll use the phone's own speech service."); done(ok); });
        }

        // Escape / closing the box mid-recording: tell Wispr to throw the recording away.
        void CancelWispr()
        {
            bool active = wisprHolding || wisprLocked;
            if (hook != null) hook.Stop();
            StopWisprMaxHold();
            if (wisprArm != null) { wisprArm.Stop(); wisprArm.Dispose(); wisprArm = null; }
            StopWisprPoll();
            StopWisprWatch();
            if (wisprHolding) Key(0x14, true);
            wisprHolding = wisprLocked = false;
            if (active) { keys.Unregister(HK_ESC); Key(0x1B, false); Key(0x1B, true); }
        }

        public Assistant(App app) { this.app = app; speaker = new Speaker(() => app.Cfg); }

        Settings Cfg { get { return app.Cfg; } }

        public void Start()
        {
            LogCfg = app.Cfg;
            ui = new AssistantForm(app.K);
            ui.CloudMode = Cfg.PreferCloudQa;
            ui.UpdateModeButton();
            ui.Submitted += delegate (string t) { fromVoice = false; Run(t); };
            ui.SwallowM = delegate { return hook != null && hook.Active; };
            // Escape closes the box even when another window has focus (e.g. after a mis-click),
            // so it's grabbed system-wide only while the box is on screen. Clicking elsewhere never closes it.
            ui.VisibleChanged += delegate
            {
                if (ui.Visible) keys.RegisterRaw(HK_ESC, 0, 0x1B); else keys.Unregister(HK_ESC);
            };
            ui.Dismissed += delegate
            {
                CancelWispr();
                app.Mascot.Brain.Listening = false;
                app.Mascot.Brain.Thinking = false;
                if (Voice != null) Voice.Cancel();
                if (mic.Recording) mic.Stop(false);
                if (live != null) { live.Abort(); live = null; }
                speaker.Stop();                       // closing the popup also stops Pip talking
                history.Clear();
                bool theirs = session == phoneSession;
                session++;
                if (theirs) phoneSession = session;      // closed, but the phone still gets what it said
            };
            mic.Level += delegate (float l) { ui.SetLevel(l); };
            mic.Finished += OnRecorded;
            mic.Chunk += delegate (byte[] c) { var l = live; if (l != null) l.Push(c); };
            LoadLearned();
            Index.Changed += UpdateVocabulary;
            if (Index.Stale || Index.Apps.Count == 0) Index.RefreshAsync(app.Ui);
            ApplySettings();
        }

        public void ApplySettings()
        {
            if (keys == null) { keys = new Hotkeys(); keys.Pressed += OnHotkey; }
            keys.Unregister(HK_VOICE);
            keys.Unregister(HK_TYPE);
            keys.Unregister(HK_DICTATE);
            string bad = "";
            if (Cfg.Voice && !keys.Register(HK_DICTATE, Cfg.DictateHotkey)) bad += Cfg.DictateHotkey + " ";
            if (Cfg.Voice && !keys.Register(HK_VOICE, Cfg.VoiceHotkey)) bad += Cfg.VoiceHotkey + " ";
            if (!keys.Register(HK_TYPE, Cfg.TypeHotkey)) bad += Cfg.TypeHotkey;
            if (bad.Length > 0) app.Say("Couldn't grab the shortcut " + bad.Trim() + " (another app uses it). Pick another in AI & voice setup.", 7000);

            // The speech engine is only loaded when needed (wake word on, or the first time you talk),
            // and unloaded again after 10 quiet minutes so Pip stays light.
            if (Cfg.Voice && Cfg.WakeWord) EnsureVoice();
            if (Voice != null) Voice.SetWake(Cfg.Voice && Cfg.WakeWord && Voice.Available);
            if (!Cfg.Voice) DropVoice();
            if (idle == null)
            {
                idle = new FormsTimer { Interval = 60000 };
                idle.Tick += delegate
                {
                    if (Voice != null && !Cfg.WakeWord && !Voice.Listening && (DateTime.Now - lastVoice).TotalMinutes >= 10) { DropVoice(); Native.TrimMemory(); }
                };
                idle.Start();
            }
        }

        FormsTimer idle;
        DateTime lastVoice = DateTime.Now;

        void EnsureVoice()
        {
            if (Voice != null) return;
            Voice = new VoiceInput(app.Ui);
            Voice.Partial += OnPartial;
            Voice.Final += OnFinal;
            Voice.Ended += delegate { if (!mic.Recording) app.Mascot.Brain.Listening = false; };
            Voice.WakeHeard += delegate { Listen(); };
            UpdateVocabulary();
        }

        void DropVoice()
        {
            if (Voice == null) return;
            Voice.Dispose();
            Voice = null;
        }

        void UpdateVocabulary()
        {
            if (Voice == null) return;
            var names = new List<string>();
            foreach (var a in Index.Apps) names.Add(a.Name);
            names.AddRange(Matcher.Aliases.Keys);
            names.AddRange(Matcher.Builtins.Keys);
            names.AddRange(Matcher.Sites.Keys);
            Voice.SetVocabulary(names);
        }

        void OnHotkey(int id)
        {
            if (id == HK_ESC) { if (ui.Visible) ui.Close_(); return; }
            if (id == HK_VOICE && WisprActive) { WisprPress(); return; }
            if (id == HK_VOICE || id == HK_DICTATE)
            {
                if (mic.Recording) { mic.Stop(true); return; }                     // press again = "I'm done"
                if (Voice != null && Voice.Listening) { Voice.Cancel(); ui.Close_(); return; }
                if (id == HK_VOICE) Listen(); else Dictate();
            }
            else if (id == HK_TYPE) Type();
        }

        void Remember()
        {
            IntPtr fg = Native.GetForegroundWindow();
            if (fg != IntPtr.Zero && fg != ui.Handle && fg != app.Mascot.Handle) target = fg;
        }

        // ================================================================== entry points
        public void StopSpeaking() { speaker.Stop(); }

        bool WhisperReady { get { return Cfg.Voice && Cfg.UseWhisper && Cfg.VoiceAccuracy != "fast" && GroqKey().Length > 0; } }

        public void Listen()
        {
            lastVoice = DateTime.Now;
            hotkeyAt = DateTime.Now;
            latencyLogged = false;
            mic.SilenceSeconds = 1.1;
            speaker.Stop();
            Remember();
            NewSession(true);
            dictating = false;
            app.HideOrbit();
            app.HideBubble();
            ui.Anchor_(app.Mascot.CenterX, app.Mascot.Lane.Top);

            // v5.3: Wispr Flow path — show Pip's input in typing mode, focus it, then trigger
            // Wispr Flow's own hotkey.  Wispr Flow will type its transcription directly into the
            // focused input box; the user presses Enter (or Pip sees text appear) to submit.
            if (WisprActive)
            {
                ui.ShowTyping();
                ui.SetState("WISPR\u2026 (hold Ctrl+M to talk, tap to lock)", Theme.Accent, true);
                return;
            }

            // 1) Best: record the sentence ourselves. A live engine (Gemini / Deepgram) hears the words while
            //    you talk, so Pip can act before you finish; Groq Whisper is the accurate backup.
            StartLive();
            if (live != null || WhisperReady)
            {
                if (mic.Start())
                {
                    whisperMode = true;
                    app.Mascot.Brain.Hold();
                    app.Mascot.Brain.Listening = true;
                    ui.ShowListening(live != null ? "LISTENING LIVE\u2026 (pause to finish)" : "LISTENING\u2026 (pause to finish)");
                    // Without a live engine, Windows' recognizer runs alongside only to open very clear "open X" instantly.
                    if (live == null && Cfg.InstantOpen)
                    {
                        EnsureVoice();
                        if (Voice != null && Voice.Available) Voice.Listen();
                    }
                    return;
                }
                if (live != null) { live.Abort(); live = null; }
                ui.ShowTyping();
                ui.Log("\u2717 " + mic.Problem);
                return;
            }

            // 2) Fallback: Windows' offline recognizer only.
            whisperMode = false;
            if (Cfg.Voice) EnsureVoice();
            if (Voice == null || !Voice.Available)
            {
                ui.ShowTyping();
                ui.Log(Voice == null ? "Voice is off (right-click Pip \u2192 Settings)." : Voice.Problem);
                return;
            }
            app.Mascot.Brain.Hold();
            app.Mascot.Brain.Listening = true;
            ui.ShowListening("LISTENING\u2026 (offline mode: add a Groq key for much better accuracy)");
            Voice.Listen();
        }

        // Dictation: whatever you say gets typed into the app you're using.
        // When Wispr Flow is active it handles the dictation natively — just restore focus to
        // the previous window and trigger its hotkey so it types directly there.
        public void Dictate()
        {
            lastVoice = DateTime.Now;
            speaker.Stop();
            Remember();
            NewSession(true);
            app.HideOrbit();
            app.HideBubble();
            ui.Anchor_(app.Mascot.CenterX, app.Mascot.Lane.Top);

            // v5.3: Wispr Flow dictation — bring the user's previous window to focus then fire WF
            if (WisprActive)
            {
                if (target != IntPtr.Zero) Native.SetForegroundWindow(target);
                var t = new FormsTimer { Interval = 120 };
                t.Tick += delegate { t.Stop(); t.Dispose(); ReleaseCtrl(); WisprDoubleTap(); };
                t.Start();
                return;
            }

            StartLive();
            if (!(Cfg.Voice && (GroqKey().Length > 0 || live != null)))
            {
                ui.ShowTyping();
                ui.Log("Dictation needs the free Groq key (right-click Pip \u2192 Settings \u2192 AI & voice setup).");
                return;
            }
            if (!mic.Start()) { ui.ShowTyping(); ui.Log("\u2717 " + mic.Problem); return; }
            dictating = true;
            whisperMode = true;
            app.Mascot.Brain.Hold();
            app.Mascot.Brain.Listening = true;
            ui.ShowListening("DICTATING\u2026 (pause to finish)");
        }

        static readonly HashSet<string> Hallucinations = new HashSet<string> {
            "thank you", "thanks for watching", "thank you for watching", "you", "bye", "thanks", "so", "okay", "the end", "subscribe" };

        void OnRecorded(byte[] wav)
        {
            if (Voice != null && Voice.Listening) Voice.Cancel();
            app.Mascot.Brain.Listening = false;
            recordingDone = true;
            lastWav = wav;
            if (live != null && !liveFailed)
            {
                if (wav == null) { live.Abort(); live = null; NoSpeech(); return; }
                if (!dictating && AllDoneEarly(lastInterim)) { FinishInstant(); return; }
                ui.SetState(dictating ? "TYPING IT OUT\u2026" : "UNDERSTANDING\u2026", Theme.Purple, true);
                live.End();                       // its Done event carries the final words
                return;
            }
            if (wav == null) { NoSpeech(); return; }
            WhisperThen(wav);
        }

        // ------------------------------------------------------------------ live engine plumbing
        void StartLive()
        {
            if (live != null) { live.Abort(); live = null; }
            liveFailed = false;
            recordingDone = false;
            lastWav = null;
            lastGuessKey = "";
            lastInterim = "";
            if (!Cfg.Voice) return;
            // R1: reuse the session we connected after your last command, if it's still fresh
            bool warm = false;
            if (spare != null)
            {
                if (!spare.Dead && (DateTime.Now - spareAt).TotalSeconds < 55) { live = spare; warm = true; }
                else spare.Abort();
                spare = null;
            }
            if (live == null) live = NewLive();
            if (live == null) return;
            int my = session;
            LiveStt me = live;
            me.Interim += delegate (string t) { app.Ui(delegate { if (my == session && live == me) OnLiveWords(t); }); };
            me.Done += delegate (string t) { app.Ui(delegate { if (my == session && live == me) OnLiveDone(t); }); };
            me.Failed += delegate (string why) { app.Ui(delegate { if (my == session && live == me) OnLiveFailed(why); }); };
            if (!warm) me.Start();
        }

        LiveStt NewLive()
        {
            List<string> vocab = LiveVocab();
            if (Cfg.LiveEngine == "gemini" && Cfg.GeminiKey.Length > 0) return new GeminiLive(Cfg.GeminiKey, Cfg.LiveModel, Cfg.LiveLanguage, vocab);
            if (Cfg.LiveEngine == "deepgram" && Cfg.DeepgramKey.Length > 0) return new DeepgramLive(Cfg.DeepgramKey, Cfg.DeepgramModel, Cfg.DeepgramLanguage, vocab);
            return null;
        }

        // R1: after a command, connect the next live session in the background and keep it for ~a minute,
        // so a quick follow-up command skips the connection wait. Costs nothing while no audio is sent.
        void WarmSpare()
        {
            if (!Cfg.LiveWarm || !Cfg.Voice) return;
            if (spare != null) { spare.Abort(); spare = null; }
            spare = NewLive();
            if (spare == null) return;
            spareAt = DateTime.Now;
            spare.Start();
            if (spareTimer == null)
            {
                spareTimer = new FormsTimer { Interval = 60000 };
                spareTimer.Tick += delegate { spareTimer.Stop(); if (spare != null) { spare.Abort(); spare = null; } };
            }
            spareTimer.Stop();
            spareTimer.Start();
        }

        void OnLiveWords(string text)
        {
            ui.SetPartial(text);
            lastInterim = text;
            if (dictating) return;
            var steps = Parser.ParseAll(text);
            // steps you've already moved past are final: run them while you keep talking
            for (int i = 0; i < steps.Count - 1; i++) Early(steps[i], false);
            // R1: the last step goes on the FIRST interim when the name is exact and unique ("open notion");
            // fuzzier names still wait for the same words to come back twice.
            if (steps.Count >= 1)
            {
                var last = steps[steps.Count - 1];
                string k = Key(last);
                bool repeated = k == lastGuessKey;
                if (last.Kind == Kind.Open || last.Kind == Kind.Switch) Early(last, !repeated);
                else if (last.Kind == Kind.Close || last.Kind == Kind.Minimize) EarlyWindow(last);
                // v5.2: fire media, volume, lock, screenshot, focus instantly on first interim
                else if (last.Kind == Kind.Media || last.Kind == Kind.Volume || last.Kind == Kind.Lock
                    || last.Kind == Kind.Screenshot || last.Kind == Kind.FocusStart || last.Kind == Kind.FocusStop)
                {
                    if (!done.Contains(k)) { done.Add(k); Execute(last, session, delegate { }); }
                }
                lastGuessKey = k;
            }
            // adaptive pause: a plain command ends after ~0.5 s of quiet, anything else after 1.1 s
            mic.SilenceSeconds = PureCommand(steps) ? 0.3 : 1.1;
        }

        static bool IsCommandKind(Kind k)
        {
            return k == Kind.Open || k == Kind.Switch || k == Kind.Close || k == Kind.Minimize || k == Kind.Media || k == Kind.Volume || k == Kind.Search
                || k == Kind.Lock || k == Kind.Screenshot || k == Kind.FocusStart || k == Kind.FocusStop;
        }

        static bool PureCommand(List<Step> steps)
        {
            if (steps.Count == 0) return false;
            foreach (var s in steps)
            {
                if (!IsCommandKind(s.Kind)) return false;
                if ((s.Kind == Kind.Open || s.Kind == Kind.Switch || s.Kind == Kind.Close || s.Kind == Kind.Minimize) && s.Target.Length == 0) return false;
            }
            return true;
        }

        // every step of what you said already ran while you were talking, and it's only commands
        bool AllDoneEarly(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            var steps = Parser.ParseAll(text);
            if (!PureCommand(steps)) return false;
            foreach (var s in steps) if (!done.Contains(Key(s))) return false;
            return true;
        }

        // R1: nothing left to understand, so close up right away instead of "UNDERSTANDING…"
        void FinishInstant()
        {
            app.Mascot.Brain.Listening = false;
            app.Mascot.Brain.Thinking = false;
            if (live != null) { live.Abort(); live = null; }
            var steps = Parser.ParseAll(lastInterim);
            var desc = new List<string>();
            foreach (var st in steps) desc.Add(st.ToString());
            History("heard", lastInterim + "  →  " + string.Join(", ", desc.ToArray()) + "  (instant)");
            ui.SetPartial(lastInterim);
            ui.SetState("DONE", Theme.Green, false);
            ui.HideAfter(1400);
            WarmSpare();
        }

        // close/minimize while talking: only when the name matches exactly one open window
        void EarlyWindow(Step s)
        {
            if (s.Target == "this" || s.Target.Length == 0) return;
            string t = Matcher.Canon(s.Target);
            int n = 0;
            foreach (var w in Apps.List(16))
                if (Matcher.Canon(w.Name) == t) n++;
            if (n != 1) return;
            string key = Key(s);
            if (done.Contains(key)) return;
            done.Add(key);
            Execute(s, session, delegate { });
        }

        void OnLiveDone(string text)
        {
            live = null;
            WarmSpare();
            string t = (text ?? "").Trim();
            if (t.Length == 0 || Hallucinations.Contains(Txt.Norm(t)))
            {
                if (lastWav != null && GroqKey().Length > 0) { WhisperThen(lastWav); return; }
                NoSpeech();
                return;
            }
            if (dictating) { Type_(t); return; }
            ui.SetPartial(t.TrimEnd('.'));
            Run(t.TrimEnd('.'));
        }

        void OnLiveFailed(string why)
        {
            liveFailed = true;
            live = null;
            ui.Log("(" + why + ": using Whisper instead)");
            if (recordingDone)
            {
                if (lastWav != null && GroqKey().Length > 0) WhisperThen(lastWav);
                else NoSpeech();
            }
            else if (GroqKey().Length == 0 && !mic.Recording) NoSpeech();
        }

        List<string> LiveVocab()
        {
            var v = new List<string> { "Pip", "Hermes", "Claude Code", "Claude", "ChatGPT", "Gemini", "Notion", "Spotify", "WhatsApp", "VS Code", "YouTube", "Brave" };
            foreach (var a in Index.Apps)
            {
                if (v.Count >= 90) break;
                if (a.Name.Length <= 22 && !a.Name.Contains("Uninstall") && !v.Contains(a.Name)) v.Add(a.Name);
            }
            return v;
        }

        void WhisperThen(byte[] wav)
        {
            if (GroqKey().Length == 0) { NoSpeech(); return; }
            int my = session;
            bool dict = dictating;
            ui.SetState(dict ? "TYPING IT OUT\u2026" : "UNDERSTANDING\u2026", Theme.Purple, true);
            string groq = GroqKey(), model = Cfg.VoiceAccuracy == "balanced" ? "whisper-large-v3-turbo" : "whisper-large-v3", hint = WhisperHint();
            ThreadPool.QueueUserWorkItem(delegate
            {
                string text = null, err = null;
                try { text = Ai.Transcribe(wav, groq, model, hint, 20000); }
                catch (Exception ex) { err = ex.Message; }
                app.Ui(delegate
                {
                    if (my != session) return;
                    if (err != null) { ui.SetState("PIP", Theme.Accent, false); ui.Log("\u2717 " + err); return; }
                    string t = (text ?? "").Trim();
                    if (t.Length == 0 || Hallucinations.Contains(Txt.Norm(t))) { NoSpeech(); return; }
                    if (dict) { Type_(t); return; }
                    ui.SetPartial(t.TrimEnd('.'));
                    Run(t.TrimEnd('.'));
                });
            });
        }

        void Type_(string text)
        {
            if (Cfg.DictateCleanup && FastReady && text.Split(' ').Length >= 4)
            {
                int my = session;
                string fb = Cfg.FastBase, fk = FastKey(), fm = Cfg.FastModel;
                ThreadPool.QueueUserWorkItem(delegate
                {
                    string clean = null;
                    try
                    {
                        clean = Ai.Chat(fb, fk, fm,
                            "You clean up dictated text. Fix punctuation and capitalisation, remove filler words (um, uh, like) and false starts, apply spoken self-corrections. Keep the speaker's own words, tone and language. Do not answer or add anything. Return only the cleaned text.",
                            text, 600, false, 8000);
                    }
                    catch { }
                    app.Ui(delegate { if (my == session) Paste(string.IsNullOrWhiteSpace(clean) ? text : clean.Trim().Trim('"')); });
                });
                return;
            }
            Paste(text);
        }

        // Pastes into the app you were in (clipboard + Ctrl+V handles any language), then restores your clipboard.
        void Paste(string text)
        {
            dictating = false;
            ui.Close_();
            IntPtr h = target;
            string old = null;
            try { if (Clipboard.ContainsText()) old = Clipboard.GetText(); } catch { }
            var t = new FormsTimer { Interval = 120 };
            t.Tick += delegate
            {
                t.Stop(); t.Dispose();
                if (h != IntPtr.Zero) Apps.SwitchTo(h);
                try { Clipboard.SetText(text); } catch { }
                var t2 = new FormsTimer { Interval = 140 };
                t2.Tick += delegate
                {
                    t2.Stop(); t2.Dispose();
                    try { SendKeys.SendWait("^v"); } catch { }
                    var t3 = new FormsTimer { Interval = 600 };
                    t3.Tick += delegate { t3.Stop(); t3.Dispose(); try { if (old != null) Clipboard.SetText(old); } catch { } };
                    t3.Start();
                    History("dictated", text);
                };
                t2.Start();
            };
            t.Start();
        }

        public void Type()
        {
            if (live != null) { live.Abort(); live = null; }
            speaker.Stop();
            dictating = false;
            whisperMode = false;
            Remember();
            NewSession(false);
            app.HideOrbit();
            app.HideBubble();
            ui.Anchor_(app.Mascot.CenterX, app.Mascot.Lane.Top);
            ui.ShowTyping();
        }

        void NewSession(bool voice)
        {
            session++;
            fromVoice = voice;
            spoke = false;
            busy = false;
            bodyHasReply = false;
            done.Clear();
            queue.Clear();
        }

        // ================================================================== voice events
        void OnPartial(string text, bool isCmd, float conf)
        {
            if (whisperMode)
            {
                if (dictating || !isCmd || conf < 0.85f) return;
                var one = Parser.ParseAll(text);
                if (one.Count >= 1 && (one[0].Kind == Kind.Open || one[0].Kind == Kind.Switch)) Early(one[0]);
                return;
            }
            ui.SetPartial(text);
            var steps = Parser.ParseAll(text);
            // Steps you've already moved past are final: run them now, while you keep talking.
            for (int i = 0; i < steps.Count - 1; i++) Early(steps[i]);
            // A clean "open spotify" matched by the command grammar can go before you even pause.
            float need = Cfg.VoiceAccuracy == "fast" ? 0.6f : Cfg.VoiceAccuracy == "accurate" ? 0.9f : 0.75f;
            if (steps.Count == 1 && isCmd && conf >= need && (steps[0].Kind == Kind.Open || steps[0].Kind == Kind.Switch)) Early(steps[0]);
        }

        void Early(Step s) { Early(s, false); }

        // strict = this is the first time these words appeared, so the name must be exact and unique
        // ("open note…" must not open Notepad while you're still saying "Notion").
        void Early(Step s, bool strict)
        {
            if (!(s.Kind == Kind.Open || s.Kind == Kind.Switch || s.Kind == Kind.Media || s.Kind == Kind.Volume || s.Kind == Kind.Search)) return;
            if (s.Kind == Kind.Open || s.Kind == Kind.Switch)
            {
                // only act early when it's an unmistakable match; otherwise wait for the full sentence
                var c = Matcher.Apps(s.Target, Index);
                bool sure = c.Count > 0 && c[0].Score >= 0.9 && (c.Count == 1 || c[0].Score - c[1].Score >= 0.1);
                if (strict && sure)
                {
                    string said = Matcher.Canon(s.Target);
                    sure = c[0].Score >= 0.999;
                    foreach (var o in c)
                        if (o != c[0] && Txt.Norm(o.Name).StartsWith(said + " ")) { sure = false; break; }
                }
                if (!sure)
                {
                    Cand site = Matcher.Site(s.Target);
                    if (site == null || (strict && site.Score < 0.999)) return;
                }
            }
            string key = Key(s);
            if (done.Contains(key)) return;
            done.Add(key);
            Execute(s, session, delegate { });
        }

        static string Key(Step s) { return s.Kind + "|" + Txt.Norm(s.Target) + "|" + Txt.Norm(s.Query); }

        void OnFinal(string text, bool isCmd, float conf, byte[] wav)
        {
            if (whisperMode) return;            // Whisper's transcript is the one that counts
            app.Mascot.Brain.Listening = false;
            string groq = GroqKey();
            bool haveAudio = wav != null && wav.Length > 8000;
            // fast: trust Windows unless it gave up. balanced: re-check anything that isn't a confident
            // command-grammar match. accurate: always re-transcribe with Whisper.
            bool trustWindows =
                Cfg.VoiceAccuracy == "fast" ? !string.IsNullOrWhiteSpace(text) && (isCmd || conf >= 0.3f) :
                Cfg.VoiceAccuracy == "accurate" ? false :
                isCmd && conf >= 0.8f;
            if (!trustWindows && haveAudio && Cfg.UseWhisper && groq.Length > 0)
            {
                int my = session;
                ui.SetState("TRANSCRIBING\u2026", Theme.Purple, true);
                string hint = WhisperHint();
                ThreadPool.QueueUserWorkItem(delegate
                {
                    string better = null;
                    try { better = Ai.Transcribe(wav, groq, "whisper-large-v3-turbo", hint, 15000); } catch { }
                    app.Ui(delegate
                    {
                        if (my != session) return;
                        string use = !string.IsNullOrWhiteSpace(better) ? better.Trim().TrimEnd('.') : text;
                        if (string.IsNullOrWhiteSpace(use)) { NoSpeech(); return; }
                        ui.SetPartial(use);
                        Run(use);
                    });
                });
                return;
            }
            if (string.IsNullOrWhiteSpace(text)) { NoSpeech(); return; }
            Run(text);
        }

        void NoSpeech()
        {
            ui.SetState("DIDN'T CATCH THAT", Theme.Faint, false);
            ui.SetPartial("");
            ui.Log("Try again, or press " + Cfg.TypeHotkey + " to type.");
            ui.HideAfter(2500);
        }

        // Whisper accepts a short "prompt" of expected words: give it your app names and Pip's verbs.
        string WhisperHint()
        {
            var sb = new StringBuilder("Pip, open, switch to, close, search YouTube for, remind me to, Hermes, Claude Code, ChatGPT, Gemini, Notion, Spotify, WhatsApp, VS Code");
            int n = 0;
            foreach (var a in Index.Apps)
            {
                if (a.Name.Length > 24 || a.Name.Contains("Uninstall")) continue;
                sb.Append(", ").Append(a.Name);
                if (++n >= 40 || sb.Length > 700) break;
            }
            return sb.ToString();
        }

        string GroqKey()
        {
            if (Cfg.GroqKey.Length > 0) return Cfg.GroqKey;
            return Cfg.FastBase.Contains("groq.com") ? Cfg.FastKey : "";
        }

        string FastKey()
        {
            if (Cfg.FastKey.Length > 0) return Cfg.FastKey;
            return Cfg.FastBase.Contains("groq.com") ? Cfg.GroqKey : "";
        }

        bool FastReady { get { return Cfg.FastBase.Length > 0 && Cfg.FastModel.Length > 0 && (FastKey().Length > 0 || Cfg.FastBase.Contains("localhost")); } }
        bool SmartReady { get { return Cfg.SmartBase.Length > 0 && Cfg.SmartModel.Length > 0; } }

        // ================================================================== running steps
        // For the phone: what became of the last thing it asked. A turn is one question.
        int phoneSession = -1;
        public int PhoneTurn;
        public string Shown { get { return session == phoneSession ? ui.Body : ""; } }
        public bool PhoneBusy { get { return session == phoneSession && (busy || app.Mascot.Brain.Thinking); } }

        // Words that were spoken to the phone: like typing them to Pip.
        public void FromPhone(string text)
        {
            if (live != null) { live.Abort(); live = null; }
            speaker.Stop();
            dictating = whisperMode = false;
            Remember();
            NewSession(false);
            phoneSession = session; PhoneTurn++;
            app.HideOrbit();
            app.HideBubble();
            ui.Anchor_(app.Mascot.CenterX, app.Mascot.Lane.Top);
            ui.ShowQuiet();
            Run(text);
        }

        public void Run(string utterance)
        {
            if (!fromVoice) done.Clear();
            int my = session;
            var steps = Parser.ParseAll(utterance);
            var desc = new List<string>();
            foreach (var st in steps) desc.Add(st.ToString());
            History(fromVoice ? "heard" : "typed", utterance + "  \u2192  " + string.Join(", ", desc.ToArray()));
            if (steps.Count == 0) { ui.Close_(); return; }
            ui.SetState(fromVoice ? "HEARD" : "ON IT", Theme.Accent, false);
            ui.SetPartial(utterance);
            ui.ClearBody();
            bodyHasReply = false;
            queue.Clear();
            foreach (var s in steps)
            {
                if (done.Contains(Key(s))) { ui.Log("✓ " + Describe(s)); continue; }
                queue.Enqueue(s);
            }
            busy = false;
            Next(my);
        }

        void Next(int my)
        {
            if (my != session || busy) return;
            if (queue.Count == 0)
            {
                app.Mascot.Brain.Thinking = false;
                if (!ui.Visible) return;
                ui.SetState("DONE", Theme.Green, false);
                ui.HideAfter(bodyHasReply ? 0 : 2600);
                return;
            }
            var s = queue.Dequeue();
            done.Add(Key(s));
            busy = true;
            Execute(s, my, delegate { busy = false; Next(my); });
        }

        bool bodyHasReply;

        void Say(string speech)
        {
            if (!fromVoice || !Cfg.SpeakReplies || spoke) return;
            spoke = true;
            speaker.Say(speech, delegate (string err) { app.Ui(delegate { if (ui.Visible) ui.Log(err); }); });
        }

        static string Describe(Step s)
        {
            switch (s.Kind)
            {
                case Kind.Open: return "Open " + s.Target;
                case Kind.Switch: return "Switch to " + s.Target;
                case Kind.Search: return "Search " + s.Engine + " for “" + s.Query + "”";
                case Kind.Media: return "Media: " + s.Target;
                case Kind.Volume: return "Volume " + s.Target;
                default: return s.Raw;
            }
        }

        void Execute(Step s, int my, Action next)
        {
            if (!latencyLogged && fromVoice && hotkeyAt != DateTime.MinValue)
            {
                latencyLogged = true;
                History("latency", (int)(DateTime.Now - hotkeyAt).TotalMilliseconds + " ms from hotkey to: " + Describe(s));
            }
            try { ExecuteCore(s, my, next); }
            catch (Exception ex) { ui.Log("✗ " + s.Raw + ": " + ex.Message); next(); }
        }

        void ExecuteCore(Step s, int my, Action next)
        {
            switch (s.Kind)
            {
                case Kind.Open: OpenThing(s.Target, my, next, false); return;
                case Kind.Switch: SwitchTo(s, my, next); return;
                case Kind.Close: CloseOrMin(s, false); next(); return;
                case Kind.Minimize: CloseOrMin(s, true); next(); return;
                case Kind.Search:
                    {
                        string url = Matcher.SearchUrl(s.Engine, s.Query);
                        if (!Shell(url) && s.Engine == "spotify") Shell("https://open.spotify.com/search/" + Uri.EscapeDataString(s.Query));
                        ui.Log("✓ Searching " + Matcher.Title(s.Engine) + " for “" + s.Query + "”");
                        Say("Searching " + s.Engine);
                        next();
                        return;
                    }
                case Kind.Media:
                    Media.Send(s.Target == "next" ? Media.Next : s.Target == "prev" ? Media.Prev : Media.PlayPause);
                    ui.Log("✓ " + (s.Target == "next" ? "Next track" : s.Target == "prev" ? "Previous track" : "Play / pause"));
                    next();
                    return;
                case Kind.Volume:
                    {
                        byte vk = s.Target == "up" ? (byte)0xAF : s.Target == "down" ? (byte)0xAE : (byte)0xAD;
                        int n = s.Target == "mute" ? 1 : 5;
                        for (int i = 0; i < n; i++) { keybd_event(vk, 0, 0, UIntPtr.Zero); keybd_event(vk, 0, 2, UIntPtr.Zero); }
                        ui.Log("✓ Volume " + s.Target);
                        next();
                        return;
                    }
                case Kind.Type: TypeText(s, my, next); return;
                case Kind.AskAi:
                    {
                        try { Clipboard.SetText(s.Query); } catch { }
                        Shell(Matcher.AiUrl(s.Engine, s.Query));
                        string nm = s.Engine == "chatgpt" ? "ChatGPT" : Matcher.Title(s.Engine);
                        ui.Log("✓ Opened " + nm + " with your prompt (also copied: Ctrl+V if the box is empty)");
                        Say("Asking " + nm);
                        next();
                        return;
                    }
                case Kind.Agent: Agent(s, next); return;
                case Kind.Remind:
                case Kind.Todo:
                    {
                        app.Local.Add(s.Query, s.Due, s.AllDay);
                        var added = app.Local.Items[app.Local.Items.Count - 1];
                        string when = s.Due.HasValue ? " · due " + s.Due.Value.ToString(s.AllDay ? "ddd d MMM" : "ddd d MMM, HH:mm") : "";
                        ui.Log("✓ Added “" + s.Query + "”" + when);
                        ui.SetButtons(new KeyValuePair<string, Action>("Undo", delegate { app.DeleteReminder(added); ui.Log("Removed."); ui.SetButtons(); }));
                        Say(s.Kind == Kind.Remind ? "I'll remind you" : "Added");
                        next();
                        return;
                    }
                case Kind.FocusStart:
                    if (s.Minutes >= 5 && s.Minutes <= 120 && !app.Focus.Active) app.Focus.Minutes = s.Minutes;
                    if (!app.Focus.Running) app.Focus.StartPause();
                    app.OnFocusChanged();
                    ui.Log("✓ Focus timer running: " + app.Focus.Text);
                    Say("Focus mode on");
                    next();
                    return;
                case Kind.FocusStop:
                    app.Focus.Reset();
                    app.OnFocusChanged();
                    ui.Log("✓ Focus timer stopped");
                    next();
                    return;
                case Kind.Status: Status(s); next(); return;
                case Kind.Lock: next(); LockWorkStation(); return;
                case Kind.FindPhone:
                    ui.Log(app.Phone.Ring() ? "✓ Ringing your phone. Tap its screen to stop it." : "✗ I can't reach your phone. Its screen must be on with Pip open. With the screen off, Pip on the phone is shut down to save battery.");
                    next();
                    return;
                case Kind.Screenshot:
                    ui.Close_();
                    Shell("ms-screenclip:");
                    next();
                    return;
                case Kind.LocalAsk:
                case Kind.Ask: AskQuestion(s, my, next); return;
                case Kind.Briefing: ui.Log("✓ Putting your briefing together (it pops up above me)"); ui.HideAfter(2500); app.Brief.Run(true, false); next(); return;
                case Kind.News: ui.Log("✓ Checking what's breaking in tech"); ui.HideAfter(2500); app.Brief.Run(true, true); next(); return;
                case Kind.Call: Call(s, my, next); return;
                case Kind.CoWork: CoWork(s, my, next); return;
                case Kind.Remember: RememberNote(s, next); return;
                case Kind.Recall: Recall(s, my, next); return;
                case Kind.Workspace: StartWorkspace(s, my, next); return;
                case Kind.SaveWorkspace: SaveWorkspace(s, next); return;
                case Kind.WorkEnd: EndWork(next); return;
                case Kind.FocusMusicOk: FocusMusicOk(next); return;
                case Kind.Plan: Plan(s, my, next); return;
                case Kind.WindDown: WindDown(next); return;
                case Kind.PhoneLinkSetup: PhoneLinkSetup(next); return;
                case Kind.TodoList: TodoListCmd(next); return;
                case Kind.TodoCheck: TodoCheckCmd(s, next); return;
                case Kind.TodoDelete: TodoDeleteCmd(s, next); return;
                case Kind.TodoReschedule: TodoRescheduleCmd(s, next); return;
                case Kind.TodoEdit: TodoEditCmd(s, next); return;
                default: Classify(s, my, next); return;
            }
        }

        static bool Shell(string target)
        {
            try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); return true; }
            catch { return false; }
        }

        // ------------------------------------------------------------------ open / switch / close
        void OpenThing(string target, int my, Action next, bool fromSwitch)
        {
            // If the app is already running, switch to its existing window instead of launching
            // a second instance. Covers: "open X", "navigate to X", "tab switch to X", etc.
            var running = Apps.List(16);
            var winMatch = Matcher.Windows(target, running);
            if (winMatch.Count > 0 && winMatch[0].Score >= 0.72)
            {
                Apps.SwitchTo(winMatch[0].Window.Hwnd);
                this.target = winMatch[0].Window.Hwnd;
                ui.Log("âœ“ Switched to " + winMatch[0].Window.Name);
                Say("Switching to " + winMatch[0].Window.Name);
                next();
                return;
            }

            string learnedName;
            if (learned.TryGetValue(Matcher.Canon(target), out learnedName))
                foreach (var a in Index.Apps)
                    if (a.Name == learnedName) { Launch(new Cand { Name = a.Name, Score = 1, App = a }, my, next); return; }
            var apps = Matcher.Apps(target, Index);
            Cand site = Matcher.Site(target);
            Cand best = apps.Count > 0 ? apps[0] : null;
            bool clear = best != null && best.Score >= 0.82 && (apps.Count == 1 || best.Score - apps[1].Score >= 0.08);
            if (clear) { Launch(best, my, next); return; }
            if (site != null && (best == null || site.Score >= best.Score)) { Launch(site, my, next); return; }

            var options = new List<Cand>();
            foreach (var c in apps) { if (options.Count >= 6) break; options.Add(c); }
            if (site != null) options.Add(site);
            if (options.Count == 0)
            {
                ui.Log("✗ I couldn't find an app or site called “" + target + "”.");
                ui.SetButtons(new KeyValuePair<string, Action>("Search the web", delegate { Shell(Matcher.SearchUrl("google", target)); ui.Close_(); }));
                Say("I couldn't find " + target);
                bodyHasReply = true;
                next();
                return;
            }
            if (options.Count == 1 && options[0].Score >= 0.7) { Launch(options[0], my, next); return; }
            Pick(target, options, my, delegate (Cand c) { if (c != null) Launch(c, my, next); else next(); });
        }

        // Unsure? Ask the fast AI to pick from the short list; if it can't, let you click.
        void Pick(string said, List<Cand> options, int my, Action<Cand> done_)
        {
            if (!FastReady) { Offer(said, options, done_); return; }
            ui.SetState("CHOOSING…", Theme.Purple, true);
            var sb = new StringBuilder();
            for (int i = 0; i < options.Count; i++) sb.Append(i + 1).Append(". ").Append(options[i].Name).Append('\n');
            string user = "The user said: \"" + said + "\"\nWhich of these did they mean?\n" + sb + "0. none of these\nReply as JSON: {\"choice\": <number>}";
            string fb = Cfg.FastBase, fk = FastKey(), fm = Cfg.FastModel;
            ThreadPool.QueueUserWorkItem(delegate
            {
                int choice = -1;
                try
                {
                    string r = Ai.Chat(fb, fk, fm, "You map spoken app names to installed apps. Speech recognition may mishear words. Answer only with JSON.", user, 20, true, 6000);
                    var m = Regex.Match(r, @"\d+");
                    if (m.Success) choice = int.Parse(m.Value);
                }
                catch { }
                app.Ui(delegate
                {
                    if (my != session) return;
                    ui.SetState("ON IT", Theme.Accent, false);
                    if (choice >= 1 && choice <= options.Count) done_(options[choice - 1]);
                    else Offer(said, options, done_);
                });
            });
        }

        void Offer(string said, List<Cand> options, Action<Cand> done_)
        {
            ui.Log("Which one did you mean by “" + said + "”?");
            var items = new List<KeyValuePair<string, Action>>();
            for (int i = 0; i < Math.Min(4, options.Count); i++)
            {
                Cand c = options[i];
                items.Add(new KeyValuePair<string, Action>(c.Name.Length > 28 ? c.Name.Substring(0, 27) + "…" : c.Name, delegate { ui.SetButtons(); Learn(said, c); done_(c); }));
            }
            items.Add(new KeyValuePair<string, Action>("None", delegate { ui.SetButtons(); done_(null); }));
            ui.SetButtons(items.ToArray());
            ui.HideAfter(0);
        }

        void Launch(Cand c, int my, Action next)
        {
            bool ok;
            if (c.App != null) { try { AppIndex.Launch(c.App); ok = true; } catch { ok = false; } }
            else ok = Shell(c.Url);
            if (!ok) { ui.Log("✗ Windows couldn't open " + c.Name); next(); return; }
            Say("Opening " + c.Name);
            // R1: say it's done straight away (Windows already accepted the launch); no spinner for commands
            ui.Log("✓ Opened " + c.Name);
            if (c.Url != null && c.Url.StartsWith("http")) { next(); return; }
            // Confirm by watching for its window to come to the front.
            IntPtr before = Native.GetForegroundWindow();
            string[] words = Txt.Norm(c.Name).Split(' ');
            int tries = 0;
            var t = new FormsTimer { Interval = 250 };
            t.Tick += delegate
            {
                tries++;
                IntPtr fg = Native.GetForegroundWindow();
                bool seen = fg != before && fg != IntPtr.Zero && fg != ui.Handle && Matches(fg, words);
                if (seen || tries >= 24 || my != session)
                {
                    t.Stop(); t.Dispose();
                    if (seen) target = fg;
                    next();
                }
            };
            t.Start();
        }

        void ReplaceLast(string line) { ui.Log(line); }

        static bool Matches(IntPtr h, string[] words)
        {
            var sb = new StringBuilder(256);
            Native.GetWindowText(h, sb, 256);
            string title = Txt.Norm(sb.ToString());
            uint pid;
            Native.GetWindowThreadProcessId(h, out pid);
            string path = Native.ProcessPath(pid);
            string exe = path != null ? Txt.Norm(Path.GetFileNameWithoutExtension(path)) : "";
            foreach (string w in words)
                if (w.Length >= 3 && (title.Contains(w) || exe.Contains(w))) return true;
            return false;
        }

        void SwitchTo(Step s, int my, Action next)
        {
            var wins = Matcher.Windows(s.Target, Apps.List(16));
            if (wins.Count > 0 && wins[0].Score >= 0.75)
            {
                Apps.SwitchTo(wins[0].Window.Hwnd);
                target = wins[0].Window.Hwnd;
                ui.Log("✓ Switched to " + wins[0].Window.Name);
                Say("Switching");
                next();
                return;
            }
            // not open yet: open it instead (or the site for "go to youtube")
            OpenThing(s.Target, my, next, true);
        }

        void CloseOrMin(Step s, bool minimize)
        {
            IntPtr h = IntPtr.Zero;
            string name = "this window";
            if (s.Target == "this") h = target;
            else
            {
                var wins = Matcher.Windows(s.Target, Apps.List(16));
                if (wins.Count > 0 && wins[0].Score >= 0.85 && (wins.Count == 1 || wins[0].Window.Name != wins[1].Window.Name || wins[0].Score - wins[1].Score >= 0.05))
                { h = wins[0].Window.Hwnd; name = wins[0].Window.Name; }
            }
            if (h == IntPtr.Zero)
            {
                ui.Log("✗ I'm not sure which window to " + (minimize ? "minimize" : "close") + ", so I left everything alone.");
                return;
            }
            if (minimize) Native.ShowWindow(h, 6);
            else PostMessage(h, 0x0010, IntPtr.Zero, IntPtr.Zero);          // WM_CLOSE: unsaved work still asks to save
            ui.Log("✓ " + (minimize ? "Minimized " : "Closed ") + name);
            Say(minimize ? "Minimized" : "Closed");
        }

        void TypeText(Step s, int my, Action next)
        {
            Action doType = delegate
            {
                ui.Close_();
                IntPtr h = target;
                var t = new FormsTimer { Interval = 180 };
                t.Tick += delegate
                {
                    t.Stop(); t.Dispose();
                    if (h != IntPtr.Zero) { Apps.SwitchTo(h); }
                    var t2 = new FormsTimer { Interval = 160 };
                    t2.Tick += delegate
                    {
                        t2.Stop(); t2.Dispose();
                        try { SendKeys.SendWait(Escape(s.Query) + (s.Engine == "enter" ? "{ENTER}" : "")); } catch { }
                        next();
                    };
                    t2.Start();
                };
                t.Start();
            };
            if (s.Target.Length > 0)
            {
                var sw = new Step { Kind = Kind.Switch, Target = s.Target, Raw = "switch to " + s.Target };
                SwitchTo(sw, my, doType);
            }
            else doType();
        }

        static string Escape(string text)
        {
            var sb = new StringBuilder();
            foreach (char c in text)
            {
                if ("+^%~(){}[]".IndexOf(c) >= 0) sb.Append('{').Append(c).Append('}');
                else sb.Append(c);
            }
            return sb.ToString();
        }

        void Status(Step s)
        {
            string msg;
            if (s.Target == "battery")
            {
                var p = PowerInfo.Read();
                msg = p.HasBattery ? "Battery is at " + p.Percent + "%" + (p.Charging ? " and charging" : p.OnAC ? ", plugged in" : p.SecondsLeft > 0 ? ", about " + Fmt.Duration(p.SecondsLeft) + " left" : "") + "." : "You're on mains power (no battery).";
            }
            else if (s.Target == "cpu")
            {
                float m; double used, total;
                MemInfo.Read(out m, out used, out total);
                msg = "CPU is at " + (int)Math.Max(0, app.Cpu.Value) + "%, memory " + (int)m + "% (" + used.ToString("0.0") + " of " + total.ToString("0.0") + " GB).";
            }
            else if (s.Target == "time") msg = "It's " + DateTime.Now.ToString("h:mm tt") + ".";
            else msg = "Today is " + DateTime.Now.ToString("dddd, d MMMM yyyy") + ".";
            ui.ShowReply(msg);
            bodyHasReply = false;
            Say(msg);
        }

        // ------------------------------------------------------------------ smart lane
        void AskSmart(string question, int my, Action next)
        {
            if (!SmartReady) { ui.Log("✗ The smart AI isn't set up yet (right-click Pip → Settings → AI & voice setup)."); next(); return; }
            string prompt = question;
            if (Regex.IsMatch(question, @"\b(this|that|it|these|selected|selection|highlighted|the text|my text)\b") &&
                Regex.IsMatch(question, @"^(summari[sz]e|explain|translate|rewrite|re-write|fix|improve|shorten|proofread|simplify|paraphrase|reply|respond|answer|what does|what is|check|correct|make)"))
            {
                string sel = GrabSelection();
                if (sel.Length > 0) { prompt = question + "\n\nThe text (selected by the user):\n\"\"\"\n" + (sel.Length > 6000 ? sel.Substring(0, 6000) : sel) + "\n\"\"\""; ui.Log("Using the text you selected (" + sel.Length + " characters)."); }
            }
            var past = new List<KeyValuePair<string, string>>(history);
            ui.SetState("THINKING…", Theme.Purple, true);
            app.Mascot.Brain.Thinking = true;
            string sb = Cfg.SmartBase, sk = Cfg.SmartKey, sm = Cfg.SmartModel;
            string fb = Cfg.FastBase, fk = FastKey(), fm = Cfg.FastModel;
            bool fastOk = FastReady;
            const string sys = "You are Pip, a friendly assistant living on the user's Windows taskbar. Answer clearly and briefly (under 120 words) unless they ask for detail. Plain text, no markdown headings.";
            ThreadPool.QueueUserWorkItem(delegate
            {
                string answer = null, err = null, note = null;
                try { answer = Ai.Chat(sb, sk, sm, sys, past, prompt, 900, false, 90000); }
                catch (AiException ex)
                {
                    err = ex.Message;
                    if (fastOk)
                    {
                        try { answer = Ai.Chat(fb, fk, fm, sys, past, prompt, 600, false, 30000); note = "(" + ex.Message + " Answered with the fast model instead.)"; err = null; }
                        catch (Exception ex2) { err += " / " + ex2.Message; }
                    }
                }
                catch (Exception ex) { err = ex.Message; }
                app.Ui(delegate
                {
                    app.Mascot.Brain.Thinking = false;
                    if (my != session) return;
                    if (err != null) { ui.Log("✗ " + err); next(); return; }
                    ui.SetState("PIP", Theme.Accent, false);
                    ui.ShowReply(string.IsNullOrWhiteSpace(answer) ? "(no answer)" : answer + (note != null ? "\r\n\r\n" + note : ""));
                    bodyHasReply = true;
                    string a = answer ?? "";
                    ui.SetButtons(
                        new KeyValuePair<string, Action>("Copy", delegate { try { Clipboard.SetText(a); } catch { } }),
                        new KeyValuePair<string, Action>("Claude", delegate { Shell(Matcher.AiUrl("claude", question)); }),
                        new KeyValuePair<string, Action>("ChatGPT", delegate { Shell(Matcher.AiUrl("chatgpt", question)); }),
                        new KeyValuePair<string, Action>("Gemini", delegate { try { Clipboard.SetText(question); } catch { } Shell(Matcher.AiUrl("gemini", question)); }),
                        new KeyValuePair<string, Action>("Close", delegate { ui.Close_(); }));
                    history.Add(new KeyValuePair<string, string>(prompt, a));
                    while (history.Count > 5) history.RemoveAt(0);
                    History("answer", FirstSentence(a));
                    Say(FirstSentence(a));
                    ui.HideAfter(0);
                    ui.AllowFollowUp();
                    next();
                });
            });
        }

        static string FirstSentence(string s)
        {
            var m = Regex.Match(s, @"^(.{10,220}?[.!?])(\s|$)");
            return m.Success ? m.Groups[1].Value : (s.Length > 200 ? s.Substring(0, 200) : s);
        }

        void Agent(Step s, Action next)
        {
            string which = s.Engine.Length > 0 ? s.Engine : Cfg.AgentDefault;
            if (which == "hermes" || which == "claude") { RunAgent(which, s.Query); next(); return; }
            ui.Log("Which agent should do this?\r\n“" + s.Query + "”");
            bodyHasReply = true;
            ui.SetButtons(
                new KeyValuePair<string, Action>("Hermes", delegate { ui.SetButtons(); RunAgent("hermes", s.Query); }),
                new KeyValuePair<string, Action>("Claude Code", delegate { ui.SetButtons(); RunAgent("claude", s.Query); }),
                new KeyValuePair<string, Action>("Cancel", delegate { ui.Close_(); }));
            ui.HideAfter(0);
            next();
        }

        void RunAgent(string which, string task)
        {
            string tpl = which == "hermes" ? Cfg.HermesCmd : Cfg.ClaudeCmd;
            string safe = task.Replace("`", "``").Replace("\"", "`\"").Replace("$", "`$");
            string cmd = tpl.Replace("{task}", safe);
            string title = which == "hermes" ? "Pip → Hermes" : "Pip → Claude Code";
            string ps = "$host.UI.RawUI.WindowTitle = '" + title + "'; " + cmd;
            string enc = Convert.ToBase64String(Encoding.Unicode.GetBytes(ps));
            string dir = Cfg.AgentDir.Length > 0 && Directory.Exists(Cfg.AgentDir) ? Cfg.AgentDir : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            bool ok = false;
            try
            {
                var psi = new ProcessStartInfo("wt.exe", "-d \"" + dir + "\" powershell.exe -NoExit -EncodedCommand " + enc) { UseShellExecute = true };
                Process.Start(psi);
                ok = true;
            }
            catch { }
            if (!ok)
            {
                try
                {
                    Process.Start(new ProcessStartInfo("powershell.exe", "-NoExit -EncodedCommand " + enc) { UseShellExecute = true, WorkingDirectory = dir });
                    ok = true;
                }
                catch (Exception ex) { ui.Log("✗ Couldn't start a terminal: " + ex.Message); }
            }
            if (ok)
            {
                string nm = which == "hermes" ? "Hermes" : "Claude Code";
                ui.Log("✓ Handed to " + nm + " in a new terminal.");
                Say("Handing it to " + nm);
                ui.HideAfter(3000);
            }
        }

        // ================================================================== todo voice handlers

        // Fuzzy-match a spoken todo name against all current todos; returns best match above threshold.
        static TodoItem FuzzyTodo(string spoken, System.Collections.Generic.List<TodoItem> todos)
        {
            string t = Txt.Norm(spoken);
            TodoItem best = null;
            double bestSc = 0.40;
            foreach (var it in todos)
            {
                double sc = Txt.Score(t, Txt.Norm(it.Text));
                if (sc > bestSc) { bestSc = sc; best = it; }
            }
            return best;
        }

        void TodoListCmd(Action next)
        {
            var todos = app.AllTodos();
            if (todos.Count == 0) { ui.ShowReply("No to-dos right now â€” you're all clear!"); bodyHasReply = true; ui.HideAfter(0); next(); return; }
            var sb = new System.Text.StringBuilder();
            foreach (var it in todos)
            {
                string prefix = it.Checked ? "[DONE] " : "[ ] ";
                string when = it.Due.HasValue
                    ? "  -- " + (it.Left.TotalSeconds < 0 ? "LATE (" + it.Badge + ")" : (it.AllDay ? it.Due.Value.Date.ToString("ddd d MMM") : it.Due.Value.ToString("ddd d MMM HH:mm")))
                    : "";
                sb.AppendLine(prefix + it.Text + when);
            }
            ui.ShowReply(sb.ToString().TrimEnd());
            bodyHasReply = true;
            ui.HideAfter(0);
            next();
        }

        void TodoCheckCmd(Step s, Action next)
        {
            var todos = app.AllTodos();
            var it = FuzzyTodo(s.Target, todos);
            if (it == null) { ui.Log("x I couldn't find a to-do matching '" + s.Target + "'."); next(); return; }
            app.ToggleTodo(it);
            ui.Log((it.Checked ? "+ Checked off" : "o Unchecked") + " '" + it.Text + "'");
            Say(it.Checked ? "Done" : "Unchecked");
            next();
        }

        void TodoDeleteCmd(Step s, Action next)
        {
            var todos = app.AllTodos();
            var it = FuzzyTodo(s.Target, todos);
            if (it == null) { ui.Log("x I couldn't find a to-do matching '" + s.Target + "'."); next(); return; }
            if (it.Local) app.DeleteReminder(it);
            else app.DeleteNotionTodo(it);
            ui.Log("+ Deleted '" + it.Text + "'");
            Say("Deleted");
            next();
        }

        void TodoRescheduleCmd(Step s, Action next)
        {
            var todos = app.AllTodos();
            var it = FuzzyTodo(s.Target, todos);
            if (it == null) { ui.Log("x I couldn't find a to-do matching '" + s.Target + "'."); next(); return; }
            app.UpdateTodoDue(it, s.Due, s.AllDay);
            string when = s.Due.HasValue ? (s.AllDay ? s.Due.Value.Date.ToString("ddd d MMM") : s.Due.Value.ToString("ddd d MMM, HH:mm")) : "(no time set)";
            ui.Log("+ Rescheduled '" + it.Text + "' -> " + when);
            Say("Rescheduled");
            next();
        }

        void TodoEditCmd(Step s, Action next)
        {
            var todos = app.AllTodos();
            var it = FuzzyTodo(s.Target, todos);
            if (it == null) { ui.Log("x I couldn't find a to-do matching '" + s.Target + "'."); next(); return; }
            string newText = s.Query.Length > 0 ? s.Query : s.Target;
            string oldText = it.Text;
            app.UpdateTodoText(it, newText);
            ui.Log("+ Renamed '" + oldText + "' -> '" + newText + "'");
            Say("Renamed");
            next();
        }

        // ------------------------------------------------------------------ unknown -> fast AI router
        void Classify(Step s, int my, Action next)
        {
            if (!FastReady)
            {
                if (SmartReady) { AskSmart(s.Query, my, next); return; }
                ui.Log("✗ I didn't understand “" + s.Query + "”. Set up the AI lanes so I can figure out commands like this.");
                next();
                return;
            }
            ui.SetState("THINKING…", Theme.Purple, true);
            var near = new List<string>();
            foreach (string w in s.Query.Split(' '))
                if (w.Length >= 3) foreach (var c in Matcher.Apps(w, Index)) { if (c.Score >= 0.7 && !near.Contains(c.Name)) near.Add(c.Name); if (near.Count >= 12) break; }
            string user = "Command: \"" + s.Query + "\"\nSome installed apps: " + (near.Count > 0 ? string.Join(", ", near.ToArray()) : "(none matched)");
            const string sys = "You route commands for a Windows desktop assistant. Speech recognition may mishear words. Reply with JSON only: " +
                "{\"intent\":\"open|switch|close|search|play|type|ask|agent|remind|none\",\"target\":\"app or website name, or empty\",\"query\":\"text, or empty\",\"engine\":\"youtube|google|spotify|amazon|github|maps or empty\"}. " +
                "Use ask for questions or writing requests, agent for multi-step jobs on the computer (files, code, organising, research), open for apps/sites, search for web searches, play for music/videos.";
            string fb = Cfg.FastBase, fk = FastKey(), fm = Cfg.FastModel;
            ThreadPool.QueueUserWorkItem(delegate
            {
                Dictionary<string, object> r = null;
                try { r = Json.Parse(Ai.Chat(fb, fk, fm, sys, user, 120, true, 8000)) as Dictionary<string, object>; } catch { }
                app.Ui(delegate
                {
                    if (my != session) return;
                    ui.SetState("ON IT", Theme.Accent, false);
                    string intent = Json.Get(r, "intent") as string ?? "ask";
                    string tgt = Json.Get(r, "target") as string ?? "", q = Json.Get(r, "query") as string ?? "", eng = Json.Get(r, "engine") as string ?? "";
                    Step n = new Step { Raw = s.Raw, Target = tgt, Query = q.Length > 0 ? q : s.Query, Engine = eng };
                    switch (intent)
                    {
                        case "open": n.Kind = Kind.Open; break;
                        case "switch": n.Kind = Kind.Switch; break;
                        case "close": n.Kind = Kind.Close; break;
                        case "search": n.Kind = Kind.Search; if (n.Engine.Length == 0) n.Engine = "google"; break;
                        case "play": n.Kind = Kind.Search; if (n.Engine.Length == 0) n.Engine = "youtube"; break;
                        case "type": n.Kind = Kind.Type; break;
                        case "agent": n.Kind = Kind.Agent; n.Engine = ""; break;
                        case "remind": n.Kind = Kind.Remind; Parser.ParseWhen(n.Query, n); break;
                        case "none": n.Kind = Kind.Ask; n.Query = s.Query; break;
                        default: n.Kind = Kind.Ask; n.Query = s.Query; break;
                    }
                    if ((n.Kind == Kind.Open || n.Kind == Kind.Switch || n.Kind == Kind.Close) && n.Target.Length == 0) { n.Kind = Kind.Ask; n.Query = s.Query; }
                    Execute(n, my, next);
                });
            });
        }

        // Copies whatever is selected in the app you were using, then puts your clipboard back.
        string GrabSelection()
        {
            if (target == IntPtr.Zero) return "";
            string old = null, got = "";
            try { if (Clipboard.ContainsText()) old = Clipboard.GetText(); Clipboard.Clear(); } catch { }
            try
            {
                Apps.SwitchTo(target);
                Pause(150);
                SendKeys.SendWait("^c");
                Pause(250);
                if (Clipboard.ContainsText()) got = Clipboard.GetText();
            }
            catch { }
            try { if (old != null) Clipboard.SetText(old); } catch { }
            if (ui.Visible) ui.Activate();
            return got.Trim();
        }

        static void Pause(int ms)
        {
            var until = DateTime.Now.AddMilliseconds(ms);
            while (DateTime.Now < until) { Application.DoEvents(); Thread.Sleep(15); }
        }

        void Learn(string said, Cand c)
        {
            if (c == null || c.App == null) return;
            learned[Matcher.Canon(said)] = c.App.Name;
            try
            {
                var sb = new StringBuilder();
                foreach (var kv in learned) sb.Append(kv.Key).Append('\t').Append(kv.Value).Append("\r\n");
                File.WriteAllText(LearnedFile, sb.ToString());
            }
            catch { }
        }

        void LoadLearned()
        {
            try
            {
                if (!File.Exists(LearnedFile)) return;
                foreach (string line in File.ReadAllLines(LearnedFile))
                {
                    string[] p = line.Split('\t');
                    if (p.Length == 2 && p[0].Length > 0) learned[p[0]] = p[1];
                }
            }
            catch { }
        }

        public void ForgetLearned() { learned.Clear(); try { File.Delete(LearnedFile); } catch { } }

        public static Settings LogCfg;           // v5.1: lets the static logger mirror commands into the Obsidian daily note

        static readonly HashSet<string> DailyKinds = new HashSet<string> { "heard", "typed", "workspace", "call", "cowork", "recall", "plan", "winddown", "localask", "qa" };

        static void History(string kind, string text)
        {
            if (LogCfg != null && DailyKinds.Contains(kind))
            {
                Settings c = LogCfg;
                string k = kind, t = text;
                ThreadPool.QueueUserWorkItem(delegate { DailyLog.Add(c, k == "heard" ? "said" : k, t); });
            }
            try
            {
                Directory.CreateDirectory(Settings.Dir);
                File.AppendAllText(HistoryFile, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  [" + kind + "]  " + text.Replace("\r", " ").Replace("\n", " ") + "\r\n");
                var fi = new FileInfo(HistoryFile);
                if (fi.Length > 400000)
                {
                    string[] lines = File.ReadAllLines(HistoryFile);
                    var keep = new string[lines.Length / 2];
                    Array.Copy(lines, lines.Length - keep.Length, keep, 0, keep.Length);
                    File.WriteAllLines(HistoryFile, keep);
                }
            }
            catch { }
        }

        public void Preview(string text) { speaker.Say(text, delegate (string err) { app.Ui(delegate { app.Say(err, 5000); }); }); }

        public void Dispose()
        {
            if (hook != null) hook.Stop();                 // never leave a keyboard hook or a held Caps Lock behind
            StopWisprMaxHold();
            if (wisprHolding) { Key(0x14, true); wisprHolding = false; }
            if (idle != null) idle.Dispose();
            mic.Dispose();
            if (keys != null) keys.Dispose();
            if (Voice != null) Voice.Dispose();
        }
    }

    // Low-level keyboard hook that lives only while Ctrl+M is held: reports the physical key-up of one key
    // and swallows that key's auto-repeat. Installed on demand, removed on release.
    sealed class KeyHook
    {
        delegate IntPtr Proc(int code, IntPtr w, IntPtr l);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr SetWindowsHookEx(int id, Proc fn, IntPtr mod, uint thread);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr h);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr h, int code, IntPtr w, IntPtr l);
        [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern IntPtr GetModuleHandle(string name);
        readonly Proc proc;
        IntPtr h;
        int vk;
        Action up;
        public bool Active { get { return h != IntPtr.Zero; } }
        public KeyHook() { proc = Callback; }

        public void Start(int key, Action onUp)
        {
            Stop();
            vk = key; up = onUp;
            h = SetWindowsHookEx(13, proc, GetModuleHandle(null), 0);
        }

        public void Stop() { if (h != IntPtr.Zero) { UnhookWindowsHookEx(h); h = IntPtr.Zero; } }

        IntPtr Callback(int code, IntPtr w, IntPtr l)
        {
            if (code >= 0 && System.Runtime.InteropServices.Marshal.ReadInt32(l) == vk)
            {
                int flags = System.Runtime.InteropServices.Marshal.ReadInt32(l, 8);
                bool injected = (flags & 0x10) != 0;
                int msg = w.ToInt32();
                if (!injected)
                {
                    if (msg == 0x101 || msg == 0x105) { var a = up; if (a != null) a(); return (IntPtr)1; }
                    if (msg == 0x100 || msg == 0x104) return (IntPtr)1;            // auto-repeat while held
                }
            }
            return CallNextHookEx(h, code, w, l);
        }
    }
}
