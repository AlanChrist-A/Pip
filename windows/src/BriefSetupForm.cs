using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;

namespace DeskPip
{
    // v5 settings: private local model (R6), resume briefing + Gmail (R2), tech news (R5), calls (R4), instant commands (R1).
    sealed class BriefSetupForm : Form
    {
        readonly App app;
        readonly Func<float, int> S;
        int y;
        readonly ComboBox model;
        readonly NumericUpDown threads;
        readonly CheckBox obsidian, daily, vsearch, hints, guard;
        readonly TextBox vault, music, distract;
        readonly CheckBox autoStart, brief, onResume, onUnlock, onStart, wa, phone, gmail, speak, news, calls, waCalls, warm;
        readonly TextBox gUser, gPass;
        readonly Label localStatus, gmailStatus;
        readonly Dictionary<string, CheckBox> feeds = new Dictionary<string, CheckBox>();

        public BriefSetupForm(App app, float k)
        {
            this.app = app;
            S = v => (int)Math.Round(v * k);
            Text = "DeskPip · Briefing, private AI & calls";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            TopMost = true;
            Font = new Font("Segoe UI", 9f);
            AutoScaleMode = AutoScaleMode.None;
            ClientSize = new Size(S(580), S(820));
            AutoScroll = true;
            Settings c = app.Cfg;
            y = S(14);

            // ---------------------------------------------------------- R6
            Head("Private AI on this PC (reads your email / screen; nothing personal leaves the laptop)");
            Lbl("Model", S(16));
            model = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown, Text = c.LocalModel };
            Place(model, S(120), S(250));
            var refresh = new Button { Text = "Refresh" };
            Place(refresh, S(380), S(72));
            var test = new Button { Text = "Test" };
            Place(test, S(458), S(72));
            y += S(32);
            Lbl("CPU threads", S(16));
            threads = new NumericUpDown { Minimum = 1, Maximum = Math.Max(2, Environment.ProcessorCount), Value = Math.Min(Math.Max(1, c.LocalThreads), Math.Max(2, Environment.ProcessorCount)) };
            Place(threads, S(120), S(60));
            autoStart = Check("Start Ollama quietly when needed", c.LocalAutoStart, S(200));
            y += S(30);
            localStatus = Note("Lighter = faster. Suggested: qwen3.5:2b-q4_K_M (1.9 GB). Others: qwen3:1.7b (1.4 GB), qwen3.5:0.8b-q8_0 (1 GB). " +
                "Get one with: ollama pull <name>. The model is loaded only while working and unloaded right after.", 46);
            refresh.Click += delegate { FillModels(); };
            test.Click += delegate { TestLocal(); };

            // ---------------------------------------------------------- v5.1 Obsidian brain
            Head("Your Obsidian brain (Pip writes only inside the vault's Pip folder)");
            obsidian = Check("Use Obsidian", c.Obsidian, S(16));
            daily = Check("Daily log of commands & app time", c.DailyLog, S(130));
            y += S(26);
            vsearch = Check("Smart search of the whole vault (local embeddings)", c.VaultSearch, S(16));
            hints = Check("Suggest my usual workspaces", c.RoutineHints, S(340));
            y += S(28);
            Lbl("Vault folder", S(16));
            vault = new TextBox { Text = c.VaultPath.Length > 0 ? c.VaultPath : (Vault.Detect() ?? "") };
            Place(vault, S(120), S(330));
            var vb = new Button { Text = "Browse…" };
            vb.Click += delegate { using (var f = new FolderBrowserDialog { SelectedPath = vault.Text }) { if (f.ShowDialog(this) == DialogResult.OK) vault.Text = f.SelectedPath; } };
            Place(vb, S(458), S(72));
            y += S(32);
            Note("Search model: " + c.EmbedModel + " (get it once: ollama pull " + c.EmbedModel + "). Notes: “Pip, remember …” / “what did I say about …?”.", 30);

            Head("Focus guard (during a focus timer or a work workspace)");
            guard = Check("Nudge me for distracting sites and non-focus music", c.Guard, S(16));
            y += S(28);
            Lbl("Distracting", S(16));
            distract = new TextBox { Text = c.Distractions };
            Place(distract, S(120), S(410));
            y += S(28);
            Lbl("Focus music", S(16));
            music = new TextBox { Text = c.FocusMusic };
            Place(music, S(120), S(410));
            y += S(30);
            Note("Comma-separated words. Say “this song is fine” to allow what's playing.", 20);

            // ---------------------------------------------------------- R1
            Head("Instant commands");
            warm = Check("Keep live hearing connected for a minute after a command (faster follow-ups)", c.LiveWarm, S(16));
            y += S(30);

            // ---------------------------------------------------------- R2
            Head("Welcome-back briefing");
            brief = Check("Brief me automatically", c.Briefing, S(16));
            speak = Check("Also say a one-line summary", false, S(250));
            speak.Visible = false;
            y += S(26);
            onResume = Check("After sleep (lid open)", c.BriefOnResume, S(16));
            onUnlock = Check("After unlocking", c.BriefOnUnlock, S(190));
            onStart = Check("When Pip starts", c.BriefOnStart, S(340));
            y += S(26);
            wa = Check("WhatsApp senders", c.BriefWhatsApp, S(16));
            phone = Check("Phone Link texts and calls", c.BriefPhone, S(190));
            gmail = Check("Gmail", c.BriefGmail, S(400));
            y += S(28);
            Note("WhatsApp and phone: only who messaged and how many, read from Windows' own notification list (messages that popped up while the PC was on).", 34);

            Lbl("Gmail address", S(16));
            gUser = new TextBox { Text = c.GmailUser };
            Place(gUser, S(120), S(260));
            y += S(28);
            Lbl("App password", S(16));
            gPass = new TextBox { Text = c.GmailPassword, UseSystemPasswordChar = true };
            Place(gPass, S(120), S(180));
            var how = new Button { Text = "Get one…" };
            how.Click += delegate { Open("https://myaccount.google.com/apppasswords"); };
            Place(how, S(308), S(80));
            var gtest = new Button { Text = "Test" };
            Place(gtest, S(394), S(72));
            y += S(32);
            gmailStatus = Note("Needs 2-Step Verification on your Google account. Pip only reads (never marks as read, moves or deletes). " +
                "The password is encrypted for your Windows account.", 34);
            gtest.Click += delegate { TestGmail(); };

            // ---------------------------------------------------------- R5
            Head("Tech news (once a day with the briefing, or say “what's new in tech?”)");
            news = Check("Include tech news", c.News, S(16));
            y += S(26);
            string on = "," + c.NewsSources + ",";
            Feed("hn", "Hacker News", S(16), on); Feed("techmeme", "Techmeme", S(150), on); Feed("verge", "The Verge", S(270), on);
            y += S(24);
            Feed("bleeping", "BleepingComputer", S(16), on); Feed("ars", "Ars Technica", S(150), on); Feed("reddit", "Reddit r/technology", S(270), on);
            y += S(30);

            // ---------------------------------------------------------- R4
            Head("Calls (Phone Link)");
            calls = Check("Show Pip's own popup for incoming calls (Answer / Reject / Ignore)", c.Calls, S(16));
            y += S(24);
            waCalls = Check("Also WhatsApp Desktop calls (experimental)", c.WhatsAppCalls, S(16));
            y += S(28);
            Note("For a silent laptop, turn off Phone Link's sound and banner in Windows: Settings → System → Notifications → Phone Link. " +
                "Keep “Show notifications in notification center” on so Pip can see calls. For “call Mom”, set Phone Link as the default app for TEL links and add numbers to contacts.txt.", 50);
            var nset = new Button { Text = "Notification settings" };
            nset.Click += delegate { Open("ms-settings:notifications"); };
            Place(nset, S(16), S(150));
            var dapps = new Button { Text = "Default apps" };
            dapps.Click += delegate { Open("ms-settings:defaultapps"); };
            Place(dapps, S(172), S(110));
            var cts = new Button { Text = "Edit contacts" };
            cts.Click += delegate { Assistant.OpenContacts(); };
            Place(cts, S(288), S(110));
            y += S(40);

            var save = new Button { Text = "Save" };
            var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel };
            save.Click += delegate { Save(); Close(); };
            Place(save, S(370), S(80)); Place(cancel, S(460), S(80));
            y += S(40);
            AcceptButton = save;
            CancelButton = cancel;
            if (y + S(10) < ClientSize.Height) ClientSize = new Size(ClientSize.Width, y + S(10));
            Shown += delegate { FillModels(); };
        }

        // ------------------------------------------------------------- actions
        void FillModels()
        {
            string b = app.Cfg.LocalBase, cur = model.Text;
            ThreadPool.QueueUserWorkItem(delegate
            {
                var list = LocalAi.Models(b);
                try
                {
                    BeginInvoke((Action)delegate
                    {
                        model.Items.Clear();
                        foreach (string m in list) if (!m.EndsWith(":cloud") && !m.Contains("-cloud")) model.Items.Add(m);
                        model.Text = cur;
                        if (list.Count == 0) localStatus.Text = "Ollama isn't running (or has no models yet), so the list is empty. Pip starts it when needed. Suggested: ollama pull qwen3.5:2b-q4_K_M";
                    });
                }
                catch { }
            });
        }

        void TestLocal()
        {
            var tmp = Snapshot();
            localStatus.ForeColor = Color.DimGray;
            localStatus.Text = "Loading " + tmp.LocalModel + " on this PC (first run can take ~30 s)…";
            var started = DateTime.Now;
            ThreadPool.QueueUserWorkItem(delegate
            {
                string why;
                string r = LocalAi.Chat(tmp, null, "Reply with just the word: ready", 20, 180000, out why);
                bool ok = r != null;
                string msg = ok ? "✓ Works on this PC (" + (int)(DateTime.Now - started).TotalSeconds + " s, unloaded again): " + (r.Length > 40 ? r.Substring(0, 40) : r) : "✗ " + why;
                try { BeginInvoke((Action)delegate { localStatus.ForeColor = ok ? Color.SeaGreen : Color.Firebrick; localStatus.Text = msg; }); } catch { }
            });
        }

        void TestGmail()
        {
            string u = gUser.Text.Trim(), p = gPass.Text.Trim();
            if (u.Length == 0 || p.Length == 0) { gmailStatus.ForeColor = Color.Firebrick; gmailStatus.Text = "Type your Gmail address and app password first."; return; }
            gmailStatus.ForeColor = Color.DimGray;
            gmailStatus.Text = "Connecting to Gmail (read-only)…";
            ThreadPool.QueueUserWorkItem(delegate
            {
                string msg; bool ok;
                try
                {
                    var mails = Gmail.Unread(u, p, DateTime.Now.AddDays(-1), 3);
                    int promo = 0; foreach (var m in mails) if (m.Promo) promo++;
                    ok = true;
                    msg = "✓ Connected. Unread in the last 24 h: " + mails.Count + (promo > 0 ? " (" + promo + " promotions)" : "") + ". Nothing was marked as read.";
                }
                catch (Exception ex) { ok = false; msg = "✗ " + ex.Message; }
                try { BeginInvoke((Action)delegate { gmailStatus.ForeColor = ok ? Color.SeaGreen : Color.Firebrick; gmailStatus.Text = msg; }); } catch { }
            });
        }

        Settings Snapshot()
        {
            var t = new Settings();
            t.LocalBase = app.Cfg.LocalBase;
            t.LocalModel = model.Text.Trim();
            t.LocalThreads = (int)threads.Value;
            t.LocalAutoStart = autoStart.Checked;
            return t;
        }

        void Save()
        {
            Settings c = app.Cfg;
            if (model.Text.Trim().Length > 0) c.LocalModel = model.Text.Trim();
            c.LocalThreads = (int)threads.Value;
            c.LocalAutoStart = autoStart.Checked;
            c.LiveWarm = warm.Checked;
            c.Obsidian = obsidian.Checked; c.DailyLog = daily.Checked; c.VaultSearch = vsearch.Checked; c.RoutineHints = hints.Checked;
            if (vault.Text.Trim().Length > 0 && System.IO.Directory.Exists(vault.Text.Trim())) c.VaultPath = vault.Text.Trim();
            c.Guard = guard.Checked;
            if (distract.Text.Trim().Length > 0) c.Distractions = distract.Text.Trim();
            if (music.Text.Trim().Length > 0) c.FocusMusic = music.Text.Trim();
            c.Briefing = brief.Checked; c.BriefSpeak = speak.Checked;
            c.BriefOnResume = onResume.Checked; c.BriefOnUnlock = onUnlock.Checked; c.BriefOnStart = onStart.Checked;
            c.BriefWhatsApp = wa.Checked; c.BriefPhone = phone.Checked; c.BriefGmail = gmail.Checked;
            c.GmailUser = gUser.Text.Trim(); c.GmailPassword = gPass.Text.Trim();
            c.News = news.Checked;
            var src = new List<string>();
            foreach (var kv in feeds) if (kv.Value.Checked) src.Add(kv.Key);
            c.NewsSources = string.Join(",", src.ToArray());
            c.Calls = calls.Checked; c.WhatsAppCalls = waCalls.Checked;
            app.OnAiSettingsChanged();
        }

        static void Open(string target) { try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); } catch { } }

        // ------------------------------------------------------------- builders (same look as AI & voice setup)
        void Head(string t)
        {
            y += S(4);
            var l = new Label { Text = t, Font = new Font("Segoe UI Semibold", 9.5f), AutoSize = false };
            Place(l, S(12), S(550)); l.Height = S(20);
            y += S(26);
        }

        void Lbl(string t, int x)
        {
            var l = new Label { Text = t, AutoSize = true };
            l.Location = new Point(x, y + S(3));
            Controls.Add(l);
        }

        Label Note(string t, int h)
        {
            var l = new Label { Text = t, AutoSize = false, ForeColor = Color.DimGray };
            Place(l, S(16), S(540)); l.Height = S(h);
            y += S(h + 6);
            return l;
        }

        CheckBox Check(string t, bool v, int x)
        {
            var cb = new CheckBox { Text = t, Checked = v, AutoSize = true };
            cb.Location = new Point(x, y);
            Controls.Add(cb);
            return cb;
        }

        void Feed(string id, string name, int x, string on) { feeds[id] = Check(name, on.Contains("," + id + ","), x); }

        void Place(Control c, int x, int w)
        {
            c.Location = new Point(x, y);
            c.Width = w;
            if (c is Button) c.Height = S(28);
            Controls.Add(c);
        }
    }
}
