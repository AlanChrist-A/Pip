using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Media;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using FormsTimer = System.Windows.Forms.Timer;

namespace DeskPip
{
    // Wires everything together: settings, the mascot, orbit popup, bubble, menu, reminders and
    // the 1-second housekeeping tick.
    sealed class App
    {
        public readonly Settings Cfg;
        public readonly MascotForm Mascot;
        public readonly NotionStore Notion;
        public readonly LocalReminders Local = new LocalReminders();
        public readonly ReminderScheduler Sched = new ReminderScheduler();
        public readonly FocusTimer Focus = new FocusTimer();
        public readonly CpuMeter Cpu = new CpuMeter();
        public Assistant Assistant;
        public Briefing Brief;
        public PhoneLink Phone;
        public readonly FocusGuard Guard = new FocusGuard();          // v5.1
        public readonly AppSampler Sampler = new AppSampler();
        CardForm card;
        DateTime lastRoutineCheck = DateTime.Now, routinesWritten = DateTime.MinValue;
        readonly HashSet<string> suggestedToday = new HashSet<string>();
        DateTime suggestDay = DateTime.Now.Date;
        public bool MenuOpen, DialogOpen;
        public readonly float K;

        OrbitForm orbit;
        BubbleForm bubble;
        readonly FormsTimer house = new FormsTimer();
        readonly Random rnd = new Random();
        int houseTick;
        DateTime orbitHiddenAt = DateTime.MinValue, snoozeUntil = DateTime.MinValue;
        bool warned20, warned10, exiting, trimPending, fsHidden;
        string lastMsg = "";

        public App()
        {
            Cfg = Settings.Load();
            if (Cfg.FirstRun) Cfg.Save();
            Cfg.ApplyAutoStart();
            Focus.Minutes = Cfg.FocusMinutes;
            using (var g = Graphics.FromHwnd(IntPtr.Zero)) K = g.DpiX / 96f;
            Notion = new NotionStore(Ui, () => Cfg);
            Notion.Changed += RefreshOrbit;
            Mascot = new MascotForm(this);
            house.Interval = 1000;
            house.Tick += House;
            Cpu.Sample();
        }

        public void Ui(Action a)
        {
            try { if (Mascot.IsHandleCreated && !Mascot.IsDisposed) Mascot.BeginInvoke(a); }
            catch { }
        }

        public void OnMascotReady()
        {
            house.Start();
            Assistant = new Assistant(this);
            Assistant.Start();
            Brief = new Briefing(this);
            Brief.Start();
            Phone = new PhoneLink(this, Ui);
            Phone.Start();
            // Restore calm mode from settings (suppresses wandering if it was active at last exit).
            if (Cfg.CalmMode) Mascot.Brain.Wander = false;
            // v5.1: learn routines + index the vault in the background, a little after startup
            Later(120000, delegate { PersonalRefresh(); });
            Later(3500, delegate
            {
                if (Cfg.FirstRun)
                    Say("Hi, I'm Pip! Click me for your day, press " + Cfg.VoiceHotkey + " to talk to me, right-click for settings.", 8000);
                if (Notion.Configured) Notion.Refresh();
            });
            Later(8000, Native.TrimMemory);
        }

        void Later(int ms, Action a)
        {
            var t = new FormsTimer { Interval = ms };
            t.Tick += delegate { t.Stop(); t.Dispose(); a(); };
            t.Start();
        }

        bool OrbitOpen { get { return orbit != null && orbit.IsOpen; } }

        // ------------------------------------------------------------- to-dos + reminders
        // Your own reminders and Notion to-dos in one list: soonest deadline first, ticked items last.
        public List<TodoItem> AllTodos()
        {
            var all = new List<TodoItem>();
            all.AddRange(Local.Items);
            all.AddRange(Notion.Items);
            var order = new Dictionary<TodoItem, int>();
            for (int i = 0; i < all.Count; i++) order[all[i]] = i;
            all.Sort(delegate (TodoItem a, TodoItem b)
            {
                int ga = a.Checked ? 2 : a.Due.HasValue ? 0 : 1, gb = b.Checked ? 2 : b.Due.HasValue ? 0 : 1;
                if (ga != gb) return ga.CompareTo(gb);
                if (ga == 0) { int c = a.Due.Value.CompareTo(b.Due.Value); if (c != 0) return c; }
                return order[a].CompareTo(order[b]);
            });
            if (Cfg.HideCompleted) all.RemoveAll(t => t.Checked && !t.Pending);
            return all;
        }

        // Live state snapshot of DeskPip for context-aware AI answering
        public string ContextSnapshot()
        {
            var sb = new StringBuilder();
            sb.Append("Current Time: ").Append(DateTime.Now.ToString("dddd, d MMMM yyyy, HH:mm")).Append("\n");

            // Focus and workspace
            if (Focus.Active && Focus.Running)
                sb.Append("Focus Session: Active (").Append(Focus.Minutes).Append("m target, ").Append(Focus.Text).Append(" remaining)\n");
            else if (Focus.Active)
                sb.Append("Focus Session: Paused (").Append(Focus.Text).Append(" remaining)\n");

            if (Guard.FocusMinutesToday > 0)
                sb.Append("Focus Logged Today: ").Append(Guard.FocusMinutesToday).Append(" minutes\n");
            if (Guard.DistractionsToday > 0)
                sb.Append("Distractions Today: ").Append(Guard.DistractionsToday).Append("\n");
            if (Guard.WorkActive && !string.IsNullOrEmpty(Guard.Workspace))
                sb.Append("Active Workspace: ").Append(Guard.Workspace).Append("\n");

            // Music / Media
            try
            {
                var tr = Media.Now();
                if (tr != null && !tr.Paused && !string.IsNullOrEmpty(tr.Title))
                    sb.Append("Now Playing: ").Append(tr.Title).Append("\n");
            }
            catch { }

            // Todos summary & details
            var todos = AllTodos();
            int openCount = 0, doneCount = 0, lateCount = 0;
            var openItems = new List<string>();
            var doneItems = new List<string>();

            foreach (var t in todos)
            {
                if (t.Checked)
                {
                    doneCount++;
                    if (doneItems.Count < 6) doneItems.Add(t.Text);
                }
                else
                {
                    openCount++;
                    string dueInfo = "";
                    if (t.Due.HasValue)
                    {
                        if (t.Left.TotalSeconds < 0) { lateCount++; dueInfo = " [OVERDUE: " + t.Badge + "]"; }
                        else dueInfo = " [Due: " + (t.AllDay ? t.Due.Value.ToString("ddd d MMM") : t.Due.Value.ToString("ddd d MMM, HH:mm")) + "]";
                    }
                    if (openItems.Count < 10) openItems.Add(t.Text + dueInfo);
                }
            }

            sb.Append("To-dos: ").Append(openCount).Append(" open");
            if (lateCount > 0) sb.Append(" (").Append(lateCount).Append(" overdue)");
            sb.Append(", ").Append(doneCount).Append(" completed\n");

            if (openItems.Count > 0)
            {
                sb.Append("Open Tasks:\n");
                foreach (var it in openItems) sb.Append("- ").Append(it).Append("\n");
                if (openCount > openItems.Count) sb.Append("- ... and ").Append(openCount - openItems.Count).Append(" more\n");
            }

            if (doneItems.Count > 0)
            {
                sb.Append("Completed Today / Recent:\n");
                foreach (var it in doneItems) sb.Append("- [done] ").Append(it).Append("\n");
            }

            // Power / Battery
            try
            {
                var p = PowerInfo.Read();
                if (p != null && p.HasBattery && p.Percent >= 0)
                    sb.Append("Battery: ").Append(p.Percent).Append("%").Append(p.Charging ? " (Charging)" : (p.OnAC ? " (Plugged in)" : "")).Append("\n");
            }
            catch { }

            return sb.ToString().TrimEnd();
        }

        public void ToggleTodo(TodoItem it)
        {
            if (it.Local)
            {
                it.Checked = !it.Checked;
                Local.Save();
                if (it.Checked) { Mascot.Brain.Perform(Act.Happy); }
                RefreshOrbit();
            }
            else
            {
                bool done = !it.Checked;
                Notion.Toggle(it);
                if (done) Mascot.Brain.Perform(Act.Happy);
            }
        }

        public void AddReminder()
        {
            if (DialogOpen) return;
            DialogOpen = true;
            try
            {
                using (var f = new AddReminderForm(K))
                {
                    if (f.ShowDialog() == DialogResult.OK)
                    {
                        if (Notion.Configured)
                        {
                            // Push the new task to Notion so it appears everywhere.
                            Notion.CreateTodo(f.ResultText, f.ResultDue, f.ResultAllDay);
                        }
                        else
                        {
                            Local.Add(f.ResultText, f.ResultDue, f.ResultAllDay);
                        }
                        Mascot.Brain.Perform(Act.Wave);
                    }
                }
            }
            finally { DialogOpen = false; }
            if (orbit != null && orbit.Visible) { orbit.Activate(); RefreshOrbit(); }
        }

        public void DeleteReminder(TodoItem it) { Local.Remove(it); RefreshOrbit(); }

        // Deletes a Notion-sourced todo both from the local cache and from Notion itself.
        public void DeleteNotionTodo(TodoItem it) { Notion.DeleteItem(it); RefreshOrbit(); }

        // Renames a todo (local or Notion) without changing its due date.
        public void UpdateTodoText(TodoItem it, string newText)
        {
            if (it.Local)
            {
                it.Text = newText;
                Local.Save();
                RefreshOrbit();
            }
            else
            {
                Notion.UpdateText(it, newText);
            }
        }

        // Changes the due date of a todo (local or Notion) without changing its text.
        public void UpdateTodoDue(TodoItem it, DateTime? due, bool allDay)
        {
            if (it.Local)
            {
                it.Due = due;
                it.AllDay = allDay;
                Local.Save();
                RefreshOrbit();
            }
            else
            {
                Notion.UpdateDue(it, due, allDay);
            }
        }

        public void RefreshOrbit()
        {
            if (orbit != null && orbit.Visible) { orbit.RefreshData(false); orbit.Render(); }
        }

        void CheckReminders()
        {
            if (!Cfg.Reminders || !Mascot.Visible || OrbitOpen || MenuOpen || DialogOpen) return;
            if (bubble != null && bubble.Showing) return;
            var items = new List<TodoItem>(Local.Items);
            items.AddRange(Notion.Items);
            TodoItem it = Sched.Next(items);
            if (it == null) return;
            Sched.Mark(it);
            TimeSpan l = it.Left;
            int ms = l.TotalHours < 1 ? 9000 : 7000;
            Say(ReminderScheduler.Message(it), ms);
            if (l.TotalSeconds < 0) Mascot.Brain.Perform(Act.Look);
            else if (l.TotalMinutes <= 10) { Mascot.Brain.Perform(Act.Dash); SystemSounds.Asterisk.Play(); }
            else if (l.TotalHours <= 6) Mascot.Brain.Perform(Act.Hop);
            else Mascot.Brain.Perform(Act.Wave);
        }

        // ------------------------------------------------------------- focus timer
        public void OnFocusChanged()
        {
            Mascot.Brain.Focus = Focus.Running;
            if (!Focus.Active && Cfg.FocusMinutes != Focus.Minutes) { Cfg.FocusMinutes = Focus.Minutes; Cfg.Save(); }
            if (Focus.Running) Mascot.Brain.Perform(Act.Wake);
        }

        // ------------------------------------------------------------- housekeeping (1 s)
        void House(object sender, EventArgs e)
        {
            houseTick++;
            Cpu.Sample();
            if (exiting) return;

            bool snoozed = DateTime.Now < snoozeUntil;
            if (houseTick % 2 == 0) fsHidden = Cfg.HideInFullscreen && FullscreenActive();
            bool show = !snoozed && !fsHidden;
            if (show && !Mascot.Visible) Mascot.Show();
            else if (!show && Mascot.Visible) { Mascot.Hide(); HideBubble(); }

            if (Focus.CheckDone())
            {
                Guard.AddFocus(Focus.Minutes);
                Usage.Add("focus", "focus", Focus.Minutes);
                Mascot.Brain.Focus = false;
                Mascot.Brain.Perform(Act.Dance);
                SystemSounds.Asterisk.Play();
                Say("Focus session done! " + Focus.Minutes + " minutes of pure work. Take a 5-minute break.", 9000);
                RefreshOrbit();
            }

            if (Mascot.Visible) Mascot.KeepOnTop();
            if (houseTick % 5 == 0) Mascot.Relayout(false);
            if (houseTick % 20 == 0) CheckBattery();
            if (houseTick % 15 == 0) CheckReminders();
            if (houseTick % 900 == 0 && Notion.Configured && !OrbitOpen) Notion.Refresh();
            if (trimPending && (DateTime.Now - orbitHiddenAt).TotalSeconds > 3) { trimPending = false; Native.TrimMemory(); }
            if (houseTick % 60 == 0) Sampler.Sample(Cfg, IdleSeconds() > 300);
            if (houseTick % 5 == 0) GuardCheck();
            if (houseTick % 300 == 0) RoutineCheck();
            if (houseTick % 21600 == 0) PersonalRefresh();
            if (houseTick % 60 == 0) EveningNewsCheck();
            if (houseTick % 60 == 0) MorningBriefCheck();
        }

        // v5.2: at the user's chosen evening time, run a news-only briefing once per day.
        string lastEveningDay = "";
        void EveningNewsCheck()
        {
            if (!Cfg.News || Brief == null) return;
            string today = DateTime.Now.ToString("yyyy-MM-dd");
            if (lastEveningDay == today) return;
            int hh = 19, mm = 0;
            string[] parts = (Cfg.EveningNewsTime ?? "19:00").Split(':');
            if (parts.Length >= 2) { int.TryParse(parts[0], out hh); int.TryParse(parts[1], out mm); }
            int nowMins = DateTime.Now.Hour * 60 + DateTime.Now.Minute;
            int target = hh * 60 + mm;
            if (nowMins >= target && nowMins < target + 5)
            {
                lastEveningDay = today;
                Brief.Run(false, true);
            }
        }

        // v5.3: the morning briefing (with news) at 9 am if opening the lid earlier hasn't already done it today.
        string lastMorningDay = "";
        void MorningBriefCheck()
        {
            if (!Cfg.Briefing || Brief == null) return;
            string today = DateTime.Now.ToString("yyyy-MM-dd");
            if (lastMorningDay == today || Cfg.LastNewsDay == today) return;
            int h = DateTime.Now.Hour;
            if (h >= 9 && h < 12) { lastMorningDay = today; Brief.Run(false, false); }
        }

        bool FullscreenActive()
        {
            int state;
            // 2 = full-screen app / presentation settings, 3 = Direct3D full screen, 4 = presentation mode
            if (Native.SHQueryUserNotificationState(out state) == 0 && (state == 2 || state == 3 || state == 4)) return true;
            IntPtr fg = Native.GetForegroundWindow();
            if (fg == IntPtr.Zero || fg == Native.GetDesktopWindow() || fg == Native.GetShellWindow()) return false;
            if (fg == Mascot.Handle || (orbit != null && orbit.IsHandleCreated && fg == orbit.Handle)) return false;
            string cls = Native.ClassOf(fg);
            if (cls == "WorkerW" || cls == "Progman" || cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd") return false;
            Native.RECT r;
            if (!Native.GetWindowRect(fg, out r)) return false;
            Rectangle b = Screen.FromHandle(fg).Bounds;
            return r.Left <= b.Left && r.Top <= b.Top && r.Right >= b.Right && r.Bottom >= b.Bottom;
        }

        void CheckBattery()
        {
            PowerInfo p = PowerInfo.Read();
            if (!p.HasBattery || p.OnAC || p.Percent < 0) { warned20 = warned10 = false; return; }
            if (!Cfg.BatteryAlerts || !Mascot.Visible) return;
            if (p.Percent <= 10 && !warned10)
            {
                warned10 = warned20 = true;
                Say("Battery at " + p.Percent + "%! Plug in now, it's getting dark in here.", 9000);
                Mascot.Brain.DoTrick();
            }
            else if (p.Percent <= 20 && !warned20)
            {
                warned20 = true;
                Say("Battery's at " + p.Percent + "%. Maybe grab the charger?", 7000);
            }
        }

        // ------------------------------------------------------------- v5.1 personal
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LASTINPUTINFO i);

        static double IdleSeconds()
        {
            var i = new LASTINPUTINFO { cbSize = 8 };
            if (!GetLastInputInfo(ref i)) return 0;
            return ((uint)Environment.TickCount - i.dwTime) / 1000.0;
        }

        // Focus guard: YouTube/Instagram in front or non-focus music during a focus timer / work workspace.
        void GuardCheck()
        {
            if (!Cfg.Guard || !(Focus.Running || Guard.WorkActive) || !Mascot.Visible) return;
            string title;
            string fg = Sampler.Foreground(out title);
            string msg = Guard.Check(Cfg, Focus.Running, fg, title);
            if (msg == null) return;
            Mascot.Brain.Perform(Act.Look);            // the "eyes" look
            Say(msg, 6000);
        }

        // "You usually start coding mode around now" (learned from your history; once per workspace per day).
        void RoutineCheck()
        {
            if (!Cfg.RoutineHints || Guard.WorkActive || Focus.Running || OrbitOpen || DialogOpen || IdleSeconds() > 300) return;
            if (DateTime.Now.Date != suggestDay) { suggestDay = DateTime.Now.Date; suggestedToday.Clear(); }
            ThreadPool.QueueUserWorkItem(delegate
            {
                string ws = null;
                try { ws = Routines.Suggest(Usage.Read(14)); } catch { }
                if (ws == null) return;
                Ui(delegate
                {
                    if (suggestedToday.Contains(ws.ToLowerInvariant())) return;
                    suggestedToday.Add(ws.ToLowerInvariant());
                    var w = Workspaces.Find(Cfg, ws);
                    if (w == null || Assistant == null) return;
                    ShowCard("Your usual time", Theme.Purple, new List<CardRow> {
                        new CardRow { Head = "Start " + w.Name + "?", Sub = "You usually start it around now.", Dot = Theme.Purple } }, 60000,
                        new KeyValuePair<string, Action>("Start", delegate { HideCard(); Assistant.RunWorkspaceFromCard(w); }),
                        new KeyValuePair<string, Action>("Not now", delegate { HideCard(); }));
                    Mascot.Brain.Perform(Act.Wave);
                });
            });
        }

        // Rewrites Pip/Routines.md and brings the smart-search index up to date (background, low priority).
        void PersonalRefresh()
        {
            if (!Cfg.Obsidian) return;
            Settings c = Cfg;
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    if (Vault.Pip(c) == null) return;
                    Workspaces.EnsureFile(c);
                    if ((DateTime.Now - routinesWritten).TotalHours >= 6) { Routines.Write(c); routinesWritten = DateTime.Now; }
                    string why;
                    if (c.VaultSearch && LocalAi.Running(c.LocalBase)) VaultSearch.Update(c, 600000, out why);
                }
                catch { }
                Ui(delegate { Native.TrimMemory(); });
            });
        }

        public void ShowCard(string title, Color dot, List<CardRow> rows, int ms, params KeyValuePair<string, Action>[] buttons)
        {
            if (card == null) card = new CardForm(K);
            HideBubble();
            card.ShowCard(title, dot, rows, Mascot.CenterX, Mascot.Lane.Top, ms, buttons);
        }

        public void HideCard() { if (card != null) card.Close_(); }

        // ------------------------------------------------------------- orbit popup
        public Action PendingBrief;               // a scheduled briefing waiting for a click on Pip
        public DateTime PendingBriefAt;

        public void TogglePanel()
        {
            if (PendingBrief != null && !OrbitOpen)
            {
                var p = PendingBrief; PendingBrief = null;
                if ((DateTime.Now - PendingBriefAt).TotalHours < 4) { p(); return; }
            }
            if (Assistant != null) Assistant.StopSpeaking();
            if (OrbitOpen) { HideOrbit(); return; }
            if ((DateTime.Now - orbitHiddenAt).TotalMilliseconds < 350) return;   // this click just closed it
            HideBubble();
            if (orbit == null) orbit = new OrbitForm(this, K);
            Mascot.Brain.Frozen = true;
            if (Notion.Configured) Notion.RefreshIfStale(60);
            orbit.ShowAt(Mascot.CenterX, Mascot.Lane.Top);
        }

        public void HideOrbit()
        {
            if (!OrbitOpen) return;
            orbitHiddenAt = DateTime.Now;
            orbit.CloseAnimated();
            Mascot.Brain.Frozen = false;
        }

        public void OnOrbitHidden()
        {
            orbitHiddenAt = DateTime.Now;
            trimPending = true;
        }

        // ------------------------------------------------------------- bubble
        public void OnHoverStart()
        {
            if (!Cfg.HoverMessages || MenuOpen || OrbitOpen) return;
            if (bubble != null && bubble.Showing) { bubble.Extend(3500); return; }
            Say(PickMessage(), 3800);
        }

        public void OnHoverEnd()
        {
            if (bubble != null) bubble.HideSoon(1200);
        }

        public void Say(string text, int ms)
        {
            if (!Mascot.Visible || exiting) return;
            if (bubble == null) bubble = new BubbleForm(K);
            bubble.Say(text, Mascot.CenterX, Mascot.Lane.Top, ms);
        }

        public void HideBubble() { if (bubble != null) bubble.HideNow(); }

        static readonly string[] General =
        {
            "Beep boop. Systems nominal, vibes immaculate.",
            "I've walked this taskbar 400 times. Still not bored.",
            "Hydration check! Go sip some water.",
            "Compiling courage... 100%.",
            "Friendly reminder: Ctrl+S is free.",
            "I run on almost zero CPU and pure enthusiasm.",
            "Stretch break? Your spine sent me.",
            "404: worries not found.",
            "You're doing great. I checked the logs.",
            "Today's forecast: 100% chance of shipping.",
            "My antenna says something good is loading.",
            "Shh... I'm debugging the universe.",
            "Rebooting my smile... done!",
            "One task at a time. I believe in you.",
            "If it works, don't touch it. If it doesn't, don't panic.",
            "Small robot, big standards.",
            "Plot twist: it was a missing semicolon.",
            "High five! ...okay, imagine my arm is longer.",
            "Drag me around if you want. I enjoy the ride.",
            "Eyes up, shoulders down, breathe out. Better?",
            "Fun fact: my antenna is 90% decoration, 10% wifi.",
            "Click me and pick Inbox, System or Flow. I keep it all in orbit.",
            "Did you know you can just talk to me? Try the talk shortcut.",
            "Say \u201Copen Spotify and play lofi\u201D. I'll start before you finish.",
        };

        string PickMessage()
        {
            if (Focus.Running) return "Focus mode: " + Focus.Text + " left. You've got this, I'm not moving an inch.";
            if (rnd.Next(5) == 0) return "Press " + Cfg.VoiceHotkey + " to talk to me, or " + Cfg.TypeHotkey + " to type a command.";

            var ctx = new List<string>();
            int hour = DateTime.Now.Hour;
            if (hour < 5) ctx.Add("It's " + DateTime.Now.ToString("HH:mm") + ". Sleep is also a productivity tool.");
            else if (hour < 8) ctx.Add("Early bird mode activated. Respect.");
            else if (hour >= 13 && hour < 14) ctx.Add("Lunch o'clock? I can't eat, but you can.");
            else if (hour >= 22) ctx.Add("Late-night session? I'll keep watch.");

            PowerInfo p = PowerInfo.Read();
            if (p.HasBattery && p.Percent >= 0)
            {
                if (p.Charging) ctx.Add("Charging at " + p.Percent + "%. Nom nom electrons.");
                else if (!p.OnAC && p.Percent < 30) ctx.Add("Battery at " + p.Percent + "%. Charger nearby?");
            }
            if (Cpu.Value > 80) ctx.Add("CPU's at " + (int)Cpu.Value + "%. Your laptop is sweating. So am I.");
            else if (Cpu.Value >= 0 && Cpu.Value < 8) ctx.Add("CPU's chilling at " + (int)Cpu.Value + "%. Same energy.");

            TodoItem next = null;
            int open = 0;
            foreach (var t in AllTodos())
            {
                if (t.Checked) continue;
                open++;
                if (t.Due.HasValue && (next == null || t.Due.Value < next.Due.Value)) next = t;
            }
            if (next != null) ctx.Add("Next deadline: “" + ReminderScheduler.Short(next.Text, 36) + "”, " + (next.Left.TotalSeconds < 0 ? "overdue!" : "due in " + next.Badge + "."));
            if (open > 0) ctx.Add(open + " to-do" + (open == 1 ? "" : "s") + " left. Let's knock one out!");
            else if (Notion.Items.Count + Local.Items.Count > 0) ctx.Add("All to-dos done. Absolute legend.");
            else if (!Notion.Configured && rnd.Next(4) == 0) ctx.Add("Connect me to Notion and I'll guard your to-dos. Right-click → Settings.");

            long up = (long)(Native.GetTickCount64() / 1000UL);
            if (up > 8 * 3600) ctx.Add("Your laptop's been up " + Fmt.Duration(up) + ". It deserves a restart someday.");

            string pick = lastMsg;
            for (int i = 0; i < 6 && pick == lastMsg; i++)
                pick = ctx.Count > 0 && rnd.Next(100) < 45 ? ctx[rnd.Next(ctx.Count)] : General[rnd.Next(General.Length)];
            lastMsg = pick;
            return pick;
        }

        // ------------------------------------------------------------- calm mode
        // When calm mode is on Pip locks in place: no wandering, no self-repositioning.
        public void SetCalmMode(bool on)
        {
            Cfg.CalmMode = on;
            Cfg.Save();
            Mascot.Brain.Wander = !on && Cfg.Wander;
            if (on) Mascot.Brain.Hold();
        }

        // ------------------------------------------------------------- right-click menu
        ContextMenuStrip NewMenu()
        {
            var m = new ContextMenuStrip();
            m.Renderer = new ToolStripProfessionalRenderer(new DarkColors());
            m.BackColor = Theme.Card;
            m.ForeColor = Theme.Text;
            m.Font = new Font("Segoe UI", 9f);
            m.ShowImageMargin = true;
            // Close the menu when you click anywhere else or switch to another window
            // (menus opened from a taskbar buddy don't always do this on their own).
            var watch = new FormsTimer { Interval = 60 };
            bool wasDown = true;
            IntPtr fgAtOpen = IntPtr.Zero;
            watch.Tick += delegate
            {
                bool down = (GetAsyncKeyState(0x01) & 0x8000) != 0 || (GetAsyncKeyState(0x02) & 0x8000) != 0 || (GetAsyncKeyState(0x04) & 0x8000) != 0;
                bool pressed = down && !wasDown;
                wasDown = down;
                IntPtr fg = Native.GetForegroundWindow();
                bool switched = fg != fgAtOpen && fg != IntPtr.Zero && !OwnWindow(fg);
                if ((pressed && !InsideMenus(m, Cursor.Position)) || switched) m.Close(ToolStripDropDownCloseReason.AppClicked);
            };
            m.Opened += delegate { MenuOpen = true; fgAtOpen = Native.GetForegroundWindow(); wasDown = true; watch.Start(); };
            m.Closed += delegate
            {
                watch.Stop();
                watch.Dispose();
                MenuOpen = false;
                Later(500, delegate { m.Dispose(); });
            };
            return m;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);

        static bool InsideMenus(ToolStrip strip, Point p)
        {
            if (strip.Visible && strip.Bounds.Contains(p)) return true;
            foreach (ToolStripItem it in strip.Items)
            {
                var mi = it as ToolStripMenuItem;
                if (mi != null && mi.HasDropDownItems && mi.DropDown.Visible && InsideMenus(mi.DropDown, p)) return true;
            }
            return false;
        }

        bool OwnWindow(IntPtr h)
        {
            uint pid;
            Native.GetWindowThreadProcessId(h, out pid);
            return pid == (uint)Process.GetCurrentProcess().Id;
        }

        ToolStripMenuItem Item(string text, EventHandler click)
        {
            var i = new ToolStripMenuItem(text);
            i.ForeColor = Theme.Text;
            if (click != null) i.Click += click;
            return i;
        }

        ToolStripMenuItem Toggle(string text, bool value, Action<bool> set)
        {
            var i = Item(text, null);
            i.Checked = value;
            i.Click += delegate { set(!i.Checked); Cfg.Save(); };
            return i;
        }

        ToolStripItem[] SettingsItems()
        {
            return new ToolStripItem[]
            {
                Toggle("Start with Windows", Cfg.AutoStart, v => { Cfg.AutoStart = v; Cfg.ApplyAutoStart(); }),
                Toggle("Wander along the taskbar", Cfg.Wander, v => { Cfg.Wander = v; if (!Cfg.CalmMode) Mascot.Brain.Wander = v; }),
                Toggle("Hover messages", Cfg.HoverMessages, v => { Cfg.HoverMessages = v; if (!v) HideBubble(); }),
                Toggle("Deadline reminders", Cfg.Reminders, v => { Cfg.Reminders = v; }),
                Toggle("Low-battery alerts", Cfg.BatteryAlerts, v => { Cfg.BatteryAlerts = v; }),
                Toggle("Hide during full-screen apps", Cfg.HideInFullscreen, v => { Cfg.HideInFullscreen = v; }),
                Toggle("Hide completed to-dos", Cfg.HideCompleted, v => { Cfg.HideCompleted = v; RefreshOrbit(); }),
                new ToolStripSeparator(),
                Toggle("Voice commands", Cfg.Voice, v => { Cfg.Voice = v; OnAiSettingsChanged(); }),
                Toggle("Wake word \u201CHey Pip\u201D", Cfg.WakeWord, v => { Cfg.WakeWord = v; OnAiSettingsChanged(); }),
                Item("AI & voice setup\u2026", delegate { OpenAiSetup(); }),
                Item("Command history", delegate { try { if (!System.IO.File.Exists(Assistant.HistoryFile)) System.IO.File.WriteAllText(Assistant.HistoryFile, ""); Process.Start("notepad.exe", "\"" + Assistant.HistoryFile + "\""); } catch { } }),
                Item("Forget learned app names", delegate { if (Assistant != null) Assistant.ForgetLearned(); }),
                new ToolStripSeparator(),
                Item("Briefing, private AI & calls…", delegate { OpenBriefSetup(); }),
                Item("Edit contacts (for “call Mom”)", delegate { Assistant.OpenContacts(); }),
                new ToolStripSeparator(),
                Item("Notion setup…", delegate { OpenNotionSetup(); }),
                Phone.Paired ? Item(Phone.Connected ? "Unpair phone (connected)" : "Unpair phone", delegate { Phone.Unpair(); Say("Phone unpaired. Its key no longer works.", 5000); })
                             : Item("Pair phone over USB", delegate { PairPhone(); }),
                Toggle(Phone.HasRelay ? "Reach my phone away from home" : "Reach my phone away from home (no relay set up)", Cfg.PhoneAway && Phone.HasRelay, v => { Cfg.PhoneAway = v; }),
                Toggle("Use Claude from my phone", Cfg.PhoneClaude, v => { Cfg.PhoneClaude = v; if (!v) Phone.Box.Stop(); }),
                Phone.Box.Busy ? Item("Stop the phone's Claude task", delegate { Phone.Box.Stop(); })
                               : Item(Phone.Box.HasPin ? "Change the phone's PIN…" : "Set a PIN to use Claude away from home…", delegate { SetPhonePin(); }),
                Item("Open settings folder", delegate { try { Process.Start("explorer.exe", "\"" + Settings.Dir + "\""); } catch { } }),
            };
        }

        public void ShowMenu(Point at)
        {
            HideBubble();
            HideOrbit();
            ContextMenuStrip m = NewMenu();
            var open = Item("Open Pip", delegate { TogglePanel(); });
            open.Font = new Font("Segoe UI Semibold", 9f);
            var settings = Item("Settings", null);
            settings.DropDown.BackColor = m.BackColor;
            settings.DropDown.Renderer = m.Renderer;
            settings.DropDownItems.AddRange(SettingsItems());
            m.Items.Add(open);
            m.Items.Add(Item("Talk to Pip  (" + Cfg.VoiceHotkey + ")", delegate { if (Assistant != null) Assistant.Listen(); }));
            m.Items.Add(Item("Type a command  (" + Cfg.TypeHotkey + ")", delegate { if (Assistant != null) Assistant.Type(); }));
            m.Items.Add(Item("Dictate into any app  (" + Cfg.DictateHotkey + ")", delegate { if (Assistant != null) Assistant.Dictate(); }));
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add(Item("Brief me now", delegate { if (Brief != null) Brief.Run(true, false); }));
            m.Items.Add(Item("What's new in tech?", delegate { if (Brief != null) Brief.Run(true, true); }));
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add(Item("New reminder…", delegate { AddReminder(); }));
            m.Items.Add(Item(Focus.Running ? "Pause focus timer" : "Start focus timer (" + Focus.Minutes + " min)", delegate { Focus.StartPause(); OnFocusChanged(); }));
            m.Items.Add(Item("Do a trick!", delegate { Mascot.Brain.DoTrick(); }));
            var calmItem = Item(Cfg.CalmMode ? "Exit calm mode" : "Calm mode  (anchor Pip here)", delegate { SetCalmMode(!Cfg.CalmMode); });
            if (Cfg.CalmMode) calmItem.ForeColor = Theme.Accent;
            m.Items.Add(calmItem);
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add(settings);
            m.Items.Add(Item("Snooze for 30 minutes", delegate
            {
                HideOrbit(); HideBubble();
                snoozeUntil = DateTime.Now.AddMinutes(30);
                Mascot.Hide();
            }));
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add(Item("Close DeskPip", delegate { Exit(); }));
            m.Items.Add(new ToolStripSeparator());
            var close = Item("\u2715  Close this menu", delegate { m.Close(); });
            close.ForeColor = Theme.Sub;
            m.Items.Add(close);
            m.Show(at);
        }

        public void OpenAiSetup()
        {
            if (DialogOpen) return;
            HideOrbit();
            DialogOpen = true;
            try { using (var f = new AiSetupForm(this, K)) f.ShowDialog(); }
            finally { DialogOpen = false; }
        }

        public void OnAiSettingsChanged()
        {
            Cfg.Save();
            if (Assistant != null) Assistant.ApplySettings();
            if (Brief != null) Brief.ApplySettings();
        }

        public void OpenBriefSetup()
        {
            if (DialogOpen) return;
            HideOrbit();
            DialogOpen = true;
            try { using (var f = new BriefSetupForm(this, K)) f.ShowDialog(); }
            finally { DialogOpen = false; }
        }

        void SetPhonePin()
        {
            if (DialogOpen) return;
            HideOrbit();
            DialogOpen = true;
            try { using (var f = new PinForm(Phone.Box.HasPin)) if (f.ShowDialog() == DialogResult.OK) { Phone.Box.SetPin(f.Pin); Say("PIN saved.", 4000); } }
            finally { DialogOpen = false; }
        }

        void PairPhone()
        {
            Say("Pairing with your phone…", 4000);
            ThreadPool.QueueUserWorkItem(delegate
            {
                string err;
                try { err = Phone.Pair(); } catch (Exception ex) { err = "Pairing failed: " + ex.Message; }
                Ui(delegate { Say(err ?? "Paired. You can unplug the phone now.", 7000); });
            });
        }

        public void OpenNotionSetup()
        {
            if (DialogOpen) return;
            HideOrbit();
            DialogOpen = true;
            try { using (var f = new NotionSetupForm(this, K)) f.ShowDialog(); }
            finally { DialogOpen = false; }
        }

        // ------------------------------------------------------------- lifecycle
        public void Summon()
        {
            Ui(delegate
            {
                snoozeUntil = DateTime.MinValue;
                if (!Mascot.Visible) Mascot.Show();
                Mascot.Brain.DoTrick();
                Say("I'm already here! Right-click me for settings.", 4000);
            });
        }

        public void Exit()
        {
            if (exiting) return;
            exiting = true;
            HideOrbit();
            HideBubble();
            Cfg.LastX = Mascot.Brain.X;
            Sampler.Flush(Cfg);
            Cfg.Save();
            if (Assistant != null) Assistant.Dispose();
            if (Brief != null) Brief.Dispose();
            if (Phone != null) Phone.Stop();
            Mascot.Brain.Leave();          // little teleport-out, then OnGone()
            Later(1500, delegate { Application.Exit(); });
        }

        public void OnGone() { Application.Exit(); }
    }
}
