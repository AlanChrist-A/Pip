using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace DeskPip
{
    // v5.1: "smart search" over your Obsidian vault, fully local. Notes are cut into chunks and turned into
    // vectors by a small local embedding model (nomic-embed-text via Ollama). The index lives on disk
    // (%APPDATA%\DeskPip\vault-index.bin) and is only loaded while answering, so Pip stays light.
    // Only changed notes are re-embedded. Without the embedding model it falls back to keyword search.
    static class VaultSearch
    {
        sealed class Chunk { public string File = "", Heading = "", Text = ""; public float[] Vec; }
        sealed class FileEntry { public string Path = ""; public long Stamp; public List<Chunk> Chunks = new List<Chunk>(); }

        static readonly string IndexPath = Path.Combine(Settings.Dir, "vault-index.bin");
        static readonly object gate = new object();
        public static volatile bool Indexing;

        public sealed class Hit { public string File = "", Heading = "", Text = ""; public double Score; }

        // ------------------------------------------------------------------ index
        static List<string> Files(string root)
        {
            var l = new List<string>();
            var stack = new Stack<string>();
            stack.Push(root);
            while (stack.Count > 0 && l.Count < 4000)
            {
                string d = stack.Pop();
                try
                {
                    foreach (string sub in Directory.GetDirectories(d))
                    {
                        string n = Path.GetFileName(sub);
                        if (n.StartsWith(".") || n.Equals("node_modules", StringComparison.OrdinalIgnoreCase)) continue;
                        stack.Push(sub);
                    }
                    foreach (string f in Directory.GetFiles(d, "*.md"))
                    {
                        try { if (new FileInfo(f).Length <= 400000) l.Add(f); } catch { }
                    }
                }
                catch { }
            }
            return l;
        }

        static List<Chunk> Split(string file)
        {
            var list = new List<Chunk>();
            string text;
            try { text = File.ReadAllText(file); } catch { return list; }
            text = Regex.Replace(text, @"\A---\r?\n[\s\S]*?\r?\n---\r?\n", "");      // frontmatter
            string heading = "";
            var buf = new StringBuilder();
            Action flush = delegate
            {
                string t = buf.ToString().Trim();
                buf.Clear();
                if (t.Length < 12) return;
                while (t.Length > 0 && list.Count < 60)
                {
                    int cut = t.Length <= 1000 ? t.Length : Math.Max(t.LastIndexOf("\n", 1000, StringComparison.Ordinal), t.LastIndexOf(". ", 1000, StringComparison.Ordinal) + 1);
                    if (cut < 300) cut = Math.Min(1000, t.Length);
                    list.Add(new Chunk { File = file, Heading = heading, Text = t.Substring(0, cut).Trim() });
                    t = t.Substring(cut).Trim();
                }
            };
            foreach (string line in text.Replace("\r", "").Split('\n'))
            {
                var m = Regex.Match(line, @"^#{1,4}\s+(.+)$");
                if (m.Success) { flush(); heading = m.Groups[1].Value.Trim(); continue; }
                buf.Append(line).Append('\n');
            }
            flush();
            return list;
        }

        static string DocInput(Chunk c)
        {
            return "search_document: " + Path.GetFileNameWithoutExtension(c.File) + (c.Heading.Length > 0 ? " — " + c.Heading : "") + "\n" + c.Text;
        }

        // Brings the on-disk index up to date. Returns false (with why) when the embedding model isn't available.
        public static bool Update(Settings c, int budgetMs, out string why) { return Update(c, budgetMs, true, null, out why); }

        // wait = false: if the background indexer is already busy, don't queue behind it (answer from the index we have)
        // onlyUnder: re-embed only files in this folder (a quick pass for questions); others keep their old entry
        public static bool Update(Settings c, int budgetMs, bool wait, string onlyUnder, out string why)
        {
            why = null;
            string root = Vault.Root(c);
            if (root == null) { why = "no Obsidian vault found"; return false; }
            if (!wait && !Monitor.TryEnter(gate)) return File.Exists(IndexPath);
            if (wait) Monitor.Enter(gate);
            try
            {
                Indexing = true;
                try
                {
                    var start = DateTime.Now;
                    string model;
                    var old = Load(out model);
                    if (model != c.EmbedModel) old.Clear();
                    var byPath = new Dictionary<string, FileEntry>(StringComparer.OrdinalIgnoreCase);
                    foreach (var f in old) byPath[f.Path] = f;
                    var fresh = new List<FileEntry>();
                    bool changed = false, warmed = false, ok = true;
                    foreach (string path in Files(root))
                    {
                        long stamp;
                        try { stamp = File.GetLastWriteTimeUtc(path).Ticks; } catch { continue; }
                        FileEntry e;
                        if (byPath.TryGetValue(path, out e) && e.Stamp == stamp) { fresh.Add(e); continue; }
                        if (onlyUnder != null && !path.StartsWith(onlyUnder, StringComparison.OrdinalIgnoreCase)) { if (e != null) fresh.Add(e); continue; }
                        if ((DateTime.Now - start).TotalMilliseconds > budgetMs) { if (e != null) fresh.Add(e); continue; }   // next time
                        var chunks = Split(path);
                        for (int i = 0; i < chunks.Count && ok; i += 16)
                        {
                            var batch = chunks.GetRange(i, Math.Min(16, chunks.Count - i));
                            var inputs = new List<string>();
                            foreach (var ch in batch) inputs.Add(DocInput(ch));
                            var vecs = LocalAi.Embed(c, inputs, true, out why);
                            warmed = true;
                            if (vecs == null) { ok = false; break; }
                            for (int j = 0; j < batch.Count; j++) batch[j].Vec = vecs[j];
                        }
                        if (!ok) break;
                        fresh.Add(new FileEntry { Path = path, Stamp = stamp, Chunks = chunks });
                        changed = true;
                    }
                    if (fresh.Count != old.Count) changed = true;
                    if (ok && changed) Save(fresh, c.EmbedModel);
                    if (warmed) LocalAi.Unload(c, c.EmbedModel);
                    return ok;
                }
                finally { Indexing = false; }
            }
            finally { Monitor.Exit(gate); }
        }

        static List<FileEntry> Load(out string model)
        {
            model = "";
            var list = new List<FileEntry>();
            try
            {
                if (!File.Exists(IndexPath)) return list;
                using (var r = new BinaryReader(File.OpenRead(IndexPath), Encoding.UTF8))
                {
                    if (r.ReadInt32() != 2) return list;
                    model = r.ReadString();
                    int nf = r.ReadInt32();
                    for (int i = 0; i < nf; i++)
                    {
                        var f = new FileEntry { Path = r.ReadString(), Stamp = r.ReadInt64() };
                        int nc = r.ReadInt32();
                        for (int k = 0; k < nc; k++)
                        {
                            var ch = new Chunk { File = f.Path, Heading = r.ReadString(), Text = r.ReadString() };
                            int n = r.ReadInt32();
                            ch.Vec = new float[n];
                            for (int j = 0; j < n; j++) ch.Vec[j] = r.ReadSingle();
                            f.Chunks.Add(ch);
                        }
                        list.Add(f);
                    }
                }
            }
            catch { list.Clear(); }
            return list;
        }

        static void Save(List<FileEntry> files, string model)
        {
            try
            {
                Directory.CreateDirectory(Settings.Dir);
                string tmp = IndexPath + ".tmp";
                using (var w = new BinaryWriter(File.Create(tmp), Encoding.UTF8))
                {
                    w.Write(2); w.Write(model ?? ""); w.Write(files.Count);
                    foreach (var f in files)
                    {
                        w.Write(f.Path); w.Write(f.Stamp); w.Write(f.Chunks.Count);
                        foreach (var ch in f.Chunks)
                        {
                            w.Write(ch.Heading); w.Write(ch.Text);
                            var v = ch.Vec ?? new float[0];
                            w.Write(v.Length);
                            foreach (float x in v) w.Write(x);
                        }
                    }
                }
                if (File.Exists(IndexPath)) File.Delete(IndexPath);
                File.Move(tmp, IndexPath);
            }
            catch { }
        }

        // ------------------------------------------------------------------ search
        static readonly HashSet<string> Stop = new HashSet<string> { "what", "was", "that", "the", "did", "about", "my", "for", "and", "you", "with", "this",
            "have", "where", "when", "which", "how", "who", "from", "remember", "said", "tell", "me", "is", "are", "of", "to", "in", "on", "a", "an", "do", "i" };

        static List<string> Terms(string q)
        {
            var l = new List<string>();
            foreach (Match m in Regex.Matches((q ?? "").ToLowerInvariant(), @"[a-z0-9][a-z0-9_\-\.]+"))
                if (m.Value.Length >= 3 && !Stop.Contains(m.Value)) l.Add(m.Value);
            return l;
        }

        public static List<Hit> Search(Settings c, string query, int k, out string mode)
        {
            mode = "smart";
            string why;
            // quick incremental update (new notes, e.g. what you just asked Pip to remember)
            string pipDir = Vault.Pip(c);
            bool smart = c.VaultSearch && Update(c, 8000, false, pipDir == null ? null : Path.Combine(pipDir, "Notes"), out why);
            string model;
            List<FileEntry> files = Load(out model);     // the index file is replaced atomically, so no lock needed to read it
            float[] qv = null;
            if (smart)
            {
                var v = LocalAi.Embed(c, new List<string> { "search_query: " + query }, false, out why);
                if (v != null && v.Count == 1) qv = v[0];
            }
            var terms = Terms(query);
            var hits = new List<Hit>();
            if (files.Count == 0 || qv == null)
            {
                // keyword fallback straight over the files
                mode = "keyword";
                string root = Vault.Root(c);
                if (root == null) return hits;
                foreach (string f in Files(root))
                    foreach (var ch in Split(f))
                    {
                        double s = Keyword(terms, ch);
                        if (s > 0) hits.Add(new Hit { File = ch.File, Heading = ch.Heading, Text = ch.Text, Score = s });
                    }
            }
            else
            {
                foreach (var f in files)
                    foreach (var ch in f.Chunks)
                    {
                        if (ch.Vec == null || ch.Vec.Length != qv.Length) continue;
                        double s = Cos(qv, ch.Vec) + 0.04 * Keyword(terms, ch);
                        hits.Add(new Hit { File = ch.File, Heading = ch.Heading, Text = ch.Text, Score = s });
                    }
            }
            hits.Sort((a, b) => b.Score.CompareTo(a.Score));
            if (hits.Count > k) hits.RemoveRange(k, hits.Count - k);
            return hits;
        }

        static double Keyword(List<string> terms, Chunk ch)
        {
            if (terms.Count == 0) return 0;
            string t = (Path.GetFileNameWithoutExtension(ch.File) + " " + ch.Heading + " " + ch.Text).ToLowerInvariant();
            double s = 0;
            foreach (string term in terms) if (t.Contains(term)) s += 1;
            return s / terms.Count * 3;
        }

        static double Cos(float[] a, float[] b)
        {
            double dot = 0, na = 0, nb = 0;
            for (int i = 0; i < a.Length; i++) { dot += a[i] * b[i]; na += a[i] * a[i]; nb += b[i] * b[i]; }
            return na == 0 || nb == 0 ? 0 : dot / Math.Sqrt(na * nb);
        }

        // The notes added or changed "today", "yesterday" or "this week". Pip's own files don't count.
        public static string Changed(Settings c, string when, DateTime now, out string topFile)
        {
            topFile = null;
            string root = Vault.Root(c);
            if (root == null) return "I can't find your Obsidian notes. Set the folder in Settings.";
            DateTime from = when == "yesterday" ? now.Date.AddDays(-1) : when == "this week" ? now.Date.AddDays(-6) : now.Date;
            DateTime to = when == "yesterday" ? now.Date : DateTime.MaxValue;
            string own = Path.Combine(root, "Pip") + "\\";
            var added = new List<FileInfo>(); var edited = new List<FileInfo>();
            foreach (string f in Files(root))
            {
                if (f.StartsWith(own, StringComparison.OrdinalIgnoreCase)) continue;
                var i = new FileInfo(f);
                if (i.CreationTime >= from && i.CreationTime < to) added.Add(i);
                else if (i.LastWriteTime >= from && i.LastWriteTime < to) edited.Add(i);
            }
            if (added.Count + edited.Count == 0) return "No notes added or changed " + when + ".";
            var sb = new StringBuilder();
            foreach (var l in new[] { added, edited })
            {
                if (l.Count == 0) continue;
                l.Sort((a, b) => b.LastWriteTime.CompareTo(a.LastWriteTime));
                if (topFile == null) topFile = l[0].FullName;
                sb.Append(sb.Length > 0 ? "\n" : "").Append(l == added ? "Added " : "Changed ").Append(when).Append(" (").Append(l.Count).Append("): ");
                for (int k = 0; k < l.Count && k < 8; k++) sb.Append(k > 0 ? ", " : "").Append(Path.GetFileNameWithoutExtension(l[k].Name));
                sb.Append(l.Count > 8 ? " and " + (l.Count - 8) + " more." : ".");
            }
            return sb.ToString();
        }

        // Answers from your notes with the local model; returns (answer, best note path). Never throws.
        public static string Answer(Settings c, string question, out string topFile, out string mode)
        {
            topFile = null;
            var hits = Search(c, question, 5, out mode);
            if (hits.Count == 0) return "I couldn't find anything about that in your notes.";
            topFile = hits[0].File;
            var sb = new StringBuilder();
            for (int i = 0; i < hits.Count; i++)
                sb.Append("[").Append(i + 1).Append("] Note \"").Append(Path.GetFileNameWithoutExtension(hits[i].File)).Append("\"")
                  .Append(hits[i].Heading.Length > 0 ? " (" + hits[i].Heading + ")" : "").Append(":\n").Append(hits[i].Text).Append("\n\n");
            string why;
            string a = LocalAi.Chat(c,
                "You answer questions using ONLY the user's own notes below. Be brief (under 80 words). Mention the note name in [[double brackets]]. If the notes don't contain the answer, say so plainly.",
                "Notes:\n" + sb + "\nQuestion: " + question, 300, 150000, out why);
            if (a != null) return a;
            // no local model: show the best matching passage itself
            string text = hits[0].Text;
            return "From [[" + Path.GetFileNameWithoutExtension(hits[0].File) + "]]:\n" + (text.Length > 600 ? text.Substring(0, 600) + "…" : text) + "\n\n(Local model unavailable: " + why + ")";
        }
    }
}
