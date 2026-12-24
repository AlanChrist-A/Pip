using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml;

namespace DeskPip
{
    sealed class NewsItem
    {
        public string Title = "", Url = "", Line = "";
        public double Points, Comments, Score;
        public DateTime Time = DateTime.MinValue;
        public readonly List<string> Sources = new List<string>();
        public HashSet<string> Words;
    }

    // R5: "internet-breaker" tech news from free public feeds (no keys). Ranks what's both breaking
    // and interesting: fast-rising Hacker News / Reddit posts, stories several outlets carry, and
    // keywords like launch / breach / outage / zero-day.
    static class News
    {
        public static readonly string[][] Feeds =
        {
            new[] { "techmeme", "Techmeme", "https://www.techmeme.com/feed.xml" },
            new[] { "verge", "The Verge", "https://www.theverge.com/rss/index.xml" },
            new[] { "bleeping", "BleepingComputer", "https://www.bleepingcomputer.com/feed/" },
            new[] { "ars", "Ars Technica", "https://feeds.arstechnica.com/arstechnica/index" },
        };

        static readonly string[] Hot = { "launch", "launches", "released", "release", "unveil", "announces", "breach", "hacked", "hack", "outage", "down",
            "leak", "leaked", "zero-day", "0-day", "vulnerability", "exploit", "ransomware", "model", "gpt", "gemini", "claude", "llama", "open source",
            "open-source", "acquire", "acquires", "acquisition", "banned", "ban", "lawsuit", "recall", "shuts down", "layoffs", "record" };

        static readonly HashSet<string> Stop = new HashSet<string> { "the", "a", "an", "and", "or", "of", "to", "in", "on", "for", "with", "is", "are", "its",
            "it", "at", "by", "from", "as", "be", "this", "that", "new", "now", "after", "over", "how", "why", "what", "says", "your", "you", "will", "has", "have", "can" };

        // Fetches all enabled sources in parallel (each with its own timeout) and returns the top `count`.
        public static List<NewsItem> Top(string sources, int count, out string problems)
        {
            var all = new List<NewsItem>();
            var errs = new List<string>();
            var gate = new object();
            var jobs = new List<Thread>();
            string on = "," + (sources ?? "") + ",";
            Action<string, Action> job = delegate (string name, Action work)
            {
                var t = new Thread(delegate ()
                {
                    try { work(); }
                    catch { lock (gate) errs.Add(name); }
                }) { IsBackground = true };
                jobs.Add(t);
                t.Start();
            };
            if (on.Contains(",hn,")) job("Hacker News", delegate { var l = HackerNews(); lock (gate) all.AddRange(l); });
            if (on.Contains(",reddit,")) job("Reddit", delegate
            {
                List<NewsItem> l;
                // Reddit often blocks the JSON for apps that aren't signed in; its RSS feed still works
                try { l = Reddit(); } catch { l = Rss("Reddit", "https://www.reddit.com/r/technology/top/.rss?t=day"); }
                lock (gate) all.AddRange(l);
            });
            foreach (var f in Feeds)
            {
                var feed = f;
                if (on.Contains("," + feed[0] + ",")) job(feed[1], delegate { var l = Rss(feed[1], feed[2]); lock (gate) all.AddRange(l); });
            }
            foreach (var t in jobs) t.Join(15000);
            List<NewsItem> snapshot;
            lock (gate) { snapshot = new List<NewsItem>(all); problems = errs.Count > 0 ? "couldn't reach " + string.Join(", ", errs.ToArray()) : null; }
            return Rank(snapshot, count);
        }

        // v5.3: each look at the news shows stories you haven't seen yet today; older ones only fill gaps.
        static readonly string ShownFile = System.IO.Path.Combine(Settings.Dir, "news_shown.txt");

        public static List<NewsItem> FreshFirst(List<NewsItem> ranked, int count)
        {
            string today = DateTime.Now.ToString("yyyy-MM-dd");
            var shown = new HashSet<string>();
            try
            {
                if (System.IO.File.Exists(ShownFile))
                {
                    string[] lines = System.IO.File.ReadAllLines(ShownFile);
                    if (lines.Length > 0 && lines[0] == today) for (int i = 1; i < lines.Length; i++) shown.Add(lines[i]);
                }
            }
            catch { }
            var pick = new List<NewsItem>();
            foreach (var n in ranked) if (pick.Count < count && !shown.Contains(Key(n))) pick.Add(n);
            foreach (var n in ranked) if (pick.Count < count && !pick.Contains(n)) pick.Add(n);
            foreach (var n in pick) shown.Add(Key(n));
            try
            {
                var outp = new List<string> { today };
                outp.AddRange(shown);
                System.IO.File.WriteAllLines(ShownFile, outp.ToArray());
            }
            catch { }
            return pick;
        }

        static string Key(NewsItem n)
        {
            string t = n.Title.ToLowerInvariant().Trim();
            return t.Length > 80 ? t.Substring(0, 80) : t;
        }

        public static List<NewsItem> Rank(List<NewsItem> items, int count)
        {
            DateTime now = DateTime.Now;
            var clusters = new List<NewsItem>();
            foreach (var it in items)
            {
                if (it.Title.Length == 0) continue;
                if (it.Time != DateTime.MinValue && (now - it.Time).TotalHours > 24) continue;
                it.Words = Words(it.Title);
                NewsItem home = null;
                foreach (var c in clusters) if (Similar(c.Words, it.Words)) { home = c; break; }
                if (home == null) { clusters.Add(it); continue; }
                // the same story from another outlet: merge, keep the strongest numbers
                foreach (string s in it.Sources) if (!home.Sources.Contains(s)) home.Sources.Add(s);
                home.Points = Math.Max(home.Points, it.Points);
                home.Comments = Math.Max(home.Comments, it.Comments);
                if (home.Url.Length == 0) home.Url = it.Url;
                home.Words.UnionWith(it.Words);
            }
            foreach (var c in clusters)
            {
                double hours = c.Time == DateTime.MinValue ? 12 : Math.Max(0.5, (now - c.Time).TotalHours);
                double s = 0;
                foreach (string src in c.Sources) if (src != "Hacker News" && src != "Reddit") { s += 1.2; break; }   // an editor picked it
                s += Math.Log10(1 + c.Points) * 2.0;                    // HN points / Reddit score
                s += Math.Min(3.0, c.Comments / hours / 40.0);           // comment velocity: people are arguing about it right now
                s += (c.Sources.Count - 1) * 2.2;                        // carried by several outlets
                string low = " " + c.Title.ToLowerInvariant() + " ";
                foreach (string k in Hot) if (low.Contains(" " + k + " ") || low.Contains(" " + k + ",") || low.Contains(" " + k + ":")) { s += 1.5; break; }
                if (hours < 6) s += 0.8;
                c.Score = s;
            }
            clusters.Sort((a, b) => b.Score.CompareTo(a.Score));
            // variety: one source (usually Hacker News) may fill at most count-2 slots on its own
            var pick = new List<NewsItem>();
            var per = new Dictionary<string, int>();
            int cap = Math.Max(2, count - 2);
            foreach (var c in clusters)
            {
                if (pick.Count >= count) break;
                if (c.Sources.Count == 1)
                {
                    int n; per.TryGetValue(c.Sources[0], out n);
                    if (n >= cap) continue;
                    per[c.Sources[0]] = n + 1;
                }
                pick.Add(c);
            }
            foreach (var c in clusters) { if (pick.Count >= count) break; if (!pick.Contains(c)) pick.Add(c); }
            return pick;
        }

        static HashSet<string> Words(string title)
        {
            var w = new HashSet<string>();
            foreach (Match m in Regex.Matches(title.ToLowerInvariant(), @"[a-z0-9][a-z0-9\-\.]+"))
            {
                string x = m.Value.Trim('.', '-');
                if (x.Length >= 3 && !Stop.Contains(x)) w.Add(x);
            }
            return w;
        }

        static bool Similar(HashSet<string> a, HashSet<string> b)
        {
            if (a.Count == 0 || b.Count == 0) return false;
            int shared = 0;
            foreach (string x in a) if (b.Contains(x)) shared++;
            double jac = (double)shared / (a.Count + b.Count - shared);
            return jac >= 0.34 || shared >= 4;
        }

        // ------------------------------------------------------------------ sources
        static List<NewsItem> HackerNews()
        {
            var list = new List<NewsItem>();
            long since = (long)(DateTime.UtcNow.AddHours(-24) - new DateTime(1970, 1, 1)).TotalSeconds;
            string url = "https://hn.algolia.com/api/v1/search?tags=story&hitsPerPage=40&numericFilters=points%3E100,created_at_i%3E" + since;
            var root = Json.Parse(Net.Get(url, 10000)) as Dictionary<string, object>;
            var hits = Json.Get(root, "hits") as List<object>;
            if (hits == null) return list;
            foreach (object o in hits)
            {
                var h = o as Dictionary<string, object>;
                var it = new NewsItem();
                it.Title = Json.Get(h, "title") as string ?? "";
                it.Url = Json.Get(h, "url") as string ?? "";
                string id = Json.Get(h, "objectID") as string ?? "";
                if (it.Url.Length == 0 && id.Length > 0) it.Url = "https://news.ycombinator.com/item?id=" + id;
                it.Points = Num(Json.Get(h, "points"));
                it.Comments = Num(Json.Get(h, "num_comments"));
                double t = Num(Json.Get(h, "created_at_i"));
                if (t > 0) it.Time = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(t).ToLocalTime();
                it.Sources.Add("Hacker News");
                list.Add(it);
            }
            return list;
        }

        static List<NewsItem> Reddit()
        {
            var list = new List<NewsItem>();
            var root = Json.Parse(Net.Get("https://www.reddit.com/r/technology/top.json?t=day&limit=25", 10000)) as Dictionary<string, object>;
            var data = Json.Get(root, "data") as Dictionary<string, object>;
            var kids = Json.Get(data, "children") as List<object>;
            if (kids == null) return list;
            foreach (object o in kids)
            {
                var d = Json.Get(o as Dictionary<string, object>, "data") as Dictionary<string, object>;
                if (d == null) continue;
                var it = new NewsItem();
                it.Title = System.Net.WebUtility.HtmlDecode(Json.Get(d, "title") as string ?? "");
                it.Url = Json.Get(d, "url") as string ?? "";
                it.Points = Num(Json.Get(d, "score")) / 3.0;            // Reddit scores run higher than HN points
                it.Comments = Num(Json.Get(d, "num_comments")) / 3.0;
                double t = Num(Json.Get(d, "created_utc"));
                if (t > 0) it.Time = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(t).ToLocalTime();
                it.Sources.Add("Reddit");
                list.Add(it);
            }
            return list;
        }

        public static List<NewsItem> ParseFeed(string name, string xml)
        {
            var list = new List<NewsItem>();
            var doc = new XmlDocument { XmlResolver = null };
            doc.LoadXml(xml);
            XmlNodeList nodes = doc.GetElementsByTagName("item");
            bool atom = nodes.Count == 0;
            if (atom) nodes = doc.GetElementsByTagName("entry");
            int n = 0;
            foreach (XmlNode node in nodes)
            {
                if (++n > 30) break;
                var it = new NewsItem();
                foreach (XmlNode c in node.ChildNodes)
                {
                    string ln = c.LocalName;
                    if (ln == "title") it.Title = Clean(c.InnerText);
                    else if (ln == "link")
                    {
                        var el = c as XmlElement;
                        string href = el != null ? el.GetAttribute("href") : "";
                        if (href.Length > 0) { if (it.Url.Length == 0 || el.GetAttribute("rel") == "alternate") it.Url = href; }
                        else if (c.InnerText.Trim().Length > 0) it.Url = c.InnerText.Trim();
                    }
                    else if (ln == "pubDate" || ln == "published" || ln == "updated" || ln == "date")
                    {
                        DateTime d;
                        if (it.Time == DateTime.MinValue && TryDate(c.InnerText.Trim(), out d)) it.Time = d;
                    }
                }
                it.Sources.Add(name);
                list.Add(it);
            }
            return list;
        }

        static List<NewsItem> Rss(string name, string url) { return ParseFeed(name, Net.Get(url, 10000)); }

        static string Clean(string s)
        {
            s = System.Net.WebUtility.HtmlDecode(Regex.Replace(s ?? "", @"<[^>]+>", ""));
            return Regex.Replace(s, @"\s+", " ").Trim();
        }

        static bool TryDate(string s, out DateTime d)
        {
            s = Regex.Replace(s, @"\s(GMT|UT|UTC|Z)$", " +0000");
            s = Regex.Replace(s, @"\s(EST)$", " -0500").Replace(" EDT", " -0400").Replace(" PST", " -0800").Replace(" PDT", " -0700");
            DateTimeOffset o;
            if (DateTimeOffset.TryParse(s, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AllowWhiteSpaces, out o)) { d = o.LocalDateTime; return true; }
            d = DateTime.MinValue;
            return false;
        }

        static double Num(object o)
        {
            if (o is double) return (double)o;
            if (o is long) return (long)o;
            if (o is int) return (int)o;
            double d;
            return o is string && double.TryParse((string)o, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out d) ? d : 0;
        }

        // One punchy line per headline. Public data, so the cloud fast lane is fine; titles are the fallback.
        public static void Summarize(List<NewsItem> items, string fb, string fk, string fm)
        {
            foreach (var it in items) it.Line = it.Title;
            if (items.Count == 0 || string.IsNullOrEmpty(fb) || string.IsNullOrEmpty(fm)) return;
            var sb = new StringBuilder();
            for (int i = 0; i < items.Count; i++) sb.Append(i + 1).Append(". ").Append(items[i].Title).Append(" [").Append(string.Join(", ", items[i].Sources.ToArray())).Append("]\n");
            try
            {
                string r = Ai.Chat(fb, fk, fm,
                    "You write a tech news ticker. For each numbered headline, write ONE punchy, plain-English line (max 16 words) saying what happened and why it matters. No hype words, no emojis. Reply exactly as numbered lines: 1. ...",
                    sb.ToString(), 700, false, 20000);
                foreach (string line in r.Split('\n'))
                {
                    var m = Regex.Match(line.Trim(), @"^(\d+)[\.\)]\s*(.+)$");
                    int k;
                    if (m.Success && int.TryParse(m.Groups[1].Value, out k) && k >= 1 && k <= items.Count) items[k - 1].Line = m.Groups[2].Value.Trim().Trim('*').Trim();
                }
            }
            catch { }
        }
    }
}
