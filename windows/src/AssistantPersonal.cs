using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

namespace DeskPip
{
    // v5.1 commands: private notes + recall (Obsidian), workspaces, focus-music allowlist, planner, wind-down.
    sealed partial class Assistant
    {
        // ------------------------------------------------------------------ "Pip, remember …"
        void RememberNote(Step s, Action next)
        {
            string text = s.Query.Trim();
            if (text.Length == 0) { ui.Log("✗ What should I remember?"); next(); return; }
            string file = Notes.Remember(Cfg, text);
            if (file == null) { ui.Log("✗ I couldn't find your Obsidian vault (Settings → Briefing, private AI & calls)."); next(); return; }
            ui.Log("✓ Remembered. Saved to Obsidian: Pip/Notes/" + Path.GetFileNameWithoutExtension(file));
            ui.SetButtons(new KeyValuePair<string, Action>("Open in Obsidian", delegate { Shell(Vault.OpenUri(file)); ui.Close_(); }),
                          new KeyValuePair<string, Action>("Undo", delegate { try { File.Delete(file); } catch { } ui.Log("Removed."); ui.SetButtons(); }));
            Say("Got it, I'll remember");
            next();
        }

        // ------------------------------------------------------------------ "what was that …" (smart search, local)
        void Recall(Step s, int my, Action next)
        {
            ui.SetState("SEARCHING YOUR NOTES…", Theme.Purple, true);
            app.Mascot.Brain.Thinking = true;
            Settings cfg = Cfg;
            string q = s.Query, day = s.Target;
            ThreadPool.QueueUserWorkItem(delegate
            {
                string top = null, mode = "", answer;
                try { answer = day.Length > 0 ? VaultSearch.Changed(cfg, day, DateTime.Now, out top) : VaultSearch.Answer(cfg, q, out top, out mode); }
                catch (Exception ex) { answer = "✗ " + ex.Message; }
                app.Ui(delegate
                {
                    app.Mascot.Brain.Thinking = false;
                    if (my != session) return;
                    ui.SetState(mode == "smart" || day.Length > 0 ? "FROM YOUR NOTES" : "FROM YOUR NOTES (keyword search)", Theme.Accent, false);
                    ui.ShowReply(answer);
                    bodyHasReply = true;
                    var btns = new List<KeyValuePair<string, Action>>();
                    if (top != null) { string f = top; btns.Add(new KeyValuePair<string, Action>("Open note", delegate { Shell(Vault.OpenUri(f)); ui.Close_(); })); }
                    btns.Add(new KeyValuePair<string, Action>("Close", delegate { ui.Close_(); }));
                    ui.SetButtons(btns.ToArray());
                    History("recall", q);
                    ui.HideAfter(0);
                    next();
                });
            });
        }

        // ------------------------------------------------------------------ workspaces
        void StartWorkspace(Step s, int my, Action next)
        {
            string name = Workspaces.Canon(s.Target);
            if (name == "focus" || name == "deep focus") { Execute(new Step { Kind = Kind.FocusStart, Raw = s.Raw }, my, next); return; }
            var w = Workspaces.Find(Cfg, s.Target);
            if (w == null)
            {
                ui.Log("✗ No workspace called “" + name + "” yet. Open the apps you want, then say “save this as " + name + " mode”.");
                string f = Workspaces.FilePath(Cfg);
                if (f != null && File.Exists(f)) ui.SetButtons(new KeyValuePair<string, Action>("See workspaces", delegate { Shell(Vault.OpenUri(f)); ui.Close_(); }));
                bodyHasReply = true;
                ui.HideAfter(0);
                next();
                return;
            }
            RunWorkspace(w);
            next();
        }

        // from the "your usual time" card
        public void RunWorkspaceFromCard(Workspace w)
        {
            Remember();
            NewSession(false);
            ui.Anchor_(app.Mascot.CenterX, app.Mascot.Lane.Top);
            ui.ShowTyping();
            ui.SetState(w.Name.ToUpperInvariant(), Theme.Accent, false);
            RunWorkspace(w);
        }

        public void RunWorkspace(Workspace w)
        {
            var open = Apps.List(16);
            foreach (string a in w.Apps)
            {
                var wins = Matcher.Windows(a, open);
                if (wins.Count > 0 && wins[0].Score >= 0.85) { ui.Log("✓ " + a + " is already open"); continue; }
                var c = Matcher.Apps(a, Index);
                bool ok = false;
                if (c.Count > 0 && c[0].Score >= 0.82) { try { if (c[0].App != null) AppIndex.Launch(c[0].App); else Shell(c[0].Url); ok = true; } catch { } }
                else { var site = Matcher.Site(a); if (site != null) ok = Shell(site.Url); }
                ui.Log(ok ? "✓ Opened " + a : "✗ Couldn't find " + a);
            }
            foreach (string url in w.Sites) { Shell(url.StartsWith("http") ? url : "https://" + url); ui.Log("✓ Opened " + url); }
            if (w.Music.Length > 0) { Shell(Matcher.SearchUrl("youtube", w.Music)); ui.Log("✓ Music: " + w.Music); }
            if (w.Focus > 0)
            {
                if (!app.Focus.Active && w.Focus >= 5 && w.Focus <= 120) app.Focus.Minutes = w.Focus;
                if (!app.Focus.Running) app.Focus.StartPause();
                app.OnFocusChanged();
                ui.Log("✓ Focus timer: " + app.Focus.Text);
            }
            if (w.Guard) { app.Guard.StartWork(w.Name); ui.Log("✓ Focus guard on for the next 2 hours"); }
            ui.SetState("DONE", Theme.Green, false);
            ui.HideAfter(3500);
            Usage.Add("ws", w.Name, 0);
            History("workspace", w.Name);
            Say(w.Name + " ready");
        }

        void SaveWorkspace(Step s, Action next)
        {
            string name = Workspaces.Canon(s.Target);
            if (name.Length == 0) { ui.Log("✗ Say a name, like “save this as coding mode”."); next(); return; }
            var w = Workspaces.Find(Cfg, name) ?? new Workspace { Name = name + " mode" };
            w.Apps.Clear();
            foreach (var e in Apps.List(16))
            {
                if (e.Name == null || e.Name.Length == 0 || e.Name == "File Explorer" || e.Name == "Windows app") continue;
                if (!w.Apps.Contains(e.Name)) w.Apps.Add(e.Name);
                if (w.Apps.Count >= 8) break;
            }
            if (w.Apps.Count == 0) { ui.Log("✗ No app windows are open to save."); next(); return; }
            if (!Workspaces.Save(Cfg, w)) { ui.Log("✗ I couldn't find your Obsidian vault (Settings → Briefing, private AI & calls)."); next(); return; }
            ui.Log("✓ Saved “" + w.Name + "”: " + string.Join(", ", w.Apps.ToArray()) + ".\r\nSay “" + w.Name + "” to start it. Add sites, music or a focus timer in Obsidian.");
            string f = Workspaces.FilePath(Cfg);
            ui.SetButtons(new KeyValuePair<string, Action>("Edit in Obsidian", delegate { Shell(Vault.OpenUri(f)); ui.Close_(); }),
                          new KeyValuePair<string, Action>("Close", delegate { ui.Close_(); }));
            bodyHasReply = true;
            ui.HideAfter(0);
            History("workspace", "saved " + w.Name);
            next();
        }

        void EndWork(Action next)
        {
            string was = app.Guard.Workspace;
            app.Guard.StopWork();
            ui.Log(was != null ? "✓ " + was + " ended. Focus guard off." : "✓ Focus guard off.");
            if (app.Focus.Running) ui.Log("(Your focus timer is still running: say “stop focus” to end it.)");
            Say("Nice work");
            app.Mascot.Brain.Perform(Act.Happy);
            next();
        }

        void FocusMusicOk(Action next)
        {
            var t = Media.Now();
            if (t == null || string.IsNullOrEmpty(t.Title) || t.Title == "Paused") { ui.Log("✗ Nothing is playing right now."); next(); return; }
            // remember the artist when we know it ("Song — Artist"), else the title
            string key = t.Title.Contains(" — ") ? t.Title.Substring(t.Title.LastIndexOf(" — ", StringComparison.Ordinal) + 3) : t.Title;
            key = key.Trim().ToLowerInvariant().Replace(",", " ");
            var list = FocusGuard.List(Cfg.FocusMusicAllow);
            if (!list.Contains(key)) { list.Add(key); Cfg.FocusMusicAllow = string.Join(",", list.ToArray()); Cfg.Save(); }
            ui.Log("✓ Got it: “" + key + "” counts as focus music from now on.");
            next();
        }

        // ------------------------------------------------------------------ "what should I do now?" (only when asked)
        void Plan(Step s, int my, Action next)
        {
            var open = new List<TodoItem>();
            foreach (var t in app.AllTodos()) if (!t.Checked) open.Add(t);
            if (open.Count == 0) { ui.ShowReply("Your to-do list is empty. Free time! Maybe add what's on your mind: “add a to-do …”"); bodyHasReply = true; ui.HideAfter(0); next(); return; }
            ui.SetState("PLANNING ON THIS PC…", Theme.Purple, true);
            app.Mascot.Brain.Thinking = true;
            var sb = new StringBuilder();
            int n = 0;
            foreach (var t in open)
            {
                if (++n > 15) break;
                sb.Append("- ").Append(t.Text);
                if (t.Due.HasValue) sb.Append(" (due ").Append(t.Due.Value.ToString(t.AllDay ? "ddd d MMM" : "ddd d MMM HH:mm")).Append(t.Left.TotalSeconds < 0 ? ", OVERDUE" : "").Append(')');
                sb.Append('\n');
            }
            TodoItem first = open[0];        // AllTodos is already sorted by deadline
            string ctx = "Now: " + DateTime.Now.ToString("dddd HH:mm") + ". Focus done today: " + app.Guard.FocusMinutesToday + " min.\nOpen to-dos:\n" + sb;
            Settings cfg = Cfg;
            string ask = s.Query;
            ThreadPool.QueueUserWorkItem(delegate
            {
                string why;
                string plan = LocalAi.Chat(cfg,
                    "You are Pip, a friendly desk buddy. Using the user's to-do list and the time of day, say which ONE task to start right now and why (deadline, effort), " +
                    "then up to two next steps for later. Under 70 words, plain text, no markdown.",
                    "Request: " + ask + "\n" + ctx, 220, 150000, out why);
                if (plan == null)
                    plan = "Start with “" + first.Text + "”" + (first.Due.HasValue ? ": it's the most urgent (" + (first.Left.TotalSeconds < 0 ? "overdue" : "due in " + first.Badge) + ")." : ".") +
                           (open.Count > 1 ? " After that: “" + open[1].Text + "”." : "") + "\n\n(Simple plan: local model unavailable: " + why + ")";
                app.Ui(delegate
                {
                    app.Mascot.Brain.Thinking = false;
                    if (my != session) return;
                    ui.SetState("YOUR PLAN", Theme.Accent, false);
                    ui.ShowReply(plan);
                    bodyHasReply = true;
                    ui.SetButtons(new KeyValuePair<string, Action>("Start " + app.Focus.Minutes + "-min focus", delegate { if (!app.Focus.Running) app.Focus.StartPause(); app.OnFocusChanged(); ui.Close_(); }),
                                  new KeyValuePair<string, Action>("Close", delegate { ui.Close_(); }));
                    History("plan", "asked for a plan");
                    Say(FirstSentence(plan));
                    ui.HideAfter(0);
                    next();
                });
            });
        }

        // ------------------------------------------------------------------ "wrap up my day" (only when asked)
        void WindDown(Action next)
        {
            var rows = new List<CardRow>();
            // to-dos
            int openN = 0, overdue = 0, tomorrow = 0;
            var urgent = new List<TodoItem>();
            foreach (var t in app.AllTodos())
            {
                if (t.Checked) continue;
                openN++;
                if (t.Due.HasValue && t.Left.TotalSeconds < 0) { overdue++; urgent.Add(t); }
                else if (t.Due.HasValue && t.Due.Value.Date == DateTime.Now.Date.AddDays(1)) { tomorrow++; urgent.Add(t); }
            }
            rows.Add(new CardRow { Head = "To-dos", Section = true });
            rows.Add(new CardRow { Head = openN + " open" + (overdue > 0 ? ", " + overdue + " overdue" : "") + (tomorrow > 0 ? ", " + tomorrow + " due tomorrow" : ""), Dot = overdue > 0 ? Theme.Red : Theme.Green });
            for (int i = 0; i < urgent.Count && i < 3; i++) rows.Add(new CardRow { Head = urgent[i].Text, Sub = urgent[i].Left.TotalSeconds < 0 ? "overdue" : "due tomorrow", Dot = Theme.Yellow });
            // focus + screen time
            rows.Add(new CardRow { Head = "Today", Section = true });
            rows.Add(new CardRow { Head = app.Guard.FocusMinutesToday + " min focused", Sub = app.Guard.DistractionsToday > 0 ? app.Guard.DistractionsToday + " nudges from the focus guard" : "no distractions caught", Dot = Theme.Purple });
            var time = new Dictionary<string, int>();
            foreach (var r in Usage.Read(1)) if (r.Kind == "app" && r.At.Date == DateTime.Now.Date) { int m; time.TryGetValue(r.Name, out m); time[r.Name] = m + r.Minutes; }
            foreach (var kv in app.Sampler.Pending) { int m; time.TryGetValue(kv.Key, out m); time[kv.Key] = m + kv.Value; }
            var tl = new List<KeyValuePair<string, int>>(time);
            tl.Sort((a, b) => b.Value.CompareTo(a.Value));
            if (tl.Count > 0)
            {
                var parts = new List<string>();
                for (int i = 0; i < tl.Count && i < 3; i++) parts.Add(tl[i].Key + " " + (tl[i].Value >= 60 ? tl[i].Value / 60 + "h " : "") + tl[i].Value % 60 + "m");
                rows.Add(new CardRow { Head = "Screen time", Sub = string.Join(", ", parts.ToArray()) });
            }
            int cmds = 0;
            try { string d = DateTime.Now.ToString("yyyy-MM-dd"); foreach (string l in File.ReadAllLines(HistoryFile)) if (l.StartsWith(d) && (l.Contains("[heard]") || l.Contains("[typed]"))) cmds++; } catch { }
            if (cmds > 0) rows.Add(new CardRow { Head = cmds + " things you asked Pip" });
            // before you close the lid
            var unsaved = new List<string>();
            foreach (var e in Apps.List(16))
                if (e.Title != null && (e.Title.StartsWith("*") || e.Title.Contains("●") || Regex.IsMatch(e.Title, @"\b(unsaved|untitled)\b", RegexOptions.IgnoreCase))) unsaved.Add(e.Name);
            long up = (long)(Native.GetTickCount64() / 1000UL);
            if (unsaved.Count > 0 || up > 3 * 86400) rows.Add(new CardRow { Head = "Before you go", Section = true });
            if (unsaved.Count > 0) rows.Add(new CardRow { Head = "Unsaved work?", Sub = string.Join(", ", unsaved.ToArray()), Dot = Theme.Red });
            if (up > 3 * 86400) rows.Add(new CardRow { Head = "Up for " + Fmt.Duration(up), Sub = "a restart tonight would freshen things up", Dot = Theme.Yellow });
            var told = new List<string>();
            foreach (var r in rows) if (!r.Section) told.Add(r.Head + (string.IsNullOrEmpty(r.Sub) ? "" : ": " + r.Sub));
            ui.ShowReply(string.Join(". ", told.ToArray()) + ".");      // the phone shows this; here the card does
            ui.Close_();
            app.ShowCard("Day wrapped", Theme.Accent, rows, 0,
                new KeyValuePair<string, Action>("Lock PC", delegate { app.HideCard(); LockWorkStation(); }),
                new KeyValuePair<string, Action>("Close", delegate { app.HideCard(); }));
            app.Mascot.Brain.Perform(Act.Wave);
            History("winddown", openN + " open to-dos, " + app.Guard.FocusMinutesToday + " min focus");
            next();
        }

// ------------------------------------------------------------------ v5.2: smart Q&A
        void LocalAsk(Step s, int my, Action next) { AskQuestion(s, my, next); }

        void AskQuestion(Step s, int my, Action next)
        {
            bool useCloud = ui.CloudMode;
            ui.SetState(useCloud ? "THINKING (CLOUD)\u2026" : "THINKING LOCALLY\u2026", Theme.Purple, true);
            app.Mascot.Brain.Thinking = true;
            string winTitle = "";
            if (target != IntPtr.Zero) { var sb2 = new StringBuilder(256); Native.GetWindowText(target, sb2, 256); winTitle = sb2.ToString(); }
            // From the phone the screen matters only when the question points at it; reading it costs time and takes the keyboard.
            bool look = session != phoneSession || Regex.IsMatch(s.Query, @"\b(this|screen|page|window|tab|selected|selection)\b", RegexOptions.IgnoreCase);
            if (!look) winTitle = "";
            string sel = look ? GrabSelection() : "";
            IntPtr h = target;
            Settings cfg = Cfg;
            string question = s.Query;
            string pipCtx = app.ContextSnapshot();
            ThreadPool.QueueUserWorkItem(delegate
            {
                string vis = sel.Length >= 200 || !look ? "" : UiAuto.VisibleText(h, 2500);
                string ctx = "";
                if (pipCtx.Length > 0)
                    ctx = "\n\nDeskPip Live Context:\n" + pipCtx;
                if (winTitle.Length > 0 || sel.Length > 0 || vis.Length > 0)
                    ctx += "\n\nScreen context -- Window: " + winTitle +
                          (sel.Length > 0 ? "\nSelected text:\n" + Cut(sel, 2000) : "") +
                          (vis.Length > 0 ? "\nVisible on screen:\n" + Cut(vis, 2000) : "");
                string answer = null;
                string providerNote = "";
                string err = null;

                if (useCloud)
                {
                    answer = AskCloudChain(cfg, question, ctx, history, out providerNote, out err);
                }

                if (answer == null)
                {
                    string persona = PersonaContext.Build(cfg, 800);
                    string why;
                    answer = LocalAi.Chat(cfg, persona, question + ctx, 450, 180000, out why);
                    if (answer != null)
                        providerNote = useCloud ? ("Local: " + cfg.LocalModel + " [cloud fallback]") : ("Local: " + cfg.LocalModel);
                    else
                        err = "Local model unavailable (" + why + ")" + (err != null ? "; Cloud error: " + err : "");
                }

                app.Ui(delegate
                {
                    app.Mascot.Brain.Thinking = false;
                    if (my != session) return;
                    if (answer == null)
                    {
                        ui.SetState("PIP", Theme.Accent, false);
                        ui.Log("\u2717 " + (err ?? "Could not get an answer."));
                        next();
                        return;
                    }
                    ui.SetState("PIP", Theme.Accent, false);
                    string replyWithFooter = answer;
                    if (!string.IsNullOrEmpty(providerNote))
                        replyWithFooter += "\r\n\r\n(via " + providerNote + ")";
                    ui.ShowReply(replyWithFooter);
                    bodyHasReply = true;
                    string a = answer;

                    var btns = new List<KeyValuePair<string, Action>>();
                    btns.Add(new KeyValuePair<string, Action>("Copy", delegate { try { Clipboard.SetText(a); } catch { } }));

                    if (useCloud)
                    {
                        btns.Add(new KeyValuePair<string, Action>("Retry Local 💻", delegate
                        {
                            ui.CloudMode = false;
                            ui.UpdateModeButton();
                            Run(question);
                        }));
                    }
                    else
                    {
                        btns.Add(new KeyValuePair<string, Action>("Ask Cloud ⚡", delegate
                        {
                            ui.CloudMode = true;
                            ui.UpdateModeButton();
                            Run(question);
                        }));
                    }

                    btns.Add(new KeyValuePair<string, Action>("Claude", delegate { Shell(Matcher.AiUrl("claude", question)); }));
                    btns.Add(new KeyValuePair<string, Action>("ChatGPT", delegate { Shell(Matcher.AiUrl("chatgpt", question)); }));
                    btns.Add(new KeyValuePair<string, Action>("Gemini", delegate { try { Clipboard.SetText(question); } catch { } Shell(Matcher.AiUrl("gemini", question)); }));
                    btns.Add(new KeyValuePair<string, Action>("Close", delegate { ui.Close_(); }));

                    ui.SetButtons(btns.ToArray());
                    history.Add(new KeyValuePair<string, string>(question, a));
                    while (history.Count > 5) history.RemoveAt(0);
                    History("qa", FirstSentence(a) + " [" + providerNote + "]");
                    Say(FirstSentence(a));
                    ui.HideAfter(0);
                    ui.AllowFollowUp();
                    next();
                });
            });
        }

        static string AskCloudChain(Settings cfg, string question, string context, List<KeyValuePair<string, string>> hist, out string providerUsed, out string lastErr)
        {
            providerUsed = null;
            lastErr = null;
            const string sys = "You are Pip, a friendly and highly capable desktop companion on the user's Windows laptop. You have real-time awareness of the user's desktop, live to-dos, focus sessions, and screen context. Answer clearly, accurately and concisely (under 130 words unless detail is explicitly requested). Plain text only, no markdown headings.";
            string prompt = question + context;

            // 1. Groq
            string groqKey = cfg.GroqKey.Length > 0 ? cfg.GroqKey : (cfg.FastBase.Contains("groq.com") ? cfg.FastKey : "");
            if (groqKey.Length > 0)
            {
                try
                {
                    string model = !string.IsNullOrEmpty(cfg.GroqChatModel) ? cfg.GroqChatModel : "llama-3.3-70b-versatile";
                    string resp = Ai.Chat("https://api.groq.com/openai/v1", groqKey, model, sys, hist, prompt, 800, false, 25000);
                    if (!string.IsNullOrWhiteSpace(resp))
                    {
                        providerUsed = "Groq (" + model + ")";
                        return resp;
                    }
                }
                catch (Exception ex) { lastErr = "Groq: " + ex.Message; }
            }

            // 2. Google AI Studio (Gemini)
            if (cfg.GeminiKey.Length > 0)
            {
                try
                {
                    string model = !string.IsNullOrEmpty(cfg.GeminiChatModel) ? cfg.GeminiChatModel : "gemini-2.0-flash";
                    string resp = Ai.Chat("https://generativelanguage.googleapis.com/v1beta/openai", cfg.GeminiKey, model, sys, hist, prompt, 800, false, 25000);
                    if (!string.IsNullOrWhiteSpace(resp))
                    {
                        providerUsed = "Gemini (" + model + ")";
                        return resp;
                    }
                }
                catch (Exception ex) { lastErr = "Gemini: " + ex.Message; }
            }

            // 3. OpenRouter
            if (cfg.OpenRouterKey.Length > 0)
            {
                try
                {
                    string model = !string.IsNullOrEmpty(cfg.OpenRouterModel) ? cfg.OpenRouterModel : "meta-llama/llama-3.3-70b-instruct:free";
                    string resp = Ai.Chat("https://openrouter.ai/api/v1", cfg.OpenRouterKey, model, sys, hist, prompt, 800, false, 25000);
                    if (!string.IsNullOrWhiteSpace(resp))
                    {
                        providerUsed = "OpenRouter (" + model + ")";
                        return resp;
                    }
                }
                catch (Exception ex) { lastErr = "OpenRouter: " + ex.Message; }
            }

            // 4. Nvidia NIM
            if (cfg.NvidiaNimKey.Length > 0)
            {
                try
                {
                    string model = !string.IsNullOrEmpty(cfg.NvidiaNimModel) ? cfg.NvidiaNimModel : "meta/llama-3.3-70b-instruct";
                    string resp = Ai.Chat("https://integrate.api.nvidia.com/v1", cfg.NvidiaNimKey, model, sys, hist, prompt, 800, false, 25000);
                    if (!string.IsNullOrWhiteSpace(resp))
                    {
                        providerUsed = "Nvidia NIM (" + model + ")";
                        return resp;
                    }
                }
                catch (Exception ex) { lastErr = "Nvidia NIM: " + ex.Message; }
            }

            // 5. Smart Lane (if cloud)
            if (cfg.SmartBase.Length > 0 && cfg.SmartModel.Length > 0 && !cfg.SmartBase.Contains("localhost"))
            {
                try
                {
                    string resp = Ai.Chat(cfg.SmartBase, cfg.SmartKey, cfg.SmartModel, sys, hist, prompt, 800, false, 30000);
                    if (!string.IsNullOrWhiteSpace(resp))
                    {
                        providerUsed = "Smart Lane (" + cfg.SmartModel + ")";
                        return resp;
                    }
                }
                catch (Exception ex) { lastErr = "Smart Lane: " + ex.Message; }
            }

            return null;
        }

        // ------------------------------------------------------------------ v5.2: phone link setup guide
        void PhoneLinkSetup(Action next)
        {
            var rows = new List<CardRow>();
            rows.Add(new CardRow { Head = "Phone Link Setup", Section = true });
            rows.Add(new CardRow { Head = "1. Open Phone Link", Sub = "Search 'Phone Link' in Start menu and pair your Android phone", Dot = Theme.Accent });
            rows.Add(new CardRow { Head = "2. Set as default for calls", Sub = "Settings -> Apps -> Default apps -> search 'tel' -> Phone Link", Dot = Theme.Accent });
            rows.Add(new CardRow { Head = "3. Turn off sound and banner", Sub = "Phone Link Notifications -> OFF sound and banner (keep center)", Dot = Theme.Accent });
            rows.Add(new CardRow { Head = "4. Fill contacts.txt", Sub = "Mom = +91 XXXXX XXXXX  (one contact per line)", Dot = Theme.Accent });
            rows.Add(new CardRow { Head = "5. Test it", Sub = "Say 'call Mom' -- Pip dials via Phone Link", Dot = Theme.Green });
            ui.Close_();
            app.ShowCard("Phone Link Setup", Theme.Accent, rows, 0,
                new KeyValuePair<string, Action>("Edit contacts", delegate { Assistant.OpenContacts(); app.HideCard(); }),
                new KeyValuePair<string, Action>("Open Phone Link", delegate { try { Process.Start(new ProcessStartInfo("ms-phone:") { UseShellExecute = true }); } catch { } app.HideCard(); }),
                new KeyValuePair<string, Action>("Close", delegate { app.HideCard(); }));
            History("setup", "phone link setup guide shown");
            next();
        }
    }
}
