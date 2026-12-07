using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NoCap.Editor
{
    /// <summary>Traces the outside and holes of a bitmap's visible shape in normalized image coordinates.</summary>
    internal static class StampContour
    {
        private static readonly ConditionalWeakTable<ImageSource, StreamGeometry> Cache =
            new ConditionalWeakTable<ImageSource, StreamGeometry>();

        public static StreamGeometry For(ImageSource source) => Cache.GetValue(source, image =>
        {
            if (image is BitmapSource bitmap) return Trace(bitmap);
            const int size = 128;
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen()) dc.DrawImage(image, new Rect(0, 0, size, size));
            var rendered = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
            rendered.Render(visual);
            return Trace(rendered);
        });

        private static StreamGeometry Trace(BitmapSource bitmap)
        {
            int width = bitmap.PixelWidth, height = bitmap.PixelHeight, stride = width + 1;
            var pixels = new int[width * height];
            var alpha = bitmap.Format == PixelFormats.Bgra32 || bitmap.Format == PixelFormats.Pbgra32
                ? bitmap : new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);
            alpha.CopyPixels(pixels, width * 4, 0);
            var edges = new byte[stride * (height + 1)];
            const uint Visible = 16;
            bool VisibleAt(int pixel) => ((uint)pixels[pixel] >> 24) >= Visible;
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    int pixel = y * width + x;
                    if (!VisibleAt(pixel)) continue;
                    int top = y * stride + x, bottom = top + stride;
                    // Clockwise, keeping the visible pixel to the right of its boundary.
                    if (y == 0 || !VisibleAt(pixel - width)) edges[top] |= 1;
                    if (x == width - 1 || !VisibleAt(pixel + 1)) edges[top + 1] |= 2;
                    if (y == height - 1 || !VisibleAt(pixel + width)) edges[bottom + 1] |= 4;
                    if (x == 0 || !VisibleAt(pixel - 1)) edges[bottom] |= 8;
                }

            var geometry = new StreamGeometry { FillRule = FillRule.Nonzero };
            using (var path = geometry.Open())
            {
                var step = new[] { 1, stride, -1, -stride };
                Point Position(int index) => new Point((double)(index % stride) / width, (double)(index / stride) / height);
                for (int start = 0; start < edges.Length; start++)
                    while (edges[start] != 0)
                    {
                        int direction = 0;
                        while ((edges[start] & (1 << direction)) == 0) direction++;
                        path.BeginFigure(Position(start), isFilled: true, isClosed: true);
                        int vertex = start;
                        do
                        {
                            edges[vertex] &= (byte)(255 ^ (1 << direction));
                            vertex += step[direction];
                            if (vertex == start) break;
                            // When pixels meet only at a corner, take the right turn to keep their contours distinct.
                            int next = (direction + 1) % 4;
                            while ((edges[vertex] & (1 << next)) == 0) next = (next + 3) % 4;
                            if (next != direction) path.LineTo(Position(vertex), isStroked: true, isSmoothJoin: false);
                            direction = next;
                        }
                        while (true);
                    }
            }
            geometry.Freeze();
            return geometry;
        }
    }
}
