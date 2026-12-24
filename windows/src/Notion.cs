using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace DeskPip
{
    sealed class TodoItem
    {
        public string Id, Text;
        public bool Checked, Pending, Local, AllDay;
        public int Depth;
        public DateTime? Due;           // local time; all-day dates mean "by the end of that day"

        public TimeSpan Left { get { return Due.HasValue ? Due.Value - DateTime.Now : TimeSpan.MaxValue; } }

        // "2d", "5h", "12m", "late"
        public string Badge
        {
            get
            {
                if (!Due.HasValue) return null;
                TimeSpan l = Left;
                if (l.TotalSeconds < 0) return "late";
                if (l.TotalMinutes < 60) return Math.Max(1, (int)Math.Ceiling(l.TotalMinutes)) + "m";
                if (l.TotalHours < 24) return (int)l.TotalHours + "h";
                return (int)Math.Ceiling(l.TotalDays - 0.0001) + "d";
            }
        }

        public static DateTime? ParseDate(string iso, out bool allDay)
        {
            allDay = false;
            if (string.IsNullOrEmpty(iso)) return null;
            if (iso.Length <= 10)
            {
                DateTime d;
                if (!DateTime.TryParseExact(iso, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d)) return null;
                allDay = true;
                return d.Date.AddDays(1).AddSeconds(-1);
            }
            DateTimeOffset o;
            if (DateTimeOffset.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out o)) return o.LocalDateTime;
            return null;
        }
    }

    sealed class NotionException : Exception
    {
        public NotionException(string msg) : base(msg) { }
    }

    // Talks to the Notion REST API directly (no SDK). Reads every to-do block on one page,
    // including ones inside columns/toggles and nested sub-tasks, can tick them off,
    // create new to-do blocks, and delete existing blocks.
    static class NotionApi
    {
        const string Base = "https://api.notion.com/v1/";
        const string Version = "2022-06-28";
        static readonly HashSet<string> Containers = new HashSet<string> {
            "column_list", "column", "toggle", "callout", "synced_block", "quote",
            "heading_1", "heading_2", "heading_3", "bulleted_list_item", "numbered_list_item"
        };

        public static List<TodoItem> Fetch(string token, string pageId)
        {
            var list = new List<TodoItem>();
            int budget = 30;                         // hard cap on requests per refresh
            Walk(token, pageId, 0, 0, list, ref budget);
            return list;
        }

        static void Walk(string token, string blockId, int depth, int level, List<TodoItem> list, ref int budget)
        {
            string cursor = null;
            do
            {
                if (budget-- <= 0) return;
                string url = Base + "blocks/" + blockId + "/children?page_size=100";
                if (cursor != null) url += "&start_cursor=" + Uri.EscapeDataString(cursor);
                var res = Json.Parse(Request("GET", url, token, null)) as Dictionary<string, object>;
                if (res == null) return;
                var results = Json.Get(res, "results") as List<object>;
                if (results != null)
                {
                    foreach (object o in results)
                    {
                        var b = o as Dictionary<string, object>;
                        if (b == null) continue;
                        string type = Json.Get(b, "type") as string;
                        string id = Json.Get(b, "id") as string;
                        bool kids = Json.Get(b, "has_children") is bool && (bool)Json.Get(b, "has_children");
                        if (type == "to_do")
                        {
                            var td = Json.Get(b, "to_do") as Dictionary<string, object>;
                            var item = new TodoItem { Id = id, Depth = depth };
                            string due;
                            item.Text = PlainText(td, out due);
                            bool allDay;
                            item.Due = TodoItem.ParseDate(due, out allDay);
                            item.AllDay = allDay;
                            item.Checked = td != null && Json.Get(td, "checked") is bool && (bool)Json.Get(td, "checked");
                            list.Add(item);
                            if (kids && depth < 2) Walk(token, id, depth + 1, level + 1, list, ref budget);
                        }
                        else if (kids && level < 3 && type != null && Containers.Contains(type))
                        {
                            Walk(token, id, depth, level + 1, list, ref budget);
                        }
                    }
                }
                bool more = Json.Get(res, "has_more") is bool && (bool)Json.Get(res, "has_more");
                cursor = more ? Json.Get(res, "next_cursor") as string : null;
            } while (cursor != null);
        }

        // Text of the to-do, with any @date / @remind mention pulled out as the deadline.
        static string PlainText(Dictionary<string, object> td, out string due)
        {
            due = null;
            if (td == null) return "";
            var rt = Json.Get(td, "rich_text") as List<object>;
            if (rt == null) return "";
            var sb = new StringBuilder();
            foreach (object o in rt)
            {
                var d = o as Dictionary<string, object>;
                if (d == null) continue;
                if (due == null && (Json.Get(d, "type") as string) == "mention")
                {
                    var m = Json.Get(d, "mention") as Dictionary<string, object>;
                    if (m != null && (Json.Get(m, "type") as string) == "date")
                    {
                        var date = Json.Get(m, "date") as Dictionary<string, object>;
                        due = Json.Get(date, "start") as string;
                        if (due != null) continue;
                    }
                }
                sb.Append(Json.Get(d, "plain_text") as string);
            }
            string s = Regex.Replace(sb.ToString().Replace("\n", " "), @"\s+", " ").Trim().TrimEnd('-', '–', '—', ',', ':').Trim();
            return s.Length == 0 ? "(untitled)" : s;
        }

        public static void SetChecked(string token, string blockId, bool value)
        {
            string body = "{\"to_do\":{\"checked\":" + (value ? "true" : "false") + "}}";
            Request("PATCH", Base + "blocks/" + blockId, token, body);
        }

        // Creates a new to_do block as a child of the given page/block.
        // Returns the new block's ID so the caller can track it.
        public static string CreateTodo(string token, string pageId, string text, DateTime? due, bool allDay)
        {
            string richText;
            if (due.HasValue)
            {
                // Encode the due date as a @date mention inline, then the task text.
                string iso = allDay
                    ? due.Value.Date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)
                    : due.Value.ToString("yyyy-MM-ddTHH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
                // Build rich_text: [date mention, space, text]
                richText =
                    "{\"type\":\"mention\",\"mention\":{\"type\":\"date\",\"date\":{\"start\":\"" + iso + "\"}},\"plain_text\":\"" + EscapeJson("@" + iso) + "\"}," +
                    "{\"type\":\"text\",\"text\":{\"content\":\" " + EscapeJson(text) + "\"}}";
            }
            else
            {
                richText = "{\"type\":\"text\",\"text\":{\"content\":\"" + EscapeJson(text) + "\"}}";
            }
            string body = "{\"children\":[{\"object\":\"block\",\"type\":\"to_do\",\"to_do\":{\"rich_text\":[" + richText + "],\"checked\":false}}]}";
            string resp = Request("PATCH", Base + "blocks/" + pageId + "/children", token, body);
            // Parse the returned block id from the results array
            var parsed = Json.Parse(resp) as System.Collections.Generic.Dictionary<string, object>;
            if (parsed == null) return null;
            var results = Json.Get(parsed, "results") as System.Collections.Generic.List<object>;
            if (results == null || results.Count == 0) return null;
            var first = results[0] as System.Collections.Generic.Dictionary<string, object>;
            return first == null ? null : Json.Get(first, "id") as string;
        }

        // Permanently deletes (archives) a Notion block.
        public static void DeleteBlock(string token, string blockId)
        {
            Request("DELETE", Base + "blocks/" + blockId, token, null);
        }

        // Updates the text and/or due date of an existing to_do block.
        public static void UpdateTodo(string token, string blockId, string text, DateTime? due, bool allDay)
        {
            string richText;
            if (due.HasValue)
            {
                string iso = allDay
                    ? due.Value.Date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)
                    : due.Value.ToString("yyyy-MM-ddTHH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
                richText =
                    "{\"type\":\"mention\",\"mention\":{\"type\":\"date\",\"date\":{\"start\":\"" + iso + "\"}},\"plain_text\":\"@" + iso + "\"}," +
                    "{\"type\":\"text\",\"text\":{\"content\":\" " + EscapeJson(text) + "\"}}";
            }
            else
            {
                richText = "{\"type\":\"text\",\"text\":{\"content\":\"" + EscapeJson(text) + "\"}}";
            }
            string body = "{\"to_do\":{\"rich_text\":[" + richText + "]}}";
            Request("PATCH", Base + "blocks/" + blockId, token, body);
        }

        static string EscapeJson(string s)
        {
            if (s == null) return "";
            var sb = new StringBuilder();
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"':  sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4", System.Globalization.CultureInfo.InvariantCulture));
                        else sb.Append(c);
                        break;
                }
            }
            return sb.ToString();
        }

        static string Request(string method, string url, string token, string body)
        {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = method;
            req.Headers["Authorization"] = "Bearer " + token;
            req.Headers["Notion-Version"] = Version;
            req.Accept = "application/json";
            req.UserAgent = "DeskPip/1.0";
            req.Timeout = 15000;
            req.ReadWriteTimeout = 15000;
            try
            {
                if (body != null)
                {
                    byte[] bytes = Encoding.UTF8.GetBytes(body);
                    req.ContentType = "application/json";
                    req.ContentLength = bytes.Length;
                    using (Stream s = req.GetRequestStream()) s.Write(bytes, 0, bytes.Length);
                }
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var rd = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                    return rd.ReadToEnd();
            }
            catch (WebException ex)
            {
                var hr = ex.Response as HttpWebResponse;
                if (hr == null) throw new NotionException("Can't reach Notion. Check your internet connection.");
                int code = (int)hr.StatusCode;
                string detail = "";
                try
                {
                    using (var rd = new StreamReader(hr.GetResponseStream(), Encoding.UTF8))
                    {
                        var err = Json.Parse(rd.ReadToEnd()) as Dictionary<string, object>;
                        if (err != null) detail = Json.Get(err, "message") as string ?? "";
                    }
                }
                catch { }
                if (code == 401) throw new NotionException("Notion rejected the token. Paste it again in Notion setup.");
                if (code == 404 || code == 403)
                    throw new NotionException("Notion can't see that page. Personal token: make sure it was made for the workspace this page is in. Connection token: open the page → ••• → Connections → add your connection.");
                if (code == 429) throw new NotionException("Notion says slow down. Try refresh in a minute.");
                throw new NotionException("Notion error " + code + (detail.Length > 0 ? ": " + detail : ""));
            }
        }

        // Accepts a full page link (also side-peek "?p=" links) or a raw id.
        public static string PageIdFrom(string input)
        {
            if (string.IsNullOrWhiteSpace(input)) return null;
            input = input.Trim();
            // "Copy link to block" links end in #<block id>: read just that block (e.g. one callout of to-dos)
            var block = Regex.Match(input, @"#([0-9a-fA-F]{32})\b");
            if (block.Success) return Dash(block.Groups[1].Value);
            var peek = Regex.Match(input, @"[?&]p=([0-9a-fA-F]{32})");
            if (peek.Success) return Dash(peek.Groups[1].Value);
            string path = input;
            int q = path.IndexOfAny(new[] { '?', '#' });
            if (q >= 0) path = path.Substring(0, q);
            string compact = path.Replace("-", "");
            var all = Regex.Matches(compact, "[0-9a-fA-F]{32}");
            if (all.Count == 0) return null;
            return Dash(all[all.Count - 1].Value);
        }

        static string Dash(string h)
        {
            h = h.ToLowerInvariant();
            return h.Substring(0, 8) + "-" + h.Substring(8, 4) + "-" + h.Substring(12, 4) + "-" + h.Substring(16, 4) + "-" + h.Substring(20);
        }
    }

    // Holds the to-do list and refreshes it off the UI thread.
    sealed class NotionStore
    {
        public List<TodoItem> Items = new List<TodoItem>();
        public string Error;
        public bool Loading;
        public DateTime LastOk = DateTime.MinValue;
        DateTime lastTry = DateTime.MinValue;
        readonly Action<Action> ui;
        readonly Func<Settings> cfg;
        public event Action Changed;

        public NotionStore(Action<Action> ui, Func<Settings> cfg) { this.ui = ui; this.cfg = cfg; }

        public bool Configured { get { var c = cfg(); return c.NotionToken.Length > 0 && c.NotionPage.Length > 0; } }

        public int OpenCount
        {
            get { int n = 0; foreach (var i in Items) if (!i.Checked) n++; return n; }
        }

        public void RefreshIfStale(int seconds)
        {
            if ((DateTime.Now - lastTry).TotalSeconds >= seconds) Refresh();
        }

        public void Refresh()
        {
            if (Loading || !Configured) { Fire(); return; }
            Loading = true;
            lastTry = DateTime.Now;
            Fire();
            string token = cfg().NotionToken, page = NotionApi.PageIdFrom(cfg().NotionPage);
            ThreadPool.QueueUserWorkItem(delegate
            {
                List<TodoItem> items = null;
                string err = null;
                try
                {
                    if (page == null) throw new NotionException("That doesn't look like a Notion page link.");
                    items = NotionApi.Fetch(token, page);
                }
                catch (NotionException ex) { err = ex.Message; }
                catch (Exception ex) { err = "Couldn't load to-dos: " + ex.Message; }
                ui(delegate
                {
                    Loading = false;
                    Error = err;
                    if (items != null) { Items = items; LastOk = DateTime.Now; }
                    Fire();
                });
            });
        }

        public void Toggle(TodoItem item)
        {
            if (item.Pending) return;
            item.Checked = !item.Checked;
            item.Pending = true;
            Fire();
            bool target = item.Checked;
            string token = cfg().NotionToken;
            ThreadPool.QueueUserWorkItem(delegate
            {
                string err = null;
                try { NotionApi.SetChecked(token, item.Id, target); }
                catch (NotionException ex) { err = ex.Message; }
                catch (Exception ex) { err = ex.Message; }
                ui(delegate
                {
                    item.Pending = false;
                    if (err != null) { item.Checked = !target; Error = "Couldn't update: " + err; }
                    else Error = null;
                    Fire();
                });
            });
        }

        // Creates a new to-do on the Notion page and adds a matching item to the local list.
        // The item is optimistically added; if Notion rejects it we remove it and surface the error.
        public void CreateTodo(string text, DateTime? due, bool allDay)
        {
            if (!Configured) return;
            var item = new TodoItem
            {
                Id = null,          // will be filled in after the API round-trip
                Text = text,
                Due = due,
                AllDay = allDay,
                Checked = false,
                Local = false,
                Pending = true,
                Depth = 0
            };
            Items.Add(item);
            Fire();
            Settings c = cfg();
            string token = c.NotionToken;
            string pageId = NotionApi.PageIdFrom(c.NotionPage);
            ThreadPool.QueueUserWorkItem(delegate
            {
                string id = null; string err = null;
                try { id = NotionApi.CreateTodo(token, pageId, text, due, allDay); }
                catch (NotionException ex) { err = ex.Message; }
                catch (Exception ex) { err = ex.Message; }
                ui(delegate
                {
                    item.Pending = false;
                    if (id != null)
                    {
                        item.Id = id;
                        Error = null;
                    }
                    else
                    {
                        Items.Remove(item);
                        Error = "Couldn't add to Notion: " + (err ?? "no id returned");
                    }
                    Fire();
                });
            });
        }

        // Deletes a Notion block (archives it). The item is removed from the local list immediately.
        public void DeleteItem(TodoItem item)
        {
            if (item.Pending) return;
            Items.Remove(item);
            Fire();
            string token = cfg().NotionToken;
            string blockId = item.Id;
            if (string.IsNullOrEmpty(blockId)) return;     // orphaned optimistic item; nothing to delete remotely
            ThreadPool.QueueUserWorkItem(delegate
            {
                string err = null;
                try { NotionApi.DeleteBlock(token, blockId); }
                catch (NotionException ex) { err = ex.Message; }
                catch (Exception ex) { err = ex.Message; }
                if (err != null) ui(delegate { Error = "Couldn't delete from Notion: " + err; Fire(); });
            });
        }

        // Renames the Notion to-do block text (keeps its due date).
        public void UpdateText(TodoItem item, string newText)
        {
            if (item.Pending || string.IsNullOrEmpty(item.Id)) return;
            item.Text = newText;
            item.Pending = true;
            Fire();
            string token = cfg().NotionToken; string blockId = item.Id;
            DateTime? due = item.Due; bool allDay = item.AllDay;
            ThreadPool.QueueUserWorkItem(delegate
            {
                string err = null;
                try { NotionApi.UpdateTodo(token, blockId, newText, due, allDay); }
                catch (NotionException ex) { err = ex.Message; }
                catch (Exception ex) { err = ex.Message; }
                ui(delegate
                {
                    item.Pending = false;
                    if (err != null) Error = "Couldn't rename in Notion: " + err;
                    else Error = null;
                    Fire();
                });
            });
        }

        // Changes the due date of a Notion to-do block (keeps its text).
        public void UpdateDue(TodoItem item, DateTime? due, bool allDay)
        {
            if (item.Pending || string.IsNullOrEmpty(item.Id)) return;
            item.Due = due; item.AllDay = allDay;
            item.Pending = true;
            Fire();
            string token = cfg().NotionToken; string blockId = item.Id; string text = item.Text;
            ThreadPool.QueueUserWorkItem(delegate
            {
                string err = null;
                try { NotionApi.UpdateTodo(token, blockId, text, due, allDay); }
                catch (NotionException ex) { err = ex.Message; }
                catch (Exception ex) { err = ex.Message; }
                ui(delegate
                {
                    item.Pending = false;
                    if (err != null) Error = "Couldn't reschedule in Notion: " + err;
                    else Error = null;
                    Fire();
                });
            });
        }

        void Fire() { var h = Changed; if (h != null) h(); }
    }

    // Minimal JSON reader: objects -> Dictionary, arrays -> List, numbers -> double.
    static class Json
    {
        public static object Get(Dictionary<string, object> d, string key)
        {
            object v;
            return d != null && d.TryGetValue(key, out v) ? v : null;
        }

        public static object Parse(string s)
        {
            int i = 0;
            return Value(s, ref i);
        }

        static void Ws(string s, ref int i) { while (i < s.Length && char.IsWhiteSpace(s[i])) i++; }

        static object Value(string s, ref int i)
        {
            Ws(s, ref i);
            if (i >= s.Length) return null;
            char c = s[i];
            if (c == '{')
            {
                var d = new Dictionary<string, object>();
                i++; Ws(s, ref i);
                if (i < s.Length && s[i] == '}') { i++; return d; }
                while (i < s.Length)
                {
                    Ws(s, ref i);
                    string k = Str(s, ref i);
                    Ws(s, ref i); i++;            // ':'
                    d[k] = Value(s, ref i);
                    Ws(s, ref i);
                    if (i < s.Length && s[i] == ',') { i++; continue; }
                    i++;                           // '}'
                    break;
                }
                return d;
            }
            if (c == '[')
            {
                var l = new List<object>();
                i++; Ws(s, ref i);
                if (i < s.Length && s[i] == ']') { i++; return l; }
                while (i < s.Length)
                {
                    l.Add(Value(s, ref i));
                    Ws(s, ref i);
                    if (i < s.Length && s[i] == ',') { i++; continue; }
                    i++;                           // ']'
                    break;
                }
                return l;
            }
            if (c == '"') return Str(s, ref i);
            if (c == 't') { i += 4; return true; }
            if (c == 'f') { i += 5; return false; }
            if (c == 'n') { i += 4; return null; }
            int start = i;
            while (i < s.Length && "+-0123456789.eE".IndexOf(s[i]) >= 0) i++;
            double num;
            double.TryParse(s.Substring(start, i - start), NumberStyles.Float, CultureInfo.InvariantCulture, out num);
            return num;
        }

        static string Str(string s, ref int i)
        {
            var sb = new StringBuilder();
            i++;                                   // opening quote
            while (i < s.Length)
            {
                char c = s[i++];
                if (c == '"') break;
                if (c != '\\') { sb.Append(c); continue; }
                char e = s[i++];
                switch (e)
                {
                    case 'n': sb.Append('\n'); break;
                    case 't': sb.Append('\t'); break;
                    case 'r': sb.Append('\r'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'u':
                        sb.Append((char)int.Parse(s.Substring(i, 4), NumberStyles.HexNumber));
                        i += 4;
                        break;
                    default: sb.Append(e); break;
                }
            }
            return sb.ToString();
        }
    }
}
