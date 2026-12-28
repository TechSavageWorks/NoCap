using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace NoCap.Text
{
    // Windows OCR can omit a whole compact hexadecimal field in classic property sheets.
    // Only accept a complete pixel match in the original resolution. Never infer missing digits.
    internal static class DeviceAddressReader
    {
        private sealed class Glyph
        {
            public char Value;
            public int Width;
            public byte[] Green;
        }

        private static readonly Lazy<Glyph[]> Alphabet = new Lazy<Glyph[]>(Render);
        private const int Height = 13;

        private static Glyph[] Render()
        {
            using (var font = new Font("Tahoma", 11, GraphicsUnit.Pixel))
            using (var bitmap = new Bitmap(24, Height))
            using (var graphics = Graphics.FromImage(bitmap))
            {
                graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
                var glyphs = new List<Glyph>();
                foreach (char value in "0123456789abcdefABCDEF:")
                {
                    string text = value.ToString();
                    int width = TextRenderer.MeasureText(graphics, text, font, Size.Empty, TextFormatFlags.NoPadding).Width;
                    graphics.Clear(Color.White);
                    TextRenderer.DrawText(graphics, text, font, Point.Empty, Color.Black, Color.White, TextFormatFlags.NoPadding);
                    var green = new byte[width * Height];
                    for (int i = 0; i < green.Length; i++) green[i] = bitmap.GetPixel(i % width, i / width).G;
                    glyphs.Add(new Glyph { Value = value, Width = width, Green = green });
                }
                return glyphs.ToArray();
            }
        }

        internal static void Recover(OcrResult result, byte[] pixels, int width, int height)
        {
            var label = result.Lines.FirstOrDefault(l => l.Text.Trim().TrimEnd(':').Equals("MAC address", StringComparison.OrdinalIgnoreCase));
            if (label == null && (result.Lines.Count != 0 || height > 100)) return;
            var bounds = label?.Bounds ?? System.Windows.Rect.Empty;
            int left = bounds.IsEmpty ? 0 : (int)bounds.Right;
            int top = bounds.IsEmpty ? 0 : Math.Max(0, (int)bounds.Top - 7);
            int bottom = bounds.IsEmpty ? height : Math.Min(height, (int)bounds.Bottom + 7);
            var alphabet = Alphabet.Value;
            bool Matches(Glyph g, int x, int y)
            {
                if (x < left || x + g.Width > width) return false;
                for (int i = 0; i < g.Green.Length; i++)
                {
                    int offset = ((y + i / g.Width) * width + x + i % g.Width) * 4;
                    if (Math.Abs(pixels[offset + 1] - g.Green[i]) > (i % g.Width == 0 ? 90 : 45)) return false;
                }
                return true;
            }

            // Anchor on the first separator. Every byte must have exactly two unambiguous glyphs.
            var colon = alphabet.Last();
            for (int y = top; y <= bottom - Height; y++)
            for (int separator = left + 8; separator <= width - 56; separator++)
            {
                if (!Matches(colon, separator, y)) continue;
                for (int start = Math.Max(left, separator - 18); start <= separator - 8; start++)
                {
                    var address = new char[17];
                    int x = start, n = 0;
                    for (; n < address.Length; n++)
                    {
                        if (n == 2 && x != separator) break;
                        Glyph match = null;
                        foreach (var g in alphabet)
                        {
                            if ((n % 3 == 2) != (g == colon) || !Matches(g, x, y)) continue;
                            if (match != null) { match = null; break; }
                            match = g;
                        }
                        if (match == null) break;
                        address[n] = match.Value;
                        x += match.Width;
                    }
                    if (n != address.Length) continue;
                    var rect = new System.Windows.Rect(start, y, x - start, Height);
                    if (result.Words.Any(w => w.Bounds.IntersectsWith(rect))) return;
                    var line = label ?? new OcrLine();
                    if (label == null) result.Lines.Add(line);
                    string text = new string(address);
                    line.Words.Add(new OcrWord(text, rect));
                    line.Text = (line.Text + " " + text).Trim();
                    return;
                }
            }
        }
    }
}
