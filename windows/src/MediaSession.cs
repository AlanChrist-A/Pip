#if GSMTC
using System;
using System.Threading;
using Windows.Foundation;
using Windows.Media.Control;

namespace DeskPip
{
    // Reads "now playing" from Windows' own media sessions: the same info as the volume flyout.
    // Browsers report the tab that's playing (YouTube, Spotify Web, etc.) even when it isn't the
    // active tab, so this works where window titles can't. Built only when build.bat finds the
    // Windows media metadata; otherwise Pip falls back to reading window titles.
    static class MediaSession
    {
        static Media.Track cached;
        static DateTime at = DateTime.MinValue;
        static volatile bool busy;

        public static Media.Track Get()
        {
            if (!busy && (DateTime.Now - at).TotalSeconds > 1.5)
            {
                busy = true;
                ThreadPool.QueueUserWorkItem(delegate
                {
                    try { cached = Read(); } catch { cached = null; }
                    at = DateTime.Now;
                    busy = false;
                });
            }
            return cached;
        }

        public static void Invalidate() { at = DateTime.MinValue; }

        static T Wait<T>(IAsyncOperation<T> op)
        {
            DateTime until = DateTime.Now.AddSeconds(2);
            while (op.Status == AsyncStatus.Started && DateTime.Now < until) Thread.Sleep(10);
            return op.Status == AsyncStatus.Completed ? op.GetResults() : default(T);
        }

        static Media.Track Read()
        {
            var mgr = Wait(GlobalSystemMediaTransportControlsSessionManager.RequestAsync());
            if (mgr == null) return null;
            Media.Track best = null;
            foreach (var s in mgr.GetSessions())
            {
                var info = s.GetPlaybackInfo();
                bool playing = info != null && info.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                var p = Wait(s.TryGetMediaPropertiesAsync());
                if (p == null || string.IsNullOrEmpty(p.Title)) continue;
                string title = string.IsNullOrEmpty(p.Artist) ? p.Title : p.Title + " — " + p.Artist;
                var t = new Media.Track { Title = title, Source = Source(s.SourceAppUserModelId), Paused = !playing };
                if (playing) return t;
                if (best == null) best = t;
            }
            return best;
        }

        static string Source(string id)
        {
            string l = (id ?? "").ToLowerInvariant();
            if (l.Contains("spotify")) return "Spotify";
            if (l.Contains("brave")) return "Brave";
            if (l.Contains("chrome")) return "Chrome";
            if (l.Contains("msedge") || l.Contains("edge")) return "Edge";
            if (l.Contains("firefox")) return "Firefox";
            if (l.Contains("opera")) return "Opera";
            if (l.Contains("vlc")) return "VLC";
            if (l.Contains("zune") || l.Contains("media")) return "Media Player";
            return "Browser";
        }
    }
}
#endif
