using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml;

namespace DeskPip
{
    // Minimal read-only SQLite access through winsqlite3.dll, which ships with Windows 10/11.
    sealed class Sqlite : IDisposable
    {
        [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_open_v2", CallingConvention = CallingConvention.StdCall)]
        static extern int open_v2(byte[] filename, out IntPtr db, int flags, IntPtr vfs);
        [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_close_v2", CallingConvention = CallingConvention.StdCall)]
        static extern int close_v2(IntPtr db);
        [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_prepare_v2", CallingConvention = CallingConvention.StdCall)]
        static extern int prepare_v2(IntPtr db, byte[] sql, int nByte, out IntPtr stmt, IntPtr tail);
        [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_step", CallingConvention = CallingConvention.StdCall)]
        static extern int step(IntPtr stmt);
        [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_finalize", CallingConvention = CallingConvention.StdCall)]
        static extern int finalize(IntPtr stmt);
        [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_column_count", CallingConvention = CallingConvention.StdCall)]
        static extern int column_count(IntPtr stmt);
        [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_column_type", CallingConvention = CallingConvention.StdCall)]
        static extern int column_type(IntPtr stmt, int col);
        [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_column_int64", CallingConvention = CallingConvention.StdCall)]
        static extern long column_int64(IntPtr stmt, int col);
        [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_column_blob", CallingConvention = CallingConvention.StdCall)]
        static extern IntPtr column_blob(IntPtr stmt, int col);
        [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_column_bytes", CallingConvention = CallingConvention.StdCall)]
        static extern int column_bytes(IntPtr stmt, int col);
        [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_errmsg", CallingConvention = CallingConvention.StdCall)]
        static extern IntPtr errmsg(IntPtr db);

        const int SQLITE_ROW = 100, SQLITE_DONE = 101, SQLITE_NULL = 5, SQLITE_INTEGER = 1;
        const int OPEN_READONLY = 1, OPEN_READWRITE = 2, OPEN_CREATE = 4;
        IntPtr db;

        public Sqlite(string path, bool readOnly)
        {
            int r = open_v2(Z(path), out db, readOnly ? OPEN_READONLY : OPEN_READWRITE | OPEN_CREATE, IntPtr.Zero);
            if (r != 0) { string m = Err(); close_v2(db); db = IntPtr.Zero; throw new IOException("sqlite open failed (" + r + "): " + m); }
        }

        static byte[] Z(string s) { return Encoding.UTF8.GetBytes(s + "\0"); }
        string Err() { try { return db == IntPtr.Zero ? "" : Marshal.PtrToStringAnsi(errmsg(db)); } catch { return ""; } }

        // Each row: long for integers, byte[] for text/blobs, null for NULL.
        public List<object[]> Query(string sql)
        {
            var rows = new List<object[]>();
            IntPtr st;
            if (prepare_v2(db, Z(sql), -1, out st, IntPtr.Zero) != 0) throw new IOException("sqlite query failed: " + Err());
            try
            {
                int n = column_count(st);
                while (true)
                {
                    int r = step(st);
                    if (r == SQLITE_DONE) break;
                    if (r != SQLITE_ROW) throw new IOException("sqlite step failed: " + Err());
                    var row = new object[n];
                    for (int i = 0; i < n; i++)
                    {
                        int t = column_type(st, i);
                        if (t == SQLITE_NULL) row[i] = null;
                        else if (t == SQLITE_INTEGER) row[i] = column_int64(st, i);
                        else
                        {
                            IntPtr p = column_blob(st, i);
                            int len = column_bytes(st, i);
                            var b = new byte[Math.Max(0, len)];
                            if (len > 0 && p != IntPtr.Zero) Marshal.Copy(p, b, 0, len);
                            row[i] = b;
                        }
                    }
                    rows.Add(row);
                }
            }
            finally { finalize(st); }
            return rows;
        }

        public void Dispose() { if (db != IntPtr.Zero) { close_v2(db); db = IntPtr.Zero; } }
    }

    sealed class Toast
    {
        public long Id;
        public string App = "";          // "whatsapp", "phone" or "other"
        public string Handler = "";      // Windows app id
        public DateTime Arrival;
        public string Scenario = "";     // "incomingCall" for call toasts
        public List<string> Texts = new List<string>();
        public List<string> Buttons = new List<string>();
        public string Title { get { return Texts.Count > 0 ? Texts[0] : ""; } }
        public bool IsCall
        {
            get
            {
                if (Scenario == "incomingCall") return true;
                string all = string.Join(" ", Texts.ToArray()).ToLowerInvariant();
                return Regex.IsMatch(all, @"\bincoming (voice |video )?call\b");
            }
        }
    }

    // R2/R4: reads the toasts other apps showed you, from Windows' own notification database.
    // Read-only: it copies the database to a private temp folder, reads the copy, and deletes it.
    // Only toasts from WhatsApp Desktop and Phone Link are returned.
    static class NotifDb
    {
        public static string Folder { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\Windows\Notifications"); } }
        public static string DbPath { get { return Path.Combine(Folder, "wpndatabase.db"); } }
        public static string TestDb = null;      // tests point this at a fake database

        public static string AppOf(string handler)
        {
            string h = (handler ?? "").ToLowerInvariant();
            if (h.Contains("whatsapp")) return "whatsapp";
            if (h.Contains("yourphone") || h.Contains("phonelink") || h.Contains("phoneexperience")) return "phone";
            return "other";
        }

        // Toasts from WhatsApp / Phone Link that arrived after `since`, oldest first.
        public static List<Toast> Since(DateTime since)
        {
            var list = new List<Toast>();
            string src = TestDb ?? DbPath;
            if (!File.Exists(src)) throw new FileNotFoundException("Windows notification database not found");
            string dir = null, path = src;
            try
            {
                if (TestDb == null)
                {
                    dir = Path.Combine(Path.GetTempPath(), "DeskPip-n" + Guid.NewGuid().ToString("N").Substring(0, 8));
                    Directory.CreateDirectory(dir);
                    path = Path.Combine(dir, "n.db");
                    CopyShared(src, path);
                    if (File.Exists(src + "-wal")) CopyShared(src + "-wal", path + "-wal");
                }
                long ft = since.ToFileTimeUtc();
                using (var db = new Sqlite(path, TestDb != null))
                {
                    var rows = db.Query(
                        "SELECT n.Id, h.PrimaryId, n.ArrivalTime, n.Payload FROM Notification n " +
                        "JOIN NotificationHandler h ON h.RecordId = n.HandlerId " +
                        "WHERE n.Type = 'toast' AND n.ArrivalTime > " + ft + " AND (" +
                        "h.PrimaryId LIKE '%WhatsApp%' OR h.PrimaryId LIKE '%YourPhone%' OR h.PrimaryId LIKE '%PhoneLink%' OR h.PrimaryId LIKE '%PhoneExperience%') " +
                        "ORDER BY n.ArrivalTime");
                    foreach (var r in rows)
                    {
                        var t = new Toast();
                        t.Id = r[0] is long ? (long)r[0] : 0;
                        t.Handler = Str(r[1]);
                        t.App = AppOf(t.Handler);
                        long arr = r[2] is long ? (long)r[2] : 0;
                        try { t.Arrival = arr > 0 ? DateTime.FromFileTimeUtc(arr).ToLocalTime() : DateTime.MinValue; } catch { t.Arrival = DateTime.MinValue; }
                        ParsePayload(r[3] as byte[], t);
                        list.Add(t);
                    }
                }
            }
            finally
            {
                if (dir != null) { try { Directory.Delete(dir, true); } catch { } }
            }
            return list;
        }

        static void CopyShared(string from, string to)
        {
            using (var i = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var o = new FileStream(to, FileMode.CreateNew, FileAccess.Write))
                i.CopyTo(o);
        }

        static string Str(object o)
        {
            var b = o as byte[];
            return b == null ? "" : Encoding.UTF8.GetString(b);
        }

        public static void ParsePayload(byte[] payload, Toast t)
        {
            if (payload == null || payload.Length == 0) return;
            string xml = Encoding.UTF8.GetString(payload).Trim('\0', ' ', '\r', '\n', '﻿');
            try
            {
                var doc = new XmlDocument { XmlResolver = null };
                doc.LoadXml(xml);
                var root = doc.DocumentElement;
                if (root == null) return;
                t.Scenario = root.GetAttribute("scenario") ?? "";
                foreach (XmlNode n in doc.GetElementsByTagName("text"))
                {
                    string s = (n.InnerText ?? "").Trim();
                    if (s.Length > 0) t.Texts.Add(s);
                }
                foreach (XmlElement a in doc.GetElementsByTagName("action"))
                {
                    string c = a.GetAttribute("content");
                    if (!string.IsNullOrEmpty(c)) t.Buttons.Add(c);
                }
            }
            catch { }
        }
    }

    // R4: watches the notification database and raises CallStarted when a call toast arrives from
    // Phone Link (or WhatsApp, when allowed). The folder watch is free while nothing changes; the
    // database is only read after a change, at most every 0.6 s.
    sealed class CallWatcher : IDisposable
    {
        public event Action<Toast> CallStarted;
        public Func<bool> WhatsAppAllowed = delegate { return true; };
        FileSystemWatcher fsw;
        Timer debounce;
        DateTime lastSeen = DateTime.Now;
        readonly HashSet<long> shown = new HashSet<long>();
        readonly object gate = new object();
        int busy;

        public bool Start(out string why)
        {
            why = null;
            try
            {
                if (!Directory.Exists(NotifDb.Folder)) { why = "notification folder not found"; return false; }
                fsw = new FileSystemWatcher(NotifDb.Folder, "wpndatabase.db*");
                fsw.NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size;
                fsw.Changed += delegate { Poke(); };
                fsw.Created += delegate { Poke(); };
                debounce = new Timer(delegate { Check(); }, null, Timeout.Infinite, Timeout.Infinite);
                fsw.EnableRaisingEvents = true;
                return true;
            }
            catch (Exception ex) { why = ex.Message; return false; }
        }

        void Poke() { try { if (debounce != null) debounce.Change(600, Timeout.Infinite); } catch { } }

        void Check()
        {
            if (Interlocked.Exchange(ref busy, 1) == 1) { Poke(); return; }
            try
            {
                DateTime from;
                lock (gate) from = lastSeen.AddSeconds(-5);
                List<Toast> toasts;
                try { toasts = NotifDb.Since(from); } catch { return; }
                foreach (var t in toasts)
                {
                    lock (gate) { if (t.Arrival > lastSeen) lastSeen = t.Arrival; if (!shown.Add(t.Id)) continue; }
                    if (!t.IsCall) continue;
                    if (t.App == "whatsapp" && !WhatsAppAllowed()) continue;
                    if ((DateTime.Now - t.Arrival).TotalSeconds > 45) continue;     // an old call, already over
                    var h = CallStarted; if (h != null) h(t);
                }
            }
            finally { Interlocked.Exchange(ref busy, 0); }
        }

        public void Dispose()
        {
            if (fsw != null) { fsw.EnableRaisingEvents = false; fsw.Dispose(); fsw = null; }
            if (debounce != null) { debounce.Dispose(); debounce = null; }
        }
    }
}
