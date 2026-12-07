using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NoCap.Editor;

namespace NoCap.Library
{
    internal static class CaptureComparison
    {
        private const int Gutter = 12;
        private const int Caption = 38;
        private const int MaxSide = 6144;

        internal static BitmapSource Compose(BitmapSource before, BitmapSource after, bool stacked, out Annotation[] labels)
        {
            var shared = stacked ? Math.Min(before.PixelWidth, after.PixelWidth) : Math.Min(before.PixelHeight, after.PixelHeight);
            int Other(BitmapSource bitmap) => stacked ? bitmap.PixelHeight : bitmap.PixelWidth;
            int Shared(BitmapSource bitmap) => stacked ? bitmap.PixelWidth : bitmap.PixelHeight;
            double a = (double)Other(before) / Shared(before);
            double b = (double)Other(after) / Shared(after);
            int room = MaxSide - Gutter - (stacked ? 2 * Caption : 0) - 2;
            int common = Math.Max(1, Math.Min(shared, Math.Min(MaxSide - Caption, (int)(room / (a + b)))));
            int extent(double ratio) => Math.Max(1, Math.Min(room, (int)Math.Round(common * ratio)));
            int first = extent(a), second = extent(b);
            if (first + second > room)
            {
                first = Math.Max(1, (int)(room * a / (a + b)));
                second = room - first;
            }
            int width = stacked ? common : first + Gutter + second;
            int height = stacked ? first + second + 2 * Caption + Gutter : common + Caption;
            var one = new Rect(0, Caption, stacked ? common : first, stacked ? first : common);
            var two = new Rect(stacked ? 0 : first + Gutter, stacked ? first + 2 * Caption + Gutter : Caption,
                stacked ? common : second, stacked ? second : common);
            var drawing = new DrawingVisual();
            RenderOptions.SetBitmapScalingMode(drawing, BitmapScalingMode.HighQuality);
            using (var dc = drawing.RenderOpen())
            {
                dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, width, height));
                dc.DrawImage(before, one);
                dc.DrawImage(after, two);
            }

            Annotation Label(string text, Rect rect) => new Annotation
            {
                Kind = Tool.Text, Text = text, A = new Point(rect.X + 6, rect.Y - Caption + 5),
                B = new Point(rect.X + 6, rect.Y - Caption + 5), FontPx = 20,
                Font = "Segoe UI", Colour = Colors.Black, Stroke = 1
            };
            labels = new[] { Label("Before", one), Label("After", two) };
            var result = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            result.Render(drawing);
            result.Freeze();
            return result;
        }
    }
}
