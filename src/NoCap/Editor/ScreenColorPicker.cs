using System;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using NoCap.Capture;
using NoCap.Ui;

namespace NoCap.Editor
{
    /// <summary>Picks a colour from anywhere on screen: freezes the screens, shows them full size with a loupe, click to pick, Esc to cancel.</summary>
    internal sealed class ScreenColorPicker : Window
    {
        private readonly BitmapSource _shot;
        private readonly System.Drawing.Rectangle _bounds;
        private readonly Border _loupe;
        private readonly Rectangle _zoomed;
        private readonly TextBlock _hex;
        private readonly Canvas _canvas = new Canvas();
        public Color? Picked { get; private set; }

        private ScreenColorPicker(BitmapSource shot, System.Drawing.Rectangle bounds)
        {
            _shot = shot; _bounds = bounds;
            WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; ShowInTaskbar = false; Topmost = true;
            double dpi = Dpi.Scale;
            Left = bounds.X / dpi; Top = bounds.Y / dpi; Width = bounds.Width / dpi; Height = bounds.Height / dpi;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Cursor = Cursors.Cross;
            var img = new Image { Source = shot, Stretch = Stretch.Fill, Width = Width, Height = Height };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.NearestNeighbor);
            _canvas.Children.Add(img);

            var brush = new ImageBrush(shot) { ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.Fill };
            RenderOptions.SetBitmapScalingMode(brush, BitmapScalingMode.NearestNeighbor);
            _zoomed = new Rectangle { Width = 120, Height = 120, Fill = brush, Stroke = Brushes.White, StrokeThickness = 1 };
            var cross = new Rectangle { Width = 10, Height = 10, Stroke = Brushes.Red, StrokeThickness = 1.5, Margin = new Thickness(55, 55, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
            var grid = new Grid();
            grid.Children.Add(_zoomed); grid.Children.Add(cross);
            _hex = new TextBlock { Foreground = Brushes.White, FontFamily = new FontFamily("Consolas"), FontSize = 13, Margin = new Thickness(0, 4, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };
            var sp = new StackPanel();
            sp.Children.Add(grid); sp.Children.Add(_hex);
            sp.Children.Add(new TextBlock { Text = "Click to pick · Esc cancels", Foreground = new SolidColorBrush(Color.FromRgb(0xCF, 0xD8, 0xE3)), FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center });
            _loupe = new Border { Child = sp, Background = new SolidColorBrush(Color.FromArgb(0xE6, 0x16, 0x1D, 0x29)), Padding = new Thickness(6), CornerRadius = new CornerRadius(8), IsHitTestVisible = false };
            _canvas.Children.Add(_loupe);
            Content = _canvas;

            MouseMove += (s, e) => UpdateLoupe(e.GetPosition(_canvas));
            MouseLeftButtonDown += (s, e) => { Picked = ColourAt(e.GetPosition(_canvas)); Close(); };
            MouseRightButtonDown += (s, e) => Close();
            KeyDown += (s, e) => { if (e.Key == Key.Escape) Close(); };
            Loaded += (s, e) => { Activate(); Focus(); UpdateLoupe(Mouse.GetPosition(_canvas)); };
        }

        private Point PixelAt(Point p) => new Point(p.X / Math.Max(1, ActualWidth) * _shot.PixelWidth, p.Y / Math.Max(1, ActualHeight) * _shot.PixelHeight);

        private Color ColourAt(Point p)
        {
            var px = PixelAt(p);
            var c = ImageOps.Sample(_shot, (int)px.X, (int)px.Y);
            return Color.FromRgb(c.R, c.G, c.B);
        }

        private void UpdateLoupe(Point p)
        {
            var px = PixelAt(p);
            ((ImageBrush)_zoomed.Fill).Viewbox = new Rect(Math.Floor(px.X) - 5.5, Math.Floor(px.Y) - 5.5, 12, 12);
            var c = ColourAt(p);
            _hex.Text = ImageOps.Hex(c);
            double x = p.X + 24, y = p.Y + 24;
            if (x + 140 > ActualWidth) x = p.X - 160;
            if (y + 170 > ActualHeight) y = p.Y - 190;
            Canvas.SetLeft(_loupe, x); Canvas.SetTop(_loupe, y);
        }

        /// <summary>Hides the owner, freezes the screens and lets the user click a pixel. Null when cancelled.</summary>
        public static Color? Pick(Window owner)
        {
            bool hidden = false;
            try
            {
                if (owner != null && owner.IsVisible) { owner.Hide(); hidden = true; Flush(); Thread.Sleep(220); }
                BitmapSource shot;
                System.Drawing.Rectangle bounds;
                using (var bmp = ScreenCapture.CaptureVirtualScreen(out bounds)) shot = ImageFiles.ToBitmapSource(bmp);
                var w = new ScreenColorPicker(shot, bounds);
                w.ShowDialog();
                return w.Picked;
            }
            catch (Exception ex)
            {
                Log.Error("Screen colour picker failed", ex);
                return null;
            }
            finally
            {
                if (hidden) { owner.Show(); owner.Activate(); }
            }
        }

        private static void Flush()
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
        }
    }
}
