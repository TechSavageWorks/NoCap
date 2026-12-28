using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace NoCap.Output
{
    /// <summary>
    /// Minimal PDF 1.4 writer: one page holding the image as a FlateDecode RGB XObject (with a gray SMask
    /// when the image has transparency). The page is the image's size at 96 dpi, or A4 / Letter with the
    /// image centred and shrunk to fit inside a margin.
    /// </summary>
    internal static class PdfImageWriter
    {
        public const string PageImage = "image", PageA4 = "a4", PageLetter = "letter";
        public const double A4Width = 595.276, A4Height = 841.89, LetterWidth = 612, LetterHeight = 792, Margin = 36;

        /// <summary>Page size and where the image goes on it, in points (origin bottom-left).</summary>
        public static void Layout(int width, int height, string pageSize, out double pageW, out double pageH, out double x, out double y, out double w, out double h)
        {
            double iw = width * 72.0 / 96.0, ih = height * 72.0 / 96.0;
            string p = (pageSize ?? PageImage).ToLowerInvariant();
            if (p != PageA4 && p != PageLetter)
            {
                pageW = iw; pageH = ih; x = 0; y = 0; w = iw; h = ih;
                return;
            }
            double a = p == PageA4 ? A4Width : LetterWidth, b = p == PageA4 ? A4Height : LetterHeight;
            bool landscape = width > height;
            pageW = landscape ? b : a;
            pageH = landscape ? a : b;
            double scale = Math.Min(1.0, Math.Min((pageW - 2 * Margin) / iw, (pageH - 2 * Margin) / ih));
            w = iw * scale; h = ih * scale;
            x = (pageW - w) / 2; y = (pageH - h) / 2;
        }

        public static byte[] Write(int width, int height, int[] argb, string pageSize, string title = null)
        {
            if (width < 1 || height < 1) throw new ArgumentException("The image is empty.");
            int n = width * height;
            var rgb = new byte[n * 3];
            var alpha = new byte[n];
            bool hasAlpha = false;
            for (int i = 0; i < n; i++)
            {
                int p = argb[i];
                rgb[i * 3] = (byte)(p >> 16);
                rgb[i * 3 + 1] = (byte)(p >> 8);
                rgb[i * 3 + 2] = (byte)p;
                alpha[i] = (byte)((uint)p >> 24);
                if (alpha[i] != 255) hasAlpha = true;
            }

            Layout(width, height, pageSize, out double pw, out double ph, out double x, out double y, out double w, out double h);

            var objects = new List<byte[]>();
            // 1 catalog, 2 pages, 3 page, 4 contents, 5 image, 6 info, 7 smask (optional)
            int smaskId = 7;
            objects.Add(Latin("<< /Type /Catalog /Pages 2 0 R >>"));
            objects.Add(Latin("<< /Type /Pages /Kids [3 0 R] /Count 1 >>"));
            objects.Add(Latin("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 " + Num(pw) + " " + Num(ph) + "] /Resources << /XObject << /Im0 5 0 R >> /ProcSet [/PDF /ImageC] >> /Contents 4 0 R >>"));
            objects.Add(Stream("", Latin("q " + Num(w) + " 0 0 " + Num(h) + " " + Num(x) + " " + Num(y) + " cm /Im0 Do Q\n")));
            objects.Add(Stream("/Type /XObject /Subtype /Image /Width " + width + " /Height " + height + " /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /FlateDecode" + (hasAlpha ? " /SMask " + smaskId + " 0 R" : ""), Zlib(rgb)));
            objects.Add(Latin("<< /Producer (NoCap " + PdfString(AppVersion()) + ") /Title (" + PdfString(title ?? "Capture") + ") /CreationDate (D:" + DateTime.Now.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) + ") >>"));
            if (hasAlpha)
                objects.Add(Stream("/Type /XObject /Subtype /Image /Width " + width + " /Height " + height + " /ColorSpace /DeviceGray /BitsPerComponent 8 /Filter /FlateDecode", Zlib(alpha)));

            using (var ms = new MemoryStream())
            {
                Put(ms, Latin("%PDF-1.4\n%"));
                Put(ms, new byte[] { 0xE2, 0xE3, 0xCF, 0xD3, (byte)'\n' }); // binary marker
                var offsets = new long[objects.Count + 1];
                for (int i = 0; i < objects.Count; i++)
                {
                    offsets[i + 1] = ms.Position;
                    Put(ms, Latin((i + 1) + " 0 obj\n"));
                    Put(ms, objects[i]);
                    Put(ms, Latin("\nendobj\n"));
                }
                long xref = ms.Position;
                var sb = new StringBuilder();
                sb.Append("xref\n0 ").Append(objects.Count + 1).Append('\n');
                sb.Append("0000000000 65535 f\r\n");
                for (int i = 1; i <= objects.Count; i++) sb.Append(offsets[i].ToString("D10", CultureInfo.InvariantCulture)).Append(" 00000 n\r\n");
                sb.Append("trailer\n<< /Size ").Append(objects.Count + 1).Append(" /Root 1 0 R /Info 6 0 R >>\nstartxref\n").Append(xref).Append("\n%%EOF\n");
                Put(ms, Latin(sb.ToString()));
                return ms.ToArray();
            }
        }

        private static string AppVersion()
        {
            try { return AppPaths.CurrentVersionText; } catch { return ""; }
        }

        private static byte[] Stream(string dict, byte[] data)
        {
            using (var ms = new MemoryStream(data.Length + 128))
            {
                Put(ms, Latin("<< " + (dict.Length > 0 ? dict + " " : "") + "/Length " + data.Length + " >>\nstream\n"));
                Put(ms, data);
                Put(ms, Latin("\nendstream"));
                return ms.ToArray();
            }
        }

        /// <summary>zlib (RFC 1950) wrapper around raw deflate: header, data, Adler-32.</summary>
        internal static byte[] Zlib(byte[] data)
        {
            using (var ms = new MemoryStream(data.Length / 2 + 64))
            {
                ms.WriteByte(0x78); ms.WriteByte(0x9C);
                using (var ds = new DeflateStream(ms, CompressionLevel.Optimal, true)) ds.Write(data, 0, data.Length);
                uint ad = Adler32(data);
                ms.WriteByte((byte)(ad >> 24)); ms.WriteByte((byte)(ad >> 16)); ms.WriteByte((byte)(ad >> 8)); ms.WriteByte((byte)ad);
                return ms.ToArray();
            }
        }

        internal static uint Adler32(byte[] data)
        {
            uint a = 1, b = 0;
            int i = 0;
            while (i < data.Length)
            {
                int end = Math.Min(data.Length, i + 5552);
                for (; i < end; i++) { a += data[i]; b += a; }
                a %= 65521; b %= 65521;
            }
            return (b << 16) | a;
        }

        internal static string Num(double v) => Math.Round(v, 3).ToString("0.###", CultureInfo.InvariantCulture);

        private static string PdfString(string s)
        {
            var sb = new StringBuilder();
            foreach (char c in s ?? "")
            {
                if (c == '(' || c == ')' || c == '\\') sb.Append('\\').Append(c);
                else if (c >= 32 && c < 127) sb.Append(c);
                else sb.Append('?');
            }
            return sb.ToString();
        }

        private static byte[] Latin(string s)
        {
            var b = new byte[s.Length];
            for (int i = 0; i < s.Length; i++) b[i] = (byte)s[i];
            return b;
        }

        private static void Put(Stream s, byte[] b) => s.Write(b, 0, b.Length);
    }
}
