using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NoCap.Text
{
    internal sealed class FontMatch
    {
        internal string Family;
        internal double Pixels;
        internal bool Bold, Italic;
        internal int Weight;
        internal FontMatch[] Alternatives, LineMatches;

        internal static async Task<FontMatch> EstimateAsync(BitmapSource image, OcrResult result)
        {
            try
            {
                // Copy only small word crops on the owning thread. WPF rendering runs on a separate STA.
                var lines = result.Lines.Where(l => !string.IsNullOrWhiteSpace(l.Text)).ToArray();
                var samples = lines.Take(64).Select(l => l.Words
                    .Where(w => w.Text.Length >= 2 && w.Text.Length <= 28 && w.Text.Any(char.IsLetterOrDigit)
                        && w.Bounds.Width >= 6 && w.Bounds.Height >= 5 && w.Bounds.Width <= 1200 && w.Bounds.Height <= 200)
                    .OrderByDescending(w => Math.Min(12, w.Text.Count(char.IsLetter)) * 2 + Math.Min(w.Text.Length, 8))
                    .Take(4).Select(w => FontSample.Read(image, w)).Where(s => s != null).ToArray()).ToArray();
                if (!samples.Any(s => s.Length > 0)) return null;
                var task = new TaskCompletionSource<FontMatch>(TaskCreationOptions.RunContinuationsAsynchronously);
                var thread = new Thread(() =>
                {
                    try { task.SetResult(Estimate(samples, lines.Length)); }
                    catch (Exception ex) { task.SetException(ex); }
                    finally { System.Windows.Threading.Dispatcher.FromThread(Thread.CurrentThread)?.InvokeShutdown(); }
                }) { IsBackground = true, Name = "NoCap font comparison" };
                thread.SetApartmentState(ApartmentState.STA);
                thread.Start();
                return await task.Task.ConfigureAwait(false);
            }
            catch (Exception ex) { Log.Warn("Font estimate unavailable: " + ex.GetType().Name); return null; }
        }

        private static FontMatch Estimate(FontSample[][] samples, int count)
        {
            // Group visually similar lines, so an entire page doesn't cost one font search per line.
            var groups = new List<(double Size, double Stroke, List<int> Lines)>();
            for (int i = 0; i < samples.Length; i++)
            {
                var words = samples[i];
                if (words.Length == 0) continue;
                double size = words.Average(w => w.Em), stroke = words.Average(w => w.Stroke);
                int group = groups.FindIndex(g => Math.Abs(g.Size - size) <= Math.Max(1.5, g.Size * .14) && Math.Abs(g.Stroke - stroke) < .15 * g.Stroke);
                if (group < 0) groups.Add((size, stroke, new List<int> { i }));
                else groups[group].Lines.Add(i);
            }

            var byLine = new FontMatch[count];
            FontMatch main = null;
            foreach (var group in groups.OrderByDescending(g => g.Lines.Sum(i => samples[i].Sum(s => s.Text.Length))).Take(4))
            {
                var words = group.Lines.SelectMany(i => samples[i]).OrderByDescending(s => Math.Min(10, s.Text.Count(char.IsLetter)))
                    .GroupBy(s => s.Text).Select(g => g.First()).Take(4).ToArray();
                var match = FontComparison.Find(words);
                if (match == null) continue;
                if (main == null) main = match;
                foreach (int i in group.Lines) byLine[i] = match;
            }
            if (main != null && byLine.Any(m => m != null && (m.Family != main.Family || m.Weight != main.Weight || m.Pixels != main.Pixels || m.Italic != main.Italic)))
                main.LineMatches = byLine.Select(m => m ?? main).ToArray();
            return main;
        }
    }

    // A contrast-normalized ink mask. Preserve antialiased edge coverage and ignore surrounding padding.
    internal sealed class FontSample
    {
        internal string Text;
        internal int Width, Height;
        internal bool LightInk;
        private byte[] _pixels;
        internal double Density, Em, Stroke;
        private const int Columns = 64, Rows = 16;
        private readonly byte[] _mask = new byte[Columns * Rows];

        internal static FontSample Read(BitmapSource image, OcrWord word)
        {
            var b = word.Bounds;
            int x = Math.Max(0, (int)b.Left - 1), y = Math.Max(0, (int)b.Top - 1);
            int width = Math.Min(image.PixelWidth, (int)Math.Ceiling(b.Right) + 1) - x;
            int height = Math.Min(image.PixelHeight, (int)Math.Ceiling(b.Bottom) + 1) - y;
            if (width < 5 || height < 4) return null;
            var crop = new CroppedBitmap(image, new Int32Rect(x, y, width, height));
            var gray = new FormatConvertedBitmap(crop, PixelFormats.Gray8, null, 0);
            var pixels = new byte[width * height];
            gray.CopyPixels(pixels, width, 0);
            int[] border = new int[2 * width];
            for (int i = 0; i < width; i++)
            {
                border[i] = pixels[i];
                border[i + width] = pixels[pixels.Length - width + i];
            }
            Array.Sort(border);
            int background = border[width];
            int contrast = Math.Max(background - pixels.Min(), pixels.Max() - background);
            if (contrast < 24) return null;
            for (int i = 0; i < pixels.Length; i++)
                pixels[i] = (byte)(255 * Math.Abs(pixels[i] - background) / contrast);
            var sample = Measure(word.Text, pixels, 0, width, width, height, source: true);
            if (sample != null) sample.LightInk = background < 128;
            return sample;
        }

        internal static FontSample Measure(string text, byte[] ink, int offset, int stride, int width, int height, bool source = false)
        {
            int left = width, right = -1, top = height, bottom = -1;
            for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                if (ink[offset + y * stride + x] < 48) continue;
                left = Math.Min(left, x); right = Math.Max(right, x);
                top = Math.Min(top, y); bottom = Math.Max(bottom, y);
            }
            if (right <= left || bottom <= top) return null;
            var sample = new FontSample { Text = text, Width = right - left + 1, Height = bottom - top + 1 };
            var tall = text.Any(c => char.IsUpper(c) || char.IsDigit(c) || "bdfhijklt".Contains(c));
            sample.Em = sample.Height / ((tall ? .73 : .53) + (text.Any(c => "gjpqy".Contains(c)) ? .18 : 0));
            sample._pixels = new byte[sample.Width * sample.Height];
            for (int y = 0; y < sample.Height; y++)
                Buffer.BlockCopy(ink, offset + (top + y) * stride + left, sample._pixels, y * sample.Width, sample.Width);
            // Ink area divided by edge length estimates stroke thickness independently
            // of counters, ascenders, descenders and the spaces between characters.
            if (source) sample.MeasureStroke();
            double total = 0;
            for (int row = 0; row < Rows; row++)
            {
                int start = offset + (top + (2 * row + 1) * sample.Height / (2 * Rows)) * stride + left;
                for (int col = 0; col < Columns; col++)
                {
                    var value = ink[start + (2 * col + 1) * sample.Width / (2 * Columns)];
                    sample._mask[row * Columns + col] = value;
                    total += value;
                }
            }
            sample.Density = total / (255 * sample._mask.Length);
            return sample;
        }

        private void MeasureStroke()
        {
            double area = 0, edge = 0;
            for (int y = 0; y < Height; y++)
            for (int x = 0; x < Width; x++)
            {
                int i = y * Width + x, value = _pixels[i];
                area += value;
                edge += Math.Abs(value - (x > 0 ? _pixels[i - 1] : 0))
                    + Math.Abs(value - (y > 0 ? _pixels[i - Width] : 0));
                if (x == Width - 1) edge += value;
                if (y == Height - 1) edge += value;
            }
            Stroke = 2 * area / Math.Max(1, edge);
        }

        internal FontSample Reduce(double factor)
        {
            int w = (int)Math.Round(Width * factor), h = (int)Math.Round(Height * factor);
            if (w < 4 || h < 4) return null;
            var scaled = new byte[w * h];
            for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int sum = 0, count = 0;
                for (int j = y * Height / h; j < (y + 1) * Height / h; j++)
                for (int i = x * Width / w; i < (x + 1) * Width / w; i++)
                {
                    sum += _pixels[j * Width + i];
                    count++;
                }
                scaled[y * w + x] = (byte)(sum / count);
            }
            var sample = Measure(Text, scaled, 0, w, w, h);
            if (sample != null) sample.LightInk = LightInk;
            return sample;
        }

        internal double Error(FontSample rendered)
        {
            if (rendered == null) return 1;
            double error = 0;
            for (int i = 0; i < _mask.Length; i++) error += Math.Abs(_mask[i] - rendered._mask[i]);
            double shape = error / (255 * _mask.Length);
            double dimensions = Math.Abs(Math.Log((double)rendered.Width / Width)) + .6 * Math.Abs(Math.Log((double)rendered.Height / Height));
            return .25 * shape + .75 * NativeError(rendered) + .24 * dimensions + .12 * Math.Abs(Density - rendered.Density);
        }

        // Keep the stroke widths intact. Align by a pixel either side of the ink box centre,
        // counting unmatched pixels at both edges so thicker or clipped glyphs can't win by cropping.
        private double NativeError(FontSample other)
        {
            if (Math.Abs(other.Width - Width) > 5 || Math.Abs(other.Height - Height) > 3) return .42;
            double energy = 0, dot = 0;
            foreach (int v in _pixels) energy += v * v;
            foreach (int v in other._pixels) energy += v * v;
            int cx = (Width - other.Width) / 2, cy = (Height - other.Height) / 2;
            for (int dy = cy - 1; dy <= cy + 1; dy++)
            for (int dx = cx - 1; dx <= cx + 1; dx++)
            {
                int x0 = Math.Max(dx, 0), x1 = Math.Min(Width, other.Width + dx);
                double sum = 0;
                for (int y = Math.Max(0, dy); y < Math.Min(Height, other.Height + dy); y++)
                {
                    int a = y * Width, b = (y - dy) * other.Width - dx;
                    for (int x = x0; x < x1; x++) sum += _pixels[a + x] * other._pixels[b + x];
                }
                dot = Math.Max(dot, sum);
            }
            return 1 - 2 * dot / energy;
        }
    }
}
