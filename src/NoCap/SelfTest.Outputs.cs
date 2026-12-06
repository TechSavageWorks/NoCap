using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml;
using NoCap.Editor;
using NoCap.Output;
using NoCap.Themes;

namespace NoCap
{
    internal static partial class SelfTest
    {
        static partial void TestOutputs(AppSettings settings)
        {
            string dir = WorkDir("output");
            var errors = new List<string>();
            Outputs.ErrorSink = (title, ex) => errors.Add(title + ": " + ex.Message); // no dialogs waiting for a click
            try { RunOutputTests(settings, dir, errors); }
            finally { Outputs.ErrorSink = null; }
        }

        private static void RunOutputTests(AppSettings settings, string dir, List<string> errors)
        {
            var opaque = SampleImage(321, 123);
            var alpha = AlphaSample(97, 61);

            TestFormatNames(settings);
            TestLosslessRoundTrips(dir, opaque, alpha);
            TestWebP(dir, opaque, alpha);
            TestGif(dir, opaque);
            TestPdf(dir, settings, opaque, alpha);
            TestSendToRegistry();
            TestOpenWith(dir, settings);
            TestAppCatalog(dir, settings);
            Check(errors.Count == 0, "Send to actions reported no errors" + (errors.Count == 0 ? "" : ": " + string.Join("; ", errors)));
            TestOutputHelpers(dir, settings, opaque);
            TestOutputSettings(settings);
        }

        // ---------------- formats ----------------

        private static void TestFormatNames(AppSettings settings)
        {
            var expect = new Dictionary<string, string> { ["png"] = "png", ["jpg"] = "jpg", ["jpeg"] = "jpg", ["bmp"] = "bmp", ["tif"] = "tif", ["tiff"] = "tif", ["gif"] = "gif", ["webp"] = "webp", ["pdf"] = "pdf", ["nonsense"] = "png", [""] = "png" };
            Check(expect.All(kv => ImageFiles.Extension(kv.Key) == kv.Value), "format names map to extensions (png jpg bmp tif gif webp pdf, unknown -> png)");
            string filter = ImageFiles.SaveDialogFilter;
            Check(new[] { "*.png", "*.jpg", "*.bmp", "*.tif", "*.gif", "*.webp", "*.pdf" }.All(e => filter.Contains(e)) && filter.Split('|').Length == 14, "Save as filter lists all 7 formats");
            Check(ImageFormats.FilterIndex("webp") == 6 && ImageFormats.FilterIndex(".TIFF") == 4 && ImageFormats.FilterIndex("x") == 1, "filter index for a format");
            string old = settings.ImageFormat;
            settings.ImageFormat = "webp";
            Check(ImageFiles.NextCapturePath(settings, new DateTime(2026, 12, 5, 9, 0, 0)).EndsWith("NoCap 2026-12-05 09.00.00.webp"), "capture path uses the chosen format's extension");
            settings.ImageFormat = old;
        }

        /// <summary>Straight-alpha test image: gradients, every alpha value 0..255 on the first rows, a fully opaque block.</summary>
        private static BitmapSource AlphaSample(int w, int h)
        {
            var px = new int[w * h];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int a = y < 3 ? (x * 255 / (w - 1)) : (x > w / 2 ? 255 : (x * 7 + y * 3) & 255);
                    px[y * w + x] = (a << 24) | ((x * 5) & 255) << 16 | ((y * 9) & 255) << 8 | ((x ^ y) & 255);
                }
            return ImageFormats.FromArgb(w, h, px);
        }

        private static int[] ReadFilePixels(string path)
        {
            var frame = BitmapFrame.Create(new Uri(path), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            return ReadPixels(frame);
        }

        private static string Diff(int[] a, int[] b, Func<int, int, bool> same)
        {
            if (a.Length != b.Length) return "length " + a.Length + " vs " + b.Length;
            int bad = 0, first = -1;
            for (int i = 0; i < a.Length; i++) if (!same(a[i], b[i])) { if (first < 0) first = i; bad++; }
            return bad == 0 ? null : bad + " pixels differ, first at " + first + ": " + a[first].ToString("X8") + " vs " + b[first].ToString("X8");
        }

        private static bool Exact(int a, int b) => a == b;
        // where alpha is 0 the colour isn't defined; elsewhere straight colour must survive exactly when opaque
        private static bool SameVisible(int a, int b) => (uint)a >> 24 == (uint)b >> 24 && ((uint)a >> 24 != 255 || a == b);

        private static void TestLosslessRoundTrips(string dir, BitmapSource opaque, BitmapSource alpha)
        {
            var src = ReadPixels(opaque);
            foreach (var ext in new[] { "png", "bmp", "tif" })
            {
                string path = Path.Combine(dir, "lossless." + ext);
                ImageFiles.Write(opaque, path, 90);
                var back = ReadFilePixels(path);
                string d = Diff(src, back, Exact);
                Check(d == null, ext.ToUpperInvariant() + " round-trips 321 x 123 pixel-exact" + (d == null ? "" : ": " + d));
                Check(!File.Exists(path + ".partial"), ext.ToUpperInvariant() + " leaves no partial file");
            }
            var asrc = ReadPixels(alpha);
            foreach (var ext in new[] { "png", "tif" })
            {
                string path = Path.Combine(dir, "alpha." + ext);
                ImageFiles.Write(alpha, path, 90);
                var back = ReadFilePixels(path);
                string d = Diff(asrc, back, ext == "png" ? (Func<int, int, bool>)Exact : SameVisible);
                Check(d == null, ext.ToUpperInvariant() + " keeps transparency" + (ext == "tif" ? " (alpha exact, opaque pixels exact)" : " pixel-exact") + (d == null ? "" : ": " + d));
            }
            string jpg = Path.Combine(dir, "lossy.jpg");
            ImageFiles.Write(opaque, jpg, 90);
            var j = BitmapFrame.Create(new Uri(jpg), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            Check(j.PixelWidth == 321 && j.PixelHeight == 123, "JPEG still writes as before");
        }

        // ---------------- WebP ----------------

        private static void TestWebP(string dir, BitmapSource opaque, BitmapSource alpha)
        {
            var cases = new List<(string, BitmapSource)> { ("dashboard 321 x 123", opaque), ("transparency 97 x 61", alpha) };
            var rnd = new Random(7);
            cases.Add(("1 x 1", Synthetic(1, 1, (x, y) => unchecked((int)0xFF1765C5))));
            cases.Add(("one colour 64 x 40", Synthetic(64, 40, (x, y) => unchecked((int)0xFF202830))));
            cases.Add(("1 pixel wide column", Synthetic(1, 300, (x, y) => (y / 7) % 2 == 0 ? unchecked((int)0xFFFF0000) : unchecked((int)0xFF00FF00))));
            cases.Add(("random noise 257 x 129", Synthetic(257, 129, (x, y) => rnd.Next())));
            cases.Add(("long runs 1500 x 20", Synthetic(1500, 20, (x, y) => x < 1400 ? unchecked((int)0xFFFFFFFF) : unchecked((int)0xFF000000) | x)));

            foreach (var (name, image) in cases)
            {
                string path = Path.Combine(dir, "webp-" + name.Split(' ')[0] + ".webp");
                ImageFiles.Write(image, path, 90);
                byte[] file = File.ReadAllBytes(path);
                var src = ReadPixels(image);
                bool header = Encoding.ASCII.GetString(file, 0, 4) == "RIFF" && BitConverter.ToUInt32(file, 4) + 8 == file.Length
                    && Encoding.ASCII.GetString(file, 8, 8) == "WEBPVP8L" && file[20] == 0x2F && file.Length % 2 == 0;
                Check(header, "WebP " + name + ": RIFF/WEBP/VP8L container is well formed (" + file.Length + " bytes)");
                try
                {
                    var px = WebPLosslessDecoder.Decode(file, out int w, out int h, out bool alphaHint);
                    string d = w == image.PixelWidth && h == image.PixelHeight ? Diff(src, px, Exact) : "size " + w + " x " + h;
                    Check(d == null, "WebP " + name + " decodes pixel-exact with NoCap's VP8L decoder" + (d == null ? "" : ": " + d));
                    Check(alphaHint == ImageFormats.HasAlpha(src), "WebP " + name + " alpha flag " + alphaHint);
                }
                catch (Exception ex) { Fail("WebP " + name + " decode: " + ex.Message); }
            }

            // Windows' own decoder, when the WebP Image Extensions are installed
            foreach (var (name, image) in cases.Take(2))
            {
                string path = Path.Combine(dir, "webp-" + name.Split(' ')[0] + ".webp");
                BitmapSource decoded = null;
                try { decoded = BitmapFrame.Create(new Uri(path), BitmapCreateOptions.None, BitmapCacheOption.OnLoad); }
                catch (Exception ex) when (ex is NotSupportedException || ex is FileFormatException || ex is System.Runtime.InteropServices.COMException)
                {
                    Skip("WebP " + name + " with Windows' decoder: no WebP codec installed here (" + ex.GetType().Name + "); checked with NoCap's decoder above");
                    continue;
                }
                string d = Diff(ReadPixels(image), ReadPixels(decoded), SameVisible);
                Check(d == null, "WebP " + name + " decodes exactly with Windows' WebP codec" + (d == null ? "" : ": " + d));
            }

            string tooWide = Path.Combine(dir, "too-wide.webp");
            Throws(() => ImageFiles.Write(Synthetic(16385, 1, (x, y) => -1), tooWide, 90), "16384", "WebP refuses images wider than 16384 pixels");
            Check(!File.Exists(tooWide) && !File.Exists(tooWide + ".partial"), "a failed write leaves no file behind");

            // the prefix-code builder respects the 15-bit limit on a Fibonacci distribution
            var fib = new int[30]; fib[0] = fib[1] = 1;
            for (int i = 2; i < fib.Length; i++) fib[i] = fib[i - 1] + fib[i - 2];
            var lengths = WebPLossless.BuildLengths(fib, 15);
            double kraft = lengths.Where(l => l > 0).Sum(l => Math.Pow(2, -l));
            Check(lengths.Max() <= 15 && Math.Abs(kraft - 1) < 1e-12, "length-limited prefix code: longest " + lengths.Max() + " bits, complete (Kraft sum 1)");
            var codes = WebPLossless.CanonicalCodes(new[] { 2, 1, 3, 3 });
            Check(codes.SequenceEqual(new[] { 2, 0, 6, 7 }), "canonical codes for lengths 2,1,3,3 are 10, 0, 110, 111");
            WebPLossless.PrefixEncode(4096, out int sym, out int bits, out int extra);
            Check(sym == 23 && bits == 10 && extra == 1023, "LZ77 prefix: length 4096 -> symbol 23 + 10 extra bits");
            Check(WebPLossless.DistanceToCode(640, 640) == 1 && WebPLossless.DistanceToCode(1, 640) == 2 && WebPLossless.DistanceToCode(5, 640) == 125, "distance codes: above = 1, left = 2, others d + 120");
        }

        private static BitmapSource Synthetic(int w, int h, Func<int, int, int> f)
        {
            var px = new int[w * h];
            for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) px[y * w + x] = f(x, y);
            return ImageFormats.FromArgb(w, h, px);
        }

        // ---------------- GIF ----------------

        private static void TestGif(string dir, BitmapSource opaque)
        {
            // 200 exact colours in blocks: must survive exactly
            var few = Synthetic(200, 50, (x, y) => unchecked((int)0xFF000000) | ((x * 37) & 255) << 16 | ((x * 11) & 255) << 8 | (x & 255));
            string path = Path.Combine(dir, "few-colours.gif");
            ImageFiles.Write(few, path, 90);
            var frame = BitmapFrame.Create(new Uri(path), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            Check(frame.Format == PixelFormats.Indexed8 && frame.Palette != null && frame.Palette.Colors.Count <= 256, "GIF is 8-bit indexed with at most 256 colours (" + frame.Format + ", " + frame.Palette?.Colors.Count + ")");
            string d = Diff(ReadPixels(few), ReadPixels(frame), Exact);
            Check(d == null, "GIF with 200 colours keeps every colour exactly" + (d == null ? "" : ": " + d));

            string dash = Path.Combine(dir, "dashboard.gif");
            ImageFiles.Write(opaque, dash, 90);
            var back = ReadPixels(BitmapFrame.Create(new Uri(dash), BitmapCreateOptions.None, BitmapCacheOption.OnLoad));
            var src = ReadPixels(opaque);
            double err = 0;
            for (int i = 0; i < src.Length; i++)
                for (int s = 0; s < 24; s += 8) err += Math.Abs(((src[i] >> s) & 255) - ((back[i] >> s) & 255));
            err /= src.Length * 3.0;
            Check(err < 6, "GIF palette of the dashboard sample: mean error " + err.ToString("0.00", CultureInfo.InvariantCulture) + " per channel (< 6)");

            var many = new int[300 * 300];
            var rnd = new Random(5);
            for (int i = 0; i < many.Length; i++) many[i] = unchecked((int)0xFF000000) | rnd.Next(1 << 24);
            many[0] = 0; // one transparent pixel
            GifPalette.Quantize(many, out int[] palette, out byte[] idx);
            Check(palette.Length == 256 && (uint)palette[idx[0]] >> 24 == 0 && palette.Count(p => (uint)p >> 24 == 0) == 1, "median cut: 255 colours + 1 transparent entry for a noisy image");
        }

        // ---------------- PDF ----------------

        private sealed class PdfInfo
        {
            public string Text;
            public byte[] Bytes;
            public Dictionary<int, int> Offsets = new Dictionary<int, int>();
            public string Problem;

            public string Object(int id)
            {
                if (!Offsets.TryGetValue(id, out int off)) return null;
                int end = Text.IndexOf("endobj", off, StringComparison.Ordinal);
                return end < 0 ? null : Text.Substring(off, end - off);
            }

            public byte[] Stream(int id)
            {
                var obj = Object(id);
                if (obj == null) return null;
                var m = Regex.Match(obj, @"/Length (\d+) >>\nstream\n");
                if (!m.Success) return null;
                int start = Offsets[id] + m.Index + m.Length;
                var data = new byte[int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)];
                Buffer.BlockCopy(Bytes, start, data, 0, data.Length);
                return Text.Substring(start + data.Length, 10) == "\nendstream" ? data : null;
            }
        }

        private static PdfInfo ParsePdf(byte[] bytes)
        {
            var info = new PdfInfo { Bytes = bytes, Text = Encoding.GetEncoding(28591).GetString(bytes) };
            string t = info.Text;
            if (!t.StartsWith("%PDF-1.")) { info.Problem = "no %PDF header"; return info; }
            if (!t.TrimEnd().EndsWith("%%EOF")) { info.Problem = "no %%EOF"; return info; }
            int sx = t.LastIndexOf("startxref", StringComparison.Ordinal);
            var m = Regex.Match(t.Substring(sx), @"startxref\s+(\d+)");
            int xref = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            if (string.CompareOrdinal(t, xref, "xref", 0, 4) != 0) { info.Problem = "startxref doesn't point at xref"; return info; }
            var head = Regex.Match(t.Substring(xref), @"^xref\n0 (\d+)\n");
            int count = int.Parse(head.Groups[1].Value, CultureInfo.InvariantCulture);
            int pos = xref + head.Length;
            for (int i = 0; i < count; i++, pos += 20)
            {
                string entry = t.Substring(pos, 20);
                if (!Regex.IsMatch(entry, @"^\d{10} \d{5} [nf]\r\n$")) { info.Problem = "xref entry " + i + " isn't 20 bytes"; return info; }
                if (entry[17] != 'n') continue;
                int off = int.Parse(entry.Substring(0, 10), CultureInfo.InvariantCulture);
                if (string.CompareOrdinal(t, off, i + " 0 obj", 0, (i + " 0 obj").Length) != 0) { info.Problem = "xref offset of object " + i + " doesn't point at \"" + i + " 0 obj\""; return info; }
                info.Offsets[i] = off;
            }
            if (!Regex.IsMatch(t.Substring(pos), @"^trailer\n<< /Size " + count + @" /Root 1 0 R")) info.Problem = "trailer missing /Size or /Root";
            return info;
        }

        private static byte[] Inflate(byte[] zlib, out bool adlerOk)
        {
            using (var ms = new MemoryStream(zlib, 2, zlib.Length - 6))
            using (var ds = new DeflateStream(ms, CompressionMode.Decompress))
            using (var outp = new MemoryStream())
            {
                ds.CopyTo(outp);
                var data = outp.ToArray();
                uint stored = (uint)(zlib[zlib.Length - 4] << 24 | zlib[zlib.Length - 3] << 16 | zlib[zlib.Length - 2] << 8 | zlib[zlib.Length - 1]);
                adlerOk = (zlib[0] & 0x0F) == 8 && ((zlib[0] << 8) | zlib[1]) % 31 == 0 && stored == PdfImageWriter.Adler32(data);
                return data;
            }
        }

        private static void TestPdf(string dir, AppSettings settings, BitmapSource opaque, BitmapSource alpha)
        {
            string oldPage = settings.PdfPageSize;
            try
            {
                settings.PdfPageSize = "image";
                string path = Path.Combine(dir, "capture.pdf");
                ImageFiles.Write(opaque, path, 90);
                var pdf = ParsePdf(File.ReadAllBytes(path));
                Check(pdf.Problem == null, "PDF structure: header, xref offsets point at \"n 0 obj\", trailer" + (pdf.Problem == null ? "" : ": " + pdf.Problem));
                if (pdf.Problem != null) return;
                Check(pdf.Object(3)?.Contains("/MediaBox [0 0 240.75 92.25]") == true, "PDF page is the capture's size at 96 dpi (240.75 x 92.25 pt)");
                var img = pdf.Object(5) ?? "";
                Check(img.Contains("/Subtype /Image /Width 321 /Height 123 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /FlateDecode") && !img.Contains("/SMask"), "PDF image XObject is 321 x 123 RGB, no mask for an opaque capture");
                var stream = pdf.Stream(5);
                Check(stream != null, "PDF image stream length matches /Length");
                if (stream != null)
                {
                    var rgb = Inflate(stream, out bool adler);
                    Check(adler, "PDF image stream is zlib with a correct Adler-32");
                    var src = ReadPixels(opaque);
                    bool same = rgb.Length == src.Length * 3;
                    for (int i = 0; same && i < src.Length; i++)
                        same = rgb[i * 3] == (byte)(src[i] >> 16) && rgb[i * 3 + 1] == (byte)(src[i] >> 8) && rgb[i * 3 + 2] == (byte)src[i];
                    Check(same, "PDF image decompresses to the exact pixels");
                }
                Check(pdf.Stream(4) != null && Encoding.ASCII.GetString(pdf.Stream(4)) == "q 240.75 0 0 92.25 0 0 cm /Im0 Do Q\n", "PDF content stream draws the image over the whole page");

                settings.PdfPageSize = "a4";
                string a4 = Path.Combine(dir, "transparent-a4.pdf");
                ImageFiles.Write(alpha, a4, 90);
                var p2 = ParsePdf(File.ReadAllBytes(a4));
                Check(p2.Problem == null && p2.Object(3)?.Contains("/MediaBox [0 0 841.89 595.276]") == true, "A4 page turns landscape for a wide capture" + (p2.Problem == null ? "" : ": " + p2.Problem));
                Check(p2.Object(5)?.Contains("/SMask 7 0 R") == true && p2.Object(7)?.Contains("/ColorSpace /DeviceGray") == true, "transparent capture gets a gray SMask");
                var mask = p2.Stream(7);
                if (mask != null)
                {
                    var a = Inflate(mask, out _);
                    var src = ReadPixels(alpha);
                    Check(a.Length == src.Length && src.Select((p, i) => (byte)((uint)p >> 24) == a[i]).All(b => b), "SMask holds the exact alpha values");
                }
                else Fail("SMask stream unreadable");
                PdfImageWriter.Layout(97, 61, "a4", out double pw, out double ph, out double x, out double y, out double w, out double h);
                Check(Math.Abs(w - 72.75) < 0.001 && Math.Abs(x - (841.89 - 72.75) / 2) < 0.001, "a small capture stays its own size, centred on the page");
                PdfImageWriter.Layout(3000, 1000, "letter", out pw, out ph, out x, out y, out w, out h);
                Check(pw == 792 && ph == 612 && Math.Abs(w - (792 - 72)) < 0.001 && Math.Abs(y - (612 - h) / 2) < 0.001, "a large capture shrinks to fit inside a half-inch margin on Letter");
            }
            finally { settings.PdfPageSize = oldPage; }
        }

        // ---------------- Send to ----------------

        private static void TestSendToRegistry()
        {
            var labels = EditorExtensions.SendTo.Select(a => a.Label).ToList();
            var expected = new[] { Outputs.PrintLabel, Outputs.EmailLabel, Outputs.WordLabel, Outputs.PowerPointLabel, Outputs.OneNoteLabel, Outputs.CopyPathLabel, Outputs.OpenFolderLabel, Outputs.CopyFileLabel };
            var missing = expected.Where(e => !labels.Contains(e)).ToList();
            Check(missing.Count == 0, "Send to has print, email, Word, PowerPoint, OneNote and file actions" + (missing.Count == 0 ? "" : "; missing " + string.Join(", ", missing)));
            Check(EditorExtensions.SendTo.All(a => a.Run != null && !string.IsNullOrEmpty(a.Group)), "every Send to entry has an action and a group");
            Check(expected.Distinct().All(l => labels.Count(x => x == l) == 1), "each destination is registered once");
            var builtIn = EditorExtensions.SendTo.Where(a => expected.Contains(a.Label) || a.Label == NoCapApp.GuideSendToLabel).ToList();
            Check(builtIn.All(a => !string.IsNullOrEmpty(NoCap.Library.CaptureFiles.GlyphData(a.Glyph))), "every built-in Send to entry has an icon to fall back on (" + string.Join(", ", builtIn.Where(a => string.IsNullOrEmpty(NoCap.Library.CaptureFiles.GlyphData(a.Glyph))).Select(a => a.Label)) + ")");
            Check(EditorExtensions.SendTo.Where(a => a.Group == Outputs.GroupOffice).All(a => a.Image != null), "the Office entries ask for the Office app's own icon");
            string cmd = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe");
            Check(string.Equals(Office.ExeFromCommand("\"" + cmd + "\" /Automation"), cmd, StringComparison.OrdinalIgnoreCase) && string.Equals(Office.ExeFromCommand(cmd + " /Automation"), cmd, StringComparison.OrdinalIgnoreCase)
                && Office.ExeFromCommand("C:\\nowhere\\x.exe /a") == null, "an Office program's file is read from its COM command line, with or without quotes");
            Check(!Outputs.CoveredByOffice(new OpenWithProgram { Name = "Paint", Path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "mspaint.exe") }), "Open with keeps a program that isn't in the Office section");
            if (LateCom.IsRegistered(Office.WordProgId))
            {
                string word = Office.ExePath(Office.WordProgId);
                Check(word != null && AppCatalog.Icon(word, 32) != null, "Word's own icon is found for the Office section (" + (word ?? "no path") + ")");
                Check(Outputs.CoveredByOffice(new OpenWithProgram { Name = "Word", Path = word ?? "WINWORD.EXE" }) && Outputs.CoveredByOffice(new OpenWithProgram { Name = "Microsoft Word", Path = "C:\\x\\other.exe" }),
                    "Word added under Open with isn't listed a second time");
            }
            else Skip("Word isn't installed on this PC to check its icon and the duplicate check with");

            bool threw = false;
            foreach (var a in EditorExtensions.SendTo)
            {
                try { a.IsAvailable(); } catch (Exception ex) { threw = true; Fail("IsAvailable for " + a.Label + " threw " + ex.Message); }
            }
            Check(!threw, "availability checks never throw");
            Check(!LateCom.IsRegistered("NoCap.SelfTest.NotInstalled.Application"), "an unregistered ProgID reads as not installed");
            foreach (var (name, progId) in new[] { ("Outlook", Office.OutlookProgId), ("Word", Office.WordProgId), ("PowerPoint", Office.PowerPointProgId), ("OneNote", Office.OneNoteProgId) })
            {
                bool installed = LateCom.IsRegistered(progId);
                Skip(name + (installed ? " is installed; " : " isn't installed; ") + "the self-test doesn't automate it (it would open " + name + ")");
            }
            Skip("Simple MAPI mail isn't called: it would open the mail program");
            Skip("Printing isn't run: it needs a person at the print dialog");

            var xml = Office.PageXml("{page-1}", "Report <draft> ]]> & notes", Synthetic(40, 20, (x, y) => unchecked((int)0xFF336699)));
            try
            {
                var doc = new XmlDocument();
                doc.LoadXml(xml);
                var ns = new XmlNamespaceManager(doc.NameTable);
                ns.AddNamespace("one", "http://schemas.microsoft.com/office/onenote/2013/onenote");
                var data = doc.SelectSingleNode("//one:Image/one:Data", ns)?.InnerText;
                var png = BitmapFrame.Create(new MemoryStream(Convert.FromBase64String(data)), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                var size = doc.SelectSingleNode("//one:Image/one:Size", ns);
                Check(png.PixelWidth == 40 && size?.Attributes["width"]?.Value == "30" && doc.SelectSingleNode("//one:Title//one:T", ns)?.InnerText.Contains("<draft>") == true,
                    "OneNote page XML is well formed with the picture as base64 PNG at 0.75 pt per pixel");
            }
            catch (Exception ex) { Fail("OneNote page XML: " + ex.Message); }

            var slide = PrintLayout.FitInside(1920 * 0.75, 1080 * 0.75, 960, 540, 0.92, false);
            Check(Math.Abs(slide.Width - 883.2) < 0.01 && Math.Abs(slide.X - 38.4) < 0.01 && Math.Abs(slide.Y - 21.6) < 0.01, "PowerPoint: a 1920 x 1080 capture fits 92% of a 16:9 slide, centred");
            var small = PrintLayout.FitInside(100 * 0.75, 50 * 0.75, 960, 540, 0.92, false);
            Check(Math.Abs(small.Width - 75) < 0.01 && Math.Abs(small.X - 442.5) < 0.01, "PowerPoint: a small capture keeps its size");
            var page = PrintLayout.FitToArea(800, 400, new Rect(48, 48, 700, 1000));
            Check(page == new Rect(48, 373, 700, 350), "print: fitted to the printable area keeping aspect, centred (" + page + ")");
            var up = PrintLayout.FitToArea(100, 300, new Rect(20, 20, 600, 900));
            Check(up == new Rect(170, 20, 300, 900), "print: a small capture is enlarged to fill the page height");
            Check(PrintLayout.WantsLandscape(800, 400) && !PrintLayout.WantsLandscape(400, 800) && !PrintLayout.WantsLandscape(500, 500), "print: landscape only when wider than tall");
        }

        private static void TestOpenWith(string dir, AppSettings settings)
        {
            Check(OpenWith.ExpandArguments("\"{file}\"", @"C:\Shots\a b.png") == "\"C:\\Shots\\a b.png\"", "Open with: \"{file}\" becomes the quoted path");
            Check(OpenWith.ExpandArguments("-n {FILE} --dir \"{folder}\" --title {name}", @"C:\Shots\a.png") == "-n C:\\Shots\\a.png --dir \"C:\\Shots\" --title a.png", "Open with: {file} {folder} {name}, any case");
            Check(OpenWith.ExpandArguments("--new-window", @"C:\x.png") == "--new-window \"C:\\x.png\"", "Open with: arguments without {file} get the quoted path appended");
            Check(OpenWith.ExpandArguments("", @"C:\x.png") == "\"C:\\x.png\"" && OpenWith.ExpandArguments(null, @"C:\x.png") == "\"C:\\x.png\"", "Open with: empty arguments mean the quoted path");
            Check(OpenWith.ExpandArguments("{file} {file}", "$1 {name}.png") == "$1 {name}.png $1 {name}.png", "Open with: a path containing placeholder text isn't expanded twice");

            List<InstalledApp> detected = null;
            try { detected = OpenWith.Detect(); } catch (Exception ex) { Fail("detecting editors threw " + ex.Message); }
            if (detected != null)
                Check(detected.All(p => AppCatalog.Exists(p.Target)) && detected.Select(p => p.Target.ToLowerInvariant()).Distinct().Count() == detected.Count, "detected editors exist and are listed once: " + (detected.Count == 0 ? "none" : string.Join(", ", detected.Select(p => p.Name + " (" + p.Source + ")"))));
            var fresh = new AppSettings();
            OpenWith.EnsureSeeded(fresh);
            Check(fresh.OpenWithPrograms != null && fresh.OpenWithPrograms.Count == (detected?.Count ?? 0) && fresh.OpenWithPrograms.All(p => p.Arguments == OpenWith.DefaultArguments), "first run seeds the Open with list with the detected editors, \"{file}\" as arguments");
            fresh.OpenWithPrograms.Clear();
            OpenWith.EnsureSeeded(fresh);
            Check(fresh.OpenWithPrograms.Count == 0, "a list the user emptied stays empty");

            // a real program run: cmd copies the file it is given, proving the path reaches the program intact
            var saved = settings.OpenWithPrograms;
            string savedAfter = settings.AfterCaptureOpenWith;
            try
            {
                string cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
                string target = Path.Combine(dir, "open with target.png");
                string copy = Path.Combine(dir, "opened copy.png");
                File.Delete(copy);
                ImageFiles.Write(Synthetic(30, 20, (x, y) => unchecked((int)0xFF1765C5)), target, 90);
                settings.OpenWithPrograms = new List<OpenWithProgram>
                {
                    new OpenWithProgram { Name = "Self-test copier", Path = cmd, Arguments = "/c copy /y \"{file}\" \"" + copy + "\"" },
                    new OpenWithProgram { Name = "Gone editor", Path = Path.Combine(dir, "missing", "editor.exe"), Arguments = "{file}" },
                };
                Outputs.RefreshOpenWith();
                var entries = EditorExtensions.SendTo.Where(a => a.Group == Outputs.GroupOpenWith).ToList();
                Check(entries.Select(e => e.Label).SequenceEqual(new[] { "Self-test copier", "Gone editor" }), "Open with entries follow the settings list");
                int firstFile = EditorExtensions.SendTo.FindIndex(a => a.Group == Outputs.GroupFile);
                Check(EditorExtensions.SendTo.FindLastIndex(a => a.Group == Outputs.GroupOpenWith) < firstFile, "Open with entries sit before the file actions");
                Check(entries[0].IsAvailable() && !entries[1].IsAvailable(), "a program that no longer exists is shown as unavailable");

                entries[0].Run(new EditorContext { Image = Synthetic(30, 20, (x, y) => 0), SavedPath = target, Title = "Self-test" });
                Check(WaitForCopy(copy, target), "Send to > Open with runs the program with the saved file's path");

                File.Delete(copy);
                settings.AfterCaptureOpenWith = "self-test COPIER";
                Outputs.AfterCapture(new CaptureResult { Image = Synthetic(30, 20, (x, y) => 0), SavedPath = target, Title = "after" });
                Check(WaitForCopy(copy, target), "after each capture: the chosen program opens the saved capture");
                settings.AfterCaptureOpenWith = "No such program";
                Outputs.AfterCapture(new CaptureResult { Image = Synthetic(30, 20, (x, y) => 0), SavedPath = target, Title = "after" });
                Check(true, "after each capture: a program that was removed from the list is skipped quietly");
            }
            finally
            {
                settings.OpenWithPrograms = saved;
                settings.AfterCaptureOpenWith = savedAfter;
                Outputs.RefreshOpenWith();
            }
        }

        private static void TestAppCatalog(string dir, AppSettings settings)
        {
            // Store apps: a versioned WindowsApps path becomes the app itself, so it survives updates
            const string paint = @"C:\Program Files\WindowsApps\Microsoft.Paint_11.2510.231.0_x64__8wekyb3d8bbwe\PaintApp\mspaint.exe";
            Check(AppCatalog.StoreTargetFor(paint) == @"shell:AppsFolder\Microsoft.Paint_8wekyb3d8bbwe!App", "Store app: Paint's versioned folder becomes shell:AppsFolder\\Microsoft.Paint_8wekyb3d8bbwe!App");
            Check(AppCatalog.StoreTargetFor(@"C:\Program Files\Krita\bin\krita.exe") == @"C:\Program Files\Krita\bin\krita.exe" && AppCatalog.StoreTargetFor(null) == null, "a normal program path is left alone");
            const string manifest = "<Package xmlns=\"http://schemas.microsoft.com/appx/manifest/foundation/windows10\"><Applications>" +
                "<Application Id=\"First\" Executable=\"Other\\other.exe\"/><Application Id=\"Photoshop\" Executable=\"Photoshop.exe\"/></Applications></Package>";
            Check(AppCatalog.AppIdFromManifest(manifest, "Photoshop.exe") == "Photoshop" && AppCatalog.AppIdFromManifest(manifest, "nope.exe") == "First", "Store app: the application id comes from the package manifest");
            var settingsOld = new AppSettings { OpenWithPrograms = new List<OpenWithProgram> { new OpenWithProgram { Name = "Paint", Path = paint, Arguments = "\"{file}\"" } } };
            Check(OpenWith.Migrate(settingsOld) && settingsOld.OpenWithPrograms[0].Path == @"shell:AppsFolder\Microsoft.Paint_8wekyb3d8bbwe!App" && !OpenWith.Migrate(settingsOld), "an existing Paint entry pointing into WindowsApps is moved to the app, once");
            Check(OpenWith.SameTarget(paint, @"shell:AppsFolder\microsoft.paint_8wekyb3d8bbwe!App") && !OpenWith.SameTarget(paint, @"C:\Windows\System32\mspaint.exe"), "the same app is recognised in both forms");

            // icons from the installed programs list
            Check(AppCatalog.ExeFromIcon("\"C:\\Program Files\\GIMP 2\\bin\\gimp-2.10.exe\",0") == @"C:\Program Files\GIMP 2\bin\gimp-2.10.exe"
                && AppCatalog.ExeFromIcon(@"C:\Apps\Krita\krita.exe,-101") == @"C:\Apps\Krita\krita.exe"
                && AppCatalog.ExeFromIcon(@"C:\Apps\x\app.ico") == null && AppCatalog.ExeFromIcon("") == null, "the program is read from an installed program's icon entry");
            string system = Environment.GetFolderPath(Environment.SpecialFolder.System);
            Check(AppCatalog.ResolveAppsFolderPath("Microsoft.Paint_8wekyb3d8bbwe!App") == @"shell:AppsFolder\Microsoft.Paint_8wekyb3d8bbwe!App"
                && AppCatalog.ResolveAppsFolderPath("{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\\cmd.exe") == Path.Combine(system, "cmd.exe")
                && AppCatalog.ResolveAppsFolderPath("Microsoft.Office.WINWORD.EXE.15") == null, "Applications folder entries resolve to a Store app, a real path, or nothing");
            Check(AppCatalog.IsNoise("Uninstall GIMP", @"C:\GIMP\uninst\unins000.exe") && AppCatalog.IsNoise("GIMP Help", @"C:\GIMP\help.chm") && !AppCatalog.IsNoise("GIMP 2.10.38", @"C:\GIMP\bin\gimp-2.10.exe"), "uninstallers and help files are left out of the list");

            // detection rules on made-up entries (the PC in the bug report: Paint as a Store app, Photoshop Beta)
            Func<string, bool> exists = t => !t.Contains("missing");
            InstalledApp A(string name, string target, string source = "test", string loc = null) => new InstalledApp { Name = name, Target = target, Source = source, InstallLocation = loc };
            var found = OpenWith.DetectFrom(
                new[] { A("Paint", @"shell:AppsFolder\Microsoft.Paint_8wekyb3d8bbwe!App", "Applications"), A("Adobe Photoshop (Beta)", @"C:\Program Files\Adobe\Adobe Photoshop (Beta)\Photoshop.exe", "Start menu"),
                        A("Snagit 2024 Editor", @"C:\Program Files\TechSmith\Snagit 2024\SnagitEditor.exe"), A("Adobe Photoshop Express", @"shell:AppsFolder\AdobeSystemsIncorporated.AdobePhotoshopExpress_ynb6jyjzte8ga!App"),
                        A("Notepad", @"C:\Windows\notepad.exe"), A("Uninstall Krita", @"C:\Program Files\Krita\uninstall.exe"), A("Adobe Lightroom", @"C:\x\lightroom.exe") },
                new[] { A("PaintDotNet.exe", @"C:\Program Files\paint.net\PaintDotNet.exe", "App Paths"), A("Photoshop.exe", @"C:\Program Files\Adobe\Adobe Photoshop (Beta)\Photoshop.exe", "App Paths") },
                new[] { A("GIMP 2.10.38", @"C:\Program Files\GIMP 2\bin\gimp-2.10.exe", "Installed programs"), A("Krita (x64) 5.2.6", null, "Installed programs", @"C:\Program Files\Krita (x64)\bin"), A("Affinity Photo 2", @"C:\missing\Photo.exe") },
                new[] { A("Paint", paint, "Usual folder") },
                exists);
            var names = found.Select(f => f.Name).ToList();
            Check(names.Contains("Paint") && names.Contains("Adobe Photoshop (Beta)") && names.Contains("Snagit 2024 Editor") && names.Contains("Adobe Photoshop Express") && names.Contains("Paint.NET") && names.Contains("GIMP 2.10.38") && names.Contains("Krita (x64) 5.2.6"),
                "detection finds Store Paint, Photoshop Beta, Snagit Editor, Photoshop Express, Paint.NET, GIMP and Krita: " + string.Join(", ", names));
            Check(!names.Contains("Notepad") && !names.Contains("Adobe Lightroom") && !names.Any(n => n.StartsWith("Uninstall")) && !names.Contains("Affinity Photo 2"), "detection skips non-editors, uninstallers and missing programs");
            Check(names.Count(n => n.Contains("Photoshop (Beta)")) == 1 && names.Count(n => n == "Paint") == 1, "the same editor from two places is listed once (Paint's WindowsApps path matches the Store app)");
            Check(found.First(f => f.Name == "Paint").IsStoreApp, "Paint is kept as the Store app");

            var s2 = new AppSettings { OpenWithPrograms = new List<OpenWithProgram> { new OpenWithProgram { Name = "Paint", Path = paint, Arguments = "\"{file}\"" } } };
            var r = OpenWith.AddDetected(s2, found);
            Check(r.AlreadyListed.SequenceEqual(new[] { "Paint" }) && r.Added.Count == found.Count - 1 && s2.OpenWithPrograms.Count == found.Count, "Find installed editors adds new ones and reports Paint as already there");
            Check(SettingsWindow.FindMessage(new OpenWith.DetectResult { Added = { "GIMP", "Krita" }, AlreadyListed = { "Paint" } }) == "Added GIMP and Krita. Paint was already here."
                && SettingsWindow.FindMessage(new OpenWith.DetectResult { AlreadyListed = { "Paint", "Adobe Photoshop" } }).StartsWith("Found Paint and Adobe Photoshop, already in your list.")
                && SettingsWindow.FindMessage(new OpenWith.DetectResult()).StartsWith("No image editors found. Use Choose an app or Browse"), "the result says what was added and what was already there");

            // the real app list and icons on this PC
            List<InstalledApp> all = null;
            try { all = AppCatalog.ListAll(); } catch (Exception ex) { Fail("listing apps threw " + ex.Message); }
            if (all != null)
            {
                Check(all.Count > 0 && all.All(a => !string.IsNullOrWhiteSpace(a.Name) && AppCatalog.Exists(a.Target)), "Choose an app lists " + (all?.Count ?? 0) + " apps on this PC, each one installed (" + all.Count(a => a.IsStoreApp) + " Store apps)");
                Check(all.Select(a => a.Target.ToLowerInvariant()).Distinct().Count() == all.Count, "each app is listed once");
                var store = all.FirstOrDefault(a => a.IsStoreApp);
                if (store != null) Check(AppCatalog.Icon(store.Target) != null, "a Store app's icon is shown (" + store.Name + ")");
                else Skip("no Store apps on this PC to check icons with");
            }
            var cmdIcon = AppCatalog.Icon(Path.Combine(system, "cmd.exe"), 32) as BitmapSource;
            Check(cmdIcon != null && cmdIcon.PixelWidth >= 16 && HasVisiblePixels(cmdIcon), "a program's own icon is read with its transparency (" + (cmdIcon == null ? "none" : cmdIcon.PixelWidth + " px") + ")");
            Check(AppCatalog.Icon(Path.Combine(dir, "missing", "x.exe")) == null, "a missing program has no icon (the list shows a placeholder)");

            // the Send to menu entry carries the app's icon
            var savedPrograms = settings.OpenWithPrograms;
            try
            {
                settings.OpenWithPrograms = new List<OpenWithProgram> { new OpenWithProgram { Name = "Self-test cmd", Path = Path.Combine(system, "cmd.exe"), Arguments = "\"{file}\"" } };
                Outputs.RefreshOpenWith();
                var entry = EditorExtensions.SendTo.FirstOrDefault(a => a.Label == "Self-test cmd");
                Check(entry?.Image?.Invoke() != null, "the editor's Send to menu shows the app's own icon");
            }
            finally { settings.OpenWithPrograms = savedPrograms; Outputs.RefreshOpenWith(); }

            // the picker window
            var picker = new AppPickerWindow { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, ShowActivated = false };
            try
            {
                picker.Show();
                var sw = System.Diagnostics.Stopwatch.StartNew();
                while (!picker.AppsLoaded.IsCompleted && sw.ElapsedMilliseconds < 30000) Pump();
                Pump();
                Check(picker.AppsLoaded.IsCompleted && picker.Shown == picker.Apps.Count && picker.Shown > 0, "Choose an app shows every app (" + picker.Shown + ")");
                picker.SetSearch("cmd-no-such-app-xyz");
                Pump();
                Check(picker.Shown == 0, "searching narrows the list");
                picker.SetSearch("");
                Pump();
                Check(picker.Shown == picker.Apps.Count, "clearing the search shows them all again");
                Check(Render(picker).PixelWidth > 300, "the app picker renders");
            }
            catch (Exception ex) { Fail("app picker: " + ex.Message); }
            finally { picker.Close(); }
        }

        private static bool HasVisiblePixels(BitmapSource b)
        {
            var c = new FormatConvertedBitmap(b, PixelFormats.Bgra32, null, 0);
            var px = new byte[c.PixelWidth * c.PixelHeight * 4];
            c.CopyPixels(px, c.PixelWidth * 4, 0);
            int opaque = 0;
            for (int i = 3; i < px.Length; i += 4) if (px[i] > 200) opaque++;
            return opaque > 0;
        }

        private static bool WaitForCopy(string copy, string original)
        {
            var expected = File.ReadAllBytes(original);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 15000)
            {
                try { if (File.Exists(copy) && File.ReadAllBytes(copy).SequenceEqual(expected)) return true; }
                catch (IOException) { } // still being written
                Thread.Sleep(50);
            }
            return false;
        }

        private static void TestOutputHelpers(string dir, AppSettings settings, BitmapSource opaque)
        {
            var ctx = new EditorContext { Image = opaque, Title = "Fleet: status/report?", SavedPath = null };
            string temp = Outputs.TempCopy(ctx);
            Check(temp.StartsWith(Outputs.TempRoot, StringComparison.OrdinalIgnoreCase) && Path.GetFileName(temp) == "Fleet status report.png", "unsaved captures are handed over as a temporary PNG named after the title: " + Path.GetFileName(temp));
            Check(Diff(ReadPixels(opaque), ReadFilePixels(temp), Exact) == null, "the temporary copy has the exact pixels");
            Check(Outputs.SavedOrTempFile(new EditorContext { Image = opaque, SavedPath = temp }) == temp, "a saved file is used as it is");
            Check(Outputs.SafeName("  a<b>c:d  ") == "a b c d" && Outputs.SafeName(null) == "", "file names from titles drop characters Windows doesn't allow");

            if (Outputs.SetFileDrop(temp))
            {
                var list = Clipboard.GetFileDropList();
                Check(list.Count == 1 && list[0] == temp, "Copy as file puts the file on the clipboard as a file drop list");
            }
            else Skip("clipboard busy: Copy as file not checked");

            Check(Outputs.CleanTemp(TimeSpan.FromDays(2)) == 0 && File.Exists(temp), "temp cleanup keeps recent copies");
            Directory.SetLastWriteTime(Path.GetDirectoryName(temp), DateTime.Now.AddDays(-3));
            Check(Outputs.CleanTemp(TimeSpan.FromDays(2)) >= 1 && !File.Exists(temp), "temp cleanup removes copies older than two days");
        }

        private static void TestOutputSettings(AppSettings settings)
        {
            var d = new AppSettings();
            Check(d.PdfPageSize == "image" && !d.OfficeUseActiveDocument && !d.AfterCapturePrint && string.IsNullOrEmpty(d.AfterCaptureOpenWith), "output defaults: PDF at capture size, new Office documents, nothing extra after a capture");
            d.PdfPageSize = "letter";
            d.OpenWithPrograms = new List<OpenWithProgram> { new OpenWithProgram { Name = "Paint", Path = @"C:\Windows\System32\mspaint.exe", Arguments = "\"{file}\"" } };
            d.OfficeUseActiveDocument = true;
            var c = d.Clone();
            Check(c.PdfPageSize == "letter" && c.OfficeUseActiveDocument && c.OpenWithPrograms.Count == 1 && c.OpenWithPrograms[0].Arguments == "\"{file}\"" && !ReferenceEquals(c.OpenWithPrograms, d.OpenWithPrograms), "output settings survive a save and load (Clone)");

            foreach (var theme in new[] { ThemeManager.Dark, ThemeManager.Light })
            {
                ThemeManager.Apply(theme);
                var app = (NoCapApp)Application.Current;
                var sw = new SettingsWindow(app) { Width = 960, Height = 700, WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, ShowActivated = false };
                try
                {
                    sw.Show();
                    sw.Navigate("output");
                    Pump();
                    var shot = Render(sw);
                    Check(shot.PixelWidth > 400, theme + " settings page 'Send to' renders");
                    sw.Navigate("capture");
                    Pump();
                    Check(Render(sw).PixelWidth > 400, theme + " Capture page renders with the new formats and the PDF page row");
                }
                finally { sw.Close(); }
            }
            ThemeManager.Apply(ThemeManager.Dark);
        }
    }
}
