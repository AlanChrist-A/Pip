using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace DeskPip
{
    sealed class AiException : Exception
    {
        public readonly bool Quota;
        public AiException(string msg, bool quota) : base(msg) { Quota = quota; }
    }

    sealed class Provider
    {
        public string Name, Base, FastModel, SmartModel, KeyHint;
        public bool NeedsKey;
        public override string ToString() { return Name; }

        public static readonly Provider[] All =
        {
            new Provider { Name = "Groq (free, fastest)", Base = "https://api.groq.com/openai/v1", FastModel = "openai/gpt-oss-20b", SmartModel = "openai/gpt-oss-120b", NeedsKey = true, KeyHint = "console.groq.com → API Keys" },
            new Provider { Name = "Cerebras (fastest output, trial)", Base = "https://api.cerebras.ai/v1", FastModel = "gpt-oss-120b", SmartModel = "gpt-oss-120b", NeedsKey = true, KeyHint = "cloud.cerebras.ai \u2192 API Keys (trial needs a card, 5 requests/min)" },
            new Provider { Name = "Ollama app on this PC", Base = "http://localhost:11434/v1", FastModel = "gpt-oss:20b-cloud", SmartModel = "nemotron-3-super:cloud", NeedsKey = false, KeyHint = "no key: uses the Ollama app you're signed into" },
            new Provider { Name = "Ollama Cloud (direct)", Base = "https://ollama.com/v1", FastModel = "gpt-oss:20b", SmartModel = "nemotron-3-super", NeedsKey = true, KeyHint = "ollama.com → Settings → Keys" },
            new Provider { Name = "Gemini (free tier)", Base = "https://generativelanguage.googleapis.com/v1beta/openai", FastModel = "", SmartModel = "", NeedsKey = true, KeyHint = "aistudio.google.com → Get API key; type the model id" },
            new Provider { Name = "Custom (OpenAI-compatible)", Base = "", FastModel = "", SmartModel = "", NeedsKey = false, KeyHint = "any /v1 chat-completions endpoint" },
        };

        public static Provider Match(string baseUrl)
        {
            foreach (var p in All) if (p.Base.Length > 0 && string.Equals(p.Base.TrimEnd('/'), (baseUrl ?? "").TrimEnd('/'), StringComparison.OrdinalIgnoreCase)) return p;
            return All[All.Length - 1];
        }
    }

    // Tiny OpenAI-compatible client: works with Groq, Ollama (local app or cloud), Gemini's OpenAI endpoint, etc.
    static class Ai
    {
        public static string Chat(string baseUrl, string key, string model, string system, string user, int maxTokens, bool json, int timeoutMs)
        {
            return Chat(baseUrl, key, model, system, null, user, maxTokens, json, timeoutMs);
        }

        // history: earlier (question, answer) pairs, oldest first, for follow-up questions
        public static string Chat(string baseUrl, string key, string model, string system, List<KeyValuePair<string, string>> history, string user, int maxTokens, bool json, int timeoutMs)
        {
            if (string.IsNullOrEmpty(baseUrl) || string.IsNullOrEmpty(model)) throw new AiException("This AI lane isn't set up yet (right-click Pip → Settings → AI setup).", false);
            var sb = new StringBuilder();
            sb.Append("{\"model\":").Append(Q(model));
            sb.Append(",\"messages\":[");
            if (!string.IsNullOrEmpty(system)) sb.Append("{\"role\":\"system\",\"content\":").Append(Q(system)).Append("},");
            if (history != null)
                foreach (var h in history)
                    sb.Append("{\"role\":\"user\",\"content\":").Append(Q(h.Key)).Append("},{\"role\":\"assistant\",\"content\":").Append(Q(h.Value)).Append("},");
            sb.Append("{\"role\":\"user\",\"content\":").Append(Q(user)).Append("}]");
            sb.Append(",\"temperature\":0");
            bool reasoning = model.Contains("gpt-oss");
            // gpt-oss "thinks" first; keep that short so tiny answers like {"choice": 2} aren't cut off
            if (reasoning && (baseUrl.Contains("groq.com") || baseUrl.Contains("cerebras.ai"))) sb.Append(",\"reasoning_effort\":\"low\"");
            if (reasoning && maxTokens > 0 && maxTokens < 400) maxTokens = 400;
            if (maxTokens > 0) sb.Append(",\"max_tokens\":").Append(maxTokens);
            if (json) sb.Append(",\"response_format\":{\"type\":\"json_object\"}");
            sb.Append(",\"stream\":false}");

            string resp = Post(baseUrl.TrimEnd('/') + "/chat/completions", key, "application/json", Encoding.UTF8.GetBytes(sb.ToString()), timeoutMs);
            var root = Json.Parse(resp) as Dictionary<string, object>;
            var choices = Json.Get(root, "choices") as List<object>;
            if (choices == null || choices.Count == 0) throw new AiException("The AI sent back an empty answer.", false);
            var msg = Json.Get(choices[0] as Dictionary<string, object>, "message") as Dictionary<string, object>;
            string content = Json.Get(msg, "content") as string ?? "";
            content = Regex.Replace(content, @"<think>[\s\S]*?</think>", "").Trim();   // reasoning models
            return content;
        }

        // Groq's free Whisper: much more accurate than Windows' own dictation for free-form sentences.
        public static string Transcribe(byte[] wav, string groqKey, string model, string hint, int timeoutMs)
        {
            string boundary = "----pip" + Guid.NewGuid().ToString("N");
            var ms = new MemoryStream();
            Action<string> w = s => { byte[] b = Encoding.UTF8.GetBytes(s); ms.Write(b, 0, b.Length); };
            w("--" + boundary + "\r\nContent-Disposition: form-data; name=\"model\"\r\n\r\n" + (string.IsNullOrEmpty(model) ? "whisper-large-v3" : model) + "\r\n");
            w("--" + boundary + "\r\nContent-Disposition: form-data; name=\"language\"\r\n\r\nen\r\n");
            w("--" + boundary + "\r\nContent-Disposition: form-data; name=\"response_format\"\r\n\r\njson\r\n");
            w("--" + boundary + "\r\nContent-Disposition: form-data; name=\"temperature\"\r\n\r\n0\r\n");
            // a short vocabulary hint helps Whisper spell app names and your own words right
            if (!string.IsNullOrEmpty(hint)) w("--" + boundary + "\r\nContent-Disposition: form-data; name=\"prompt\"\r\n\r\n" + hint + "\r\n");
            w("--" + boundary + "\r\nContent-Disposition: form-data; name=\"file\"; filename=\"speech.wav\"\r\nContent-Type: audio/wav\r\n\r\n");
            ms.Write(wav, 0, wav.Length);
            w("\r\n--" + boundary + "--\r\n");
            string resp = Post("https://api.groq.com/openai/v1/audio/transcriptions", groqKey, "multipart/form-data; boundary=" + boundary, ms.ToArray(), timeoutMs);
            var root = Json.Parse(resp) as Dictionary<string, object>;
            return (Json.Get(root, "text") as string ?? "").Trim();
        }

        internal static string Post(string url, string key, string contentType, byte[] body, int timeoutMs)
        {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "POST";
            req.ContentType = contentType;
            req.Accept = "application/json";
            req.UserAgent = "DeskPip/4";
            req.Timeout = timeoutMs;
            req.ReadWriteTimeout = timeoutMs;
            if (LocalAi.IsLocal(url)) req.Proxy = null;      // local Ollama: skip proxy auto-detection
            if (!string.IsNullOrEmpty(key)) req.Headers["Authorization"] = "Bearer " + key;
            try
            {
                req.ContentLength = body.Length;
                using (Stream s = req.GetRequestStream()) s.Write(body, 0, body.Length);
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var rd = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                    return rd.ReadToEnd();
            }
            catch (WebException ex)
            {
                var hr = ex.Response as HttpWebResponse;
                if (hr == null)
                {
                    if (url.Contains("localhost")) throw new AiException("Can't reach the Ollama app. Is Ollama running?", false);
                    if (ex.Status == WebExceptionStatus.Timeout) throw new AiException("The AI took too long to answer.", false);
                    throw new AiException("No internet connection to the AI.", false);
                }
                int code = (int)hr.StatusCode;
                string detail = "";
                try
                {
                    using (var rd = new StreamReader(hr.GetResponseStream(), Encoding.UTF8))
                    {
                        string raw = rd.ReadToEnd();
                        var err = Json.Parse(raw) as Dictionary<string, object>;
                        var e2 = Json.Get(err, "error");
                        detail = e2 is string ? (string)e2 : Json.Get(e2 as Dictionary<string, object>, "message") as string ?? "";
                    }
                }
                catch { }
                if (code == 401 || code == 403) throw new AiException("The AI key was rejected. Check it in AI setup.", false);
                if (code == 429) throw new AiException("Free quota used up for now.", true);
                if (code == 404) throw new AiException("Model not found: check the model name in AI setup." + (detail.Length > 0 ? " (" + detail + ")" : ""), false);
                throw new AiException("AI error " + code + (detail.Length > 0 ? ": " + detail : ""), code >= 500);
            }
        }

        public static string Q(string s)
        {
            var sb = new StringBuilder("\"");
            foreach (char c in s ?? "")
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            return sb.Append('"').ToString();
        }
    }
}
