using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace NoCap.Library
{
    /// <summary>
    /// What moves with the pointer while captures are dragged out of the recent strip or the library. Since v0.1.51
    /// it is the dragged thumbnail itself (James, Dec 6): a picture of it as it looked, lifted a little, that stays
    /// under the pointer at the spot it was grabbed, with a stack and a count for several and a pill that says
    /// whether the place under the pointer takes the drop. The original stays where it was. When no picture of the
    /// thumbnail can be made, a card with the thumbnail and name rides just off the pointer instead (v0.1.14).
    /// The window never activates and lets every mouse message through (layered, WS_EX_TRANSPARENT and
    /// HTTRANSPARENT), so the drop target under the pointer is found exactly as it is without it; the real-mouse
    /// self-test drops onto a window and into File Explorer through it.
    /// </summary>
    /// <summary>The dragged thumbnail itself: a picture of it as it looks on screen, its size and where it was grabbed (device-independent pixels).</summary>
    internal sealed class DragItem
    {
        public BitmapSource Picture;
        public Size Size;
        public Point Grab;
    }

    internal sealed class DragPreview : IDisposable
    {
        public const double MaxThumbWidth = 176, MaxThumbHeight = 116, MinThumbWidth = 120, MinThumbHeight = 64;

        /// <summary>Where the card's top-left corner sits from the pointer's hot spot (device-independent pixels).</summary>
        public static readonly Vector PointerOffset = new Vector(14, 18);

        /// <summary>Room round the card inside the window for the shadow and the count badge. Left and top are small so the window never covers the hot spot.</summary>
        private static readonly Thickness Room = new Thickness(4, 10, 20, 22);

        /// <summary>Self-test: pop the card in even where Windows animations are off (the build machines have them off).</summary>
        internal static bool? Animate;

        public const string CopyText = "Copy", NotHereText = "Drop on a folder or app";

        private const int WS_POPUP = unchecked((int)0x80000000);
        private const int WS_EX_TOPMOST = 0x8, WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000;
        private const int WM_NCHITTEST = 0x84, WM_MOUSEACTIVATE = 0x21, HTTRANSPARENT = -1, MA_NOACTIVATE = 3;
        private const uint SWP_NOSIZE = 0x1, SWP_NOACTIVATE = 0x10, SWP_SHOWWINDOW = 0x40;
        private static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);

        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out Native.RECT r);
        [DllImport("user32.dll")] internal static extern bool IsWindow(IntPtr hwnd);

        /// <summary>Room round the dragged item for its shadow, the stack behind it and the count badge.</summary>
        private static readonly Thickness ItemRoom = new Thickness(14, 14, 22, 24);

        /// <summary>When set, the dragged thumbnail itself is what moves (James, Dec 6): it lifts from where it was and stays under the pointer at the spot it was grabbed.</summary>
        private readonly DragItem _item;
        public bool IsItem => _item != null;

        private readonly int _count;
        private readonly string _title;
        private readonly ImageSource _thumb;
        private readonly string _name;
        private readonly Dictionary<string, Brush> _palette = new Dictionary<string, Brush>();
        private readonly ManualResetEventSlim _ready = new ManualResetEventSlim(false);
        private readonly Thread _thread;
        private Dispatcher _dispatcher;
        private HwndSource _source;
        private Border _card, _pill;
        private TextBlock _pillText;
        private DispatcherTimer _timer;
        private volatile bool _showRequested, _closing;
        private volatile int _accepting; // 0 not over a target, 1 over one that takes the drop
        private int _shownAccepting = -1;
        private int _x = int.MinValue, _y = int.MinValue;
        private Size _cardSize;
        private volatile string _pillTextValue = NotHereText;
        private IntPtr _handle;

        public int Count => _count;
        public string Title => _title;
        /// <summary>The card's window (zero until its thread has made it).</summary>
        public IntPtr Handle => _handle;
        public bool Shown { get; private set; }
        /// <summary>How many times the card moved with the pointer.</summary>
        public int Moves { get; private set; }
        /// <summary>True once a drop target under the pointer said it takes the drop.</summary>
        public bool EverAccepted { get; private set; }
        /// <summary>False if the card's window was ever over the pointer's hot spot (it must never be).</summary>
        public bool StayedOffPointer { get; private set; } = true;
        /// <summary>Pixels between the hot spot and the card's corner at the last move (how closely it follows).</summary>
        public double LastDistance { get; private set; }
        public Size CardSize => _cardSize;
        public string PillText => _pillTextValue;
        /// <summary>Why the card's thread couldn't make or run the card (null when it's fine).</summary>
        public string Error { get; private set; }

        /// <summary>
        /// Makes the card on its own UI thread and returns at once. The card has its own window, dispatcher and
        /// timer, and follows the pointer by itself, so nothing it does (making a window, laying out, rendering,
        /// animating) runs on the thread that holds the drag: v0.1.14 made and moved it on the drag's own thread,
        /// and on some PCs the drag stopped working. Colours are taken from the theme here, on the caller's thread.
        /// </summary>
        public DragPreview(ImageSource thumb, string name, int count, DragItem item = null)
        {
            if (item?.Picture != null && item.Size.Width >= 8 && item.Size.Height >= 8)
                _item = new DragItem { Picture = Portable(item.Picture), Size = item.Size, Grab = new Point(Math.Max(0, Math.Min(item.Size.Width, item.Grab.X)), Math.Max(0, Math.Min(item.Size.Height, item.Grab.Y))) };
            if (_item?.Picture == null) _item = null;
            _count = Math.Max(1, count);
            _title = _count == 1 ? name ?? "" : _count + " captures";
            _name = name;
            _thumb = Portable(thumb);
            foreach (var key in new[] { "Nc.Raised", "Nc.Line", "Nc.Canvas", "Nc.TextMuted", "Nc.Text", "Nc.Panel", "Nc.Accent", "Nc.OnAccent" })
                _palette[key] = Portable(Application.Current?.TryFindResource(key) as Brush) ?? Brushes.Gray;
            _thread = new Thread(Run) { IsBackground = true, Name = "NoCap drag card" };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
        }

        /// <summary>A copy another thread can use (frozen), or null.</summary>
        private static T Portable<T>(T f) where T : Freezable
        {
            if (f == null || f.IsFrozen) return f;
            try { var c = (T)f.Clone(); if (c.CanFreeze) { c.Freeze(); return c; } } catch (Exception) { }
            return null;
        }

        private Brush B(string key) => _palette.TryGetValue(key, out var b) ? b : Brushes.Gray;

        /// <summary>Waits until the card's window exists (self-test). False if it didn't come up in time.</summary>
        public bool WaitReady(int ms) => _ready.Wait(ms) && _handle != IntPtr.Zero;

        private void Run()
        {
            try
            {
                _dispatcher = Dispatcher.CurrentDispatcher;
                Build();
                _timer = new DispatcherTimer(DispatcherPriority.Render, _dispatcher) { Interval = TimeSpan.FromMilliseconds(15) };
                _timer.Tick += (s, e) => Tick();
                _timer.Start();
            }
            catch (Exception ex) { Error = ex.Message; Log.Warn("Drag card: " + ex); }
            finally { _ready.Set(); }
            if (Error != null || _closing) { Close(); return; }
            try { Dispatcher.Run(); }
            catch (Exception ex) { Error = ex.Message; Log.Warn("Drag card stopped: " + ex); }
            finally { Close(); }
        }

        private void Build()
        {
            if (_item != null) { BuildItem(); return; }
            var layers = new Grid { Margin = Room };
            // several: one or two cards fanned out behind the front one
            for (int i = Math.Min(_count, 3) - 1; i >= 1; i--)
            {
                var back = new Border { CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), RenderTransformOrigin = new Point(0.5, 0.5) };
                var t = new TransformGroup();
                t.Children.Add(new RotateTransform(i == 1 ? 4 : -3.5));
                t.Children.Add(new TranslateTransform(i * 5, i * 3));
                back.RenderTransform = t;
                back.SetValue(Border.BackgroundProperty, B("Nc.Raised"));
                back.SetValue(Border.BorderBrushProperty, B("Nc.Line"));
                layers.Children.Add(back);
            }

            Size fit = FitThumb(_thumb);
            var picture = new Border { Width = fit.Width, Height = fit.Height, CornerRadius = new CornerRadius(6) };
            picture.SetValue(Border.BackgroundProperty, B("Nc.Canvas"));
            if (_thumb != null)
            {
                var img = new Image { Source = _thumb, Stretch = Stretch.Uniform, Clip = new RectangleGeometry(new Rect(0, 0, fit.Width, fit.Height), 6, 6) };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                picture.Child = img;
            }
            else
            {
                // no thumbnail (yet): the file type, large, the way the library shows a file it can't draw
                string ext = (System.IO.Path.GetExtension(_name ?? "") ?? "").TrimStart('.').ToUpperInvariant();
                var glyph = new TextBlock { Text = _count > 1 || ext.Length == 0 ? "FILES" : ext, FontSize = 20, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                glyph.SetValue(TextBlock.ForegroundProperty, B("Nc.TextMuted"));
                picture.Child = glyph;
            }

            var title = new TextBlock { Text = _title, FontSize = 12, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = fit.Width, Margin = new Thickness(2, 7, 2, 0) };
            title.SetValue(TextBlock.ForegroundProperty, B("Nc.Text"));

            _pillText = new TextBlock { FontSize = 11, FontWeight = FontWeights.SemiBold };
            _pill = new Border { CornerRadius = new CornerRadius(9), Padding = new Thickness(8, 1, 8, 2), Margin = new Thickness(0, 5, 0, 1), HorizontalAlignment = HorizontalAlignment.Left, Child = _pillText };

            var stack = new StackPanel();
            stack.Children.Add(picture);
            stack.Children.Add(title);
            stack.Children.Add(_pill);

            _card = new Border
            {
                CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1.5), Padding = new Thickness(7), Child = stack,
                Effect = new DropShadowEffect { BlurRadius = 18, ShadowDepth = 5, Direction = 290, Opacity = 0.38, Color = Colors.Black },
                RenderTransformOrigin = new Point(0, 0),
            };
            _card.SetValue(Border.BackgroundProperty, B("Nc.Panel"));
            _card.SetValue(Border.BorderBrushProperty, B("Nc.Accent"));
            layers.Children.Add(_card);

            if (_count > 1)
            {
                var n = new TextBlock { Text = _count > 99 ? "99+" : _count.ToString(), FontSize = 11, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                n.SetValue(TextBlock.ForegroundProperty, B("Nc.OnAccent"));
                var badge = new Border { MinWidth = 24, Height = 24, CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(2), Padding = new Thickness(5, 0, 5, 0), Child = n, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, -10, -10, 0) };
                badge.SetValue(Border.BackgroundProperty, B("Nc.Accent"));
                badge.SetValue(Border.BorderBrushProperty, B("Nc.Panel"));
                layers.Children.Add(badge);
            }

            ApplyAccepting();
            MakeWindow(layers);
        }

        /// <summary>The dragged thumbnail as it looked, lifted a little, with a stack behind it and a count for several, and the Copy pill on it.</summary>
        private void BuildItem()
        {
            var size = _item.Size;
            var layers = new Grid { Margin = ItemRoom };
            for (int i = Math.Min(_count, 3) - 1; i >= 1; i--)
            {
                var back = new Border { Width = size.Width, Height = size.Height, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), RenderTransformOrigin = new Point(0.5, 0.5) };
                var t = new TransformGroup();
                t.Children.Add(new RotateTransform(i == 1 ? 3 : -2.5));
                t.Children.Add(new TranslateTransform(i * 6, i * 5));
                back.RenderTransform = t;
                back.Background = B("Nc.Raised");
                back.BorderBrush = B("Nc.Line");
                layers.Children.Add(back);
            }

            var face = new Grid { Width = size.Width, Height = size.Height };
            var img = new Image { Source = _item.Picture, Stretch = Stretch.Fill, Width = size.Width, Height = size.Height };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            face.Children.Add(img);
            _pillText = new TextBlock { FontSize = 11, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
            _pill = new Border { CornerRadius = new CornerRadius(9), Padding = new Thickness(8, 1, 8, 2), Margin = new Thickness(6), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom, MaxWidth = Math.Max(40, size.Width - 12), Child = _pillText };
            face.Children.Add(_pill);

            _card = new Border
            {
                Child = face, CornerRadius = new CornerRadius(8),
                Effect = new DropShadowEffect { BlurRadius = 20, ShadowDepth = 6, Direction = 290, Opacity = 0.42, Color = Colors.Black },
                RenderTransformOrigin = new Point(_item.Grab.X / size.Width, _item.Grab.Y / size.Height),
            };
            layers.Children.Add(_card);

            if (_count > 1)
            {
                var n = new TextBlock { Text = _count > 99 ? "99+" : _count.ToString(), FontSize = 11, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Foreground = B("Nc.OnAccent") };
                var badge = new Border { MinWidth = 24, Height = 24, CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(2), Padding = new Thickness(5, 0, 5, 0), Child = n, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, -10, -10, 0), Background = B("Nc.Accent"), BorderBrush = B("Nc.Panel") };
                layers.Children.Add(badge);
            }

            ApplyAccepting();
            MakeWindow(layers);
        }

        private void MakeWindow(FrameworkElement layers)
        {
            var p = new HwndSourceParameters("NoCap drag preview", 1, 1)
            {
                WindowStyle = WS_POPUP,
                ExtendedWindowStyle = WS_EX_TOPMOST | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE,
                UsesPerPixelOpacity = true,
            };
            p.SetPosition(-32000, -32000);
            _source = new HwndSource(p);
            _source.AddHook(Hook);
            _source.SizeToContent = SizeToContent.WidthAndHeight;
            _source.RootVisual = layers;
            layers.UpdateLayout();
            _cardSize = new Size(_card.ActualWidth, _card.ActualHeight);
            _handle = _source.Handle;
        }

        /// <summary>Builds the card for a drag, or null (logged) when it can't be made: the drag goes ahead without it.</summary>
        public static DragPreview TryCreate(ImageSource thumb, IList<string> paths, DragItem item = null)
        {
            try { return new DragPreview(thumb, paths.Count > 0 ? System.IO.Path.GetFileName(paths[0]) : "", paths.Count, item); }
            catch (Exception ex) { Log.Warn("Drag preview: " + ex.Message); return null; }
        }

        /// <summary>The thumbnail's size on the card: the picture's shape, at most 176×116, at least 120 wide.</summary>
        internal static Size FitThumb(ImageSource thumb)
        {
            double w = 0, h = 0;
            if (thumb is BitmapSource b) { w = b.PixelWidth; h = b.PixelHeight; }
            else if (thumb != null) { w = thumb.Width; h = thumb.Height; }
            if (w <= 0 || h <= 0 || double.IsNaN(w) || double.IsNaN(h)) return new Size(MaxThumbWidth, MaxThumbHeight * 0.75);
            double scale = Math.Min(MaxThumbWidth / w, MaxThumbHeight / h);
            return new Size(Math.Round(Math.Max(MinThumbWidth, Math.Min(MaxThumbWidth, w * scale))), Math.Round(Math.Max(MinThumbHeight, Math.Min(MaxThumbHeight, h * scale))));
        }

        private IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_NCHITTEST) { handled = true; return new IntPtr(HTTRANSPARENT); }
            if (msg == WM_MOUSEACTIVATE) { handled = true; return new IntPtr(MA_NOACTIVATE); }
            return IntPtr.Zero;
        }

        /// <summary>Tells the card whether the place under the pointer takes the drop (any thread; it redraws on its own thread).</summary>
        public void SetAccepting(bool accepting)
        {
            _accepting = accepting ? 1 : 0;
            if (accepting) EverAccepted = true;
            _pillTextValue = accepting ? "+ " + CopyText : NotHereText;
        }

        private void ApplyAccepting()
        {
            int a = _accepting;
            if (a == _shownAccepting || _pillText == null || _pill == null) return;
            _shownAccepting = a;
            bool on = a == 1;
            _pillText.Text = on ? "+ " + CopyText : NotHereText;
            _pill.Background = B(on ? "Nc.Accent" : "Nc.Raised");
            _pillText.Foreground = B(on ? "Nc.OnAccent" : "Nc.TextMuted");
            _card.Opacity = on ? 1 : (_item != null ? 0.8 : 0.88);
        }

        /// <summary>Starts showing the card at the pointer (any thread); it pops in where Windows animations are on.</summary>
        public void Show() => _showRequested = true;

        /// <summary>Kept for callers: the card follows the pointer by itself; this only passes on whether the drop is taken.</summary>
        public void Follow(bool? accepting) { if (accepting.HasValue) SetAccepting(accepting.Value); }

        private void Tick()
        {
            if (_closing || _source == null || _source.IsDisposed) return;
            ApplyAccepting();
            if (!_showRequested) return;
            if (!Native.GetCursorPos(out var pt)) return;
            double s = _source.CompositionTarget?.TransformToDevice.M11 ?? 1;
            GetWindowRect(_handle, out var r);
            int w = r.Right - r.Left, h = r.Bottom - r.Top;
            if (_item != null) { TickItem(pt, s); return; }
            int x = pt.X + (int)Math.Round((PointerOffset.X - Room.Left) * s);
            int y = pt.Y + (int)Math.Round((PointerOffset.Y - Room.Top) * s);
            var screen = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point(pt.X, pt.Y)).Bounds;
            bool flipX = x + w > screen.Right, flipY = y + h > screen.Bottom;
            if (flipX) x = pt.X - w - (int)Math.Round(4 * s);
            if (flipY) y = pt.Y - h - (int)Math.Round(4 * s);
            if (pt.X >= x && pt.X < x + w && pt.Y >= y && pt.Y < y + h) StayedOffPointer = false;
            // from the hot spot to the card's nearest corner (its top-left, or the corner it flipped to)
            double dx = flipX ? pt.X - (x + w - Room.Right * s) : x + Room.Left * s - pt.X;
            double dy = flipY ? pt.Y - (y + h - Room.Bottom * s) : y + Room.Top * s - pt.Y;
            LastDistance = Math.Max(Math.Abs(dx), Math.Abs(dy));
            if (!Shown)
            {
                Shown = true;
                _x = x; _y = y;
                if (Animate ?? SystemParameters.ClientAreaAnimation)
                {
                    var ease = new QuadraticEase { EasingMode = EasingMode.EaseOut };
                    var scale = new ScaleTransform(0.9, 0.9);
                    _card.RenderTransform = scale;
                    var grow = new DoubleAnimation(0.9, 1, TimeSpan.FromMilliseconds(140)) { EasingFunction = ease };
                    scale.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
                    scale.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
                    ((UIElement)_source.RootVisual).BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(120)) { EasingFunction = ease });
                }
                SetWindowPos(_handle, HWND_TOPMOST, x, y, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW);
                return;
            }
            if (x == _x && y == _y) return;
            _x = x; _y = y;
            SetWindowPos(_handle, HWND_TOPMOST, x, y, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE);
            Moves++;
        }

        /// <summary>The dragged item keeps the spot it was grabbed under the pointer, so it moves exactly as if held.</summary>
        private void TickItem(Native.POINT pt, double s)
        {
            int x = pt.X - (int)Math.Round((ItemRoom.Left + _item.Grab.X) * s);
            int y = pt.Y - (int)Math.Round((ItemRoom.Top + _item.Grab.Y) * s);
            // how far the grabbed spot is from the pointer (rounding only)
            LastDistance = Math.Max(Math.Abs(x + (ItemRoom.Left + _item.Grab.X) * s - pt.X), Math.Abs(y + (ItemRoom.Top + _item.Grab.Y) * s - pt.Y));
            if (!Shown)
            {
                Shown = true;
                _x = x; _y = y;
                var lift = new ScaleTransform(1, 1);
                _card.RenderTransform = lift;
                if (Animate ?? SystemParameters.ClientAreaAnimation)
                {
                    // it rises off the strip: grows a touch round the grabbed spot
                    var ease = new QuadraticEase { EasingMode = EasingMode.EaseOut };
                    var grow = new DoubleAnimation(1, 1.05, TimeSpan.FromMilliseconds(130)) { EasingFunction = ease };
                    lift.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
                    lift.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
                }
                else { lift.ScaleX = lift.ScaleY = 1.05; }
                SetWindowPos(_handle, HWND_TOPMOST, x, y, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW);
                return;
            }
            if (x == _x && y == _y) return;
            _x = x; _y = y;
            SetWindowPos(_handle, HWND_TOPMOST, x, y, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE);
            Moves++;
        }

        private void Close()
        {
            try { _timer?.Stop(); } catch (Exception) { }
            try { if (_source != null && !_source.IsDisposed) _source.Dispose(); } catch (Exception ex) { Log.Warn("Drag preview close: " + ex.Message); }
        }

        /// <summary>Closes the card and its thread (waits up to a second so the window is gone when this returns).</summary>
        public void Dispose()
        {
            _closing = true;
            try
            {
                _ready.Wait(1000); // its dispatcher exists once the card is made; a shutdown queued before Run still ends it
                var d = _dispatcher;
                if (d != null && !d.HasShutdownStarted) d.BeginInvokeShutdown(DispatcherPriority.Send);
                if (_thread.IsAlive) _thread.Join(1000);
            }
            catch (Exception ex) { Log.Warn("Drag preview close: " + ex.Message); }
        }
    }
}
