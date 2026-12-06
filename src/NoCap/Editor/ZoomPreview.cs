using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace NoCap.Editor
{
    /// <summary>
    /// The live preview in the effect and template dialogs. It opens fitted; the mouse wheel zooms at the pointer, dragging pans,
    /// double-click goes between fit and 100%, and the corner buttons do the same by click. Zoomed in, the effect is drawn again
    /// from the full-size picture (once the options stop changing) so the detail is real, not a blown-up thumbnail.
    /// </summary>
    internal sealed class ZoomPreview : Border
    {
        public const double MaxZoom = 8;
        private const double Step = 1.25;
        /// <summary>The sharp render is capped at this many pixels so a huge picture stays quick.</summary>
        private const double SharpPixels = 4_000_000;

        private readonly Canvas _canvas = new Canvas { ClipToBounds = true, Background = Brushes.Transparent };
        private readonly TextBlock _label = new TextBlock { MinWidth = 38, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center, FontSize = 12 };
        private readonly Button _fit;
        private readonly DispatcherTimer _sharpTimer;
        private readonly double _boxWidth, _boxHeight;

        private Func<BitmapSource, double, BitmapSource> _render;
        private BitmapSource _picture, _small, _sharpSource;
        private double _smallScale = 1, _sharpScale = 1;
        private double _shownScale = 1;
        private Size _pic;
        private double? _zoom;
        private Point _centre;
        private Point? _dragFrom;
        private Point _dragCentre;

        /// <summary>The image showing the current render (its Source is what the self-test reads).</summary>
        public Image Image { get; }

        public ZoomPreview(double width, double height)
        {
            _boxWidth = width; _boxHeight = height;
            Height = height + 16; Padding = new Thickness(8); Margin = new Thickness(0, 0, 0, 8);
            CornerRadius = new CornerRadius(4); BorderThickness = new Thickness(1);
            SetResourceReference(BorderBrushProperty, "Nc.Line");
            Image = new Image { Stretch = Stretch.Fill, SnapsToDevicePixels = true };
            RenderOptions.SetBitmapScalingMode(Image, BitmapScalingMode.HighQuality);
            AutomationProperties.SetName(Image, "Preview");
            _canvas.Children.Add(Image);
            ToolTip = "Scroll to zoom, drag to move round, double-click for 100%";
            ToolTipService.SetInitialShowDelay(this, 900);

            var minus = ChipButton("−", "Zoom out", () => ZoomBy(1 / Step, null));
            var plus = ChipButton("+", "Zoom in", () => ZoomBy(Step, null));
            _fit = ChipButton("Fit", "Fit the preview", Fit);
            _label.SetResourceReference(TextBlock.ForegroundProperty, "Nc.Text");
            AutomationProperties.SetName(_label, "Preview zoom");
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(minus); row.Children.Add(_label); row.Children.Add(plus); row.Children.Add(_fit);
            var chip = new Border { Child = row, CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1), Padding = new Thickness(1), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Opacity = 0.92 };
            chip.SetResourceReference(BackgroundProperty, "Nc.Panel");
            chip.SetResourceReference(BorderBrushProperty, "Nc.Line");
            chip.ToolTip = null;
            ToolTipService.SetIsEnabled(chip, false);

            var grid = new Grid();
            grid.Children.Add(_canvas);
            grid.Children.Add(chip);
            Child = grid;

            _sharpTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(160) };
            _sharpTimer.Tick += (s, e) => { _sharpTimer.Stop(); RenderSharp(); };
            _canvas.SizeChanged += (s, e) => Layout();
            _canvas.MouseWheel += OnWheel;
            _canvas.MouseLeftButtonDown += OnDown;
            _canvas.MouseMove += OnMove;
            _canvas.MouseLeftButtonUp += (s, e) => EndDrag();
            _canvas.LostMouseCapture += (s, e) => EndDrag();
            UpdateChip();
        }

        private static Button ChipButton(string text, string name, Action click)
        {
            var b = new Button
            {
                Content = text, Template = PopupMenu.FlatTemplate(), Background = Brushes.Transparent, BorderThickness = new Thickness(0),
                Padding = new Thickness(7, 1, 7, 2), MinWidth = 24, FontSize = 12, Focusable = true, IsTabStop = false,
            };
            b.SetResourceReference(Control.ForegroundProperty, "Nc.Text");
            AutomationProperties.SetName(b, name);
            b.ToolTip = name;
            b.Click += (s, e) => click();
            return b;
        }

        /// <summary>The picture before the effect, and how to draw the effect on it at a scale (pixel sizes scaled to match).</summary>
        public void SetPicture(BitmapSource picture, Func<BitmapSource, double, BitmapSource> render)
        {
            _picture = picture; _render = render;
            _smallScale = Math.Min(1.0, Math.Min((_boxWidth - 20) / picture.PixelWidth, (_boxHeight - 20) / picture.PixelHeight));
            _small = Scaled(picture, _smallScale);
            _sharpScale = Math.Min(1.0, Math.Sqrt(SharpPixels / ((double)picture.PixelWidth * picture.PixelHeight)));
            _sharpSource = null;
            Refresh();
        }

        /// <summary>Draws the preview again (after an option changed; the dialog already waits for typing to pause). Zoomed in, straight from the sharper source so it never flashes blurry.</summary>
        public void Refresh()
        {
            if (_render == null) return;
            _sharpTimer.Stop();
            if (WantsSharp) RenderSharp();
            else Show(_render(_small, _smallScale), _smallScale);
        }

        /// <summary>Draws the sharp preview now, if one is due (the self-test doesn't wait for the timer).</summary>
        internal void FlushSharp() { if (!_sharpTimer.IsEnabled) return; _sharpTimer.Stop(); RenderSharp(); }

        /// <summary>Display size of one picture pixel (1 = 100%).</summary>
        internal double Zoom => _zoom ?? FitZoom;
        internal bool IsFitted => _zoom == null;
        /// <summary>The picture point at the middle of the view.</summary>
        internal Point Centre => _zoom == null ? new Point(_pic.Width / 2, _pic.Height / 2) : _centre;
        /// <summary>Rendered pixels per picture pixel of what's showing now.</summary>
        internal double ShownScale => _shownScale;
        /// <summary>The picture point under a point of the view.</summary>
        internal Point PictureAt(Point view) { var c = Centre; double z = Zoom; return new Point(c.X + (view.X - ViewW / 2) / z, c.Y + (view.Y - ViewH / 2) / z); }
        internal Size ViewSize => new Size(ViewW, ViewH);

        private double ViewW => _canvas.ActualWidth > 0 ? _canvas.ActualWidth : _boxWidth;
        private double ViewH => _canvas.ActualHeight > 0 ? _canvas.ActualHeight : _boxHeight;
        private double FitZoom => _pic.Width <= 0 || _pic.Height <= 0 ? 1 : Math.Min(1.0, Math.Min(ViewW / _pic.Width, ViewH / _pic.Height));

        private void Show(BitmapSource bmp, double scale)
        {
            Image.Source = bmp;
            _shownScale = scale;
            _pic = new Size(bmp.PixelWidth / scale, bmp.PixelHeight / scale);
            Layout();
        }

        private void QueueSharp()
        {
            _sharpTimer.Stop();
            if (_render != null && WantsSharp && _shownScale < _sharpScale - 1e-6) _sharpTimer.Start();
        }

        /// <summary>Zoomed in past what the thumbnail can show, on a picture big enough to have more detail.</summary>
        private bool WantsSharp => _zoom != null && _sharpScale > _smallScale + 1e-6 && Zoom * Dpi > _smallScale * 1.05;

        private double Dpi { get { try { return VisualTreeHelper.GetDpi(this).DpiScaleX; } catch { return 1; } } }

        private void RenderSharp()
        {
            if (_render == null || !WantsSharp) return;
            if (_sharpSource == null) _sharpSource = Scaled(_picture, _sharpScale);
            Show(_render(_sharpSource, _sharpScale), _sharpScale);
        }

        private static BitmapSource Scaled(BitmapSource b, double s)
        {
            if (s >= 1) return b;
            var t = new TransformedBitmap(b, new ScaleTransform(s, s));
            t.Freeze();
            return t;
        }

        /// <summary>Zooms to <paramref name="zoom"/> keeping the picture point under <paramref name="at"/> (view coordinates; null = middle) still.</summary>
        internal void ZoomTo(double zoom, Point? at)
        {
            if (_pic.Width <= 0) return;
            var p = at ?? new Point(ViewW / 2, ViewH / 2);
            var q = PictureAt(p);
            double fit = FitZoom;
            zoom = Math.Max(fit, Math.Min(MaxZoom, zoom));
            if (zoom <= fit * 1.001) { Fit(); return; }
            _zoom = zoom;
            _centre = new Point(q.X - (p.X - ViewW / 2) / zoom, q.Y - (p.Y - ViewH / 2) / zoom);
            Layout();
            QueueSharp();
        }

        private void ZoomBy(double factor, Point? at) => ZoomTo(Zoom * factor, at);

        /// <summary>Back to the whole picture.</summary>
        internal void Fit()
        {
            _zoom = null;
            _sharpTimer.Stop();
            if (_shownScale > _smallScale + 1e-6 && _render != null) Show(_render(_small, _smallScale), _smallScale);
            else Layout();
        }

        /// <summary>Moves the view by a distance on screen (as a drag does).</summary>
        internal void PanBy(Vector screen)
        {
            if (_zoom == null) return;
            _centre = new Point(_centre.X - screen.X / _zoom.Value, _centre.Y - screen.Y / _zoom.Value);
            Layout();
        }

        private bool CanPan => _zoom != null && (_pic.Width * Zoom > ViewW + 0.5 || _pic.Height * Zoom > ViewH + 0.5);

        private void Layout()
        {
            if (_pic.Width <= 0) return;
            double z = Zoom;
            if (_zoom != null && z < FitZoom) { _zoom = null; z = FitZoom; }
            double w = _pic.Width * z, h = _pic.Height * z;
            if (_zoom != null) _centre = new Point(Clamp(_centre.X, _pic.Width, ViewW / z), Clamp(_centre.Y, _pic.Height, ViewH / z));
            var c = Centre;
            Image.Width = w; Image.Height = h;
            Canvas.SetLeft(Image, Math.Round(ViewW / 2 - c.X * z));
            Canvas.SetTop(Image, Math.Round(ViewH / 2 - c.Y * z));
            // Past twice the rendered size, show crisp pixels instead of a smear.
            RenderOptions.SetBitmapScalingMode(Image, z * Dpi >= _shownScale * 2 ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.HighQuality);
            _canvas.Cursor = _dragFrom != null ? Cursors.ScrollAll : CanPan ? Cursors.Hand : null;
            UpdateChip();
        }

        /// <summary>Keeps a centre so the picture covers the view (or sits in the middle when it's smaller than the view).</summary>
        private static double Clamp(double centre, double size, double view)
        {
            if (size <= view) return size / 2;
            return Math.Max(view / 2, Math.Min(size - view / 2, centre));
        }

        private void UpdateChip()
        {
            _label.Text = _zoom == null ? "Fit" : Math.Round(Zoom * 100) + "%";
            _fit.Visibility = _zoom == null ? Visibility.Collapsed : Visibility.Visible;
        }

        private void OnWheel(object sender, MouseWheelEventArgs e)
        {
            ZoomBy(Math.Pow(Step, e.Delta / 120.0), e.GetPosition(_canvas));
            e.Handled = true;
        }

        private void OnDown(object sender, MouseButtonEventArgs e)
        {
            var at = e.GetPosition(_canvas);
            if (e.ClickCount == 2)
            {
                EndDrag();
                if (_zoom == null) ZoomTo(FitZoom >= 0.999 ? 2 : 1, at);
                else Fit();
                e.Handled = true;
                return;
            }
            if (!CanPan) return;
            _dragFrom = at; _dragCentre = _centre;
            _canvas.CaptureMouse();
            _canvas.Cursor = Cursors.ScrollAll;
            e.Handled = true;
        }

        private void OnMove(object sender, MouseEventArgs e)
        {
            if (_dragFrom == null || _zoom == null) return;
            var d = e.GetPosition(_canvas) - _dragFrom.Value;
            _centre = new Point(_dragCentre.X - d.X / _zoom.Value, _dragCentre.Y - d.Y / _zoom.Value);
            Layout();
        }

        private void EndDrag()
        {
            if (_dragFrom == null) return;
            _dragFrom = null;
            if (_canvas.IsMouseCaptured) _canvas.ReleaseMouseCapture();
            Layout();
        }
    }
}
