using System;
using System.Collections.Generic;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace DeskPip
{
    // Live speech-to-text: words arrive while you're still talking, so Pip can act before you finish.
    // Engines: Gemini 3.5 Transcribe Live (free tier) or Deepgram Nova-3 (free credit).
    abstract class LiveStt
    {
        public event Action<string> Interim;       // everything heard so far (final segments + current guess)
        public event Action<string> Done;          // the full final text ("" if nothing usable)
        public event Action<string> Failed;        // connection/quota problem -> caller falls back to Whisper

        protected ClientWebSocket ws;
        readonly CancellationTokenSource cts = new CancellationTokenSource();
        readonly SemaphoreSlim sendLock = new SemaphoreSlim(1, 1);
        readonly List<byte[]> pending = new List<byte[]>();
        readonly object gate = new object();
        protected readonly StringBuilder finals = new StringBuilder();
        protected string current = "";
        volatile bool ready, ended, finished, failed;
        DateTime lastMessage = DateTime.Now;

        public bool Dead { get { return failed || finished; } }
        protected abstract Uri Url { get; }
        public static string TestUrl = null;    // used only by tests
        protected virtual void Headers(ClientWebSocketOptions o) { }
        protected abstract string SetupMessage();
        protected abstract string AudioMessage(byte[] pcm);     // null = send raw binary
        protected abstract string EndMessage();
        protected abstract void Handle(string json);            // must call Segment()/Guess()
        protected virtual bool WaitForSetupAck { get { return false; } }

        public void Start()
        {
            Task.Run(async () =>
            {
                try
                {
                    ws = new ClientWebSocket();
                    Headers(ws.Options);
                    using (var t = new CancellationTokenSource(6000))
                        await ws.ConnectAsync(TestUrl != null ? new Uri(TestUrl) : Url, t.Token);
                    string setup = SetupMessage();
                    if (setup != null) await SendText(setup);
                    if (!WaitForSetupAck) MarkReady();
                    else
                    {
                        var self = this;
                        Task ack = Task.Run(async () => { await Task.Delay(2500); if (!self.ready) self.MarkReady(); });
                        GC.KeepAlive(ack);   // don't wait forever for the ack
                    }
                    var loop = Receive();
                    await loop;
                }
                catch (Exception ex) { Fail(Friendly(ex)); }
            });
        }

        protected void MarkReady()
        {
            List<byte[]> backlog;
            lock (gate) { if (ready) return; ready = true; backlog = new List<byte[]>(pending); pending.Clear(); }
            foreach (var b in backlog) SendAudio(b);
            if (ended) SendEnd();
        }

        public void Push(byte[] pcm)
        {
            if (failed || ended) return;
            lock (gate) { if (!ready) { pending.Add(pcm); return; } }
            SendAudio(pcm);
        }

        // You stopped talking: flush, then wait briefly for the last words.
        public void End()
        {
            if (ended) return;
            ended = true;
            if (ready) SendEnd();
            Task.Run(async () =>
            {
                var start = DateTime.Now;
                while (!finished && !failed)
                {
                    await Task.Delay(60);
                    double since = (DateTime.Now - lastMessage).TotalMilliseconds;
                    double total = (DateTime.Now - start).TotalMilliseconds;
                    if (total > 3500 || (total > 700 && since > 650)) break;
                }
                Finish();
            });
        }

        public void Abort()
        {
            finished = true;
            try { cts.Cancel(); } catch { }
            try { if (ws != null) ws.Abort(); } catch { }
        }

        void SendEnd()
        {
            string m = EndMessage();
            if (m != null) Task.Run(() => SendText(m));
        }

        void SendAudio(byte[] pcm)
        {
            string m = AudioMessage(pcm);
            Task.Run(async () =>
            {
                try
                {
                    await sendLock.WaitAsync();
                    try
                    {
                        if (ws.State != WebSocketState.Open) return;
                        if (m == null) await ws.SendAsync(new ArraySegment<byte>(pcm), WebSocketMessageType.Binary, true, cts.Token);
                        else { byte[] b = Encoding.UTF8.GetBytes(m); await ws.SendAsync(new ArraySegment<byte>(b), WebSocketMessageType.Text, true, cts.Token); }
                    }
                    finally { sendLock.Release(); }
                }
                catch { }
            });
        }

        async Task SendText(string m)
        {
            await sendLock.WaitAsync();
            try
            {
                byte[] b = Encoding.UTF8.GetBytes(m);
                if (ws.State == WebSocketState.Open) await ws.SendAsync(new ArraySegment<byte>(b), WebSocketMessageType.Text, true, cts.Token);
            }
            catch { }
            finally { sendLock.Release(); }
        }

        async Task Receive()
        {
            var buf = new byte[16384];
            var msg = new List<byte>();
            while (ws.State == WebSocketState.Open && !finished)
            {
                WebSocketReceiveResult r;
                try { r = await ws.ReceiveAsync(new ArraySegment<byte>(buf), cts.Token); }
                catch { break; }
                if (r.MessageType == WebSocketMessageType.Close)
                {
                    string reason = ws.CloseStatusDescription ?? "";
                    if (!ended && ws.CloseStatus != WebSocketCloseStatus.NormalClosure) Fail(CloseReason(reason));
                    break;
                }
                for (int i = 0; i < r.Count; i++) msg.Add(buf[i]);
                if (!r.EndOfMessage) continue;
                string json = Encoding.UTF8.GetString(msg.ToArray());
                msg.Clear();
                lastMessage = DateTime.Now;
                try { Handle(json); } catch { }
            }
            if (ended) Finish();
            else if (!finished) Fail("live hearing closed");   // e.g. a warm session the server dropped
        }

        // a finished stretch of speech
        protected void Segment(string text)
        {
            text = (text ?? "").Trim();
            current = "";
            if (text.Length > 0) { if (finals.Length > 0) finals.Append(' '); finals.Append(text); }
            Emit();
        }

        // the current, still-changing guess
        protected void Guess(string text)
        {
            current = (text ?? "").Trim();
            Emit();
        }

        void Emit()
        {
            string all = (finals.ToString() + " " + current).Trim();
            var h = Interim; if (h != null && all.Length > 0) h(all);
        }

        void Finish()
        {
            if (finished) return;
            finished = true;
            string all = finals.ToString().Trim();
            if (all.Length == 0) all = current;        // fall back to the last guess
            var h = Done; if (h != null) h(all);
            try { cts.Cancel(); } catch { }
            try { if (ws != null) ws.Abort(); } catch { }
        }

        protected void Fail(string why)
        {
            if (failed || finished) return;
            failed = true;
            var h = Failed; if (h != null) h(why);
            Abort();
        }

        static string Friendly(Exception ex)
        {
            string m = ex.Message ?? "";
            if (ex is OperationCanceledException) return "live hearing took too long to connect";
            if (m.Contains("401") || m.Contains("403")) return "live hearing key rejected";
            if (m.Contains("429")) return "live hearing free quota used up";
            return "live hearing unavailable (" + m + ")";
        }

        static string CloseReason(string r)
        {
            string l = r.ToLowerInvariant();
            if (l.Contains("quota") || l.Contains("exhaust") || l.Contains("rate")) return "live hearing free quota used up";
            if (l.Contains("key") || l.Contains("auth") || l.Contains("permission")) return "live hearing key rejected";
            return "live hearing closed" + (r.Length > 0 ? " (" + (r.Length > 80 ? r.Substring(0, 80) : r) + ")" : "");
        }

        protected static string B64Json(byte[] pcm) { return Convert.ToBase64String(pcm); }
    }

    // ------------------------------------------------------------------ Gemini 3.5 Transcribe Live
    sealed class GeminiLive : LiveStt
    {
        readonly string key, model, lang;
        readonly List<string> vocab;
        public GeminiLive(string key, string model, string lang, List<string> vocab) { this.key = key; this.model = model; this.lang = lang; this.vocab = vocab; }

        protected override Uri Url { get { return new Uri("wss://generativelanguage.googleapis.com/ws/google.ai.generativelanguage.v1beta.GenerativeService.BidiGenerateContent?key=" + Uri.EscapeDataString(key)); } }
        protected override bool WaitForSetupAck { get { return true; } }

        protected override string SetupMessage()
        {
            var sb = new StringBuilder();
            sb.Append("{\"setup\":{\"model\":").Append(Ai.Q("models/" + model))
              .Append(",\"generationConfig\":{\"responseModalities\":[\"TEXT\"]}")
              .Append(",\"inputAudioTranscription\":{\"languageCodes\":[").Append(Ai.Q(lang)).Append("]");
            if (vocab != null && vocab.Count > 0)
            {
                sb.Append(",\"customVocabulary\":[");
                for (int i = 0; i < vocab.Count && i < 100; i++) { if (i > 0) sb.Append(','); sb.Append(Ai.Q(vocab[i])); }
                sb.Append(']');
            }
            sb.Append("}}}");
            return sb.ToString();
        }

        protected override string AudioMessage(byte[] pcm)
        {
            return "{\"realtimeInput\":{\"audio\":{\"data\":\"" + B64Json(pcm) + "\",\"mimeType\":\"audio/pcm;rate=16000\"}}}";
        }

        protected override string EndMessage() { return "{\"realtimeInput\":{\"audioStreamEnd\":true}}"; }

        protected override void Handle(string json)
        {
            var root = Json.Parse(json) as Dictionary<string, object>;
            if (root == null) return;
            if (root.ContainsKey("setupComplete")) { MarkReady(); return; }
            var err = Json.Get(root, "error") as Dictionary<string, object>;
            if (err != null) { Fail("live hearing error: " + (Json.Get(err, "message") as string ?? "unknown")); return; }
            var sc = Json.Get(root, "serverContent") as Dictionary<string, object>;
            if (sc == null) return;
            var fin = Json.Get(sc, "inputTranscription") as Dictionary<string, object>;
            if (fin != null) { Segment(Json.Get(fin, "text") as string); return; }
            var mid = Json.Get(sc, "interimInputTranscription") as Dictionary<string, object>;
            if (mid != null) Guess(Json.Get(mid, "text") as string);
        }
    }

    // ------------------------------------------------------------------ Deepgram Nova-3
    sealed class DeepgramLive : LiveStt
    {
        readonly string key, model, lang;
        readonly List<string> vocab;
        public DeepgramLive(string key, string model, string lang, List<string> vocab) { this.key = key; this.model = model; this.lang = lang; this.vocab = vocab; }

        protected override Uri Url
        {
            get
            {
                var sb = new StringBuilder("wss://api.deepgram.com/v1/listen?model=" + Uri.EscapeDataString(model) + "&language=" + Uri.EscapeDataString(lang) +
                    "&encoding=linear16&sample_rate=16000&channels=1&interim_results=true&smart_format=true&endpointing=300");
                if (vocab != null && model.StartsWith("nova-3"))
                    for (int i = 0; i < vocab.Count && i < 40; i++) sb.Append("&keyterm=").Append(Uri.EscapeDataString(vocab[i]));
                return new Uri(sb.ToString());
            }
        }

        protected override void Headers(ClientWebSocketOptions o) { o.SetRequestHeader("Authorization", "Token " + key); }
        protected override string SetupMessage() { return null; }
        protected override string AudioMessage(byte[] pcm) { return null; }               // raw binary audio
        protected override string EndMessage() { return "{\"type\":\"CloseStream\"}"; }

        protected override void Handle(string json)
        {
            var root = Json.Parse(json) as Dictionary<string, object>;
            if (root == null || (Json.Get(root, "type") as string) != "Results") return;
            var ch = Json.Get(root, "channel") as Dictionary<string, object>;
            var alts = Json.Get(ch, "alternatives") as List<object>;
            if (alts == null || alts.Count == 0) return;
            string text = Json.Get(alts[0] as Dictionary<string, object>, "transcript") as string ?? "";
            bool isFinal = Json.Get(root, "is_final") is bool && (bool)Json.Get(root, "is_final");
            if (isFinal) Segment(text); else Guess(text);
        }
    }
}
