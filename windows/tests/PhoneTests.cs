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

            foreach (string s in new[] { "find vivo", "find my phone", "ring my phone", "where's my phone", "where is vivo" })
                Ok(Parser.ParseAll(s).Count == 1 && Parser.ParseAll(s)[0].Kind == Kind.FindPhone, s);
            Ok(Parser.ParseAll("call mom")[0].Kind == Kind.Call && Parser.ParseAll("ring rahul")[0].Kind == Kind.Call, "calling people still works");
            foreach (string b in new[] { "lock", "shot", "mute", "brief" })
                Ok(Parser.ParseAll(PhoneLink.Phrase(b))[0].Kind != Kind.Unknown, "button " + b);
            Ok(PhoneLink.Phrase("open cmd") == null && PhoneLink.Phrase("") == null, "nothing outside the list runs");

            foreach (string s in new[] { "ping", "media\tplay", "op\tx", "run\tlock", "run\tbrief" }) Ok(PhoneLink.AwayOk(s), "away: " + s);
            foreach (string s in new[] { "move\t1\t1", "button\t0\t1", "scroll\t9", "text\ta", "key\tenter", "say\tlock", "clip", "clip\tx", "call\t1", "mic\t1", "pcm\tAAAA", "scan\t5000", "part\tAA==", "run\tcode", "wheel\t0\t1\t0\t0", "run\tshot", "run\tmute", "run\tlock\tx", "" }) Ok(!PhoneLink.AwayOk(s), "never away: " + s);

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
            Console.WriteLine(pass + " passed, " + fail + " failed");
            return fail;
        }
    }
}
