using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

namespace DeskPip
{
    // Plain key=value file in %APPDATA%\DeskPip\settings.ini.
    // The Notion token is encrypted with Windows DPAPI so only your Windows account can read it.
    sealed class Settings
    {
        public bool AutoStart = true, Wander = true, HoverMessages = true, BatteryAlerts = true;
        public bool HideInFullscreen = true, HideCompleted = false, Reminders = true;
        public int FocusMinutes = 25;
        public string NotionToken = "", NotionPage = "";
        public float LastX = -1;
        public bool FirstRun;

        // ---- assistant (v4)
        public bool Voice = true, WakeWord = false, SpeakReplies = true, UseWhisper = true;
        public string VoiceHotkey = "Ctrl+M", TypeHotkey = "Ctrl+Alt+K";
        public string FastBase = "https://api.groq.com/openai/v1", FastKey = "", FastModel = "openai/gpt-oss-20b";
        public string SmartBase = "http://localhost:11434/v1", SmartKey = "", SmartModel = "nemotron-3-super:cloud";
        public string GroqKey = "";              // used for Whisper transcription (and the fast lane when it's Groq)
        public string AgentDefault = "ask";      // ask | hermes | claude
        public string HermesCmd = "hermes chat -q \"{task}\"";
        public string ClaudeCmd = "claude \"{task}\"";
        public string AgentDir = "";
        public string VoiceStyle = "normal", WindowsVoice = "", GeminiKey = "", GeminiVoice = "Puck", GeminiTtsModel = "gemini-3.8-flash-tts";
        public string VoiceAccuracy = "accurate";   // accurate = Whisper large-v3, balanced = Whisper turbo, fast = Windows only
        public bool InstantOpen = true, DictateCleanup = true;
        public string DictateHotkey = "Ctrl+Alt+D";
        public int Rev = 3;
        public string LiveEngine = "gemini";            // gemini | deepgram | off
        public string LiveModel = "gemini-3.5-transcribe-live", LiveLanguage = "en-IN";
        public string DeepgramKey = "", DeepgramModel = "nova-3", DeepgramLanguage = "en";

        // ---- v5
        public bool LiveWarm = true;                                   // R1: keep a live session connected ~1 min after use
        public string LocalBase = "http://localhost:11434";            // R6: local private model (Ollama native API)
        public string LocalModel = "qwen3.5:2b-q4_K_M";
        public bool LocalAutoStart = true;                             // start Ollama quietly if it isn't running
        public int LocalThreads = 3;                                   // leave a core free so the laptop stays smooth
        public bool Briefing = true, BriefOnResume = true, BriefOnUnlock = true, BriefOnStart = true;   // R2
        public bool BriefWhatsApp = true, BriefPhone = true, BriefGmail = true, BriefSpeak = false;
        public string GmailUser = "", GmailPassword = "";              // app password, DPAPI-encrypted
        public bool News = true;                                       // R5: once a day with the briefing + on demand
        public string NewsSources = "hn,techmeme,verge,bleeping,ars,reddit";
        public bool Calls = true, WhatsAppCalls = true;                // R4 (WhatsApp part is experimental)
        public string LastBrief = "", LastNewsDay = "";

        // ---- v5.1 personal (Obsidian brain, workspaces, focus guard)
        public string VaultPath = "";                                  // Obsidian vault; Pip writes only inside <vault>\Pip
        public bool Obsidian = true, DailyLog = true, VaultSearch = true, RoutineHints = true;
        public string EmbedModel = "nomic-embed-text";
        public bool Guard = true;
        public string FocusMusic = "lofi,lo-fi,chillhop,chill beats,study,focus,concentration,deep work,white noise,brown noise,pink noise,rain,thunder,nature sounds,ambient,binaural,alpha waves,theta,40hz,instrumental,classical,piano,orchestral,soundtrack,ost,mozart,bach,beethoven,chopin,einaudi,lofi girl";
        public string Distractions = "youtube,instagram,netflix,reels,facebook,twitter,x.com,prime video,hotstar";
        public string FocusMusicAllow = "";                           // artists/tracks you said were fine ("this is focus music")
        public string EveningNewsTime = "19:00";                      // v5.2: evening news briefing trigger (HH:mm)
        public bool PreferCloudQa = true;                             // v5.2: Q&A preference (Cloud vs Local)
        public string GroqChatModel = "llama-3.3-70b-versatile";
        public string GeminiChatModel = "gemini-2.0-flash";
        public string OpenRouterKey = "";
        public string OpenRouterModel = "meta-llama/llama-3.3-70b-instruct:free";
        public string NvidiaNimKey = "";
        public string NvidiaNimModel = "meta/llama-3.3-70b-instruct";

        // ---- v5.3 voice provider
        // "wisprf" = Wispr Flow (primary, 1 month trial)
        // "groq"   = Groq Whisper (fallback / after Wispr Flow month ends)
        // "gemini" / "deepgram" / "off" = same as LiveEngine options
        public string VoiceProvider = "wisprf";
        // The hotkey Wispr Flow itself uses globally (its own setting, usually Ctrl+Shift+Space or similar).
        // Pip simulates this keystroke to wake Wispr Flow after it has focused the input box.
        public string WisprFlowHotkey = "CapsLock";   // Wispr default: hold Caps Lock = talk, double-tap = hands-free

        // ---- v5.4 calm mode: when true Pip stays exactly where it is (no wandering or self-positioning)
        public bool CalmMode = false;
        public bool PhoneClaude = true;  // the phone may use Claude Code on this laptop
        public bool PhoneAway = true;    // reach the phone through the relay when it is not on this Wi-Fi

        public static readonly string Dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DeskPip");
        static readonly string FilePath = Path.Combine(Dir, "settings.ini");
        static readonly byte[] Entropy = Encoding.UTF8.GetBytes("DeskPip.notion");
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string RunName = "DeskPip";

        public static Settings Load()
        {
            var s = new Settings();
            if (!File.Exists(FilePath)) { s.FirstRun = true; return s; }
            var d = new Dictionary<string, string>();
            try
            {
                foreach (string line in File.ReadAllLines(FilePath))
                {
                    int eq = line.IndexOf('=');
                    if (eq > 0) d[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
                }
            }
            catch { return s; }
            s.AutoStart = B(d, "autostart", true);
            s.Wander = B(d, "wander", true);
            s.HoverMessages = B(d, "hover_messages", true);
            s.BatteryAlerts = B(d, "battery_alerts", true);
            s.HideInFullscreen = B(d, "hide_fullscreen", true);
            s.HideCompleted = B(d, "hide_completed", false);
            s.Reminders = B(d, "reminders", true);
            string fm; int fmi;
            if (d.TryGetValue("focus_minutes", out fm) && int.TryParse(fm, out fmi)) s.FocusMinutes = Math.Max(5, Math.Min(120, fmi));
            string v;
            if (d.TryGetValue("notion_page", out v)) s.NotionPage = v;
            if (d.TryGetValue("notion_token", out v)) s.NotionToken = Unprotect(v);
            if (d.TryGetValue("last_x", out v)) float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out s.LastX);
            s.Voice = B(d, "voice", true);
            s.WakeWord = B(d, "wake_word", false);
            s.SpeakReplies = false;                                 // Pip no longer talks
            s.UseWhisper = B(d, "use_whisper", true);
            S(d, "voice_hotkey", ref s.VoiceHotkey);
            S(d, "type_hotkey", ref s.TypeHotkey);
            S(d, "fast_base", ref s.FastBase);
            S(d, "fast_model", ref s.FastModel);
            S(d, "smart_base", ref s.SmartBase);
            S(d, "smart_model", ref s.SmartModel);
            S(d, "agent_default", ref s.AgentDefault);
            S(d, "hermes_cmd", ref s.HermesCmd);
            S(d, "claude_cmd", ref s.ClaudeCmd);
            S(d, "agent_dir", ref s.AgentDir);
            S(d, "voice_style", ref s.VoiceStyle);
            S(d, "windows_voice", ref s.WindowsVoice);
            S(d, "gemini_voice", ref s.GeminiVoice);
            S(d, "gemini_tts_model", ref s.GeminiTtsModel);
            S(d, "voice_accuracy", ref s.VoiceAccuracy);
            S(d, "dictate_hotkey", ref s.DictateHotkey);
            S(d, "live_engine", ref s.LiveEngine);
            S(d, "live_model", ref s.LiveModel);
            S(d, "live_language", ref s.LiveLanguage);
            S(d, "deepgram_model", ref s.DeepgramModel);
            S(d, "deepgram_language", ref s.DeepgramLanguage);
            if (d.TryGetValue("deepgram_key", out v)) s.DeepgramKey = Unprotect(v);
            s.InstantOpen = B(d, "instant_open", true);
            s.DictateCleanup = B(d, "dictate_cleanup", true);
            int rev = 1; string rv;
            if (d.TryGetValue("rev", out rv)) int.TryParse(rv, out rev);
            if (rev < 2)
            {
                // v4.1: standard voice by default, and Whisper-first hearing
                if (s.VoiceStyle == "pip" || s.VoiceStyle == "robot") s.VoiceStyle = "normal";
                s.VoiceAccuracy = "accurate";
            }
            if (d.TryGetValue("gemini_key", out v)) s.GeminiKey = Unprotect(v);
            if (d.TryGetValue("fast_key", out v)) s.FastKey = Unprotect(v);
            if (d.TryGetValue("smart_key", out v)) s.SmartKey = Unprotect(v);
            if (d.TryGetValue("groq_key", out v)) s.GroqKey = Unprotect(v);
            s.LiveWarm = B(d, "live_warm", true);
            S(d, "local_base", ref s.LocalBase);
            S(d, "local_model", ref s.LocalModel);
            s.LocalAutoStart = B(d, "local_autostart", true);
            if (d.TryGetValue("local_threads", out v)) { int th; if (int.TryParse(v, out th)) s.LocalThreads = Math.Max(1, Math.Min(16, th)); }
            s.Briefing = B(d, "briefing", true);
            s.BriefOnResume = B(d, "brief_on_resume", true);
            s.BriefOnUnlock = B(d, "brief_on_unlock", true);
            s.BriefOnStart = B(d, "brief_on_start", true);
            s.BriefWhatsApp = B(d, "brief_whatsapp", true);
            s.BriefPhone = B(d, "brief_phone", true);
            s.BriefGmail = B(d, "brief_gmail", true);
            s.BriefSpeak = false;                                   // Pip no longer talks
            S(d, "gmail_user", ref s.GmailUser);
            if (d.TryGetValue("gmail_password", out v)) s.GmailPassword = Unprotect(v);
            s.News = B(d, "news", true);
            S(d, "news_sources", ref s.NewsSources);
            s.Calls = B(d, "calls", true);
            s.WhatsAppCalls = B(d, "whatsapp_calls", true);
            S(d, "last_brief", ref s.LastBrief);
            S(d, "last_news_day", ref s.LastNewsDay);
            S(d, "vault_path", ref s.VaultPath);
            s.Obsidian = B(d, "obsidian", true);
            s.DailyLog = B(d, "daily_log", true);
            s.VaultSearch = B(d, "vault_search", true);
            s.RoutineHints = B(d, "routine_hints", true);
            S(d, "embed_model", ref s.EmbedModel);
            s.Guard = B(d, "guard", true);
            S(d, "focus_music", ref s.FocusMusic);
            S(d, "distractions", ref s.Distractions);
            S(d, "focus_music_allow", ref s.FocusMusicAllow);
            S(d, "evening_news_time", ref s.EveningNewsTime);
            s.PreferCloudQa = B(d, "prefer_cloud_qa", true);
            S(d, "groq_chat_model", ref s.GroqChatModel);
            S(d, "gemini_chat_model", ref s.GeminiChatModel);
            if (d.TryGetValue("openrouter_key", out v)) s.OpenRouterKey = Unprotect(v);
            S(d, "openrouter_model", ref s.OpenRouterModel);
            if (d.TryGetValue("nvidianim_key", out v)) s.NvidiaNimKey = Unprotect(v);
            S(d, "nvidianim_model", ref s.NvidiaNimModel);
            S(d, "voice_provider", ref s.VoiceProvider);
            S(d, "wisprf_hotkey", ref s.WisprFlowHotkey);
            s.CalmMode = B(d, "calm_mode", false);
            s.PhoneAway = B(d, "phone_away", true);
            s.PhoneClaude = B(d, "phone_claude", true);
            if (s.VoiceHotkey == "Ctrl+Alt+Space") s.VoiceHotkey = "Ctrl+M";            // v5.3: old default -> new default
            s.WisprFlowHotkey = "CapsLock";                                              // Pip drives Wispr through Caps Lock only
            return s;
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Dir);
                var sb = new StringBuilder();
                sb.AppendLine("# DeskPip settings (edit via right-click on Pip > Settings)");
                sb.AppendLine("autostart=" + AutoStart);
                sb.AppendLine("wander=" + Wander);
                sb.AppendLine("hover_messages=" + HoverMessages);
                sb.AppendLine("battery_alerts=" + BatteryAlerts);
                sb.AppendLine("hide_fullscreen=" + HideInFullscreen);
                sb.AppendLine("hide_completed=" + HideCompleted);
                sb.AppendLine("reminders=" + Reminders);
                sb.AppendLine("focus_minutes=" + FocusMinutes);
                sb.AppendLine("notion_page=" + NotionPage);
                sb.AppendLine("notion_token=" + Protect(NotionToken));
                sb.AppendLine("last_x=" + LastX.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("voice=" + Voice);
                sb.AppendLine("wake_word=" + WakeWord);
                sb.AppendLine("speak_replies=" + SpeakReplies);
                sb.AppendLine("use_whisper=" + UseWhisper);
                sb.AppendLine("voice_hotkey=" + VoiceHotkey);
                sb.AppendLine("type_hotkey=" + TypeHotkey);
                sb.AppendLine("fast_base=" + FastBase);
                sb.AppendLine("fast_model=" + FastModel);
                sb.AppendLine("fast_key=" + Protect(FastKey));
                sb.AppendLine("smart_base=" + SmartBase);
                sb.AppendLine("smart_model=" + SmartModel);
                sb.AppendLine("smart_key=" + Protect(SmartKey));
                sb.AppendLine("groq_key=" + Protect(GroqKey));
                sb.AppendLine("agent_default=" + AgentDefault);
                sb.AppendLine("hermes_cmd=" + HermesCmd);
                sb.AppendLine("claude_cmd=" + ClaudeCmd);
                sb.AppendLine("agent_dir=" + AgentDir);
                sb.AppendLine("voice_style=" + VoiceStyle);
                sb.AppendLine("windows_voice=" + WindowsVoice);
                sb.AppendLine("gemini_voice=" + GeminiVoice);
                sb.AppendLine("gemini_tts_model=" + GeminiTtsModel);
                sb.AppendLine("gemini_key=" + Protect(GeminiKey));
                sb.AppendLine("voice_accuracy=" + VoiceAccuracy);
                sb.AppendLine("dictate_hotkey=" + DictateHotkey);
                sb.AppendLine("instant_open=" + InstantOpen);
                sb.AppendLine("dictate_cleanup=" + DictateCleanup);
                sb.AppendLine("rev=4");
                sb.AppendLine("live_warm=" + LiveWarm);
                sb.AppendLine("local_base=" + LocalBase);
                sb.AppendLine("local_model=" + LocalModel);
                sb.AppendLine("local_autostart=" + LocalAutoStart);
                sb.AppendLine("local_threads=" + LocalThreads);
                sb.AppendLine("briefing=" + Briefing);
                sb.AppendLine("brief_on_resume=" + BriefOnResume);
                sb.AppendLine("brief_on_unlock=" + BriefOnUnlock);
                sb.AppendLine("brief_on_start=" + BriefOnStart);
                sb.AppendLine("brief_whatsapp=" + BriefWhatsApp);
                sb.AppendLine("brief_phone=" + BriefPhone);
                sb.AppendLine("brief_gmail=" + BriefGmail);
                sb.AppendLine("brief_speak=" + BriefSpeak);
                sb.AppendLine("gmail_user=" + GmailUser);
                sb.AppendLine("gmail_password=" + Protect(GmailPassword));
                sb.AppendLine("news=" + News);
                sb.AppendLine("news_sources=" + NewsSources);
                sb.AppendLine("calls=" + Calls);
                sb.AppendLine("whatsapp_calls=" + WhatsAppCalls);
                sb.AppendLine("last_brief=" + LastBrief);
                sb.AppendLine("last_news_day=" + LastNewsDay);
                sb.AppendLine("vault_path=" + VaultPath);
                sb.AppendLine("obsidian=" + Obsidian);
                sb.AppendLine("daily_log=" + DailyLog);
                sb.AppendLine("vault_search=" + VaultSearch);
                sb.AppendLine("routine_hints=" + RoutineHints);
                sb.AppendLine("embed_model=" + EmbedModel);
                sb.AppendLine("guard=" + Guard);
                sb.AppendLine("focus_music=" + FocusMusic);
                sb.AppendLine("distractions=" + Distractions);
                sb.AppendLine("focus_music_allow=" + FocusMusicAllow);
                sb.AppendLine("evening_news_time=" + EveningNewsTime);
                sb.AppendLine("prefer_cloud_qa=" + PreferCloudQa);
                sb.AppendLine("groq_chat_model=" + GroqChatModel);
                sb.AppendLine("gemini_chat_model=" + GeminiChatModel);
                sb.AppendLine("openrouter_key=" + Protect(OpenRouterKey));
                sb.AppendLine("openrouter_model=" + OpenRouterModel);
                sb.AppendLine("nvidianim_key=" + Protect(NvidiaNimKey));
                sb.AppendLine("nvidianim_model=" + NvidiaNimModel);
                sb.AppendLine("voice_provider=" + VoiceProvider);
                sb.AppendLine("wisprf_hotkey=" + WisprFlowHotkey);
                sb.AppendLine("calm_mode=" + CalmMode);
                sb.AppendLine("phone_away=" + PhoneAway);
                sb.AppendLine("phone_claude=" + PhoneClaude);
                sb.AppendLine("live_engine=" + LiveEngine);
                sb.AppendLine("live_model=" + LiveModel);
                sb.AppendLine("live_language=" + LiveLanguage);
                sb.AppendLine("deepgram_model=" + DeepgramModel);
                sb.AppendLine("deepgram_language=" + DeepgramLanguage);
                sb.AppendLine("deepgram_key=" + Protect(DeepgramKey));
                File.WriteAllText(FilePath, sb.ToString());
            }
            catch { }
        }

        static bool B(Dictionary<string, string> d, string k, bool def)
        {
            string v;
            bool r;
            return d.TryGetValue(k, out v) && bool.TryParse(v, out r) ? r : def;
        }

        static void S(Dictionary<string, string> d, string k, ref string target)
        {
            string v;
            if (d.TryGetValue(k, out v)) target = v;
        }

        static string Protect(string plain)
        {
            if (string.IsNullOrEmpty(plain)) return "";
            try
            {
                byte[] enc = ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), Entropy, DataProtectionScope.CurrentUser);
                return Convert.ToBase64String(enc);
            }
            catch { return ""; }
        }

        static string Unprotect(string stored)
        {
            if (string.IsNullOrEmpty(stored)) return "";
            try
            {
                byte[] dec = ProtectedData.Unprotect(Convert.FromBase64String(stored), Entropy, DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(dec);
            }
            catch { return ""; }
        }

        // Start-with-Windows lives in the per-user Run key (no admin needed).
        public void ApplyAutoStart()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey, true))
                {
                    if (k == null) return;
                    if (AutoStart) k.SetValue(RunName, "\"" + Application.ExecutablePath + "\"");
                    else if (k.GetValue(RunName) != null) k.DeleteValue(RunName, false);
                }
            }
            catch { }
        }
    }
}
