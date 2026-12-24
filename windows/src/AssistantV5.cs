using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using FormsTimer = System.Windows.Forms.Timer;

namespace DeskPip
{
    // v5 commands: calls (R4) and the screen-aware co-worker (R3).
    sealed partial class Assistant
    {
        // ------------------------------------------------------------------ R4: "call Mom"
        void Call(Step s, int my, Action next)
        {
            var c = Contacts.Find(s.Target);
            if (c == null)
            {
                Contacts.EnsureFile();
                ui.Log("✗ I don't have a number for “" + s.Target + "”. Add it to contacts.txt (e.g. Mom = +91 98765 43210).");
                ui.SetButtons(new KeyValuePair<string, Action>("Edit contacts", delegate { OpenContacts(); ui.Close_(); }),
                              new KeyValuePair<string, Action>("Close", delegate { ui.Close_(); }));
                bodyHasReply = true;
                ui.HideAfter(0);
                next();
                return;
            }
            string name = c.Value.Key, number = Contacts.Dialable(c.Value.Value);
            bool wa = s.Engine == "whatsapp";
            // a 3-second chance to cancel, in case Pip misheard the name
            int left = 3;
            bool cancelled = false;
            ui.Log("Calling " + name + " (" + number + ")" + (wa ? " on WhatsApp" : " via Phone Link") + "…");
            var t = new FormsTimer { Interval = 1000 };
            Action dial = delegate
            {
                t.Stop(); t.Dispose();
                if (cancelled || my != session) return;
                ui.SetButtons();
                Dial(name, number, wa);
            };
            ui.SetButtons(new KeyValuePair<string, Action>("Call now", dial),
                          new KeyValuePair<string, Action>("Cancel", delegate { cancelled = true; t.Stop(); ui.Log("Cancelled."); ui.SetButtons(); ui.HideAfter(1500); }));
            ui.SetState("CALLING IN " + left + "…", Theme.Green, false);
            t.Tick += delegate
            {
                left--;
                if (left > 0) { ui.SetState("CALLING IN " + left + "…", Theme.Green, false); return; }
                dial();
            };
            t.Start();
            bodyHasReply = true;
            ui.HideAfter(0);
            next();
        }

        void Dial(string name, string number, bool whatsapp)
        {
            if (!whatsapp)
            {
                if (Shell("tel:" + number)) ui.Log("✓ Calling " + name + " (Phone Link must be your default app for phone calls).");
                else ui.Log("✗ Windows has no app for phone calls. Set Phone Link as the default for TEL in Settings → Apps → Default apps.");
                History("call", "called " + name);
                ui.SetState("DONE", Theme.Green, false);
                ui.HideAfter(4000);
                return;
            }
            // WhatsApp (experimental): open the chat, then press its call button
            Shell("whatsapp://send?phone=" + number.TrimStart('+'));
            ui.Log("… Opening your WhatsApp chat with " + name);
            int my = session;
            ThreadPool.QueueUserWorkItem(delegate
            {
                Thread.Sleep(2500);
                bool ok = UiAuto.Press("WhatsApp", new[] { "Voice call", "Audio call" }, 4000);
                app.Ui(delegate
                {
                    if (my != session) return;
                    ui.Log(ok ? "✓ WhatsApp is calling " + name + "." : "Press the call button in WhatsApp (I couldn't find it" + (UiAuto.Available ? "" : ": this build has no UI Automation") + ").");
                    History("call", "WhatsApp call to " + name + (ok ? "" : " (opened chat only)"));
                    ui.HideAfter(4000);
                });
            });
        }

        public static void OpenContacts()
        {
            Contacts.EnsureFile();
            try { Process.Start("notepad.exe", "\"" + Briefing.ContactsFile + "\""); } catch { }
        }

        // ------------------------------------------------------------------ R3: screen-aware co-worker
        static string ToolName(string engine)
        {
            switch (engine)
            {
                case "chatgpt": return "ChatGPT";
                case "claude": return "Claude";
                case "perplexity": return "Perplexity";
                default: return "Gemini";
            }
        }

        static string Deliverable(string what)
        {
            switch (what)
            {
                case "video": case "clip": case "animation": return "generate a short video";
                case "diagram": case "flowchart": case "mindmap": case "chart": case "infographic": return "draw a clear " + what + " (as an artifact / Mermaid diagram)";
                case "slides": case "slide": case "slidedeck": case "presentation": case "deck": return "build a slide deck";
                case "quiz": return "make a quiz"; case "flashcards": return "make flashcards";
                case "email": return "write an email"; case "reply": return "write a reply";
                case "post": case "tweet": case "linkedinpost": return "write a social media post";
                case "summary": return "write a summary"; case "code": return "write the code";
                case "research": return "research it with sources";
                case "ask": return "help with the request";
                default: return "generate an image";
            }
        }

        static string DoneLine(string what, string tool)
        {
            switch (what)
            {
                case "video": case "clip": case "animation": return "Video is generating in " + tool;
                case "diagram": case "flowchart": case "mindmap": case "chart": case "infographic": return tool + " is drawing the " + what;
                case "slides": case "slide": case "slidedeck": case "presentation": case "deck": return tool + " is building the slides";
                case "research": return tool + " is researching it";
                case "ask": return "Asked " + tool;
                case "email": case "reply": case "post": case "tweet": case "linkedinpost": case "summary": case "quiz": case "flashcards": case "code": return tool + " is writing it";
                default: return "Image is generating in " + tool;
            }
        }

        void CoWork(Step s, int my, Action next)
        {
            string tool = ToolName(s.Engine);
            ui.SetState("READING YOUR SCREEN…", Theme.Purple, true);
            app.Mascot.Brain.Thinking = true;
            // 1) what you're looking at: window title, selected text, and the visible text (UI Automation)
            string title = "";
            if (target != IntPtr.Zero) { var sb = new StringBuilder(256); Native.GetWindowText(target, sb, 256); title = sb.ToString(); }
            string sel = GrabSelection();
            IntPtr h = target;
            Settings cfg = Cfg;
            string said = s.Query, what = s.Target, deliver = Deliverable(s.Target);
            ui.SetState("WRITING THE PROMPT ON THIS PC…", Theme.Purple, true);
            ThreadPool.QueueUserWorkItem(delegate
            {
                string vis = sel.Length >= 200 ? "" : UiAuto.VisibleText(h, 3500);
                string ctx = "Window: " + title + "\n" +
                    (sel.Length > 0 ? "Selected text:\n" + Cut(sel, 3000) + "\n\n" : "") +
                    (vis.Length > 0 ? "Visible on screen:\n" + Cut(vis, 3000) : "");
                // 2) the LOCAL model writes the prompt (the context may be private)
                string why;
                string prompt = LocalAi.Chat(cfg,
                    "You turn what someone is looking at into ONE ready-to-send prompt for " + tool + ". " +
                    "Write it so " + tool + " can " + deliver + " without seeing their screen: keep the key facts, names and wording from the context that matter" +
                    (what.Length == 0 || deliver.Contains("image") ? "; for images describe subject, style, composition, colours and mood" : "") +
                    ". Output only the prompt text: no preamble, no quotes, under 150 words.",
                    "The user said: \"" + said + "\"\n\n" + ctx, 350, 150000, out why);
                string note = null;
                if (string.IsNullOrWhiteSpace(prompt))
                {
                    // no local model: a plain template (nothing extra leaves the PC beyond what you're sending to the tool)
                    string basis = sel.Length > 0 ? sel : vis.Length > 0 ? vis : title;
                    prompt = Capital(said) + ".\n\nContext:\n" + Cut(basis, 1200);
                    note = "(Local model unavailable: " + why + ". Used a simple prompt.)";
                }
                prompt = Cut(prompt.Trim().Trim('"'), 1500);
                app.Ui(delegate
                {
                    app.Mascot.Brain.Thinking = false;
                    if (my != session) return;
                    // 3) open the tool with the prompt filled in (it usually sends by itself), copy it as a backup
                    try { Clipboard.SetText(prompt); } catch { }
                    string url = s.Engine == "perplexity" ? Matcher.SearchUrl("perplexity", prompt) : Matcher.AiUrl(s.Engine, prompt);
                    Shell(url);
                    ui.SetState("DONE", Theme.Green, false);
                    ui.ShowReply(prompt);
                    ui.Log("✓ " + DoneLine(what, tool) + " (prompt copied: Ctrl+V if the box is empty)" + (note != null ? "\r\n" + note : ""));
                    bodyHasReply = true;
                    ui.SetButtons(new KeyValuePair<string, Action>("Copy prompt", delegate { try { Clipboard.SetText(prompt); } catch { } }),
                                  new KeyValuePair<string, Action>("Close", delegate { ui.Close_(); }));
                    History("cowork", what + " → " + tool + (note != null ? " (template)" : " (local prompt)"));
                    Say(DoneLine(what, tool));
                    ui.HideAfter(0);
                    next();
                });
            });
        }

        static string Cut(string s, int n) { s = s ?? ""; return s.Length > n ? s.Substring(0, n) : s; }
        static string Capital(string s) { return string.IsNullOrEmpty(s) ? s : char.ToUpper(s[0]) + s.Substring(1); }
    }
}
