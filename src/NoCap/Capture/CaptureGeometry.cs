using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using PixelFormat = System.Drawing.Imaging.PixelFormat;
using System.Linq;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NoCap.Capture
{
    /// <summary>Rectangle and pixel helpers for the capture modes. No screen access, so the self-test can check them exactly.</summary>
    internal static class CaptureGeometry
    {
        public static readonly Size[] FixedSizes =
        {
            new Size(640, 480), new Size(800, 600), new Size(1024, 768), new Size(1280, 720),
            new Size(1366, 768), new Size(1600, 900), new Size(1920, 1080),
        };

        /// <summary>
        /// A frame of a fixed size centred on the pointer, moved so it stays on the pointer's monitor. A frame larger
        /// than that monitor stays inside the whole desktop instead, and one larger than the desktop is cut to it.
        /// </summary>
        public static Rectangle ClampFixed(Point cursor, Size size, IList<Rectangle> monitors, Rectangle desktop)
        {
            int w = Math.Max(1, size.Width), h = Math.Max(1, size.Height);
            var r = new Rectangle(cursor.X - w / 2, cursor.Y - h / 2, w, h);
            Rectangle monitor = MonitorFor(cursor, monitors, desktop);
            Rectangle area = (w <= monitor.Width && h <= monitor.Height) ? monitor : desktop;
            if (r.Width > area.Width) { r.X = area.X; r.Width = area.Width; }
            else r.X = Math.Max(area.Left, Math.Min(area.Right - r.Width, r.X));
            if (r.Height > area.Height) { r.Y = area.Y; r.Height = area.Height; }
            else r.Y = Math.Max(area.Top, Math.Min(area.Bottom - r.Height, r.Y));
            return r;
        }

        /// <summary>The monitor holding the point, or the nearest one when the point is in a gap between monitors.</summary>
        public static Rectangle MonitorFor(Point p, IList<Rectangle> monitors, Rectangle fallback)
        {
            if (monitors == null || monitors.Count == 0) return fallback;
            foreach (var m in monitors) if (m.Contains(p)) return m;
            return monitors.OrderBy(m => DistanceSquared(p, m)).First();
        }

        /// <summary>Place the entire lens and its readout beside the pointer on one physical monitor.</summary>
        public static Rectangle PlaceMagnifier(Point pointer, Size natural, Rectangle screen)
        {
            if (natural.Width <= 0 || natural.Height <= 0 || screen.Width <= 0 || screen.Height <= 0) return Rectangle.Empty;
            int margin = Math.Min(4, (Math.Min(screen.Width, screen.Height) - 1) / 2);
            screen.Inflate(-margin, -margin);
            double scale = Math.Min(1, Math.Min((double)screen.Width / natural.Width, (double)screen.Height / natural.Height));
            int w = Math.Max(1, (int)Math.Floor(natural.Width * scale));
            int h = Math.Max(1, (int)Math.Floor(natural.Height * scale));
            int Position(int p, int start, int end, int length)
            {
                const int gap = 24;
                int after = p + gap, before = p - gap - length;
                if (after + length <= end) return Math.Max(start, after);
                if (before >= start) return Math.Min(end - length, before);
                return end - p >= p - start ? end - length : start;
            }
            return new Rectangle(Position(pointer.X, screen.Left, screen.Right, w),
                Position(pointer.Y, screen.Top, screen.Bottom, h), w, h);
        }

        private static long DistanceSquared(Point p, Rectangle r)
        {
            long dx = p.X < r.Left ? r.Left - p.X : p.X >= r.Right ? p.X - r.Right + 1 : 0;
            long dy = p.Y < r.Top ? r.Top - p.Y : p.Y >= r.Bottom ? p.Y - r.Bottom + 1 : 0;
            return dx * dx + dy * dy;
        }

        public static Rectangle Bounding(IEnumerable<Rectangle> rects)
        {
            Rectangle b = Rectangle.Empty;
            foreach (var r in rects)
            {
                if (r.Width <= 0 || r.Height <= 0) continue;
                b = b.IsEmpty ? r : Rectangle.Union(b, r);
            }
            return b;
        }

        /// <summary>
        /// One image of the bounding box of several areas of <paramref name="source"/> (rectangles in its pixel
        /// coordinates). Pixels outside every area are transparent, or white when <paramref name="transparent"/> is false.
        /// </summary>
        public static Bitmap ComposeMulti(Bitmap source, IList<Rectangle> rects, bool transparent)
        {
            var clipped = rects.Select(r => Rectangle.Intersect(r, new Rectangle(0, 0, source.Width, source.Height))).Where(r => r.Width > 0 && r.Height > 0).ToList();
            var bounds = Bounding(clipped);
            if (bounds.IsEmpty) throw new ArgumentException("No area was selected.");
            var src = ReadPixels(source);
            var dst = new int[bounds.Width * bounds.Height];
            int fill = transparent ? 0 : unchecked((int)0xFFFFFFFF);
            if (fill != 0) for (int i = 0; i < dst.Length; i++) dst[i] = fill;
            foreach (var r in clipped)
            {
                for (int y = r.Top; y < r.Bottom; y++)
                    Array.Copy(src, y * source.Width + r.Left, dst, (y - bounds.Top) * bounds.Width + (r.Left - bounds.Left), r.Width);
            }
            return ToBitmap(dst, bounds.Width, bounds.Height);
        }

        /// <summary>The bitmap's pixels as 32-bit ARGB (BGRA in memory), row after row with no padding.</summary>
        public static int[] ReadPixels(Bitmap bmp, Rectangle? area = null)
        {
            var r = area ?? new Rectangle(0, 0, bmp.Width, bmp.Height);
            var data = bmp.LockBits(r, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                var px = new int[r.Width * r.Height];
                for (int y = 0; y < r.Height; y++)
                    System.Runtime.InteropServices.Marshal.Copy(data.Scan0 + y * data.Stride, px, y * r.Width, r.Width);
                return px;
            }
            finally { bmp.UnlockBits(data); }
        }

        public static Bitmap ToBitmap(int[] px, int width, int height)
        {
            var bmp = new Bitmap(width, height, PixelFormat.Format32bppArgb);
            var data = bmp.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                for (int y = 0; y < height; y++)
                    System.Runtime.InteropServices.Marshal.Copy(px, y * width, data.Scan0 + y * data.Stride, width);
            }
            finally { bmp.UnlockBits(data); }
            return bmp;
        }

        /// <summary>A frozen 96 DPI BGRA image (1 pixel = 1 DIP in the editor) that keeps transparency.</summary>
        public static BitmapSource ToBgraSource(int[] px, int width, int height)
        {
            var s = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, px, width * 4);
            s.Freeze();
            return s;
        }

        public static BitmapSource ToBgraSource(Bitmap bmp) => ToBgraSource(ReadPixels(bmp), bmp.Width, bmp.Height);

        /// <summary>Any decoded image as frozen 96 DPI BGRA, so a 300 DPI scan or a 72 DPI web image opens at its real pixel size.</summary>
        public static BitmapSource Normalize(BitmapSource image)
        {
            if (image == null) return null;
            BitmapSource conv = image.Format == PixelFormats.Bgra32 ? image : new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
            int w = conv.PixelWidth, h = conv.PixelHeight;
            var px = new int[w * h];
            conv.CopyPixels(px, w * 4, 0);
            return ToBgraSource(px, w, h);
        }
    }
}
