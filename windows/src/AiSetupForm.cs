using System;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;

namespace DeskPip
{
    // One dialog for the AI lanes, voice and agents.
    sealed class AiSetupForm : Form
    {
        readonly App app;
        readonly Func<float, int> S;
        readonly ComboBox fastProv, smartProv, voiceKey, typeKey, agentDef, accuracy, style, winVoice, gemVoice, liveEngine;
        readonly TextBox fastBase, fastKey, fastModel, smartBase, smartKey, smartModel, groqKey, hermes, claude, dir, gemKey, dgKey, openRouterKey, openRouterModel, nvidiaNimKey, nvidiaNimModel, groqChatModel, geminiChatModel;
        readonly CheckBox voiceOn, wake, speak, whisper, instant, cleanup;
        readonly ComboBox dictKey;
        readonly Label fastStatus, smartStatus, fastHint, smartHint;
        int y;

        public AiSetupForm(App app, float k)
        {
            this.app = app;
            S = v => (int)Math.Round(v * k);
            Text = "DeskPip · AI & voice setup";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            TopMost = true;
            Font = new Font("Segoe UI", 9f);
            AutoScaleMode = AutoScaleMode.None;
            ClientSize = new Size(S(580), S(940));
            AutoScroll = true;
            Settings c = app.Cfg;
            y = S(14);

            Head("Fast lane — instant decisions (picks the right app when unsure, routes odd commands)");
            fastProv = Providers(); fastBase = new TextBox(); fastKey = Pw(); fastModel = new TextBox(); fastHint = Hint(); fastStatus = Status();
            Lane(fastProv, fastBase, fastKey, fastModel, fastHint, fastStatus, true);
            SelectProv(fastProv, c.FastBase); fastBase.Text = c.FastBase; fastKey.Text = c.FastKey; fastModel.Text = c.FastModel;

            Head("Smart lane — questions, writing, summaries (Nemotron etc.)");
            smartProv = Providers(); smartBase = new TextBox(); smartKey = Pw(); smartModel = new TextBox(); smartHint = Hint(); smartStatus = Status();
            Lane(smartProv, smartBase, smartKey, smartModel, smartHint, smartStatus, false);
            SelectProv(smartProv, c.SmartBase); smartBase.Text = c.SmartBase; smartKey.Text = c.SmartKey; smartModel.Text = c.SmartModel;

            Head("Voice");
            Lbl("Voice input", S(16));
            voiceProv = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
            voiceProv.Items.AddRange(new object[] { "Wispr Flow (Pip presses Caps Lock for you)", "Groq Whisper / Gemini Live (Pip's own mic)" });
            voiceProv.SelectedIndex = c.VoiceProvider == "wisprf" ? 0 : 1;
            Place(voiceProv, S(170), S(360));
            y += S(30);
            voiceOn = Check("Voice commands on", c.Voice, S(16));
            wake = Check("Wake word “Hey Pip” (always listening, small CPU cost)", c.WakeWord, S(200));
            y += S(26);
            speak = Check("Speak short replies", false, S(16));
            speak.Visible = false;
            whisper = Check("Use Groq Whisper for full sentences (more accurate)", c.UseWhisper, S(200));
            y += S(28);
            Lbl("Groq key (for Whisper)", S(16));
            groqKey = Pw(); groqKey.Text = c.GroqKey; Place(groqKey, S(170), S(360));
            y += S(30);
            Lbl("Talk shortcut", S(16));
            voiceKey = Keys_(c.VoiceHotkey, "Ctrl+M", "Ctrl+Alt+Space", "Ctrl+Shift+Space", "Ctrl+Alt+V", "Win+Alt+Space", "Ctrl+Alt+F9");
            Place(voiceKey, S(170), S(140));
            Lbl("Type shortcut", S(320));
            typeKey = Keys_(c.TypeHotkey, "Ctrl+Alt+K", "Ctrl+Alt+P", "Ctrl+Shift+K", "Ctrl+Alt+Enter", "Ctrl+Alt+F10");
            Place(typeKey, S(410), S(120));
            y += S(34);
            Lbl("Listening accuracy", S(16));
            accuracy = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
            accuracy.Items.AddRange(new object[] { "Offline only (Windows recognizer, least accurate)", "Whisper turbo (fast, accurate)", "Whisper large-v3 (most accurate, recommended)" });
            accuracy.SelectedIndex = c.VoiceAccuracy == "fast" ? 0 : c.VoiceAccuracy == "accurate" ? 2 : 1;
            Place(accuracy, S(170), S(280));
            var train = new Button { Text = "Train Windows" };
            train.Click += delegate { try { System.Diagnostics.Process.Start("control.exe", "/name Microsoft.SpeechRecognition"); } catch { } };
            Place(train, S(456), S(104));
            y += S(32);
            Lbl("Live hearing", S(16));
            liveEngine = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
            liveEngine.Items.AddRange(new object[] { "Gemini Live (free, acts before you finish)", "Deepgram Nova-3 ($200 free credit)", "Off (Whisper after you stop)" });
            liveEngine.SelectedIndex = c.LiveEngine == "deepgram" ? 1 : c.LiveEngine == "off" ? 2 : 0;
            Place(liveEngine, S(170), S(280));
            y += S(30);
            Lbl("Deepgram key", S(16));
            dgKey = Pw(); dgKey.Text = c.DeepgramKey; Place(dgKey, S(170), S(280));
            var lnote = new Label { Text = "Gemini Live uses the Gemini key below.", AutoSize = false, ForeColor = Color.DimGray };
            Place(lnote, S(456), S(110)); lnote.Height = S(30);
            y += S(30);
            instant = Check("Without live hearing: let Windows open very clear app names instantly", c.InstantOpen, S(16));
            y += S(26);
            Lbl("Dictate shortcut", S(16));
            dictKey = Keys_(c.DictateHotkey, "Ctrl+Alt+D", "Ctrl+Shift+D", "Ctrl+Alt+F11", "Win+Alt+D");
            Place(dictKey, S(170), S(140));
            cleanup = Check("Tidy dictated text with the fast AI", c.DictateCleanup, S(320));
            y += S(36);

            Head("Gemini key (Pip's spoken voice is turned off)");
            Lbl("Voice style", S(16));
            style = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
            style.Items.AddRange(Speaker.StyleNames);
            style.SelectedIndex = Math.Max(0, Array.IndexOf(Speaker.Styles, c.VoiceStyle));
            Place(style, S(170), S(280));
            var preview = new Button { Text = "Preview" };
            Place(preview, S(456), S(104));
            y += S(30);
            Lbl("Windows voice", S(16));
            winVoice = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
            winVoice.Items.Add("(automatic)");
            foreach (string v in Speaker.WindowsVoices()) winVoice.Items.Add(v);
            winVoice.SelectedItem = c.WindowsVoice.Length > 0 && winVoice.Items.Contains(c.WindowsVoice) ? (object)c.WindowsVoice : "(automatic)";
            Place(winVoice, S(170), S(280));
            y += S(30);
            Lbl("Gemini voice", S(16));
            gemVoice = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
            gemVoice.Items.AddRange(Speaker.GeminiVoices);
            gemVoice.SelectedItem = Array.IndexOf(Speaker.GeminiVoices, c.GeminiVoice) >= 0 ? c.GeminiVoice : "Puck";
            Place(gemVoice, S(170), S(140));
            Lbl("Key", S(320));
            gemKey = Pw(); gemKey.Text = c.GeminiKey; Place(gemKey, S(350), S(210));
            y += S(28);
            var vnote = new Label { Text = "Gemini key: aistudio.google.com \u2192 Get API key (free). Puck = upbeat, Fenrir = excitable, Leda = youthful. Clips are cached, so repeated phrases cost nothing.", AutoSize = false, ForeColor = Color.DimGray };
            Place(vnote, S(16), S(540)); vnote.Height = S(34);
            y += S(40);
            style.Enabled = winVoice.Enabled = gemVoice.Enabled = false;
            preview.Visible = false;
            vnote.Text = "Gemini key: aistudio.google.com → Get API key (free). It is used for live hearing and Q&A. Pip does not speak.";
            preview.Click += delegate
            {
                var tmp = new Settings();
                tmp.VoiceStyle = Speaker.Styles[Math.Max(0, style.SelectedIndex)];
                tmp.WindowsVoice = winVoice.SelectedIndex > 0 ? (string)winVoice.SelectedItem : "";
                tmp.GeminiVoice = (string)gemVoice.SelectedItem ?? "Puck";
                tmp.GeminiKey = gemKey.Text.Trim();
                tmp.GeminiTtsModel = app.Cfg.GeminiTtsModel;
                new Speaker(() => tmp).Say("Hi! I'm Pip. Opening Spotify for you, and your math assignment is due in two days.",
                    delegate (string err) { try { BeginInvoke((Action)delegate { MessageBox.Show(this, err, "Pip's voice"); }); } catch { } });
            };

Head("Smart Q&A fallback chain (Groq -> Gemini -> OpenRouter -> Nvidia NIM -> Local)");
            var qnote = new Label
            {
                Text = "When you ask Pip questions (or about your screen), Pip tries Groq first, then Gemini (key above), then OpenRouter, then Nvidia NIM. Leave optional keys empty to skip them.",
                AutoSize = false,
                ForeColor = Color.DimGray
            };
            Place(qnote, S(16), S(540)); qnote.Height = S(32);
            y += S(34);

            Lbl("Groq model", S(16));
            groqChatModel = new TextBox { Text = c.GroqChatModel }; Place(groqChatModel, S(170), S(360));
            y += S(28);

            Lbl("Gemini model", S(16));
            geminiChatModel = new TextBox { Text = c.GeminiChatModel }; Place(geminiChatModel, S(170), S(360));
            y += S(28);

            Lbl("OpenRouter key", S(16));
            openRouterKey = Pw(); openRouterKey.Text = c.OpenRouterKey; Place(openRouterKey, S(170), S(360));
            y += S(28);

            Lbl("OpenRouter model", S(16));
            openRouterModel = new TextBox { Text = c.OpenRouterModel }; Place(openRouterModel, S(170), S(360));
            y += S(28);

            Lbl("Nvidia NIM key", S(16));
            nvidiaNimKey = Pw(); nvidiaNimKey.Text = c.NvidiaNimKey; Place(nvidiaNimKey, S(170), S(360));
            y += S(28);

            Lbl("Nvidia NIM model", S(16));
            nvidiaNimModel = new TextBox { Text = c.NvidiaNimModel }; Place(nvidiaNimModel, S(170), S(360));
            y += S(34);

            Head("Agents for bigger jobs");
            Lbl("Use", S(16));
            agentDef = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
            agentDef.Items.AddRange(new object[] { "Ask me each time", "Hermes Agent", "Claude Code" });
            agentDef.SelectedIndex = c.AgentDefault == "hermes" ? 1 : c.AgentDefault == "claude" ? 2 : 0;
            Place(agentDef, S(170), S(200));
            y += S(30);
            Lbl("Hermes command", S(16));
            hermes = new TextBox { Text = c.HermesCmd }; Place(hermes, S(170), S(360));
            y += S(28);
            Lbl("Claude Code command", S(16));
            claude = new TextBox { Text = c.ClaudeCmd }; Place(claude, S(170), S(360));
            y += S(28);
            Lbl("Working folder", S(16));
            dir = new TextBox { Text = c.AgentDir }; Place(dir, S(170), S(280));
            var browse = new Button { Text = "Browse…" };
            browse.Click += delegate { using (var f = new FolderBrowserDialog()) { if (f.ShowDialog(this) == DialogResult.OK) dir.Text = f.SelectedPath; } };
            Place(browse, S(456), S(74));
            y += S(30);
            var note = new Label { Text = "{task} is replaced with what you asked. Commands run in a new Windows Terminal (or PowerShell) window.", AutoSize = false, ForeColor = Color.DimGray };
            Place(note, S(16), S(520)); note.Height = S(40);
            y += S(40);

            var save = new Button { Text = "Save" };
            var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel };
            save.Click += delegate { Save(); Close(); };
            Place(save, S(370), S(80)); Place(cancel, S(460), S(80));
            y += S(40);
            AcceptButton = save;
            CancelButton = cancel;
            if (y + S(10) < ClientSize.Height) ClientSize = new Size(ClientSize.Width, y + S(10));
        }

        // ------------------------------------------------------------- builders
        void Head(string t)
        {
            var l = new Label { Text = t, Font = new Font("Segoe UI Semibold", 9.5f), AutoSize = false };
            Place(l, S(12), S(530)); l.Height = S(20);
            y += S(26);
        }

        void Lbl(string t, int x)
        {
            var l = new Label { Text = t, AutoSize = true };
            l.Location = new Point(x, y + S(3));
            Controls.Add(l);
        }

        Label Hint() { return new Label { AutoSize = false, ForeColor = Color.DimGray }; }
        Label Status() { return new Label { AutoSize = false, ForeColor = Color.DimGray }; }
        TextBox Pw() { return new TextBox { UseSystemPasswordChar = true }; }

        CheckBox Check(string t, bool v, int x)
        {
            var c = new CheckBox { Text = t, Checked = v, AutoSize = true };
            c.Location = new Point(x, y);
            Controls.Add(c);
            return c;
        }

        void Place(Control c, int x, int w)
        {
            c.Location = new Point(x, y);
            c.Width = w;
            if (c is Button) c.Height = S(28);
            Controls.Add(c);
        }

        static ComboBox Providers()
        {
            var cb = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
            foreach (var p in Provider.All) cb.Items.Add(p);
            return cb;
        }

        static void SelectProv(ComboBox cb, string baseUrl) { cb.SelectedItem = Provider.Match(baseUrl); }

        ComboBox voiceProv;
        ComboBox Keys_(string current, params string[] options)
        {
            var cb = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown };
            cb.Items.AddRange(options);
            cb.Text = current;
            return cb;
        }

        void Lane(ComboBox prov, TextBox baseUrl, TextBox key, TextBox model, Label hint, Label status, bool fast)
        {
            Lbl("Provider", S(16)); Place(prov, S(90), S(210));
            Lbl("Model", S(312)); Place(model, S(360), S(180));
            y += S(30);
            Lbl("URL", S(16)); Place(baseUrl, S(90), S(210));
            Lbl("Key", S(312)); Place(key, S(360), S(180));
            y += S(28);
            Place(hint, S(16), S(424)); hint.Height = S(18);
            var test = new Button { Text = "Test" };
            Place(test, S(466), S(74));
            y += S(24);
            Place(status, S(16), S(524)); status.Height = S(30);
            y += S(36);
            bool loading = true;
            prov.SelectedIndexChanged += delegate
            {
                var p = prov.SelectedItem as Provider;
                if (p == null) return;
                hint.Text = p.KeyHint;
                if (loading) return;
                if (p.Base.Length > 0) baseUrl.Text = p.Base;
                string m = fast ? p.FastModel : p.SmartModel;
                if (m.Length > 0) model.Text = m;
            };
            HandleCreated += delegate { loading = false; var p = prov.SelectedItem as Provider; if (p != null) hint.Text = p.KeyHint; };
            test.Click += delegate
            {
                status.ForeColor = Color.DimGray;
                status.Text = "Testing…";
                string b = baseUrl.Text.Trim(), kk = key.Text.Trim(), mm = model.Text.Trim();
                if (kk.Length == 0 && b.Contains("groq.com")) kk = groqKey != null ? groqKey.Text.Trim() : "";
                var started = DateTime.Now;
                ThreadPool.QueueUserWorkItem(delegate
                {
                    string msg; bool ok;
                    try
                    {
                        string r = Ai.Chat(b, kk, mm, null, "Reply with just the word: ready", 2000, false, 60000);
                        ok = true;
                        msg = "✓ Works (" + (int)(DateTime.Now - started).TotalMilliseconds + " ms): " + (r.Length > 60 ? r.Substring(0, 60) : r);
                    }
                    catch (Exception ex) { ok = false; msg = "✗ " + ex.Message; }
                    try { BeginInvoke((Action)delegate { status.ForeColor = ok ? Color.SeaGreen : Color.Firebrick; status.Text = msg; }); } catch { }
                });
            };
        }

        void Save()
        {
            Settings c = app.Cfg;
            c.FastBase = fastBase.Text.Trim(); c.FastKey = fastKey.Text.Trim(); c.FastModel = fastModel.Text.Trim();
            c.SmartBase = smartBase.Text.Trim(); c.SmartKey = smartKey.Text.Trim(); c.SmartModel = smartModel.Text.Trim();
            c.GroqKey = groqKey.Text.Trim();
            c.VoiceProvider = voiceProv.SelectedIndex == 0 ? "wisprf" : "groq";
            c.Voice = voiceOn.Checked; c.WakeWord = wake.Checked; c.SpeakReplies = speak.Checked; c.UseWhisper = whisper.Checked;
            uint m, v;
            if (Hotkeys.Parse(voiceKey.Text, out m, out v)) c.VoiceHotkey = voiceKey.Text.Trim();
            if (Hotkeys.Parse(typeKey.Text, out m, out v)) c.TypeHotkey = typeKey.Text.Trim();
            c.AgentDefault = agentDef.SelectedIndex == 1 ? "hermes" : agentDef.SelectedIndex == 2 ? "claude" : "ask";
            if (hermes.Text.Contains("{task}")) c.HermesCmd = hermes.Text.Trim();
            if (claude.Text.Contains("{task}")) c.ClaudeCmd = claude.Text.Trim();
            c.AgentDir = dir.Text.Trim();
            c.VoiceAccuracy = accuracy.SelectedIndex == 0 ? "fast" : accuracy.SelectedIndex == 2 ? "accurate" : "balanced";
            c.InstantOpen = instant.Checked;
            c.LiveEngine = liveEngine.SelectedIndex == 1 ? "deepgram" : liveEngine.SelectedIndex == 2 ? "off" : "gemini";
            c.DeepgramKey = dgKey.Text.Trim();
            c.DictateCleanup = cleanup.Checked;
            if (Hotkeys.Parse(dictKey.Text, out m, out v)) c.DictateHotkey = dictKey.Text.Trim();
            c.VoiceStyle = Speaker.Styles[Math.Max(0, style.SelectedIndex)];
            c.WindowsVoice = winVoice.SelectedIndex > 0 ? (string)winVoice.SelectedItem : "";
            c.GeminiVoice = (string)gemVoice.SelectedItem ?? "Puck";
c.GeminiKey = gemKey.Text.Trim();
            c.GroqChatModel = groqChatModel.Text.Trim();
            c.GeminiChatModel = geminiChatModel.Text.Trim();
            c.OpenRouterKey = openRouterKey.Text.Trim();
            c.OpenRouterModel = openRouterModel.Text.Trim();
            c.NvidiaNimKey = nvidiaNimKey.Text.Trim();
            c.NvidiaNimModel = nvidiaNimModel.Text.Trim();
            c.Save();
            app.OnAiSettingsChanged();
        }
    }
}
