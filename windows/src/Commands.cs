using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace DeskPip
{
    enum Kind { Open, Switch, Close, Minimize, Search, Media, Volume, Type, AskAi, Agent, Remind, Todo, FocusStart, FocusStop, Status, Lock, Screenshot, LocalAsk, Ask, Briefing, News, Call, CoWork, Remember, Recall, Workspace, SaveWorkspace, WorkEnd, FocusMusicOk, Plan, WindDown, PhoneLinkSetup, FindPhone, TodoList, TodoCheck, TodoDelete, TodoReschedule, TodoEdit, Unknown }

    sealed class Step
    {
        public Kind Kind;
        public string Target = "", Query = "", Engine = "", Raw = "";
        public DateTime? Due;
        public bool AllDay;
        public int Minutes;
        public override string ToString() { return Kind + "(" + Target + (Query.Length > 0 ? " | " + Query : "") + (Engine.Length > 0 ? " @" + Engine : "") + (Due.HasValue ? " due " + Due.Value.ToString("yyyy-MM-dd HH:mm") : "") + ")"; }
    }

    // Turns what you said or typed into a list of steps. Pure text work: no AI, no Windows calls.
    static class Parser
    {
        static readonly string[] Fillers = {
            "hey pip", "ok pip", "okay pip", "pip", "um", "umm", "uh", "uhh", "hmm", "erm", "please", "kindly",
            "can you", "could you", "would you", "will you", "i want you to", "i need you to", "i want to", "i'd like to",
            "go ahead and", "for me", "real quick", "quickly", "right now" };
        static readonly string[] Corrections = { "no wait", "wait no", "no i mean", "i mean", "no sorry", "sorry", "no no", "scratch that", "actually" };
        static readonly string[] Verbs = {
            "open", "launch", "start", "run", "fire up", "switch to", "go to", "show me", "show", "focus on", "jump to", "bring up",
            "close", "quit", "exit", "shut", "minimize", "hide", "search", "google", "look up", "find", "youtube", "play", "pause", "resume",
            "stop", "next", "skip", "previous", "volume", "mute", "unmute", "louder", "quieter", "turn", "type", "write", "ask", "hermes",
            "claude code", "agent", "remind", "add", "lock", "take", "screenshot", "what", "how", "tell", "call", "dial", "brief", "make", "create", "research", "remember", "save", "wrap up", "list", "check off", "tick off", "reschedule", "delete", "rename", "edit" };

        public static string Clean(string s)
        {
            if (s == null) return "";
            s = s.ToLowerInvariant().Replace("’", "'");
            s = Regex.Replace(s, @"[!?;""]", " ");
            s = Regex.Replace(s, @"\s+", " ").Trim();
            s = " " + s + " ";
            foreach (string f in Fillers) s = Regex.Replace(s, @"(?<=[\s,])" + Regex.Escape(f) + @"(?=[\s,])", " ");
            s = Regex.Replace(s, @"\s*,\s*", ", ");
            s = Regex.Replace(s, @"\s+", " ").Trim().Trim(',', '.', ' ');
            return s;
        }

        static bool StartsWithVerb(string s)
        {
            s = s.TrimStart(',', ' ');
            foreach (string v in Verbs) if (s == v || s.StartsWith(v + " ")) return true;
            return false;
        }

        // "open chrome and then search youtube for lofi" -> ["open chrome", "search youtube for lofi"]
        public static List<string> Split(string clean)
        {
            var parts = new List<string>();
            string[] hard = Regex.Split(clean, @"\s*(?:,?\s*and then|,?\s*after that|,?\s*and also|,\s*then|\bthen\b)\s+");
            foreach (string h in hard)
            {
                string rest = h;
                // split on "and"/"," only when a new command starts right after it
                var m = Regex.Matches(rest, @"(?:\s+and\s+|,\s+)");
                int start = 0;
                foreach (Match x in m)
                {
                    string after = rest.Substring(x.Index + x.Length);
                    string chunk = rest.Substring(start, x.Index - start);
                    bool appCmd = Regex.IsMatch(chunk.TrimStart(), @"^(open|launch|start|run|switch to|go to|close|quit|minimi[sz]e)(\s+the|\s+my)?\s+\S+(\s+\S+)?(\s+app)?$");
                    if ((StartsWithVerb(after) || appCmd && x.Value.Contains("and")) && !IsQueryContext(chunk))
                    {
                        Add(parts, rest.Substring(start, x.Index - start));
                        start = x.Index + x.Length;
                    }
                }
                Add(parts, rest.Substring(start));
            }
            return parts;
        }

        static bool IsQueryContext(string before)
        {
            // "type hello and run" / "remind me to call mom and pay fees" keep everything together
            string b = before.TrimStart();
            if (Regex.IsMatch(b, @"^(open|launch|start|run|switch to|go to|close|quit|minimi[sz]e)\s+\S+(\s+\S+)?$")) return false;
            return b.StartsWith("type ") || b.StartsWith("write ") || b.StartsWith("remind ") || b.StartsWith("ask ")
                || b.StartsWith("remember ") || b.StartsWith("note down ") || b.StartsWith("make a note ") || b.StartsWith("save a note ") || b.StartsWith("jot down ")
                || b.StartsWith("hermes") || b.StartsWith("claude code") || b.StartsWith("agent") || b.StartsWith("use ");
        }

        static void Add(List<string> parts, string s)
        {
            s = s.Trim().Trim(',', '.', ' ');
            if (s.Length > 0) parts.Add(s);
        }

        // Applies "no wait / I mean" corrections, keeping the verb if only the object was corrected.
        public static List<string> Corrected(string clean)
        {
            int best = -1; string mark = null;
            foreach (string c in Corrections)
            {
                var m = Regex.Match(clean, @"(?:^|[\s,])" + Regex.Escape(c) + @"(?:[\s,]|$)", RegexOptions.RightToLeft);
                if (m.Success && m.Index > best) { best = m.Index; mark = m.Value; }
            }
            if (best <= 0) return Split(clean);
            string left = clean.Substring(0, best).Trim(',', ' ');
            string right = clean.Substring(best + mark.Length).Trim(',', ' ');
            var steps = Split(left);
            if (right.Length == 0) return steps;
            if (steps.Count == 0) return Split(right);
            if (StartsWithVerb(right)) { steps.RemoveAt(steps.Count - 1); steps.AddRange(Split(right)); return steps; }
            string last = steps[steps.Count - 1];
            string verb = VerbOf(last);
            steps[steps.Count - 1] = verb.Length > 0 ? verb + " " + right : right;
            return steps;
        }

        static string VerbOf(string step)
        {
            foreach (string v in new[] { "switch to", "go to", "search youtube for", "search for", "look up", "open", "launch", "start", "close", "quit", "minimize", "type", "search", "play" })
                if (step.StartsWith(v + " ")) return v;
            return "";
        }

        public static List<Step> ParseAll(string utterance)
        {
            var list = new List<Step>();
            foreach (string s in Corrected(Clean(utterance))) list.Add(Parse(s));
            return list;
        }

        static readonly Dictionary<string, string> Engines = new Dictionary<string, string> {
            { "youtube", "youtube" }, { "you tube", "youtube" }, { "google", "google" }, { "amazon", "amazon" }, { "flipkart", "flipkart" },
            { "github", "github" }, { "wikipedia", "wikipedia" }, { "maps", "maps" }, { "google maps", "maps" }, { "spotify", "spotify" },
            { "reddit", "reddit" }, { "stack overflow", "stackoverflow" }, { "linkedin", "linkedin" }, { "images", "images" }, { "perplexity", "perplexity" } };

        static Match M(string s, string pattern) { return Regex.Match(s, "^(?:" + pattern + ")$"); }

        public static Step Parse(string s)
        {
            var st = new Step { Raw = s };
            Match m;

            // ---------- todo management voice commands (must precede generic open/close/ask rules)
            // "list all my todos" / "show my tasks"
            if (M(s, @"list (?:all (?:my )?)?(?:to[ -]?dos?|tasks|reminders)|show (?:all )?(?:my )?(?:to[ -]?dos?|tasks)|what(?:'s| are) (?:on )?my (?:to[ -]?do list|tasks?)").Success)
            { st.Kind = Kind.TodoList; return st; }

            // "check off call mom" / "tick off buy milk"
            if ((m = M(s, @"(?:check off|tick off|complete|mark (?:as )?done|finish)(?: the)? (.+)")).Success)
            { st.Kind = Kind.TodoCheck; st.Target = m.Groups[1].Value; return st; }

            // "delete the todo buy milk" / "remove task buy milk"
            if ((m = M(s, @"(?:delete|remove)(?: the)? (?:to[ -]?do|task|reminder)(?: called| named| for)? (.+)")).Success)
            { st.Kind = Kind.TodoDelete; st.Target = m.Groups[1].Value; return st; }

            // "reschedule buy milk to tomorrow at 5pm" / "change timer on buy milk to 11 pm"
            if ((m = M(s, @"(?:reschedule|snooze|move)(?: the)? (.+?) to (.+)")).Success)
            { st.Kind = Kind.TodoReschedule; st.Target = m.Groups[1].Value; ParseWhen(m.Groups[2].Value, st); return st; }
            if ((m = M(s, @"change (?:the )?(?:time|timer|reminder|due date) (?:on|for|of)(?: the)? (.+?) to (.+)")).Success)
            { st.Kind = Kind.TodoReschedule; st.Target = m.Groups[1].Value; ParseWhen(m.Groups[2].Value, st); return st; }

            // "edit todo buy milk to buy whole milk" / "rename task X to Y"
            if ((m = M(s, @"(?:edit|rename|change)(?: the)? (?:to[ -]?do|task)(?: called| named)? (.+?) to (.+)")).Success)
            { st.Kind = Kind.TodoEdit; st.Target = m.Groups[1].Value; st.Query = m.Groups[2].Value; return st; }

            // ---------- agents (smart lane)
            if ((m = M(s, @"(?:ask |use |tell )?hermes(?: agent)?(?: to| and)?[, ]+(.+)")).Success) { st.Kind = Kind.Agent; st.Engine = "hermes"; st.Query = m.Groups[1].Value; return st; }
            if ((m = M(s, @"(?:ask |use |tell )?claude code(?: to| and)?[, ]+(.+)")).Success) { st.Kind = Kind.Agent; st.Engine = "claude"; st.Query = m.Groups[1].Value; return st; }
            if ((m = M(s, @"(?:agent|task|do this|automate)[,:]? (.+)")).Success) { st.Kind = Kind.Agent; st.Query = m.Groups[1].Value; return st; }

            // ---------- v5: screen-aware co-worker (R3): "make an image for this section", "research this"
            if (CoWork(s, st)) return st;

            // ---------- the three chat AIs
            if ((m = M(s, @"(?:ask|open) (claude|chat ?gpt|chat gbt|gemini)(?: to| about| for| and| with)?[, ]+(.+)")).Success)
            { st.Kind = Kind.AskAi; st.Engine = AiName(m.Groups[1].Value); st.Query = m.Groups[2].Value; return st; }

            // ---------- reminders / to-dos / focus
            if ((m = M(s, @"remind me(?: to| about| of)? (.+)")).Success) { st.Kind = Kind.Remind; ParseWhen(m.Groups[1].Value, st); return st; }
            if ((m = M(s, @"add (?:a |an )?(?:to[ -]?do|task|reminder)(?: to| for| called| that says)?[,: ]+(.+)")).Success
             || (m = M(s, @"add (.+?) to (?:my )?(?:to[ -]?dos?|to[ -]?do list|tasks|list)")).Success)
            { st.Kind = Kind.Todo; ParseWhen(m.Groups[1].Value, st); return st; }
            if ((m = M(s, @"(?:start|begin) (?:a |the )?focus(?: timer| session| mode)?(?: for (\d+) (?:minutes?|mins?))?")).Success)
            { st.Kind = Kind.FocusStart; int n; if (int.TryParse(m.Groups[1].Value, out n)) st.Minutes = n; return st; }
            if (M(s, @"(?:stop|pause|end|cancel) (?:the )?focus(?: timer| session| mode)?").Success) { st.Kind = Kind.FocusStop; return st; }

            // ---------- v5.1: personal brain (Obsidian), workspaces, planner, wind-down
            if ((m = M(s, @"(?:remember|note down|make a note|save a note|jot down|take a note)(?: that| this| of)?[,: ]+(.+)")).Success)
            { st.Kind = Kind.Remember; st.Query = m.Groups[1].Value; return st; }
            if ((m = M(s, @"(?:what|which|show(?: me)?|list|tell me)(?: are| all)?(?: the| my)? notes? (?:did i|have i|i|i've|that i)? ?(?:add|added|make|made|write|wrote|written|take|took|taken|create|created|save|saved|change|changed)(?: to| in)?(?: my)?(?: obsidian)? ?(today|yesterday|this week)(?: to| in)?(?: my)?(?: obsidian| notes| vault)?")).Success)
            { st.Kind = Kind.Recall; st.Target = m.Groups[1].Value.ToLowerInvariant(); st.Query = s; return st; }
            if ((m = M(s, @"(?:what do you remember about|what did i (?:say|note|save|write|tell you) about|recall|search my notes for|check my notes for|look in my notes for|ask my notes(?: about)?|find in my notes|what do my notes say about|what was that) (.+)")).Success
             || (m = M(s, @"(?:in|from) my notes[, ]+(.+)")).Success || (m = M(s, @"find (.+) in my notes")).Success)
            { st.Kind = Kind.Recall; st.Query = m.Groups[1].Value; return st; }
            if ((m = M(s, @"save (?:this|these|everything|all this|all of this|what's open|whats open|the current setup|my current setup|this setup|my setup|current apps|these apps|my apps)(?: setup| apps| windows)? as (?:a |my |the )?(.+)")).Success)
            { st.Kind = Kind.SaveWorkspace; st.Target = m.Groups[1].Value; return st; }
            if ((m = M(s, @"(?:stop|end|exit|finish|close|quit|leave|done with|i'?m done with|turn off) (?:the |my )?(.+?) mode")).Success
             || (m = M(s, @"(?:i'?m done(?: working| for now| for today)?|stop working|end work(?: mode)?|stop (?:the )?(?:work |focus )?guard)()")).Success)
            { st.Kind = Kind.WorkEnd; st.Target = m.Groups[1].Value; return st; }
            if (M(s, @"(?:this|that|it)(?: song| track| music| one| artist)? is (?:fine|ok|okay|focus music|allowed|good|for focus)|allow (?:this|that)(?: song| track| music| artist)?|(?:this|that) counts as focus music").Success)
            { st.Kind = Kind.FocusMusicOk; return st; }
            if (M(s, @"what should i (?:do|work on|focus on|start(?: with)?|be doing)(?: now| next| today| tonight| first| right now)?|plan my (?:day|evening|night|morning|afternoon|week)|help me plan(?: my (?:day|evening|night))?|what'?s next(?: for me)?|what do i do (?:now|next)").Success)
            { st.Kind = Kind.Plan; st.Query = s; return st; }
            if (M(s, @"w?rap(?:ped)? up(?: my| the)?(?: day)?|wind down|end (?:of )?(?:my |the )?day(?: recap)?|(?:day|daily) recap|recap my day|how was my day|close out (?:my|the) day|shut ?down routine").Success)
            { st.Kind = Kind.WindDown; return st; }
            // ---------- the phone companion
            if (M(s, @"(?:find|ring|where(?:'s| is)) (?:my )?(?:phone|vivo)").Success) { st.Kind = Kind.FindPhone; return st; }
            // ---------- v5.2: phone link setup guide
            if (M(s, @"(?:set up|setup|configure|connect|how to set up|how do i set up|how to use) (?:my )?(?:phone ?link|phone calls|calling from pip|calls from pip)").Success)
            { st.Kind = Kind.PhoneLinkSetup; return st; }
            if ((m = M(s, @"(?:start |open |begin |enter |launch |switch to |go to |turn on |activate )?(?:the |my )?(.+?) (?:mode|workspace)")).Success
             || (m = M(s, @"(?:start|open|launch) (?:the |my )?workspace (.+)")).Success)
            { st.Kind = Kind.Workspace; st.Target = m.Groups[1].Value; return st; }

            // ---------- v5: briefing (R2), tech news (R5), calls (R4)
            if (M(s, @"(?:give me (?:a |my )?|morning |daily )?brief(?:ing)?(?: me)?(?: please)?|catch me up|what did i miss|what have i missed|any(?: new)? messages|check my (?:e-?mails?|mail|messages|inbox|notifications)|(?:what's|what is) waiting for me").Success)
            { st.Kind = Kind.Briefing; return st; }
            if (M(s, @"(?:what's|what is|anything) (?:new|happening|breaking)(?: today)? in tech(?: today)?|(?:any |the |today's )?tech news(?: today)?|what's breaking(?: the internet)?(?: today)?|(?:latest|top) (?:tech )?news(?: in tech)?|news").Success)
            { st.Kind = Kind.News; return st; }
            if ((m = M(s, @"(?:call|dial|ring|phone)(?: up)? (.+?)(?: on (whatsapp|whats app|phone|my phone|mobile))?")).Success && !Regex.IsMatch(m.Groups[1].Value, @"^(it|this|that|me|back|link|link app)$"))
            { st.Kind = Kind.Call; st.Target = m.Groups[1].Value.Trim(); st.Engine = m.Groups[2].Value.Replace(" ", "").StartsWith("whats") ? "whatsapp" : "phone"; return st; }

            // ---------- status
            if (Regex.IsMatch(s, @"\b(battery|charge level)\b") && !s.StartsWith("open")) { st.Kind = Kind.Status; st.Target = "battery"; return st; }
            if (Regex.IsMatch(s, @"\b(cpu|processor|ram|memory usage)\b") && !s.StartsWith("open")) { st.Kind = Kind.Status; st.Target = "cpu"; return st; }
            if (M(s, @"what(?:'s| is)? the time(?: now)?|what time is it|time").Success) { st.Kind = Kind.Status; st.Target = "time"; return st; }
            if (M(s, @"what(?:'s| is)? (?:the |today's )?(?:date|day)(?: today)?|what day is it(?: today)?").Success) { st.Kind = Kind.Status; st.Target = "date"; return st; }

            // ---------- system
            if (M(s, @"lock(?: the| my)?(?: screen| computer| pc| laptop| windows)?").Success) { st.Kind = Kind.Lock; return st; }
            if (M(s, @"(?:take a |take )?(?:screenshot|screen shot|snip|screen ?grab)").Success) { st.Kind = Kind.Screenshot; return st; }

            // ---------- media + volume
            if (M(s, @"(?:volume up|turn (?:it |the volume )?up|louder|increase (?:the )?volume)").Success) { st.Kind = Kind.Volume; st.Target = "up"; return st; }
            if (M(s, @"(?:volume down|turn (?:it |the volume )?down|quieter|decrease (?:the )?volume|lower (?:the )?volume)").Success) { st.Kind = Kind.Volume; st.Target = "down"; return st; }
            if (M(s, @"(?:mute|unmute)(?: the)?(?: volume| sound| audio)?").Success) { st.Kind = Kind.Volume; st.Target = "mute"; return st; }
            if (M(s, @"(?:pause|stop|resume|play|continue)(?: the)?(?: music| song| track| video| it| playback| media)?|play pause").Success)
            { st.Kind = Kind.Media; st.Target = "playpause"; return st; }
            if (M(s, @"(?:play )?(?:the )?(?:next|skip)(?: song| track| one| video)?|skip(?: this)?(?: song| track)?").Success) { st.Kind = Kind.Media; st.Target = "next"; return st; }
            if (M(s, @"(?:play )?(?:the )?(?:previous|last)(?: song| track| one| video)|previous|go back a (?:song|track)").Success) { st.Kind = Kind.Media; st.Target = "prev"; return st; }

            // ---------- search
            if ((m = M(s, @"(?:search|look up|find|look for)(?: on)? (youtube|you tube|google|amazon|flipkart|github|wikipedia|google maps|maps|spotify|reddit|stack overflow|linkedin|images|perplexity) for (.+)")).Success)
            { st.Kind = Kind.Search; st.Engine = Engines[m.Groups[1].Value]; st.Query = m.Groups[2].Value; return st; }
            if ((m = M(s, @"(?:search|look up|find|look for|play)(?: for)? (.+?) on (youtube|you tube|google|amazon|flipkart|github|wikipedia|google maps|maps|spotify|reddit|stack overflow|linkedin|perplexity)")).Success)
            { st.Kind = Kind.Search; st.Engine = Engines[m.Groups[2].Value]; st.Query = m.Groups[1].Value; return st; }
            if ((m = M(s, @"(youtube|you tube|google|amazon|github|wikipedia|spotify)[, ]+(?:search(?: for)? )?(.+)")).Success && !Regex.IsMatch(m.Groups[2].Value, @"^(app|website|site)$"))
            { st.Kind = Kind.Search; st.Engine = Engines[m.Groups[1].Value]; st.Query = m.Groups[2].Value; return st; }
            if ((m = M(s, @"(?:search|google|look up|search for|search the web for|search online for)[, ]+(.+)")).Success)
            { st.Kind = Kind.Search; st.Engine = "google"; st.Query = m.Groups[1].Value; return st; }
            if ((m = M(s, @"play (.+)")).Success) { st.Kind = Kind.Search; st.Engine = "youtube"; st.Query = m.Groups[1].Value; return st; }

            // ---------- typing
            if ((m = M(s, @"(?:type|write|enter)(?: out)? (.+?) (?:in|into|on) (?:the )?(.+?)(?: app| window)?")).Success && m.Groups[2].Value.Split(' ').Length <= 3 && !m.Groups[2].Value.StartsWith("it"))
            { st.Kind = Kind.Type; st.Query = m.Groups[1].Value; st.Target = m.Groups[2].Value; return st; }
            if ((m = M(s, @"(?:type|write|enter)(?: out)? (.+?)(?:,? and (?:press|hit) enter)")).Success) { st.Kind = Kind.Type; st.Query = m.Groups[1].Value; st.Engine = "enter"; return st; }
            if ((m = M(s, @"(?:type|write|enter)(?: out)? (.+)")).Success) { st.Kind = Kind.Type; st.Query = m.Groups[1].Value; return st; }

            // ---------- windows + apps
            if ((m = M(s, @"(?:close|quit|exit|shut down|shut)(?: the| my)? (.+?)(?: app| window| tab)?")).Success) { st.Kind = Kind.Close; st.Target = ThisOrName(m.Groups[1].Value); return st; }
            if (M(s, @"close|close it|close this").Success) { st.Kind = Kind.Close; st.Target = "this"; return st; }
            if ((m = M(s, @"(?:minimi[sz]e|hide)(?: the| my)? (.+?)(?: app| window)?")).Success) { st.Kind = Kind.Minimize; st.Target = ThisOrName(m.Groups[1].Value); return st; }
            if ((m = M(s, @"(?:switch to|go back to|jump to|focus on|bring up|show me|show)(?: the| my)? (.+?)(?: app| window)?")).Success) { st.Kind = Kind.Switch; st.Target = m.Groups[1].Value; return st; }
            if ((m = M(s, @"go to (.+)")).Success) { st.Kind = Kind.Switch; st.Target = m.Groups[1].Value; st.Engine = "goto"; return st; }
            if ((m = M(s, @"(?:open|launch|start|run|fire up|load)(?: up)?(?: the| my| a| an)? (.+?)(?: app| application| website| site| program)?")).Success)
            { st.Kind = Kind.Open; st.Target = m.Groups[1].Value; return st; }

            // ---------- questions and requests for the smart AI
            // v5.2: explicit local question override; general questions route to Ask (handled by AskQuestion with Cloud/Local toggle)
            if ((m = M(s, @"(?:ask locally|ask local model|ask local ai|ask ollama|local question)[,: ]+(.+)")).Success)
            { st.Kind = Kind.LocalAsk; st.Query = m.Groups[1].Value; return st; }
            if (M(s, @"(?:day|daily) summary|(?:my )?(?:status|progress) (?:today|update)|give me an? update|am i on track").Success)
            { st.Kind = Kind.Ask; st.Query = s; return st; }
            if (Regex.IsMatch(s, @"^(what|whats|what's|why|how|hows|how's|who|whom|when|where|which|is|are|was|were|can|does|do|did|should|could|would|explain|tell me|summari[sz]e|write|draft|translate|define|give me|suggest|help me|compare|list|calculate|convert|rewrite|re-write|improve|shorten|proofread|simplify|paraphrase|reply to|respond to|correct|fix this|fix the text|fix my|check this|make this)\b"))
            { st.Kind = Kind.Ask; st.Query = s; return st; }

            st.Kind = Kind.Unknown;
            st.Query = s;
            return st;
        }

        // "this / this section / what's on my screen": the thing you're looking at
        const string ThisRef = @"(?:this|that|it|the selected text|the selection|the selected part|my screen|the screen|what'?s on (?:my |the )?screen|this (?:section|page|paragraph|part|slide|document|doc|article|text|email|chapter|code|tab|post|thread)|that (?:section|page|paragraph|part|slide|document))";

        // R3: what to make -> which tool. Same level for each: write the prompt locally, open the tool
        // with it prefilled (auto-submits), and copy it as a backup.
        static bool CoWork(string s, Step st)
        {
            Match m = M(s, @"(?:make|create|generate|draw|design|do|build|give me|produce)(?: me)? (?:an? |some |the )?(image|picture|photo|illustration|poster|thumbnail|banner|logo|artwork|art|cover image|header image|wallpaper|video|clip|animation|diagram|flow ?chart|mind ?map|chart|infographic|slides?|slide deck|presentation|deck|quiz|flashcards|email|reply|post|tweet|linkedin post|summary|code)(?: of| for| about| from| based on| on| explaining| that explains)? (?:the |my )?" + ThisRef + @"(.*)");
            if (m.Success)
            {
                string what = m.Groups[1].Value.Replace(" ", "");
                st.Kind = Kind.CoWork;
                st.Target = what;
                st.Engine = CoWorkTool(what);
                st.Query = s;
                return true;
            }
            if ((m = M(s, @"(?:research|fact[- ]check|find sources for|look into|dig into|deep dive into) (?:the |my )?" + ThisRef + @"(.*)")).Success)
            { st.Kind = Kind.CoWork; st.Target = "research"; st.Engine = "perplexity"; st.Query = s; return true; }
            if ((m = M(s, @"(?:ask|use|open) (claude|chat ?gpt|chat gbt|gemini|perplexity)(?: to| about| for| and| with)?[, ]+(.*\b" + ThisRef + @"\b.*)")).Success)
            { st.Kind = Kind.CoWork; st.Engine = AiName(m.Groups[1].Value); st.Target = "ask"; st.Query = m.Groups[2].Value; return true; }
            return false;
        }

        public static string CoWorkTool(string what)
        {
            switch (what)
            {
                case "video": case "clip": case "animation": return "gemini";
                case "diagram": case "flowchart": case "mindmap": case "chart": case "infographic": case "code": return "claude";
                case "slides": case "slide": case "slidedeck": case "presentation": case "deck": case "quiz": case "flashcards": return "gemini";
                case "email": case "reply": case "post": case "tweet": case "linkedinpost": case "summary": return "chatgpt";
                default: return "gemini";     // images
            }
        }

        static string ThisOrName(string t)
        {
            return Regex.IsMatch(t, @"^(this|it|that|current|the current one|this one|this window|current window|window)$") ? "this" : t;
        }

        public static string AiName(string s)
        {
            s = s.Replace(" ", "");
            if (s.StartsWith("chat")) return "chatgpt";
            return s;
        }

        // ================================================================== dates
        static readonly string[] MonthNames = { "jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec" };
        static readonly string[] Days = { "sunday", "monday", "tuesday", "wednesday", "thursday", "friday", "saturday" };
        static readonly Dictionary<string, int> Words = new Dictionary<string, int> {
            { "a", 1 }, { "an", 1 }, { "one", 1 }, { "two", 2 }, { "three", 3 }, { "four", 4 }, { "five", 5 }, { "six", 6 }, { "seven", 7 },
            { "eight", 8 }, { "nine", 9 }, { "ten", 10 }, { "fifteen", 15 }, { "twenty", 20 }, { "thirty", 30 }, { "forty", 40 }, { "forty five", 45 }, { "half an", 0 } };

        public static DateTime Now = DateTime.MinValue;     // tests can pin "now"
        static DateTime Clock { get { return Now == DateTime.MinValue ? DateTime.Now : Now; } }

        // Pulls "in 2 hours", "tomorrow at 5 pm", "on 22 october", "by friday"... out of the text.
        public static void ParseWhen(string text, Step st)
        {
            string s = " " + text + " ";
            DateTime now = Clock;
            DateTime? day = null;
            int hour = -1, minute = 0;
            Match m;

            m = Regex.Match(s, @"\s(?:in|after) (\d+|a|an|one|two|three|four|five|six|seven|eight|nine|ten|fifteen|twenty|thirty|forty five|forty|half an) (minute|min|hour|hr|day|week)s?\b");
            if (m.Success)
            {
                string n = m.Groups[1].Value; int k;
                double val = int.TryParse(n, out k) ? k : Words[n];
                string unit = m.Groups[2].Value;
                if (n == "half an") { val = 0.5; }
                DateTime due = unit.StartsWith("min") ? now.AddMinutes(val) : unit.StartsWith("h") ? now.AddHours(val) : unit == "day" ? now.AddDays(val) : now.AddDays(7 * val);
                st.Due = due;
                s = s.Remove(m.Index, m.Length).Insert(m.Index, " ");
                st.Query = Tidy(s);
                return;
            }

            m = Regex.Match(s, @"\s(?:at|by|before|around) (\d{1,2})(?:[:.](\d{2}))? ?(am|pm|a\.m\.|p\.m\.)?(?=\s)");
            if (!m.Success) m = Regex.Match(s, @"\s(\d{1,2})(?:[:.](\d{2}))? ?(am|pm|a\.m\.|p\.m\.)(?=\s)");
            if (m.Success)
            {
                hour = int.Parse(m.Groups[1].Value);
                if (m.Groups[2].Success && m.Groups[2].Value.Length > 0) minute = int.Parse(m.Groups[2].Value);
                string ap = m.Groups[3].Value.Replace(".", "");
                if (ap == "pm" && hour < 12) hour += 12;
                else if (ap == "am" && hour == 12) hour = 0;
                else if (ap == "" && hour >= 1 && hour <= 7) hour += 12;          // "at 5" means 5 pm
                if (hour > 23 || minute > 59) hour = -1;
                else s = s.Remove(m.Index, m.Length).Insert(m.Index, " ");
            }
            if (hour < 0)
            {
                m = Regex.Match(s, @"\s(?:at |by )?(noon|midday|midnight|tonight|this evening|in the evening|this morning|in the morning|this afternoon|in the afternoon)(?=\s)");
                if (m.Success)
                {
                    string w = m.Groups[1].Value;
                    hour = w == "noon" || w == "midday" ? 12 : w == "midnight" ? 23 : w.Contains("morning") ? 9 : w.Contains("afternoon") ? 15 : w == "tonight" ? 21 : 18;
                    if (w == "midnight") minute = 59;
                    s = s.Remove(m.Index, m.Length).Insert(m.Index, " ");
                }
            }

            if ((m = Regex.Match(s, @"\s(?:by |on |for )?(today|tomorrow|day after tomorrow)(?=\s)")).Success)
            {
                string w = m.Groups[1].Value;
                day = now.Date.AddDays(w == "today" ? 0 : w == "tomorrow" ? 1 : 2);
                s = s.Remove(m.Index, m.Length).Insert(m.Index, " ");
            }
            else if ((m = Regex.Match(s, @"\s(?:by |on |this |next |before |coming )*(sunday|monday|tuesday|wednesday|thursday|friday|saturday)(?=\s)")).Success)
            {
                int target = Array.IndexOf(Days, m.Groups[1].Value);
                int diff = (target - (int)now.DayOfWeek + 7) % 7;
                if (diff == 0) diff = 7;
                if (m.Value.Contains("next") && diff < 7 && (int)now.DayOfWeek != 0) { /* "next friday" = the coming one, same as most people mean */ }
                day = now.Date.AddDays(diff);
                s = s.Remove(m.Index, m.Length).Insert(m.Index, " ");
            }
            else if ((m = Regex.Match(s, @"\s(?:by |on |before |due )*(?:the )?(\d{1,2})(?:st|nd|rd|th)?(?: of)? (jan|feb|mar|apr|may|jun|jul|aug|sep|oct|nov|dec)[a-z]*\.?(?: (\d{4}))?(?=\s)")).Success
                  || (m = Regex.Match(s, @"\s(?:by |on |before |due )*(jan|feb|mar|apr|may|jun|jul|aug|sep|oct|nov|dec)[a-z]*\.? (\d{1,2})(?:st|nd|rd|th)?(?:,? (\d{4}))?(?=\s)")).Success)
            {
                bool dayFirst = char.IsDigit(m.Groups[1].Value[0]);
                int d = int.Parse(dayFirst ? m.Groups[1].Value : m.Groups[2].Value);
                int mon = Array.IndexOf(MonthNames, dayFirst ? m.Groups[2].Value : m.Groups[1].Value) + 1;
                int y = m.Groups[3].Success && m.Groups[3].Value.Length > 0 ? int.Parse(m.Groups[3].Value) : now.Year;
                try
                {
                    var dt = new DateTime(y, mon, d);
                    if (!m.Groups[3].Success || m.Groups[3].Value.Length == 0) { if (dt < now.Date) dt = dt.AddYears(1); }
                    day = dt;
                    s = s.Remove(m.Index, m.Length).Insert(m.Index, " ");
                }
                catch { }
            }

            if (day.HasValue && hour >= 0) st.Due = day.Value.AddHours(hour).AddMinutes(minute);
            else if (day.HasValue) { st.Due = day.Value.AddDays(1).AddSeconds(-1); st.AllDay = true; }
            else if (hour >= 0)
            {
                DateTime t = now.Date.AddHours(hour).AddMinutes(minute);
                if (t <= now) t = t.AddDays(1);
                st.Due = t;
            }
            st.Query = Tidy(s);
        }

        static string Tidy(string s)
        {
            s = Regex.Replace(s, @"\s+", " ").Trim().Trim(',', '.', ' ');
            s = Regex.Replace(s, @"\s(?:at|on|by|in|for|due|before)$", "").Trim();
            if (s.StartsWith("to ")) s = s.Substring(3);
            return s.Length == 0 ? "Reminder" : char.ToUpper(s[0]) + s.Substring(1);
        }
    }

    // ====================================================================== matching
    sealed class Cand
    {
        public string Name;
        public double Score;
        public AppRef App;
        public AppEntry Window;
        public string Url;
        public override string ToString() { return Name + " " + Score.ToString("0.00", CultureInfo.InvariantCulture); }
    }

    static class Matcher
    {
        // spoken nickname -> what it's called on Windows
        public static readonly Dictionary<string, string> Aliases = new Dictionary<string, string> {
            { "vs code", "visual studio code" }, { "vscode", "visual studio code" }, { "code", "visual studio code" }, { "vs", "visual studio code" },
            { "chrome", "google chrome" }, { "edge", "microsoft edge" }, { "browser", "brave" }, { "word", "word" }, { "excel", "excel" },
            { "powerpoint", "powerpoint" }, { "power point", "powerpoint" }, { "teams", "microsoft teams" }, { "store", "microsoft store" },
            { "explorer", "file explorer" }, { "files", "file explorer" }, { "my files", "file explorer" }, { "file manager", "file explorer" },
            { "terminal", "terminal" }, { "command prompt", "command prompt" }, { "cmd", "command prompt" }, { "calc", "calculator" },
            { "task manager", "task manager" }, { "control panel", "control panel" }, { "settings", "settings" }, { "camera", "camera" },
            { "whats app", "whatsapp" },
            { "notepad", "notepad" }, { "paint", "paint" }, { "snipping tool", "snipping tool" }, { "obs", "obs studio" } };

        // well-known apps that may not be in the Start menu list
        public static readonly Dictionary<string, string> Builtins = new Dictionary<string, string> {
            { "file explorer", "explorer.exe" }, { "task manager", "taskmgr.exe" }, { "control panel", "control.exe" }, { "settings", "ms-settings:" },
            { "calculator", "calc.exe" }, { "notepad", "notepad.exe" }, { "command prompt", "cmd.exe" }, { "paint", "mspaint.exe" } };

        public static readonly Dictionary<string, string> Sites = new Dictionary<string, string> {
            { "youtube", "https://www.youtube.com" }, { "you tube", "https://www.youtube.com" }, { "gmail", "https://mail.google.com" }, { "mail", "https://mail.google.com" },
            { "google", "https://www.google.com" }, { "github", "https://github.com" }, { "chatgpt", "https://chatgpt.com" }, { "chat gpt", "https://chatgpt.com" },
            { "claude", "https://claude.ai" }, { "gemini", "https://gemini.google.com" }, { "notion", "https://www.notion.so" }, { "linkedin", "https://www.linkedin.com" },
            { "instagram", "https://www.instagram.com" }, { "whatsapp web", "https://web.whatsapp.com" }, { "maps", "https://www.google.com/maps" },
            { "google maps", "https://www.google.com/maps" }, { "drive", "https://drive.google.com" }, { "google drive", "https://drive.google.com" },
            { "docs", "https://docs.google.com" }, { "google docs", "https://docs.google.com" }, { "sheets", "https://sheets.google.com" },
            { "calendar", "https://calendar.google.com" }, { "google calendar", "https://calendar.google.com" }, { "outlook", "https://outlook.live.com" },
            { "netflix", "https://www.netflix.com" }, { "amazon", "https://www.amazon.in" }, { "flipkart", "https://www.flipkart.com" },
            { "twitter", "https://x.com" }, { "x", "https://x.com" }, { "reddit", "https://www.reddit.com" }, { "stack overflow", "https://stackoverflow.com" },
            { "perplexity", "https://www.perplexity.ai" }, { "wikipedia", "https://www.wikipedia.org" }, { "leetcode", "https://leetcode.com" },
            { "hacker news", "https://news.ycombinator.com" }, { "hugging face", "https://huggingface.co" }, { "canva", "https://www.canva.com" },
            { "figma", "https://www.figma.com" }, { "spotify web", "https://open.spotify.com" }, { "ollama", "https://ollama.com" } };

        public static string Canon(string target)
        {
            string t = Txt.Norm(target);
            t = Regex.Replace(t, @"\s(app|application|browser|program|window|software)$", "");
            string a;
            return Aliases.TryGetValue(t, out a) ? a : t;
        }

        public static List<Cand> Apps(string target, AppIndex idx)
        {
            string t = Canon(target);
            var list = new List<Cand>();
            var seen = new HashSet<string>();
            foreach (var a in idx.Apps)
            {
                double sc = Txt.Score(t, a.Key);
                if (sc < 0.45) continue;
                if (!seen.Add(a.Key)) continue;
                list.Add(new Cand { Name = a.Name, Score = sc, App = a });
            }
            foreach (var kv in Builtins)
            {
                double sc = Txt.Score(t, kv.Key);
                if (sc < 0.6 || seen.Contains(kv.Key)) continue;
                list.Add(new Cand { Name = Title(kv.Key), Score = sc - 0.01, Url = kv.Value });
            }
            list.Sort((x, y) => y.Score.CompareTo(x.Score));
            return list;
        }

        public static List<Cand> Windows(string target, List<AppEntry> windows)
        {
            string t = Canon(target);
            var list = new List<Cand>();
            foreach (var w in windows)
            {
                double sc = Math.Max(Txt.Score(t, Txt.Norm(w.Name)), Txt.Score(t, Txt.Norm(w.Title)) * 0.9);
                // also match any word of the title ("switch to the budget doc")
                if (sc >= 0.45) list.Add(new Cand { Name = w.Name + " — " + w.Title, Score = sc, Window = w });
            }
            list.Sort((x, y) => y.Score.CompareTo(x.Score));
            return list;
        }

        public static Cand Site(string target)
        {
            string t = Txt.Norm(target);
            if (Regex.IsMatch(t, @"^[a-z0-9\-]+(\.[a-z0-9\-]+)+$")) return new Cand { Name = t, Score = 1, Url = "https://" + t };
            if (Regex.IsMatch(t, @"^[a-z0-9\-]+ dot (com|in|org|net|ai|io|dev|co)$")) { string d = t.Replace(" dot ", "."); return new Cand { Name = d, Score = 1, Url = "https://" + d }; }
            string url;
            if (Sites.TryGetValue(t, out url)) return new Cand { Name = Title(t), Score = 1, Url = url };
            Cand best = null;
            foreach (var kv in Sites)
            {
                double sc = Txt.Score(t, kv.Key);
                if (sc >= 0.86 && (best == null || sc > best.Score)) best = new Cand { Name = Title(kv.Key), Score = sc, Url = kv.Value };
            }
            return best;
        }

        public static string SearchUrl(string engine, string q)
        {
            string e = Uri.EscapeDataString(q);
            switch (engine)
            {
                case "youtube": return "https://www.youtube.com/results?search_query=" + e;
                case "amazon": return "https://www.amazon.in/s?k=" + e;
                case "flipkart": return "https://www.flipkart.com/search?q=" + e;
                case "github": return "https://github.com/search?q=" + e;
                case "wikipedia": return "https://en.wikipedia.org/w/index.php?search=" + e;
                case "maps": return "https://www.google.com/maps/search/" + e;
                case "spotify": return "spotify:search:" + e;
                case "reddit": return "https://www.reddit.com/search/?q=" + e;
                case "stackoverflow": return "https://stackoverflow.com/search?q=" + e;
                case "linkedin": return "https://www.linkedin.com/search/results/all/?keywords=" + e;
                case "images": return "https://www.google.com/search?tbm=isch&q=" + e;
                case "perplexity": return "https://www.perplexity.ai/search?q=" + e;
                default: return "https://www.google.com/search?q=" + e;
            }
        }

        public static string AiUrl(string ai, string prompt)
        {
            string e = Uri.EscapeDataString(prompt);
            if (ai == "chatgpt") return "https://chatgpt.com/?q=" + e;
            if (ai == "gemini") return "https://gemini.google.com/app?q=" + e;
            return "https://claude.ai/new?q=" + e;
        }

        public static string Title(string s)
        {
            return CultureInfo.InvariantCulture.TextInfo.ToTitleCase(s);
        }
    }
}
