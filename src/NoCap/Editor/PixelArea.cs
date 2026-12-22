using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NoCap.Editor
{
    /// <summary>
    /// A marked part of the picture (the Select area tool): a rectangle, an ellipse or a freehand outline, in image pixels.
    /// A pixel belongs to the area when its centre is inside the shape, so masks are exact and the same at every zoom.
    /// It is editor state only: it is never saved and never part of the undo history.
    /// </summary>
    internal sealed class PixelArea
    {
        public ShapeKind Shape = ShapeKind.Rectangle;   // Rectangle, Ellipse or Freeform
        public Rect Box;                                 // rectangle and ellipse; the freeform outline's bounds
        public List<Point> Points;                       // freeform: the outline, in image pixels

        public bool IsFreeform => Shape == ShapeKind.Freeform && Points != null && Points.Count >= 3;

        public PixelArea Clone() => new PixelArea { Shape = Shape, Box = Box, Points = Points != null ? new List<Point>(Points) : null };

        public static PixelArea Rectangle(Rect r) => new PixelArea { Shape = ShapeKind.Rectangle, Box = r };
        public static PixelArea Ellipse(Rect r) => new PixelArea { Shape = ShapeKind.Ellipse, Box = r };

        public static PixelArea Freeform(IEnumerable<Point> outline)
        {
            var pts = outline.ToList();
            var a = new PixelArea { Shape = ShapeKind.Freeform, Points = pts };
            a.Box = Bounds(pts);
            return a;
        }

        private static Rect Bounds(IList<Point> pts)
        {
            if (pts == null || pts.Count == 0) return Rect.Empty;
            double x0 = pts.Min(p => p.X), y0 = pts.Min(p => p.Y), x1 = pts.Max(p => p.X), y1 = pts.Max(p => p.Y);
            return new Rect(x0, y0, x1 - x0, y1 - y0);
        }

        public void Offset(Vector v)
        {
            Box.Offset(v);
            if (Points != null) for (int i = 0; i < Points.Count; i++) Points[i] += v;
        }

        /// <summary>The same area on the upright shape of a turned item (this area when the item is upright).</summary>
        public PixelArea On(Annotation item)
        {
            if (item.Angle == 0) return this;
            var figure = Geometry.GetFlattenedPathGeometry(0.1, ToleranceType.Absolute).Figures[0];
            var pts = new List<Point> { figure.StartPoint };
            foreach (var s in figure.Segments)
            {
                if (s is PolyLineSegment poly) pts.AddRange(poly.Points);
                else if (s is LineSegment line) pts.Add(line.Point);
            }
            return Freeform(pts.Select(item.ToLocal));
        }

        /// <summary>The same area in the pixels of a picture of width x height that is drawn in <paramref name="box"/>.</summary>
        public PixelArea Within(Rect box, int width, int height)
        {
            double sx = width / box.Width, sy = height / box.Height;
            Point Map(Point p) => new Point((p.X - box.X) * sx, (p.Y - box.Y) * sy);
            return new PixelArea { Shape = Shape, Box = new Rect(Map(Box.TopLeft), Map(Box.BottomRight)), Points = Points?.Select(Map).ToList() };
        }

        /// <summary>The outline, for the marching-ants overlay and for hit tests.</summary>
        public Geometry Geometry
        {
            get
            {
                Geometry g;
                if (IsFreeform)
                {
                    var fig = new PathFigure { StartPoint = Points[0], IsClosed = true, IsFilled = true };
                    fig.Segments.Add(new PolyLineSegment(Points.Skip(1), true));
                    g = new PathGeometry(new[] { fig }) { FillRule = FillRule.EvenOdd };
                }
                else if (Shape == ShapeKind.Ellipse) g = new EllipseGeometry(Box);
                else g = new RectangleGeometry(Box);
                g.Freeze();
                return g;
            }
        }

        public bool Contains(Point p) => !Box.IsEmpty && Box.Contains(p) && (Shape == ShapeKind.Rectangle || Geometry.FillContains(p));

        /// <summary>The whole pixels the area touches, inside a picture of width x height (empty when it misses).</summary>
        public Int32Rect PixelBounds(int width, int height)
        {
            if (Box.IsEmpty) return Int32Rect.Empty;
            int x0 = Math.Max(0, (int)Math.Floor(Box.X)), y0 = Math.Max(0, (int)Math.Floor(Box.Y));
            int x1 = Math.Min(width, (int)Math.Ceiling(Box.Right)), y1 = Math.Min(height, (int)Math.Ceiling(Box.Bottom));
            return x1 - x0 < 1 || y1 - y0 < 1 ? Int32Rect.Empty : new Int32Rect(x0, y0, x1 - x0, y1 - y0);
        }

        /// <summary>Which pixels of r are inside the area (row by row), by pixel centre.</summary>
        public bool[] Mask(Int32Rect r)
        {
            var m = new bool[Math.Max(0, r.Width * r.Height)];
            if (m.Length == 0) return m;
            if (IsFreeform) { FillPolygon(m, r); return m; }
            bool ellipse = Shape == ShapeKind.Ellipse;
            double cx = Box.X + Box.Width / 2, cy = Box.Y + Box.Height / 2, rx = Math.Max(0.01, Box.Width / 2), ry = Math.Max(0.01, Box.Height / 2);
            for (int y = 0; y < r.Height; y++)
            {
                double py = r.Y + y + 0.5;
                if (py < Box.Top || py > Box.Bottom) continue;
                for (int x = 0; x < r.Width; x++)
                {
                    double px = r.X + x + 0.5;
                    if (px < Box.Left || px > Box.Right) continue;
                    if (ellipse)
                    {
                        double dx = (px - cx) / rx, dy = (py - cy) / ry;
                        if (dx * dx + dy * dy > 1) continue;
                    }
                    m[y * r.Width + x] = true;
                }
            }
            return m;
        }

        /// <summary>Scanline fill (even-odd) of the freeform outline at pixel centres.</summary>
        private void FillPolygon(bool[] m, Int32Rect r)
        {
            var xs = new List<double>();
            int n = Points.Count;
            for (int y = 0; y < r.Height; y++)
            {
                double py = r.Y + y + 0.5;
                xs.Clear();
                for (int i = 0; i < n; i++)
                {
                    Point a = Points[i], b = Points[(i + 1) % n];
                    if ((a.Y <= py && b.Y > py) || (b.Y <= py && a.Y > py))
                        xs.Add(a.X + (py - a.Y) * (b.X - a.X) / (b.Y - a.Y));
                }
                xs.Sort();
                for (int k = 0; k + 1 < xs.Count; k += 2)
                {
                    // pixel x is inside when its centre x + 0.5 lies in [from, to)
                    int from = (int)Math.Ceiling(xs[k] - 0.5) - r.X, to = (int)Math.Ceiling(xs[k + 1] - 0.5) - r.X;
                    from = Math.Max(0, from); to = Math.Min(r.Width, to);
                    for (int x = from; x < to; x++) m[y * r.Width + x] = true;
                }
            }
        }

        /// <summary>How many pixels of the picture are in the area.</summary>
        public int Count(int width, int height)
        {
            var r = PixelBounds(width, height);
            return r.IsEmpty ? 0 : Mask(r).Count(b => b);
        }

        // ---------- pixel operations ----------

        /// <summary>The area's pixels cut to its bounds; pixels outside the shape are see-through.</summary>
        public static BitmapSource Piece(BitmapSource image, PixelArea area)
        {
            var r = area.PixelBounds(image.PixelWidth, image.PixelHeight);
            if (r.IsEmpty) return null;
            var p = Pixels.From(image, r);
            var m = area.Mask(r);
            for (int i = 0; i < m.Length; i++)
                if (!m[i]) { int j = i * 4; p.Data[j] = p.Data[j + 1] = p.Data[j + 2] = p.Data[j + 3] = 0; }
            return p.ToBitmap();
        }

        /// <summary>A copy of the picture with the area filled with <paramref name="fill"/> (transparent: see-through).
        /// <paramref name="keepClear"/>: pixels that are already see-through stay that way.</summary>
        public static BitmapSource Erase(BitmapSource image, PixelArea area, Color fill, bool keepClear = false)
        {
            var r = area.PixelBounds(image.PixelWidth, image.PixelHeight);
            if (r.IsEmpty) return image;
            var p = Pixels.From(image);
            var m = area.Mask(r);
            byte a = fill.A, b = (byte)(fill.B * a / 255), g = (byte)(fill.G * a / 255), rr = (byte)(fill.R * a / 255);
            for (int y = 0; y < r.Height; y++)
                for (int x = 0; x < r.Width; x++)
                {
                    if (!m[y * r.Width + x]) continue;
                    int j = p.Index(r.X + x, r.Y + y);
                    if (keepClear && p.Data[j + 3] == 0) continue;
                    p.Data[j] = b; p.Data[j + 1] = g; p.Data[j + 2] = rr; p.Data[j + 3] = a;
                }
            return p.ToBitmap();
        }

        /// <summary>
        /// The colour around the area: the most common colour on the one-pixel ring just outside its bounds, so a
        /// plain dialog or page background is matched exactly. White when the area fills the picture.
        /// </summary>
        public static Color Surrounding(BitmapSource image, PixelArea area)
        {
            int w = image.PixelWidth, h = image.PixelHeight;
            var r = area.PixelBounds(w, h);
            if (r.IsEmpty) return Colors.White;
            var p = Pixels.From(image);
            var counts = new Dictionary<int, int>();
            void Add(int x, int y)
            {
                if (x < 0 || y < 0 || x >= w || y >= h) return;
                int i = p.Index(x, y);
                int key = BitConverter.ToInt32(p.Data, i);
                counts.TryGetValue(key, out int c);
                counts[key] = c + 1;
            }
            for (int x = r.X - 1; x <= r.X + r.Width; x++) { Add(x, r.Y - 1); Add(x, r.Y + r.Height); }
            for (int y = r.Y; y < r.Y + r.Height; y++) { Add(r.X - 1, y); Add(r.X + r.Width, y); }
            if (counts.Count == 0) return Colors.White;
            int best = counts.OrderByDescending(kv => kv.Value).First().Key;
            var bytes = BitConverter.GetBytes(best);
            byte al = bytes[3];
            if (al == 0) return Colors.Transparent;
            // stored premultiplied: undo it
            byte Un(byte v) => (byte)Math.Min(255, v * 255 / al);
            return Color.FromArgb(al, Un(bytes[2]), Un(bytes[1]), Un(bytes[0]));
        }

        /// <summary>A piece's PNG back as a frozen 96 DPI picture.</summary>
        public static BitmapSource FromPng(byte[] png)
        {
            using (var ms = new MemoryStream(png))
            {
                var frame = BitmapDecoder.Create(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
                var image = ImageOps.Normalize(frame);
                if (image.CanFreeze && !image.IsFrozen) image.Freeze();
                return image;
            }
        }

        public static byte[] Png(BitmapSource image)
        {
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(image));
            using (var ms = new MemoryStream())
            {
                enc.Save(ms);
                return ms.ToArray();
            }
        }
    }
}
