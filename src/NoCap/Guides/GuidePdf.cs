using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NoCap.Guides
{
    /// <summary>
    /// Writes a guide as a PDF without any library: US Letter pages, the standard Helvetica and Courier fonts
    /// (WinAnsi text, so nothing is embedded and every PDF reader has them), pictures as Flate-compressed RGB (the zlib framing of Output/PdfImageWriter, which writes single-picture PDFs) and
    /// page numbers in the footer. Same content and order as the Word export: title, version, summary, a checklist,
    /// then each step with its instructions, command block, engineer note and picture. Characters outside Windows-1252
    /// show as "?" (the standard fonts can't draw them).
    /// </summary>
    internal static class GuidePdf
    {
        private const double PageW = 612, PageH = 792, Margin = 54, Bottom = 64;
        private const double ContentW = PageW - 2 * Margin;
        private const string Regular = "F1", Bold = "F2", Mono = "F3";

        private static readonly Encoding WinAnsi = Encoding.GetEncoding(1252, new EncoderReplacementFallback("?"), new DecoderReplacementFallback("?"));
        private static readonly Regex InlineCode = new Regex("`([^`\\r\\n]+)`", RegexOptions.CultureInvariant);

        // Colours (0-1 RGB): text, muted text, the guide accent, rules, command block, note bar.
        private static readonly double[] Ink = { 0.10, 0.12, 0.16 }, Muted = { 0.32, 0.40, 0.49 }, Line = { 0.83, 0.86, 0.91 },
            CodeFill = { 0.95, 0.96, 0.98 }, NoteFill = { 1.00, 0.97, 0.88 }, NoteBar = { 0.85, 0.62, 0.10 };
        private static double[] Components(Color colour) => new[] { colour.R / 255.0, colour.G / 255.0, colour.B / 255.0 };

        public static void Write(Guide g, GuideVariant v, IList<ExportStep> steps, string path)
        {
            using (var f = File.Create(path)) Write(g, v, steps, f);
        }

        public static void Write(Guide g, GuideVariant v, IList<ExportStep> steps, Stream output)
        {
            var images = new List<PdfImage>();
            var logo = g.Branding?.ReadLogo();
            var logoImage = logo == null ? null : PdfImage.FromBitmap(logo, "BrandLogo", onWhite: true);
            if (logoImage != null) images.Add(logoImage);
            var doc = new Layout(g.Branding, logoImage);

            doc.Text(g.DisplayTitle, Bold, 22, Ink, gapAfter: 4);
            doc.Text(GuideExport.VariantName(v) + "  |  " + (steps.Count == 1 ? "1 step" : steps.Count + " steps"), Regular, 11, Muted, gapAfter: 10);
            foreach (var p in GuideExport.Paragraphs(g.Summary)) doc.Rich(p, 11, Ink, gapAfter: 6);

            if (steps.Count > 0)
            {
                doc.Heading("Checklist", 15);
                foreach (var e in steps)
                    doc.CheckItem(GuideExport.StepHeading(e) + (v == GuideVariant.Engineering && e.Step.EngineerOnly ? " (engineer only)" : ""));
                doc.Heading("Steps", 15);
            }

            foreach (var e in steps)
            {
                var s = e.Step;
                doc.Space(6);
                doc.KeepTogether(70);
                doc.Text(GuideExport.StepHeading(e) + (v == GuideVariant.Engineering && s.EngineerOnly ? "  (engineer only)" : ""), Bold, 13, doc.Accent, gapAfter: 6);
                foreach (var p in GuideExport.Paragraphs(s.Text)) doc.Rich(p, 11, Ink, gapAfter: 6);
                if (s.ShowsCommand(v))
                {
                    doc.KeepTogether(40);
                    doc.Text(s.CommandEngineerOnly ? "Command (engineer only)" : "Command", Bold, 9, Muted, gapAfter: 3);
                    doc.Code(GuideExport.Lines(s.Command).Split('\n'));
                }
                if (s.ShowsNote(v)) doc.Note(GuideExport.Paragraphs(s.EngineerNote));
                if (e.Png != null)
                {
                    var img = PdfImage.FromPng(e.Png, "Im" + (images.Count + 1));
                    if (img != null) { images.Add(img); doc.Image(img); }
                }
            }

            doc.Footers(g.DisplayTitle);
            Serialize(g, doc.Pages, images, output);
        }

        // ============================ layout ============================

        private sealed class Page { public readonly StringBuilder Ops = new StringBuilder(); public readonly HashSet<string> Images = new HashSet<string>(); }

        private sealed class Word { public string Text; public string Font; public double Width; public bool SpaceBefore; }

        private sealed class Layout
        {
            public readonly List<Page> Pages = new List<Page>();
            private Page _page;
            private double _y;
            private readonly GuideBranding _brand;
            private readonly PdfImage _logo;
            private readonly string[] _footer;
            private readonly double _bodyBottom;
            private double _bodyTop;
            public readonly double[] Accent;
            private readonly double[] _secondary;

            public Layout(GuideBranding brand, PdfImage logo)
            {
                _brand = brand; _logo = logo;
                Accent = Components(GuideRender.Opaque(brand?.Accent, GuideRender.Accent));
                _secondary = brand == null ? Line : Components(GuideRender.Opaque(brand.SecondaryHex, GuideRender.Block));
                _footer = BrandLines(brand?.Footer, Regular, 9, ContentW - 100);
                _bodyBottom = Bottom + Math.Max(0, _footer.Length - 1) * 12;
                NewPage();
            }

            private static string[] BrandLines(string value, string font, double size, double width)
            {
                if (string.IsNullOrWhiteSpace(value)) return Array.Empty<string>();
                return Wrap(Words(value.Replace('\r', ' ').Replace('\n', ' '), font, size), size, width)
                    .Take(6).Select(line => string.Join(" ", line.Select(w => w.Text))).ToArray();
            }

            private void NewPage()
            {
                _page = new Page(); Pages.Add(_page);
                double top = PageH - Margin;
                _y = _bodyTop = top;
                if (_logo == null && _brand?.HasHeading != true) return;
                double x = Margin, logoH = 0;
                if (_logo != null)
                {
                    double scale = Math.Min(0.75, Math.Min(100.0 / _logo.Width, 34.0 / _logo.Height));
                    double w = _logo.Width * scale; logoH = _logo.Height * scale;
                    PlaceImage(_logo, x, top - logoH, w, logoH);
                    x += w + 12;
                }
                double available = Margin + ContentW - x;
                foreach (string line in BrandLines(_brand.Company, Bold, 12, available)) { _y -= 15; Show(Bold, 12, Accent, x, _y, line); }
                foreach (string line in BrandLines(_brand.Header, Regular, 9, available)) { _y -= 12; Show(Regular, 9, _secondary, x, _y, line); }
                _y = Math.Min(_y, top - logoH) - 6;
                Rule();
                _bodyTop = _y -= 12;
            }

            private void Need(double h) { if (_y - h < _bodyBottom && _y < _bodyTop - 1) NewPage(); }

            public void KeepTogether(double h) => Need(h);
            public void Space(double h) => _y -= h;

            public void Heading(string text, double size)
            {
                Space(10);
                Need(size * 2.5);
                Text(text, Bold, size, Ink, gapAfter: 4);
                Rule();
                Space(8);
            }

            private void Rule()
            {
                _page.Ops.Append(Rgb(Line, stroke: true)).Append("0.75 w ").Append(N(Margin)).Append(' ').Append(N(_y)).Append(" m ")
                    .Append(N(Margin + ContentW)).Append(' ').Append(N(_y)).Append(" l S\n");
            }

            public void Text(string text, string font, double size, double[] colour, double gapAfter = 0, double indent = 0) =>
                Lines(Wrap(Words(text, font, size), size, ContentW - indent), size, colour, indent, gapAfter);

            /// <summary>A paragraph of lines with `inline code` in Courier.</summary>
            public void Rich(List<string> lines, double size, double[] colour, double gapAfter = 0, double indent = 0, double width = ContentW)
            {
                var all = new List<List<Word>>();
                foreach (var line in lines) all.AddRange(Wrap(RichWords(line, size), size, width - indent));
                Lines(all, size, colour, indent, gapAfter);
            }

            public void CheckItem(string text)
            {
                const double size = 11, box = 8.5;
                var lines = Wrap(Words(text, Regular, size), size, ContentW - 18);
                Need(size * 1.35);
                double top = _y - size;
                _page.Ops.Append(Rgb(Muted, stroke: true)).Append("0.8 w ").Append(N(Margin + 1)).Append(' ').Append(N(top - 1)).Append(' ')
                    .Append(N(box)).Append(' ').Append(N(box)).Append(" re S\n");
                Lines(lines, size, Ink, 18, 3);
            }

            public void Code(string[] lines)
            {
                const double size = 9, pad = 7, lead = size * 1.3;
                int perLine = Math.Max(20, (int)((ContentW - 2 * pad) / (size * 0.6)));
                var wrapped = new List<string>();
                foreach (var l in lines)
                {
                    string rest = l.Replace("\t", "    ");
                    do { wrapped.Add(rest.Length > perLine ? rest.Substring(0, perLine) : rest); rest = rest.Length > perLine ? rest.Substring(perLine) : ""; }
                    while (rest.Length > 0);
                }
                int i = 0;
                while (i < wrapped.Count)
                {
                    Need(lead + 2 * pad);
                    int fit = Math.Max(1, (int)((_y - _bodyBottom - 2 * pad) / lead));
                    var chunk = wrapped.Skip(i).Take(fit).ToList();
                    double h = chunk.Count * lead + 2 * pad;
                    _page.Ops.Append(Rgb(CodeFill, stroke: false)).Append(N(Margin)).Append(' ').Append(N(_y - h)).Append(' ').Append(N(ContentW)).Append(' ').Append(N(h)).Append(" re f\n");
                    _page.Ops.Append(Rgb(Line, stroke: true)).Append("0.5 w ").Append(N(Margin)).Append(' ').Append(N(_y - h)).Append(' ').Append(N(ContentW)).Append(' ').Append(N(h)).Append(" re S\n");
                    double y = _y - pad - size;
                    foreach (var c in chunk)
                    {
                        if (c.Length > 0) Show(Mono, size, Ink, Margin + pad, y, c);
                        y -= lead;
                    }
                    _y -= h;
                    i += chunk.Count;
                    if (i < wrapped.Count) NewPage();
                }
                Space(8);
            }

            public void Note(List<List<string>> paras)
            {
                const double size = 10, pad = 7, bar = 3;
                var lines = new List<List<Word>>();
                for (int i = 0; i < paras.Count; i++)
                {
                    var first = paras[i].ToList();
                    var words = new List<Word>();
                    if (i == 0) words.AddRange(Words("Engineer note:", Bold, size));
                    foreach (var w in RichWordsFromLines(first, size)) words.Add(w);
                    lines.AddRange(Wrap(words, size, ContentW - 2 * pad - bar));
                    if (i < paras.Count - 1) lines.Add(new List<Word>());
                }
                double lead = size * 1.35;
                int at = 0;
                while (at < lines.Count)
                {
                    Need(lead + 2 * pad);
                    int fit = Math.Max(1, (int)((_y - _bodyBottom - 2 * pad) / lead));
                    var chunk = lines.Skip(at).Take(fit).ToList();
                    double h = chunk.Count * lead + 2 * pad;
                    _page.Ops.Append(Rgb(NoteFill, stroke: false)).Append(N(Margin)).Append(' ').Append(N(_y - h)).Append(' ').Append(N(ContentW)).Append(' ').Append(N(h)).Append(" re f\n");
                    _page.Ops.Append(Rgb(NoteBar, stroke: false)).Append(N(Margin)).Append(' ').Append(N(_y - h)).Append(' ').Append(N(bar)).Append(' ').Append(N(h)).Append(" re f\n");
                    _y -= pad;
                    Lines(chunk, size, Ink, pad + bar, 0, allowBreak: false);
                    _y -= pad;
                    at += chunk.Count;
                    if (at < lines.Count) NewPage();
                }
                Space(8);
            }

            public void Image(PdfImage img)
            {
                double maxH = _bodyTop - _bodyBottom - 10;
                double scale = Math.Min(1.0, Math.Min(ContentW / img.Width, maxH / img.Height));
                // screenshots are pixels: 96 per inch, so 0.75 pt per pixel at most (never blown up past 100 %)
                scale = Math.Min(scale, 0.75);
                double w = img.Width * scale, h = img.Height * scale;
                Space(4);
                Need(h + 4);
                double x = Margin, y = _y - h;
                PlaceImage(img, x, y, w, h);
                _page.Ops.Append(Rgb(Line, stroke: true)).Append("0.75 w ").Append(N(x)).Append(' ').Append(N(y)).Append(' ').Append(N(w)).Append(' ').Append(N(h)).Append(" re S\n");
                _y = y - 12;
            }

            private void PlaceImage(PdfImage img, double x, double y, double w, double h)
            {
                _page.Ops.Append("q ").Append(N(w)).Append(" 0 0 ").Append(N(h)).Append(' ').Append(N(x)).Append(' ').Append(N(y)).Append(" cm /").Append(img.Name).Append(" Do Q\n");
                _page.Images.Add(img.Name);
            }

            public void Footers(string title)
            {
                for (int i = 0; i < Pages.Count; i++)
                {
                    var p = Pages[i];
                    string right = "Page " + (i + 1) + " of " + Pages.Count;
                    double rw = Measure(right, Regular, 9);
                    string left = title.Length > 80 ? title.Substring(0, 79) + "…" : title;
                    _page = p;
                    _page.Ops.Append(Rgb(_secondary, stroke: true)).Append("0.5 w ").Append(N(Margin)).Append(' ').Append(N(_bodyBottom - 22)).Append(" m ").Append(N(Margin + ContentW)).Append(' ').Append(N(_bodyBottom - 22)).Append(" l S\n");
                    if (_footer.Length == 0) Show(Regular, 9, Muted, Margin, Bottom - 34, left);
                    else for (int n = 0; n < _footer.Length; n++) Show(Regular, 9, _secondary, Margin, _bodyBottom - 34 - n * 12, _footer[n]);
                    Show(Regular, 9, Muted, Margin + ContentW - rw, Bottom - 34, right);
                }
            }

            private void Lines(List<List<Word>> lines, double size, double[] colour, double indent, double gapAfter, bool allowBreak = true)
            {
                double lead = size * 1.35;
                foreach (var line in lines)
                {
                    if (allowBreak) Need(lead);
                    double baseline = _y - size;
                    double x = Margin + indent;
                    // one Tj per run of words in the same font
                    int i = 0;
                    while (i < line.Count)
                    {
                        string font = line[i].Font;
                        if (i > 0 && line[i].SpaceBefore) x += Measure(" ", font, size);
                        double start = x;
                        var sb = new StringBuilder(line[i].Text);
                        x += line[i].Width;
                        i++;
                        while (i < line.Count && line[i].Font == font)
                        {
                            if (line[i].SpaceBefore) { sb.Append(' '); x += Measure(" ", font, size); }
                            sb.Append(line[i].Text);
                            x += line[i].Width;
                            i++;
                        }
                        Show(font, size, colour, start, baseline, sb.ToString());
                    }
                    _y -= lead;
                }
                _y -= gapAfter;
            }

            private void Show(string font, double size, double[] colour, double x, double y, string text)
            {
                _page.Ops.Append("BT ").Append(Rgb(colour, stroke: false)).Append('/').Append(font).Append(' ').Append(N(size)).Append(" Tf ")
                    .Append(N(x)).Append(' ').Append(N(y)).Append(" Td ").Append(PdfString(text)).Append(" Tj ET\n");
            }
        }

        // ============================ words and wrapping ============================

        private static List<Word> Words(string text, string font, double size)
        {
            var list = new List<Word>();
            foreach (var w in (text ?? "").Replace("\t", " ").Split(' '))
                if (w.Length > 0) list.Add(new Word { Text = w, Font = font, Width = Measure(w, font, size), SpaceBefore = true });
            return list;
        }

        private static List<Word> RichWords(string line, double size)
        {
            line = line ?? "";
            var list = new List<Word>();
            int at = 0;
            void Plain(string text, int from)
            {
                var words = Words(text, Regular, size);
                // text glued to the end of a code span (a comma or full stop) stays glued
                if (words.Count > 0 && from > 0 && from < line.Length && !char.IsWhiteSpace(line[from])) words[0].SpaceBefore = false;
                list.AddRange(words);
            }
            foreach (Match m in InlineCode.Matches(line))
            {
                Plain(line.Substring(at, m.Index - at), at);
                var code = Words(m.Groups[1].Value, Mono, size);
                if (code.Count > 0) code[0].SpaceBefore = m.Index == 0 || char.IsWhiteSpace(line[m.Index - 1]);
                list.AddRange(code);
                at = m.Index + m.Length;
            }
            Plain(line.Substring(at), at);
            return list;
        }

        private static IEnumerable<Word> RichWordsFromLines(List<string> lines, double size) => lines.SelectMany(l => RichWords(l, size));

        private static List<List<Word>> Wrap(List<Word> words, double size, double width)
        {
            var lines = new List<List<Word>>();
            var cur = new List<Word>();
            double x = 0;
            foreach (var w0 in words)
            {
                foreach (var w in Split(w0, size, width))
                {
                    double space = cur.Count > 0 && w.SpaceBefore ? Measure(" ", w.Font, size) : 0;
                    if (cur.Count > 0 && x + space + w.Width > width) { lines.Add(cur); cur = new List<Word>(); x = 0; space = 0; }
                    cur.Add(w);
                    x += space + w.Width;
                }
            }
            if (cur.Count > 0 || lines.Count == 0) lines.Add(cur);
            return lines;
        }

        /// <summary>A word wider than the line (a long path or URL) is cut into pieces that fit.</summary>
        private static IEnumerable<Word> Split(Word w, double size, double width)
        {
            if (w.Width <= width) { yield return w; yield break; }
            var piece = new StringBuilder();
            bool first = true;
            foreach (char c in w.Text)
            {
                if (piece.Length > 0 && Measure(piece.ToString() + c, w.Font, size) > width)
                {
                    yield return new Word { Text = piece.ToString(), Font = w.Font, Width = Measure(piece.ToString(), w.Font, size), SpaceBefore = first && w.SpaceBefore };
                    piece.Clear(); first = false;
                }
                piece.Append(c);
            }
            if (piece.Length > 0) yield return new Word { Text = piece.ToString(), Font = w.Font, Width = Measure(piece.ToString(), w.Font, size), SpaceBefore = first && w.SpaceBefore };
        }

        // Helvetica and Helvetica-Bold advance widths (1/1000 em) for 32-126, from the standard font metrics.
        private static readonly short[] HelvW =
        {
            278,278,355,556,556,889,667,191,333,333,389,584,278,333,278,278,556,556,556,556,556,556,556,556,556,556,278,278,584,584,584,556,
            1015,667,667,722,722,667,611,778,722,278,500,667,556,833,722,778,667,778,722,667,611,722,667,944,667,667,611,278,278,278,469,556,
            333,556,556,500,556,556,278,556,556,222,222,500,222,833,556,556,556,556,333,500,278,556,500,722,500,500,500,334,260,334,584,
        };
        private static readonly short[] HelvBoldW =
        {
            278,333,474,556,556,889,722,238,333,333,389,584,278,333,278,278,556,556,556,556,556,556,556,556,556,556,333,333,584,584,584,611,
            975,722,722,722,722,667,611,778,722,278,556,722,611,833,722,778,667,778,722,667,611,722,667,944,667,667,611,333,278,333,584,556,
            333,556,611,556,611,556,333,611,611,278,278,556,278,889,611,611,611,611,389,556,333,611,556,778,556,556,500,389,280,389,584,
        };

        internal static double Measure(string text, string font, double size)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            if (font == Mono) return WinAnsi.GetByteCount(text) * 600 * size / 1000;
            var table = font == Bold ? HelvBoldW : HelvW;
            int other = font == Bold ? 611 : 556;
            double units = 0;
            foreach (byte b in WinAnsi.GetBytes(text)) units += b >= 32 && b <= 126 ? table[b - 32] : other;
            return units * size / 1000;
        }

        // ============================ PDF objects ============================

        private static string N(double d) => Math.Round(d, 2).ToString("0.##", CultureInfo.InvariantCulture);

        private static string Rgb(double[] c, bool stroke) => N(c[0]) + " " + N(c[1]) + " " + N(c[2]) + (stroke ? " RG " : " rg ");

        /// <summary>A PDF literal string in WinAnsi: ( ) \ escaped, bytes above 126 as octal.</summary>
        internal static string PdfString(string text)
        {
            var sb = new StringBuilder("(");
            foreach (byte b in WinAnsi.GetBytes(text ?? ""))
            {
                if (b == '(' || b == ')' || b == '\\') sb.Append('\\').Append((char)b);
                else if (b < 32 || b > 126) sb.Append('\\').Append(Convert.ToString(b, 8).PadLeft(3, '0'));
                else sb.Append((char)b);
            }
            return sb.Append(')').ToString();
        }

        internal sealed class PdfImage
        {
            public string Name;
            public int Width, Height;
            public byte[] Data;   // zlib (FlateDecode) RGB

            public static PdfImage FromPng(byte[] png, string name)
            {
                try
                {
                    BitmapSource src;
                    using (var ms = new MemoryStream(png)) src = BitmapFrame.Create(ms, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                    return FromBitmap(src, name, onWhite: false);
                }
                catch (Exception ex) { Log.Warn("PDF picture skipped: " + ex.Message); return null; }
            }

            public static PdfImage FromBitmap(BitmapSource src, string name, bool onWhite)
            {
                int w = src.PixelWidth, h = src.PixelHeight, stride = w * 3;
                if (onWhite)
                {
                    var visual = new DrawingVisual();
                    var rect = new Rect(0, 0, w, h);
                    using (var dc = visual.RenderOpen()) { dc.DrawRectangle(Brushes.White, null, rect); dc.DrawImage(src, rect); }
                    var flat = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
                    flat.Render(visual);
                    src = flat;
                }
                var bgr = new FormatConvertedBitmap(src, PixelFormats.Bgr24, null, 0);
                var px = new byte[stride * h];
                bgr.CopyPixels(px, stride, 0);
                for (int i = 0; i < px.Length; i += 3) { byte t = px[i]; px[i] = px[i + 2]; px[i + 2] = t; }
                return new PdfImage { Name = name, Width = w, Height = h, Data = Output.PdfImageWriter.Zlib(px) };
            }
        }

        private static void Serialize(Guide g, List<Page> pages, List<PdfImage> images, Stream output)
        {
            var offsets = new List<long>();
            var w = new BinaryWriter(output, Encoding.ASCII, leaveOpen: true);
            long pos = 0;
            void Raw(byte[] bytes) { w.Write(bytes); pos += bytes.Length; }
            void Str(string s) => Raw(Encoding.ASCII.GetBytes(s));
            // object numbers: 1 catalog, 2 pages, 3-5 fonts, 6 info, then images, then each page and its content
            int imageBase = 7, pageBase = imageBase + images.Count;
            int count = pageBase + pages.Count * 2 - 1;
            void Obj(int n, string body) { while (offsets.Count < n) offsets.Add(0); offsets[n - 1] = pos; Str(n + " 0 obj\n" + body + "\nendobj\n"); }

            Raw(new byte[] { (byte)'%', (byte)'P', (byte)'D', (byte)'F', (byte)'-', (byte)'1', (byte)'.', (byte)'4', 10, (byte)'%', 0xE2, 0xE3, 0xCF, 0xD3, 10 });
            Obj(1, "<< /Type /Catalog /Pages 2 0 R >>");
            var kids = string.Join(" ", Enumerable.Range(0, pages.Count).Select(i => (pageBase + i * 2) + " 0 R"));
            Obj(2, "<< /Type /Pages /Count " + pages.Count + " /Kids [" + kids + "] >>");
            Obj(3, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");
            Obj(4, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold /Encoding /WinAnsiEncoding >>");
            Obj(5, "<< /Type /Font /Subtype /Type1 /BaseFont /Courier /Encoding /WinAnsiEncoding >>");
            string version = (typeof(GuidePdf).Assembly.GetName().Version ?? new Version(0, 0)).ToString(3);
            Obj(6, "<< /Title " + PdfString(g.DisplayTitle) + " /Creator (NoCap " + version + ") /Producer (NoCap) /CreationDate (D:" + DateTime.UtcNow.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) + "Z) >>");
            for (int i = 0; i < images.Count; i++)
            {
                var im = images[i];
                while (offsets.Count < imageBase + i) offsets.Add(0);
                offsets[imageBase + i - 1] = pos;
                Str((imageBase + i) + " 0 obj\n<< /Type /XObject /Subtype /Image /Width " + im.Width + " /Height " + im.Height +
                    " /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /FlateDecode /Length " + im.Data.Length + " >>\nstream\n");
                Raw(im.Data);
                Str("\nendstream\nendobj\n");
            }
            for (int i = 0; i < pages.Count; i++)
            {
                int pn = pageBase + i * 2, cn = pn + 1;
                var xo = string.Join(" ", pages[i].Images.Select(name => "/" + name + " " + (imageBase + images.FindIndex(x => x.Name == name)) + " 0 R"));
                Obj(pn, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 " + N(PageW) + " " + N(PageH) + "] /Contents " + cn + " 0 R /Resources << /Font << /F1 3 0 R /F2 4 0 R /F3 5 0 R >>" +
                        (xo.Length > 0 ? " /XObject << " + xo + " >>" : "") + " >> >>");
                var content = Encoding.ASCII.GetBytes(pages[i].Ops.ToString());
                while (offsets.Count < cn) offsets.Add(0);
                offsets[cn - 1] = pos;
                Str(cn + " 0 obj\n<< /Length " + content.Length + " >>\nstream\n");
                Raw(content);
                Str("\nendstream\nendobj\n");
            }
            long xref = pos;
            var x = new StringBuilder("xref\n0 " + (count + 1) + "\n0000000000 65535 f \n");
            for (int i = 0; i < count; i++) x.Append(offsets[i].ToString("0000000000", CultureInfo.InvariantCulture)).Append(" 00000 n \n");
            x.Append("trailer\n<< /Size " + (count + 1) + " /Root 1 0 R /Info 6 0 R >>\nstartxref\n" + xref + "\n%%EOF\n");
            Str(x.ToString());
            w.Flush();
        }
    }
}
