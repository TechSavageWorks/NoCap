using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NoCap.Themes;
using NoCap.Ui;
using NoCap.Updates;
using WinForms = System.Windows.Forms;

namespace NoCap
{
    /// <summary>Settings: General, Capture, Hotkeys, App updates and About. Side navigation that moves to the top on narrow windows.</summary>
    internal sealed partial class SettingsWindow : Window
    {
        public const string RepoUrl = "https://github.com/TechSavage1989/NoCap";
        private const double NarrowWidth = 720;

        private readonly NoCapApp _app;
        private AppSettings S => _app.Settings;
        private readonly Grid _root = new Grid();
        private readonly WrapPanel _navItems = new WrapPanel();
        private readonly DockPanel _nav = new DockPanel();
        /// <summary>
        /// The wheel over a single-line text box (hotkey boxes, folder paths, numbers) scrolls the page: the box's
        /// own scroll viewer took the wheel and the page didn't move (also what stopped scrolling capture on the
        /// Hotkeys page, which has a box on every row). 48 px a notch, WPF's own three lines.
        /// </summary>
        private void OnPageWheel(object sender, MouseWheelEventArgs e)
        {
            for (var d = e.OriginalSource as DependencyObject; d != null && d != _scroller; d = d is Visual || d is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            {
                if (d is TextBox tb)
                {
                    if (tb.AcceptsReturn) return;
                    _scroller.ScrollToVerticalOffset(_scroller.VerticalOffset - e.Delta * 48.0 / 120);
                    e.Handled = true;
                    return;
                }
            }
        }

        // Wheel input should also reach the page when the pointer is in the empty space beside or between its controls.
        private readonly ScrollViewer _scroller = new ScrollViewer
        {
            Background = Brushes.Transparent,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Focusable = false,
        };
        private readonly Dictionary<string, ToggleButton> _navButtons = new Dictionary<string, ToggleButton>();
        private readonly Dictionary<string, Func<FrameworkElement>> _pages = new Dictionary<string, Func<FrameworkElement>>();
        private string _page = "general";
        private ToggleButton _themeToggle;
        private ToggleButton _editorButton;
        private ToggleButton _libraryButton;
        private StackPanel _bottomRow; // Open Library, then the theme switch (icon only) beside it
        private UpdateCardView _updateCard;
        private TextBlock _updateInfo;
        private readonly Dictionary<CaptureAction, TextBlock> _hotkeyStatus = new Dictionary<CaptureAction, TextBlock>();
        private readonly Dictionary<CaptureAction, TextBox> _hotkeyBoxes = new Dictionary<CaptureAction, TextBox>();
        private Border _snippingWarning;
        private bool _recording;

        public SettingsWindow(NoCapApp app)
        {
            _app = app;
            Title = "NoCap settings";
            Style = (Style)Application.Current.Resources["NcWindow"];
            Icon = AppIcons.WindowIcon;
            Width = 900; Height = 640; MinWidth = 460; MinHeight = 420;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            if (!WindowPlacementHelper.Restore(this, S, "Settings")) WindowStartupLocation = WindowStartupLocation.CenterScreen;

            _pages["general"] = BuildGeneral;
            _pages["capture"] = BuildCapture;
            _pages["pickerlook"] = BuildPickerLook;   // capture selector look (Capture/SettingsWindow.PickerLook.cs)
            _pages["output"] = BuildOutputs; // Output area: SettingsWindow.Outputs.cs
            _pages["hotkeys"] = BuildHotkeys;
            _pages["presets"] = BuildPresets;   // capture modes area (Capture/SettingsWindow.CaptureModes.cs)
            _pages["updates"] = BuildUpdates;
            _pages["about"] = BuildAbout;
            _pages["editor"] = () => NoCap.Editor.EditorSettingsPage.Build(S, _app.SaveSettingsSoon); // editor area
            _pages["library"] = BuildLibrary; // library area (SettingsWindow.Library.cs)
            _pages["recording"] = BuildRecording; // feat/recording: page in Recording/SettingsWindow.Recording.cs

            BuildShell();
            Content = _root;
            Navigate("general");

            SizeChanged += (s, e) => ApplyLayout();
            Loaded += (s, e) => { ApplyLayout(); Topmost = true; Topmost = false; Activate(); };
            Closing += (s, e) =>
            {
                WindowPlacementHelper.Save(this, S, "Settings");
                _app.SaveSettingsSoon();
                if (_recording) _app.RegisterHotkeys(showProblems: false);
            };
            ThemeManager.Changed += OnThemeChanged;
            Closed += (s, e) => ThemeManager.Changed -= OnThemeChanged;
            SourceInitialized += (s, e) => ThemeManager.ApplyTitleBar(this);
        }

        // ---------------- shell ----------------

        private void BuildShell()
        {
            _root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _root.ColumnDefinitions.Add(new ColumnDefinition());
            _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            _root.RowDefinitions.Add(new RowDefinition());

            var brand = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(6, 2, 0, 14) };
            var brandIcon = new Image { Source = LoadPng(), Width = 28, Height = 28, Margin = new Thickness(0, 0, 10, 0) };
            brand.Children.Add(brandIcon);
            Action iconChanged = () => brandIcon.Source = LoadPng();
            AppIcons.Changed += iconChanged;
            Closed += (s, e) => AppIcons.Changed -= iconChanged;
            brand.Children.Add(new TextBlock { Text = "NoCap", FontSize = 18, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            DockPanel.SetDock(brand, Dock.Top);
            brand.Tag = "brand";

            _themeToggle = new ToggleButton { Style = (Style)Application.Current.Resources["Nc.Tool"], MinWidth = 34, MinHeight = 34, Margin = new Thickness(6, 0, 0, 0) };
            _themeToggle.Click += (s, e) => ToggleTheme();

            // the NoCap Editor, with its own icon, just above the theme switch
            var editorContent = new StackPanel { Orientation = Orientation.Horizontal };
            editorContent.Children.Add(new Image { Source = AppIcons.EditorIcon, Width = 16, Height = 16, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center });
            editorContent.Children.Add(new TextBlock { Text = "Open NoCap Editor", VerticalAlignment = VerticalAlignment.Center });
            _editorButton = new ToggleButton
            {
                Style = (Style)Application.Current.Resources["Nc.Tool"], Content = editorContent, HorizontalAlignment = HorizontalAlignment.Left,
                HorizontalContentAlignment = HorizontalAlignment.Left, MinHeight = 34, Margin = new Thickness(0, 8, 0, 0),
                ToolTip = "Open the NoCap Editor to edit any picture, paste one or start a new capture",
            };
            _editorButton.Click += (s, e) => { _editorButton.IsChecked = false; _app.OpenEditorWindow(); };
            AutomationProperties.SetName(_editorButton, "Open NoCap Editor");
            DockPanel.SetDock(_editorButton, Dock.Bottom);

            // the library, with its own icon, just under the editor
            var libraryContent = new StackPanel { Orientation = Orientation.Horizontal };
            libraryContent.Children.Add(new Image { Source = AppIcons.LibraryIcon, Width = 16, Height = 16, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center });
            libraryContent.Children.Add(new TextBlock { Text = "Open Library", VerticalAlignment = VerticalAlignment.Center });
            _libraryButton = new ToggleButton
            {
                Style = (Style)Application.Current.Resources["Nc.Tool"], Content = libraryContent, HorizontalAlignment = HorizontalAlignment.Left,
                HorizontalContentAlignment = HorizontalAlignment.Left, MinHeight = 34,
                ToolTip = "Open the Library: every capture, with search, tags and favourites",
            };
            _libraryButton.Click += (s, e) => { _libraryButton.IsChecked = false; Library.LibraryWindow.ShowFor(_app); };
            AutomationProperties.SetName(_libraryButton, "Open Library");
            // the library shares its row with the theme switch, so the sidebar is no taller than before and still fits
            // a 600 px window in one column
            _bottomRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 0) };
            _bottomRow.Children.Add(_libraryButton);
            _bottomRow.Children.Add(_themeToggle);
            DockPanel.SetDock(_bottomRow, Dock.Bottom);

            AddNav("general", Icons.Gear, "General");
            AddNav("capture", Icons.Camera, "Capture");
            AddNav("output", SendToGlyph, "Send to");
            AddNav("hotkeys", Icons.Text, "Hotkeys");
            AddNav("presets", PresetsIcon, "Presets");   // capture modes area
            AddNav("editor", Icons.Pixelate, "Editor"); // editor area
            AddNav("library", Icons.Folder, "Library and text"); // library area
            AddNav("recording", NoCap.Recording.RecIcons.Film, "Recording"); // feat/recording
            AddNav("updates", Icons.Refresh, "App updates");
            AddNav("about", Icons.Check, "About");

            _nav.Children.Add(brand);
            _nav.Children.Add(_bottomRow); // docked at the bottom: later children sit higher, so this row is under the editor
            _nav.Children.Add(_editorButton);
            _nav.Children.Add(_navItems);
            var navHost = new Border { Child = _nav, Padding = new Thickness(12, 16, 12, 12), BorderThickness = new Thickness(0, 0, 1, 0), Tag = "nav" };
            navHost.SetResourceReference(Border.BackgroundProperty, "Nc.Panel");
            navHost.SetResourceReference(Border.BorderBrushProperty, "Nc.Line");
            _root.Children.Add(navHost);
            _root.Children.Add(_scroller);
            _scroller.PreviewMouseWheel += OnPageWheel;
            UpdateThemeToggle();
        }

        /// <summary>The sidebar's Open NoCap Editor button (test hook).</summary>
        internal ButtonBase EditorButton => _editorButton;

        /// <summary>The sidebar's Open Library button, just under Open NoCap Editor (test hook).</summary>
        internal ButtonBase LibraryButton => _libraryButton;

        private void AddNav(string key, string glyph, string text)
        {
            var b = new ToggleButton
            {
                Style = (Style)Application.Current.Resources["Nc.Tool"],
                Content = Icons.WithText(glyph, text),
                HorizontalContentAlignment = HorizontalAlignment.Left,
                MinWidth = 170, MinHeight = 34, Margin = new Thickness(0, 0, 0, 4),
            };
            AutomationProperties.SetName(b, text);
            b.Click += (s, e) => Navigate(key);
            _navButtons[key] = b;
            _navItems.Children.Add(b);
        }

        private void ApplyLayout()
        {
            bool narrow = ActualWidth > 0 && ActualWidth < NarrowWidth;
            var navHost = (Border)_nav.Parent;
            var brand = _nav.Children.OfType<FrameworkElement>().First(c => (c.Tag as string) == "brand");
            if (narrow)
            {
                Grid.SetRow(navHost, 0); Grid.SetColumn(navHost, 0); Grid.SetColumnSpan(navHost, 2); Grid.SetRowSpan(navHost, 1);
                Grid.SetRow(_scroller, 1); Grid.SetColumn(_scroller, 0); Grid.SetColumnSpan(_scroller, 2); Grid.SetRowSpan(_scroller, 1);
                navHost.BorderThickness = new Thickness(0, 0, 0, 1);
                navHost.Padding = new Thickness(8, 8, 8, 6);
                _navItems.Orientation = Orientation.Horizontal;
                brand.Visibility = Visibility.Collapsed;
                DockPanel.SetDock(_bottomRow, Dock.Right);
                _bottomRow.Margin = new Thickness(6, 0, 0, 4);
                _bottomRow.VerticalAlignment = VerticalAlignment.Top;
                DockPanel.SetDock(_editorButton, Dock.Right);
                _editorButton.Margin = new Thickness(6, 0, 0, 4);
                _editorButton.VerticalAlignment = VerticalAlignment.Top;
                foreach (var b in _navButtons.Values) { b.MinWidth = 0; b.Margin = new Thickness(0, 0, 4, 4); }
            }
            else
            {
                Grid.SetRow(navHost, 0); Grid.SetColumn(navHost, 0); Grid.SetColumnSpan(navHost, 1); Grid.SetRowSpan(navHost, 2);
                Grid.SetRow(_scroller, 0); Grid.SetColumn(_scroller, 1); Grid.SetColumnSpan(_scroller, 1); Grid.SetRowSpan(_scroller, 2);
                navHost.BorderThickness = new Thickness(0, 0, 1, 0);
                navHost.Padding = new Thickness(12, 16, 12, 12);
                _navItems.Orientation = Orientation.Vertical;
                brand.Visibility = Visibility.Visible;
                DockPanel.SetDock(_bottomRow, Dock.Bottom);
                _bottomRow.Margin = new Thickness(0, 4, 0, 0);
                _bottomRow.VerticalAlignment = VerticalAlignment.Bottom;
                DockPanel.SetDock(_editorButton, Dock.Bottom);
                _editorButton.Margin = new Thickness(0, 8, 0, 0);
                _editorButton.VerticalAlignment = VerticalAlignment.Bottom;
                foreach (var b in _navButtons.Values) { b.MinWidth = 170; b.Margin = new Thickness(0, 0, 0, 4); }
            }
        }

        public void Navigate(string page)
        {
            if (page == null || !_pages.ContainsKey(page)) page = "general";
            if (_recording) StopRecording(null);
            _page = page;
            string selectedNav = page == "pickerlook" ? "capture" : page;
            foreach (var kv in _navButtons) kv.Value.IsChecked = kv.Key == selectedNav;
            _updateCard = null; _updateInfo = null; _hotkeyStatus.Clear(); _hotkeyBoxes.Clear();
            var content = _pages[page]();
            _scroller.Content = new Border { Padding = new Thickness(28, 22, 28, 28), Child = new StackPanel { Children = { content }, MaxWidth = 760, HorizontalAlignment = HorizontalAlignment.Left } };
            _scroller.ScrollToTop();
        }

        public void RefreshUpdates()
        {
            _updateCard?.Refresh();
            if (_updateInfo != null) _updateInfo.Text = UpdateInfoText();
        }

        // ---------------- theme ----------------

        private void ToggleTheme()
        {
            S.Theme = ThemeManager.IsDark ? ThemeManager.Light : ThemeManager.Dark;
            ThemeManager.Apply(S.Theme);
            _app.SaveSettingsSoon();
        }

        private void OnThemeChanged()
        {
            UpdateThemeToggle();
            if (_page == "general") Navigate("general"); // radio buttons follow
            else RefreshUpdates();
        }

        private void UpdateThemeToggle()
        {
            bool dark = ThemeManager.IsDark;
            _themeToggle.Content = Icons.Make(dark ? Icons.Sun : Icons.Moon); // icon only: it shares the Open Library row
            _themeToggle.ToolTip = dark ? "Switch to the light theme" : "Switch to the dark theme";
            AutomationProperties.SetName(_themeToggle, (string)_themeToggle.ToolTip);
        }

        // ---------------- building blocks ----------------

        private static TextBlock PageTitle(string text, string sub)
        {
            var t = new TextBlock { Text = text, FontSize = 22, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, sub == null ? 16 : 2) };
            t.SetResourceReference(TextBlock.ForegroundProperty, "Nc.Text");
            return t;
        }

        private static TextBlock PageSub(string text)
        {
            var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 16) };
            t.SetResourceReference(TextBlock.ForegroundProperty, "Nc.TextMuted");
            return t;
        }

        private static StackPanel Page(string title, string sub, params UIElement[] parts)
        {
            var p = new StackPanel();
            p.Children.Add(PageTitle(title, sub));
            if (sub != null) p.Children.Add(PageSub(sub));
            foreach (var part in parts) if (part != null) p.Children.Add(part);
            return p;
        }

        private static Border Card(string heading, params UIElement[] rows)
        {
            var sp = new StackPanel();
            if (heading != null)
            {
                var h = new TextBlock { Text = heading, FontWeight = FontWeights.SemiBold, FontSize = 14, Margin = new Thickness(0, 0, 0, 8) };
                h.SetResourceReference(TextBlock.ForegroundProperty, "Nc.Text");
                sp.Children.Add(h);
            }
            foreach (var r in rows) if (r != null) sp.Children.Add(r);
            return new Border { Style = (Style)Application.Current.Resources["Nc.Card"], Child = sp, Margin = new Thickness(0, 0, 0, 14) };
        }

        private static FrameworkElement Row(string label, string help, FrameworkElement control)
        {
            var grid = new Grid { Margin = new Thickness(0, 6, 0, 6) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 160 });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
            var l = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap };
            l.SetResourceReference(TextBlock.ForegroundProperty, "Nc.Text");
            text.Children.Add(l);
            if (help != null)
            {
                var h = new TextBlock { Text = help, TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 2, 0, 0) };
                h.SetResourceReference(TextBlock.ForegroundProperty, "Nc.TextMuted");
                text.Children.Add(h);
            }
            grid.Children.Add(text);
            if (control != null) { Grid.SetColumn(control, 1); control.VerticalAlignment = VerticalAlignment.Center; grid.Children.Add(control); }
            return grid;
        }

        private CheckBox Check(string text, string help, bool value, Action<bool> set)
        {
            var c = new CheckBox { IsChecked = value, Margin = new Thickness(0, 6, 0, 6), VerticalContentAlignment = VerticalAlignment.Top };
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap });
            if (help != null)
            {
                var h = new TextBlock { Text = help, TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 2, 0, 0) };
                h.SetResourceReference(TextBlock.ForegroundProperty, "Nc.TextMuted");
                sp.Children.Add(h);
            }
            c.Content = sp;
            AutomationProperties.SetName(c, text);
            c.Checked += (s, e) => { set(true); _app.SaveSettingsSoon(); };
            c.Unchecked += (s, e) => { set(false); _app.SaveSettingsSoon(); };
            return c;
        }

        private RadioButton Radio(string group, string text, bool value, Action set)
        {
            var r = new RadioButton { GroupName = group + GetHashCode(), Content = text, IsChecked = value, Margin = new Thickness(0, 4, 18, 4) };
            r.Checked += (s, e) => { set(); _app.SaveSettingsSoon(); };
            return r;
        }

        /// <summary>A value that copies itself when clicked, with its own "Copied" indicator.</summary>
        private static FrameworkElement CopyValue(string label, Func<string> value)
        {
            var grid = new Grid { Margin = new Thickness(0, 4, 0, 4) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            var l = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
            l.SetResourceReference(TextBlock.ForegroundProperty, "Nc.TextMuted");
            grid.Children.Add(l);
            var text = new TextBlock { Text = value(), TextTrimming = TextTrimming.CharacterEllipsis, FontFamily = (FontFamily)Application.Current.Resources["CodeFont"], FontSize = 12 };
            var copied = new TextBlock { Text = "", Margin = new Thickness(8, 0, 0, 0), FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
            copied.SetResourceReference(TextBlock.ForegroundProperty, "Nc.Success");
            var inner = new DockPanel();
            DockPanel.SetDock(copied, Dock.Right);
            inner.Children.Add(copied);
            inner.Children.Add(text);
            var b = new Button { Content = inner, Style = (Style)Application.Current.Resources["Nc.Link"], HorizontalContentAlignment = HorizontalAlignment.Left, HorizontalAlignment = HorizontalAlignment.Stretch, ToolTip = "Click to copy" };
            b.Click += (s, e) =>
            {
                string v = value();
                copied.Text = ClipboardHelper.TrySetText(v) ? "Copied" : "Clipboard busy, try again";
                text.Text = v;
            };
            AutomationProperties.SetName(b, "Copy " + label);
            Grid.SetColumn(b, 1);
            grid.Children.Add(b);
            return grid;
        }

        private static ImageSource LoadPng() => AppIcons.Picture(AppIcons.Style);

        private static void OpenUrl(string url)
        {
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
            catch (Exception ex) { Log.Warn("Couldn't open " + url + ": " + ex.Message); }
        }

        // ---------------- General ----------------

        private FrameworkElement BuildGeneral()
        {
            var theme = new WrapPanel();
            string t = ThemeManager.Requested;
            theme.Children.Add(Radio("theme", "Match Windows", t == ThemeManager.System, () => SetTheme(ThemeManager.System)));
            theme.Children.Add(Radio("theme", "Light", t == ThemeManager.Light, () => SetTheme(ThemeManager.Light)));
            theme.Children.Add(Radio("theme", "Dark", t == ThemeManager.Dark, () => SetTheme(ThemeManager.Dark)));

            var icons = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
            foreach (var (style, name) in new[] { ("A", "Viewfinder"), ("B", "Blue tile"), ("C", "Window") })
            {
                var content = new StackPanel { Orientation = Orientation.Horizontal };
                content.Children.Add(new Image { Source = AppIcons.Picture(style), Width = 32, Height = 32, Margin = new Thickness(0, 0, 8, 0) });
                content.Children.Add(new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center });
                var r = new RadioButton { GroupName = "appicon" + GetHashCode(), Content = content, IsChecked = AppIcons.Normalize(S.AppIcon) == style, Margin = new Thickness(0, 4, 22, 4), VerticalContentAlignment = VerticalAlignment.Center };
                AutomationProperties.SetName(r, "App icon: " + name);
                r.Checked += (s, e) => { bool switched = AppIcons.Normalize(S.AppIcon) != AppIcons.Normalize(style); S.AppIcon = style; AppIcons.SetStyle(style); _app.SaveSettingsSoon(); if (switched) ShortcutIcons.UpdateSoon(style, onlyIfNew: false); };
                icons.Children.Add(r);
            }

            return Page("General", "How NoCap looks, starts and what it does after each capture.",
                Card("Appearance", Row("Theme", "The sun and moon button switches between light and dark at any time.", null), theme,
                    Row("App icon", "Shown in the notification area, on the taskbar and on NoCap's windows. The program file and shortcuts keep the viewfinder.", null), icons),
                Card("Startup",
                    Check("Start NoCap when I sign in to Windows", "NoCap waits quietly in the notification area until you press a hotkey.", S.StartWithWindows,
                        v => { S.StartWithWindows = v; StartupRegistration.Sync(v); })),
                Card("After each capture",
                    Check("Save it automatically", "Saved to your captures folder, one folder per month.", S.AutoSave, v => S.AutoSave = v),
                    Check("Copy it to the clipboard", "Paste it straight into a chat, email or document.", S.CopyToClipboard, v => S.CopyToClipboard = v),
                    Check("Open it in the editor", "Add arrows, boxes, text, numbered steps or blur, then save or copy.", S.OpenEditor, v => S.OpenEditor = v),
                    Check("Play a sound", null, S.PlayCaptureSound, v => S.PlayCaptureSound = v)));
        }

        private void SetTheme(string theme)
        {
            if (S.Theme == theme && ThemeManager.Requested == theme) return;
            S.Theme = theme;
            Dispatcher.BeginInvoke(new Action(() => ThemeManager.Apply(theme)));
        }

        // ---------------- Capture ----------------

        private FrameworkElement BuildCapture()
        {
            var folderText = new TextBox { Text = S.EffectiveCaptureFolder, IsReadOnly = true, MinWidth = 200 };
            AutomationProperties.SetName(folderText, "Captures folder");
            var browse = new Button { Content = Icons.WithText(Icons.Folder, "Change..."), Margin = new Thickness(8, 0, 0, 0) };
            var open = new Button { Content = "Open", Margin = new Thickness(8, 0, 0, 0) };
            var reset = new Button { Content = "Use default", Margin = new Thickness(8, 0, 0, 0), Style = (Style)Application.Current.Resources["Nc.Link"], Visibility = string.IsNullOrWhiteSpace(S.CaptureFolder) ? Visibility.Collapsed : Visibility.Visible };
            browse.Click += (s, e) =>
            {
                using (var dlg = new WinForms.FolderBrowserDialog { Description = "Choose where NoCap saves captures", SelectedPath = S.EffectiveCaptureFolder, ShowNewFolderButton = true })
                {
                    if (dlg.ShowDialog() == WinForms.DialogResult.OK && !string.IsNullOrWhiteSpace(dlg.SelectedPath))
                    {
                        S.CaptureFolder = dlg.SelectedPath;
                        folderText.Text = S.EffectiveCaptureFolder;
                        reset.Visibility = Visibility.Visible;
                        _app.SaveSettingsSoon();
                    }
                }
            };
            open.Click += (s, e) => _app.OpenCaptureFolder();
            reset.Click += (s, e) => { S.CaptureFolder = null; folderText.Text = S.EffectiveCaptureFolder; reset.Visibility = Visibility.Collapsed; _app.SaveSettingsSoon(); };
            var folderRow = new DockPanel { Margin = new Thickness(0, 4, 0, 6) };
            var folderButtons = new StackPanel { Orientation = Orientation.Horizontal };
            folderButtons.Children.Add(browse); folderButtons.Children.Add(open); folderButtons.Children.Add(reset);
            DockPanel.SetDock(folderButtons, Dock.Right);
            folderRow.Children.Add(folderButtons);
            folderRow.Children.Add(folderText);

            var format = new ComboBox { MinWidth = 140 };
            foreach (var f in Output.ImageFormats.All) // png, jpg, bmp, tif, gif, webp, pdf
                format.Items.Add(new ComboBoxItem { Content = f.Label, Tag = f.Key });
            format.SelectedItem = format.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == S.ImageFormat) ?? format.Items[0];
            AutomationProperties.SetName(format, "Image format");

            var quality = new Slider { Minimum = 50, Maximum = 100, Value = S.JpegQuality, Width = 180, IsSnapToTickEnabled = true, TickFrequency = 5, SmallChange = 5, LargeChange = 10 };
            AutomationProperties.SetName(quality, "JPEG quality");
            var qualityText = new TextBlock { Text = S.JpegQuality + "%", Width = 40, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            var qualityPanel = new StackPanel { Orientation = Orientation.Horizontal, Children = { quality, qualityText } };
            var qualityRow = Row("JPEG quality", "Higher keeps more detail and makes larger files.", qualityPanel);
            qualityRow.Visibility = S.ImageFormat == "jpg" ? Visibility.Visible : Visibility.Collapsed;
            quality.ValueChanged += (s, e) => { S.JpegQuality = (int)quality.Value; qualityText.Text = S.JpegQuality + "%"; _app.SaveSettingsSoon(); };
            format.SelectionChanged += (s, e) =>
            {
                S.ImageFormat = (string)((ComboBoxItem)format.SelectedItem).Tag;
                qualityRow.Visibility = S.ImageFormat == "jpg" ? Visibility.Visible : Visibility.Collapsed;
                _app.SaveSettingsSoon();
            };

            var nameBox = new TextBox { Text = string.IsNullOrWhiteSpace(S.FileNamePattern) ? ImageFiles.DefaultNamePattern : S.FileNamePattern, MinWidth = 240 };
            AutomationProperties.SetName(nameBox, "File name pattern");
            var sample = new NoCap.Capture.CaptureInfo { AppName = "ScreenConnect", Host = "OFFICE-DC1", WindowTitle = "OFFICE-DC1 - ScreenConnect", Mode = "Region" };
            var nameExample = new TextBlock { Opacity = 0.75, Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap };
            void ShowExample() => nameExample.Text = "Example: " + ImageFiles.NameFromPattern(nameBox.Text, sample, DateTime.Now) + "." + S.ImageFormat;
            ShowExample();
            nameBox.TextChanged += (s, e) => ShowExample();
            nameBox.LostFocus += (s, e) =>
            {
                S.FileNamePattern = string.IsNullOrWhiteSpace(nameBox.Text) ? ImageFiles.DefaultNamePattern : nameBox.Text.Trim();
                _app.SaveSettingsSoon();
            };
            var nameReset = new Button { Content = "Use the default", Style = (Style)Application.Current.Resources["Nc.Link"], HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(-6, 2, 0, 0) };
            nameReset.Click += (s, e) => { nameBox.Text = ImageFiles.DefaultNamePattern; S.FileNamePattern = ImageFiles.DefaultNamePattern; _app.SaveSettingsSoon(); };
            var nameRow = Row("File names",
                "{source} is the remote computer (like OFFICE-DC1) or else the app. Also {host}, {app}, {title}, {mode}, {date}, {time}.",
                new StackPanel { Children = { nameBox, nameExample, nameReset } });

            var scope = new WrapPanel();
            scope.Children.Add(Radio("scope", "The screen under the mouse", S.FullScreenScope != "AllMonitors", () => S.FullScreenScope = "CurrentMonitor"));
            scope.Children.Add(Radio("scope", "All screens together", S.FullScreenScope == "AllMonitors", () => S.FullScreenScope = "AllMonitors"));

            return Page("Capture", "Where captures go and how they're taken.",
                Card("Captures folder", folderRow,
                    Check("Make a folder for each month", "For example " + Path.Combine("NoCap", DateTime.Now.ToString("yyyy-MM")) + ".", S.MonthlySubfolders, v => S.MonthlySubfolders = v)),
                Card("File type", Row("Save as", null, format), qualityRow, PdfPageRow(), nameRow),
                Card("Taking captures",
                    Check("Show the magnifier while picking a region", "A zoomed view with the exact pixel position and size.", S.ShowMagnifier, v => S.ShowMagnifier = v),
                    PickerLookLink(),
                    Check("Include the mouse pointer", null, S.IncludeCursor, v => S.IncludeCursor = v),
                    Check("Highlight the smallest part under the pointer", "Off: the title bar takes the whole window and a click inside takes the window's content. On: a click takes the button, panel or control under the pointer. Either way the mouse wheel steps between them.", S.PickSmallestPart, v => S.PickSmallestPart = v),
                    Row("Full screen captures", null, null), scope),
                CaptureModesCard(),   // capture modes area
                CaptureBarCard());    // capture bar (Capture/SettingsWindow.CaptureBar.cs)
        }

        // ---------------- Hotkeys ----------------

        private FrameworkElement BuildHotkeys()
        {
            _snippingWarning = BuildSnippingWarning();
            var rows = new List<UIElement>();
            foreach (CaptureAction a in Enum.GetValues(typeof(CaptureAction)))
                if (HotkeyManager.Describe(a) != a.ToString()) rows.Add(HotkeyRow(a)); // actions without a description aren't built yet
            var reg = _app.TryRegisterHotkeys();
            ShowHotkeyProblems(reg);
            var card = Card(null, rows.ToArray());
            var tip = PageSub("Click a shortcut, then press the keys you want. Backspace clears it, Esc keeps the old one.");
            tip.Margin = new Thickness(0, 4, 0, 0);
            var resetAll = new Button { Content = "Reset all to defaults", Style = (Style)Application.Current.Resources["Nc.Link"], HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(-6, 0, 0, 0) };
            resetAll.Click += (s, e) =>
            {
                foreach (var kv in AppSettings.DefaultHotkeys) S.SetHotkey(kv.Key, kv.Value);
                _app.SaveSettingsSoon();
                Navigate("hotkeys");
            };
            return Page("Hotkeys", "Keyboard shortcuts work anywhere in Windows while NoCap is running.", _snippingWarning, card, tip, resetAll, BuildHoldCard(), BuildRemoteCard());
        }

        /// <summary>Tap the region shortcut for a region; hold it for another capture (scrolling by default).</summary>
        private FrameworkElement BuildHoldCard()
        {
            HotkeyGesture.TryParse(S.GetHotkey(CaptureAction.Region), out var region);
            string keys = region.IsEmpty ? "the region shortcut" : region.DisplayText;
            var action = new ComboBox { Width = 250 };
            AutomationProperties.SetName(action, "What holding the shortcut does");
            foreach (var a in AppSettings.HoldChoices)
                if (HotkeyManager.Describe(a) != a.ToString()) action.Items.Add(new ComboBoxItem { Content = HotkeyManager.Describe(a), Tag = a });
            action.SelectedItem = action.Items.Cast<ComboBoxItem>().FirstOrDefault(i => i.Tag.ToString() == S.HoldAction) ?? action.Items[0];
            var time = new ComboBox { Width = 250 };
            AutomationProperties.SetName(time, "How long to hold");
            foreach (var (ms, text) in new[] { (300, "Short (0.3 seconds)"), (450, "Normal (0.45 seconds)"), (600, "Long (0.6 seconds)"), (800, "Longer (0.8 seconds)"), (1000, "1 second") })
                time.Items.Add(new ComboBoxItem { Content = text, Tag = ms });
            time.SelectedItem = time.Items.Cast<ComboBoxItem>().OrderBy(i => Math.Abs((int)i.Tag - S.HoldMs)).First();
            var actionRow = Row("Holding it does", "Tap " + keys + " for a region as usual.", action);
            var timeRow = Row("Hold for", "How long the keys stay down before it counts as a hold.", time);
            void Sync() { actionRow.IsEnabled = timeRow.IsEnabled = S.HoldEnabled; }
            var on = Check("Hold " + keys + " for another capture", "On by default: hold it for a scrolling capture of the window under the pointer. Some laptop keyboards only send PrtScn when it's let go, so holding can't work there: use the scrolling capture shortcut instead.", S.HoldEnabled, v => { S.HoldEnabled = v; _app.SaveSettingsSoon(); Sync(); });
            action.SelectionChanged += (s, e) => { if (action.SelectedItem is ComboBoxItem i) { S.HoldAction = i.Tag.ToString(); _app.SaveSettingsSoon(); } };
            time.SelectionChanged += (s, e) => { if (time.SelectedItem is ComboBoxItem i) { S.HoldMs = (int)i.Tag; _app.SaveSettingsSoon(); } };
            Sync();
            return Card("Hold to capture", on, actionRow, timeRow);
        }

        /// <summary>Shortcuts inside Remote Desktop, ScreenConnect and other remote-access apps.</summary>
        private FrameworkElement BuildRemoteCard()
        {
            var list = new TextBox
            {
                Text = string.Join(Environment.NewLine, S.RemoteApps ?? new List<string>()), AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap,
                Height = 120, Width = 250, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontFamily = (FontFamily)Application.Current.Resources["CodeFont"],
            };
            AutomationProperties.SetName(list, "Remote-access apps, one program name per line");
            list.LostKeyboardFocus += (s, e) =>
            {
                S.RemoteApps = list.Text.Split(new[] { '\r', '\n', ',' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(x => x.Trim()).Select(x => x.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? x.Substring(0, x.Length - 4) : x)
                    .Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                _app.SaveSettingsSoon();
                _app.RemoteKeys?.Refresh();
            };
            var reset = new Button { Content = "Restore the list", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0) };
            reset.Click += (s, e) =>
            {
                S.RemoteApps = new List<string>(NoCap.Capture.RemoteKeyHook.DefaultApps);
                list.Text = string.Join(Environment.NewLine, S.RemoteApps);
                _app.SaveSettingsSoon();
                _app.RemoteKeys?.Refresh();
            };
            var listRow = Row("Remote-access apps", "Program names, one per line (mstsc is Remote Desktop, ScreenConnect.WindowsClient is ScreenConnect).", new StackPanel { Children = { list, reset } });
            var on = Check("NoCap's shortcuts come first, in every app", "On by default: NoCap takes its own shortcuts before Remote Desktop, ScreenConnect, other remote sessions, apps that catch PrtScn and Windows' Snipping Tool. Other keys still go through.",
                S.RemoteShortcutsFirst, v => { S.RemoteShortcutsFirst = v; _app.SaveSettingsSoon(); listRow.IsEnabled = v; _app.RemoteKeys?.Refresh(); });
            listRow.IsEnabled = S.RemoteShortcutsFirst;
            listRow.Visibility = Visibility.Collapsed; // every window counts now, so the list no longer decides anything
            var admin = Check("Also over programs that run as administrator", "Windows keeps shortcuts from working while such a program is in front. Turned on, a small NoCap helper runs as administrator, listens only for NoCap's shortcuts, and closes with NoCap. Windows may ask for permission once each time NoCap runs.",
                S.AdminShortcuts, v => { S.AdminShortcuts = v; _app.SaveSettingsSoon(); _app.AdminKeys?.SettingChanged(); });
            return Card("Shortcuts over other apps", on, admin, listRow);
        }

        private Border BuildSnippingWarning()
        {
            var text = new TextBlock { TextWrapping = TextWrapping.Wrap, Text = "Windows is set to open Snipping Tool when you press PrtScn, so NoCap may not see that key. Turn off \"Use the Print screen key to open screen capture\" in Windows keyboard settings, or pick different keys below." };
            text.SetResourceReference(TextBlock.ForegroundProperty, "Nc.Text");
            var open = new Button { Content = "Open keyboard settings", Margin = new Thickness(0, 10, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
            open.Click += (s, e) => OpenUrl("ms-settings:easeofaccess-keyboard");
            var sp = new StackPanel { Children = { text, open } };
            var b = new Border { Child = sp, CornerRadius = new CornerRadius(8), Padding = new Thickness(14), BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 0, 14) };
            b.SetResourceReference(Border.BackgroundProperty, "Nc.WarningSoft");
            b.SetResourceReference(Border.BorderBrushProperty, "Nc.Warning");
            UpdateSnippingWarning(b);
            return b;
        }

        private void UpdateSnippingWarning(Border b = null)
        {
            b = b ?? _snippingWarning;
            if (b == null) return;
            bool usesPrtScn = Enum.GetValues(typeof(CaptureAction)).Cast<CaptureAction>()
                .Any(a => HotkeyGesture.TryParse(S.GetHotkey(a), out var g) && g.Key == WinForms.Keys.PrintScreen);
            b.Visibility = usesPrtScn && HotkeyManager.SnippingToolOwnsPrintScreen() ? Visibility.Visible : Visibility.Collapsed;
        }

        private FrameworkElement HotkeyRow(CaptureAction action)
        {
            HotkeyGesture.TryParse(S.GetHotkey(action), out var current);
            var box = new TextBox
            {
                Text = current.DisplayText, IsReadOnly = true, Width = 200, Cursor = Cursors.Hand, IsReadOnlyCaretVisible = false,
                HorizontalContentAlignment = HorizontalAlignment.Center, FontWeight = FontWeights.SemiBold,
            };
            AutomationProperties.SetName(box, HotkeyManager.Describe(action) + " shortcut");
            box.GotKeyboardFocus += (s, e) => StartRecording(box);
            box.LostKeyboardFocus += (s, e) => StopRecording(box);
            box.PreviewKeyDown += (s, e) => { e.Handled = true; OnRecordKey(action, box, e, false); };
            box.PreviewKeyUp += (s, e) => { if ((e.Key == Key.Snapshot || e.SystemKey == Key.Snapshot)) { e.Handled = true; OnRecordKey(action, box, e, true); } };
            _hotkeyBoxes[action] = box;

            var reset = new Button { Content = "Reset", Style = (Style)Application.Current.Resources["Nc.Link"], ToolTip = "Back to " + DefaultDisplay(action) };
            reset.Click += (s, e) => ApplyHotkey(action, DefaultGesture(action));
            var clear = new Button { Content = "Clear", Style = (Style)Application.Current.Resources["Nc.Link"], ToolTip = "No shortcut for this" };
            clear.Click += (s, e) => ApplyHotkey(action, "");

            var controls = new StackPanel { Orientation = Orientation.Horizontal, Children = { box, reset, clear } };
            var status = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 0, 0, 4), Visibility = Visibility.Collapsed };
            AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
            _hotkeyStatus[action] = status;
            var sp = new StackPanel();
            sp.Children.Add(Row(HotkeyManager.Describe(action), "Default: " + DefaultDisplay(action), controls));
            sp.Children.Add(status);
            return sp;
        }

        private static string DefaultGesture(CaptureAction a) => AppSettings.DefaultHotkeys.TryGetValue(a, out var g) ? g ?? "" : "";

        private static string DefaultDisplay(CaptureAction a) => string.IsNullOrEmpty(DefaultGesture(a)) ? "none" :
            HotkeyGesture.TryParse(DefaultGesture(a), out var g) ? g.DisplayText : DefaultGesture(a);

        private void StartRecording(TextBox box)
        {
            if (!_recording) _app.SuspendHotkeys(); // so pressing the current keys doesn't take a capture
            _recording = true;
            _savedWhileRecording = false;
            box.Text = "Press keys...";
            box.SetResourceReference(Control.BorderBrushProperty, "Nc.AccentText");
        }

        private void StopRecording(TextBox box)
        {
            if (!_recording) return;
            _recording = false;
            _savedWhileRecording = false;
            // a "keys already used" note was about keys that were turned down; the box shows the shortcut that stands
            foreach (var t in _hotkeyStatus.Values) if (t.Text.Contains(" is already used for ") || t.Text.Contains(" is in use by another app")) t.Visibility = Visibility.Collapsed;
            var reg = _app.TryRegisterHotkeys();
            ShowHotkeyProblems(reg);
            foreach (var kv in _hotkeyBoxes)
            {
                HotkeyGesture.TryParse(S.GetHotkey(kv.Key), out var g);
                kv.Value.Text = g.DisplayText;
                kv.Value.ClearValue(Control.BorderBrushProperty);
            }
        }

        private void OnRecordKey(CaptureAction action, TextBox box, KeyEventArgs e, bool fromKeyUp)
        {
            Key key = e.Key == Key.System ? e.SystemKey : e.Key == Key.ImeProcessed ? e.ImeProcessedKey : e.Key;
            if (key == Key.Escape) { Keyboard.ClearFocus(); FocusManager.SetFocusedElement(this, _navButtons[_page]); _navButtons[_page].Focus(); return; }
            if (key == Key.Tab) { box.MoveFocus(new TraversalRequest(Keyboard.Modifiers == ModifierKeys.Shift ? FocusNavigationDirection.Previous : FocusNavigationDirection.Next)); return; }
            if ((key == Key.Back || key == Key.Delete) && Keyboard.Modifiers == ModifierKeys.None) { ApplyHotkey(action, ""); return; }
            if (key == Key.LeftCtrl || key == Key.RightCtrl || key == Key.LeftShift || key == Key.RightShift || key == Key.LeftAlt || key == Key.RightAlt || key == Key.LWin || key == Key.RWin)
            {
                box.Text = ModifierText() + "...";
                return;
            }
            if (fromKeyUp && key != Key.Snapshot) return;
            // a key that sends another key while held (a keyboard macro: hold PrtScn, get F13) lets go of PrtScn after the
            // shortcut was already set; that late PrtScn release isn't a new choice
            if (fromKeyUp && _savedWhileRecording) return;
            var vk = (WinForms.Keys)KeyInterop.VirtualKeyFromKey(key);
            bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0, shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0, alt = (Keyboard.Modifiers & ModifierKeys.Alt) != 0;
            bool win = Keyboard.IsKeyDown(Key.LWin) || Keyboard.IsKeyDown(Key.RWin);
            bool plainTypingKey = !ctrl && !alt && !win && ((key >= Key.A && key <= Key.Z) || (key >= Key.D0 && key <= Key.D9) || key == Key.Space || key == Key.Enter || (key >= Key.NumPad0 && key <= Key.NumPad9));
            if (plainTypingKey)
            {
                ShowStatus(action, "Add Ctrl, Alt or Win to that key, so typing it doesn't take a capture.", warning: true);
                return;
            }
            var g = new HotkeyGesture(vk, ctrl, shift, alt, win);
            ApplyHotkey(action, g.ToString());
        }

        private static string ModifierText()
        {
            var parts = new List<string>();
            if ((Keyboard.Modifiers & ModifierKeys.Control) != 0) parts.Add("Ctrl");
            if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) parts.Add("Shift");
            if ((Keyboard.Modifiers & ModifierKeys.Alt) != 0) parts.Add("Alt");
            if (Keyboard.IsKeyDown(Key.LWin) || Keyboard.IsKeyDown(Key.RWin)) parts.Add("Win");
            return string.Join(" + ", parts);
        }

        private void ApplyHotkey(CaptureAction action, string gestureText)
        {
            HotkeyGesture.TryParse(gestureText, out var g);
            if (!g.IsEmpty)
            {
                string usedBy = NoCap.Capture.CapturePresets.FindConflict(S, g, action, null); // actions and capture presets
                if (usedBy != null)
                {
                    ShowStatus(action, g.DisplayText + " is already used for " + usedBy + ". Pick other keys or change that one first.", warning: true);
                    if (_hotkeyBoxes.TryGetValue(action, out var bx) && _recording) bx.Text = "Press keys...";
                    return;
                }
                if (_recording && !_app.IsHotkeyAvailable(g))
                {
                    ShowStatus(action, g.DisplayText + " is in use by another app or by Windows. Pick other keys.", warning: true);
                    return;
                }
            }
            if (_recording) _savedWhileRecording = true;
            S.SetHotkey(action, g.IsEmpty ? "" : g.ToString());
            _app.SaveSettingsSoon();
            if (_hotkeyBoxes.TryGetValue(action, out var box)) box.Text = g.DisplayText;
            ShowStatus(action, g.IsEmpty ? "No shortcut. Use the tray icon menu for this one." : "Saved. " + g.DisplayText + " now does this.", warning: false);
            UpdateSnippingWarning();
            if (!_recording) ShowHotkeyProblems(_app.TryRegisterHotkeys());
        }

        private bool _savedWhileRecording;

        /// <summary>Self-test: a keyboard macro key that sends one key while PrtScn is held, then lets go of PrtScn.</summary>
        internal void TestMacroKey(CaptureAction action, Key sent)
        {
            var box = _hotkeyBoxes[action];
            StartRecording(box);
            var src = PresentationSource.FromVisual(box);
            box.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, src, 0, sent) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            box.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, src, 0, Key.Snapshot) { RoutedEvent = Keyboard.PreviewKeyUpEvent });
        }

        /// <summary>Self-test: tries keys that another shortcut has, then leaves the box.</summary>
        internal string TestConflictThenLeave(CaptureAction action, string taken)
        {
            var box = _hotkeyBoxes[action];
            StartRecording(box);
            ApplyHotkey(action, taken);
            string whileThere = HotkeyNote(action);
            StopRecording(box);
            return whileThere;
        }

        /// <summary>The note under a shortcut row, or null when none shows (self-test).</summary>
        internal string HotkeyNote(CaptureAction action) =>
            _hotkeyStatus.TryGetValue(action, out var t) && t.Visibility == Visibility.Visible ? t.Text : null;

        private void ShowStatus(CaptureAction action, string text, bool warning)
        {
            if (!_hotkeyStatus.TryGetValue(action, out var t)) return;
            t.Text = text;
            t.SetResourceReference(TextBlock.ForegroundProperty, warning ? "Nc.Warning" : "Nc.Success");
            t.Visibility = Visibility.Visible;
        }

        private void ShowHotkeyProblems(Dictionary<CaptureAction, string> failures)
        {
            foreach (var kv in failures) ShowStatus(kv.Key, kv.Value, warning: true);
        }

        // ---------------- App updates ----------------

        private FrameworkElement BuildUpdates()
        {
            var title = PageTitle("App updates", null);
            title.Margin = new Thickness(0);
            var check = new Button { Content = Icons.WithText(Icons.Refresh, "Check for updates"), Tag = "upd:check" };
            check.Click += (s, e) => _app.Updates.CheckNow(manual: true);
            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 16) };
            DockPanel.SetDock(check, Dock.Right);
            head.Children.Add(check);
            head.Children.Add(title);

            _updateCard = new UpdateCardView(_app, CardMode.Settings);
            var auto = Check("Check for updates automatically", "When NoCap starts, every five minutes while it runs, and when you come back to it. Downloading and installing always wait for you.",
                S.AutoCheckUpdates, v => { S.AutoCheckUpdates = v; RefreshUpdates(); });

            _updateInfo = new TextBlock { TextWrapping = TextWrapping.Wrap, Text = UpdateInfoText(), LineHeight = 20 };
            _updateInfo.SetResourceReference(TextBlock.ForegroundProperty, "Nc.TextMuted");
            var info = new Expander { Header = "Update information", Content = _updateInfo, Margin = new Thickness(0, 8, 0, 0) };

            var page = new StackPanel();
            page.Children.Add(head);
            page.Children.Add(new Border { Style = (Style)Application.Current.Resources["Nc.Card"], Child = _updateCard, Margin = new Thickness(0, 0, 0, 14) });
            page.Children.Add(Card(null, auto, info));
            return page;
        }

        private string UpdateInfoText()
        {
            var s = _app.Updates?.State ?? new UpdateState();
            string last = s.LastCheckUtc.HasValue ? s.LastCheckUtc.Value.ToLocalTime().ToString("g") : "Not yet";
            string next = !S.AutoCheckUpdates ? "Automatic checks are off" : s.NextCheckUtc.HasValue ? s.NextCheckUtc.Value.ToLocalTime().ToString("t") : "Shortly";
            return "Installed: NoCap " + AppPaths.CurrentVersionText + (AppPaths.IsInstalledEdition ? " (installed copy)" : " (portable copy)") + "\n"
                 + "Last check: " + last + "\n"
                 + "Next check: " + next + "\n\n"
                 + "Updates come only from NoCap's GitHub releases over HTTPS. Before an update can be installed, NoCap checks the file against the release's SHA-256 digest, "
                 + "confirms it's a Windows program with the expected name and version, and checks its digital signature is valid and from the same publisher as this copy. "
                 + (AppPaths.IsInstalledEdition ? "The installer then updates NoCap in place and reopens it." : "Your current NoCap.exe is kept as a backup in " + AppPaths.BackupDirectory + ".");
        }

        // ---------------- About ----------------

        private FrameworkElement BuildAbout()
        {
            var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 18) };
            head.Children.Add(new Image { Source = LoadPng(), Width = 64, Height = 64, Margin = new Thickness(0, 0, 16, 0) });
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = "NoCap", FontSize = 24, FontWeight = FontWeights.SemiBold });
            var v = new TextBlock { Text = "Version " + AppPaths.CurrentVersionText + (AppPaths.IsInstalledEdition ? " · installed" : " · portable") };
            v.SetResourceReference(TextBlock.ForegroundProperty, "Nc.TextMuted");
            text.Children.Add(v);
            var tag = new TextBlock { Text = "Free screen capture and markup for Windows.", Margin = new Thickness(0, 4, 0, 0) };
            text.Children.Add(tag);
            head.Children.Add(text);

            var repo = new Button { Content = "NoCap on GitHub", Style = (Style)Application.Current.Resources["Nc.Link"], Margin = new Thickness(-6, 0, 0, 0) };
            repo.Click += (s, e) => OpenUrl(RepoUrl);
            var logs = new Button { Content = "Open the log folder", Style = (Style)Application.Current.Resources["Nc.Link"] };
            logs.Click += (s, e) =>
            {
                try { Directory.CreateDirectory(AppPaths.LogDirectory); Process.Start(new ProcessStartInfo("explorer.exe", "\"" + AppPaths.LogDirectory + "\"") { UseShellExecute = true }); }
                catch (Exception ex) { NcDialog.Error(this, "Couldn't open the log folder", AppPaths.LogDirectory, ex); }
            };
            var links = new WrapPanel { Children = { repo, logs } };

            var page = new StackPanel();
            page.Children.Add(head);
            page.Children.Add(Card("Where NoCap keeps things",
                CopyValue("Captures", () => S.EffectiveCaptureFolder),
                CopyValue("Settings", () => AppPaths.SettingsFile),
                CopyValue("Log file", () => Log.FilePath),
                CopyValue("Program", () => AppPaths.ExecutablePath)));
            page.Children.Add(links);
            return page;
        }
    }
}
