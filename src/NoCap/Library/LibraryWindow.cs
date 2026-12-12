using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NoCap.Editor;
using NoCap.Text;
using NoCap.Themes;
using NoCap.Ui;

namespace NoCap.Library
{
    /// <summary>
    /// Browse, search and organise captures: a virtualised thumbnail grid (only visible rows exist, so thousands of
    /// files stay fast), filters and a tag cloud on the left, and details with tags, text and actions on the right.
    /// Opening it rescans the captures folder (size + write time), and while it is open it reads the text in
    /// captures that haven't been read yet, one at a time. Nothing runs once it's closed.
    /// </summary>
    internal sealed class LibraryWindow : Window
    {
        public static LibraryWindow Instance { get; private set; }

        private readonly AppSettings _settings;
        private readonly Action _saveSettings;
        private readonly LibraryIndex _index;
        private readonly ThumbnailCache _thumbs;
        private readonly Func<string> _root;
        private readonly bool _readText;
        private volatile bool _open;

        // toolbar and filters
        private readonly TextBox _search = new TextBox();
        private readonly ComboBox _sort = new ComboBox { MinWidth = 112 };
        private readonly ComboBox _group = new ComboBox { MinWidth = 108 };
        private readonly ComboBox _kind = new ComboBox();
        private readonly ComboBox _date = new ComboBox();
        private readonly TextBox _from = new TextBox();
        private readonly TextBox _to = new TextBox();
        private readonly StackPanel _customRange = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        private readonly ComboBox _app = new ComboBox();
        private readonly CheckBox _favs = new CheckBox { Content = "Favourites only", Margin = new Thickness(0, 10, 0, 0) };
        private readonly WrapPanel _tagCloud = new WrapPanel();
        private readonly HashSet<string> _tagFilter = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // grid
        private readonly ListBox _list = new ListBox();
        private ObservableCollection<LibraryRow> _rows = new ObservableCollection<LibraryRow>();
        private readonly TextBlock _empty = new TextBlock { TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(40), MaxWidth = 420 };
        private readonly List<LibraryTile> _tiles = new List<LibraryTile>();
        private List<LibraryItem> _results = new List<LibraryItem>();
        private List<LibraryGrouping.Group> _groups = new List<LibraryGrouping.Group>();
        private readonly Dictionary<LibraryGroupBy, HashSet<string>> _collapsed = new Dictionary<LibraryGroupBy, HashSet<string>>();
        private readonly Dictionary<LibraryItem, int> _itemRows = new Dictionary<LibraryItem, int>();
        private int _columns = 1;

        // selection
        private readonly HashSet<LibraryItem> _selected = new HashSet<LibraryItem>();
        private LibraryItem _anchor, _focus;

        // details
        private readonly StackPanel _details = new StackPanel();
        private TextBox _renameBox;

        // status
        private readonly TextBlock _status = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock _work = new TextBlock { VerticalAlignment = VerticalAlignment.Center };

        private readonly DispatcherTimer _refreshTimer;
        private readonly Dictionary<string, BitmapSource> _placeholders = new Dictionary<string, BitmapSource>();
        private readonly TaskCompletionSource<bool> _ready = new TaskCompletionSource<bool>();
        private CancellationTokenSource _textCts;
        private bool _loadingFilters;

        public ThumbnailCache Thumbs => _thumbs;
        public bool IsOpen => _open;
        public double TileWidth => Math.Max(120, Math.Min(280, _settings.LibraryTileSize <= 0 ? 180 : _settings.LibraryTileSize));
        /// <summary>Completes once the opening rescan has finished and the grid shows its result.</summary>
        public Task Ready => _ready.Task;
        public IReadOnlyList<LibraryItem> Results => _results;
        public int Columns => _columns;
        public int RowCount => _rows.Count;
        internal IEnumerable<string> GroupHeadings => _rows.Where(r => r.Heading != null).Select(r => r.Heading);

        public static void ShowFor(NoCapApp app)
        {
            if (Instance != null && Instance.IsLoaded)
            {
                if (Instance.WindowState == WindowState.Minimized) Instance.WindowState = WindowState.Normal;
                Instance.Activate();
                return;
            }
            try
            {
                var w = new LibraryWindow(app.Settings, app.SaveSettingsSoon, LibraryService.Index, LibraryService.Thumbnails, () => app.Settings.EffectiveCaptureFolder, true);
                w.Show();
                w.Activate();
                w.Topmost = true; w.Topmost = false;
            }
            catch (Exception ex)
            {
                Log.Error("Library failed to open", ex);
                NcDialog.Error(null, "Couldn't open the library", "The details below are also in the log.", ex);
            }
        }

        public LibraryWindow(AppSettings settings, Action saveSettings, LibraryIndex index, ThumbnailCache thumbs, Func<string> root, bool readText)
        {
            _settings = settings;
            _saveSettings = saveSettings ?? (() => { });
            _index = index;
            _thumbs = thumbs;
            _root = root;
            _readText = readText;
            _loadingFilters = true; // no refreshes while the controls are being built
            Instance = this;

            Title = "NoCap library";
            Style = (Style)Application.Current.Resources["NcWindow"];
            Icon = AppIcons.LibraryIcon ?? AppIcons.WindowIcon; // its own icon, like the editor
            Width = 1180; Height = 760; MinWidth = 880; MinHeight = 480;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            WindowPlacementHelper.Restore(this, settings, "Library");

            _refreshTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(180) };
            _refreshTimer.Tick += (s, e) => { _refreshTimer.Stop(); RefreshNow(); };

            Content = BuildShell();
            _loadingFilters = false;
            ShowDetails();

            Loaded += OnLoaded;
            Closing += (s, e) =>
            {
                WindowPlacementHelper.Save(this, _settings, "Library");
                _saveSettings();
            };
            Closed += OnClosed;
            PreviewKeyDown += OnKey;
            _index.Changed += OnIndexChanged;
            ThemeManager.Changed += OnThemeChanged;
            SourceInitialized += (s, e) => { ThemeManager.ApplyTitleBar(this); Editor.EditorIdentity.AttachLibrary(this); }; // its own taskbar group
        }

        // ---------------- layout ----------------

        private UIElement BuildShell()
        {
            var root = new DockPanel();

            // status bar
            var statusBar = new DockPanel { Margin = new Thickness(0) };
            var statusHost = new Border { Child = statusBar, Padding = new Thickness(14, 6, 14, 6), BorderThickness = new Thickness(0, 1, 0, 0) };
            statusHost.SetResourceReference(Border.BackgroundProperty, "Nc.Panel");
            statusHost.SetResourceReference(Border.BorderBrushProperty, "Nc.Line");
            _status.SetResourceReference(TextBlock.ForegroundProperty, "Nc.TextMuted");
            _work.SetResourceReference(TextBlock.ForegroundProperty, "Nc.TextMuted");
            AutomationProperties.SetLiveSetting(_work, AutomationLiveSetting.Polite);
            DockPanel.SetDock(_work, Dock.Right);
            statusBar.Children.Add(_work);
            statusBar.Children.Add(_status);
            DockPanel.SetDock(statusHost, Dock.Bottom);
            root.Children.Add(statusHost);

            var body = new Grid();
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(220) });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 300 });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(320) });

            var side = BuildSidebar();
            body.Children.Add(side);

            var center = new DockPanel();
            center.Children.Add(BuildToolbar());
            var gridHost = new Grid();
            BuildGrid();
            gridHost.Children.Add(_list);
            _empty.SetResourceReference(TextBlock.ForegroundProperty, "Nc.TextMuted");
            gridHost.Children.Add(_empty);
            center.Children.Add(gridHost);
            Grid.SetColumn(center, 1);
            body.Children.Add(center);

            var detailsScroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false, Content = new Border { Padding = new Thickness(16), Child = _details } };
            var detailsHost = new Border { Child = detailsScroll, BorderThickness = new Thickness(1, 0, 0, 0) };
            detailsHost.SetResourceReference(Border.BackgroundProperty, "Nc.Panel");
            detailsHost.SetResourceReference(Border.BorderBrushProperty, "Nc.Line");
            Grid.SetColumn(detailsHost, 2);
            body.Children.Add(detailsHost);

            root.Children.Add(body);
            return root;
        }

        private FrameworkElement BuildToolbar()
        {
            var bar = new Grid { Margin = new Thickness(14, 12, 14, 8) };
            bar.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            bar.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            AutomationProperties.SetName(_search, "Search captures");
            _search.ToolTip = "Search file names, window titles, apps, web addresses, tags and text in captures (Ctrl+F)";
            _search.TextChanged += (s, e) => { if (!_loadingFilters) ScheduleRefresh(); };
            var hint = new TextBlock { Text = "Search names, apps, tags and text", TextTrimming = TextTrimming.CharacterEllipsis, IsHitTestVisible = false, Margin = new Thickness(10, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
            hint.SetResourceReference(TextBlock.ForegroundProperty, "Nc.TextMuted");
            _search.TextChanged += (s, e) => hint.Visibility = _search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            var searchHost = new Grid { Children = { _search, hint } };

            foreach (var (label, value) in new[] { ("Newest first", LibrarySort.Newest), ("Oldest first", LibrarySort.Oldest), ("Name", LibrarySort.Name), ("Largest first", LibrarySort.Largest), ("App", LibrarySort.App) })
                _sort.Items.Add(new ComboBoxItem { Content = label, Tag = value });
            Enum.TryParse(_settings.LibrarySort ?? "", out LibrarySort saved);
            _sort.SelectedItem = _sort.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (LibrarySort)i.Tag == saved) ?? _sort.Items[0];
            AutomationProperties.SetName(_sort, "Sort");
            _sort.SelectionChanged += (s, e) =>
            {
                if (_loadingFilters) return;
                _settings.LibrarySort = SelectedSort.ToString();
                _saveSettings();
                RefreshNow();
            };

            foreach (var (label, value) in new[] { ("None", LibraryGroupBy.None), ("Date captured", LibraryGroupBy.Date), ("Name", LibraryGroupBy.Name), ("App", LibraryGroupBy.App), ("File type", LibraryGroupBy.FileType) })
                _group.Items.Add(new ComboBoxItem { Content = label, Tag = value });
            Enum.TryParse(_settings.LibraryGroup ?? "", out LibraryGroupBy savedGroup);
            _group.SelectedItem = _group.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (LibraryGroupBy)i.Tag == savedGroup) ?? _group.Items[0];
            AutomationProperties.SetName(_group, "Group by");
            _group.ToolTip = "Group captures into sections. Sort controls the order within each section.";
            _group.SelectionChanged += (s, e) =>
            {
                if (_loadingFilters) return;
                _settings.LibraryGroup = SelectedGroup.ToString();
                _saveSettings();
                RefreshNow();
                if (_focus != null) ScrollToItem(_focus);
            };

            var refresh = new Button { Content = Icons.Make(Icons.Refresh), MinWidth = 34, Padding = new Thickness(6, 0, 6, 0), ToolTip = "Look for new and removed files (F5)", Margin = new Thickness(8, 0, 0, 0) };
            AutomationProperties.SetName(refresh, "Rescan the captures folder");
            refresh.Click += (s, e) => RescanSafe();
            var folder = new Button { Content = Icons.Make(Icons.Folder), MinWidth = 34, Padding = new Thickness(6, 0, 6, 0), ToolTip = "Open the captures folder", Margin = new Thickness(8, 0, 0, 0) };
            AutomationProperties.SetName(folder, "Open the captures folder");
            folder.Click += (s, e) =>
            {
                try { Directory.CreateDirectory(_root()); LibraryNative.OpenWithDefaultApp(_root()); }
                catch (Exception ex) { NcDialog.Error(this, "Couldn't open the folder", _root(), ex); }
            };

            var groupLabel = new TextBlock { Text = "Group by", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 6, 0) };
            groupLabel.SetResourceReference(TextBlock.ForegroundProperty, "Nc.Text");
            var ordering = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(12, 0, 0, 0), Children = { _sort, groupLabel, _group } };
            var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { refresh, folder } };
            Grid.SetColumn(ordering, 1);
            Grid.SetColumn(actions, 2);
            bar.Children.Add(searchHost);
            bar.Children.Add(ordering);
            bar.Children.Add(actions);
            bar.SizeChanged += (s, e) =>
            {
                // Reflow for width changes only. Measure the inline gap even while stacked so a layout pass can't flip the decision.
                if (!e.WidthChanged) return;
                double orderWidth = ordering.DesiredSize.Width - ordering.Margin.Left - ordering.Margin.Right;
                bool stack = StackOrdering(e.NewSize.Width, orderWidth, actions.DesiredSize.Width);
                Grid.SetRow(ordering, stack ? 1 : 0);
                Grid.SetColumn(ordering, stack ? 0 : 1);
                Grid.SetColumnSpan(ordering, stack ? 3 : 1);
                Grid.SetColumnSpan(searchHost, stack ? 2 : 1);
                ordering.Margin = stack ? new Thickness(0, 12, 0, 0) : new Thickness(12, 0, 0, 0);
            };
            DockPanel.SetDock(bar, Dock.Top);
            return bar;
        }

        // The width budget includes the inline gap and an adequate search field, even when the toolbar is stacked.
        internal static bool StackOrdering(double width, double orderWidth, double actionWidth) =>
            width < orderWidth + 12 + actionWidth + 184;

        private FrameworkElement BuildSidebar()
        {
            var sp = new StackPanel();
            sp.Children.Add(Heading("Show", 0));
            foreach (var (label, kind) in new (string, LibraryKind?)[] { ("All files", null), ("Images", LibraryKind.Image), ("NoCap projects", LibraryKind.Project), ("Videos", LibraryKind.Video), ("GIFs", LibraryKind.Gif) })
                _kind.Items.Add(new ComboBoxItem { Content = label, Tag = kind });
            _kind.SelectedIndex = 0;
            AutomationProperties.SetName(_kind, "File type");
            _kind.SelectionChanged += (s, e) => { if (!_loadingFilters) RefreshNow(); };
            sp.Children.Add(_kind);

            sp.Children.Add(Heading("Date", 14));
            foreach (var (label, preset) in new[] { ("Any time", DatePreset.Any), ("Today", DatePreset.Today), ("This week", DatePreset.ThisWeek), ("This month", DatePreset.ThisMonth), ("Between dates", DatePreset.Custom) })
                _date.Items.Add(new ComboBoxItem { Content = label, Tag = preset });
            _date.SelectedIndex = 0;
            AutomationProperties.SetName(_date, "Date");
            _date.SelectionChanged += (s, e) =>
            {
                _customRange.Visibility = SelectedDate == DatePreset.Custom ? Visibility.Visible : Visibility.Collapsed;
                if (!_loadingFilters) RefreshNow();
            };
            sp.Children.Add(_date);
            _customRange.Visibility = Visibility.Collapsed;
            _customRange.Children.Add(Labelled("From (YYYY-MM-DD)", _from));
            _customRange.Children.Add(Labelled("To (YYYY-MM-DD)", _to));
            _from.TextChanged += (s, e) => { if (!_loadingFilters) ScheduleRefresh(); };
            _to.TextChanged += (s, e) => { if (!_loadingFilters) ScheduleRefresh(); };
            AutomationProperties.SetName(_from, "From date");
            AutomationProperties.SetName(_to, "To date");
            sp.Children.Add(_customRange);

            sp.Children.Add(Heading("App", 14));
            AutomationProperties.SetName(_app, "App");
            _app.SelectionChanged += (s, e) => { if (!_loadingFilters) RefreshNow(); };
            sp.Children.Add(_app);

            _favs.Checked += (s, e) => { if (!_loadingFilters) RefreshNow(); };
            _favs.Unchecked += (s, e) => { if (!_loadingFilters) RefreshNow(); };
            sp.Children.Add(_favs);

            sp.Children.Add(Heading("Tags", 16));
            sp.Children.Add(_tagCloud);

            var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false, Content = new Border { Padding = new Thickness(14), Child = sp } };
            var host = new Border { Child = scroll, BorderThickness = new Thickness(0, 0, 1, 0) };
            host.SetResourceReference(Border.BackgroundProperty, "Nc.Panel");
            host.SetResourceReference(Border.BorderBrushProperty, "Nc.Line");
            return host;
        }

        private static TextBlock Heading(string text, double top)
        {
            var t = new TextBlock { Text = text.ToUpperInvariant(), FontSize = 11, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, top, 0, 6) };
            t.SetResourceReference(TextBlock.ForegroundProperty, "Nc.TextMuted");
            return t;
        }

        private static FrameworkElement Labelled(string label, FrameworkElement control)
        {
            var l = new TextBlock { Text = label, FontSize = 11, Margin = new Thickness(0, 4, 0, 2) };
            l.SetResourceReference(TextBlock.ForegroundProperty, "Nc.TextMuted");
            return new StackPanel { Children = { l, control } };
        }

        private void BuildGrid()
        {
            _list.Background = Brushes.Transparent;
            _list.BorderThickness = new Thickness(0);
            _list.Padding = new Thickness(0, 0, 0, 8);
            _list.Focusable = true;
            _list.FocusVisualStyle = null;
            KeyboardNavigation.SetTabNavigation(_list, KeyboardNavigationMode.Continue);
            AutomationProperties.SetName(_list, "Captures");
            ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
            ScrollViewer.SetVerticalScrollBarVisibility(_list, ScrollBarVisibility.Auto);
            ScrollViewer.SetCanContentScroll(_list, true);
            VirtualizingPanel.SetIsVirtualizing(_list, true);
            VirtualizingPanel.SetVirtualizationMode(_list, VirtualizationMode.Recycling);
            VirtualizingPanel.SetScrollUnit(_list, ScrollUnit.Pixel);
            VirtualizingPanel.SetCacheLengthUnit(_list, VirtualizationCacheLengthUnit.Page);
            VirtualizingPanel.SetCacheLength(_list, new VirtualizationCacheLength(1, 1));

            var container = new Style(typeof(ListBoxItem));
            container.Setters.Add(new Setter(FocusableProperty, false));
            container.Setters.Add(new Setter(Control.TemplateProperty, new ControlTemplate(typeof(ListBoxItem)) { VisualTree = new FrameworkElementFactory(typeof(ContentPresenter)) }));
            _list.ItemContainerStyle = container;
            _list.ItemTemplate = new DataTemplate(typeof(LibraryRow)) { VisualTree = new FrameworkElementFactory(typeof(LibraryRowView)) };
            _list.ItemsSource = _rows;
            _list.SizeChanged += (s, e) => { if (ComputeColumns() != _columns) RebuildRows(); };
            _list.MouseLeftButtonDown += (s, e) =>
            {
                var mods = CaptureFiles.HeldModifiers();
                FocusGrid();
                if ((mods & (ModifierKeys.Control | ModifierKeys.Shift)) == 0) ClearSelection();
            };
        }

        // ---------------- loading and refreshing ----------------

        private async void OnLoaded(object sender, RoutedEventArgs e)
        {
            _open = true;
            LoadFilterChoices();
            RefreshNow();
            FocusGrid();
            try { await RescanAsync(); }
            catch (Exception ex) { Log.Error("Library rescan failed", ex); _work.Text = "Couldn't read the captures folder: " + ex.Message; }
            finally { _ready.TrySetResult(true); }
            var items = _index.Items;
            _ = Task.Run(() =>
            {
                try { int n = _thumbs.Prune(items); if (n > 0) Log.Info("Library removed " + n + " old thumbnails"); }
                catch (Exception ex) { Log.Warn("Thumbnail prune: " + ex.Message); }
            });
            StartReadingText();
        }

        private async Task RescanAsync()
        {
            string root = _root();
            _work.Text = "Looking for new files…";
            var result = await Task.Run(() => _index.Rescan(root));
            _work.Text = result.Any ? "Found " + result.Added.Count + " new, " + result.Removed.Count + " removed, " + result.Changed.Count + " changed" : "";
            LoadFilterChoices();
            RefreshNow();
            StartReadingText();
        }

        private async void RescanSafe()
        {
            try { await RescanAsync(); }
            catch (Exception ex) { Log.Error("Library rescan failed", ex); _work.Text = "Couldn't read the captures folder: " + ex.Message; }
        }

        private void OnClosed(object sender, EventArgs e)
        {
            _open = false;
            _textCts?.Cancel();
            _refreshTimer.Stop();
            _thumbs.ClearMemory();
            _index.Changed -= OnIndexChanged;
            ThemeManager.Changed -= OnThemeChanged;
            if (Instance == this) Instance = null;
            Task.Run(() => { try { _index.Flush(); } catch (Exception ex) { Log.Error("Library index save failed", ex); } });
        }

        private void OnIndexChanged()
        {
            if (!_open) return;
            Dispatcher.BeginInvoke(new Action(() => { LoadFilterChoices(); ScheduleRefresh(); }));
        }

        private void OnThemeChanged()
        {
            _placeholders.Clear();
            RefreshTiles();
        }

        private void ScheduleRefresh()
        {
            _refreshTimer.Stop();
            _refreshTimer.Start();
        }

        private LibrarySort SelectedSort => _sort.SelectedItem is ComboBoxItem i ? (LibrarySort)i.Tag : LibrarySort.Newest;
        private LibraryGroupBy SelectedGroup => _group.SelectedItem is ComboBoxItem i ? (LibraryGroupBy)i.Tag : LibraryGroupBy.None;
        private DatePreset SelectedDate => _date.SelectedItem is ComboBoxItem i ? (DatePreset)i.Tag : DatePreset.Any;

        private static DateTime? ParseDate(string text)
        {
            text = (text ?? "").Trim();
            if (text.Length == 0) return null;
            if (DateTime.TryParseExact(text, new[] { "yyyy-MM-dd", "yyyy-M-d", "yyyy/MM/dd" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) return d;
            return DateTime.TryParse(text, CultureInfo.CurrentCulture, DateTimeStyles.None, out d) ? d : (DateTime?)null;
        }

        /// <summary>The query the filters describe.</summary>
        public LibraryQuery CurrentQuery()
        {
            var q = new LibraryQuery
            {
                Text = _search.Text,
                Kind = _kind.SelectedItem is ComboBoxItem k ? (LibraryKind?)k.Tag : null,
                Date = SelectedDate,
                From = ParseDate(_from.Text),
                To = ParseDate(_to.Text),
                App = _app.SelectedItem is ComboBoxItem a ? a.Tag as string : null,
                FavouritesOnly = _favs.IsChecked == true,
                Sort = SelectedSort,
            };
            q.Tags.AddRange(_tagFilter);
            return q;
        }

        /// <summary>Self-test and Ctrl+F: set the search text and show the result right away.</summary>
        public void SetSearch(string text)
        {
            _search.Text = text ?? "";
            RefreshNow();
        }

        // a tile that is pressed or being dragged out keeps its row: refreshes wait until it is let go
        private bool _tilePressed, _refreshWaiting;

        internal void TilePressed() => _tilePressed = true;

        internal void TileReleased()
        {
            _tilePressed = false;
            if (_refreshWaiting && !CaptureFiles.IsDragging) { _refreshWaiting = false; ScheduleRefresh(); }
        }

        public void RefreshNow()
        {
            _refreshTimer.Stop();
            if (_tilePressed || CaptureFiles.IsDragging) { _refreshWaiting = true; return; }
            var now = DateTime.Now;
            var sorted = _index.Query(CurrentQuery(), now);
            var group = SelectedGroup;
            _groups = LibraryGrouping.Partition(sorted, group, now, CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek);
            RebuildRows();
            RefreshTiles();
            BuildTagCloud();
            int total = _index.Count;
            _status.Text = total == 0 ? "No captures yet" : sorted.Count == total ? total.ToString("N0") + (total == 1 ? " capture" : " captures") : sorted.Count.ToString("N0") + " of " + total.ToString("N0") + " captures";
            if (total == 0) _empty.Text = "No captures yet. Everything NoCap saves to " + _root() + " shows up here.";
            else _empty.Text = "Nothing matches. Try other words or clear a filter.";
            _empty.Visibility = sorted.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (!_details.IsKeyboardFocusWithin) ShowDetails(); // don't pull the caret out of the tag or name box
        }

        private void LoadFilterChoices()
        {
            _loadingFilters = true;
            try
            {
                string current = _app.SelectedItem is ComboBoxItem c ? c.Tag as string : null;
                _app.Items.Clear();
                _app.Items.Add(new ComboBoxItem { Content = "All apps", Tag = null });
                foreach (var a in _index.Apps()) _app.Items.Add(new ComboBoxItem { Content = a, Tag = a });
                _app.SelectedItem = _app.Items.OfType<ComboBoxItem>().FirstOrDefault(i => string.Equals(i.Tag as string, current, StringComparison.OrdinalIgnoreCase)) ?? _app.Items[0];
            }
            finally { _loadingFilters = false; }
        }

        private void BuildTagCloud()
        {
            _tagCloud.Children.Clear();
            var tags = _index.TagCounts();
            _tagFilter.RemoveWhere(t => !tags.Any(kv => string.Equals(kv.Key, t, StringComparison.OrdinalIgnoreCase)));
            if (tags.Count == 0)
            {
                var none = new TextBlock { Text = "Add tags to a capture in its details. They show up here so you can filter by them.", TextWrapping = TextWrapping.Wrap, FontSize = 12 };
                none.SetResourceReference(TextBlock.ForegroundProperty, "Nc.TextMuted");
                _tagCloud.Children.Add(none);
                return;
            }
            int max = tags.Max(kv => kv.Value);
            foreach (var kv in tags.Take(60))
            {
                string tag = kv.Key;
                var label = new TextBlock { Text = tag + "  " + kv.Value, FontSize = 12 + (max > 1 ? 3.0 * (kv.Value - 1) / (max - 1) : 0) };
                var b = new ToggleButton { Style = (Style)Application.Current.Resources["Nc.Tool"], Content = label, IsChecked = _tagFilter.Contains(tag), MinHeight = 26, Margin = new Thickness(0, 0, 4, 4), ToolTip = "Show only captures tagged \"" + tag + "\"" };
                AutomationProperties.SetName(b, "Tag " + tag);
                b.Click += (s, e) =>
                {
                    if (b.IsChecked == true) _tagFilter.Add(tag); else _tagFilter.Remove(tag);
                    RefreshNow();
                };
                _tagCloud.Children.Add(b);
            }
        }

        // ---------------- grid rows ----------------

        private int ComputeColumns()
        {
            double width = _list.ActualWidth - 16 - SystemParameters.VerticalScrollBarWidth;
            double tile = TileWidth + 16 + 12;
            return Math.Max(1, (int)Math.Floor(width / tile));
        }

        private void RebuildRows()
        {
            _columns = ComputeColumns();
            var rows = new List<LibraryRow>();
            _itemRows.Clear();
            var visible = new List<LibraryItem>();
            _collapsed.TryGetValue(SelectedGroup, out var collapsed);
            foreach (var group in _groups)
            {
                bool folded = group.Key != null && collapsed?.Contains(group.Key) == true;
                int start = visible.Count;
                if (group.Heading != null)
                    rows.Add(new LibraryRow { Items = Array.Empty<LibraryItem>(), Index = rows.Count, Start = start,
                        GroupKey = group.Key, Heading = group.Heading, GroupCount = group.Items.Count, Collapsed = folded });
                if (folded) continue;
                visible.AddRange(group.Items);
                for (int offset = 0; offset < group.Items.Count; offset += _columns)
                {
                    var items = new LibraryItem[Math.Min(_columns, group.Items.Count - offset)];
                    group.Items.CopyTo(offset, items, 0, items.Length);
                    int index = rows.Count;
                    foreach (var item in items) _itemRows[item] = index;
                    rows.Add(new LibraryRow { Items = items, Index = index, Start = start + offset });
                }
            }
            _results = visible;
            // A folded group must never leave hidden captures selected for Copy, Delete or Open.
            _selected.RemoveWhere(i => !_itemRows.ContainsKey(i));
            if (_focus != null && !_itemRows.ContainsKey(_focus)) _focus = _selected.FirstOrDefault();
            if (_anchor != null && !_itemRows.ContainsKey(_anchor)) _anchor = _focus;
            if (_rows.Count == 0 || rows.Count < _rows.Count / 2)
            {
                _rows = new ObservableCollection<LibraryRow>(rows);
                _list.ItemsSource = _rows;
                return;
            }
            for (int i = 0; i < rows.Count; i++)
            {
                if (i >= _rows.Count) _rows.Add(rows[i]);
                else if (!SameRow(_rows[i], rows[i])) _rows[i] = rows[i];
            }
            while (_rows.Count > rows.Count) _rows.RemoveAt(_rows.Count - 1);
        }

        private static bool SameRow(LibraryRow a, LibraryRow b)
        {
            if (a.Start != b.Start || a.GroupKey != b.GroupKey || a.Heading != b.Heading
                || a.GroupCount != b.GroupCount || a.Collapsed != b.Collapsed || a.Items.Length != b.Items.Length) return false;
            for (int i = 0; i < a.Items.Length; i++) if (!ReferenceEquals(a.Items[i], b.Items[i])) return false;
            return true;
        }

        internal void ToggleGroup(LibraryRow header, bool restoreFocus)
        {
            if (header?.GroupKey == null || !_rows.Contains(header) || SelectedGroup == LibraryGroupBy.None
                || _tilePressed || CaptureFiles.IsDragging) return;
            var mode = SelectedGroup;
            if (!_collapsed.TryGetValue(mode, out var keys))
                _collapsed[mode] = keys = new HashSet<string>(StringComparer.CurrentCultureIgnoreCase);
            if (!keys.Add(header.GroupKey)) keys.Remove(header.GroupKey);
            RebuildRows();
            OnSelectionChanged();
            var replacement = _rows.First(r => string.Equals(r.GroupKey, header.GroupKey, StringComparison.Ordinal));
            _list.ScrollIntoView(replacement);
            if (restoreFocus)
                Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
                {
                    if (!_open || SelectedGroup != mode) return;
                    var container = _list.ItemContainerGenerator.ContainerFromItem(replacement);
                    if (FindGroupHeader(container) is Button button) button.Focus();
                }));
        }

        private static Button FindGroupHeader(DependencyObject visual)
        {
            if (visual == null) return null;
            if (visual is LibraryRowView row) return row.GroupButton;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(visual); i++)
                if (FindGroupHeader(VisualTreeHelper.GetChild(visual, i)) is Button button) return button;
            return null;
        }

        internal void RegisterTile(LibraryTile tile) => _tiles.Add(tile);

        /// <summary>The visible tile showing an item, or null (self-test).</summary>
        internal LibraryTile TileFor(LibraryItem item) => _tiles.FirstOrDefault(t => ReferenceEquals(t.Item, item) && t.IsVisible);

        private void RefreshTiles()
        {
            foreach (var t in _tiles) if (t.Item != null) t.Bind(t.Item);
        }

        public BitmapSource PlaceholderFor(LibraryKind kind)
        {
            string key = kind + (ThemeManager.IsDark ? ".dark" : ".light");
            if (!_placeholders.TryGetValue(key, out var b)) _placeholders[key] = b = ThumbnailCache.Placeholder(kind, ThemeManager.IsDark);
            return b;
        }

        public void FocusGrid()
        {
            if (!_list.IsKeyboardFocused) _list.Focus();
        }

        private void ScrollToItem(LibraryItem item)
        {
            if (_itemRows.TryGetValue(item, out int row) && row < _rows.Count) _list.ScrollIntoView(_rows[row]);
        }

        // ---------------- selection ----------------

        public bool IsSelected(LibraryItem item) => _selected.Contains(item);
        public IReadOnlyCollection<LibraryItem> Selection => _selected;

        public void Select(LibraryItem item, bool toggle, bool extend)
        {
            if (item == null) return;
            if (extend && _anchor != null && _results.Contains(_anchor))
            {
                int a = _results.IndexOf(_anchor), b = _results.IndexOf(item);
                if (!toggle) _selected.Clear();
                for (int i = Math.Min(a, b); i <= Math.Max(a, b); i++) _selected.Add(_results[i]);
            }
            else if (toggle)
            {
                if (!_selected.Remove(item)) _selected.Add(item);
                _anchor = item;
            }
            else
            {
                _selected.Clear();
                _selected.Add(item);
                _anchor = item;
            }
            _focus = _selected.Contains(item) ? item : _selected.FirstOrDefault();
            OnSelectionChanged();
        }

        private void ClearSelection()
        {
            if (_selected.Count == 0) return;
            _selected.Clear(); _focus = null;
            OnSelectionChanged();
        }

        private int _copyVersion;
        private readonly SemaphoreSlim _copyGate = new SemaphoreSlim(1);

        internal async void CopyPickedImage(LibraryItem item)
        {
            if (!CaptureFiles.IsPicture(item.Path) || _selected.Count != 1 || !IsSelected(item)) return;
            int version = ++_copyVersion;
            await _copyGate.WaitAsync();
            try
            {
                if (!_open || version != _copyVersion) return;
                var doc = EditorWindow.FindOpenDocument(item.Path);
                var image = doc != null ? (doc.Items.Count == 0 ? doc.Image : EditorWindow.RenderDocument(doc))
                    : ProjectFile.IsProject(item.Path) ? CaptureFiles.CurrentImage(item.Path, out _)
                    : await Task.Run(() => EditorWindow.LoadImageFile(item.Path));
                if (!_open || version != _copyVersion) return;
                if (!image.IsFrozen) image = (BitmapSource)image.GetAsFrozen();
                var result = await CapturePipeline.StartClipboardCopy(image);
                if (_open && version == _copyVersion)
                    _work.Text = result.Copied ? "Copied to clipboard" : "Could not copy the image. Try again.";
            }
            catch (Exception ex)
            {
                Log.Warn("Library selection copy: " + ex.Message);
                if (_open && version == _copyVersion) _work.Text = "Could not copy the image.";
            }
            finally { _copyGate.Release(); }
        }

        private void OnSelectionChanged()
        {
            ++_copyVersion;
            foreach (var t in _tiles) t.UpdateLook();
            ShowDetails();
        }

        private List<LibraryItem> SelectedItems() => _results.Where(_selected.Contains).ToList();

        // ---------------- keyboard ----------------

        private void OnKey(object sender, KeyEventArgs e)
        {
            bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0, shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
            if (ctrl && e.Key == Key.F) { _search.Focus(); _search.SelectAll(); e.Handled = true; return; }
            if (e.Key == Key.F5) { RescanSafe(); e.Handled = true; return; }
            if (Keyboard.FocusedElement is TextBox box)
            {
                if (e.Key == Key.Escape && box == _search && _search.Text.Length > 0) { _search.Text = ""; e.Handled = true; }
                else if (e.Key == Key.Down && box == _search && _results.Count > 0) { FocusGrid(); if (_focus == null) Select(_results[0], false, false); e.Handled = true; }
                return;
            }
            // grid keys only while the grid (or nothing in particular) has focus, so buttons, combo boxes and
            // tag chips keep their own Enter, Space and arrow keys
            var focused = Keyboard.FocusedElement as DependencyObject;
            if (focused != null && focused != this && focused != _list) return;
            if (ctrl && e.Key == Key.A) { foreach (var i in _results) _selected.Add(i); _anchor = _results.FirstOrDefault(); _focus = _focus ?? _anchor; OnSelectionChanged(); e.Handled = true; return; }
            if (ctrl && e.Key == Key.C) { CopySelected(); e.Handled = true; return; }
            if (e.Key == Key.Apps || (shift && !ctrl && (e.Key == Key.System ? e.SystemKey : e.Key) == Key.F10)) { ShowFocusMenu(); e.Handled = true; return; }
            switch (e.Key)
            {
                case Key.Left: Move(-1, shift); break;
                case Key.Right: Move(1, shift); break;
                case Key.Up: MoveRows(-1, shift); break;
                case Key.Down: MoveRows(1, shift); break;
                case Key.PageUp: MoveRows(-3, shift); break;
                case Key.PageDown: MoveRows(3, shift); break;
                case Key.Home: MoveTo(0, shift); break;
                case Key.End: MoveTo(_results.Count - 1, shift); break;
                case Key.Enter: OpenSelected(); break;
                case Key.Delete:
                    // Only the capture grid owns this shortcut, not a tile action, scrollbar or the window itself.
                    if (Keyboard.Modifiers != ModifierKeys.None || focused != _list) return;
                    if (!e.IsRepeat) DeleteSelected();
                    break;
                case Key.F2: if (_renameBox != null && _renameBox.IsEnabled) { _renameBox.Focus(); _renameBox.SelectAll(); } break;
                case Key.Escape: ClearSelection(); break;
                default: return;
            }
            e.Handled = true;
        }

        private void ShowFocusMenu()
        {
            var item = _focus ?? SelectedItems().FirstOrDefault();
            if (item == null) return;
            var tile = _tiles.FirstOrDefault(t => ReferenceEquals(t.Item, item) && t.IsVisible);
            if (tile != null) ShowTileMenu(tile, keyboard: true);
            else { var m = BuildItemMenu(); NcMenu.ShowAt(m, _list, new Rect(0, 0, 1, 1)); }
        }

        private void Move(int delta, bool extend)
        {
            if (_results.Count == 0) return;
            int idx = _focus == null ? -1 : _results.IndexOf(_focus);
            int next = idx < 0 ? 0 : Math.Max(0, Math.Min(_results.Count - 1, idx + delta));
            MoveTo(next, extend);
        }

        internal void MoveRows(int delta, bool extend)
        {
            if (SelectedGroup == LibraryGroupBy.None) { Move(delta * _columns, extend); return; }
            if (_focus == null || !_itemRows.TryGetValue(_focus, out int row)) { MoveTo(0, extend); return; }
            int column = Array.IndexOf(_rows[row].Items, _focus);
            int next = row, remaining = Math.Abs(delta), direction = Math.Sign(delta);
            for (int i = row + direction; remaining > 0 && i >= 0 && i < _rows.Count; i += direction)
            {
                if (_rows[i].Items.Length == 0) continue; // section header, not a capture
                next = i;
                remaining--;
            }
            var target = _rows[next];
            MoveTo(target.Start + Math.Max(0, Math.Min(column, target.Items.Length - 1)), extend);
        }

        private void MoveTo(int index, bool extend)
        {
            if (index < 0 || index >= _results.Count) return;
            Select(_results[index], false, extend);
            ScrollToItem(_results[index]);
            if (!extend) CopyPickedImage(_results[index]);
        }

        // ---------------- actions ----------------

        public void OpenSelected()
        {
            var item = _focus ?? SelectedItems().FirstOrDefault();
            if (item == null) return;
            if (!File.Exists(item.Path)) { Missing(item); return; }
            try
            {
                switch (item.Kind)
                {
                    case LibraryKind.Image:
                    case LibraryKind.Gif:
                        EditorWindow.OpenPath(item.Path, _settings, _saveSettings);
                        break;
                    case LibraryKind.Project:
                        if (LibraryService.OpenProject?.Invoke(item.Path) == true) break;
                        LibraryNative.OpenWithDefaultApp(item.Path);
                        break;
                    default:
                        LibraryNative.OpenWithDefaultApp(item.Path);
                        break;
                }
            }
            catch (Exception ex) { NcDialog.Error(this, "Couldn't open " + item.Name, "The details below are also in the log.", ex); }
        }

        private void Missing(LibraryItem item)
        {
            NcDialog.Show(this, "That file has gone", item.Name + " was moved or deleted outside NoCap. The library will forget it.", null, "OK", null, false, DialogKind.Warning);
            _index.Remove(new[] { item.Path });
        }

        private void ShowInFolder()
        {
            var item = _focus ?? SelectedItems().FirstOrDefault();
            if (item == null) return;
            try { LibraryNative.ShowInFolder(item.Path); }
            catch (Exception ex) { NcDialog.Error(this, "Couldn't open the folder", item.Path, ex); }
        }

        /// <summary>Copies the selected files, the same way a drag carries them (files plus, for one picture, the picture as it looks now).</summary>
        private void CopySelected()
        {
            ++_copyVersion;
            var items = SelectedItems().Where(i => File.Exists(i.Path)).ToList();
            if (items.Count == 0) return;
            bool ok = CaptureFiles.Copy(items.Select(i => i.Path).ToList());
            _work.Text = ok ? (items.Count == 1 ? "Copied " + items[0].Name : "Copied " + items.Count + " files") : "The clipboard is busy. Try again in a moment.";
        }

        internal void DragOut(LibraryTile tile)
        {
            if (tile.Item == null) return;
            if (!IsSelected(tile.Item)) Select(tile.Item, false, false);
            var items = SelectedItems().Where(i => File.Exists(i.Path)).ToList();
            if (items.Count == 0) return;
            // the pressed tile's capture leads (its thumbnail is on the card), and every selected tile fades while it's dragged
            var lead = items.FirstOrDefault(i => ReferenceEquals(i, tile.Item));
            if (lead != null) { items.Remove(lead); items.Insert(0, lead); }
            var dim = items.Select(TileFor).Where(t => t != null).Cast<UIElement>().ToList();
            CaptureFiles.StartDrag(tile, items.Select(i => i.Path).ToArray(), dim);
        }

        private void DeleteSelected() => DeleteItems(SelectedItems());

        internal void DeleteTile(LibraryItem item) => DeleteItems(new[] { item });

        private void DeleteItems(IEnumerable<LibraryItem> items)
        {
            var paths = items.Select(i => i.Path).ToList();
            if (!CaptureFiles.ConfirmDelete(this, paths)) return;
            bool ok = CaptureFiles.Delete(this, paths, _index, out var error);
            RefreshNow(); // prunes only captures that disappeared; unaffected selections stay picked
            if (!ok) NcDialog.Show(this, "Some files weren't deleted", error ?? "Windows didn't delete every file.", null, "OK", null, false, DialogKind.Warning);
        }

        // ---------------- right-click menu ----------------

        /// <summary>Right-click on a tile: it joins (or becomes) the selection, then the capture menu opens.</summary>
        internal void ShowTileMenu(LibraryTile tile, bool keyboard = false)
        {
            if (tile?.Item == null) return;
            if (!IsSelected(tile.Item)) Select(tile.Item, false, false);
            else { _focus = tile.Item; ShowDetails(); }
            var m = BuildItemMenu();
            if (keyboard) NcMenu.ShowAt(m, tile, new Rect(0, 0, tile.ActualWidth, tile.ActualHeight));
            else NcMenu.Show(m, tile);
        }

        /// <summary>Open in editor, Copy, Send to, Show in folder, Rename, Add to guide, Delete for the selection.</summary>
        internal ContextMenu BuildItemMenu()
        {
            var items = SelectedItems();
            var focus = _focus != null && _selected.Contains(_focus) ? _focus : items.FirstOrDefault();
            if (focus != null) { items.Remove(focus); items.Insert(0, focus); }
            var menu = CaptureFiles.BuildMenu(new CaptureFiles.MenuTarget
            {
                Paths = items.Select(i => i.Path).ToList(),
                Owner = this,
                Open = OpenSelected,
                OpenLabel = focus == null || focus.Kind == LibraryKind.Image || focus.Kind == LibraryKind.Project ? "Open in editor" : "Open",
                Copy = CopySelected,
                ShowInFolder = ShowInFolder,
                Rename = items.Count == 1 ? (Action)BeginRename : null,
                Delete = DeleteSelected,
                Favourite = items.Count > 0 && items.All(i => i.Favourite),
                SetFavourite = on => SetFavourite(items, on),
            });
            if (items.Count == 2 && items.All(i => i.Kind == LibraryKind.Image || i.Kind == LibraryKind.Project || i.Kind == LibraryKind.Gif))
            {
                var pair = items.OrderBy(i => i.Time).ThenBy(i => i.Path, StringComparer.OrdinalIgnoreCase).ToArray();
                NcMenu.Separator(menu);
                var compare = NcMenu.Sub(menu, "compare", "Before and _after");
                NcMenu.Item(compare, "compare-horizontal", "Side by _side", () => OpenComparison(pair, false));
                NcMenu.Item(compare, "compare-stacked", "_Stacked", () => OpenComparison(pair, true));
            }
            return menu;
        }

        private void OpenComparison(LibraryItem[] pair, bool stacked)
        {
            try
            {
                var before = CaptureFiles.CurrentImage(pair[0].Path, out _);
                var after = CaptureFiles.CurrentImage(pair[1].Path, out _);
                var image = CaptureComparison.Compose(before, after, stacked, out var labels);
                var editor = new EditorWindow(image, null, "Before and after", _settings, _saveSettings);
                foreach (var label in labels) editor.AddAnnotation(label);
                if (EditorWindow.OpenAsTab(editor)) return;
                editor.Show();
                editor.Activate();
            }
            catch (Exception ex)
            {
                NcDialog.Error(this, "Couldn't create comparison", "Check that both images are available.", ex);
            }
        }

        /// <summary>Marks or unmarks captures as favourites (the menu, the details pane and the star on each tile).</summary>
        internal void SetFavourite(IEnumerable<LibraryItem> items, bool favourite)
        {
            foreach (var i in items.ToList()) _index.SetFavourite(i, favourite);
            foreach (var t in _tiles) t.UpdateLook();
            ShowDetails();
        }

        private void BeginRename()
        {
            ShowDetails();
            if (_renameBox == null || !_renameBox.IsEnabled) return;
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => { _renameBox.Focus(); _renameBox.SelectAll(); }));
        }

        // ---------------- text in captures ----------------

        private void StartReadingText()
        {
            if (!_readText || !_open || !_settings.LibraryReadText || !TextRecognizer.IsAvailable) return;
            if (_textCts != null && !_textCts.IsCancellationRequested) return; // already running
            var cts = _textCts = new CancellationTokenSource();
            Task.Run(() => ReadTextLoop(cts));
        }

        private async Task ReadTextLoop(CancellationTokenSource cts)
        {
            var ct = cts.Token;
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    var pending = _index.Items.Where(i => i.IsImage && !i.OcrDone).OrderByDescending(i => i.Time).ToList();
                    if (pending.Count == 0) break;
                    Post(() => _work.Text = "Reading text in captures: " + pending.Count.ToString("N0") + " to go");
                    var item = pending[0];
                    await ReadTextAsync(item).ConfigureAwait(false);
                    Post(() =>
                    {
                        if (ReferenceEquals(item, _focus)) ShowDetails();
                        if (_search.Text.Trim().Length > 0) ScheduleRefresh();
                    });
                    await Task.Delay(120, ct).ConfigureAwait(false);
                }
                Post(() => { if (_work.Text.StartsWith("Reading text")) _work.Text = ""; });
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Log.Warn("Library text reading stopped: " + ex.Message); }
            finally { cts.Cancel(); }
        }

        private void Post(Action a)
        {
            if (!_open) return;
            try { Dispatcher.BeginInvoke(DispatcherPriority.Background, a); } catch { }
        }

        /// <summary>Recognises one capture's text and stores it (an unreadable file is marked done with no text).</summary>
        internal async Task ReadTextAsync(LibraryItem item)
        {
            try
            {
                var image = await Task.Run(() => LibraryService.LoadForEditor(item.Path)).ConfigureAwait(false);
                var result = await TextRecognizer.RecognizeAsync(image).ConfigureAwait(false);
                _index.SetText(item, result.ToText(true));
            }
            catch (Exception ex)
            {
                Log.Warn("Couldn't read text in " + item.Name + ": " + ex.Message);
                _index.SetText(item, "");
            }
        }

        // ---------------- details pane ----------------

        private void ShowDetails()
        {
            _details.Children.Clear();
            _renameBox = null;
            var items = SelectedItems();
            var item = _focus != null && _selected.Contains(_focus) ? _focus : items.FirstOrDefault();
            if (item == null)
            {
                var hint = new TextBlock { Text = "Select a capture to see where it came from, add tags, read its text, rename or delete it.\n\nDouble-click opens it. Drag captures into other apps to attach them.", TextWrapping = TextWrapping.Wrap };
                hint.SetResourceReference(TextBlock.ForegroundProperty, "Nc.TextMuted");
                _details.Children.Add(hint);
                return;
            }

            var preview = new Image { Stretch = Stretch.Uniform, MaxHeight = 200, Margin = new Thickness(0, 0, 0, 12), Source = _thumbs.FromMemory(item) ?? PlaceholderFor(item.Kind) };
            RenderOptions.SetBitmapScalingMode(preview, BitmapScalingMode.HighQuality);
            if (_thumbs.FromMemory(item) == null)
            {
                var wanted = item;
                _thumbs.Request(item, () => _open && ReferenceEquals(_focus, wanted), b => { if (b != null && ReferenceEquals(_focus, wanted)) preview.Source = b; });
            }
            var frame = new Border { Child = preview, CornerRadius = new CornerRadius(6), Padding = new Thickness(4), Margin = new Thickness(0, 0, 0, 12) };
            frame.SetResourceReference(Border.BackgroundProperty, "Nc.Canvas");
            _details.Children.Add(frame);

            if (items.Count > 1)
            {
                var multi = new TextBlock { Text = items.Count + " captures selected", FontSize = 16, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) };
                multi.SetResourceReference(TextBlock.ForegroundProperty, "Nc.Text");
                _details.Children.Add(multi);
                var sub = new TextBlock { Text = "Showing " + item.Name + ". Copy, drag, tag and delete work on all of them.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) };
                sub.SetResourceReference(TextBlock.ForegroundProperty, "Nc.TextMuted");
                _details.Children.Add(sub);
            }
            else
            {
                // rename
                _renameBox = new TextBox { Text = Path.GetFileNameWithoutExtension(item.Name) };
                AutomationProperties.SetName(_renameBox, "File name");
                var renameError = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 4, 0, 0) };
                renameError.SetResourceReference(TextBlock.ForegroundProperty, "Nc.Danger");
                var renameButton = new Button { Content = "Rename", Margin = new Thickness(6, 0, 0, 0), MinWidth = 0 };
                var box = _renameBox;
                void DoRename()
                {
                    string before = item.Path;
                    string err = _index.Rename(item, box.Text);
                    if (err == null && item.Path != before) EditorWindow.FileMoved(before, item.Path);
                    renameError.Text = err ?? "";
                    renameError.Visibility = err == null ? Visibility.Collapsed : Visibility.Visible;
                    if (err == null) { RefreshNow(); _work.Text = "Renamed to " + item.Name; }
                }
                renameButton.Click += (s, e) => DoRename();
                box.KeyDown += (s, e) =>
                {
                    if (e.Key == Key.Enter) { DoRename(); e.Handled = true; }
                    else if (e.Key == Key.Escape) { box.Text = Path.GetFileNameWithoutExtension(item.Name); FocusGrid(); e.Handled = true; }
                };
                var renameRow = new DockPanel();
                DockPanel.SetDock(renameButton, Dock.Right);
                renameRow.Children.Add(renameButton);
                renameRow.Children.Add(box);
                _details.Children.Add(Small("Name"));
                _details.Children.Add(renameRow);
                _details.Children.Add(renameError);
            }

            // facts
            var facts = new Grid { Margin = new Thickness(0, 12, 0, 0) };
            facts.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(92) });
            facts.ColumnDefinitions.Add(new ColumnDefinition());
            void Fact(string label, string value)
            {
                if (string.IsNullOrWhiteSpace(value)) return;
                int row = facts.RowDefinitions.Count;
                facts.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var l = new TextBlock { Text = label, Margin = new Thickness(0, 2, 8, 2), FontSize = 12 };
                l.SetResourceReference(TextBlock.ForegroundProperty, "Nc.TextMuted");
                var v = new TextBox { Text = value, IsReadOnly = true, BorderThickness = new Thickness(0), Background = Brushes.Transparent, Padding = new Thickness(0), Margin = new Thickness(0, 2, 0, 2), TextWrapping = TextWrapping.Wrap, FontSize = 12, MinHeight = 0 };
                v.SetResourceReference(Control.ForegroundProperty, "Nc.Text");
                AutomationProperties.SetName(v, label);
                Grid.SetRow(l, row); Grid.SetRow(v, row); Grid.SetColumn(v, 1);
                facts.Children.Add(l); facts.Children.Add(v);
            }
            Fact("Type", LibraryItem.KindLabel(item.Kind) + " (" + item.Extension.TrimStart('.').ToUpperInvariant() + ")");
            Fact("Size", (item.Width > 0 ? item.Width + " × " + item.Height + " px, " : "") + FormatBytes(item.Size));
            Fact(item.CapturedUtcTicks > 0 ? "Captured" : "Modified", item.Time.ToString("f"));
            Fact("App", item.App);
            Fact("Window", item.WindowTitle);
            Fact("Remote computer", item.Host);
            Fact("Web page", item.Url);
            Fact("Folder", Path.GetDirectoryName(item.Path));
            _details.Children.Add(facts);

            // favourite
            bool fav = items.All(i => i.Favourite);
            var favButton = new ToggleButton { Style = (Style)Application.Current.Resources["Nc.Tool"], IsChecked = fav, Margin = new Thickness(0, 12, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
            favButton.Content = new TextBlock { Text = (fav ? "★ Favourite" : "☆ Add to favourites") };
            AutomationProperties.SetName(favButton, "Favourite");
            favButton.Click += (s, e) => SetFavourite(items, favButton.IsChecked == true);
            _details.Children.Add(favButton);

            // tags
            _details.Children.Add(Small("Tags", 14));
            var chips = new WrapPanel();
            var shared = items.Count == 1 ? item.TagList.ToList()
                : items.SelectMany(i => i.TagList).Distinct(StringComparer.OrdinalIgnoreCase).Where(t => items.All(i => i.TagList.Contains(t, StringComparer.OrdinalIgnoreCase))).ToList();
            foreach (var tag in shared) chips.Children.Add(TagChip(tag, items));
            _details.Children.Add(chips);
            var tagBox = new TextBox { Margin = new Thickness(0, 4, 0, 0), ToolTip = "Type a tag and press Enter. Commas add several." };
            AutomationProperties.SetName(tagBox, "Add a tag");
            var tagHint = new TextBlock { Text = "Add a tag, then press Enter", IsHitTestVisible = false, Margin = new Thickness(10, 4, 0, 0), VerticalAlignment = VerticalAlignment.Center, FontSize = 12 };
            tagHint.SetResourceReference(TextBlock.ForegroundProperty, "Nc.TextMuted");
            tagBox.TextChanged += (s, e) => tagHint.Visibility = tagBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            tagBox.KeyDown += (s, e) =>
            {
                if (e.Key != Key.Enter) return;
                e.Handled = true;
                foreach (var t in tagBox.Text.Split(','))
                    foreach (var i in items) _index.AddTag(i, t);
                tagBox.Text = "";
                ShowDetails();
                Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => (_details.Children.OfType<Grid>().FirstOrDefault(g => g.Tag as string == "tagbox")?.Children[0] as TextBox)?.Focus()));
            };
            _details.Children.Add(new Grid { Tag = "tagbox", Children = { tagBox, tagHint } });

            // text in the capture
            if (TextRecognizer.IsAvailable && item.IsImage && items.Count == 1)
            {
                _details.Children.Add(Small("Text in this capture", 14));
                var text = new TextBox
                {
                    IsReadOnly = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 160, MinHeight = 40, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    FontSize = 12, Text = item.OcrDone ? (string.IsNullOrWhiteSpace(item.OcrText) ? "(no text found)" : item.OcrText) : "Not read yet.",
                };
                AutomationProperties.SetName(text, "Text in this capture");
                _details.Children.Add(text);
                var textButtons = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
                var read = new Button { Content = item.OcrDone ? "Read again" : "Read text now", Margin = new Thickness(0, 0, 6, 0) };
                read.Click += async (s, e) =>
                {
                    read.IsEnabled = false; read.Content = "Reading…";
                    await ReadTextAsync(item);
                    if (_open) { ShowDetails(); if (_search.Text.Trim().Length > 0) RefreshNow(); }
                };
                var copyText = new Button { Content = Icons.WithText(Icons.Copy, "Copy text"), IsEnabled = item.OcrDone && !string.IsNullOrWhiteSpace(item.OcrText) };
                copyText.Click += (s, e) => _work.Text = ClipboardHelper.TrySetText(item.OcrText) ? "Copied the text" : "The clipboard is busy. Try again in a moment.";
                textButtons.Children.Add(read);
                textButtons.Children.Add(copyText);
                _details.Children.Add(textButtons);
            }

            // actions
            var actions = new WrapPanel { Margin = new Thickness(0, 18, 0, 0) };
            var open = new Button { Content = item.Kind == LibraryKind.Image ? "Open in editor" : "Open", Style = (Style)Application.Current.Resources["Nc.Primary"], Margin = new Thickness(0, 0, 6, 6), ToolTip = "Enter" };
            open.Click += (s, e) => OpenSelected();
            var folder = new Button { Content = Icons.WithText(Icons.Folder, "Show in folder"), Margin = new Thickness(0, 0, 6, 6) };
            folder.Click += (s, e) => ShowInFolder();
            var copy = new Button { Content = Icons.WithText(Icons.Copy, "Copy"), Margin = new Thickness(0, 0, 6, 6), ToolTip = "Copy the file to paste into Explorer, chats or email (Ctrl+C)" };
            copy.Click += (s, e) => CopySelected();
            var delete = new Button { Content = "Delete", Style = (Style)Application.Current.Resources["Nc.DangerButton"], Margin = new Thickness(0, 0, 6, 6), ToolTip = "Move to the Recycle Bin (Delete)" };
            delete.Click += (s, e) => DeleteSelected();
            actions.Children.Add(open);
            actions.Children.Add(folder);
            actions.Children.Add(copy);
            actions.Children.Add(delete);
            _details.Children.Add(actions);
        }

        private FrameworkElement TagChip(string tag, List<LibraryItem> items)
        {
            var label = new TextBlock { Text = tag, VerticalAlignment = VerticalAlignment.Center, FontSize = 12 };
            label.SetResourceReference(TextBlock.ForegroundProperty, "Nc.Text");
            var remove = new Button { Content = "×", Style = (Style)Application.Current.Resources["Nc.Link"], MinHeight = 0, MinWidth = 0, Padding = new Thickness(6, 0, 2, 0), ToolTip = "Remove the tag \"" + tag + "\"" };
            AutomationProperties.SetName(remove, "Remove tag " + tag);
            remove.Click += (s, e) => { foreach (var i in items) _index.RemoveTag(i, tag); ShowDetails(); };
            var chip = new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(9, 2, 4, 2), Margin = new Thickness(0, 0, 6, 6), BorderThickness = new Thickness(1), Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { label, remove } } };
            chip.SetResourceReference(Border.BackgroundProperty, "Nc.AccentSoft");
            chip.SetResourceReference(Border.BorderBrushProperty, "Nc.Line");
            return chip;
        }

        private static TextBlock Small(string text, double top = 0)
        {
            var t = new TextBlock { Text = text, FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, top, 0, 4) };
            t.SetResourceReference(TextBlock.ForegroundProperty, "Nc.TextMuted");
            return t;
        }

        internal static string FormatBytes(long bytes)
        {
            if (bytes < 1024) return bytes + " bytes";
            if (bytes < 1024 * 1024) return (bytes / 1024.0).ToString("0.#") + " KB";
            if (bytes < 1024L * 1024 * 1024) return (bytes / (1024.0 * 1024)).ToString("0.#") + " MB";
            return (bytes / (1024.0 * 1024 * 1024)).ToString("0.##") + " GB";
        }
    }
}
