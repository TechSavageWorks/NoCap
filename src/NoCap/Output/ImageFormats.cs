using System;
using System.IO;
using System.Linq;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NoCap.Output
{
    /// <summary>The file types NoCap saves, and the writers for TIFF, GIF, WebP and PDF (PNG, JPEG and BMP stay in ImageFiles).</summary>
    internal static class ImageFormats
    {
        internal sealed class Format
        {
            public string Key;        // stored in AppSettings.ImageFormat
            public string Extension;  // without the dot
            public string Label;      // Settings list
            public string Filter;     // Save as dialog
        }

        public static readonly Format[] All =
        {
            new Format { Key = "png", Extension = "png", Label = "PNG (sharp, best for screens)", Filter = "PNG image (*.png)|*.png" },
            new Format { Key = "jpg", Extension = "jpg", Label = "JPEG (smaller files)", Filter = "JPEG image (*.jpg)|*.jpg" },
            new Format { Key = "bmp", Extension = "bmp", Label = "BMP (uncompressed)", Filter = "Bitmap (*.bmp)|*.bmp" },
            new Format { Key = "tif", Extension = "tif", Label = "TIFF (lossless, for print and archives)", Filter = "TIFF image (*.tif)|*.tif;*.tiff" },
            new Format { Key = "gif", Extension = "gif", Label = "GIF (256 colours)", Filter = "GIF image (*.gif)|*.gif" },
            new Format { Key = "webp", Extension = "webp", Label = "WebP (lossless, small)", Filter = "WebP image (*.webp)|*.webp" },
            new Format { Key = "pdf", Extension = "pdf", Label = "PDF (one page)", Filter = "PDF document (*.pdf)|*.pdf" },
        };

        /// <summary>Filter string for a Save as dialog, PNG first.</summary>
        public static string SaveDialogFilter => string.Join("|", All.Select(f => f.Filter));

        /// <summary>1-based filter index of a format key or extension, for SaveFileDialog.FilterIndex.</summary>
        public static int FilterIndex(string formatOrExtension)
        {
            string e = (formatOrExtension ?? "").TrimStart('.').ToLowerInvariant();
            if (e == "jpeg") e = "jpg";
            if (e == "tiff") e = "tif";
            for (int i = 0; i < All.Length; i++) if (All[i].Key == e) return i + 1;
            return 1;
        }

        /// <summary>Extension for the added formats (tif, gif, webp, pdf), or null.</summary>
        public static string ExtensionFor(string format)
        {
            switch ((format ?? "").ToLowerInvariant())
            {
                case "tif": case "tiff": return "tif";
                case "gif": return "gif";
                case "webp": return "webp";
                case "pdf": return "pdf";
                default: return null;
            }
        }

        /// <summary>True for the extensions this class writes (".tif", ".tiff", ".gif", ".webp", ".pdf").</summary>
        public static bool Handles(string extension)
        {
            switch ((extension ?? "").ToLowerInvariant())
            {
                case ".tif": case ".tiff": case ".gif": case ".webp": case ".pdf": return true;
                default: return false;
            }
        }

        /// <summary>PDF page size setting ("image", "a4" or "letter"); NoCapApp.InitOutputs points this at the settings.</summary>
        public static Func<string> PdfPageSize { get; set; } = () => PdfImageWriter.PageImage;

        public static void Write(BitmapSource image, string extension, Stream output, string title = null)
        {
            switch (extension.ToLowerInvariant())
            {
                case ".tif": case ".tiff": WriteTiff(image, output); break;
                case ".gif": WriteGif(image, output); break;
                case ".webp":
                {
                    var px = ToArgb(image, out int w, out int h);
                    var bytes = WebPLossless.Encode(w, h, px);
                    output.Write(bytes, 0, bytes.Length);
                    break;
                }
                case ".pdf":
                {
                    var px = ToArgb(image, out int w, out int h);
                    string page = null;
                    try { page = PdfPageSize?.Invoke(); } catch { }
                    var bytes = PdfImageWriter.Write(w, h, px, page, title);
                    output.Write(bytes, 0, bytes.Length);
                    break;
                }
                default: throw new NotSupportedException("NoCap can't write " + extension + " files.");
            }
        }

        private static void WriteTiff(BitmapSource image, Stream output)
        {
            var px = ToArgb(image, out int w, out int h);
            BitmapSource src = HasAlpha(px) ? Convert(image, PixelFormats.Bgra32) : Convert(image, PixelFormats.Bgr24);
            var enc = new TiffBitmapEncoder { Compression = TiffCompressOption.Zip };
            enc.Frames.Add(BitmapFrame.Create(src));
            enc.Save(output);
        }

        private static void WriteGif(BitmapSource image, Stream output)
        {
            var px = ToArgb(image, out int w, out int h);
            GifPalette.Quantize(px, out int[] palette, out byte[] indices);
            var colours = palette.Select(p => Color.FromArgb((byte)((uint)p >> 24), (byte)(p >> 16), (byte)(p >> 8), (byte)p)).ToList();
            var indexed = BitmapSource.Create(w, h, 96, 96, PixelFormats.Indexed8, new BitmapPalette(colours), indices, w);
            indexed.Freeze();
            var enc = new GifBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(indexed));
            enc.Save(output);
        }

        private static BitmapSource Convert(BitmapSource s, PixelFormat f)
        {
            if (s.Format == f) return s;
            var c = new FormatConvertedBitmap(s, f, null, 0);
            c.Freeze();
            return c;
        }

        /// <summary>Straight (not premultiplied) 0xAARRGGBB pixels, row by row.</summary>
        public static int[] ToArgb(BitmapSource image, out int width, out int height)
        {
            width = image.PixelWidth; height = image.PixelHeight;
            var src = Convert(image, PixelFormats.Bgra32);
            var px = new int[width * height];
            src.CopyPixels(px, width * 4, 0);
            return px;
        }

        public static bool HasAlpha(int[] argb)
        {
            foreach (int p in argb) if ((uint)p >> 24 != 0xFF) return true;
            return false;
        }

        /// <summary>A 96 dpi Bgra32 image from 0xAARRGGBB pixels.</summary>
        public static BitmapSource FromArgb(int width, int height, int[] argb)
        {
            var bmp = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, argb, width * 4);
            bmp.Freeze();
            return bmp;
        }
    }
}
