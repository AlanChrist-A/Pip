using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

namespace DeskPip
{
    sealed class Mail
    {
        public string Uid = "", From = "", Subject = "", Snippet = "", GmId = "";   // GmId: Gmail message id (hex) for a direct link
        public DateTime Date;
        public bool Promo;              // Gmail's Promotions / Social / Forums tabs
        public string Verdict = "";     // filled by the local model
    }

    // R2: read-only Gmail over IMAP (TLS) with a Google app password. Uses EXAMINE (read-only mailbox)
    // and BODY.PEEK, so nothing is ever marked as read, moved or deleted.
    sealed class Imap : IDisposable
    {
        readonly TcpClient tcp;
        readonly SslStream ssl;
        int tag;

        public Imap(string host, int port, int timeoutMs)
        {
            tcp = new TcpClient();
            var ar = tcp.BeginConnect(host, port, null, null);
            if (!ar.AsyncWaitHandle.WaitOne(timeoutMs)) { tcp.Close(); throw new IOException("Gmail didn't answer (no internet?)"); }
            tcp.EndConnect(ar);
            tcp.ReceiveTimeout = timeoutMs;
            tcp.SendTimeout = timeoutMs;
            ssl = new SslStream(tcp.GetStream(), false);
            ssl.AuthenticateAsClient(host);
            ReadLine();                                  // greeting
        }

        // Sends one command; returns the untagged lines with any {literal} payloads inlined as strings.
        public List<string> Cmd(string command)
        {
            string t = "p" + (++tag);
            byte[] b = Encoding.UTF8.GetBytes(t + " " + command + "\r\n");
            ssl.Write(b, 0, b.Length);
            ssl.Flush();
            var lines = new List<string>();
            while (true)
            {
                string line = ReadLine();
                if (line.StartsWith(t + " "))
                {
                    string rest = line.Substring(t.Length + 1);
                    if (!rest.StartsWith("OK")) throw new ImapException(rest);
                    return lines;
                }
                // a literal: "... {123}" followed by exactly 123 bytes
                var sb = new StringBuilder(line);
                Match m;
                while ((m = Regex.Match(sb.ToString(), @"\{(\d+)\}$")).Success)
                {
                    int n = int.Parse(m.Groups[1].Value);
                    byte[] data = ReadBytes(n);
                    sb.Append("\n").Append(Encoding.UTF8.GetString(data)).Append("\n");
                    sb.Append(ReadLine());
                }
                lines.Add(sb.ToString());
            }
        }

        readonly List<byte> pend = new List<byte>();
        readonly byte[] buf = new byte[8192];
        int bufLen, bufPos;

        int ReadByte()
        {
            if (bufPos >= bufLen)
            {
                bufLen = ssl.Read(buf, 0, buf.Length);
                bufPos = 0;
                if (bufLen <= 0) throw new IOException("Gmail closed the connection");
            }
            return buf[bufPos++];
        }

        string ReadLine()
        {
            pend.Clear();
            while (true)
            {
                int c = ReadByte();
                if (c == '\n') break;
                if (c != '\r') pend.Add((byte)c);
                if (pend.Count > 1000000) throw new IOException("line too long");
            }
            return Encoding.UTF8.GetString(pend.ToArray());
        }

        byte[] ReadBytes(int n)
        {
            var r = new byte[n];
            for (int i = 0; i < n; i++) r[i] = (byte)ReadByte();
            return r;
        }

        public static string Quote(string s) { return "\"" + (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"") + "\""; }

        public void Dispose()
        {
            try { Cmd("LOGOUT"); } catch { }
            try { ssl.Dispose(); } catch { }
            try { tcp.Close(); } catch { }
        }
    }

    sealed class ImapException : Exception { public ImapException(string m) : base(m) { } }

    static class Gmail
    {
        // Unread mail that arrived after `since`, newest first (at most `max`).
        public static List<Mail> Unread(string user, string appPassword, DateTime since, int max)
        {
            var result = new List<Mail>();
            using (var imap = new Imap("imap.gmail.com", 993, 15000))
            {
                try { imap.Cmd("LOGIN " + Imap.Quote(user) + " " + Imap.Quote(appPassword.Replace(" ", ""))); }
                catch (ImapException ex)
                {
                    string m = ex.Message.ToLowerInvariant();
                    if (m.Contains("auth") || m.Contains("credentials") || m.Contains("password"))
                        throw new IOException("Gmail refused the app password (check the address and the 16-letter app password)");
                    throw new IOException("Gmail login failed: " + ex.Message);
                }
                imap.Cmd("EXAMINE INBOX");                  // read-only: can't change flags
                long epoch = (long)(since.ToUniversalTime() - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
                var all = Search(imap, "is:unread after:" + epoch);
                if (all.Count == 0) return result;
                var promo = new HashSet<string>(Search(imap, "is:unread after:" + epoch + " (category:promotions OR category:social OR category:forums)"));
                all.Reverse();                               // newest first
                if (all.Count > max) all.RemoveRange(max, all.Count - max);
                foreach (string uid in all)
                {
                    var mail = Fetch(imap, uid);
                    if (mail == null) continue;
                    mail.Promo = promo.Contains(uid);
                    result.Add(mail);
                }
                // count promotions we didn't fetch, so the summary can say "and 14 promotions"
                foreach (string p in promo) { bool have = false; foreach (var r in result) if (r.Uid == p) { have = true; break; } if (!have) result.Add(new Mail { Uid = p, Promo = true }); }
            }
            return result;
        }

        // Marks one message read (the only write Pip does in Gmail, and only when you ask).
        public static void MarkRead(string user, string appPassword, string uid)
        {
            using (var imap = new Imap("imap.gmail.com", 993, 15000))
            {
                imap.Cmd("LOGIN " + Imap.Quote(user) + " " + Imap.Quote(appPassword.Replace(" ", "")));
                imap.Cmd("SELECT INBOX");
                imap.Cmd("UID STORE " + uid + " +FLAGS (\\Seen)");
            }
        }

        static List<string> Search(Imap imap, string gmailQuery)
        {
            var ids = new List<string>();
            foreach (string line in imap.Cmd("UID SEARCH X-GM-RAW " + Imap.Quote(gmailQuery)))
                if (line.StartsWith("* SEARCH"))
                    foreach (string p in line.Substring(8).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)) ids.Add(p);
            return ids;
        }

        static Mail Fetch(Imap imap, string uid)
        {
            var lines = imap.Cmd("UID FETCH " + uid + " (X-GM-MSGID BODY.PEEK[HEADER.FIELDS (FROM SUBJECT DATE CONTENT-TYPE CONTENT-TRANSFER-ENCODING)] BODY.PEEK[TEXT]<0.6000>)");
            string all = string.Join("\n", lines.ToArray());
            int hStart = all.IndexOf("HEADER.FIELDS", StringComparison.Ordinal);
            int tStart = all.IndexOf("BODY[TEXT]", StringComparison.Ordinal);
            if (hStart < 0) return null;
            string header, text;
            if (tStart > hStart) { header = all.Substring(hStart, tStart - hStart); text = all.Substring(tStart); }
            else if (tStart >= 0) { header = all.Substring(hStart); text = all.Substring(tStart, hStart - tStart); }
            else { header = all.Substring(hStart); text = ""; }
            var h = Headers(header);
            var m = new Mail { Uid = uid };
            var gm = Regex.Match(all, @"X-GM-MSGID (\d+)");
            if (gm.Success) { ulong id; if (ulong.TryParse(gm.Groups[1].Value, out id)) m.GmId = id.ToString("x"); }
            m.From = FriendlyFrom(Decode(Get(h, "from")));
            m.Subject = Decode(Get(h, "subject"));
            DateTime d;
            m.Date = DateTime.TryParse(Regex.Replace(Get(h, "date"), @"\s*\(.*\)$", ""), CultureInfo.InvariantCulture, DateTimeStyles.None, out d) ? d : DateTime.Now;
            m.Snippet = Snippet(Get(h, "content-type"), Get(h, "content-transfer-encoding"), text);
            return m;
        }

        static string Get(Dictionary<string, string> h, string k) { string v; return h.TryGetValue(k, out v) ? v : ""; }

        public static Dictionary<string, string> Headers(string block)
        {
            var d = new Dictionary<string, string>();
            string cur = null;
            foreach (string raw in block.Replace("\r", "").Split('\n'))
            {
                if (raw.Length == 0) continue;
                if ((raw[0] == ' ' || raw[0] == '\t') && cur != null) { d[cur] += " " + raw.Trim(); continue; }
                int c = raw.IndexOf(':');
                if (c <= 0 || raw.Contains("BODY[")) continue;
                cur = raw.Substring(0, c).Trim().ToLowerInvariant();
                if (cur.Contains(" ")) { cur = null; continue; }
                d[cur] = raw.Substring(c + 1).Trim();
            }
            return d;
        }

        static string FriendlyFrom(string from)
        {
            var m = Regex.Match(from, "^\\s*\"?([^\"<]+?)\"?\\s*<");
            return m.Success ? m.Groups[1].Value.Trim() : from.Trim('<', '>', ' ');
        }

        // RFC 2047 encoded words: =?UTF-8?B?...?= and =?UTF-8?Q?...?=
        public static string Decode(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            s = Regex.Replace(s, @"\?=\s+=\?", "?==?");
            return Regex.Replace(s, @"=\?([^?]+)\?([bBqQ])\?([^?]*)\?=", delegate (Match m)
            {
                try
                {
                    Encoding enc = Encoding.GetEncoding(m.Groups[1].Value);
                    byte[] bytes = m.Groups[2].Value.ToUpperInvariant() == "B" ? Convert.FromBase64String(m.Groups[3].Value) : QpBytes(m.Groups[3].Value.Replace('_', ' '));
                    return enc.GetString(bytes);
                }
                catch { return m.Value; }
            });
        }

        static byte[] QpBytes(string s)
        {
            var ms = new MemoryStream();
            for (int i = 0; i < s.Length; i++)
            {
                if (s[i] == '=' && i + 2 < s.Length && Uri.IsHexDigit(s[i + 1]) && Uri.IsHexDigit(s[i + 2]))
                { ms.WriteByte(Convert.ToByte(s.Substring(i + 1, 2), 16)); i += 2; }
                else if (s[i] == '=' && i + 1 < s.Length && (s[i + 1] == '\n' || s[i + 1] == '\r'))
                { i++; if (i + 1 < s.Length && s[i] == '\r' && s[i + 1] == '\n') i++; }
                else ms.WriteByte((byte)s[i]);
            }
            return ms.ToArray();
        }

        // First readable ~400 characters of the body: picks the text/plain part (or strips the HTML one).
        public static string Snippet(string contentType, string transfer, string raw)
        {
            int nl = raw.IndexOf('\n');
            string body = nl >= 0 ? raw.Substring(nl + 1) : raw;
            string text;
            var bm = Regex.Match(contentType ?? "", "boundary=\"?([^\";]+)\"?", RegexOptions.IgnoreCase);
            if (bm.Success)
            {
                string boundary = "--" + bm.Groups[1].Value;
                string plain = null, html = null;
                foreach (string part in body.Split(new[] { boundary }, StringSplitOptions.None))
                {
                    int sep = part.Replace("\r", "").IndexOf("\n\n", StringComparison.Ordinal);
                    if (sep < 0) continue;
                    string p = part.Replace("\r", "");
                    var ph = Headers(p.Substring(0, sep));
                    string ct = Get(ph, "content-type").ToLowerInvariant();
                    string pb = DecodeBody(p.Substring(sep + 2), Get(ph, "content-transfer-encoding"), ct);
                    if (ct.StartsWith("multipart/"))
                    {
                        string inner = Snippet(Get(ph, "content-type"), "", "\n" + p.Substring(sep + 2));
                        if (inner.Length > 0 && plain == null) plain = inner;
                    }
                    else if (ct.StartsWith("text/plain") && plain == null) plain = pb;
                    else if (ct.StartsWith("text/html") && html == null) html = StripHtml(pb);
                }
                text = plain ?? html ?? "";
            }
            else
            {
                text = DecodeBody(body, transfer, (contentType ?? "").ToLowerInvariant());
                if ((contentType ?? "").ToLowerInvariant().Contains("html")) text = StripHtml(text);
            }
            text = Regex.Replace(text, @"https?://\S+", "");
            text = Regex.Replace(text, @"\s+", " ").Trim();
            return text.Length > 400 ? text.Substring(0, 400) : text;
        }

        static string DecodeBody(string b, string transfer, string ct)
        {
            string t = (transfer ?? "").Trim().ToLowerInvariant();
            Encoding enc = Encoding.UTF8;
            var cm = Regex.Match(ct ?? "", "charset=\"?([^\";]+)\"?");
            if (cm.Success) { try { enc = Encoding.GetEncoding(cm.Groups[1].Value); } catch { } }
            try
            {
                if (t == "base64")
                {
                    string clean = Regex.Replace(b, @"[^A-Za-z0-9+/=]", "");
                    clean = clean.Substring(0, clean.Length - clean.Length % 4);   // the fetch may cut it mid-block
                    return enc.GetString(Convert.FromBase64String(clean));
                }
                if (t == "quoted-printable") return enc.GetString(QpBytes(b.Replace("\r\n", "\n")));
            }
            catch { }
            return b;
        }

        public static string StripHtml(string html)
        {
            string s = Regex.Replace(html, @"<(style|script|head)[\s\S]*?</\1>", " ", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"<[^>]+>", " ");
            s = s.Replace("&nbsp;", " ").Replace("&amp;", "&").Replace("&lt;", "<").Replace("&gt;", ">").Replace("&quot;", "\"").Replace("&#39;", "'");
            s = Regex.Replace(s, @"&#?\w+;", " ");
            return s;
        }
    }
}
