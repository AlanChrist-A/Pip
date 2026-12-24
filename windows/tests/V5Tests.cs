using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace DeskPip
{
    static class V5Tests
    {
        static int pass, fail;
        static void Ok(bool c, string name) { if (c) pass++; else { fail++; Console.WriteLine("FAIL: " + name); } }

        static Step One(string s) { var l = Parser.ParseAll(s); return l.Count > 0 ? l[0] : new Step(); }

        [STAThread]
        static int Main(string[] args)
        {
            // ---------------- parser: v5 intents
            Ok(One("brief me").Kind == Kind.Briefing, "brief me");
            Ok(One("what did I miss").Kind == Kind.Briefing, "what did i miss");
            Ok(One("check my email").Kind == Kind.Briefing, "check my email");
            Ok(One("what's new in tech?").Kind == Kind.News, "what's new in tech");
            Ok(One("tech news").Kind == Kind.News, "tech news");
            var c = One("call mom");
            Ok(c.Kind == Kind.Call && c.Target == "mom" && c.Engine == "phone", "call mom: " + c);
            c = One("call rahul on whatsapp");
            Ok(c.Kind == Kind.Call && c.Target == "rahul" && c.Engine == "whatsapp", "call rahul on whatsapp: " + c);
            Ok(One("open phone link").Kind == Kind.Open, "open phone link stays Open");
            Ok(One("phone link").Kind != Kind.Call, "phone link not a call");
            Ok(One("remind me to call mom at 5").Kind == Kind.Remind, "remind me to call mom stays Remind");
            c = One("make an image for this section");
            Ok(c.Kind == Kind.CoWork && c.Engine == "gemini" && c.Target == "image", "image this section: " + c);
            c = One("create a diagram of this");
            Ok(c.Kind == Kind.CoWork && c.Engine == "claude", "diagram: " + c);
            c = One("make slides from this document");
            Ok(c.Kind == Kind.CoWork && c.Engine == "gemini", "slides: " + c);
            c = One("research this");
            Ok(c.Kind == Kind.CoWork && c.Engine == "perplexity", "research this: " + c);
            c = One("make a video about what's on my screen");
            Ok(c.Kind == Kind.CoWork && c.Target == "video", "video screen: " + c);
            c = One("write a linkedin post about this");
            Ok(c.Kind != Kind.CoWork || c.Engine == "chatgpt", "post: " + c);
            c = One("ask claude to improve this paragraph");
            Ok(c.Kind == Kind.CoWork && c.Engine == "claude", "ask claude this: " + c);
            c = One("ask claude about kitchen design");
            Ok(c.Kind == Kind.AskAi, "ask claude without 'this' stays AskAi: " + c);
            // old behaviour still intact
            Ok(One("open notion").Kind == Kind.Open, "open notion");
            Ok(Parser.ParseAll("open notion and search youtube for lofi").Count == 2, "two steps");
            Ok(One("close spotify").Kind == Kind.Close, "close spotify");
            Ok(One("what is the difference between px4 and ardupilot").Kind == Kind.Ask, "question");

            // ---------------- v5.1 parser
            c = One("remember that the wifi password for the lab is on the fridge");
            Ok(c.Kind == Kind.Remember && c.Query.StartsWith("the wifi"), "remember: " + c);
            Ok(Parser.ParseAll("remember to buy milk and call mom").Count == 1, "remember keeps 'and call'");
            c = One("what did i say about the wifi password");
            Ok(c.Kind == Kind.Recall && c.Query == "the wifi password", "recall: " + c);
            Ok(One("search my notes for exam dates").Kind == Kind.Recall, "search my notes");
            c = One("save this as coding mode");
            Ok(c.Kind == Kind.SaveWorkspace && c.Target == "coding mode", "save ws: " + c);
            c = One("coding mode");
            Ok(c.Kind == Kind.Workspace && c.Target == "coding", "ws: " + c);
            c = One("start study mode");
            Ok(c.Kind == Kind.Workspace && c.Target == "study", "start study mode: " + c);
            Ok(One("start focus mode").Kind == Kind.FocusStart, "start focus mode stays focus timer");
            Ok(One("stop coding mode").Kind == Kind.WorkEnd, "stop coding mode");
            Ok(One("i'm done working").Kind == Kind.WorkEnd, "i'm done working");
            Ok(One("this song is fine").Kind == Kind.FocusMusicOk, "this song is fine");
            Ok(One("what should i do now").Kind == Kind.Plan, "what should i do now");
            Ok(One("plan my evening").Kind == Kind.Plan, "plan my evening");
            Ok(One("wrap up my day").Kind == Kind.WindDown, "wrap up my day");
            Ok(One("what is the capital of france").Kind == Kind.Ask, "plain question still Ask");
            Ok(One("open notion").Kind == Kind.Open, "open notion still Open");

            // ---------------- v5.1 focus music + routines + workspace names
            var cfg = new Settings();
            Ok(FocusGuard.IsFocusMusic(cfg, "lofi hip hop radio - beats to relax/study to"), "lofi is focus music");
            Ok(FocusGuard.IsFocusMusic(cfg, "10 Hours Brown Noise"), "brown noise ok");
            Ok(!FocusGuard.IsFocusMusic(cfg, "Blinding Lights \u2014 The Weeknd"), "pop song alerts");
            Ok(!FocusGuard.IsFocusMusic(cfg, "The most popular post"), "'ost' doesn't match inside 'most'/'post'");
            cfg.FocusMusicAllow = "the weeknd";
            Ok(FocusGuard.IsFocusMusic(cfg, "Blinding Lights \u2014 The Weeknd"), "allowlisted artist ok");
            Ok(Workspaces.Canon("my Coding Mode") == "coding", "canon name");
            var rows = new List<UsageRow>();
            for (int d = 1; d <= 5; d++) rows.Add(new UsageRow { At = DateTime.Now.Date.AddDays(-d).AddHours(21).AddMinutes(d * 3), Kind = "ws", Name = "coding mode" });
            rows.Add(new UsageRow { At = DateTime.Now.Date.AddDays(-2).AddHours(9), Kind = "ws", Name = "study mode" });
            var found = Routines.Find(rows, 3);
            Ok(found.Count == 1 && found[0].Name == "coding mode" && found[0].Days == 5 && found[0].Time.Hours == 21, "routine learned: coding mode ~21:00");

            var pv = Briefing.ParseVerdicts("| N | work | open | header |\n1 | Exam Cell | open | Room numbers changed for two papers\n2 | personal | skip | Just a sale", 2);
            Ok(pv[0] == "→ open: Room numbers changed for two papers", "loose verdict 1: " + pv[0]);
            Ok(pv[1] == "skip: Just a sale (personal)", "loose verdict 2: " + pv[1]);

            // ---------------- notification DB (fake database, same schema as Windows')
            string tmp = Path.Combine(Path.GetTempPath(), "pip-test-" + Guid.NewGuid().ToString("N").Substring(0, 6) + ".db");
            using (var db = new Sqlite(tmp, false))
            {
                db.Query("CREATE TABLE NotificationHandler (RecordId INTEGER PRIMARY KEY, PrimaryId TEXT)");
                db.Query("CREATE TABLE Notification (Id INTEGER PRIMARY KEY, HandlerId INTEGER, Type TEXT, Payload BLOB, ArrivalTime INTEGER)");
                db.Query("INSERT INTO NotificationHandler VALUES (1, '5319275A.WhatsAppDesktop_cv1g1gvanyjgm!App')");
                db.Query("INSERT INTO NotificationHandler VALUES (2, 'Microsoft.YourPhone_8wekyb3d8bbwe!App')");
                db.Query("INSERT INTO NotificationHandler VALUES (3, 'Microsoft.Teams')");
                long now = DateTime.Now.ToFileTimeUtc(), old = DateTime.Now.AddDays(-3).ToFileTimeUtc();
                Ins(db, 10, 1, "<toast><visual><binding template='ToastGeneric'><text>Rahul</text><text>hey are you coming</text></binding></visual></toast>", now);
                Ins(db, 11, 1, "<toast><visual><binding template='ToastGeneric'><text>Rahul</text><text>??</text></binding></visual></toast>", now);
                Ins(db, 12, 1, "<toast><visual><binding template='ToastGeneric'><text>Mom</text><text>call me</text></binding></visual></toast>", now);
                Ins(db, 13, 2, "<toast scenario='incomingCall'><visual><binding template='ToastGeneric'><text>Incoming call</text><text>Mom</text></binding></visual><actions><action content='Accept' arguments='a'/><action content='Decline' arguments='d'/></actions></toast>", now);
                Ins(db, 14, 3, "<toast><visual><binding><text>Teams msg</text></binding></visual></toast>", now);
                Ins(db, 15, 1, "<toast><visual><binding><text>Old chat</text></binding></visual></toast>", old);
            }
            NotifDb.TestDb = tmp;
            var toasts = NotifDb.Since(DateTime.Now.AddHours(-2));
            Ok(toasts.Count == 4, "4 toasts from WhatsApp/Phone in window (got " + toasts.Count + ")");
            int calls = 0, wa = 0;
            foreach (var t in toasts) { if (t.IsCall) calls++; if (t.App == "whatsapp") wa++; }
            Ok(calls == 1, "one call toast");
            Ok(wa == 3, "three WhatsApp toasts");
            var call = toasts.Find(t => t.IsCall);
            Ok(call != null && call.App == "phone" && call.Buttons.Contains("Accept"), "call is Phone Link with Accept button");
            NotifDb.TestDb = null;
            try { File.Delete(tmp); } catch { }

            // ---------------- Gmail helpers
            Ok(Gmail.Decode("=?UTF-8?B?SGVsbG8gV29ybGQ=?=") == "Hello World", "rfc2047 B");
            Ok(Gmail.Decode("=?utf-8?Q?Caf=C3=A9_time?=") == "Café time", "rfc2047 Q");
            string mime = "BODY[TEXT]<0> {999}\n--XYZ\nContent-Type: text/plain; charset=utf-8\nContent-Transfer-Encoding: base64\n\n" +
                Convert.ToBase64String(Encoding.UTF8.GetBytes("Your exam timetable is attached. Please check room numbers.")) +
                "\n--XYZ\nContent-Type: text/html\n\n<p>html</p>\n--XYZ--";
            string snip = Gmail.Snippet("multipart/alternative; boundary=\"XYZ\"", "", mime);
            Ok(snip.StartsWith("Your exam timetable"), "multipart base64 snippet: " + snip);
            string qp = Gmail.Snippet("text/html; charset=utf-8", "quoted-printable", "x\n<p>Sale =E2=80=94 50% off</p>");
            Ok(qp.Contains("Sale — 50% off"), "qp html snippet: " + qp);

            // ---------------- news parsing + ranking
            string rss = "<rss><channel><item><title>OpenAI releases new open-source model</title><link>https://a.example/1</link><pubDate>" + DateTime.UtcNow.AddHours(-2).ToString("r") + "</pubDate></item>" +
                         "<item><title>Old story</title><link>https://a.example/2</link><pubDate>" + DateTime.UtcNow.AddDays(-3).ToString("r") + "</pubDate></item></channel></rss>";
            string atom = "<feed xmlns='http://www.w3.org/2005/Atom'><entry><title>OpenAI releases a new open-source model, again</title><link rel='alternate' href='https://b.example/1'/><updated>" + DateTime.UtcNow.AddHours(-1).ToString("yyyy-MM-ddTHH:mm:ssZ") + "</updated></entry></feed>";
            var items = new List<NewsItem>();
            items.AddRange(News.ParseFeed("Techmeme", rss));
            items.AddRange(News.ParseFeed("The Verge", atom));
            Ok(items.Count == 3, "parsed 3 feed items");
            var hn = new NewsItem { Title = "Tiny CSS trick", Url = "x", Points = 120, Comments = 10, Time = DateTime.Now.AddHours(-10) };
            hn.Sources.Add("Hacker News");
            items.Add(hn);
            var top = News.Rank(items, 5);
            Ok(top.Count == 2, "old story dropped and duplicates merged (got " + top.Count + ")");
            Ok(top.Count > 0 && top[0].Sources.Count == 2, "story in two outlets ranks first");

            // ---------------- live: real public feeds (no keys)
            if (args.Length > 0 && args[0] == "live")
            {
                System.Net.ServicePointManager.SecurityProtocol = (System.Net.SecurityProtocolType)3072;
                var sw = System.Diagnostics.Stopwatch.StartNew();
                string prob;
                var live = News.Top("hn,techmeme,verge,bleeping,ars,reddit", 5, out prob);
                Console.WriteLine("LIVE news in " + sw.ElapsedMilliseconds + " ms" + (prob != null ? " (" + prob + ")" : ""));
                foreach (var n in live) Console.WriteLine("  " + n.Score.ToString("0.0") + "  [" + string.Join(", ", n.Sources.ToArray()) + "]  " + n.Title);
                Ok(live.Count >= 3, "live news returned items");
            }

            // ---------------- live: the private local model + embeddings (needs Ollama on this PC)
            if (args.Length > 0 && args[0] == "local")
            {
                var lc = new Settings();
                var sw2 = System.Diagnostics.Stopwatch.StartNew();
                string why;
                string r = LocalAi.Chat(lc, null, "Reply with just the word: ready", 20, 240000, out why);
                Console.WriteLine("LOCAL chat (" + lc.LocalModel + ") in " + sw2.ElapsedMilliseconds + " ms: " + (r ?? "FAILED: " + why));
                Ok(r != null, "local chat works");
                sw2.Restart();
                string v = LocalAi.Chat(lc, Briefing.EmailSystem,
                    "1. From: Exam Cell | Subject: Revised timetable | Preview: Room numbers changed for two papers.\n2. From: ShopMart | Subject: 70% OFF today only | Preview: Big sale.\n" + Briefing.EmailFormat, 160, 240000, out why);
                Console.WriteLine("LOCAL verdicts in " + sw2.ElapsedMilliseconds + " ms:\n" + (v ?? "FAILED: " + why));
                sw2.Restart();
                var e = LocalAi.Embed(lc, new List<string> { "search_query: wifi password" }, false, out why);
                Console.WriteLine("LOCAL embed in " + sw2.ElapsedMilliseconds + " ms: " + (e != null ? e[0].Length + " dims" : "FAILED: " + why));
                System.Threading.Thread.Sleep(1500);
                Console.WriteLine("Loaded models after (should be none): " + Net.Get("http://localhost:11434/api/ps", 3000));
            }

            Console.WriteLine(pass + " passed, " + fail + " failed");
            return fail == 0 ? 0 : 1;
        }

        static void Ins(Sqlite db, int id, int handler, string xml, long time)
        {
            db.Query("INSERT INTO Notification VALUES (" + id + ", " + handler + ", 'toast', '" + xml.Replace("'", "''") + "', " + time + ")");
        }
    }
}
