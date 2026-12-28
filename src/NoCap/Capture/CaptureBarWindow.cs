using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using NoCap.Editor;
using NoCap.Recording;
using NoCap.Themes;
using NoCap.Ui;
using Drawing = System.Drawing;

namespace NoCap.Capture
{
    /// <summary>What the capture bar can ask of the app. The self-test fills it with fakes.</summary>
    internal sealed class CaptureBarHost
    {
        public Action<CaptureAction, int> Capture = (a, d) => { };
        /// <summary>Whether an action can run on this PC (recording needs its area, grab text needs Windows 10 OCR).</summary>
        public Func<CaptureAction, bool> CanRun = a => true;
        /// <summary>True while a capture or recording is running; the bar stays hidden until it ends.</summary>
        public Func<bool> Busy = () => false;
        public Action OpenEditor = () => { }, OpenLibrary = () => { }, OpenSettings = () => { }, OpenFolder = () => { }, Save = () => { }, TurnOff = () => { };
        public Action<string> OpenFile = p => { };
    }

    /// <summary>
    /// The capture bar: a small tab at the edge of the screen that opens into a row of capture buttons when the pointer
    /// comes near (region, window, full screen, scrolling, video, GIF, a delay, recent captures, the editor and the
    /// library). It can be dragged to any edge of any screen, never takes the focus from the window you're about to
    /// capture, is left out of captures where Windows allows it, and hides while a capture or recording runs.
    /// Placement is in physical pixels (NoCap is per-monitor DPI aware).
    /// </summary>
    internal sealed class CaptureBarWindow : Window
    {
        public static readonly int[] DelayChoices = { 0, 3, 5, 10 };
        public static readonly string[] Edges = { "Top", "Bottom", "Left", "Right" };

        // 16 x 16 glyphs in the style of Ui/Icons
        internal const string RegionGlyph = "M2,5.5 V2 H5.5 M10.5,2 H14 V5.5 M14,10.5 V14 H10.5 M5.5,14 H2 V10.5 M6,8 H10 M8,6 V10";
        internal const string WindowGlyph = "M1.5,2.5 H14.5 V13.5 H1.5 Z M1.5,5.5 H14.5";
        internal const string ScreenGlyph = "M1.5,2.5 H14.5 V11.5 H1.5 Z M5.5,14.5 H10.5 M8,11.5 V14.5";
        internal const string ScrollGlyph = "M3.5,1.5 H12.5 V14.5 H3.5 Z M8,4.5 V11 M5.8,8.8 L8,11 L10.2,8.8";
        internal const string DelayGlyph = "M8,2 A6,6 0 1 0 8,14 A6,6 0 1 0 8,2 Z M8,4.5 V8 L10.5,9.5";
        internal const string RecentGlyph = "M5,5.5 H14.5 V13.5 H5 Z M2,10.5 V2.5 H11.5";
        internal const string MoreGlyph = "M3,7 A1,1 0 1 0 3,9 A1,1 0 1 0 3,7 Z M8,7 A1,1 0 1 0 8,9 A1,1 0 1 0 8,7 Z M13,7 A1,1 0 1 0 13,9 A1,1 0 1 0 13,7 Z";

        private readonly AppSettings _settings;
        private readonly CaptureBarHost _host;
        private readonly DockPanel _dock = new DockPanel();
        private readonly Rectangle _accent = new Rectangle();
        private readonly Border _frame = new Border();
        private readonly FrameworkElement _tab;
        private readonly StackPanel _items = new StackPanel();
        private readonly Dictionary<string, ToggleButton> _buttons = new Dictionary<string, ToggleButton>();
        private readonly DispatcherTimer _openTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
        private readonly DispatcherTimer _closeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        private readonly DispatcherTimer _returnTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        private DateTime _hiddenAt;
        private Popup _recent;
        private WrapPanel _recentList;
        private TextBlock _recentEmpty;
        private ContextMenu _menu;
        private bool _expanded, _dragging, _placing, _closing;
        private Drawing.Point _dragOffset;
        private IntPtr _hwnd;

        /// <summary>Where the bar was last put, in screen pixels (test hook).</summary>
        internal Drawing.Rectangle LastBounds { get; private set; }
        /// <summary>The working area of the screen it sits on, in pixels (test hook).</summary>
        internal Drawing.Rectangle LastWorkArea { get; private set; }
        internal bool Expanded => _expanded;
        internal bool Excluded { get; private set; }
        internal bool WaitingForCapture => _returnTimer.IsEnabled;
        internal Popup RecentPopup => _recent;
        internal ContextMenu MoreMenu => _menu;
        internal IReadOnlyDictionary<string, ToggleButton> Buttons => _buttons;
        /// <summary>The recent captures' buttons once loaded (test hook).</summary>
        internal IEnumerable<Button> RecentItems => _recentList?.Children.OfType<Button>() ?? Enumerable.Empty<Button>();
        internal Task RecentLoaded { get; private set; } = Task.CompletedTask;

        public CaptureBarWindow(AppSettings settings, CaptureBarHost host)
        {
            _settings = settings;
            _host = host;
            Title = "NoCap capture bar";
            Style = (Style)Application.Current.Resources["NcWindow"];
            Icon = AppIcons.WindowIcon;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            SizeToContent = SizeToContent.WidthAndHeight;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            Focusable = false;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = -32000; Top = -32000; // placed in pixels once it has a handle
            UseLayoutRounding = true;
            AutomationProperties.SetName(this, "NoCap capture bar");

            _accent.SetResourceReference(Shape.FillProperty, "Nc.Accent");
            _frame.SetResourceReference(Border.BackgroundProperty, "Nc.Panel");
            _frame.SetResourceReference(Border.BorderBrushProperty, "Nc.Line");
            _tab = BuildTab();
            BuildItems();
            _dock.Children.Add(_accent);
            _dock.Children.Add(_frame);
            Content = _dock;
            Arrange(false);

            _openTimer.Tick += (s, e) => { _openTimer.Stop(); Expand(); };
            _closeTimer.Tick += (s, e) => { _closeTimer.Stop(); if (!KeepsOpenNow) Collapse(); };
            _returnTimer.Tick += (s, e) => ReturnAfterCapture();
            MouseEnter += (s, e) => { _closeTimer.Stop(); if (!_expanded && !_dragging) _openTimer.Start(); };
            MouseLeave += (s, e) => { _openTimer.Stop(); if (_expanded && !KeepsOpenNow) _closeTimer.Start(); };
            SizeChanged += (s, e) => Place();
            DpiChanged += (s, e) => Dispatcher.BeginInvoke(new Action(Place), DispatcherPriority.Render);
            SourceInitialized += (s, e) =>
            {
                _hwnd = new WindowInteropHelper(this).Handle;
                int ex = GetWindowLong(_hwnd, GWL_EXSTYLE);
                SetWindowLong(_hwnd, GWL_EXSTYLE, ex | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE);
                ThemeManager.ApplyTitleBar(this);
                Excluded = CaptureExclusion.TryExclude(_hwnd);
                Place();
            };
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
            Closing += (s, e) => _closing = true;
            Closed += (s, e) =>
            {
                Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
                _openTimer.Stop(); _closeTimer.Stop(); _returnTimer.Stop();
                if (_recent != null) _recent.IsOpen = false;
            };
            if (settings.CaptureBarKeepOpen) _expanded = true;
            Arrange(_expanded);
        }

        // ---------------- settings ----------------

        public string Edge => NormalizeEdge(_settings.CaptureBarEdge);
        public bool Vertical => Edge == "Left" || Edge == "Right";
        public int Delay => DelayChoices.Contains(_settings.CaptureBarDelay) ? _settings.CaptureBarDelay : 0;

        internal static string NormalizeEdge(string edge) => Edges.FirstOrDefault(x => string.Equals(x, edge, StringComparison.OrdinalIgnoreCase)) ?? "Top";

        private bool KeepsOpenNow => _settings.CaptureBarKeepOpen || _dragging || (_recent?.IsOpen ?? false) || (_menu?.IsOpen ?? false) || IsMouseOver;

        /// <summary>Docks the bar at another edge (keeps its place along the edge).</summary>
        public void SetEdge(string edge)
        {
            _settings.CaptureBarEdge = NormalizeEdge(edge);
            _host.Save();
            Arrange(_expanded);
        }

        public void SetKeepOpen(bool keep)
        {
            _settings.CaptureBarKeepOpen = keep;
            _host.Save();
            if (keep) Expand(); else if (!IsMouseOver) Collapse();
        }

        /// <summary>The settings changed somewhere else (Settings window, tray): follow them.</summary>
        public void Refresh()
        {
            UpdateDelayButton();
            UpdateAvailability();
            Arrange(_settings.CaptureBarKeepOpen || _expanded);
        }

        // ---------------- building ----------------

        private FrameworkElement BuildTab()
        {
            var icon = Icons.Make(Icons.Camera, 13);
            var host = new Border { Child = icon, Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = "NoCap capture bar" };
            host.SetResourceReference(TextElement.ForegroundProperty, "Nc.AccentText");
            host.MouseLeftButtonUp += (s, e) => { _openTimer.Stop(); Expand(); };
            AutomationProperties.SetName(host, "Open the capture bar");
            return host;
        }

        private void BuildItems()
        {
            _items.Children.Add(BuildGrip());
            Add("region", RegionGlyph, "Region", "Capture a region, a window or a part of one", () => Run(CaptureAction.Region), accent: true);
            Add("window", WindowGlyph, "Window", "Capture the window you were working in", () => Run(CaptureAction.ActiveWindow));
            Add("screen", ScreenGlyph, "Screen", "Capture the full screen", () => Run(CaptureAction.FullScreen));
            Add("scrolling", ScrollGlyph, "Scrolling", "Scrolling capture: a whole page, list or chat", () => Run(CaptureAction.Scrolling));
            _items.Children.Add(Divider());
            Add("video", RecIcons.Film, "Video", "Record a video (MP4)", () => Run(CaptureAction.RecordVideo, useDelay: false));
            Add("gif", RecIcons.Gif, "GIF", "Record an animated GIF", () => Run(CaptureAction.RecordGif, useDelay: false));
            _items.Children.Add(Divider());
            Add("delay", DelayGlyph, "No delay", "Wait before capturing (click to change: off, 3, 5 or 10 seconds)", CycleDelay);
            Add("recent", RecentGlyph, "Recent", "Your latest captures", ToggleRecent);
            _items.Children.Add(Divider());
            AddImage("editor", AppIcons.EditorIcon, "Editor", "Open the NoCap Editor", () => { Collapse(); _host.OpenEditor(); });
            AddImage("library", AppIcons.LibraryIcon, "Library", "Open the NoCap Library", () => { Collapse(); _host.OpenLibrary(); });
            Add("more", MoreGlyph, "More", "More captures and capture bar options", ShowMore);
            UpdateDelayButton();
            UpdateAvailability();
        }

        private FrameworkElement BuildGrip()
        {
            var dots = new UniformGrid { Rows = 3, Columns = 2, Width = 8, Height = 13 };
            for (int i = 0; i < 6; i++)
            {
                var d = new Ellipse { Width = 2.6, Height = 2.6 };
                d.SetResourceReference(Shape.FillProperty, "Nc.TextMuted");
                dots.Children.Add(d);
            }
            var grip = new Border { Child = dots, Background = Brushes.Transparent, Cursor = Cursors.SizeAll, Padding = new Thickness(6), ToolTip = "Drag to any edge of the screen", Tag = "grip" };
            AutomationProperties.SetName(grip, "Move the capture bar");
            grip.MouseLeftButtonDown += (s, e) => StartDrag(grip, e);
            grip.MouseMove += (s, e) => { if (_dragging) DragTo(CursorPos()); };
            grip.MouseLeftButtonUp += (s, e) => { if (_dragging) EndDrag(grip, CursorPos()); };
            grip.LostMouseCapture += (s, e) => { if (_dragging) EndDrag(grip, CursorPos()); };
            return grip;
        }

        private ToggleButton Add(string id, string glyph, string label, string tip, Action click, bool accent = false)
        {
            var icon = Icons.Make(glyph, 18);
            if (accent) icon.SetResourceReference(TextElement.ForegroundProperty, "Nc.AccentText");
            return AddButton(id, icon, label, tip, click);
        }

        private ToggleButton AddImage(string id, ImageSource image, string label, string tip, Action click) =>
            AddButton(id, new Image { Source = image, Width = 18, Height = 18 }, label, tip, click);

        private ToggleButton AddButton(string id, FrameworkElement icon, string label, string tip, Action click)
        {
            icon.HorizontalAlignment = HorizontalAlignment.Center;
            var text = new TextBlock { Text = label, FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 3, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
            text.SetResourceReference(TextBlock.ForegroundProperty, "Nc.Text");
            var b = new ToggleButton
            {
                Style = (Style)Application.Current.Resources["Nc.Tool"],
                Content = new StackPanel { Children = { icon, text } },
                Width = 58, Height = 50, Padding = new Thickness(2), Margin = new Thickness(1),
                HorizontalContentAlignment = HorizontalAlignment.Center, Focusable = false, Tag = id, ToolTip = tip,
            };
            AutomationProperties.SetName(b, label);
            AutomationProperties.SetHelpText(b, tip);
            b.Click += (s, e) =>
            {
                b.IsChecked = false;
                try { click(); }
                catch (Exception ex) { Log.Error("Capture bar '" + id + "' failed", ex); }
                if (id == "delay") UpdateDelayButton();
                if (id == "recent") b.IsChecked = _recent?.IsOpen == true;
            };
            _buttons[id] = b;
            _items.Children.Add(b);
            return b;
        }

        private FrameworkElement Divider()
        {
            var r = new Rectangle { Tag = "divider" };
            r.SetResourceReference(Shape.FillProperty, "Nc.Line");
            return r;
        }

        private static void SetLabel(ToggleButton b, string label)
        {
            if (b.Content is StackPanel sp && sp.Children.Count > 1 && sp.Children[1] is TextBlock t) t.Text = label;
            AutomationProperties.SetName(b, label);
        }

        internal static string LabelOf(ToggleButton b) => b.Content is StackPanel sp && sp.Children.Count > 1 && sp.Children[1] is TextBlock t ? t.Text : null;

        private void UpdateDelayButton()
        {
            if (!_buttons.TryGetValue("delay", out var b)) return;
            int d = Delay;
            SetLabel(b, d == 0 ? "No delay" : d + " s delay");
            b.IsChecked = d > 0;
            b.ToolTip = d == 0 ? "Captures start right away. Click to wait 3 seconds first." : "Captures from this bar wait " + d + " seconds. Click to change.";
        }

        private void UpdateAvailability()
        {
            _buttons["video"].Visibility = _host.CanRun(CaptureAction.RecordVideo) ? Visibility.Visible : Visibility.Collapsed;
            _buttons["gif"].Visibility = _host.CanRun(CaptureAction.RecordGif) ? Visibility.Visible : Visibility.Collapsed;
        }

        // ---------------- layout ----------------

        /// <summary>Lays the bar out for its edge: the accent line along the screen edge, buttons across or down.</summary>
        private void Arrange(bool expanded)
        {
            _expanded = expanded;
            string edge = Edge;
            bool vertical = Vertical;
            var dock = edge == "Top" ? Dock.Top : edge == "Bottom" ? Dock.Bottom : edge == "Left" ? Dock.Left : Dock.Right;
            DockPanel.SetDock(_accent, dock);
            _accent.Width = vertical ? 3 : double.NaN;
            _accent.Height = vertical ? double.NaN : 3;
            _frame.BorderThickness = new Thickness(edge == "Left" ? 0 : 1, edge == "Top" ? 0 : 1, edge == "Right" ? 0 : 1, edge == "Bottom" ? 0 : 1);
            _items.Orientation = vertical ? Orientation.Vertical : Orientation.Horizontal;
            foreach (var r in _items.Children.OfType<Rectangle>())
            {
                r.Width = vertical ? 40 : 1;
                r.Height = vertical ? 1 : 40;
                r.Margin = vertical ? new Thickness(8, 3, 8, 3) : new Thickness(3, 8, 3, 8);
            }
            if (expanded)
            {
                _frame.Child = _items;
                _frame.Padding = new Thickness(3);
                _tab.Width = _tab.Height = double.NaN;
            }
            else
            {
                _frame.Child = _tab;
                _frame.Padding = new Thickness(0);
                _tab.Width = vertical ? 18 : 48;
                _tab.Height = vertical ? 48 : 18;
            }
            UpdateLayout();
            Place();
        }

        public void Expand()
        {
            _openTimer.Stop();
            if (_expanded || _closing) return;
            UpdateAvailability();
            Arrange(true);
        }

        public void Collapse()
        {
            _closeTimer.Stop();
            if (_recent != null) _recent.IsOpen = false;
            if (_menu != null) _menu.IsOpen = false;
            if (!_expanded || _closing || _settings.CaptureBarKeepOpen || _dragging) return;
            Arrange(false);
        }

        /// <summary>Puts the bar against its edge on its screen, in pixels.</summary>
        public void Place()
        {
            if (_hwnd == IntPtr.Zero || _placing || _dragging || _closing) return;
            _placing = true;
            try
            {
                if (!GetWindowRect(_hwnd, out RECT wr)) return;
                int w = wr.Right - wr.Left, h = wr.Bottom - wr.Top;
                var wa = FindScreen(_settings.CaptureBarScreen).WorkingArea;
                var p = Position(wa, Edge, _settings.CaptureBarPosition, w, h);
                SetWindowPos(_hwnd, HWND_TOPMOST, p.X, p.Y, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE);
                LastBounds = new Drawing.Rectangle(p, new Drawing.Size(w, h));
                LastWorkArea = wa;
            }
            finally { _placing = false; }
        }

        /// <summary>Top-left corner for a bar of w x h pixels on that edge of a working area, centred at the fraction along it.</summary>
        internal static Drawing.Point Position(Drawing.Rectangle wa, string edge, double along, int w, int h)
        {
            if (double.IsNaN(along)) along = 0.5;
            along = Math.Max(0, Math.Min(1, along));
            int x, y;
            switch (NormalizeEdge(edge))
            {
                case "Bottom": x = wa.Left + (int)Math.Round(along * wa.Width) - w / 2; y = wa.Bottom - h; break;
                case "Left": x = wa.Left; y = wa.Top + (int)Math.Round(along * wa.Height) - h / 2; break;
                case "Right": x = wa.Right - w; y = wa.Top + (int)Math.Round(along * wa.Height) - h / 2; break;
                default: x = wa.Left + (int)Math.Round(along * wa.Width) - w / 2; y = wa.Top; break;
            }
            x = Math.Max(wa.Left, Math.Min(wa.Right - w, x));
            y = Math.Max(wa.Top, Math.Min(wa.Bottom - h, y));
            return new Drawing.Point(x, y);
        }

        /// <summary>The edge nearest a point in a working area and how far along it the point is (0..1).</summary>
        internal static (string Edge, double Along) Snap(Drawing.Rectangle wa, Drawing.Point p)
        {
            int left = Math.Abs(p.X - wa.Left), right = Math.Abs(wa.Right - p.X), top = Math.Abs(p.Y - wa.Top), bottom = Math.Abs(wa.Bottom - p.Y);
            int min = Math.Min(Math.Min(left, right), Math.Min(top, bottom));
            double alongX = wa.Width <= 0 ? 0.5 : Math.Max(0, Math.Min(1, (p.X - wa.Left) / (double)wa.Width));
            double alongY = wa.Height <= 0 ? 0.5 : Math.Max(0, Math.Min(1, (p.Y - wa.Top) / (double)wa.Height));
            if (min == top) return ("Top", alongX);
            if (min == bottom) return ("Bottom", alongX);
            if (min == left) return ("Left", alongY);
            return ("Right", alongY);
        }

        internal static System.Windows.Forms.Screen FindScreen(string device)
        {
            var all = System.Windows.Forms.Screen.AllScreens;
            return all.FirstOrDefault(s => !string.IsNullOrEmpty(device) && string.Equals(s.DeviceName, device, StringComparison.OrdinalIgnoreCase))
                   ?? System.Windows.Forms.Screen.PrimaryScreen ?? all.First();
        }

        private void OnDisplayChanged(object sender, EventArgs e) => Dispatcher.BeginInvoke(new Action(Place), DispatcherPriority.Background);

        // ---------------- dragging ----------------

        private void StartDrag(UIElement grip, MouseButtonEventArgs e)
        {
            if (_hwnd == IntPtr.Zero || !GetWindowRect(_hwnd, out RECT wr)) return;
            var c = CursorPos();
            _dragOffset = new Drawing.Point(c.X - wr.Left, c.Y - wr.Top);
            _dragging = true;
            grip.CaptureMouse();
            e.Handled = true;
        }

        private void DragTo(Drawing.Point cursor) =>
            SetWindowPos(_hwnd, HWND_TOPMOST, cursor.X - _dragOffset.X, cursor.Y - _dragOffset.Y, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE);

        private void EndDrag(UIElement grip, Drawing.Point cursor)
        {
            _dragging = false;
            if (grip.IsMouseCaptured) grip.ReleaseMouseCapture();
            DropAt(cursor);
        }

        /// <summary>Docks the bar at the screen edge nearest a point (the end of a drag; test hook).</summary>
        internal void DropAt(Drawing.Point cursor)
        {
            var screen = System.Windows.Forms.Screen.FromPoint(cursor);
            var snap = Snap(screen.WorkingArea, cursor);
            _settings.CaptureBarScreen = screen.Primary ? "" : screen.DeviceName;
            _settings.CaptureBarEdge = snap.Edge;
            _settings.CaptureBarPosition = Math.Round(snap.Along, 4);
            _host.Save();
            Arrange(_expanded);
        }

        // ---------------- actions ----------------

        /// <summary>Starts a capture: the bar folds away and hides until the capture (or recording) is over.</summary>
        private void Run(CaptureAction action, bool useDelay = true)
        {
            int delay = useDelay ? Delay : 0;
            if (_recent != null) _recent.IsOpen = false;
            if (!_settings.CaptureBarKeepOpen) Arrange(false);
            Hide();
            _hiddenAt = DateTime.UtcNow;
            _host.Capture(action, delay);
            _returnTimer.Start();
        }

        private void ReturnAfterCapture()
        {
            if (_closing) { _returnTimer.Stop(); return; }
            if ((DateTime.UtcNow - _hiddenAt).TotalMilliseconds < 600 || _host.Busy()) return;
            _returnTimer.Stop();
            Show();
            Place();
        }

        private void CycleDelay()
        {
            int i = Array.IndexOf(DelayChoices, Delay);
            _settings.CaptureBarDelay = DelayChoices[(i + 1) % DelayChoices.Length];
            _host.Save();
        }

        private PlacementMode PopupSide() =>
            Edge == "Top" ? PlacementMode.Bottom : Edge == "Bottom" ? PlacementMode.Top : Edge == "Left" ? PlacementMode.Right : PlacementMode.Left;

        // ---------------- recent captures ----------------

        private void ToggleRecent()
        {
            if (_recent?.IsOpen == true) { _recent.IsOpen = false; return; }
            if (_recent == null) BuildRecent();
            _recent.PlacementTarget = _buttons["recent"];
            _recent.Placement = PopupSide();
            _recent.IsOpen = true;
            LoadRecent();
        }

        private void BuildRecent()
        {
            var heading = new TextBlock { Text = "Recent captures", FontWeight = FontWeights.SemiBold, Margin = new Thickness(4, 0, 0, 8) };
            heading.SetResourceReference(TextBlock.ForegroundProperty, "Nc.Text");
            _recentList = new WrapPanel { Width = 3 * 116 };
            _recentEmpty = new TextBlock { Text = "Loading...", Margin = new Thickness(4, 4, 4, 8), TextWrapping = TextWrapping.Wrap, MaxWidth = 3 * 116 };
            _recentEmpty.SetResourceReference(TextBlock.ForegroundProperty, "Nc.TextMuted");
            var folder = new Button { Content = Icons.WithText(Icons.Folder, "Captures folder"), Style = (Style)Application.Current.Resources["Nc.Link"], Tag = "folder" };
            folder.Click += (s, e) => { _recent.IsOpen = false; Collapse(); _host.OpenFolder(); };
            var library = new Button { Content = "Open the library", Style = (Style)Application.Current.Resources["Nc.Link"], Tag = "library" };
            library.Click += (s, e) => { _recent.IsOpen = false; Collapse(); _host.OpenLibrary(); };
            var links = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(-4, 6, 0, 0), Children = { folder, library } };
            var body = new StackPanel { Children = { heading, _recentEmpty, _recentList, links } };
            var card = new Border { Child = body, Padding = new Thickness(10), BorderThickness = new Thickness(1), Margin = new Thickness(0, 4, 0, 4) };
            card.SetResourceReference(Border.BackgroundProperty, "Nc.Panel");
            card.SetResourceReference(Border.BorderBrushProperty, "Nc.Line");
            card.SetResourceReference(TextElement.FontFamilyProperty, "UiFont");
            _recent = new Popup { Child = card, StaysOpen = false, AllowsTransparency = true, PopupAnimation = PopupAnimation.Fade };
            AutomationProperties.SetName(card, "Recent captures");
            _recent.Closed += (s, e) =>
            {
                if (_buttons.TryGetValue("recent", out var b)) b.IsChecked = false;
                if (!IsMouseOver && !_settings.CaptureBarKeepOpen) _closeTimer.Start();
            };
        }

        private void LoadRecent()
        {
            string folder = _settings.EffectiveCaptureFolder;
            _recentEmpty.Text = "Loading...";
            _recentEmpty.Visibility = Visibility.Visible;
            var presetFolders = CapturePresets.SaveFolders(_settings);
            var load = Task.Run(() => EditorWindow.FindRecent(folder, 72, presetFolders).Take(9).ToList());
            RecentLoaded = load.ContinueWith(t =>
            {
                var found = t.Status == TaskStatus.RanToCompletion ? t.Result : new List<(string Path, BitmapSource Thumb)>();
                Dispatcher.Invoke(() => ShowRecent(found));
            });
        }

        private void ShowRecent(List<(string Path, BitmapSource Thumb)> found)
        {
            _recentList.Children.Clear();
            _recentEmpty.Text = "No captures yet. They show here once you take one.";
            _recentEmpty.Visibility = found.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            foreach (var (path, thumb) in found)
            {
                string file = path;
                var img = new Image { Source = thumb, Stretch = Stretch.Uniform, Width = 104, Height = 64 };
                var name = new TextBlock { Text = System.IO.Path.GetFileNameWithoutExtension(file), FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis, Width = 104, Margin = new Thickness(0, 3, 0, 0) };
                name.SetResourceReference(TextBlock.ForegroundProperty, "Nc.TextMuted");
                var b = new Button { Content = new StackPanel { Children = { img, name } }, Padding = new Thickness(4), Margin = new Thickness(2), ToolTip = file, Tag = file, MinWidth = 0 };
                AutomationProperties.SetName(b, "Open " + System.IO.Path.GetFileName(file));
                b.Click += (s, e) => { _recent.IsOpen = false; Collapse(); _host.OpenFile(file); };
                _recentList.Children.Add(b);
            }
        }

        // ---------------- more ----------------

        private void ShowMore()
        {
            _menu = NcMenu.Create("Capture bar");
            NcMenu.Item(_menu, "multi", "Capture several areas", () => Run(CaptureAction.MultiRegion));
            NcMenu.Item(_menu, "fixed", "Capture fixed-size region", () => Run(CaptureAction.FixedRegion));
            NcMenu.Item(_menu, "last", "Capture last region", () => Run(CaptureAction.LastRegion));
            if (_host.CanRun(CaptureAction.GrabText)) NcMenu.Item(_menu, "text", "Grab text from a region", () => Run(CaptureAction.GrabText));
            NcMenu.Item(_menu, "open", "Open image file...", () => { Collapse(); _host.Capture(CaptureAction.OpenFile, 0); });
            NcMenu.Separator(_menu);
            var dock = NcMenu.Sub(_menu, "dock", "Dock at");
            foreach (var edge in Edges)
            {
                string e = edge;
                var mi = NcMenu.Item(dock, "edge-" + e.ToLowerInvariant(), e == "Top" ? "Top of the screen" : e == "Bottom" ? "Bottom of the screen" : e + " side", () => SetEdge(e));
                if (Edge == e) mi.Icon = Icons.Make(Icons.Check);
            }
            var keep = NcMenu.Item(_menu, "keep", "Keep it open", () => SetKeepOpen(!_settings.CaptureBarKeepOpen));
            if (_settings.CaptureBarKeepOpen) keep.Icon = Icons.Make(Icons.Check);
            NcMenu.Separator(_menu);
            NcMenu.Item(_menu, "settings", "Capture bar settings...", () => { Collapse(); _host.OpenSettings(); });
            NcMenu.Item(_menu, "hide", "Hide the capture bar", () => _host.TurnOff());
            _menu.Closed += (s, e) => { if (!IsMouseOver && !_settings.CaptureBarKeepOpen) _closeTimer.Start(); };
            _menu.PlacementTarget = _buttons["more"];
            _menu.Placement = PopupSide();
            _menu.IsOpen = true;
        }

        // ---------------- native ----------------

        private static Drawing.Point CursorPos() { GetCursorPos(out POINT p); return new Drawing.Point(p.X, p.Y); }

        private const int GWL_EXSTYLE = -20;
        private const uint SWP_NOSIZE = 0x0001, SWP_NOACTIVATE = 0x0010;
        private static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);

        /// <summary>The window's extended style (test hook).</summary>
        internal int ExStyle => _hwnd == IntPtr.Zero ? 0 : GetWindowLong(_hwnd, GWL_EXSTYLE);
        internal IntPtr Handle => _hwnd;

        [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT p);
        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hWnd, int index);
        [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hWnd, int index, int value);
    }
}
