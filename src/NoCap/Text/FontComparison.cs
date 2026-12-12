using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Forms = System.Windows.Forms;
using Gdi = System.Drawing;

namespace NoCap.Text
{
    internal static class FontComparison
    {
        // Always include common UI and document families. Also shortlist other installed faces by
        // their advances, so a distinctive local font has a chance even on systems with many fonts.
        private static readonly HashSet<string> Common = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Segoe UI", "Segoe UI Variable Text", "Arial", "Consolas", "Calibri", "Tahoma", "Verdana",
            "Courier New", "Times New Roman", "Georgia", "Cambria", "Aptos", "Roboto", "Inter", "Open Sans"
        };

        private sealed class Face
        {
            internal Typeface Typeface;
            internal string Family;
            internal int Weight;
            internal bool Italic;
            internal double Size, MetricError;
            internal double Best = double.MaxValue, BestSize;
            // Some script-specific families reuse the same Latin glyphs. Prefer common faces in near ties.
            internal double Rank => Best + (Common.Contains(Family) ? 0 : .009);
        }

        private static IEnumerable<Face> Candidates(FontSample[] words)
        {
            var choices = new List<Face>();
            foreach (var family in Fonts.SystemFontFamilies)
            {
                string name = family.Source;
                if (name.StartsWith("@", StringComparison.Ordinal)) continue;
                try
                {
                    bool common = Common.Contains(name);
                    foreach (var face in family.GetTypefaces())
                    {
                        int weight = face.Weight.ToOpenTypeWeight();
                        if (face.Stretch != FontStretches.Normal || (weight != 400 && weight != 700 &&
                            (!common || (weight != 600 && weight != 500 && weight != 300)))) continue;
                        if (!face.TryGetGlyphTypeface(out var glyph) || glyph.Symbol || (!common && glyph.StyleSimulations != StyleSimulations.None)) continue;
                        var sizes = new List<double>();
                        foreach (var word in words)
                        {
                            double advance = 0;
                            foreach (char c in word.Text)
                            {
                                if (!glyph.CharacterToGlyphMap.TryGetValue(c, out ushort index)) { advance = 0; break; }
                                advance += glyph.AdvanceWidths[index];
                            }
                            if (advance <= 0) break;
                            sizes.Add((word.Width + 1) / advance);
                        }
                        if (sizes.Count != words.Length) continue;
                        sizes.Sort();
                        double size = (sizes[sizes.Count / 2] + sizes[(sizes.Count - 1) / 2]) / 2;
                        if (size < 4 || size > 240) continue;
                        choices.Add(new Face
                        {
                            Typeface = face, Family = name, Weight = weight, Italic = face.Style != FontStyles.Normal,
                            Size = Math.Min(200, Math.Max(6, Math.Round(size))),
                            MetricError = sizes.Average(s => Math.Abs(s / size - 1)) + .25 * Math.Abs(words.Average(w => w.Em) / size - 1)
                        });
                    }
                }
                catch (Exception ex) when (ex is ArgumentException || ex is System.IO.IOException || ex is InvalidOperationException)
                { /* Skip a font with unavailable or malformed local files. */ }
            }
            return choices.Where(c => Common.Contains(c.Family)).Concat(choices.Where(c => !Common.Contains(c.Family))
                .OrderBy(c => c.MetricError).Take(24));
        }

        internal static FontMatch Find(FontSample[] words)
        {
            // Bound atlas sizes for headlines at high DPI, then restore the original pixel size.
            double scale = Math.Min(1, Math.Min(300.0 / words.Max(w => w.Width), 48.0 / words.Max(w => w.Height)));
            if (scale < 1) words = words.Select(w => w.Reduce(scale)).Where(w => w != null).ToArray();
            if (words.Length == 0) return null;
            var faces = Candidates(words).OrderBy(f => f.Family == "Segoe UI" ? 0 : Common.Contains(f.Family) ? 1 : 2).ToArray();
            if (faces.Length == 0) return null;
            var first = faces.SelectMany(f => new[] { f.Size, f.Size - 1, f.Size + 1 }.Select(s => (face: f, size: s))).ToArray();
            Render(words, first, Engine.Ideal);
            var best = faces.OrderBy(f => f.Rank).Take(14).ToArray();
            var fine = best.SelectMany(f => new[] { f.Size - 2, f.Size + 2, f.BestSize, f.BestSize - .5, f.BestSize + .5 }
                .Where(s => s >= 5).Select(s => (face: f, size: s))).ToArray();
            Render(words, fine, Engine.Fractional);
            Render(words, best.SelectMany(f => Enumerable.Range(-2, 5).Select(i => (face: f, size: f.Size + i))).ToArray(), Engine.Display);
            if (faces.Min(f => f.Best) > .003)
            {
                var windows = faces.Where(f => f.Weight == 400 || f.Weight == 700).OrderBy(f => f.Rank).Take(12)
                    .SelectMany(f => Enumerable.Range(-2, 5).Where(i => f.Size + i >= 5)
                        .Select(i => (face: f, size: f.Size + i))).ToArray();
                Render(words, windows, Engine.Windows);
                if (faces.Min(f => f.Best) > .003)
                    Render(words, windows.Where(t => Math.Abs(t.face.BestSize - t.size) <= 1).ToArray(), Engine.ClearType);
            }

            var ranked = faces.Where(f => f.Best < double.MaxValue).OrderBy(f => f.Rank)
                .GroupBy(f => (Math.Round(f.Best, 5), f.BestSize, f.Weight, f.Italic)).Select(g => g.First())
                .Select(f => new FontMatch { Family = f.Family, Italic = f.Italic, Weight = f.Weight,
                    Bold = f.Weight >= 700, Pixels = Math.Round(f.BestSize / scale, 2) }).Take(5).ToArray();
            if (ranked.Length == 0) return null;
            ranked[0].Alternatives = ranked.Skip(1).ToArray();
            return ranked[0];
        }

        private enum Engine { Ideal, Fractional, Display, Windows, ClearType }

        // Batch rows in a single bitmap. Compare each word independently so an OCR substitution,
        // a letter-spacing difference or a wider space can't displace the rest of the line.
        private static void Render(FontSample[] words, (Face face, double size)[] tests, Engine engine)
        {
            bool dark = words[0].LightInk;
            int slot = Math.Min(1600, words.Max(w => w.Width) * 3 / 2 + 22);
            int width = slot * words.Length;
            int rowHeight = Math.Min(440, (int)(words.Max(w => w.Em) * 2) + 16);
            int capacity = Math.Max(1, Math.Min(2048 / rowHeight, 1000000 / (rowHeight * width)));
            bool windows = engine == Engine.Windows || engine == Engine.ClearType;
            for (int start = 0; start < tests.Length; start += capacity)
            {
                int rows = Math.Min(capacity, tests.Length - start), height = rows * rowHeight;
                var buffer = new byte[width * height * 4];
                if (windows)
                {
                    using (var bitmap = new Gdi.Bitmap(width, height))
                    using (var g = Gdi.Graphics.FromImage(bitmap))
                    {
                        g.Clear(dark ? Gdi.Color.Black : Gdi.Color.White);
                        g.TextRenderingHint = engine == Engine.Windows ? Gdi.Text.TextRenderingHint.AntiAliasGridFit : Gdi.Text.TextRenderingHint.ClearTypeGridFit;
                        for (int i = 0; i < rows; i++)
                        {
                            var test = tests[start + i];
                            var style = (test.face.Italic ? Gdi.FontStyle.Italic : 0) | (test.face.Weight == 700 ? Gdi.FontStyle.Bold : 0);
                            using (var font = new Gdi.Font(test.face.Family, (float)test.size, style, Gdi.GraphicsUnit.Pixel))
                            {
                                if (!font.Name.Equals(test.face.Family, StringComparison.OrdinalIgnoreCase)) continue;
                                for (int j = 0; j < words.Length; j++)
                                    Forms.TextRenderer.DrawText(g, words[j].Text, font, new Gdi.Point(j * slot + 6, i * rowHeight + 2),
                                        dark ? Gdi.Color.White : Gdi.Color.Black, dark ? Gdi.Color.Black : Gdi.Color.White, Forms.TextFormatFlags.NoPrefix | Forms.TextFormatFlags.NoPadding | Forms.TextFormatFlags.SingleLine);
                            }
                        }
                        var bits = bitmap.LockBits(new Gdi.Rectangle(0, 0, width, height), Gdi.Imaging.ImageLockMode.ReadOnly, Gdi.Imaging.PixelFormat.Format32bppArgb);
                        try { Marshal.Copy(bits.Scan0, buffer, 0, buffer.Length); }
                        finally { bitmap.UnlockBits(bits); }
                    }
                }
                else
                {
                    var mode = engine == Engine.Display ? TextFormattingMode.Display : TextFormattingMode.Ideal;
                    var visual = new DrawingVisual();
                    using (var dc = visual.RenderOpen())
                    {
                        dc.DrawRectangle(dark ? Brushes.Black : Brushes.White, null, new Rect(0, 0, width, height));
                        for (int i = 0; i < rows; i++)
                        {
                            var test = tests[start + i];
                            for (int j = 0; j < words.Length; j++)
                            {
                                var line = new FormattedText(words[j].Text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                                    test.face.Typeface, test.size, dark ? Brushes.White : Brushes.Black, null, mode, 1.0);
                                dc.DrawText(line, new Point(j * slot + (engine == Engine.Fractional ? 6.35 : 6), i * rowHeight + 2));
                            }
                        }
                    }
                    var target = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
                    target.Render(visual);
                    target.CopyPixels(buffer, width * 4, 0);
                }
                for (int i = 0; i < width * height; i++) buffer[i] = dark ? buffer[i * 4 + 1] : (byte)(255 - buffer[i * 4 + 1]);
                for (int i = 0; i < rows; i++)
                {
                    double total = 0, worst = 0;
                    for (int j = 0; j < words.Length; j++)
                    {
                        var other = FontSample.Measure(words[j].Text, buffer, i * rowHeight * width + j * slot, width, slot, rowHeight);
                        double error = words[j].Error(other);
                        total += error;
                        worst = Math.Max(worst, error);
                    }
                    var test = tests[start + i];
                    double score = (total - (words.Length >= 3 ? worst * .7 : 0)) / words.Length;
                    if (score >= test.face.Best) continue;
                    test.face.Best = score;
                    test.face.BestSize = test.size;
                }
            }
        }
    }
}
