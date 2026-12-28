using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NoCap.Editor;

namespace NoCap.Guides
{
    /// <summary>Draws a step's picture for export: hidden areas blocked out and each click marker with the step's number.</summary>
    internal static class GuideRender
    {
        public static readonly Color Accent = Color.FromRgb(0x17, 0x65, 0xC5);
        public static readonly Color Block = Color.FromRgb(0x19, 0x23, 0x34);

        /// <summary>Marker size for an image: about 1/30 of the shorter side, 14 to 40 px.</summary>
        public static double MarkerRadius(int width, int height) => Math.Max(14, Math.Min(40, Math.Min(width, height) / 30.0));

        public static BitmapSource Render(BitmapSource image, GuideStep step, int number)
        {
            int w = image.PixelWidth, h = image.PixelHeight;
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawImage(image, new Rect(0, 0, w, h));
                DrawMarks(dc, step, number, image);
            }
            var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            rtb.Freeze();
            return rtb;
        }

        public static Color Opaque(string value, Color fallback)
        {
            var colour = ImageOps.ParseColour(value, fallback);
            return Color.FromRgb(colour.R, colour.G, colour.B);
        }

        public static double Radius(GuideMarker marker, int w, int h) =>
            MarkerRadius(w, h) * (marker.Style?.Scale ?? 100) / 100.0;

        private static Point Badge(GuideMarker marker, double radius, int w, int h)
        {
            double br = radius * 0.62;
            double side = marker.Style?.Shape == "Arrow" ? -0.95 : 0.95;
            return new Point(Math.Max(0, Math.Min(w - br - 1, Math.Max(br + 1, marker.X + radius * side))),
                Math.Max(0, Math.Min(h - br - 1, Math.Max(br + 1, marker.Y - radius * 0.95))));
        }

        public static bool HitMarker(GuideMarker marker, Point p, int w, int h)
        {
            var c = new Point(marker.X, marker.Y);
            double r = Radius(marker, w, h);
            if (marker.Style?.HideNumber != true && (p - Badge(marker, r, w, h)).Length <= r * 0.62 + 2) return true;
            var d = p - c;
            switch (marker.Style?.Shape)
            {
                case "Arrow": return d.X >= -3 && d.Y <= 3 && d.X <= r * 1.6 + 3 && -d.Y <= r * 1.6 + 3 && Math.Abs(d.X + d.Y) <= r * 0.7 + 3;
                case "Square": return Math.Max(Math.Abs(d.X), Math.Abs(d.Y)) <= r + 3;
                default: return d.Length <= r + 3;
            }
        }

        public static void DrawMarks(DrawingContext dc, GuideStep step, int number, BitmapSource image)
        {
            DrawHidden(dc, step, image);
            DrawMarkers(dc, step, number, image.PixelWidth, image.PixelHeight);
        }

        public static void DrawHidden(DrawingContext dc, GuideStep step, BitmapSource image)
        {
            int w = image.PixelWidth, h = image.PixelHeight;
            BitmapSource pixels = null;
            BitmapSource Pixels() => pixels = pixels ?? (image.Format == PixelFormats.Bgra32 ? image : new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0));
            var covers = new List<(Rect Area, Color Fill)>();
            var effects = new List<(Rect Area, bool Pixelate)>();
            foreach (var b in step.Hidden)
            {
                if (b.Width <= 0 || b.Height <= 0) continue;
                var r = Rect.Intersect(new Rect(new Point(Math.Floor(b.X), Math.Floor(b.Y)),
                    new Point(Math.Ceiling(b.X + b.Width), Math.Ceiling(b.Y + b.Height))), new Rect(0, 0, w, h));
                if (r.IsEmpty || r.Width <= 0 || r.Height <= 0) continue;
                if (b.Fill == GuideBox.Blur || b.Fill == GuideBox.Pixelate) effects.Add((r, b.Fill == GuideBox.Pixelate));
                else covers.Add((r, b.Fill == GuideBox.Surrounding ? Surrounding(Pixels(), r, step) : Opaque(b.Fill, Block)));
            }
            if (effects.Count > 0)
            {
                // Blur and pixelate read a copy that already has the solid covers painted in, and each one reads what the
                // earlier ones left, so an overlapping effect can never bring back pixels another cover hid.
                int stride = w * 4;
                var all = new byte[stride * h];
                Pixels().CopyPixels(all, stride, 0);
                foreach (var c in covers) Paint(all, w, c.Area, c.Fill);
                foreach (var e in effects) Obscure(all, w, e.Area, e.Pixelate);
                var done = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, all, stride);
                done.Freeze();
                foreach (var e in effects)
                    dc.DrawImage(new CroppedBitmap(done, new Int32Rect((int)e.Area.X, (int)e.Area.Y, (int)e.Area.Width, (int)e.Area.Height)), e.Area);
            }
            foreach (var c in covers) dc.DrawRectangle(new SolidColorBrush(c.Fill), null, c.Area);
        }

        private static void Paint(byte[] all, int width, Rect r, Color fill)
        {
            for (int y = (int)r.Y; y < (int)(r.Y + r.Height); y++)
                for (int x = (int)r.X; x < (int)(r.X + r.Width); x++)
                {
                    int at = (y * width + x) * 4;
                    all[at] = fill.B; all[at + 1] = fill.G; all[at + 2] = fill.R; all[at + 3] = 255;
                }
        }

        public static void DrawMarkers(DrawingContext dc, GuideStep step, int number, int w, int h)
        {
            foreach (var m in step.Markers)
            {
                double radius = Radius(m, w, h);
                var accent = new SolidColorBrush(Opaque(m.Style?.Colour, Accent));
                var ring = new Pen(accent, Math.Max(2, radius / 6)) { LineJoin = PenLineJoin.Round };
                var halo = new Pen(Brushes.White, ring.Thickness + 3) { LineJoin = PenLineJoin.Round };
                var c = new Point(m.X, m.Y);
                var geometry = Outline(m.Style?.Shape, c, radius);
                dc.DrawGeometry(null, halo, geometry);
                dc.DrawGeometry(null, ring, geometry);
                dc.DrawEllipse(accent, null, c, Math.Max(1, radius / 5), Math.Max(1, radius / 5));
                if (m.Style?.HideNumber == true) continue;
                double br = radius * 0.62;
                var bc = Badge(m, radius, w, h);
                dc.DrawEllipse(accent, new Pen(Brushes.White, 2), bc, br, br);
                var ink = (accent.Color.R * 299 + accent.Color.G * 587 + accent.Color.B * 114) > 160000 ? Brushes.Black : Brushes.White;
                var text = new FormattedText(number.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal), br * 1.15, ink, 1.0);
                if (text.Width > br * 1.7) text.SetFontSize(br * 1.15 * br * 1.7 / text.Width);
                dc.DrawText(text, new Point(bc.X - text.Width / 2, bc.Y - text.Height / 2));
            }
        }

        private static Geometry Outline(string shape, Point c, double r)
        {
            if (shape == "Square") return new RectangleGeometry(new Rect(c.X - r, c.Y - r, 2 * r, 2 * r));
            if (shape == "Crosshair") return new GeometryGroup { Children = {
                new LineGeometry(new Point(c.X - r, c.Y), new Point(c.X + r, c.Y)),
                new LineGeometry(new Point(c.X, c.Y - r), new Point(c.X, c.Y + r)) } };
            if (shape == "Arrow")
            {
                var path = new StreamGeometry();
                using (var ctx = path.Open())
                {
                    ctx.BeginFigure(new Point(c.X + 1.6 * r, c.Y - 1.6 * r), false, false);
                    ctx.LineTo(c, true, false);
                    ctx.LineTo(new Point(c.X + 0.75 * r, c.Y - 0.15 * r), true, false);
                    ctx.BeginFigure(c, false, false);
                    ctx.LineTo(new Point(c.X + 0.15 * r, c.Y - 0.75 * r), true, false);
                }
                return path;
            }
            return new EllipseGeometry(c, r, r);
        }

        /// <summary>The covered part, blurred or in big blocks, always opaque, so text under it can't be read back.</summary>
        /// <summary>Blurs or pixelates one area of a whole BGRA picture in place, always opaque, so text under it can't be read back.</summary>
        internal static void Obscure(byte[] all, int width, Rect r, bool pixelate)
        {
            int x = (int)r.X, y = (int)r.Y, w = (int)r.Width, h = (int)r.Height, stride = w * 4;
            var bytes = new byte[stride * h];
            for (int row = 0; row < h; row++) Buffer.BlockCopy(all, ((y + row) * width + x) * 4, bytes, row * stride, stride);
            if (pixelate)
            {
                int block = Math.Max(8, Math.Min(40, Math.Min(w, h) / 2));
                for (int by = 0; by < h; by += block)
                    for (int bx = 0; bx < w; bx += block)
                    {
                        int bw = Math.Min(block, w - bx), bh = Math.Min(block, h - by);
                        long[] sum = new long[3];
                        for (int yy = by; yy < by + bh; yy++)
                            for (int xx = bx; xx < bx + bw; xx++)
                                for (int c = 0; c < 3; c++) sum[c] += bytes[yy * stride + xx * 4 + c];
                        int n = bw * bh;
                        for (int yy = by; yy < by + bh; yy++)
                            for (int xx = bx; xx < bx + bw; xx++)
                                for (int c = 0; c < 3; c++) bytes[yy * stride + xx * 4 + c] = (byte)(sum[c] / n);
                    }
            }
            else
            {
                int radius = Math.Max(6, Math.Min(30, Math.Min(w, h) / 3));
                for (int pass = 0; pass < 3; pass++) { BoxBlur(bytes, w, h, radius, true); BoxBlur(bytes, w, h, radius, false); }
            }
            for (int i = 3; i < bytes.Length; i += 4) bytes[i] = 255;
            for (int row = 0; row < h; row++) Buffer.BlockCopy(bytes, row * stride, all, ((y + row) * width + x) * 4, stride);
        }

        // One running-sum box blur along rows or columns; the window is clamped at the area's edges.
        private static void BoxBlur(byte[] bytes, int w, int h, int radius, bool rows)
        {
            int lines = rows ? h : w, length = rows ? w : h;
            var line = new int[length * 3];
            for (int l = 0; l < lines; l++)
            {
                int At(int i) => rows ? (l * w + i) * 4 : (i * w + l) * 4;
                for (int i = 0; i < length; i++) for (int c = 0; c < 3; c++) line[i * 3 + c] = bytes[At(i) + c];
                for (int c = 0; c < 3; c++)
                {
                    long sum = 0; int lo = 0, hi = -1;
                    for (int i = 0; i < length; i++)
                    {
                        int from = Math.Max(0, i - radius), to = Math.Min(length - 1, i + radius);
                        while (hi < to) { hi++; sum += line[hi * 3 + c]; }
                        while (lo < from) { sum -= line[lo * 3 + c]; lo++; }
                        bytes[At(i) + c] = (byte)(sum / (hi - lo + 1));
                    }
                }
            }
        }

        // Read the four outside edges only. A masked or transparent neighbour cannot contribute to the fill.
        private static Color Surrounding(BitmapSource image, Rect r, GuideStep step)
        {
            int x = (int)r.X, y = (int)r.Y, w = (int)r.Width, h = (int)r.Height;
            long red = 0, green = 0, blue = 0;
            int count = 0;
            void Sample(int left, int top, int width, int height)
            {
                if (left < 0 || top < 0 || left + width > image.PixelWidth || top + height > image.PixelHeight) return;
                int stride = width * 4;
                var bytes = new byte[stride * height];
                image.CopyPixels(new Int32Rect(left, top, width, height), bytes, stride, 0);
                for (int i = 0; i < width * height; i++)
                {
                    int at = i * 4, sx = left + i % width, sy = top + i / width;
                    if (bytes[at + 3] != 255 || step.Hidden.Any(b => sx + 1 > b.X && sx < b.X + b.Width &&
                        sy + 1 > b.Y && sy < b.Y + b.Height)) continue;
                    blue += bytes[at]; green += bytes[at + 1]; red += bytes[at + 2]; count++;
                }
            }
            Sample(x, y - 1, w, 1); Sample(x, y + h, w, 1);
            Sample(x - 1, y, 1, h); Sample(x + w, y, 1, h);
            return count == 0 ? Block : Color.FromRgb((byte)(red / count), (byte)(green / count), (byte)(blue / count));
        }

        public static byte[] Png(BitmapSource image)
        {
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(image));
            using (var ms = new MemoryStream()) { enc.Save(ms); return ms.ToArray(); }
        }
    }
}
