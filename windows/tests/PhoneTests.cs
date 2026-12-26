using System;
using System.IO;
using System.Text;

namespace DeskPip
{
    static class PhoneTests
    {
        static int pass, fail;
        static void Ok(bool c, string name) { if (c) pass++; else { fail++; Console.WriteLine("FAIL: " + name); } }

        static string Line(string type, string extra) { return "{\"type\":\"" + type + "\",\"cwd\":\"E:\\\\Work\\\\Rocket\",\"isSidechain\":false,\"message\":{" + extra + "}}\n"; }

        static void Notes()
        {
            string d = Path.Combine(Path.GetTempPath(), "pip-notes-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(d, "Pip"));
            try
            {
                foreach (string f in new[] { "New.md", "Edited.md", "Old.md", "Pip\\Own.md" }) File.WriteAllText(Path.Combine(d, f), "x");
                DateTime now = DateTime.Now, old = now.AddDays(-30);
                File.SetCreationTime(Path.Combine(d, "Edited.md"), old);
                File.SetCreationTime(Path.Combine(d, "Old.md"), old); File.SetLastWriteTime(Path.Combine(d, "Old.md"), old);
                string top, a = VaultSearch.Changed(new Settings { Obsidian = true, VaultPath = d }, "today", now, out top);
                Ok(a == "Added today (1): New.\nChanged today (1): Edited." && top.EndsWith("New.md"), "today's notes: " + a);
                Ok(VaultSearch.Changed(new Settings { Obsidian = true, VaultPath = d }, "yesterday", now, out top).StartsWith("No notes") && top == null, "none yesterday");
            }
            finally { Directory.Delete(d, true); }
        }

        static void Signals()
        {
            var b = new SignalBox(null, "none");
            Func<string, bool, bool> has = delegate (string t, bool guarded) { return b.Report(guarded).Contains(t); };
            string rid = "\"type\":\"control_request\",\"request_id\":\"r1\",\"request\":{\"subtype\":\"can_use_tool\",\"tool_name\":";
            b.Hear("{" + rid + "\"PowerShell\",\"input\":{\"command\":\"del secret.txt\"}}}");
            Ok(has("box\theld\t0\t", false) && has("ask\t1\ty\tRun this command?\tdel secret.txt\n", false), "a request reaches the phone: " + b.Report(false));
            b.UsePin(null);
            Ok(has("box\theld\t2\t", true) && !has("secret", true), "no PIN set: nothing but the state leaves");
            b.UsePin("4821");
            Ok(has("box\theld\t1\t", true) && !has("secret", true), "the PIN is needed away from home");
            b.Take("box\tlever\t1\t1".Split('\t'), true);
            Ok(has("ask\t1\t", false), "a lever without the PIN does nothing");
            b.UsePin("4821"); b.Take("box\tpin\t1111".Split('\t'), true); b.Take("box\tpin\t4821".Split('\t'), true);
            Ok(has("ask\t1\t", true), "the right PIN opens it");
            b.UsePin("4821");
            for (int i = 0; i < 5; i++) b.Take("box\tpin\t0000".Split('\t'), true);
            b.Take("box\tpin\t4821".Split('\t'), true);
            Ok(has("box\theld\t3\t", true), "five wrong PINs shut it, even for the right one");
            b.Take("box\tlever\t9\t1".Split('\t'), false);
            Ok(has("ask\t1\t", false), "a pull for another request does nothing");
            b.Take("box\tlever\t1\t0".Split('\t'), false);
            Ok(!has("ask\t", false) && has("box\twork\t0\t", false), "a pull answers it once");
            b.Hear("{" + rid + "\"AskUserQuestion\",\"input\":{\"questions\":[{\"question\":\"One?\",\"options\":[{\"label\":\"A\"},{\"label\":\"B\"}]},{\"question\":\"Two?\",\"options\":[{\"label\":\"C\"}]}]}}}");
            b.Take("box\tpick\t2\t7".Split('\t'), false);
            Ok(has("ask\t2\tq\tOne?\t\npick\tA\t\npick\tB\t\n", false), "a question with its choices: " + b.Report(false));
            b.Take("box\tpick\t2\t1".Split('\t'), false);
            Ok(has("ask\t3\tq\tTwo?", false), "then the next question");
            b.Hear("{\"type\":\"control_cancel_request\",\"request_id\":\"r1\"}");
            Ok(!has("ask\t", false), "a withdrawn request goes away");
            b.Hear("half a line {"); b.Hear("{\"type\":\"result\",\"is_error\":true,\"result\":\"Not logged in \\u00b7 Please run /login\"}");
            Ok(has("box\tfailed\t", false) && has("claude auth login", false), "signed out is explained");
            var big = Json.Parse("{\"file_path\":\"a.txt\",\"content\":\"" + new string('x', 5000) + "\"}") as System.Collections.Generic.Dictionary<string, object>;
            Ok(SignalBox.Detail("Write", big).StartsWith("NOT ALL OF IT FITS HERE: 2007 more"), "a cut request says so");
            string odd = "{\"a\":[1,true,null,\"q\\\"\\n\\u00e9\"],\"b\":{\"c\":1.5}}";
            Ok(SignalBox.Write(Json.Parse(SignalBox.Write(Json.Parse(odd)))) == SignalBox.Write(Json.Parse(odd)) && SignalBox.Write(Json.Parse(odd)) == "{\"a\":[1,true,null,\"q\\\"\\n\u00e9\"],\"b\":{\"c\":1.5}}", "input goes back unchanged: " + SignalBox.Write(Json.Parse(odd)));
            Ok(SignalBox.TitleOf("cut in half\"}\n{\"type\":\"custom-title\",\"customTitle\":\"Rocket\"}\n{\"type\":\"assistant\",\"cwd\":\"E:\\\\R\",\"message\":{\"content\":[{\"type\":\"text\",\"text\":\"Done.\"}]}}\n") == "Rocket|E:\\R|Done.", "a chat's title, folder and last words");
            Ok(SignalBox.GoodPin("1234") && !SignalBox.GoodPin("123") && !SignalBox.GoodPin("12a4") && !SignalBox.GoodPin("123456789") && !SignalBox.GoodPin("1234\n"), "PIN rules");
            Ok(!SignalBox.Args(null, false).Contains("dangerously") && SignalBox.Args(null, false).Contains("--permission-mode manual"), "Claude always asks");
        }

        static System.Net.WebSockets.ClientWebSocket Join(string origin)
        {
            var w = new System.Net.WebSockets.ClientWebSocket();
            if (origin != null) w.Options.SetRequestHeader("Origin", origin);
            try { return w.ConnectAsync(new Uri("ws://localhost:47699/pip/"), System.Threading.CancellationToken.None).Wait(5000) ? w : null; } catch (AggregateException) { return null; }
        }

        static void Tabs()
        {
            var none = System.Threading.CancellationToken.None;
            var t = new TabSound(); string told = ""; int bytes = 0;
            t.Told = delegate (string w, int id) { told += w + id + " "; }; t.Heard = delegate (byte[] b) { bytes += b.Length; };
            t.Open(47699);
            Ok(Join(null) == null && Join("https://evil.example") == null && Join("chrome-extension://aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa") == null, "only Pip's own extension may connect");
            var c = Join(TabSound.Extension);
            Ok(c != null, "the extension connects");
            if (c == null) { t.Dispose(); return; }
            Action<string> say = delegate (string s) { c.SendAsync(new ArraySegment<byte>(Encoding.UTF8.GetBytes(s)), System.Net.WebSockets.WebSocketMessageType.Text, true, none).Wait(); };
            say("hello\tbrave"); say("tabs\n7\tSpotify\n9\tGoogle Meet\nx\tbad\n-1\tbad"); say("took\t7"); say("took\t-7"); say("nonsense");
            c.SendAsync(new ArraySegment<byte>(new byte[3840]), System.Net.WebSockets.WebSocketMessageType.Binary, true, none).Wait();
            c.SendAsync(new ArraySegment<byte>(new byte[100]), System.Net.WebSockets.WebSocketMessageType.Binary, true, none).Wait();
            t.Look(); t.Say("take\t7");
            var got = new byte[100];
            string one = Encoding.UTF8.GetString(got, 0, c.ReceiveAsync(new ArraySegment<byte>(got), none).Result.Count), two = Encoding.UTF8.GetString(got, 0, c.ReceiveAsync(new ArraySegment<byte>(got), none).Result.Count);
            Ok(one == "look" && two == "take\t7", "orders arrive in order");
            for (int i = 0; i < 50 && bytes == 0; i++) System.Threading.Thread.Sleep(20);
            System.Threading.Thread.Sleep(50);
            Ok(t.Browser == "brave" && t.Tabs.Length == 2 && t.Tabs[1].Id == 9 && t.Tabs[1].Name == "Google Meet", "tabs are listed");
            Ok(told == "took7 " && bytes == 3840, "broken messages are ignored: " + told + bytes);
            c.Abort();
            for (int i = 0; i < 50 && t.Browser != ""; i++) System.Threading.Thread.Sleep(20);
            System.Threading.Thread.Sleep(50);
            Ok(t.Browser == "" && t.Tabs.Length == 0 && told == "took7 lost0 ", "a closed browser is forgotten");
            t.Dispose();
        }

        static int Main()
        {
            Ok(PhoneLink.Same("abc", "abc"), "same token");
            Ok(!PhoneLink.Same("abc", "abd") && !PhoneLink.Same("abc", "ab") && !PhoneLink.Same(null, "abc") && !PhoneLink.Same("", null), "wrong tokens refused");

            using (var cert = PhoneLink.NewCert()) Ok(cert.PublicKey.Key.KeySize == 2048 && cert.HasPrivateKey, "pairing key is 2048-bit");
            var r = new PhoneLink.LineReader(new MemoryStream(Encoding.UTF8.GetBytes("one\ntwo\npartial")));
            Ok(r.Next() == "one" && r.Next() == "two" && r.Next() == null, "lines; a partial last line is dropped");
            bool threw = false;
            try { new PhoneLink.LineReader(new MemoryStream(new byte[100000])).Next(); } catch (InvalidDataException) { threw = true; }
            Ok(threw, "an endless line is refused");

            string done = Line("assistant", "\"stop_reason\":\"end_turn\",\"content\":[]");
            string tool = Line("assistant", "\"stop_reason\":\"tool_use\",\"content\":[{\"type\":\"tool_use\",\"name\":\"Bash\"}]");
            string ask = Line("assistant", "\"stop_reason\":\"tool_use\",\"content\":[{\"type\":\"tool_use\",\"name\":\"AskUserQuestion\"}]");
            string user = Line("user", "\"content\":\"hi\"");
            Ok(AgentWatch.StateOf(user + done + "{\"type\":\"last-prompt\"}\n") == "done", "finished turn");
            Ok(AgentWatch.StateOf(done + user) == "work", "new prompt = working");
            Ok(AgentWatch.StateOf(user + tool) == "work", "tool call = working");
            Ok(AgentWatch.StateOf(user + ask) == "wait", "question = needs you");
            Ok(AgentWatch.NameOf(user) == "Rocket", "project name only");
            Ok(AgentWatch.StateOf("garbage \"cwd\" {{{\n") == null, "garbage tolerated");

            foreach (string s in new[] { "wrap up my day", "rap up my day", "wrap up" }) Ok(Parser.ParseAll(s)[0].Kind == Kind.WindDown, s);
            foreach (string s in new[] { "what notes did i add today to obsidian", "what notes did I add to Obsidian today", "which notes have i written this week", "show me my notes added yesterday", "list the notes I changed today" })
                Ok(Parser.ParseAll(s)[0].Kind == Kind.Recall && Parser.ParseAll(s)[0].Target.Length > 0, s);
            Ok(Parser.ParseAll("recall the wifi password")[0].Target == "" && Parser.ParseAll("what is a note")[0].Kind == Kind.Ask, "other questions about notes are untouched");
            Notes();
            Tabs();

            foreach (string s in new[] { "find vivo", "find my phone", "ring my phone", "where's my phone", "where is vivo" })
                Ok(Parser.ParseAll(s).Count == 1 && Parser.ParseAll(s)[0].Kind == Kind.FindPhone, s);
            Ok(Parser.ParseAll("call mom")[0].Kind == Kind.Call && Parser.ParseAll("ring rahul")[0].Kind == Kind.Call, "calling people still works");
            foreach (string b in new[] { "lock", "shot", "mute", "brief" })
                Ok(Parser.ParseAll(PhoneLink.Phrase(b))[0].Kind != Kind.Unknown, "button " + b);
            Ok(PhoneLink.Phrase("open cmd") == null && PhoneLink.Phrase("") == null, "nothing outside the list runs");

            Signals();
            Ok(PhoneLink.AwayOk("box\tlook") && !PhoneLink.AwayOk("boxer"), "Claude works away from home");
            foreach (string s in new[] { "ping", "media\tplay", "op\tx", "run\tlock", "run\tbrief" }) Ok(PhoneLink.AwayOk(s), "away: " + s);
            foreach (string s in new[] { "move\t1\t1", "button\t0\t1", "scroll\t9", "text\ta", "key\tenter", "say\tlock", "clip", "clip\tx", "call\t1", "mic\t1", "pcm\tAAAA", "scan\t5000", "part\tAA==", "run\tcode", "wheel\t0\t1\t0\t0", "run\tshot", "run\tmute", "run\tlock\tx", "ear", "ear\t4", "earmic\t1", "look\tshop", "" }) Ok(!PhoneLink.AwayOk(s), "never away: " + s);

            // changes made on the phone: done once, confirmed, and refused when they make no sense
            string tmp = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "pip-ops-" + Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(tmp);
            var hidden = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic;
            typeof(LocalReminders).GetField("FilePath", hidden).SetValue(null, System.IO.Path.Combine(tmp, "r.txt"));
            typeof(PhoneOps).GetField("DonePath", hidden).SetValue(null, System.IO.Path.Combine(tmp, "d.txt"));
            var blank = new Settings { NotionToken = "", GmailUser = "" };
            var mine = new LocalReminders();
            int ran = -1;
            Func<PhoneOps> make = delegate { return new PhoneOps(new NotionStore(delegate (Action x) { x(); }, delegate { return blank; }), mine, delegate { return blank; }, delegate (Action x) { x(); }, delegate { }, delegate (int secs, bool go) { ran = go ? secs : -secs; }); };
            var ops = make();
            Func<string, string> op = delegate (string l) { ops.Take(l.Split('\t')); var o = new System.Text.StringBuilder(); ops.Report(o); return o.ToString(); };
            Ok(mine.Items.Count == 0, "tests use an empty list of their own");
            Ok(op("op\t00000000000000a1\tadd\tBuy milk\t0") == "did\t00000000000000a1\n" && mine.Items.Count == 1, "a to-do from the phone is added and confirmed");
            Ok(op("op\t00000000000000a1\tadd\tBuy milk\t0") == "did\t00000000000000a1\n" && mine.Items.Count == 1, "sent twice, added once");
            ops = make();
            Ok(op("op\t00000000000000a1\tadd\tBuy milk\t0").Length > 0 && mine.Items.Count == 1, "still once after Pip restarts");
            string tid = mine.Items[0].Id;
            op("op\t00000000000000a2\ttick\t" + tid + "\t1"); Ok(mine.Items[0].Checked, "ticked");
            op("op\t00000000000000a3\ttick\t" + tid + "\t1"); Ok(mine.Items[0].Checked, "ticked on both sides stays ticked");
            op("op\t00000000000000a4\tedit\t" + tid + "\tBuy oat milk"); Ok(mine.Items[0].Text == "Buy oat milk", "reworded");
            Ok(op("op\t00000000000000a5\ttick\tgone\t1").Length > 0, "a to-do deleted on the laptop doesn't get stuck");
            op("op\t00000000000000a6\ttimer\t90\t1"); Ok(ran == 90, "timer carried over");
            Ok(op("op\tnope\tadd\tx\t0") == "" && op("op") == "" && mine.Items.Count == 1, "junk ignored");
            Ok(PhoneOps.Uids("12,34") && !PhoneOps.Uids("1:*") && !PhoneOps.Uids("1\r\nA1 DELETE") && !PhoneOps.Uids("1\n") && !PhoneOps.Uids(""), "only plain mail numbers reach Gmail");
            System.IO.Directory.Delete(tmp, true);
            var ft = new FocusTimer(); ft.Set(90, true); Ok(ft.Running && ft.Text == "01:30", "timer runs on from the phone's time");
            ft.Set(60, false); Ok(!ft.Running && ft.Active && ft.Text == "01:00", "paused"); ft.Set(0, false); Ok(!ft.Active, "finished");

            string odd = "a\\n b\tc\\";
            Ok(PhoneLink.Unescape(PhoneLink.Escape(odd)) == odd && PhoneLink.Unescape(PhoneLink.Escape("1\r\n2")) == "1\r\n2" && PhoneLink.Escape("1\n2\t").IndexOfAny(new[] { '\n', '\t' }) < 0, "clipboard text survives the trip on one line");

            // a grey page with a dark shadow on one side and black strokes
            using (var shot = new System.Drawing.Bitmap(960, 720))
            {
                using (var g = System.Drawing.Graphics.FromImage(shot))
                {
                    using (var b = new System.Drawing.Drawing2D.LinearGradientBrush(new System.Drawing.Point(0, 0), new System.Drawing.Point(961, 0), System.Drawing.Color.FromArgb(80, 78, 70), System.Drawing.Color.FromArgb(215, 210, 200))) g.FillRectangle(b, 0, 0, 960, 720);
                    for (int k = 0; k < 9; k++) g.FillRectangle(System.Drawing.Brushes.Black, 60 + k * 100, 300, 40, 6);
                }
                using (var page = PhoneScan.Page(shot))
                    Ok(page.GetPixel(30, 100).R > 235 && page.GetPixel(930, 100).R > 235 && page.GetPixel(80, 303).R < 60 && page.GetPixel(880, 303).R < 60, "shadow gone, paper white, ink black");
            }
            var sc = new PhoneScan();
            sc.Begin(new[] { "scan", "99999999" }); sc.Part(new[] { "part", "/9g=" }); Ok(sc.End(new[] { "scanned", "1", "0" }) == null, "oversized picture refused");
            sc.Begin(new[] { "scan", "1001" }); sc.Part(new[] { "part", "/9g=" }); Ok(sc.End(new[] { "scanned", "1", "0" }) == null, "half a picture refused");

            int on = 0;
            for (int i = 0; i < 180; i++) if (PhoneInput.SteerOn(50, i)) on++;
            Ok(on == 90, "half steer = half the time");
            Ok(!PhoneInput.SteerOn(3, 0) && PhoneInput.SteerOn(-100, 7) && PhoneInput.SteerOn(10, 0), "dead zone, full lock, and a new turn presses at once");

            Ok(PhoneInput.Chord("ctrl+c").Count == 2 && PhoneInput.Chord("ctrl+c")[1] == 'C' && PhoneInput.Chord("enter")[0] == 13, "keys and shortcuts");
            Ok(PhoneInput.Chord("") == null && PhoneInput.Chord("ctrl+") == null && PhoneInput.Chord("f13") == null && PhoneInput.Chord("ctrl+ctrl") == null && PhoneInput.Chord("\u00e9") == null, "unknown keys refused");
            // moving sound: a recording made at a whisper comes back at full strength, and never wraps around
            float gain = 1000000f;
            byte[] pk = PhoneSound.Pack(new[] { 0.000000957f, -0.000000957f }, ref gain);
            Ok(BitConverter.ToInt16(pk, 0) == 16383 && BitConverter.ToInt16(pk, 2) == -16383, "a whisper turned back up");
            pk = PhoneSound.Pack(new[] { 0.0005f, 0.00025f }, ref gain);
            Ok(Math.Abs(BitConverter.ToInt16(pk, 0) - 32111) < 3 && Math.Abs(BitConverter.ToInt16(pk, 2) - 16055) < 3 && gain < 2000f, "far too loud is lowered, not clipped");
            for (int i = 0; i < 250; i++) PhoneSound.Pack(new[] { 0.0000001f, 0f }, ref gain);
            Ok(BitConverter.ToInt16(PhoneSound.Pack(new[] { 0.000000957f, 0f }, ref gain), 0) == 16383, "back at full level within 5 seconds");

            var who = new System.Collections.Generic.Dictionary<int, string> { { 1, "node" }, { 2, "svchost" }, { 3, "Code" }, { 4, "com.docker.backend" } };
            var srv = Activity.Servers(new System.Collections.Generic.Dictionary<int, int> { { 5173, 1 }, { 5040, 2 }, { 64753, 3 }, { 3000, 3 }, { 445, 1 }, { 8010, 4 }, { 9999, 77 } }, who);
            Ok(srv.Count == 3 && srv[5173] == "Node" && srv[3000] == "VS Code" && srv[8010] == "Docker", "servers listed, Windows' own ports left out");
            Ok(Activity.ChatIn("Trip plan - ChatGPT - Brave") == "ChatGPT" && Activity.ChatIn("Claude") == "Claude" && Activity.ChatIn("Google Gemini notes.txt") == null && Activity.ChatIn("Inbox") == null, "chat windows recognised");
            string ctx = "{\"type\":\"turn_context\",\"payload\":{\"cwd\":\"E:\\\\Work\\\\Rocket\"}}\n", began = "{\"type\":\"event_msg\",\"payload\":{\"type\":\"task_started\"}}\n", end = "{\"type\":\"event_msg\",\"payload\":{\"type\":\"task_complete\"}}\n";
            Ok(AgentWatch.CodexState(began + ctx) == "work Codex Rocket" && AgentWatch.CodexState(began + ctx + end) == "done Codex Rocket" && AgentWatch.CodexState("junk") == "work Codex", "Codex sessions");
            Console.WriteLine(pass + " passed, " + fail + " failed");
            return fail;
        }
    }
}
