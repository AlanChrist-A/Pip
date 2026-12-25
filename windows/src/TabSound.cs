using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace DeskPip
{
    // The sound of single browser tabs. A browser mixes all its tabs into one stream before Windows hears them, so only
    // something inside it can keep them apart: Pip's small extension (the `brave` folder). It connects here, on this computer only.
    sealed class TabSound : IDisposable
    {
        // The browser puts this name on the connection itself, so a web page can't pretend to be the extension.
        public const string Extension = "chrome-extension://jdbndcfnhbgaodiddbdfcjkecclgpaih";
        const int Longest = 16384;

        public sealed class Tab { public int Id; public string Name = ""; }

        readonly object gate = new object();
        HttpListener web;
        WebSocket ws;           // shortcut: one browser at a time, the last to connect. More would need a list here.
        Task last = Task.FromResult(0);
        DateTime asked = DateTime.MinValue;
        public volatile Tab[] Tabs = new Tab[0];
        public volatile string Browser = "";                    // its program's name, while connected
        public Action<string, int> Told = delegate { };         // took, click or lost, and the tab
        public Action<byte[]> Heard = delegate { };             // 20 ms of 48 kHz stereo, 16 bit

        public void Open(int port)
        {
            try
            {
                web = new HttpListener();
                web.Prefixes.Add("http://localhost:" + port + "/pip/");
                web.Start();
            }
            catch (HttpListenerException) { web = null; return; }       // the port is taken: whole apps still work
            var t = Serve(web);
        }

        async Task Serve(HttpListener on)
        {
            while (true)
            {
                HttpListenerContext c;
                try { c = await on.GetContextAsync().ConfigureAwait(false); }
                catch (HttpListenerException) { return; }
                catch (ObjectDisposedException) { return; }
                if (!c.Request.IsWebSocketRequest || c.Request.Headers["Origin"] != Extension || !c.Request.IsLocal)
                {
                    try { c.Response.StatusCode = 403; c.Response.Close(); } catch (HttpListenerException) { }
                    continue;
                }
                var t = Talk(c);
            }
        }

        async Task Talk(HttpListenerContext c)
        {
            WebSocket me = null;
            try
            {
                me = (await c.AcceptWebSocketAsync(null).ConfigureAwait(false)).WebSocket;
                WebSocket old;
                lock (gate) { old = ws; ws = me; Tabs = new Tab[0]; Browser = ""; last = Task.FromResult(0); }
                if (old != null) old.Abort();
                var b = new byte[Longest]; int n = 0;
                while (true)
                {
                    var r = await me.ReceiveAsync(new ArraySegment<byte>(b, n, b.Length - n), CancellationToken.None).ConfigureAwait(false);
                    if (r.MessageType == WebSocketMessageType.Close) break;
                    n += r.Count;
                    if (!r.EndOfMessage) { if (n == b.Length) break; continue; }
                    if (r.MessageType == WebSocketMessageType.Binary) { if (n == 3840) { var x = new byte[n]; Buffer.BlockCopy(b, 0, x, 0, n); Heard(x); } }
                    else Read(Encoding.UTF8.GetString(b, 0, n));
                    n = 0;
                }
            }
            catch (WebSocketException) { }
            catch (HttpListenerException) { }
            catch (ObjectDisposedException) { }
            catch (OperationCanceledException) { }
            bool mine;
            lock (gate) { mine = me != null && ws == me; if (mine) { ws = null; Tabs = new Tab[0]; Browser = ""; } }
            if (me != null) me.Abort();
            if (mine) Told("lost", 0);
        }

        void Read(string s)
        {
            string[] rows = s.Split('\n'), p = rows[0].Split('\t');
            int id;
            if (p[0] == "hello" && p.Length == 2) Browser = PhoneLink.Clean(p[1], 20);
            else if (p[0] == "tabs")
            {
                var l = new List<Tab>();
                for (int i = 1; i < rows.Length && l.Count < 6; i++)
                {
                    string[] q = rows[i].Split('\t');
                    if (q.Length == 2 && Number(q[0], out id)) l.Add(new Tab { Id = id, Name = PhoneLink.Clean(q[1], 40) });
                }
                Tabs = l.ToArray();
            }
            else if ((p[0] == "took" || p[0] == "click" || p[0] == "lost") && p.Length == 2 && Number(p[1], out id)) Told(p[0], id);
        }

        static bool Number(string s, out int n) { return int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out n) && n > 0; }

        // One after another: a socket takes one message at a time.
        public void Say(string s)
        {
            lock (gate)
            {
                var to = ws;
                if (to == null) return;
                var b = new ArraySegment<byte>(Encoding.UTF8.GetBytes(s));
                last = last.ContinueWith(delegate
                {
                    try { to.SendAsync(b, WebSocketMessageType.Text, true, CancellationToken.None).Wait(2000); }
                    catch (AggregateException) { }
                    catch (ObjectDisposedException) { }
                    catch (InvalidOperationException) { }
                });
            }
        }

        // Asks which tabs there are; the answer is in Tabs by the next look.
        public void Look()
        {
            if ((DateTime.UtcNow - asked).TotalSeconds < 2) return;
            asked = DateTime.UtcNow;
            Say("look");
        }

        public void Dispose()
        {
            lock (gate) if (ws != null) ws.Abort();
            if (web != null) web.Close();
        }
    }
}
