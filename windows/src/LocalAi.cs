using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace DeskPip
{
    // R6: the local, private model (Ollama on this PC, CPU only). Used for anything personal:
    // email/WhatsApp summaries and screen-aware prompts. It is loaded only for the call and
    // unloaded straight after (keep_alive 0), runs on fewer threads than you have cores, and at
    // below-normal priority, so the laptop stays smooth.
    static class LocalAi
    {
        // Returns null (never throws) when the local model can't be used; why says what went wrong.
        public static string Chat(Settings cfg, string system, string user, int maxTokens, int timeoutMs, out string why)
        {
            why = null;
            string baseUrl = (cfg.LocalBase ?? "").TrimEnd('/');
            string model = cfg.LocalModel ?? "";
            if (baseUrl.Length == 0 || model.Length == 0) { why = "no local model set"; return null; }
            if (!IsLocal(baseUrl)) { why = "the private model must run on this PC (localhost)"; return null; }
            if (model.EndsWith(":cloud") || model.Contains("-cloud")) { why = model + " runs on Ollama's servers, not locally"; return null; }
            if (!EnsureRunning(cfg, out why)) return null;
            if (!HasModel(baseUrl, model)) { why = "model " + model + " isn't downloaded (run: ollama pull " + model + ")"; return null; }

            string body = Body(model, system, user, maxTokens, cfg.LocalThreads, true);
            using (new Background())
            {
                try { return Content(Ai.Post(baseUrl + "/api/chat", null, "application/json", Encoding.UTF8.GetBytes(body), timeoutMs)); }
                catch (AiException ex)
                {
                    // older Ollama builds reject "think" for models without a thinking mode
                    if (ex.Message.ToLowerInvariant().Contains("think"))
                    {
                        try { return Content(Ai.Post(baseUrl + "/api/chat", null, "application/json", Encoding.UTF8.GetBytes(Body(model, system, user, maxTokens, cfg.LocalThreads, false)), timeoutMs)); }
                        catch (Exception ex2) { why = ex2.Message; return null; }
                    }
                    why = ex.Message;
                    return null;
                }
                catch (Exception ex) { why = ex.Message; return null; }
            }
        }

        // v5.1: local embeddings for smart vault search. keepWarm: keep the small model loaded briefly while
        // indexing many batches; Unload() frees it when done. Returns null when unavailable.
        public static List<float[]> Embed(Settings cfg, List<string> inputs, bool keepWarm, out string why)
        {
            why = null;
            string baseUrl = (cfg.LocalBase ?? "").TrimEnd('/');
            if (!IsLocal(baseUrl)) { why = "the embedding model must run on this PC"; return null; }
            if (!EnsureRunning(cfg, out why)) return null;
            var sb = new StringBuilder();
            sb.Append("{\"model\":").Append(Ai.Q(cfg.EmbedModel)).Append(",\"keep_alive\":").Append(keepWarm ? "\"60s\"" : "0").Append(",\"input\":[");
            for (int i = 0; i < inputs.Count; i++) { if (i > 0) sb.Append(','); sb.Append(Ai.Q(inputs[i])); }
            sb.Append("],\"options\":{\"num_thread\":").Append(Math.Max(1, cfg.LocalThreads)).Append("}}");
            using (new Background())
            {
                try
                {
                    var root = Json.Parse(Ai.Post(baseUrl + "/api/embed", null, "application/json", Encoding.UTF8.GetBytes(sb.ToString()), 120000)) as Dictionary<string, object>;
                    var embs = Json.Get(root, "embeddings") as List<object>;
                    if (embs == null || embs.Count != inputs.Count) { why = "no embeddings returned"; return null; }
                    var result = new List<float[]>();
                    foreach (object e in embs)
                    {
                        var l = e as List<object>;
                        var v = new float[l == null ? 0 : l.Count];
                        for (int i = 0; i < v.Length; i++) v[i] = (float)(double)l[i];
                        result.Add(v);
                    }
                    return result;
                }
                catch (Exception ex) { why = ex.Message; return null; }
            }
        }

        public static void Unload(Settings cfg, string model)
        {
            try { Ai.Post(cfg.LocalBase.TrimEnd('/') + "/api/embed", null, "application/json", Encoding.UTF8.GetBytes("{\"model\":" + Ai.Q(model) + ",\"input\":[],\"keep_alive\":0}"), 5000); } catch { }
        }

        static string Body(string model, string system, string user, int maxTokens, int threads, bool noThink)
        {
            var sb = new StringBuilder();
            sb.Append("{\"model\":").Append(Ai.Q(model)).Append(",\"stream\":false,\"keep_alive\":0");
            if (noThink) sb.Append(",\"think\":false");
            sb.Append(",\"messages\":[");
            if (!string.IsNullOrEmpty(system)) sb.Append("{\"role\":\"system\",\"content\":").Append(Ai.Q(system)).Append("},");
            sb.Append("{\"role\":\"user\",\"content\":").Append(Ai.Q(user)).Append("}]");
            sb.Append(",\"options\":{\"temperature\":0.2,\"num_ctx\":4096,\"num_predict\":").Append(Math.Max(64, maxTokens))
              .Append(",\"num_thread\":").Append(Math.Max(1, threads)).Append("}}");
            return sb.ToString();
        }

        static string Content(string resp)
        {
            var root = Json.Parse(resp) as Dictionary<string, object>;
            var msg = Json.Get(root, "message") as Dictionary<string, object>;
            string c = Json.Get(msg, "content") as string ?? "";
            return Regex.Replace(c, @"<think>[\s\S]*?</think>", "").Trim();
        }

        public static bool IsLocal(string baseUrl)
        {
            string b = (baseUrl ?? "").ToLowerInvariant();
            return b.Contains("://localhost") || b.Contains("://127.0.0.1") || b.Contains("://[::1]");
        }

        public static bool Running(string baseUrl)
        {
            try { Net.Get(baseUrl.TrimEnd('/') + "/api/version", 3000); return true; }
            catch { return false; }
        }

        // Starts Ollama quietly (no window) when it isn't running and you allowed that in Settings.
        public static bool EnsureRunning(Settings cfg, out string why)
        {
            why = null;
            string b = cfg.LocalBase.TrimEnd('/');
            if (Running(b)) return true;
            if (!cfg.LocalAutoStart) { why = "Ollama isn't running"; return false; }
            string exe = OllamaExe();
            if (exe == null) { why = "Ollama isn't installed"; return false; }
            try { Process.Start(new ProcessStartInfo(exe, "serve") { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden }); }
            catch (Exception ex) { why = "couldn't start Ollama (" + ex.Message + ")"; return false; }
            for (int i = 0; i < 30; i++) { Thread.Sleep(500); if (Running(b)) return true; }
            why = "Ollama didn't start in time";
            return false;
        }

        public static string OllamaExe()
        {
            string[] tries = {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\Ollama\ollama.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Ollama\ollama.exe") };
            foreach (string t in tries) if (File.Exists(t)) return t;
            return null;
        }

        // Installed model names (for the model picker in Settings). Empty when Ollama isn't reachable.
        public static List<string> Models(string baseUrl)
        {
            var list = new List<string>();
            try
            {
                var root = Json.Parse(Net.Get(baseUrl.TrimEnd('/') + "/api/tags", 3000)) as Dictionary<string, object>;
                var models = Json.Get(root, "models") as List<object>;
                if (models != null)
                    foreach (object o in models)
                    {
                        string n = Json.Get(o as Dictionary<string, object>, "name") as string;
                        if (!string.IsNullOrEmpty(n)) list.Add(n);
                    }
            }
            catch { }
            return list;
        }

        static bool HasModel(string baseUrl, string model)
        {
            var all = Models(baseUrl);
            if (all.Count == 0) return true;            // can't tell: let the chat call report it
            foreach (string m in all)
                if (m == model || m == model + ":latest" || (model.IndexOf(':') < 0 && m.StartsWith(model + ":"))) return true;
            return false;
        }

        // While a local generation runs, Ollama's processes drop to below-normal priority.
        sealed class Background : IDisposable
        {
            readonly Timer t;
            public Background() { t = new Timer(delegate { Lower(); }, null, 300, 2000); }
            static void Lower()
            {
                try
                {
                    foreach (var p in Process.GetProcesses())
                    {
                        try
                        {
                            string n = p.ProcessName.ToLowerInvariant();
                            if ((n.StartsWith("ollama") || n.StartsWith("llama")) && p.PriorityClass != ProcessPriorityClass.BelowNormal && p.PriorityClass != ProcessPriorityClass.Idle)
                                p.PriorityClass = ProcessPriorityClass.BelowNormal;
                        }
                        catch { }
                        finally { p.Dispose(); }
                    }
                }
                catch { }
            }
            public void Dispose() { t.Dispose(); }
        }
    }

    // Plain HTTP GET for public feeds and local APIs.
    static class Net
    {
        public static string Get(string url, int timeoutMs)
        {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "GET";
            req.Timeout = timeoutMs;
            req.ReadWriteTimeout = timeoutMs;
            req.UserAgent = "DeskPip/5 (personal desk buddy)";
            req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            if (LocalAi.IsLocal(url)) req.Proxy = null;      // no proxy auto-detect delay for Ollama on this PC
            using (var resp = (HttpWebResponse)req.GetResponse())
            using (var rd = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                return rd.ReadToEnd();
        }
    }
}
