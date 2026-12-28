using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace NoCap
{
    internal static class ImageFiles
    {
        public static string DefaultName(string ext) => "NoCap " + DateTime.Now.ToString("yyyy-MM-dd HH.mm.ss") + "." + ext;

        public const string DefaultNamePattern = "{source} {date} {time}";
        public const string ClassicNamePattern = "NoCap {date} {time}";

        /// <summary>
        /// A file name from the pattern: {source} (remote host, else the app), {host}, {app}, {title}, {mode}, {date}, {time}.
        /// Empty parts drop out, so "{source} {date} {time}" falls back to "NoCap 2026-12-05 13.45.10".
        /// </summary>
        public static string NameFromPattern(string pattern, NoCap.Capture.CaptureInfo info, DateTime now)
        {
            pattern = string.IsNullOrWhiteSpace(pattern) ? DefaultNamePattern : pattern;
            string Clean(string v, int max)
            {
                if (string.IsNullOrWhiteSpace(v)) return "";
                var chars = v.Trim().Select(c => Path.GetInvalidFileNameChars().Contains(c) || char.IsControl(c) ? ' ' : c).ToArray();
                var t = System.Text.RegularExpressions.Regex.Replace(new string(chars), @"\s+", " ").Trim().TrimEnd('.');
                return t.Length > max ? t.Substring(0, max).Trim() : t;
            }
            string source = Clean(info?.Source, 50);
            string name = pattern
                .Replace("{source}", source.Length > 0 ? source : "NoCap")
                .Replace("{host}", Clean(info?.Host, 50))
                .Replace("{app}", Clean(info?.AppName, 50))
                .Replace("{title}", Clean(info?.WindowTitle, 60))
                .Replace("{mode}", Clean(info?.Mode, 20))
                .Replace("{date}", now.ToString("yyyy-MM-dd"))
                .Replace("{time}", now.ToString("HH.mm.ss"));
            name = Clean(name, 150);
            name = System.Text.RegularExpressions.Regex.Replace(name, @"^[\s\-_]+|[\s\-_]+$", "");
            return name.Length > 0 ? name : "NoCap " + now.ToString("yyyy-MM-dd HH.mm.ss");
        }

        /// <summary>Pictures\NoCap\yyyy-MM\OFFICE-DC1 2026-12-05 13.45.10.png, never overwriting an existing file.</summary>
        public static string NextCapturePath(AppSettings s, DateTime now, NoCap.Capture.CaptureInfo info = null)
            => NextCapturePath(s.EffectiveCaptureFolder, s.MonthlySubfolders, s.ImageFormat, s.FileNamePattern, now, info);

        internal static string NextCapturePath(string folder, bool monthly, string format, string pattern, DateTime now, NoCap.Capture.CaptureInfo info)
        {
            if (monthly) folder = Path.Combine(folder, now.ToString("yyyy-MM"));
            Directory.CreateDirectory(folder);
            string ext = Extension(format);
            string stem = NameFromPattern(pattern, info, now);
            string path = Path.Combine(folder, stem + "." + ext);
            for (int i = 2; File.Exists(path); i++) path = Path.Combine(folder, stem + " (" + i + ")." + ext);
            return path;
        }

        public static string Extension(string format)
        {
            switch ((format ?? "png").ToLowerInvariant())
            {
                case "jpg": case "jpeg": return "jpg";
                case "bmp": return "bmp";
                default: return Output.ImageFormats.ExtensionFor(format) ?? "png"; // tif, gif, webp, pdf (Output area)
            }
        }

        /// <summary>Save as dialog filter for every format NoCap writes.</summary>
        public static string SaveDialogFilter => Output.ImageFormats.SaveDialogFilter;

        public static void Write(BitmapSource image, string path, int jpegQuality, string formatPath = null)
        {
            string ext = Path.GetExtension(formatPath ?? path);
            if (Output.ImageFormats.Handles(ext)) // TIFF, GIF, WebP and PDF (Output area)
            {
                WriteAtomic(path, fs => Output.ImageFormats.Write(image, ext, fs, Path.GetFileNameWithoutExtension(formatPath ?? path)));
                return;
            }
            BitmapEncoder encoder;
            switch (ext.ToLowerInvariant())
            {
                case ".jpg": case ".jpeg": encoder = new JpegBitmapEncoder { QualityLevel = Math.Max(10, Math.Min(100, jpegQuality)) }; image = Opaque(image); break;
                case ".bmp": encoder = new BmpBitmapEncoder(); image = Opaque(image); break;
                default: encoder = new PngBitmapEncoder(); break;
            }
            encoder.Frames.Add(BitmapFrame.Create(image));
            WriteAtomic(path, fs => encoder.Save(fs));
        }

        private static void WriteAtomic(string path, Action<Stream> write)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temp = path + ".partial";
            try
            {
                using (var fs = File.Create(temp)) write(fs);
            }
            catch
            {
                try { File.Delete(temp); } catch { }
                throw;
            }
            if (File.Exists(path)) File.Delete(path);
            File.Move(temp, path);
        }

        private static BitmapSource Opaque(BitmapSource s)
        {
            var f = new FormatConvertedBitmap(s, System.Windows.Media.PixelFormats.Bgr24, null, 0);
            f.Freeze();
            return f;
        }

        public static BitmapSource ToBitmapSource(Bitmap bitmap)
        {
            // Desktop captures are already opaque 32-bit pixels. Keep the exact channel
            // values and physical dimensions without a device-dependent HBITMAP round trip.
            if (bitmap.PixelFormat == System.Drawing.Imaging.PixelFormat.Format32bppArgb ||
                bitmap.PixelFormat == System.Drawing.Imaging.PixelFormat.Format32bppRgb)
            {
                var pixels = Capture.CaptureGeometry.ReadPixels(bitmap);
                var raw = BitmapSource.Create(bitmap.Width, bitmap.Height, 96, 96,
                    System.Windows.Media.PixelFormats.Bgr32, null, pixels, checked(bitmap.Width * 4));
                raw.Freeze();
                return raw;
            }
            IntPtr h = bitmap.GetHbitmap();
            try
            {
                var src = Imaging.CreateBitmapSourceFromHBitmap(h, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                // copy into a 96 DPI BGRA buffer so 1 pixel = 1 DIP everywhere in the editor
                var wb = new WriteableBitmap(src.PixelWidth, src.PixelHeight, 96, 96, System.Windows.Media.PixelFormats.Bgr32, null);
                var conv = new FormatConvertedBitmap(src, System.Windows.Media.PixelFormats.Bgr32, null, 0);
                int stride = src.PixelWidth * 4;
                var buf = new byte[stride * src.PixelHeight];
                conv.CopyPixels(buf, stride, 0);
                wb.WritePixels(new Int32Rect(0, 0, src.PixelWidth, src.PixelHeight), buf, stride, 0);
                wb.Freeze();
                return wb;
            }
            finally { Native.DeleteObject(h); }
        }
    }
}
