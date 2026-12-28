using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;

namespace NoCap.Editor
{
    internal static class NeonCompositor
    {
        /// <summary>Keep the stacking order for other artwork and combine the cores within each run of additive Neon items.</summary>
        public static void AddItems(Canvas canvas, BitmapSource image, IEnumerable<Annotation> items, IList<Annotation> sampleItems = null)
        {
            var list = items as IList<Annotation> ?? items.ToList();
            var pieceImage = image;
            image = WithPieces(image, sampleItems ?? list);   // blur, pixelate, magnify and spotlight see the picture pieces too
            var run = new List<Annotation>();
            foreach (var item in list)
            {
                if (!item.HasCombiningNeon) Flush(canvas, image, run);
                canvas.Children.Add(item.Render(item.IsPiece ? pieceImage : image));
                if (item.HasCombiningNeon) run.Add(item);
            }
            Flush(canvas, image, run);
        }

        private static BitmapSource _sampleFor, _sample;
        private static string _sampleKey;

        /// <summary>The picture with its picture pieces drawn on it (the areas of a multi-area capture, moved areas), so
        /// tools that sample the picture see what's shown. The picture itself when there are no pieces. The last result
        /// is kept, so the patches cached by picture stay valid while only other markup changes.</summary>
        internal static BitmapSource WithPieces(BitmapSource image, IList<Annotation> items)
        {
            if (image == null || !items.Any(a => !a.IsPiece && a.SamplesPicture)) return image;
            return DrawPieces(image, items);
        }

        /// <summary>The picture with its pieces drawn on it (the picture itself when there are none).</summary>
        internal static BitmapSource DrawPieces(BitmapSource image, IList<Annotation> items)
        {
            if (image == null || !items.Any(a => a.IsPiece)) return image;
            var pieces = items.Where(a => a.IsPiece).ToList();
            var key = string.Join("|", pieces.Select(a => string.Join(":", System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(a.StampData), a.A, a.B, a.Angle, a.Shadow, a.BorderChoice, a.BorderWidth,
                a.BorderLine, a.Feather, a.Glow, a.StampNeonGlow, a.GlowStrength)));
            if (ReferenceEquals(image, _sampleFor) && key == _sampleKey && _sample != null) return _sample;
            int w = image.PixelWidth, h = image.PixelHeight;
            var g = new Grid { Width = w, Height = h };
            var img = new Image { Source = image, Width = w, Height = h, Stretch = Stretch.Fill };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.NearestNeighbor);
            g.Children.Add(img);
            var c = new Canvas { Width = w, Height = h, ClipToBounds = true };
            foreach (var p in pieces) c.Children.Add(p.Render(image));
            g.Children.Add(c);
            g.Measure(new Size(w, h)); g.Arrange(new Rect(0, 0, w, h)); g.UpdateLayout();
            var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(g);
            rtb.Freeze();
            _sampleFor = image; _sampleKey = key; _sample = rtb;
            return rtb;
        }

        private static void Flush(Canvas canvas, BitmapSource image, List<Annotation> run)
        {
            if (run.Count > 1)
            {
                var cores = run.Select(a => (Item: a, Bounds: CoreBounds(a, image))).Where(c => !c.Bounds.IsEmpty).ToList();
                if (cores.Count > 1) AddIntersections(canvas, image, cores);
            }
            run.Clear();
        }

        private static Rect CoreBounds(Annotation item, BitmapSource image)
        {
            var bounds = item.Bounds;
            if (bounds.IsEmpty) return Rect.Empty;
            double padding = 8 + item.Stroke * 2 + item.Glow + item.Feather;
            bounds.Inflate(padding, padding);
            bounds.Intersect(new Rect(0, 0, image.PixelWidth, image.PixelHeight));
            return bounds.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0 ? Rect.Empty :
                new Rect(new Point(Math.Floor(bounds.Left), Math.Floor(bounds.Top)),
                    new Point(Math.Ceiling(bounds.Right), Math.Ceiling(bounds.Bottom)));
        }

        private static void AddIntersections(Canvas canvas, BitmapSource image, List<(Annotation Item, Rect Bounds)> cores)
        {
            // Restrict the buffers to regions shared by at least two cores.
            Rect bounds = Rect.Empty;
            for (int i = 0; i < cores.Count; i++)
                for (int j = i + 1; j < cores.Count; j++)
                {
                    var overlap = Rect.Intersect(cores[i].Bounds, cores[j].Bounds);
                    if (!overlap.IsEmpty && overlap.Width > 0 && overlap.Height > 0) bounds.Union(overlap);
                }
            if (bounds.IsEmpty) return;
            int width = (int)bounds.Width, height = (int)bounds.Height;
            var sums = new int[width * height];
            var intersections = new int[sums.Length];
            foreach (var core in cores)
            {
                var tile = Rect.Intersect(bounds, core.Bounds);
                if (tile.IsEmpty || tile.Width <= 0 || tile.Height <= 0) continue;
                int w = (int)tile.Width, h = (int)tile.Height;
                var layer = new Canvas { Width = image.PixelWidth, Height = image.PixelHeight,
                    RenderTransform = new TranslateTransform(-tile.X, -tile.Y) };
                var visual = core.Item.RenderNeonCore(image);
                if (core.Item.HasFeather)
                {
                    var wrapper = new Canvas { Effect = new BlurEffect { Radius = core.Item.Feather, RenderingBias = RenderingBias.Quality } };
                    wrapper.Children.Add(visual);
                    visual = wrapper;
                }
                layer.Children.Add(visual);
                layer.Measure(new Size(layer.Width, layer.Height));
                layer.Arrange(new Rect(0, 0, layer.Width, layer.Height));
                var bitmap = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(layer);
                var pixels = new int[w * h];
                bitmap.CopyPixels(pixels, w * 4, 0);
                int x0 = (int)(tile.X - bounds.X), y0 = (int)(tile.Y - bounds.Y);
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                    {
                        int pixel = pixels[y * w + x];
                        if ((uint)pixel >> 24 < 8) continue;
                        int output = (y + y0) * width + x + x0;
                        int previous = sums[output];
                        sums[output] = Add(previous, pixel);
                        if (previous != 0) intersections[output] = sums[output];
                    }
            }
            var result = BitmapSource.Create(width, height, 96, 96, PixelFormats.Pbgra32, null, intersections, width * 4);
            result.Freeze();
            var overlay = new Image { Source = result, Width = width, Height = height, IsHitTestVisible = false };
            Canvas.SetLeft(overlay, bounds.X);
            Canvas.SetTop(overlay, bounds.Y);
            canvas.Children.Add(overlay);
        }

        private static int Add(int a, int b)
        {
            int Channel(int shift) => Math.Min(255, ((a >> shift) & 255) + ((b >> shift) & 255)) << shift;
            return Channel(24) | Channel(16) | Channel(8) | Channel(0);
        }
    }
}
