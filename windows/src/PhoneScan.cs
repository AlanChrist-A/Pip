using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace DeskPip
{
    // Pictures taken with the phone's camera. They arrive in pieces and are saved in Pictures\Pip on this PC only.
    sealed class PhoneScan
    {
        const int Biggest = 12 * 1024 * 1024;
        MemoryStream buf;
        int size;

        public void Begin(string[] a)
        {
            buf = null;
            if (a.Length == 2 && int.TryParse(a[1], out size) && size > 1000 && size <= Biggest) buf = new MemoryStream(size);
        }

        public void Part(string[] a)
        {
            if (buf == null || a.Length != 2) return;
            byte[] b;
            try { b = Convert.FromBase64String(a[1]); } catch (FormatException) { buf = null; return; }
            if (buf.Length + b.Length > size) { buf = null; return; }
            buf.Write(b, 0, b.Length);
        }

        // scanned, name, 1 = a page of paper. The file to show, or null when it didn't arrive whole (the phone sends it again).
        public string End(string[] a)
        {
            byte[] jpg = buf == null || buf.Length != size ? null : buf.ToArray();
            buf = null;
            if (jpg == null || a.Length != 3 || !Regex.IsMatch(a[1], @"^[0-9]{1,14}\z") || jpg[0] != 0xFF || jpg[1] != 0xD8) return null;
            // not the Pictures special folder: that one may be synced to a cloud
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), @"Pictures\Pip");
            try
            {
                Directory.CreateDirectory(dir);
                string name = Path.Combine(dir, DateTime.Now.ToString("yyyy-MM-dd HHmmss") + " " + a[1].Substring(Math.Max(0, a[1].Length - 3)));
                File.WriteAllBytes(name + ".jpg", jpg);
                if (a[2] != "1") return name + ".jpg";
                try
                {
                    using (var ms = new MemoryStream(jpg))
                    using (var src = new Bitmap(ms))
                    using (var page = Page(src)) page.Save(name + " page.png", ImageFormat.Png);
                    return name + " page.png";
                }
                catch (ArgumentException) { return name + ".jpg"; }
                catch (ExternalException) { return name + ".jpg"; }
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        // Makes a photographed page look scanned: works out how bright the bare paper is around each spot and divides
        // it away, so shadows go and paper turns white.
        public static Bitmap Page(Bitmap src)
        {
            int w = src.Width, h = src.Height;
            var grey = new byte[w * h];
            BitmapData d = src.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
            var row = new byte[d.Stride];
            for (int y = 0; y < h; y++)
            {
                Marshal.Copy(d.Scan0 + y * d.Stride, row, 0, w * 3);
                for (int x = 0; x < w; x++) grey[y * w + x] = (byte)((row[x * 3] * 29 + row[x * 3 + 1] * 150 + row[x * 3 + 2] * 77) >> 8);
            }
            src.UnlockBits(d);

            int block = Math.Max(16, w / 48), bw = w / block + 2, bh = h / block + 2;
            var paper = new float[bw * bh];
            for (int by = 0; by < bh; by++)
                for (int bx = 0; bx < bw; bx++)
                {
                    // the level that 1 in 10 pixels around this spot is brighter than: paper, not ink, not glare
                    var hist = new int[256];
                    int n = 0;
                    for (int y = Math.Max(0, (by - 1) * block); y < Math.Min(h, (by + 1) * block); y += 3)
                        for (int x = Math.Max(0, (bx - 1) * block); x < Math.Min(w, (bx + 1) * block); x += 3) { hist[grey[y * w + x]]++; n++; }
                    int v = 255;
                    for (int left = n / 10; v > 1 && (left -= hist[v]) >= 0; v--) { }
                    paper[by * bw + bx] = Math.Max(24, v);
                }

            var page = new Bitmap(w, h, PixelFormat.Format8bppIndexed);
            ColorPalette pal = page.Palette;
            for (int i = 0; i < 256; i++) pal.Entries[i] = Color.FromArgb(i, i, i);
            page.Palette = pal;
            d = page.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format8bppIndexed);
            row = new byte[d.Stride];
            for (int y = 0; y < h; y++)
            {
                int by = y / block; float fy = (float)(y % block) / block;
                for (int x = 0; x < w; x++)
                {
                    int i = by * bw + x / block; float fx = (float)(x % block) / block;
                    float p = (paper[i] * (1 - fx) + paper[i + 1] * fx) * (1 - fy) + (paper[i + bw] * (1 - fx) + paper[i + bw + 1] * fx) * fy;
                    float v = (grey[y * w + x] / p - 0.35f) / 0.53f * 255;
                    row[x] = (byte)Math.Max(0, Math.Min(255, v));
                }
                Marshal.Copy(row, 0, d.Scan0 + y * d.Stride, w);
            }
            page.UnlockBits(d);
            return page;
        }
    }
}
