using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Path = System.IO.Path;
using Microsoft.Win32;
using NoCap.Capture;
using NoCap.Library;
using NoCap.Themes;
using NoCap.Ui;

namespace NoCap.Editor
{
    /// <summary>
    /// Markup editor. Opens at the capture's real size, or the same aspect ratio fitted to the work area.
    /// Holds one or more images as tabs, each with its own undo history. Input handling is in EditorWindow.Input.cs,
    /// the properties panel and menus in EditorWindow.Panel.cs.
    /// </summary>
    internal sealed partial class EditorWindow : Window
    {
        private static readonly (string Name, string Hex)[] Palette =
        {
            ("Red", "#E53935"), ("Orange", "#FB8C00"), ("Yellow", "#FDD835"), ("Green", "#43A047"),
            ("Blue", "#1E88E5"), ("Purple", "#8E24AA"), ("Black", "#212121"), ("White", "#FFFFFF"),
        };

        private readonly AppSettings _settings;
        private readonly Action _saveSettings;
        private readonly List<EditorDocument> _docs = new List<EditorDocument>();
        private EditorDocument _doc;
        private bool _closing;

        // tool defaults (also what a new item gets)
        private Tool _tool = Tool.Select;
        private Color _colour;
        private double _stroke;
        private Color _fill;
        private string _font;
        private double _fontPx;
        private bool _shadow;
        private Color? _border;              // the tool's border colour (null = the kind's usual: a white ring on steps, none elsewhere)
        private double _borderWidth;         // 0 = the usual
        private LineStyle _borderLine;       // border, or outline of a rectangle, ellipse, callout or magnifier
        private double _dashLength, _dashGap; // px, 0 = the usual
        private double _feather;             // soft edge in px (0 = sharp)
        private double _glow;                // neon glow size in px (0 = off)
        private bool _combineNeonCores;
        private bool _stampNeonGlow;
        private double _glowStrength;        // neon intensity in % (0 = the usual)
        private ShapeKind _calloutShape = ShapeKind.Rounded;
        private ShapeKind _focusShape = ShapeKind.Ellipse;
        private double _magnifyZoom = 2;
        private string _stampId = "check";
        private byte[] _stampData;
        private bool _cutHorizontal = true;
        private double _zoom = 1;

        // visuals
        private readonly Grid _surface = new Grid { Focusable = true };
        private readonly Image _imageView = new Image { Stretch = Stretch.Fill };
        private readonly Canvas _layer = new Canvas { ClipToBounds = true };
        private readonly Canvas _editLayer = new Canvas();
        private readonly Canvas _overlay = new Canvas { IsHitTestVisible = false };
        private readonly ScaleTransform _scale = new ScaleTransform();
        private const double CanvasRailThickness = 18;
        private static readonly Lazy<Style> CanvasRailStyle = new Lazy<Style>(() =>
        {
            var dictionary = new ResourceDictionary { Source = new Uri("/NoCap;component/Editor/CanvasScrollBars.xaml", UriKind.Relative) };
            return (Style)dictionary["Nc.EditorScrollBar"];
        });
        private readonly ScrollViewer _scroller = new ScrollViewer { Name = "EditorCanvasScrollViewer", HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        private readonly Dictionary<Tool, ToggleButton> _toolButtons = new Dictionary<Tool, ToggleButton>();
        private readonly TextBlock _sizeText = new TextBlock();
        private readonly TextBlock _zoomText = new TextBlock();
        private readonly Button _pathButton;
        private readonly TextBlock _statusText = new TextBlock();
        private Button _undoButton, _redoButton, _redactButton, _grabButton, _recentToggle;
        private ToggleButton _themeToggle;
        private readonly Border _tabHost = new Border();
        private readonly StackPanel _tabPanel = new StackPanel { Orientation = Orientation.Horizontal };
        private readonly Border _recentHost = new Border();
        internal Button RecentLibraryButton { get; private set; }
        private readonly StackPanel _recentPanel = new StackPanel { Orientation = Orientation.Horizontal };
        private readonly StackPanel _props = new StackPanel();
        private int _recentGeneration;
        private DateTime _recentLoaded = DateTime.MinValue;

        public BitmapSource CurrentImage => _doc.Image;
        public IReadOnlyList<Annotation> Items => _doc.Items;
        public IReadOnlyList<EditorDocument> Tabs => _docs;
        public int ActiveTab => _docs.IndexOf(_doc);
        public Tool CurrentTool => _tool;

        /// <summary>Where the current tab's capture came from (null when opened from a file).</summary>
        public CaptureInfo Info { get; private set; }

        public EditorWindow(BitmapSource image, string savedPath, string title, AppSettings settings, Action saveSettings, CaptureInfo info = null, Annotation pointer = null, IList<Annotation> pieces = null, string savedHash = null)
        {
            if (image == null) throw new ArgumentNullException(nameof(image));
            _settings = settings;
            _saveSettings = saveSettings;
            Info = info;
            _colour = ImageOps.ParseColour(settings.EditorColor, Color.FromRgb(0xE5, 0x39, 0x35));
            _stroke = Math.Max(1, settings.EditorStroke);
            _fill = ImageOps.ParseColour(settings.EditorFill, Colors.Transparent);
            _font = string.IsNullOrWhiteSpace(settings.EditorFont) ? "Segoe UI" : settings.EditorFont;
            _fontPx = Math.Max(0, settings.EditorFontSize);
            _shadow = settings.EditorShadow;

            Style = (Style)Application.Current.Resources["NcWindow"];
            Icon = AppIcons.EditorIcon;
            MinWidth = 560; MinHeight = 460;
            ShowActivated = true;

            _pathButton = new Button { Style = (Style)Application.Current.Resources["Nc.Link"], MinHeight = 22, Padding = new Thickness(4, 0, 4, 0), ToolTip = "Click to open the folder. Right-click to copy the path." };
            _pathButton.Click += (s, e) => OpenSavedFolder();
            var pathMenu = NcMenu.Create("File path menu");
            NcMenu.Item(pathMenu, "openfolder", "_Open folder", OpenSavedFolder);
            NcMenu.Item(pathMenu, "copypath", "_Copy path", () => { var p = _doc.SavedPath ?? _doc.ProjectPath; if (p != null) Flash(ClipboardHelper.TrySetText(p) ? "Path copied" : "Clipboard busy, try again"); });
            _pathButton.ContextMenu = pathMenu;

            var root = new DockPanel { LastChildFill = true };
            root.Children.Add(BuildTabStrip());
            root.Children.Add(BuildToolbar());
            root.Children.Add(BuildGifToolbar());
            root.Children.Add(BuildStatusBar());
            root.Children.Add(BuildRecentStrip());
            root.Children.Add(_recentSplitter = MakeSplitter(horizontal: true));
            root.Children.Add(BuildPropertiesPanel());
            root.Children.Add(_panelSplitter = MakeSplitter(horizontal: false));

            KeyboardNavigation.SetIsTabStop(_surface, false);
            _surface.Children.Add(_imageView);
            _surface.Children.Add(_layer);
            _surface.Children.Add(_editLayer);
            _surface.Children.Add(_overlay);
            _surface.LayoutTransform = _scale;
            _surface.HorizontalAlignment = HorizontalAlignment.Center;
            _surface.VerticalAlignment = VerticalAlignment.Center;
            _surface.Background = Checkerboard();
            _surface.Cursor = Cursors.Cross;
            _imageView.SnapsToDevicePixels = true;
            _zoomText.Cursor = Cursors.Hand;
            _zoomText.MouseLeftButtonUp += (s, e) =>
            {
                if (_zoom == 1 && !_doc.FitMode) FitToWindow();
                else SetZoom(1);
                e.Handled = true;
            };
            var canvasHost = new Border { Padding = new Thickness(12), Child = _surface };
            canvasHost.SetResourceReference(Border.BackgroundProperty, "Nc.Canvas");
            // Only the canvas: the Recents strip, properties and other scroll viewers keep their normal rails.
            _scroller.Resources[typeof(System.Windows.Controls.Primitives.ScrollBar)] = CanvasRailStyle.Value;
            // WPF Track uses half of each local button metric as its minimum thumb length.
            _scroller.Resources[SystemParameters.VerticalScrollBarButtonHeightKey] = 48.0;
            _scroller.Resources[SystemParameters.HorizontalScrollBarButtonWidthKey] = 48.0;
            _scroller.Content = canvasHost;
            _scroller.SetResourceReference(Control.BackgroundProperty, "Nc.Canvas");
            root.Children.Add(_scroller);
            Content = root;

            _surface.MouseLeftButtonDown += OnDown;
            _surface.MouseMove += OnMove;
            _surface.MouseLeave += (s, e) => { if (_hover != null) { _hover = null; DrawSelection(); } };
            _surface.MouseLeftButtonUp += OnUp;
            _surface.LostMouseCapture += (s, e) => { if (_mode != DragMode.None) OnUp(s, null); };
            _scroller.PreviewMouseWheel += OnWheel;
            PreviewKeyDown += OnKey;
            Closing += OnClosing;
            Closed += (s, e) => { _closing = true; _autoSaveTimer?.Stop(); CloseGif(); ThemeManager.Changed -= OnThemeChanged; NoCap.Library.LibraryIndex.FavouriteChanged -= OnFavouriteChanged; };
            NoCap.Library.LibraryIndex.FavouriteChanged += OnFavouriteChanged;
            SourceInitialized += (s, e) => { ThemeManager.ApplyTitleBar(this); EditorIdentity.Attach(this); };
            ThemeManager.Changed += OnThemeChanged;
            Loaded += (s, e) => RefreshRecent(force: true);
            InitDropAndPaste();
            InitPan();
            InitMenusAndRecentScroll();
            Activated += (s, e) => { RefreshSmartButtons(); if ((DateTime.Now - _recentLoaded).TotalSeconds > 8) RefreshRecent(force: false); };
            ContentRendered += (s, e) => FitAfterLayout();
            _scroller.SizeChanged += (s, e) => RefitIfFollowing();

            _doc = new EditorDocument { Image = ImageOps.Normalize(image), SavedPath = savedPath, Title = title, Info = info, SavedHash = savedHash };
            // A fresh capture has the base pixels and markup in memory. Existing files still validate and reload history.
            if (savedHash == null) RestoreCaptureHistory(_doc);
            // the areas of a multi-area capture, each its own piece (unless the saved edit history already has them)
            if (pieces != null && !_doc.Items.Any(a => a.IsPiece)) foreach (var piece in pieces) _doc.Items.Add(piece.Clone());
            if (pointer != null && !_doc.Items.Any(a => a.IsCapturedPointer)) _doc.Items.Add(pointer.Clone());
            Info = _doc.Info;
            _docs.Add(_doc);
            LoadImage();
            SelectTool(Tool.Select); // his rule: Select, move and resize is the tool at open
            SizeToCapture();
            UpdateTitleAndPath();
            RefreshTabs();
            RefreshSmartButtons();
        }

        private static Brush Checkerboard()
        {
            var g = new DrawingGroup();
            g.Children.Add(new GeometryDrawing(new SolidColorBrush(Color.FromRgb(0xFF, 0xFF, 0xFF)), null, new RectangleGeometry(new Rect(0, 0, 16, 16))));
            var dark = new GeometryGroup();
            dark.Children.Add(new RectangleGeometry(new Rect(0, 0, 8, 8)));
            dark.Children.Add(new RectangleGeometry(new Rect(8, 8, 8, 8)));
            g.Children.Add(new GeometryDrawing(new SolidColorBrush(Color.FromRgb(0xE3, 0xE3, 0xE3)), null, dark));
            var b = new DrawingBrush(g) { TileMode = TileMode.Tile, Viewport = new Rect(0, 0, 16, 16), ViewportUnits = BrushMappingMode.Absolute };
            b.Freeze();
            return b;
        }

        // ---------- layout ----------

        private UIElement BuildTabStrip()
        {
            _tabHost.BorderThickness = new Thickness(0, 0, 0, 1);
            _tabHost.Padding = new Thickness(6, 4, 6, 0);
            _tabHost.SetResourceReference(Border.BackgroundProperty, "Nc.Ground");
            _tabHost.SetResourceReference(Border.BorderBrushProperty, "Nc.Line");
            DockPanel.SetDock(_tabHost, Dock.Top);
            _tabHost.Child = new ScrollViewer { Content = _tabPanel, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
            _tabHost.Visibility = Visibility.Collapsed;
            return _tabHost;
        }

        private UIElement BuildToolbar()
        {
            var bar = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(8, 6, 8, 6) };
            bar.SetResourceReference(Border.BackgroundProperty, "Nc.Panel");
            bar.SetResourceReference(Border.BorderBrushProperty, "Nc.Line");
            DockPanel.SetDock(bar, Dock.Top);

            _moreButton = MenuButton(EditorIcons.Chevron, "More tools", () => ShowToolbarMore());
            ((StackPanel)_moreButton.Content).Children.RemoveAt(1); // one chevron is enough
            ((StackPanel)_moreButton.Content).Children.Insert(0, new TextBlock { Text = "More", Margin = new Thickness(0, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center });
            _toolbarPanel = new OverflowPanel(_moreButton) { Background = Brushes.Transparent };

            var items = _toolbarItems;
            items["select"] = AddTool(Tool.Select, Icons.Select, "Select, move and resize (V)");
            items["area"] = AddTool(Tool.Area, EditorIcons.SelectArea, "Select area: part of the picture to move, copy, cut or crop (Q)");
            items["arrow"] = AddTool(Tool.Arrow, Icons.Arrow, "Arrow (A)");
            items["line"] = AddTool(Tool.Line, Icons.Line, "Line (L)");
            items["rectangle"] = AddTool(Tool.Rectangle, Icons.Rectangle, "Rectangle (R)");
            items["ellipse"] = AddTool(Tool.Ellipse, Icons.Ellipse, "Ellipse (E)");
            items["pen"] = AddTool(Tool.Pen, EditorIcons.Pen, "Freehand pen (P)");
            items["pathpen"] = AddTool(Tool.PathPen, EditorIcons.PathPen, "Path pen (J)");
            items["highlight"] = AddTool(Tool.Highlight, Icons.Highlight, "Highlight (H)");
            items["text"] = AddTool(Tool.Text, Icons.Text, "Text (T)");
            items["callout"] = AddTool(Tool.Callout, EditorIcons.Callout, "Callout: text in a bubble with a tail you can drag (K)");
            items["step"] = AddTool(Tool.Step, Icons.Step, "Numbered step (N)");
            items["stamp"] = AddTool(Tool.Stamp, EditorIcons.Stamp, "Stamp (S)");
            items["blur"] = AddTool(Tool.Blur, EditorIcons.Blur, "Blur to hide details (B)");
            items["pixelate"] = AddTool(Tool.Pixelate, Icons.Pixelate, "Pixelate to hide details (X)");
            items["spotlight"] = AddTool(Tool.Spotlight, EditorIcons.Spotlight, "Spotlight: dim everything else (G)");
            items["magnify"] = AddTool(Tool.Magnify, EditorIcons.Magnify, "Magnify: drag over the area to enlarge (M)");
            items["crop"] = AddTool(Tool.Crop, Icons.Crop, "Crop (C)");
            items["cutout"] = AddTool(Tool.CutOut, EditorIcons.CutOut, "Cut out a strip (U)");
            Button imageMenu = null, effectsMenu = null;
            items["image"] = imageMenu = MenuButton(EditorIcons.ImageOps, "Image: merge, flatten, resize, rotate, flip, trim", () => ShowImageMenu(MenuAnchor(imageMenu)));
            items["effects"] = effectsMenu = MenuButton(EditorIcons.Effects, "Effects: border, shadow, torn edges and templates", () => ShowEffectsMenu(MenuAnchor(effectsMenu)));
            items["eyedropper"] = AddTool(Tool.Eyedropper, EditorIcons.Eyedropper, "Pick a colour from the image (I)");
            _redactButton = IconButton(EditorIcons.Redact, "Smart redact: hide emails, addresses and serial numbers", null);
            _redactButton.Click += async (s, e) => await SmartRedactAsync();
            items["redact"] = _redactButton;
            _grabButton = IconButton(EditorIcons.GrabText, "Grab text from the selected area, or the whole image if nothing is selected", null);
            _grabButton.Click += async (s, e) => await GrabCurrentTextAsync();
            items["grabtext"] = _grabButton;

            items["undo"] = _undoButton = IconButton(Icons.Undo, "Undo (Ctrl+Z)", Undo);
            items["redo"] = _redoButton = IconButton(Icons.Redo, "Redo (Ctrl+Y)", Redo);
            items["fit"] = IconButton(Icons.Fit, "Fit to window (Ctrl+0)", FitToWindow);
            var actual = new Button { Content = "1:1", ToolTip = "Actual pixels (Ctrl+1)", MinWidth = 40, Margin = new Thickness(2, 0, 2, 0) };
            actual.Click += (s, e) => SetZoom(1);
            AutomationName(actual, "Actual pixels");
            items["actual"] = actual;

            _themeToggle = new ToggleButton { Style = (Style)Application.Current.Resources["Nc.Tool"], ToolTip = "Switch light or dark theme", Margin = new Thickness(4, 0, 4, 0) };
            _themeToggle.Click += (s, e) => ToggleTheme();
            UpdateThemeToggle();
            AutomationName(_themeToggle, "Switch light or dark theme");
            items["theme"] = _themeToggle;
            items["open"] = IconButton(Icons.Folder, "Open an image or NoCap project in a new tab (Ctrl+O)", OpenWithDialog);
            items["clipboard"] = _clipboardButton = IconButton(EditorIcons.FromClipboard, "Open the picture on the clipboard in a new tab (Ctrl+V)", () => PasteAsTab());
            AutomationName(_clipboardButton, "Open image from clipboard");
            var library = IconButton(EditorIcons.Library, "Library: every capture, with search, tags and favourites", ShowLibrary);
            AutomationName(library, "Open the library");
            items["library"] = library;
            Button capture = null;
            capture = new Button { Content = Icons.WithText(Icons.Camera, "Capture"), ToolTip = "Take a new capture; it opens here as a tab", Margin = new Thickness(2, 0, 6, 0) };
            capture.Click += (s, e) => ShowCaptureMenu(MenuAnchor(capture));
            AutomationName(capture, "Capture");
            _menuIcons[capture] = Icons.Camera;
            if (StartCapture == null) capture.Visibility = Visibility.Collapsed;
            _captureButton = capture;
            items["capture"] = capture;
            Button send = null;
            send = new Button { Content = Icons.WithText(EditorIcons.Send, "Send to"), ToolTip = "Send the finished image to another app or place", Margin = new Thickness(2, 0, 6, 0) };
            send.Click += (s, e) => ShowSendTo(MenuAnchor(send));
            AutomationName(send, "Send to");
            _menuIcons[send] = EditorIcons.Send;
            items["send"] = send;
            items["guide"] = MakeGuideButton();
            var copy = new Button { Content = Icons.WithText(Icons.Copy, "Copy"), ToolTip = "Copy the finished image (Ctrl+C)", Margin = new Thickness(0, 0, 6, 0) };
            copy.Click += (s, e) => CopyToClipboard();
            AutomationName(copy, "Copy");
            _menuIcons[copy] = Icons.Copy;
            items["copy"] = copy;
            var saveAs = new Button { Content = Icons.WithText(Icons.Folder, "Save as"), ToolTip = "Save a copy, or a NoCap project that keeps the markup editable (Ctrl+Shift+S)", Margin = new Thickness(0, 0, 6, 0) };
            saveAs.Click += (s, e) => SaveAs();
            AutomationName(saveAs, "Save as");
            _menuIcons[saveAs] = Icons.Folder;
            items["saveas"] = saveAs;
            var save = new Button { Content = Icons.WithText(Icons.Save, "Save"), Style = (Style)Application.Current.Resources["Nc.Primary"], ToolTip = "Save changes (Ctrl+S)" };
            save.Click += (s, e) => Save();
            AutomationName(save, "Save");
            _menuIcons[save] = Icons.Save;
            items["save"] = save;

            ApplyToolbarLayout();
            InitToolbarCustomizing(bar);
            bar.Child = _toolbarPanel;
            return bar;
        }

        private UIElement Group(params UIElement[] children)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 1, 0, 1) };
            foreach (var c in children) sp.Children.Add(c);
            var sep = new Rectangle { Width = 1, Height = 22, Margin = new Thickness(6, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
            sep.SetResourceReference(Shape.FillProperty, "Nc.Line");
            sp.Children.Add(sep);
            return sp;
        }

        private UIElement BuildStatusBar()
        {
            var bar = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(10, 3, 10, 3) };
            bar.SetResourceReference(Border.BackgroundProperty, "Nc.Panel");
            bar.SetResourceReference(Border.BorderBrushProperty, "Nc.Line");
            DockPanel.SetDock(bar, Dock.Bottom);
            var dock = new DockPanel();
            foreach (var t in new[] { _sizeText, _zoomText, _statusText })
            {
                t.VerticalAlignment = VerticalAlignment.Center; t.Margin = new Thickness(0, 0, 16, 0);
                t.SetResourceReference(TextBlock.ForegroundProperty, "Nc.TextMuted");
            }
            _statusText.SetResourceReference(TextBlock.ForegroundProperty, "Nc.Success");
            _recentToggle = new Button { Style = (Style)Application.Current.Resources["Nc.Link"], MinHeight = 22, Padding = new Thickness(4, 0, 4, 0) };
            _recentToggle.Click += (s, e) => { _settings.EditorShowRecent = !_settings.EditorShowRecent; _saveSettings?.Invoke(); RefreshRecent(force: true); };
            DockPanel.SetDock(_sizeText, Dock.Left); DockPanel.SetDock(_zoomText, Dock.Left); DockPanel.SetDock(_recentToggle, Dock.Right); DockPanel.SetDock(_statusText, Dock.Right);
            dock.Children.Add(_sizeText); dock.Children.Add(_zoomText); dock.Children.Add(_recentToggle); dock.Children.Add(_statusText);
            _pathButton.HorizontalAlignment = HorizontalAlignment.Left;
            dock.Children.Add(_pathButton);
            bar.Child = dock;
            return bar;
        }

        private void ShowLibrary()
        {
            if (OpenLibrary != null) OpenLibrary(); else Flash("The library opens from the running NoCap");
        }

        private UIElement BuildRecentStrip()
        {
            _recentHost.BorderThickness = new Thickness(0, 1, 0, 0);
            _recentHost.Padding = new Thickness(8, 6, 8, 6);
            _recentHost.SetResourceReference(Border.BackgroundProperty, "Nc.Ground");
            _recentHost.SetResourceReference(Border.BorderBrushProperty, "Nc.Line");
            DockPanel.SetDock(_recentHost, Dock.Bottom);
            var dock = new DockPanel();
            var header = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            var label = new TextBlock { Text = "Recent", FontWeight = FontWeights.SemiBold, FontSize = 12,
                HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 2) };
            label.SetResourceReference(TextBlock.ForegroundProperty, "Nc.TextMuted");
            header.Children.Add(label);
            RecentLibraryButton = IconButton(EditorIcons.Library, "Open Library", ShowLibrary);
            RecentLibraryButton.Margin = new Thickness(0);
            RecentLibraryButton.MinHeight = 24;
            RecentLibraryButton.HorizontalAlignment = HorizontalAlignment.Center;
            header.Children.Add(RecentLibraryButton);
            DockPanel.SetDock(header, Dock.Left);
            dock.Children.Add(header);
            _recentScroller = new ScrollViewer { Content = _recentPanel, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false, Height = RecentHeight };
            dock.Children.Add(_recentScroller);
            _recentHost.Child = dock;
            return _recentHost;
        }

        internal static void AutomationName(DependencyObject d, string name) => System.Windows.Automation.AutomationProperties.SetName(d, name);

        private ToggleButton AddTool(Tool tool, string icon, string tip)
        {
            var b = new ToggleButton { Style = (Style)Application.Current.Resources["Nc.Tool"], Content = Icons.Make(icon), ToolTip = tip, Margin = new Thickness(0, 0, 2, 0) };
            AutomationName(b, tip);
            b.Click += (s, e) => SelectTool(tool);
            _toolButtons[tool] = b;
            _menuIcons[b] = icon;
            return b;
        }

        private Button IconButton(string icon, string tip, Action action)
        {
            var b = new Button { Content = Icons.Make(icon), ToolTip = tip, MinWidth = 32, Padding = new Thickness(6, 0, 6, 0), Margin = new Thickness(2, 0, 2, 0) };
            AutomationName(b, tip);
            _menuIcons[b] = icon;
            if (action != null) b.Click += (s, e) => action();
            return b;
        }

        private Button MenuButton(string icon, string tip, Action open)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            sp.Children.Add(Icons.Make(icon));
            sp.Children.Add(Icons.Make(EditorIcons.Chevron, 10));
            var b = new Button { Content = sp, ToolTip = tip, MinWidth = 36, Padding = new Thickness(6, 0, 4, 0), Margin = new Thickness(2, 0, 2, 0) };
            AutomationName(b, tip);
            _menuIcons[b] = icon;
            b.Click += (s, e) => open();
            return b;
        }

        internal void RefreshSmartButtons()
        {
            if (_redactButton != null) _redactButton.Visibility = EditorExtensions.SmartRedact != null ? Visibility.Visible : Visibility.Collapsed;
            if (_grabButton != null) _grabButton.Visibility = EditorExtensions.GrabText != null ? Visibility.Visible : Visibility.Collapsed;
        }

        public bool SmartRedactVisible => _redactButton.Visibility == Visibility.Visible;
        public bool GrabTextVisible => _grabButton.Visibility == Visibility.Visible;

        // ---------- sizing ----------

        private double DpiScale => Dpi.For(this);

        private double ChromeWidth => 16 + 24 + 4 + PanelWidth + 1 + SplitterSize;
        private double ChromeHeight => 32 + 48 + 28 + 24 + 8 + (_settings.EditorShowRecent ? RecentHeight + 14 + SplitterSize : 0) + (_docs.Count > 1 ? 36 : 0);

        /// <summary>
        /// His rule: open at the capture's size; if it can't fit, keep its aspect ratio and fit the work area. The picture area
        /// matches the capture's shape, with the toolbar, sidebar and recent strip around it (no empty margins), down to the
        /// editor's minimum size.
        /// </summary>
        private void SizeToCapture() => SizeToCapture(SystemParameters.WorkArea, null);

        /// <summary>
        /// Sizes the window around the current picture on the given work area (in DIPs), centred on <paramref name="centre"/>
        /// or on the work area.
        /// </summary>
        private void SizeToCapture(Rect work, Point? centre)
        {
            var b = CaptureWindowBounds(new Size(_doc.Image.PixelWidth / Dpi.Scale, _doc.Image.PixelHeight / Dpi.Scale), new Size(ChromeWidth, ChromeHeight),
                work, new Size(MinWidth, MinHeight), centre, out double fit);
            _zoom = fit;
            _doc.Zoom = fit;
            if (WindowState != WindowState.Normal) { ApplyZoom(); return; }
            Width = b.Width; Height = b.Height; Left = b.Left; Top = b.Top;
            WindowStartupLocation = WindowStartupLocation.Manual;
            _autoBounds = new Rect(Left, Top, Width, Height);
            ApplyZoom();
        }

        /// <summary>
        /// Where the editor goes for a picture of <paramref name="image"/> DIPs: the picture at 100% (or fitted, same shape)
        /// plus <paramref name="chrome"/>, at least <paramref name="min"/>, inside <paramref name="work"/>.
        /// </summary>
        internal static Rect CaptureWindowBounds(Size image, Size chrome, Rect work, Size min, Point? centre, out double zoom)
        {
            double availW = work.Width - chrome.Width - 24, availH = work.Height - chrome.Height - 24;
            zoom = Math.Max(0.05, Math.Min(1, Math.Min(availW / Math.Max(1, image.Width), availH / Math.Max(1, image.Height))));
            double w = Math.Min(work.Width, Math.Max(min.Width, image.Width * zoom + chrome.Width));
            double h = Math.Min(work.Height, Math.Max(min.Height, image.Height * zoom + chrome.Height));
            var c = centre ?? new Point(work.Left + work.Width / 2, work.Top + work.Height / 2);
            double left = Math.Max(work.Left, Math.Min(work.Right - w, c.X - w / 2));
            double top = Math.Max(work.Top, Math.Min(work.Bottom - h, c.Y - h / 2));
            return new Rect(left, top, w, h);
        }

        /// <summary>A new capture joined this window as a tab: the window takes the new capture's shape on the monitor it's on.</summary>
        private void SizeToNewCapture()
        {
            if (WindowState != WindowState.Normal) { SetZoom(FitZoom(), true); return; }
            Rect work = SystemParameters.WorkArea;
            try
            {
                var handle = new System.Windows.Interop.WindowInteropHelper(this).Handle;
                if (handle != IntPtr.Zero)
                {
                    var wa = System.Windows.Forms.Screen.FromHandle(handle).WorkingArea;
                    double d = DpiScale;
                    work = new Rect(wa.Left / d, wa.Top / d, wa.Width / d, wa.Height / d);
                }
            }
            catch (Exception ex) { Log.Warn("Editor monitor: " + ex.Message); }
            SizeToCapture(work, new Point(Left + Width / 2, Top + Height / 2));
            UpdateLayout();
            FitAfterLayout();
        }

        private Rect _autoBounds;

        /// <summary>The toolbar may wrap, so after the first layout grow the window to show the capture at its size, or fit it.</summary>
        private void FitAfterLayout()
        {
            if (_scroller.ActualWidth < 10) return;
            bool placedByUs = Math.Abs(Left - _autoBounds.Left) < 1 && Math.Abs(Top - _autoBounds.Top) < 1 && Math.Abs(Width - _autoBounds.Width) < 1 && Math.Abs(Height - _autoBounds.Height) < 1;
            double dpi = DpiScale;
            double needW = _doc.Image.PixelWidth * _zoom / dpi + 26, needH = _doc.Image.PixelHeight * _zoom / dpi + 26;
            double shortW = needW - _scroller.ViewportWidth, shortH = needH - _scroller.ViewportHeight;
            if (shortW <= 0 && shortH <= 0) return;
            var work = SystemParameters.WorkArea;
            if (WindowState == WindowState.Normal && placedByUs)
            {
                if (shortH > 0) { double h = Math.Min(work.Height, Height + shortH); Top = Math.Max(work.Top, Math.Min(Top, work.Bottom - h)); Height = h; }
                if (shortW > 0) { double w = Math.Min(work.Width, Width + shortW); Left = Math.Max(work.Left, Math.Min(Left, work.Right - w)); Width = w; }
                UpdateLayout();
            }
            if (needW > _scroller.ViewportWidth + 1 || needH > _scroller.ViewportHeight + 1) SetZoom(FitZoom(), true);
        }

        private double FitZoom()
        {
            double dpi = DpiScale;
            // Fit the visible viewport, including a rail that is still laid out from the previous zoom.
            // Otherwise both rails can keep each other visible even though the image fits without them.
            double railW = _scroller.ComputedVerticalScrollBarVisibility == Visibility.Visible ? CanvasRailThickness : 0;
            double railH = _scroller.ComputedHorizontalScrollBarVisibility == Visibility.Visible ? CanvasRailThickness : 0;
            double availW = Math.Max(50, _scroller.ActualWidth - 30 - railW), availH = Math.Max(50, _scroller.ActualHeight - 30 - railH);
            if (_scroller.ActualWidth < 1) { availW = Math.Max(50, Width - ChromeWidth); availH = Math.Max(50, Height - ChromeHeight); }
            return Math.Min(1, Math.Min(availW / (_doc.Image.PixelWidth / dpi), availH / (_doc.Image.PixelHeight / dpi)));
        }

        private void SetZoom(double z, bool fit = false) { _zoom = Math.Max(0.05, Math.Min(8, z)); _doc.Zoom = _zoom; _doc.FitMode = fit; ApplyZoom(); DrawSelection(); }

        /// <summary>Fit to window: shrinks a large capture to fit, never enlarges past 100%, and keeps following the window size.</summary>
        public void FitToWindow() => SetZoom(FitZoom(), true);

        /// <summary>The window or panel changed size: a tab in fit mode scales its picture to match.</summary>
        private void RefitIfFollowing()
        {
            if (_doc == null || !_doc.FitMode || _scroller.ActualWidth < 10) return;
            var z = FitZoom();
            if (Math.Abs(z - _zoom) > 0.002) SetZoom(z, true);
        }

        internal Image CanvasImage => _imageView;
        public double Zoom => _zoom;
        internal void ZoomTo(double z) => SetZoom(z);
        public bool FollowsWindow => _doc != null && _doc.FitMode;

        private void ApplyZoom()
        {
            // 1 image pixel = 1 DIP inside the surface; dividing by the DPI scale makes zoom 1 show true pixels.
            double s = _zoom / DpiScale;
            _scale.ScaleX = s; _scale.ScaleY = s;
            // Never blend neighboring screenshot pixels at actual size or when magnifying.
            RenderOptions.SetBitmapScalingMode(_imageView, _zoom >= 1
                ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.HighQuality);
            double percent = Math.Round(_zoom * 100);
            _zoomText.Text = (_zoom < 1 && percent == 100 ? "<100" : percent.ToString()) + "%";
            _zoomText.ToolTip = _zoom == 1 && !_doc.FitMode ? "Actual pixels. Click to fit the window."
                : "Click for actual pixels (Ctrl+1). Zoom only changes the preview.";
        }

        private double? _pendingShiftWheelOffset;
        private void OnWheel(object sender, MouseWheelEventArgs e)
        {
            var modifiers = Keyboard.Modifiers;
            if ((modifiers & ModifierKeys.Control) != 0)
            {
                // Preserve the editor's existing zoom modifier, including Ctrl+Shift.
                SetZoom(_zoom * (e.Delta > 0 ? 1.15 : 1 / 1.15));
                e.Handled = true;
                return;
            }
            if ((modifiers & ModifierKeys.Shift) == 0) return;
            e.Handled = true; // Shift always selects the horizontal axis, even at its bounds.
            int lines = SystemParameters.WheelScrollLines;
            if (lines == 0 || e.Delta == 0 || _scroller.ScrollableWidth <= 0) return;
            const double line = 16; // match the WPF line-scroll arrow step (DIP)
            double step = lines < 0 ? _scroller.ViewportWidth : lines * line;
            double from = _pendingShiftWheelOffset ?? _scroller.HorizontalOffset;
            if (!_pendingShiftWheelOffset.HasValue)
            {
                // ScrollViewer queues its offset commands; let a burst accumulate before layout applies them.
                Dispatcher.BeginInvoke(new Action(() => _pendingShiftWheelOffset = null),
                    System.Windows.Threading.DispatcherPriority.ContextIdle);
            }
            double to = Math.Max(0, Math.Min(_scroller.ScrollableWidth, from - e.Delta * step / Mouse.MouseWheelDeltaForOneLine));
            _pendingShiftWheelOffset = to;
            _scroller.ScrollToHorizontalOffset(to);
        }

        protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi) { base.OnDpiChanged(oldDpi, newDpi); ApplyZoom(); }

        // ---------- model ----------

        private void LoadImage()
        {
            _band = null; _area = null; _areaDraft = null; _areaPath = null; // a marked area belongs to the picture it was drawn on
            RefreshGif();
            var img = _doc.Image;
            _imageView.Width = img.PixelWidth; _imageView.Height = img.PixelHeight;
            _layer.Width = _editLayer.Width = _overlay.Width = img.PixelWidth;
            _layer.Height = _editLayer.Height = _overlay.Height = img.PixelHeight;
            _sizeText.Text = img.PixelWidth + " × " + img.PixelHeight + " px";
            Redraw();
        }

        /// <summary>What the item will be when the mouse is let go: a magnifier shows its area and loupe where they'll land, so nothing jumps on release.</summary>
        internal Annotation DraftPreview(Annotation d)
        {
            if (d.Kind != Tool.Magnify) return d;
            var preview = d.Clone();
            PlaceMagnifier(preview, (d.B - d.A).Length < 3);
            return preview;
        }

        private void Redraw()
        {
            _layer.Children.Clear();
            var editing = _textEdit?.Target;
            var items = _doc.Items.Where(a => a != editing);
            if (_draft != null && _draft.Kind != Tool.Crop && _draft.Kind != Tool.CutOut) items = items.Concat(new[] { DraftPreview(_draft) });
            NeonCompositor.AddItems(_layer, _doc.Image, items);
            if (editing != null && editing.Kind == Tool.Callout) { var shell = editing.Clone(); shell.Text = ""; _layer.Children.Add(shell.Render(_doc.Image)); }
            DrawSelection();
            if (_undoButton != null) { _undoButton.IsEnabled = _doc.UndoStack.Count > 0; _redoButton.IsEnabled = _doc.RedoStack.Count > 0; }
        }

        private void Commit(Action change)
        {
            _band = null;
            _doc.UndoStack.Push(_doc.Snapshot());
            _doc.RedoStack.Clear();
            change();
            MarkDirty();
            Redraw();
        }

        private void MarkDirty()
        {
            bool was = _doc.Dirty;
            _doc.Dirty = true;
            if (_gif != null) StopGifPreview();
            if (!was) RefreshTabs();
            QueueAutoCopy();
            QueueCaptureAutoSave();
        }

        // ---------- copy after every change ----------

        private DispatcherTimer _autoCopyTimer;
        /// <summary>How many times the finished image was copied by itself (the self-test checks it).</summary>
        internal int AutoCopyCount { get; private set; }

        /// <summary>
        /// When "Copy after every change" is on, the finished image goes to the clipboard a moment after each change,
        /// so pasting always gives the latest version. Quick runs of changes (typing, nudging) copy once.
        /// </summary>
        private void QueueAutoCopy()
        {
            if (!_settings.EditorAutoCopy || _closing) return;
            if (_autoCopyTimer == null)
            {
                _autoCopyTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(350) };
                _autoCopyTimer.Tick += (s, e) => AutoCopyNow();
            }
            _autoCopyTimer.Stop();
            _autoCopyTimer.Start();
        }

        internal void AutoCopyNow()
        {
            _autoCopyTimer?.Stop();
            if (!_settings.EditorAutoCopy || _closing || _doc == null) return;
            if (_mode != DragMode.None) { QueueAutoCopy(); return; } // still dragging: copy when the change is done
            try
            {
                CommitText();
                QueueEditorCopy(_doc, afterChange: true);
            }
            catch (Exception ex) { Log.Warn("Copy after change failed: " + ex.Message); }
        }

        private void ShowCopiedHint()
        {
            Flash("Copied");
            _statusText.ToolTip = "Every change is copied to the clipboard. You can turn this off in Settings, Editor.";
        }

        private void Restore(EditorDocument.State s)
        {
            bool imageChanged = s.Image != _doc.Image;
            _doc.Image = s.Image; _doc.Items = s.Items;
            _selection.Clear();
            if (imageChanged) LoadImage(); else Redraw();
            MarkDirty();
            RefreshProperties();
        }

        /// <summary>Closes without the save prompt (self-test, or after moving the tabs into another editor).</summary>
        public void DiscardAndClose()
        {
            foreach (var d in _docs) d.Dirty = false;
            _textEditor = null;
            Close();
        }

        public void Undo() { CommitText(); if (_doc.UndoStack.Count == 0) return; _doc.RedoStack.Push(_doc.Snapshot()); Restore(_doc.UndoStack.Pop()); }
        public void Redo() { CommitText(); if (_doc.RedoStack.Count == 0) return; _doc.UndoStack.Push(_doc.Snapshot()); Restore(_doc.RedoStack.Pop()); }

        /// <summary>Adds an item through the normal undo path. Used by the self-test as well as the mouse.</summary>
        public void AddAnnotation(Annotation a) => Commit(() => { if (a.Kind == Tool.Step && a.Number == 0) a.Number = NextStep(); _doc.Items.Add(a); });

        private int NextStep() => _doc.Items.Where(i => i.Kind == Tool.Step).Select(i => i.Number).DefaultIfEmpty(0).Max() + 1;

        /// <summary>Replaces the image (one undo step) and maps every item's points to match.</summary>
        private void ReplaceImage(BitmapSource image, Func<Point, Point> map, Func<BitmapSource, BitmapSource> pieces = null)
        {
            if (image == null) return;
            Commit(() =>
            {
                if (map != null) foreach (var a in _doc.Items) a.Transform(map);
                // rotate and flip turn the pixels of picture pieces too (the areas of a multi-area capture, moved areas)
                if (pieces != null) foreach (var a in _doc.Items.Where(i => i.IsPiece)) a.StampData = PixelArea.Png(pieces(PixelArea.FromPng(a.StampData)));
                _doc.Image = image;
                _selection.Clear();
                LoadImage();
            });
            RefreshProperties();
        }

        public void Crop(Rect r)
        {
            int x = (int)Math.Max(0, Math.Round(r.X)), y = (int)Math.Max(0, Math.Round(r.Y));
            int w = (int)Math.Min(_doc.Image.PixelWidth - x, Math.Round(r.Width)), h = (int)Math.Min(_doc.Image.PixelHeight - y, Math.Round(r.Height));
            if (w < 4 || h < 4) return;
            var cropped = new CroppedBitmap(_doc.Image, new Int32Rect(x, y, w, h));
            cropped.Freeze();
            ReplaceImage(cropped, p => new Point(p.X - x, p.Y - y));
        }

        public void Rotate(bool clockwise)
        {
            double w = _doc.Image.PixelWidth, h = _doc.Image.PixelHeight;
            ReplaceImage(ImageOps.Rotate90(_doc.Image, clockwise), clockwise ? (Func<Point, Point>)(p => new Point(h - p.Y, p.X)) : p => new Point(p.Y, w - p.X),
                piece => ImageOps.Rotate90(piece, clockwise));
        }

        public void Flip(bool horizontal)
        {
            double w = _doc.Image.PixelWidth, h = _doc.Image.PixelHeight;
            ReplaceImage(ImageOps.Flip(_doc.Image, horizontal), horizontal ? (Func<Point, Point>)(p => new Point(w - p.X, p.Y)) : p => new Point(p.X, h - p.Y),
                piece => ImageOps.Flip(piece, horizontal));
        }

        public void ResizeImage(int width, int height)
        {
            if (width < 1 || height < 1 || (width == _doc.Image.PixelWidth && height == _doc.Image.PixelHeight)) return;
            double sx = (double)width / _doc.Image.PixelWidth, sy = (double)height / _doc.Image.PixelHeight;
            ReplaceImage(ImageOps.Resize(_doc.Image, width, height), p => new Point(p.X * sx, p.Y * sy));
        }

        /// <summary>Trims uniform borders. False when there is nothing to trim.</summary>
        public bool AutoCrop()
        {
            var r = ImageOps.AutoCropBounds(_doc.Image);
            if (r.X == 0 && r.Y == 0 && r.Width == _doc.Image.PixelWidth && r.Height == _doc.Image.PixelHeight) { Flash("No plain border to trim"); return false; }
            var cropped = new CroppedBitmap(_doc.Image, r);
            cropped.Freeze();
            ReplaceImage(cropped, p => new Point(p.X - r.X, p.Y - r.Y));
            return true;
        }

        /// <summary>Removes a horizontal band (rows start..end) or a vertical one (columns) and joins the rest.</summary>
        public void CutOut(int start, int end, bool horizontalBand, SeamStyle seam) => CutOut(start, end, horizontalBand, SeamOptions.Of(seam, line: true));

        /// <summary>The cut out seam as set in the sidebar (and saved in settings).</summary>
        internal SeamOptions Seam => new SeamOptions
        {
            Style = Enum.TryParse(_settings.EditorSeamStyle, out SeamStyle st) ? st : SeamStyle.Straight,
            Depth = _settings.EditorSeamDepth > 0 ? _settings.EditorSeamDepth : 7,
            Size = _settings.EditorSeamSize > 0 ? _settings.EditorSeamSize : 36,
            Line = _settings.EditorSeamLine,
            LineColour = ImageOps.ParseColour(_settings.EditorSeamLineColour, SeamOptions.ShadeLine),
            LineWidth = _settings.EditorSeamLineWidth > 0 ? _settings.EditorSeamLineWidth : 1,
        };

        public void CutOut(int start, int end, bool horizontalBand, SeamOptions seam)
        {
            if (start > end) { int t = start; start = end; end = t; }
            int limit = horizontalBand ? _doc.Image.PixelHeight : _doc.Image.PixelWidth;
            start = Math.Max(0, start); end = Math.Min(limit, end);
            int band = end - start;
            if (band < 1 || band >= limit - 1) return;
            double Map(double v) => v >= end ? v - band : v > start ? start : v;
            ReplaceImage(ImageOps.CutOut(_doc.Image, start, end, horizontalBand, seam),
                horizontalBand ? (Func<Point, Point>)(p => new Point(p.X, Map(p.Y))) : p => new Point(Map(p.X), p.Y));
        }

        public void ApplyBorder(Color colour, int width)
        {
            if (width < 1) return;
            ApplyBorder(new BorderOptions { Width = width, Colour = ImageOps.Hex(colour) });
        }

        public void ApplyBorder(BorderOptions o)
        {
            if (o == null || o.Width < 1 && (o.Padding < 1 || o.Where == BorderPlacement.Inside) && o.Radius < 1) return;
            if (o.SideSet == Sides.None && o.Radius < 1) return;
            var shift = ImageOps.BorderShift(o);
            ReplaceImage(ImageOps.Border(_doc.Image, o, _colour), Shifted(shift));
        }

        public void ApplyShadow(int offset, int blur, double opacity) =>
            ApplyShadow(new ShadowOptions { Distance = offset, Blur = blur, Strength = (int)Math.Round(opacity * 100) });

        public void ApplyShadow(ShadowOptions o)
        {
            if (o == null) return;
            ReplaceImage(ImageOps.DropShadow(_doc.Image, o), Shifted(ImageOps.ShadowShift(o)));
        }

        public void ApplyTornEdges(Sides sides)
        {
            if (sides == Sides.None) return;
            ApplyTornEdges(new TornOptions { Sides = (int)sides });
        }

        public void ApplyTornEdges(TornOptions o)
        {
            if (o == null || o.SideSet == Sides.None) return;
            ReplaceImage(ImageOps.TornEdges(_doc.Image, o), Shifted(ImageOps.TornShift(o)));
        }

        private static Func<Point, Point> Shifted(Point shift) =>
            shift.X == 0 && shift.Y == 0 ? (Func<Point, Point>)null : p => new Point(p.X + shift.X, p.Y + shift.Y);

        // ---------- tabs ----------

        /// <summary>Opens another image as a tab with its own undo history and switches to it.</summary>
        public EditorDocument AddTab(BitmapSource image, string savedPath, string title, CaptureInfo info)
        {
            var d = new EditorDocument { Image = ImageOps.Normalize(image), SavedPath = savedPath, Title = title, Info = info };
            RestoreCaptureHistory(d);
            _docs.Add(d);
            DropUntouchedBlank(d);
            SwitchTo(d);
            return d;
        }

        private void AdoptTab(EditorDocument d)
        {
            d.Zoom = -1;
            _docs.Add(d);
            DropUntouchedBlank(d);
            SwitchTo(d);
            SizeToNewCapture(); // his rule: the editor takes the shape of each new capture
        }

        public void SelectTab(int index)
        {
            if (index >= 0 && index < _docs.Count) SwitchTo(_docs[index]);
        }

        private void SwitchTo(EditorDocument d)
        {
            _pendingRecentPath = null;
            _recentOpenVersion++;
            CommitText();
            CancelDrag();
            ClearPen();
            if (_doc != null) _doc.Zoom = _zoom;
            _doc = d;
            Info = d.Info;
            _selection.Clear();
            LoadImage();
            if (d.FitMode && IsLoaded && _scroller.ActualWidth >= 10) { _zoom = FitZoom(); d.Zoom = _zoom; }
            else if (d.Zoom > 0) _zoom = d.Zoom;
            else { _zoom = IsLoaded ? FitZoom() : _zoom; d.Zoom = _zoom; }
            ApplyZoom();
            UpdateTitleAndPath();
            RefreshTabs();
            RefreshProperties();
        }

        /// <summary>Closes a tab (asking to save it when it has changes). The window closes with its last tab.</summary>
        public bool CloseTab(int index, bool ask = true)
        {
            if (index < 0 || index >= _docs.Count) return false;
            var d = _docs[index];
            if (ask && d == _doc) CommitText();
            if (ask) AutoSaveCapture(d);
            else _pendingAutoSave.Remove(d);
            if (ask && d.Dirty)
            {
                if (d != _doc) SwitchTo(d);
                var answer = NcDialog.Ask(this, "Save changes to " + d.DisplayName + "?", "This tab has markup that isn't saved yet.", null, "Save", "Don't save", false, DialogKind.Confirm);
                if (answer == null || (answer == true && !SaveDoc(d))) return false;
            }
            if (_docs.Count == 1) { d.Dirty = false; Close(); return true; }
            _docs.RemoveAt(index);
            if (d == _doc) SwitchTo(_docs[Math.Min(index, _docs.Count - 1)]);
            else RefreshTabs();
            return true;
        }

        private void RefreshTabs()
        {
            bool show = _docs.Count > 1;
            _tabHost.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (!show) { _tabPanel.Children.Clear(); return; }
            // Preserve the existing controls and their layout when switching or appending tabs.
            while (_tabPanel.Children.Count > _docs.Count)
                _tabPanel.Children.RemoveAt(_tabPanel.Children.Count - 1);
            for (int i = 0; i < _docs.Count; i++)
            {
                var d = _docs[i];
                int index = i;
                var caption = (d.Dirty ? "● " : "") + d.DisplayName;
                if (i < _tabPanel.Children.Count)
                {
                    var existing = (ToggleButton)_tabPanel.Children[i];
                    if (existing.Tag == d && existing.Content is StackPanel panel &&
                        panel.Children[0] is TextBlock label && label.Text == caption &&
                        Equals(existing.ToolTip, d.SavedPath ?? d.ProjectPath ?? d.DisplayName))
                    {
                        existing.IsChecked = d == _doc;
                        continue;
                    }
                    _tabPanel.Children.RemoveAt(i);
                }
                var text = new TextBlock { Text = caption, MaxWidth = 180, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
                var close = new Button { Content = Icons.Make(EditorIcons.Close, 12), ToolTip = "Close this tab (Ctrl+W)", Padding = new Thickness(2), MinWidth = 0, MinHeight = 0, Margin = new Thickness(8, 0, 0, 0), Template = PopupMenu.FlatTemplate(), Background = Brushes.Transparent };
                close.SetResourceReference(Control.ForegroundProperty, "Nc.TextMuted");
                AutomationName(close, "Close " + d.DisplayName);
                close.Click += (s, e) => { CloseTab(index); e.Handled = true; };
                var content = new StackPanel { Orientation = Orientation.Horizontal };
                content.Children.Add(text); content.Children.Add(close);
                var tab = new ToggleButton { Style = (Style)Application.Current.Resources["Nc.Tool"], Content = content, IsChecked = d == _doc, Margin = new Thickness(0, 0, 4, 4), ToolTip = d.SavedPath ?? d.ProjectPath ?? d.DisplayName };
                AutomationName(tab, "Tab " + d.DisplayName);
                tab.Tag = d;
                tab.ContextMenuOpening += (s, e) =>
                {
                    e.Handled = true;
                    NcMenu.Show(BuildTabMenu(d), tab);
                };
                tab.Click += (s, e) => { if (d != _doc) SwitchTo(d); else tab.IsChecked = true; };
                tab.MouseDown += (s, e) => { if (e.ChangedButton == MouseButton.Middle) { CloseTab(index); e.Handled = true; } };
                _tabPanel.Children.Insert(i, tab);
            }
        }

        /// <summary>Opens File Explorer on the saved file's folder with the file selected. Explorer is started off the
        /// UI thread so a slow shell or drive can never freeze the editor.</summary>
        private void OpenSavedFolder()
        {
            var p = _doc.SavedPath ?? _doc.ProjectPath;
            if (p == null) return;
            Flash("Opening folder");
            Task.Run(() =>
            {
                try { LibraryNative.ShowInFolder(p); }
                catch (Exception ex) { Log.Warn("Couldn't open the folder of " + p + ": " + ex.Message); Dispatcher.BeginInvoke(new Action(() => Flash("Couldn't open the folder"))); }
            });
        }

        private void UpdateTitleAndPath()
        {
            Title = string.IsNullOrWhiteSpace(_doc.Title) ? (_doc.SavedPath ?? _doc.ProjectPath) != null ? _doc.DisplayName + " - NoCap" : "NoCap editor" : _doc.Title + " - NoCap";
            var p = _doc.SavedPath ?? _doc.ProjectPath;
            _pathButton.Content = p ?? "Not saved yet";
            _pathButton.IsEnabled = p != null;
            ShowRecentSelection();
        }

        /// <summary>A capture taken while an editor is open joins it as a tab when the setting allows. True when it did.</summary>
        public static bool OpenAsTab(EditorWindow candidate)
        {
            if (candidate == null || !candidate._settings.EditorOpenInTabs) return false;
            var target = FindOpenEditor(candidate);
            if (target == null) return false;
            foreach (var d in candidate._docs.ToList()) target.AdoptTab(d);
            candidate._docs.Clear();
            candidate.DiscardAndClose();
            target.BringWindowToFront();
            return true;
        }

        internal static EditorWindow FindOpenEditor(EditorWindow except)
        {
            var app = Application.Current;
            if (app == null) return null;
            return app.Windows.OfType<EditorWindow>().Where(w => w != except && w.IsVisible && !w._closing).OrderByDescending(w => w.IsActive).FirstOrDefault();
        }

        private void BringWindowToFront()
        {
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
            Topmost = true; Topmost = false;
        }

        /// <summary>Opens an image or .nocap project: a tab in an open editor (when tabs are on), otherwise a new editor window.</summary>
        public static void OpenPath(string path, AppSettings settings, Action saveSettings)
        {
            try
            {
                var existing = Application.Current?.Windows.OfType<EditorWindow>()
                    .FirstOrDefault(w => !w._closing && w._docs.Any(d => d.IsAt(path)));
                var target = existing ?? (settings.EditorOpenInTabs ? FindOpenEditor(null) : null);
                if (target != null) { target.OpenFile(path); target.BringWindowToFront(); return; }
                EditorWindow w;
                if (ProjectFile.IsProject(path))
                {
                    var data = ProjectFile.Load(path);
                    w = new EditorWindow(data.Image, null, data.Title, settings, saveSettings, data.Info);
                    w._doc.RestoreHistory(data);
                    w._doc.ProjectPath = path;
                    if (string.IsNullOrWhiteSpace(w._doc.Title)) w._doc.Title = Path.GetFileNameWithoutExtension(path);
                    w.LoadImage(); w.UpdateTitleAndPath();
                }
                else w = new EditorWindow(LoadImageFile(path), path, Path.GetFileNameWithoutExtension(path), settings, saveSettings);
                w.Show();
                w.BringWindowToFront();
            }
            catch (Exception ex)
            {
                Log.Error("Couldn't open " + path, ex);
                NcDialog.Error(null, "Couldn't open the file", path, ex);
            }
        }

        /// <summary>Opens an image or project in a new tab here (or switches to it when it's already open). Throws on unreadable files.</summary>
        public EditorDocument OpenFile(string path)
        {
            var open = _docs.FirstOrDefault(d => d.IsAt(path));
            if (open != null) { SwitchTo(open); return open; }
            if (ProjectFile.IsProject(path))
            {
                var data = ProjectFile.Load(path);
                var d = new EditorDocument { Image = data.Image, Items = data.Items, ProjectPath = path, Title = string.IsNullOrWhiteSpace(data.Title) ? Path.GetFileNameWithoutExtension(path) : data.Title, Info = data.Info };
                d.RestoreHistory(data);
                _docs.Add(d);
                DropUntouchedBlank(d);
                SwitchTo(d);
                return d;
            }
            return AddTab(LoadImageFile(path), path, Path.GetFileNameWithoutExtension(path), null);
        }

        internal static BitmapSource LoadImageFile(string path) => DecodeImageBytes(File.ReadAllBytes(path));

        private static BitmapSource DecodeImageBytes(byte[] bytes)
        {
            using (var stream = new MemoryStream(bytes, writable: false))
            {
                try
                {
                    var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                    return ImageOps.Normalize(decoder.Frames[0]);
                }
                catch (Exception ex) when ((ex is NotSupportedException || ex is FileFormatException || ex is System.Runtime.InteropServices.COMException)
                    && IsSimpleLosslessWebP(bytes))
                {
                    var pixels = NoCap.Output.WebPLosslessDecoder.Decode(bytes, out int width, out int height, out _);
                    return CaptureGeometry.ToBgraSource(pixels, width, height);
                }
            }
        }

        private static bool IsSimpleLosslessWebP(byte[] bytes) => bytes.Length >= 25 && bytes[20] == 0x2f
            && System.Text.Encoding.ASCII.GetString(bytes, 8, 8) == "WEBPVP8L";

        private void OpenWithDialog()
        {
            var dlg = new OpenFileDialog
            {
                Title = "Open in the editor",
                Filter = "Images and NoCap projects|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff;*.webp;*.heic;*.heif;*.avif;*.nocap|NoCap project (*.nocap)|*.nocap|All files|*.*",
                InitialDirectory = Directory.Exists(_settings.EffectiveCaptureFolder) ? _settings.EffectiveCaptureFolder : null,
                Multiselect = true,
            };
            if (dlg.ShowDialog(this) != true) return;
            foreach (var f in dlg.FileNames) OpenFileWithErrors(f);
        }

        private void OpenFileWithErrors(string path)
        {
            try { OpenFile(path); }
            catch (Exception ex) { Log.Error("Couldn't open " + path, ex); NcDialog.Error(this, "Couldn't open the file", path, ex); }
        }

        // ---------- recent captures ----------

        private const int RecentLimit = 24;
        private static readonly string[] RecentExtensions = { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".tif", ".tiff", ".webp", ".nocap" };

        /// <summary>Thumbnails of the newest files in the capture folder, loaded off the UI thread (at most 24, decoded small).</summary>
        private void RefreshRecent(bool force)
        {
            bool show = _settings.EditorShowRecent;
            _recentHost.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (_recentSplitter != null) _recentSplitter.Visibility = _recentHost.Visibility;
            _recentToggle.Content = show ? "Hide recent" : "Show recent";
            if (!show || (!force && (DateTime.Now - _recentLoaded).TotalSeconds < 2)) return;
            _recentLoaded = DateTime.Now;
            int gen = ++_recentGeneration;
            string folder = _settings.EffectiveCaptureFolder;
            var presetFolders = CapturePresets.SaveFolders(_settings);
            int decode = ThumbDecodeHeight;
            _recentDecoded = decode;
            Task.Run(() =>
            {
                List<(string, BitmapSource)> found;
                try { found = FindRecent(folder, decode, presetFolders); }
                catch (Exception ex) { Log.Warn("Recent captures failed: " + ex.Message); return; }
                HashSet<string> favs = null;
                try { favs = NoCap.Library.LibraryService.Favourites(found.Select(f => f.Item1)); } // loads the index here, off the UI thread
                catch (Exception ex) { Log.Warn("Recent favourites not read: " + ex.Message); }
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (_closing || gen != _recentGeneration) return;
                    if (favs != null) _recentFavourites = favs;
                    ShowRecent(found);
                }));
            });
        }

        internal static List<(string Path, BitmapSource Thumb)> FindRecent(string folder, int decodeHeight = 56, IReadOnlyList<string> presetFolders = null)
        {
            var result = new List<(string, BitmapSource)>();
            var files = new List<FileInfo>();
            try
            {
                var dirs = new Stack<string>();
                dirs.Push(folder);
                while (dirs.Count > 0 && files.Count < 20000)
                {
                    string dir = dirs.Pop();
                    try
                    {
                        foreach (var f in Directory.EnumerateFiles(dir))
                            if (RecentExtensions.Contains(Path.GetExtension(f).ToLowerInvariant())) files.Add(new FileInfo(f));
                        foreach (var sub in Directory.EnumerateDirectories(dir)) dirs.Push(sub);
                    }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
                }
            }
            catch (Exception ex) { Log.Warn("Recent captures not listed: " + ex.Message); }
            var additional = NoCap.Library.LibraryService.Index.Items
                .Where(i => RecentExtensions.Contains(Path.GetExtension(i.Path).ToLowerInvariant()) &&
                    (File.Exists(CaptureEditHistory.PathFor(i.Path)) ||
                        presetFolders?.Any(root => NoCap.Library.LibraryIndex.Under(i.Path, root)) == true) && File.Exists(i.Path))
                .Select(i => new FileInfo(i.Path));
            foreach (var f in files.Concat(additional).GroupBy(i => i.FullName, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First()).OrderByDescending(f => f.LastWriteTimeUtc).Take(RecentLimit))
            {
                try
                {
                    BitmapSource thumb;
                    if (ProjectFile.IsProject(f.FullName)) thumb = ProjectFile.Thumbnail(f.FullName, decodeHeight);
                    else
                    {
                        var bmp = new BitmapImage();
                        using (var fs = File.OpenRead(f.FullName))
                        {
                            bmp.BeginInit();
                            bmp.CacheOption = BitmapCacheOption.OnLoad;
                            bmp.DecodePixelHeight = decodeHeight;
                            bmp.StreamSource = fs;
                            bmp.EndInit();
                        }
                        bmp.Freeze();
                        thumb = bmp;
                    }
                    if (thumb != null) result.Add((f.FullName, thumb));
                }
                catch (Exception) { /* a file being written or not an image: skip it */ }
            }
            return result;
        }

        private void ShowRecent(List<(string Path, BitmapSource Thumb)> items)
        {
            if (RecentHeld) { _pendingRecent = items; return; } // never pull a button out from under a press or a drag
            _pendingRecent = null;
            var previousFocus = Keyboard.FocusedElement as Button;
            var previousPath = RecentButtons.Contains(previousFocus) ? RecentPathOf(previousFocus) : null;
            _recentPanel.Children.Clear();
            _recentPictures.Clear();
            _recentSelected.IntersectWith(items.Select(i => i.Path));
            if (items.Count == 0)
            {
                var t = new TextBlock { Text = "Captures you save show up here.", VerticalAlignment = VerticalAlignment.Center };
                t.SetResourceReference(TextBlock.ForegroundProperty, "Nc.TextMuted");
                _recentPanel.Children.Add(t);
                return;
            }
            foreach (var (path, thumb) in items)
            {
                var img = new Image { Source = thumb, Stretch = Stretch.Uniform };
                SizeRecentPicture(img);
                _recentPictures.Add(img);
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                var picture = new Grid();
                picture.Children.Add(img);
                var star = RecentStar(path);
                picture.Children.Add(star);
                var ring = new Border { Child = picture, BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(4), Padding = new Thickness(1), BorderBrush = Brushes.Transparent };
                var b = new Button { Content = ring, Padding = new Thickness(1), MinWidth = 0, MinHeight = 0, ToolTip = Path.GetFileName(path) + "\n" + Path.GetDirectoryName(path), Template = PopupMenu.FlatTemplate() };
                AutomationName(b, "Open " + Path.GetFileName(path));
                b.Click += (s, e) => OpenRecentTile(path);
                WireRecentItem(b, path);
                b.MouseEnter += (s, e) => UpdateRecentStar(star);
                b.MouseLeave += (s, e) => UpdateRecentStar(star);
                var tile = new Grid { Margin = new Thickness(0, 0, 6, 0) };
                var delete = CaptureFiles.MakeDeleteButton(() => DeleteRecent(new[] { path }));
                CaptureFiles.NameDeleteButton(delete, Path.GetFileName(path));
                tile.Children.Add(b);
                tile.Children.Add(delete); // sibling of the open button: no selection, open or drag when clicked
                _recentPanel.Children.Add(tile);
                UpdateRecentStar(star);
            }
            ShowRecentSelection();
            if (previousPath != null)
                RecentButtons.FirstOrDefault(b => string.Equals(RecentPathOf(b), previousPath, StringComparison.OrdinalIgnoreCase))?.Focus();
        }

        // ---------- output ----------

        /// <summary>Flattens the current tab's image and markup at exact pixel size.</summary>
        public BitmapSource RenderFinal()
        {
            CommitText();
            return RenderDocument(_doc);
        }

        internal static BitmapSource RenderDocument(EditorDocument d)
        {
            // An unannotated export needs no composition or alpha conversion.
            if (d.Items.Count == 0 && d.Image.IsFrozen) return d.Image;
            int w = d.Image.PixelWidth, h = d.Image.PixelHeight;
            var g = new Grid { Width = w, Height = h };
            var img = new Image { Source = d.Image, Width = w, Height = h, Stretch = Stretch.Fill };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.NearestNeighbor);
            g.Children.Add(img);
            var c = new Canvas { Width = w, Height = h, ClipToBounds = true };
            NeonCompositor.AddItems(c, d.Image, d.Items);
            g.Children.Add(c);
            g.Measure(new Size(w, h)); g.Arrange(new Rect(0, 0, w, h)); g.UpdateLayout();
            var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(g);
            rtb.Freeze();
            return rtb;
        }

        private void CopyToClipboard()
        {
            _copiedShapes = null; // Ctrl+V pastes this picture again, as before
            CommitText();
            QueueEditorCopy(_doc, explicitCopy: true);
        }

        private bool Save() => SaveDoc(_doc);

        private bool SaveDoc(EditorDocument d)
        {
            CommitText();
            if (d.AnimatedGifPath != null && !d.Dirty) return true;
            if ((string.IsNullOrEmpty(d.SavedPath) || d.AnimatedGifPath != null) && string.IsNullOrEmpty(d.ProjectPath))
            {
                if (d != _doc) SwitchTo(d);
                return SaveAs();
            }
            try
            {
                WriteDocument(d);
                _pendingAutoSave.Remove(d);
            }
            catch (Exception ex)
            {
                NcDialog.Error(this, "Couldn't save", "NoCap couldn't write the file. Check the folder exists and isn't read-only.", ex);
                return false;
            }
            d.Dirty = false;
            Flash("Saved");
            RefreshTabs();
            RefreshRecent(force: true);
            return true;
        }

        private static void NotifySaved(string path, CaptureInfo info)
        {
            try { EditorExtensions.Saved?.Invoke(path, info); }
            catch (Exception ex) { Log.Warn("Saved hook failed: " + ex.Message); }
        }

        /// <summary>Writes the current tab as a .nocap project (markup stays editable). Used by Save as and the self-test.</summary>
        public void SaveProject(string path)
        {
            CommitText();
            ProjectFile.Save(path, _doc.Image, _doc.Items, _doc.Info, _doc.Title, _doc.UndoStack, _doc.RedoStack, preview: RenderDocument(_doc));
            _doc.ProjectPath = path;
            _doc.Dirty = false;
            UpdateTitleAndPath();
            RefreshTabs();
        }

        /// <summary>Writes the finished image of the current tab to a file and remembers it as the tab's file.</summary>
        public void SaveImage(string path)
        {
            if (_doc.AnimatedGifPath != null && string.Equals(Path.GetFullPath(path), Path.GetFullPath(_doc.AnimatedGifPath), StringComparison.OrdinalIgnoreCase))
                throw new IOException("Choose a different file name to keep the original GIF animation.");
            ImageFiles.Write(RenderFinal(), path, _settings.JpegQuality);
            _doc.SavedPath = path;
            _doc.AnimatedGifPath = null;
            CloseGif();
            RefreshGif();
            _doc.SavedHash = null;
            if (CaptureEditHistory.Supports(path, stillGif: true))
            {
                _doc.SavedHash = CaptureEditHistory.Fingerprint(path);
                ProjectFile.Save(CaptureEditHistory.PathFor(path), _doc.Image, _doc.Items, _doc.Info, _doc.Title,
                    _doc.UndoStack, _doc.RedoStack, _doc.SavedHash);
            }
            _doc.Dirty = false;
            NotifySaved(path, _doc.Info);
            UpdateTitleAndPath();
            RefreshTabs();
        }

        private bool SaveAs()
        {
            var current = _doc.SavedPath ?? _doc.ProjectPath;
            var dlg = new SaveFileDialog
            {
                Title = "Save capture as",
                Filter = ImageFiles.SaveDialogFilter + "|NoCap project, markup stays editable (*.nocap)|*.nocap",
                FileName = _doc.AnimatedGifPath != null ? Path.GetFileNameWithoutExtension(current) + "-edited.png"
                    : current != null ? Path.GetFileName(current) : ImageFiles.DefaultName("png"),
                InitialDirectory = current != null ? Path.GetDirectoryName(current) : _settings.EffectiveCaptureFolder,
                AddExtension = true,
                FilterIndex = ProjectFile.IsProject(current) ? ImageFiles.SaveDialogFilter.Split('|').Length / 2 + 1 : 1,
            };
            if (dlg.ShowDialog(this) != true) return false;
            try
            {
                if (ProjectFile.IsProject(dlg.FileName)) SaveProject(dlg.FileName);
                else SaveImage(dlg.FileName);
            }
            catch (Exception ex)
            {
                NcDialog.Error(this, "Couldn't save", "NoCap couldn't write the file. Check the folder exists and isn't read-only.", ex);
                return false;
            }
            Flash("Saved");
            RefreshRecent(force: true);
            return true;
        }

        /// <summary>What a Send to destination receives.</summary>
        public EditorContext BuildContext() => new EditorContext { Image = RenderFinal(), SavedPath = _doc.SavedPath, Title = _doc.DisplayName, Info = Info, Owner = this };

        /// <summary>Runs the smart-redact hook on the current image and hides each found area (one undo step). Returns how many were hidden.</summary>
        public async Task<int> SmartRedactAsync()
        {
            var find = EditorExtensions.SmartRedact;
            if (find == null) return 0;
            var doc = _doc;
            IList<Rect> rects;
            try { Flash("Looking for details to hide…"); rects = await find(doc.Image); }
            catch (Exception ex) { Log.Error("Smart redact failed", ex); NcDialog.Error(this, "Smart redact didn't work", "NoCap couldn't scan this image for details to hide.", ex); return 0; }
            if (_closing || !_docs.Contains(doc)) return 0;
            if (doc != _doc) SwitchTo(doc);
            var bounds = new Rect(0, 0, doc.Image.PixelWidth, doc.Image.PixelHeight);
            var boxes = new List<Rect>();
            foreach (var r in rects ?? new List<Rect>())
            {
                var box = r; box.Inflate(2, 2); box.Intersect(bounds);
                if (!box.IsEmpty && box.Width >= 1 && box.Height >= 1) boxes.Add(box);
            }
            if (boxes.Count == 0) { Flash("Nothing to hide was found"); return 0; }
            HideAreas(doc, boxes);
            Flash(boxes.Count == 1 ? "1 area hidden" : boxes.Count + " areas hidden");
            return boxes.Count;
        }

        /// <summary>Covers each area with the smart-redact look (blur or pixelate, as set in Settings), one undo step.</summary>
        private void HideAreas(EditorDocument doc, IList<Rect> boxes)
        {
            var kind = string.Equals(_settings.EditorRedactStyle, "Blur", StringComparison.OrdinalIgnoreCase) ? Tool.Blur : Tool.Pixelate;
            var look = ToolPresets.Current(_settings, kind);
            Commit(() =>
            {
                foreach (var b in boxes)
                {
                    var item = new Annotation { Kind = kind, A = b.TopLeft, B = b.BottomRight, Colour = _colour, Stroke = 4 };
                    look.ApplyTo(item);
                    item.Stroke = Math.Max(6, item.Stroke); // a light preset is too weak to hide text
                    doc.Items.Add(item);
                }
            });
        }

        /// <summary>Recognises the text in the finished image, copies it and (unless confirm is false) shows what was copied.</summary>
        public Task<string> GrabTextAsync(bool confirm = true, Rect? area = null) =>
            ReadTextAsync(() => area == null ? RenderFinal() : CropPicture(RenderFinal(), area.Value), confirm);

        /// <summary>Toolbar action: prefer a marked area, otherwise keep the existing whole-image behavior.</summary>
        internal Task<string> GrabCurrentTextAsync(bool confirm = true) =>
            HasArea ? GrabAreaTextAsync(confirm) : GrabTextAsync(confirm, _band);

        private async Task<string> ReadTextAsync(Func<BitmapSource> picture, bool confirm)
        {
            var grab = EditorExtensions.GrabText;
            if (grab == null) return null;
            string text;
            NoCap.Text.OcrResult result;
            NoCap.Text.FontMatch match = null;
            Task<NoCap.Text.FontMatch> estimate = null;
            try
            {
                var image = picture();
                if (image == null) return null;
                Flash("Reading text…");
                result = await grab(image);
                text = result.ToText(_settings.GrabTextKeepLineBreaks);
                if (confirm)
                {
                    estimate = NoCap.Text.FontMatch.EstimateAsync(image, result);
                    if (_settings.GrabTextMatchFont) match = await estimate;
                }
            }
            catch (Exception ex) { Log.Error("Grab text failed", ex); if (confirm) NcDialog.Error(this, "Couldn't read the text", "NoCap couldn't recognise text in this image.", ex); return null; }
            if (_closing) return text;
            if (string.IsNullOrWhiteSpace(text))
            {
                Flash("No text found");
                if (confirm) NcDialog.Show(this, "No text found", "NoCap couldn't find any text in this image.", null, "OK", null, false, DialogKind.Info);
                return text ?? "";
            }
            bool copied = confirm ? await NoCap.Text.GrabTextWindow.CopyAsync(text, _settings.GrabTextMatchFont ? match : null) : ClipboardHelper.TrySetText(text);
            if (_closing) return text;
            Flash(copied ? "Text copied" : "Clipboard busy");
            if (confirm)
            {
                var preview = new NoCap.Text.GrabTextWindow(result, _settings, _saveSettings, System.Drawing.Rectangle.Empty, copied, match, estimate)
                { Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner };
                preview.Show();
            }
            return text;
        }

        private System.Windows.Threading.DispatcherTimer _flashTimer;
        private void Flash(string text)
        {
            _statusText.Text = text;
            _flashTimer?.Stop();
            _flashTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
            _flashTimer.Tick += (s, e) => { _statusText.Text = ""; _flashTimer.Stop(); };
            _flashTimer.Start();
        }

        private void OnClosing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            CommitText();
            FlushCaptureAutoSaves();
            var dirty = _docs.Where(d => d.Dirty).ToList();
            if (dirty.Count > 0)
            {
                string summary = dirty.Count == 1 ? (_docs.Count == 1 ? "This capture has markup that isn't saved yet." : dirty[0].DisplayName + " has markup that isn't saved yet.")
                                                  : dirty.Count + " tabs have changes that aren't saved yet.";
                var answer = NcDialog.Ask(this, "Save your changes?", summary, null, dirty.Count == 1 ? "Save" : "Save all", "Don't save", false, DialogKind.Confirm);
                if (answer == null) { e.Cancel = true; return; }
                if (answer == true)
                    foreach (var d in dirty)
                        if (!SaveDoc(d)) { e.Cancel = true; return; }
            }
            _closing = true;
            try { _saveSettings?.Invoke(); } catch (Exception ex) { Log.Warn("Settings save after editor close failed: " + ex.Message); }
        }

        // ---------- theme ----------

        private void ToggleTheme()
        {
            var next = ThemeManager.IsDark ? ThemeManager.Light : ThemeManager.Dark;
            _settings.Theme = next;
            ThemeManager.Apply(next);
            _saveSettings?.Invoke();
        }

        private void OnThemeChanged() { UpdateThemeToggle(); ThemeManager.ApplyTitleBar(this); RefreshProperties(); }

        private void UpdateThemeToggle()
        {
            if (_themeToggle == null) return;
            _themeToggle.Content = Icons.Make(ThemeManager.IsDark ? Icons.Sun : Icons.Moon);
            _themeToggle.ToolTip = ThemeManager.IsDark ? "Switch to light theme" : "Switch to dark theme";
            AutomationName(_themeToggle, (string)_themeToggle.ToolTip);
            _themeToggle.IsChecked = false;
        }
    }
}
