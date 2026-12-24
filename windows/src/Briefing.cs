using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;
using FormsTimer = System.Windows.Forms.Timer;

namespace DeskPip
{
    // R2 + R5 + R4: the "welcome back" briefing (WhatsApp, phone, Gmail, tech news) and incoming calls.
    // Personal content is summarised only by the local model (R6). Nothing is ever sent, marked read or deleted.
    sealed class Briefing : IDisposable
    {
        readonly App app;
        Settings Cfg { get { return app.Cfg; } }
        CardForm card;
        CallWatcher calls;
        int running;
        DateTime pendingAt = DateTime.MinValue;
        FormsTimer pending;
        static readonly string SeenFile = Path.Combine(Settings.Dir, "briefed.txt");
        public static readonly string ContactsFile = Path.Combine(Settings.Dir, "contacts.txt");

        // For the phone: how many, never who. WhatsApp, texts, missed calls, mail. Null until the first briefing.
        public int[] Counts;
        public DateTime CountsAt;

        // The latest briefing as lines for the phone's board, with a number that changes each time. In memory only.
        public KeyValuePair<int, string> ForPhone;
        public readonly List<string> MarkedRead = new List<string>();      // mail marked read here since that briefing
        Result sent;

        void SendToPhone(Result r, List<CardRow> rows)
        {
            if (sent == r) return;      // opening the card later must not announce it twice
            sent = r;
            MarkedRead.Clear();
            var sb = new StringBuilder();
            foreach (var row in rows)
            {
                if (sb.Length > 12000) break;
                sb.Append(row.Section ? "b\ts\t" : row.Uid != null ? "b\tm\t" : "b\th\t").Append(PhoneLink.Clean(row.Head, 160)).Append('\t').Append(row.Uid).Append('\n');
                if (!string.IsNullOrEmpty(row.Sub)) sb.Append("b\td\t").Append(PhoneLink.Clean(row.Sub, 200)).Append('\n');
            }
            ForPhone = new KeyValuePair<int, string>((int)(DateTime.UtcNow - new DateTime(2020, 1, 1)).TotalSeconds, sb.ToString());
        }

        public Briefing(App app) { this.app = app; }

        public void Start()
        {
            SystemEvents.PowerModeChanged += OnPower;
            SystemEvents.SessionSwitch += OnSession;
            if (Cfg.Briefing && Cfg.BriefOnStart) Schedule(25, "startup");
            ApplySettings();
        }

        public void ApplySettings()
        {
            if (Cfg.Calls && calls == null)
            {
                calls = new CallWatcher();
                calls.WhatsAppAllowed = delegate { return Cfg.WhatsAppCalls; };
                calls.CallStarted += delegate (Toast t) { app.Ui(delegate { ShowCall(t); }); };
                string why;
                if (!calls.Start(out why)) { calls.Dispose(); calls = null; }
            }
            else if (!Cfg.Calls && calls != null) { calls.Dispose(); calls = null; }
        }

        void OnPower(object s, PowerModeChangedEventArgs e)
        {
            if (e.Mode == PowerModes.Resume && Cfg.Briefing && Cfg.BriefOnResume) app.Ui(delegate { Schedule(20, "resume"); });
        }

        void OnSession(object s, SessionSwitchEventArgs e)
        {
            if (e.Reason == SessionSwitchReason.SessionUnlock && Cfg.Briefing && Cfg.BriefOnUnlock) app.Ui(delegate { Schedule(20, "unlock"); });
        }

        // Waits for Wi-Fi to come back (~20 s) before looking. A resume and an unlock right after it
        // collapse into one briefing.
        void Schedule(int seconds, string why)
        {
            if (pending == null)
            {
                pending = new FormsTimer();
                pending.Tick += delegate { pending.Stop(); Run(false, false); };
            }
            pending.Stop();
            pending.Interval = seconds * 1000;
            pending.Start();
        }

        // ------------------------------------------------------------------ the briefing
        // asked = you said "brief me" (always shows something); newsOnly = "what's new in tech?"
        public void Run(bool asked, bool newsOnly)
        {
            if (Interlocked.Exchange(ref running, 1) == 1) { if (asked) app.Say("Still putting your briefing together…", 3000); return; }
            if (asked) app.Say(newsOnly ? "Checking what's breaking in tech…" : "Catching you up…", 4000);
            Settings c = Cfg;
            DateTime last;
            bool hadLast = DateTime.TryParse(c.LastBrief, CultureInfo.InvariantCulture, DateTimeStyles.None, out last);
            bool recent = hadLast && (DateTime.Now - last).TotalHours < 2;
            DateTime since = hadLast ? last : DateTime.Now.AddHours(-12);
            if ((DateTime.Now - since).TotalHours > 24) since = DateTime.Now.AddHours(-24);
            if (asked && !newsOnly && (DateTime.Now - since).TotalHours < 8) since = DateTime.Now.AddHours(-8);   // "brief me" looks back a bit further
            bool wantNews = c.News && (newsOnly || asked || c.LastNewsDay != DateTime.Now.ToString("yyyy-MM-dd"));   // asking always shows news
            if (newsOnly) wantNews = true;
            string fb = c.FastBase, fk = c.FastKey.Length > 0 ? c.FastKey : (c.FastBase.Contains("groq.com") ? c.GroqKey : ""), fm = c.FastModel;

            ThreadPool.QueueUserWorkItem(delegate
            {
                var r = new Result();
                try
                {
                    if (!WaitForNetwork(newsOnly || c.BriefGmail)) r.Notes.Add("offline");
                    if (!newsOnly) Gather(c, since, r);
                    if (wantNews && r.Notes.IndexOf("offline") < 0)
                    {
                        string prob;
                        r.News = News.FreshFirst(News.Top(c.NewsSources, 30, out prob), 5);
                        News.Summarize(r.News, fb, fk, fm);
                        if (prob != null) r.Notes.Add(prob);
                    }
                }
                catch (Exception ex) { r.Notes.Add(ex.Message); }
                app.Ui(delegate
                {
                    if (!newsOnly) { Counts = new int[] { Sum(r.WhatsApp), Sum(r.PhoneTexts), r.Calls.Count, r.Mail.Count }; CountsAt = DateTime.Now; }
                    try { Show(r, asked, newsOnly, recent); }
                    finally { Interlocked.Exchange(ref running, 0); }
                });
            });
        }

        sealed class Result
        {
            public readonly Dictionary<string, int> WhatsApp = new Dictionary<string, int>();
            public readonly Dictionary<string, int> PhoneTexts = new Dictionary<string, int>();
            public readonly List<string> Calls = new List<string>();
            public readonly List<Mail> Mail = new List<Mail>();
            public int Promos;
            public List<NewsItem> News = new List<NewsItem>();
            public readonly List<string> Notes = new List<string>();
            public readonly List<string> Ids = new List<string>();
            public string LocalWhy;
        }

        static bool WaitForNetwork(bool needed)
        {
            if (!needed) return true;
            for (int i = 0; i < 20; i++)
            {
                if (NetworkInterface.GetIsNetworkAvailable())
                {
                    try { System.Net.Dns.GetHostEntry("imap.gmail.com"); return true; } catch { }
                }
                Thread.Sleep(3000);
            }
            return false;
        }

        void Gather(Settings c, DateTime since, Result r)
        {
            // WhatsApp + Phone Link: who wrote, and how often. Never the message text.
            if (c.BriefWhatsApp || c.BriefPhone)
            {
                try
                {
                    foreach (var t in NotifDb.Since(since))
                    {
                        string who = Sender(t);
                        if (who.Length == 0) continue;
                        if (t.App == "whatsapp" && c.BriefWhatsApp)
                        {
                            if (t.IsCall) r.Calls.Add(who + " (WhatsApp)");
                            else Bump(r.WhatsApp, who);
                            r.Ids.Add("n:" + t.Id);
                        }
                        else if (t.App == "phone" && c.BriefPhone)
                        {
                            if (t.IsCall) r.Calls.Add(who);
                            else Bump(r.PhoneTexts, who);
                            r.Ids.Add("n:" + t.Id);
                        }
                    }
                }
                catch (Exception ex) { r.Notes.Add("notifications: " + ex.Message); }
            }

            // Gmail: unread since last time, read-only
            if (c.BriefGmail && c.GmailUser.Length > 0 && c.GmailPassword.Length > 0 && r.Notes.IndexOf("offline") < 0)
            {
                try
                {
                    foreach (var m in Gmail.Unread(c.GmailUser, c.GmailPassword, since, 12))
                    {
                        if (m.Promo) r.Promos++;
                        else r.Mail.Add(m);
                        r.Ids.Add("g:" + m.Uid);
                    }
                    if (r.Mail.Count > 0) Verdicts(c, r);
                }
                catch (Exception ex) { r.Notes.Add("Gmail: " + ex.Message); }
            }
        }

        static int Sum(Dictionary<string, int> d) { int n = 0; foreach (int v in d.Values) n += v; return n; }
        static void Bump(Dictionary<string, int> d, string k) { int n; d.TryGetValue(k, out n); d[k] = n + 1; }

        // WhatsApp toasts: first text = chat or person. Phone Link: first text = contact.
        static string Sender(Toast t)
        {
            foreach (string s in t.Texts)
            {
                string x = s.Trim();
                if (x.Length == 0 || x.Length > 60) continue;
                if (Regex.IsMatch(x, @"^(whatsapp|phone link|incoming (voice |video )?call|missed (voice |video )?call|\d+ new messages?)$", RegexOptions.IgnoreCase)) continue;
                x = Regex.Replace(x, @"\s*\(\d+ messages?\)$", "");
                return x;
            }
            return "";
        }

        public const string EmailSystem =
            "You decide which unread emails are worth opening for the reader. " +
            "OPEN: messages from real people, school/college/work/admin notices, changes to dates/rooms/deadlines, bills, money, security alerts, replies the reader is waiting for. " +
            "SKIP: sales, discounts, offers, newsletters, marketing, social media digests, automated no-reply updates with nothing to do. " +
            "The verdict speaks to the reader (\"you\"), says why in plain words, max 12 words.";
        public const string EmailFormat =
            "\nReply with one line per email, exactly like this example and nothing else:\n1 | work | open | Your exam room changed: check before tomorrow\n";

        // R6: "catchy or boring, worth opening?" for each important email, written by the LOCAL model.
        void Verdicts(Settings c, Result r)
        {
            var list = r.Mail.Count > 6 ? r.Mail.GetRange(0, 6) : r.Mail;
            var sb = new StringBuilder();
            for (int i = 0; i < list.Count; i++)
                sb.Append(i + 1).Append(". From: ").Append(list[i].From).Append(" | Subject: ").Append(list[i].Subject)
                  .Append(" | Preview: ").Append(list[i].Snippet.Length > 280 ? list[i].Snippet.Substring(0, 280) : list[i].Snippet).Append('\n');
            string why;
            string reply = LocalAi.Chat(c, EmailSystem, sb + EmailFormat,
                60 * list.Count + 60, 180000, out why);
            if (reply == null) { r.LocalWhy = why; return; }
            var parsed = ParseVerdicts(reply, list.Count);
            for (int i = 0; i < list.Count; i++) if (parsed[i] != null) list[i].Verdict = parsed[i];
        }

        // Small models bend the format ("1 | Exam Cell | open | …"), so read each "|" line loosely:
        // a leading number, an open/skip field anywhere, work/personal anywhere, and the last field as the verdict.
        public static string[] ParseVerdicts(string reply, int count)
        {
            var result = new string[count];
            foreach (string raw in (reply ?? "").Split('\n'))
            {
                string line = raw.Trim().Trim('*', '-', ' ');
                var num = Regex.Match(line, @"^\|?\s*(\d+)[\.\)]?\s*(?:\||$|\s)");
                int k;
                if (!num.Success || !int.TryParse(num.Groups[1].Value, out k) || k < 1 || k > count) continue;
                var fields = new List<string>();
                foreach (string f in line.Substring(num.Length).Split('|')) { string x = f.Trim(); if (x.Length > 0) fields.Add(x); }
                if (fields.Count == 0) continue;
                string act = "", kind = "", text = fields[fields.Count - 1];
                foreach (string f in fields)
                {
                    string l = f.ToLowerInvariant();
                    if (act.Length == 0 && (l == "open" || l == "skip")) act = l;
                    else if (kind.Length == 0 && (l == "work" || l == "personal")) kind = l;
                }
                if (text.ToLowerInvariant() == act || text.ToLowerInvariant() == kind) text = "";
                result[k - 1] = (act == "open" ? "→ open: " : act == "skip" ? "skip: " : "") + text + (kind.Length > 0 ? " (" + kind + ")" : "");
            }
            return result;
        }


        // ------------------------------------------------------------------ showing it
        void Show(Result r, bool asked, bool newsOnly, bool recent)
        {
            Settings c = Cfg;
            // quiet re-check (within 2 h of the last one): only speak up about things not shown before
            var seen = LoadSeen();
            int fresh = 0;
            foreach (string id in r.Ids) if (!seen.Contains(id)) fresh++;
            bool hasNews = r.News != null && r.News.Count > 0;
            bool anything = r.WhatsApp.Count + r.PhoneTexts.Count + r.Calls.Count + r.Mail.Count + r.Promos > 0;

            if (!newsOnly)
            {
                c.LastBrief = DateTime.Now.ToString("s", CultureInfo.InvariantCulture);
                foreach (string id in r.Ids) seen.Add(id);
                SaveSeen(seen);
            }
            if (hasNews) c.LastNewsDay = DateTime.Now.ToString("yyyy-MM-dd");
            c.Save();

            if (!asked && recent && fresh == 0 && !hasNews) return;
            if (!asked && !anything && !hasNews)
            {
                if (r.Notes.Count == 0) app.Say("Inbox zen. Nothing waiting for you.", 5000);
                return;
            }
            if (asked && !anything && !hasNews)
            {
                SendToPhone(r, new List<CardRow> { new CardRow { Head = newsOnly ? "No tech news right now" : "Nothing waiting for you", Sub = r.Notes.Count > 0 ? r.Notes[0] : "" } });
                app.Say(newsOnly ? "Couldn't fetch tech news right now" + (r.Notes.Count > 0 ? " (" + r.Notes[0] + ")." : ".") :
                    "Inbox zen. Nothing waiting for you." + (r.Notes.Count > 0 ? " (" + r.Notes[0] + ")" : ""), 6000);
                return;
            }

            var rows = new List<CardRow>();
            if (r.WhatsApp.Count > 0)
            {
                rows.Add(new CardRow { Head = "WhatsApp", Section = true });
                foreach (var kv in Sorted(r.WhatsApp))
                    rows.Add(new CardRow { Head = kv.Key, Sub = kv.Value + (kv.Value == 1 ? " message" : " messages"), Dot = Theme.Green, Click = delegate { Open("whatsapp:"); } });
            }
            if (r.PhoneTexts.Count > 0 || r.Calls.Count > 0)
            {
                rows.Add(new CardRow { Head = "Phone", Section = true });
                foreach (string who in r.Calls) rows.Add(new CardRow { Head = who, Sub = "missed call", Dot = Theme.Red, Click = delegate { Open("ms-phone:"); } });
                foreach (var kv in Sorted(r.PhoneTexts))
                    rows.Add(new CardRow { Head = kv.Key, Sub = kv.Value + (kv.Value == 1 ? " text" : " texts"), Dot = Theme.Yellow, Click = delegate { Open("ms-phone:"); } });
            }
            if (r.Mail.Count > 0 || r.Promos > 0)
            {
                rows.Add(new CardRow { Head = "Email", Section = true });
                foreach (var m in r.Mail)
                {
                    bool open = m.Verdict.StartsWith("→");
                    rows.Add(new CardRow { Uid = m.Uid, Head = m.From, Sub = m.Subject + (m.Verdict.Length > 0 ? "\n" + m.Verdict : ""), Dot = open ? Theme.Accent : Theme.Sub, Click = delegate { Open("https://mail.google.com/mail/u/0/#inbox"); } });
                }
                if (r.Promos > 0) rows.Add(new CardRow { Head = r.Promos + " promotions / social", Sub = "skipped", Click = delegate { Open("https://mail.google.com/mail/u/0/#category/promotions"); } });
                if (r.LocalWhy != null) rows.Add(new CardRow { Head = "No AI verdicts", Sub = "Local model: " + r.LocalWhy });
            }
            if (hasNews)
            {
                rows.Add(new CardRow { Head = "Tech today", Section = true });
                foreach (var n in r.News)
                {
                    string url = n.Url;
                    rows.Add(new CardRow { Head = n.Line.Length > 0 ? n.Line : n.Title, Sub = string.Join(" · ", n.Sources.ToArray()), Dot = Theme.Purple, Click = delegate { if (url.Length > 0) Open(url); } });
                }
            }
            foreach (string note in r.Notes) if (note != "offline") rows.Add(new CardRow { Head = "Note", Sub = note });
            if (r.Notes.Contains("offline")) rows.Add(new CardRow { Head = "Offline", Sub = "Couldn't reach the internet, so email and news were skipped." });

            SendToPhone(r, rows);
            if (!asked)
            {
                // automatic (lid open / 9 am / 7 pm): never pop the card over a meeting; wait for a click on Pip
                app.PendingBrief = delegate { Show(r, true, newsOnly, true); };
                app.PendingBriefAt = DateTime.Now;
                app.Say((newsOnly ? "Your tech news is ready" : "Your briefing is ready") + ". Click me to see it.", 15000);
                return;
            }

            string line = Line(r, newsOnly);
            if (card == null) card = new CardForm(app.K);
            app.HideBubble();
            var briefButtons = new System.Collections.Generic.List<KeyValuePair<string, Action>>();
            // Offer mark-all-read when the briefing contains Gmail messages
            if (!newsOnly && r.Mail.Count > 0 && c.GmailUser.Length > 0 && c.GmailPassword.Length > 0)
            {
                string bUser = c.GmailUser, bPw = c.GmailPassword;
                var mailsToMark = new System.Collections.Generic.List<Mail>(r.Mail);
                briefButtons.Add(new KeyValuePair<string, Action>("Mark all as read", delegate
                {
                    card.Close_();
                    ThreadPool.QueueUserWorkItem(delegate
                    {
                        foreach (Mail bm in mailsToMark)
                        {
                            try { Gmail.MarkRead(bUser, bPw, bm.Uid); } catch { }
                        }
                        app.Ui(delegate { foreach (Mail bm in mailsToMark) MarkedRead.Add(bm.Uid); app.Say(mailsToMark.Count + " emails marked as read.", 3500); });
                    });
                }));
            }
            briefButtons.Add(new KeyValuePair<string, Action>("Got it", delegate { card.Close_(); }));
            card.ShowCard(newsOnly ? "Tech right now" : "While you were away", newsOnly ? Theme.Purple : Theme.Accent, rows,
                app.Mascot.CenterX, app.Mascot.Lane.Top, 120000, briefButtons.ToArray());
            app.Mascot.Brain.Perform(Act.Wave);
            Log("briefing", (newsOnly ? "news " : "") + r.WhatsApp.Count + " WhatsApp chats, " + r.PhoneTexts.Count + " texters, " + r.Calls.Count + " calls, " + r.Mail.Count + " emails, " + r.Promos + " promos, " + (r.News == null ? 0 : r.News.Count) + " news");
            if (c.BriefSpeak && app.Assistant != null) app.Assistant.Preview(line);
        }

        static string Line(Result r, bool newsOnly)
        {
            if (newsOnly) return r.News.Count > 0 ? "Top in tech: " + r.News[0].Line : "Nothing big in tech right now.";
            var parts = new List<string>();
            if (r.WhatsApp.Count > 0) parts.Add(r.WhatsApp.Count + " WhatsApp chat" + (r.WhatsApp.Count == 1 ? "" : "s"));
            if (r.Calls.Count > 0) parts.Add(r.Calls.Count + " missed call" + (r.Calls.Count == 1 ? "" : "s"));
            if (r.PhoneTexts.Count > 0) parts.Add(r.PhoneTexts.Count + " text thread" + (r.PhoneTexts.Count == 1 ? "" : "s"));
            if (r.Mail.Count > 0) parts.Add(r.Mail.Count + " email" + (r.Mail.Count == 1 ? "" : "s") + " worth a look");
            return parts.Count == 0 ? "Inbox zen. Here's what's new in tech." : "Welcome back! " + string.Join(", ", parts.ToArray()) + ".";
        }

        static List<KeyValuePair<string, int>> Sorted(Dictionary<string, int> d)
        {
            var l = new List<KeyValuePair<string, int>>(d);
            l.Sort((a, b) => b.Value.CompareTo(a.Value));
            return l;
        }

        static void Open(string target) { try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); } catch { } }

        static HashSet<string> LoadSeen()
        {
            var s = new HashSet<string>();
            try { if (File.Exists(SeenFile)) foreach (string l in File.ReadAllLines(SeenFile)) if (l.Length > 0) s.Add(l); } catch { }
            return s;
        }

        static void SaveSeen(HashSet<string> s)
        {
            try
            {
                var l = new List<string>(s);
                if (l.Count > 600) l.RemoveRange(0, l.Count - 600);
                File.WriteAllLines(SeenFile, l.ToArray());
            }
            catch { }
        }

        static void Log(string kind, string text)
        {
            try { File.AppendAllText(Assistant.HistoryFile, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  [" + kind + "]  " + text + "\r\n"); } catch { }
        }

        // ------------------------------------------------------------------ R4: incoming calls
        [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);

        // For the phone: "who<tab>kind" while a call rings, at most as long as the card stays up.
        public string Calling { get { return calling != null && DateTime.Now < callingUntil ? calling : null; } }
        string calling;
        DateTime callingUntil;
        bool callingWa;

        public void CallFromPhone(bool answer)
        {
            if (Calling == null) return;
            card.Close_();
            CallButton(callingWa, answer);
        }

        void ShowCall(Toast t)
        {
            string who = Sender(t);
            if (who.Length == 0) who = "Unknown caller";
            bool wa = t.App == "whatsapp";
            calling = PhoneLink.Clean(who, 60) + "\t" + (wa ? "WhatsApp call" : "Phone call"); callingUntil = DateTime.Now.AddSeconds(40); callingWa = wa;
            if (card == null) card = new CardForm(app.K);
            app.HideBubble();
            var rows = new List<CardRow> {
                new CardRow { Head = who, Sub = wa ? "WhatsApp call" + (UiAuto.Available ? "" : "\n(Answer opens WhatsApp)") : "Phone call via Phone Link", Dot = Theme.Green } };
            card.ShowCard("Incoming call", Theme.Green, rows, app.Mascot.CenterX, app.Mascot.Lane.Top, 40000,
                new KeyValuePair<string, Action>("Answer", delegate { card.Close_(); CallButton(wa, true); }),
                new KeyValuePair<string, Action>("Reject", delegate { card.Close_(); CallButton(wa, false); }),
                new KeyValuePair<string, Action>("Ignore", delegate { calling = null; card.Close_(); }));
            app.Mascot.Brain.Perform(Act.Hop);
            Log("call", "incoming " + (wa ? "WhatsApp" : "phone") + " call shown");
        }

        // Presses the real Answer/Decline button (UI Automation, best effort). If it can't find it,
        // it opens the app so you can do it yourself.
        void CallButton(bool whatsapp, bool answer)
        {
            calling = null;
            string[] names = answer ? new[] { "Accept", "Answer", "Pick up" } : new[] { "Decline", "Reject", "End call" };
            ThreadPool.QueueUserWorkItem(delegate
            {
                bool ok = false;
                if (UiAuto.Available)
                {
                    if (whatsapp) ok = UiAuto.Press("WhatsApp", names, 3000);
                    else
                    {
                        ok = UiAuto.Press("PhoneExperienceHost", names, 2500) || UiAuto.Press("ShellExperienceHost", names, 2500);
                        if (!ok)
                        {
                            // the banner may be turned off: look in the notification center (Win+N)
                            keybd_event(0x5B, 0, 0, UIntPtr.Zero); keybd_event(0x4E, 0, 0, UIntPtr.Zero);
                            keybd_event(0x4E, 0, 2, UIntPtr.Zero); keybd_event(0x5B, 0, 2, UIntPtr.Zero);
                            Thread.Sleep(800);
                            ok = UiAuto.Press("ShellExperienceHost", names, 2500);
                            keybd_event(0x1B, 0, 0, UIntPtr.Zero); keybd_event(0x1B, 0, 2, UIntPtr.Zero);
                        }
                    }
                }
                app.Ui(delegate
                {
                    if (ok) { app.Say(answer ? "Answered. Talk away!" : "Call declined.", 3500); return; }
                    if (answer) Open(whatsapp ? "whatsapp:" : "ms-phone:");
                    app.Say("Couldn't press " + (answer ? "Answer" : "Decline") + " for you" + (answer ? ", so I opened " + (whatsapp ? "WhatsApp." : "Phone Link.") : "."), 5000);
                });
            });
        }

        public void Dispose()
        {
            SystemEvents.PowerModeChanged -= OnPower;
            SystemEvents.SessionSwitch -= OnSession;
            if (calls != null) calls.Dispose();
        }
    }

    // R4: contacts.txt ("Mom = +91 98765 43210"), local only.
    static class Contacts
    {
        public static List<KeyValuePair<string, string>> All()
        {
            var l = new List<KeyValuePair<string, string>>();
            try
            {
                if (!File.Exists(Briefing.ContactsFile)) return l;
                foreach (string raw in File.ReadAllLines(Briefing.ContactsFile))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith("#")) continue;
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    l.Add(new KeyValuePair<string, string>(line.Substring(0, eq).Trim(), line.Substring(eq + 1).Trim()));
                }
            }
            catch { }
            return l;
        }

        public static void EnsureFile()
        {
            try
            {
                Directory.CreateDirectory(Settings.Dir);
                if (!File.Exists(Briefing.ContactsFile))
                    File.WriteAllText(Briefing.ContactsFile, "# Pip's contacts for \"call Mom\" (stays on this PC). One per line: name = number\r\n# Mom = +91 98765 43210\r\n");
            }
            catch { }
        }

        // Best match for a spoken name, or null. A spoken number is used as is.
        public static KeyValuePair<string, string>? Find(string said)
        {
            string digits = Regex.Replace(said ?? "", @"[^\d+]", "");
            if (digits.Replace("+", "").Length >= 6) return new KeyValuePair<string, string>(said, digits);
            string t = Txt.Norm(said);
            KeyValuePair<string, string>? best = null;
            double bs = 0;
            foreach (var c in All())
            {
                double s = Txt.Score(t, Txt.Norm(c.Key));
                if (s > bs) { bs = s; best = c; }
            }
            return bs >= 0.8 ? best : null;
        }

        public static string Dialable(string number) { return Regex.Replace(number ?? "", @"[^\d+]", ""); }
    }
}
