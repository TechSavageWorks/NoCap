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
        public static void AddItems(Canvas canvas, BitmapSource image, IEnumerable<Annotation> items)
        {
            var run = new List<Annotation>();
            foreach (var item in items)
            {
                if (!item.HasCombiningNeon) Flush(canvas, image, run);
                canvas.Children.Add(item.Render(image));
                if (item.HasCombiningNeon) run.Add(item);
            }
            Flush(canvas, image, run);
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
