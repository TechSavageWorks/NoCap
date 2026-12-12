using System;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Windows.Media.Imaging;

namespace NoCap.Text
{
    // Compare a representative word with locally rendered samples. No font metadata exists in a bitmap.
    internal sealed class FontMatch
    {
        internal string Family;
        internal double Pixels;
        internal bool Bold, Italic;

        internal static async Task<FontMatch> EstimateAsync(BitmapSource image, OcrResult result)
        {
            try
            {
                var word = result.Words.Where(w => w.Text.Length >= 2 && w.Text.Length <= 32 &&
                    w.Bounds.Width >= 6 && w.Bounds.Height >= 6 && w.Bounds.Width <= 1600 && w.Bounds.Height <= 300)
                    .OrderByDescending(w => Math.Min(12, w.Text.Length) * Math.Min(32, w.Bounds.Height)).FirstOrDefault();
                if (word == null) return null;
                var b = word.Bounds;
                int x = Math.Max(0, (int)b.Left - 2), y = Math.Max(0, (int)b.Top - 2);
                int width = Math.Min(image.PixelWidth, (int)Math.Ceiling(b.Right) + 2) - x;
                int height = Math.Min(image.PixelHeight, (int)Math.Ceiling(b.Bottom) + 2) - y;
                if (width < 6 || height < 6) return null;
                var crop = new CroppedBitmap(image, new System.Windows.Int32Rect(x, y, width, height));
                var gray = new FormatConvertedBitmap(crop, System.Windows.Media.PixelFormats.Gray8, null, 0);
                var pixels = new byte[width * height];
                gray.CopyPixels(pixels, width, 0);
                return await Task.Run(() => Estimate(word.Text, pixels, width, height));
            }
            catch (Exception ex) { Log.Warn("Font estimate unavailable: " + ex.GetType().Name); return null; }
        }

        private const int Columns = 56, Rows = 16;
        private static double[] Sample(int width, int height, Func<int, int, bool> ink, out Rectangle bounds)
        {
            int l = width, r = -1, t = height, b = -1;
            for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
                if (ink(x, y)) { l = Math.Min(l, x); r = Math.Max(r, x); t = Math.Min(t, y); b = Math.Max(b, y); }
            bounds = Rectangle.FromLTRB(l, t, r + 1, b + 1);
            if (r <= l || b <= t) return null;
            var grid = new double[Columns * Rows];
            for (int y = 0; y < Rows * 2; y++)
            for (int x = 0; x < Columns * 2; x++)
                if (ink(l + (2*x+1)*bounds.Width/(4*Columns), t + (2*y+1)*bounds.Height/(4*Rows)))
                    grid[y/2*Columns + x/2] += 0.25;
            return grid;
        }

        private static FontMatch Estimate(string text, byte[] pixels, int w, int h)
        {
            int min = pixels.Min(), max = pixels.Max(), mid = (min + max) / 2;
            if (max - min < 24) return null;
            bool light = pixels.Count(p => p > mid) > pixels.Length / 2;
            var target = Sample(w, h, (x, y) => (pixels[y*w+x] <= mid) == light, out var bounds);
            if (target == null) return null;
            FontMatch best = null;
            double lowest = double.MaxValue;
            var candidates = new System.Collections.Generic.List<(double Score, FontMatch Match)>();
            using (var bitmap = new Bitmap(1500, 64))
            using (var graphics = Graphics.FromImage(bitmap))
            {
                graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                const TextFormatFlags flags = TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine;
                void Compare(string face, FontStyle style, int sizeInPixels)
                {
                    using (var font = new Font(face, sizeInPixels, style, GraphicsUnit.Pixel))
                    {
                        if (!font.Name.Equals(face, StringComparison.OrdinalIgnoreCase)) return;
                        var size = TextRenderer.MeasureText(graphics, text, font, Size.Empty, flags);
                        graphics.Clear(Color.White);
                        TextRenderer.DrawText(graphics, text, font, new Point(6, 2), Color.Black, Color.White, flags);
                        var grid = Sample(Math.Min(bitmap.Width, size.Width + 14), Math.Min(bitmap.Height, size.Height + 4),
                            (x, y) => bitmap.GetPixel(x, y).G < 128, out var box);
                        if (grid == null) return;
                        double ratio = (double)bounds.Height / box.Height;
                        double score = 0.32 * Math.Abs(Math.Log(box.Width * ratio / bounds.Width));
                        for (int i = 0; i < grid.Length; i++) score += Math.Abs(grid[i] - target[i]) / grid.Length;
                        var match = new FontMatch { Family = face, Bold = font.Bold, Italic = font.Italic,
                            Pixels = Math.Max(6, Math.Min(200, Math.Round(sizeInPixels * ratio))) };
                        if (sizeInPixels == 32) candidates.Add((score, match));
                        if (score >= lowest) return;
                        lowest = score;
                        best = match;
                    }
                }
                foreach (string face in new[] { "Segoe UI", "Arial", "Calibri", "Tahoma", "Verdana", "Consolas", "Courier New", "Times New Roman", "Georgia", "Cambria", "Aptos", "Roboto", "Inter" })
                foreach (var style in new[] { FontStyle.Regular, FontStyle.Bold, FontStyle.Italic, FontStyle.Bold | FontStyle.Italic })
                    Compare(face, style, 32);

                // Hinting changes small glyphs. Re-render likely matches at the estimated native size.
                if (bounds.Height < 25 && lowest > 0)
                foreach (var item in candidates.OrderBy(c => c.Score).Where((c, i) => i < 12 ||
                    (bounds.Height < 14 && !c.Match.Bold && !c.Match.Italic)))
                {
                    if (lowest == 0) break;
                    var f = item.Match;
                    var style = (f.Bold ? FontStyle.Bold : FontStyle.Regular) | (f.Italic ? FontStyle.Italic : FontStyle.Regular);
                    for (int size = Math.Max(6, (int)f.Pixels - 2); size <= Math.Min(38, f.Pixels + 2); size++)
                        if (size != 32) Compare(f.Family, style, size);
                }
            }
            return best;
        }
    }
}
