using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using NoCap.Editor;
using NoCap.Recording;
using NoCap.Themes;
using NoCap.Ui;
using Drawing = System.Drawing;

namespace NoCap.Capture
{
    /// <summary>What the capture widget can ask of the app. The self-test fills it with fakes.</summary>
    internal sealed class CaptureWidgetHost
    {
        public Action<CaptureAction, int, CaptureExtras> Capture = (a, d, x) => { };
        /// <summary>Records a video or GIF: an area already chosen, or null to pick one.</summary>
        public Action<RecordingKind, Drawing.Rectangle?> Record = (k, a) => { };
        public Func<bool> VideoAvailable = () => true;
        public Func<bool> Busy = () => false;
        public Func<IList<SendToAction>> Destinations = () => EditorExtensions.SendTo.Where(a => a.IsAvailable == null || a.IsAvailable()).ToList();
        public Action<CapturePreset> RunPreset = p => { };
        public Action OpenEditor = () => { }, OpenLibrary = () => { }, Save = () => { };
        /// <summary>Opens a Settings page ("capture", "presets").</summary>
        public Action<string> OpenSettings = page => { };
    }

    /// <summary>
    /// The capture widget: a small window to set up and take a capture. Picture, Video and All-in-one modes; what to
    /// capture; an effect (a picture template) and where to send it; the open-in-editor, clipboard, pointer and delay
    /// switches (or, for video, sound, pointer and countdown); presets; and one big Capture button. The switches are
    /// NoCap's own settings, so hotkeys follow them too; selection, effect, share and delay belong to the widget.
    /// </summary>
    internal sealed class CaptureWidgetWindow : Window
    {
        public static readonly int[] DelayChoices = { 1, 2, 3, 5, 10 };
        /// <summary>What a picture capture can take, with the label shown.</summary>
        public static readonly (CaptureAction Action, string Label)[] Selections =
        {
            (CaptureAction.Region, "Region or window"),
            (CaptureAction.ActiveWindow, "The window you were in"),
            (CaptureAction.FullScreen, "Full screen"),
            (CaptureAction.Scrolling, "Scrolling"),
            (CaptureAction.FixedRegion, "Fixed size"),
            (CaptureAction.MultiRegion, "Several areas"),
            (CaptureAction.LastRegion, "Last region again"),
        };
        public const string NoneLabel = "None";

        private readonly AppSettings _s;
        private readonly CaptureWidgetHost _host;
        private readonly Dictionary<string, ToggleButton> _modes = new Dictionary<string, ToggleButton>();
        private readonly ComboBox _selection = Combo("What to capture"), _effect = Combo("Effect"), _share = Combo("Share"), _videoArea = Combo("What to record"), _videoFormat = Combo("Record as"), _delay = Combo("Delay seconds");
        private readonly StackPanel _options = new StackPanel(), _switches = new StackPanel();
        private readonly Button _capture = new Button();
        private readonly TextBlock _captureText = new TextBlock(), _shortcut = new TextBlock();
        private readonly DispatcherTimer _returnTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        private DateTime _hiddenAt;
        private bool _building, _closing;

        internal IReadOnlyDictionary<string, ToggleButton> Modes => _modes;
        internal ComboBox SelectionBox => _selection;
        internal ComboBox EffectBox => _effect;
        internal ComboBox ShareBox => _share;
        internal ComboBox VideoAreaBox => _videoArea;
        internal ComboBox VideoFormatBox => _videoFormat;
        internal ComboBox DelayBox => _delay;
        internal Button CaptureButton => _capture;
        internal string CaptureLabel => _captureText.Text;
        internal IEnumerable<CheckBox> Switches => _switches.Children.OfType<FrameworkElement>().SelectMany(Flatten).OfType<CheckBox>();
        internal bool WaitingForCapture => _returnTimer.IsEnabled;
        internal ContextMenu PresetMenu { get; private set; }

        public string Mode => _s.CaptureWidgetMode == "Video" || _s.CaptureWidgetMode == "AllInOne" ? _s.CaptureWidgetMode : "Picture";

        public CaptureWidgetWindow(AppSettings settings, CaptureWidgetHost host)
        {
            _s = settings;
            _host = host;
            Title = "NoCap capture";
            Style = (Style)Application.Current.Resources["NcWindow"];
            Icon = AppIcons.CaptureWidgetIcon;
            ResizeMode = ResizeMode.CanMinimize;
            SizeToContent = SizeToContent.WidthAndHeight;
            ShowActivated = false;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            var placed = settings.GetWindow("CaptureWidget");
            if (placed != null && OnSomeScreen(placed.Left, placed.Top))
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = placed.Left; Top = placed.Top;
            }
            AutomationProperties.SetName(this, "NoCap capture");

            Content = Build();
            _returnTimer.Tick += (s, e) => ReturnAfterCapture();
            SourceInitialized += (s, e) => ThemeManager.ApplyTitleBar(this);
            Closing += (s, e) =>
            {
                _closing = true;
                _returnTimer.Stop();
                if (WindowState == WindowState.Normal && !double.IsNaN(Left))
                    settings.SetWindow(new WindowPlacement { Name = "CaptureWidget", Left = Left, Top = Top, Width = ActualWidth, Height = ActualHeight });
                _host.Save();
            };
            ShowMode();
        }

        private static bool OnSomeScreen(double left, double top) =>
            System.Windows.Forms.Screen.AllScreens.Any(sc => sc.WorkingArea.Contains((int)left + 40, (int)top + 20));

        // ---------------- building ----------------

        private FrameworkElement Build()
        {
            var grid = new Grid { Margin = new Thickness(10, 10, 12, 8) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition());
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // modes, down the left
            var rail = new StackPanel { Margin = new Thickness(0, 0, 10, 0) };
            rail.Children.Add(ModeButton("Picture", Icons.Camera, "Picture"));
            rail.Children.Add(ModeButton("Video", RecIcons.Film, "Video"));
            rail.Children.Add(ModeButton("AllInOne", CaptureBarWindow.RegionGlyph, "All-in-one"));
            grid.Children.Add(rail);

            // the settings card: choices on the left, switches on the right
            var cardGrid = new Grid();
            cardGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            cardGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _options.Width = 286;
            _switches.Margin = new Thickness(18, 0, 0, 0);
            _switches.MinWidth = 190;
            Grid.SetColumn(_switches, 1);
            cardGrid.Children.Add(_options);
            cardGrid.Children.Add(_switches);
            var card = new Border { Child = cardGrid, Padding = new Thickness(14, 10, 14, 10), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8) };
            card.SetResourceReference(Border.BackgroundProperty, "Nc.Raised");
            card.SetResourceReference(Border.BorderBrushProperty, "Nc.Line");
            Grid.SetColumn(card, 1);
            grid.Children.Add(card);

            // the Capture button
            var icon = Icons.Make(Icons.Camera, 30);
            icon.HorizontalAlignment = HorizontalAlignment.Center;
            _captureText.FontSize = 16; _captureText.FontWeight = FontWeights.SemiBold; _captureText.HorizontalAlignment = HorizontalAlignment.Center; _captureText.Margin = new Thickness(0, 6, 0, 0);
            _capture.Content = new StackPanel { Children = { icon, _captureText } };
            _capture.Style = (Style)Application.Current.Resources["Nc.Primary"];
            _capture.Width = 118; _capture.Height = 104; _capture.Padding = new Thickness(4);
            _capture.Click += (s, e) => CaptureNow();
            _shortcut.FontSize = 11; _shortcut.HorizontalAlignment = HorizontalAlignment.Center; _shortcut.Margin = new Thickness(0, 6, 0, 0);
            _shortcut.SetResourceReference(TextBlock.ForegroundProperty, "Nc.TextMuted");
            var right = new StackPanel { Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Children = { _capture, _shortcut } };
            Grid.SetColumn(right, 2);
            grid.Children.Add(right);

            // presets, editor and library along the bottom
            var presets = LinkButton(Icons.Gear, "Presets", "Run a capture preset, or make one");
            presets.Click += (s, e) => ShowPresets(presets);
            var editor = LinkButton(null, "Open the editor", "Open the NoCap Editor");
            editor.Click += (s, e) => _host.OpenEditor();
            var library = LinkButton(null, "Library", "Every capture and recording");
            library.Click += (s, e) => _host.OpenLibrary();
            var settingsLink = LinkButton(null, "Settings", "Capture widget and capture bar settings");
            settingsLink.Click += (s, e) => _host.OpenSettings("capture");
            var bottom = new DockPanel { Margin = new Thickness(-4, 8, 0, 0), LastChildFill = false };
            bottom.Children.Add(presets);
            foreach (var b in new[] { settingsLink, library, editor }) { DockPanel.SetDock(b, Dock.Right); bottom.Children.Add(b); }
            Grid.SetRow(bottom, 1); Grid.SetColumnSpan(bottom, 3);
            grid.Children.Add(bottom);

            // choice lists
            foreach (var (a, label) in Selections) _selection.Items.Add(new ComboBoxItem { Content = label, Tag = a });
            _videoArea.Items.Add(new ComboBoxItem { Content = "An area or window I pick", Tag = "Region" });
            _videoArea.Items.Add(new ComboBoxItem { Content = "Full screen", Tag = "FullScreen" });
            _videoFormat.Items.Add(new ComboBoxItem { Content = "Video (MP4)", Tag = "Video" });
            _videoFormat.Items.Add(new ComboBoxItem { Content = "Animated GIF", Tag = "Gif" });
            foreach (var d in DelayChoices) _delay.Items.Add(new ComboBoxItem { Content = d + " s", Tag = d });
            _selection.SelectionChanged += (s, e) => { if (!_building && _selection.SelectedItem is ComboBoxItem i) { _s.CaptureWidgetSelection = i.Tag.ToString(); Saved(); } };
            _effect.SelectionChanged += (s, e) => { if (!_building && _effect.SelectedItem is ComboBoxItem i) { _s.CaptureWidgetEffect = (string)i.Tag; Saved(); } };
            _share.SelectionChanged += (s, e) => { if (!_building && _share.SelectedItem is ComboBoxItem i) { _s.CaptureWidgetShare = (string)i.Tag; Saved(); } };
            _videoArea.SelectionChanged += (s, e) => { if (!_building && _videoArea.SelectedItem is ComboBoxItem i) { _s.CaptureWidgetVideoArea = (string)i.Tag; Saved(); } };
            _videoFormat.SelectionChanged += (s, e) => { if (!_building && _videoFormat.SelectedItem is ComboBoxItem i) { _s.CaptureWidgetVideoFormat = (string)i.Tag; Saved(); } };
            _delay.SelectionChanged += (s, e) => { if (!_building && _delay.SelectedItem is ComboBoxItem i) { _s.CaptureWidgetDelay = (int)i.Tag; Saved(); } };
            return grid;
        }

        private ToggleButton ModeButton(string id, string glyph, string label)
        {
            var icon = Icons.Make(glyph, 20);
            icon.HorizontalAlignment = HorizontalAlignment.Center;
            var text = new TextBlock { Text = label, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0) };
            var b = new ToggleButton
            {
                Style = (Style)Application.Current.Resources["Nc.Tool"], Content = new StackPanel { Children = { icon, text } },
                Width = 84, Height = 58, Margin = new Thickness(0, 0, 0, 4), HorizontalContentAlignment = HorizontalAlignment.Center, Tag = id,
            };
            AutomationProperties.SetName(b, label);
            b.Click += (s, e) => SetMode(id);
            _modes[id] = b;
            return b;
        }

        private static ComboBox Combo(string name)
        {
            var c = new ComboBox { MinWidth = 170 };
            AutomationProperties.SetName(c, name);
            return c;
        }

        private static Button LinkButton(string glyph, string text, string tip)
        {
            var b = new Button { Content = glyph == null ? (object)text : Icons.WithText(glyph, text), Style = (Style)Application.Current.Resources["Nc.Link"], ToolTip = tip, Margin = new Thickness(0, 0, 4, 0) };
            AutomationProperties.SetName(b, text);
            return b;
        }

        private static FrameworkElement Row(string label, FrameworkElement control)
        {
            var g = new Grid { Margin = new Thickness(0, 4, 0, 4) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            var t = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
            t.SetResourceReference(TextBlock.ForegroundProperty, "Nc.Text");
            g.Children.Add(t);
            Grid.SetColumn(control, 1);
            g.Children.Add(control);
            return g;
        }

        private CheckBox Switch(string text, string tip, bool value, Action<bool> set)
        {
            var c = new CheckBox { Content = text, IsChecked = value, Margin = new Thickness(0, 5, 0, 5), ToolTip = tip };
            AutomationProperties.SetName(c, text);
            c.Checked += (s, e) => { set(true); Saved(); };
            c.Unchecked += (s, e) => { set(false); Saved(); };
            return c;
        }

        private void Saved()
        {
            _host.Save();
            UpdateShortcut();
        }

        private static IEnumerable<object> Flatten(FrameworkElement e)
        {
            yield return e;
            if (e is Panel p) foreach (var c in p.Children.OfType<FrameworkElement>()) foreach (var x in Flatten(c)) yield return x;
        }

        // ---------------- modes ----------------

        public void SetMode(string mode)
        {
            _s.CaptureWidgetMode = mode == "Video" || mode == "AllInOne" ? mode : "Picture";
            _host.Save();
            ShowMode();
        }

        /// <summary>Lays out the choices and switches for the current mode and fills the lists from the settings.</summary>
        public void ShowMode()
        {
            _building = true;
            try
            {
                string mode = Mode;
                foreach (var kv in _modes) kv.Value.IsChecked = kv.Key == mode;
                bool video = mode == "Video";
                if (video && !_host.VideoAvailable() && _s.CaptureWidgetVideoFormat != "Gif") _s.CaptureWidgetVideoFormat = "Gif";
                _options.Children.Clear();
                _switches.Children.Clear();
                Detach(_selection, _effect, _share, _videoArea, _videoFormat, _delay);

                if (video)
                {
                    Select(_videoArea, _s.CaptureWidgetVideoArea == "FullScreen" ? "FullScreen" : "Region");
                    ((ComboBoxItem)_videoFormat.Items[0]).IsEnabled = _host.VideoAvailable();
                    Select(_videoFormat, _s.CaptureWidgetVideoFormat == "Gif" ? "Gif" : "Video");
                    _options.Children.Add(Row("Record", _videoArea));
                    _options.Children.Add(Row("As", _videoFormat));
                    _options.Children.Add(Note("Stop with the recording bar or the same shortcut. You can trim it afterwards."));
                    _switches.Children.Add(Switch("Microphone", "Record your default microphone", _s.RecordMicrophone, v => _s.RecordMicrophone = v));
                    _switches.Children.Add(Switch("Sound from this PC", "Record what you hear: apps, videos and calls", _s.RecordSystemAudio, v => _s.RecordSystemAudio = v));
                    _switches.Children.Add(Switch("Show the pointer", null, _s.RecordShowCursor, v => _s.RecordShowCursor = v));
                    _switches.Children.Add(Switch("Count down 3, 2, 1", "A moment to get ready before recording starts", _s.RecordCountdown, v => _s.RecordCountdown = v));
                    _captureText.Text = "Record";
                }
                else
                {
                    if (mode == "Picture")
                    {
                        var current = Enum.TryParse(_s.CaptureWidgetSelection, out CaptureAction a) && Selections.Any(x => x.Action == a) ? a : CaptureAction.Region;
                        _selection.SelectedItem = _selection.Items.OfType<ComboBoxItem>().First(i => (CaptureAction)i.Tag == current);
                        _options.Children.Add(Row("Selection", _selection));
                    }
                    else _options.Children.Add(Row("Selection", Note("Pick an area or window, then choose a picture, video or GIF.")));
                    FillEffects();
                    FillShare();
                    _options.Children.Add(Row("Effect", _effect));
                    _options.Children.Add(Row("Share", _share));
                    _switches.Children.Add(Switch("Open in the editor", "Same as Settings: every capture opens in the NoCap Editor", _s.OpenEditor, v => _s.OpenEditor = v));
                    _switches.Children.Add(Switch("Copy to the clipboard", "Same as Settings: every capture is copied", _s.CopyToClipboard, v => _s.CopyToClipboard = v));
                    _switches.Children.Add(Switch("Include the pointer", "Same as Settings: the mouse pointer shows in captures", _s.IncludeCursor, v => _s.IncludeCursor = v));
                    Select(_delay, DelayChoices.Contains(_s.CaptureWidgetDelay) ? _s.CaptureWidgetDelay : 3);
                    _delay.MinWidth = 64;
                    _delay.IsEnabled = _s.CaptureWidgetDelayOn;
                    var delaySwitch = Switch("Delay", "Wait before capturing, to open a menu first", _s.CaptureWidgetDelayOn, v => { _s.CaptureWidgetDelayOn = v; _delay.IsEnabled = v; });
                    _delay.Margin = new Thickness(10, 0, 0, 0);
                    _switches.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { delaySwitch, _delay } });
                    _captureText.Text = "Capture";
                }
                UpdateShortcut();
            }
            finally { _building = false; }
        }

        private static void Detach(params FrameworkElement[] controls)
        {
            foreach (var c in controls)
                if (c.Parent is Panel p) p.Children.Remove(c);
        }

        private static TextBlock Note(string text)
        {
            var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 4, 0, 4), MaxWidth = 280 };
            t.SetResourceReference(TextBlock.ForegroundProperty, "Nc.TextMuted");
            return t;
        }

        private static void Select(ComboBox box, object tag) =>
            box.SelectedItem = box.Items.OfType<ComboBoxItem>().FirstOrDefault(i => Equals(i.Tag, tag)) ?? (box.Items.Count > 0 ? box.Items[0] : null);

        private void FillEffects()
        {
            _effect.Items.Clear();
            _effect.Items.Add(new ComboBoxItem { Content = NoneLabel, Tag = "" });
            foreach (var t in Templates.Pictures(_s)) _effect.Items.Add(new ComboBoxItem { Content = t.Name, Tag = t.Name, ToolTip = t.Summary });
            Select(_effect, _s.CaptureWidgetEffect ?? "");
        }

        private void FillShare()
        {
            _share.Items.Clear();
            _share.Items.Add(new ComboBoxItem { Content = NoneLabel, Tag = "" });
            IList<SendToAction> list;
            try { list = _host.Destinations(); } catch { list = new List<SendToAction>(); }
            foreach (var d in list.Where(d => !string.IsNullOrEmpty(d.Label)))
                _share.Items.Add(new ComboBoxItem { Content = d.Label.Replace("_", "").TrimEnd('.'), Tag = d.Label });
            Select(_share, _s.CaptureWidgetShare ?? "");
        }

        private void UpdateShortcut()
        {
            CaptureAction a;
            if (Mode == "Video") a = _s.CaptureWidgetVideoFormat == "Gif" ? CaptureAction.RecordGif : CaptureAction.RecordVideo;
            else if (Mode == "AllInOne") a = CaptureAction.Region;
            else a = Enum.TryParse(_s.CaptureWidgetSelection, out CaptureAction x) ? x : CaptureAction.Region;
            string g = _s.GetHotkey(a);
            _shortcut.Text = Mode == "AllInOne" ? "Picks, then asks" : HotkeyGesture.TryParse(g, out var hg) && !hg.IsEmpty ? "Shortcut: " + hg.DisplayText : "No shortcut";
        }

        // ---------------- capturing ----------------

        /// <summary>The effect and share chosen for pictures, for one capture.</summary>
        internal CaptureExtras Extras()
        {
            var x = new CaptureExtras();
            var t = string.IsNullOrEmpty(_s.CaptureWidgetEffect) ? null : Templates.Pictures(_s).FirstOrDefault(p => p.Name == _s.CaptureWidgetEffect);
            if (t != null)
            {
                var fallback = Colors.Black;
                try { fallback = (Color)ColorConverter.ConvertFromString(_s.EditorColor ?? "#000000"); } catch { }
                x.Effect = img =>
                {
                    var picture = Templates.Apply(img, t, fallback, out var offset);
                    return (picture, offset);
                };
            }
            if (!string.IsNullOrEmpty(_s.CaptureWidgetShare))
            {
                string label = _s.CaptureWidgetShare;
                x.Share = r =>
                {
                    var d = _host.Destinations().FirstOrDefault(a => a.Label == label);
                    if (d == null) { Log.Warn("Capture widget: Share '" + label + "' isn't available now"); return; }
                    d.Run?.Invoke(new EditorContext { Image = r.Image, SavedPath = r.SavedPath, Title = r.Title, Info = r.Info });
                };
            }
            return x.Effect == null && x.Share == null ? null : x;
        }

        /// <summary>Takes the capture the widget is set up for: the widget steps aside and comes back when it's over.</summary>
        public void CaptureNow()
        {
            string mode = Mode;
            int delay = mode != "Video" && _s.CaptureWidgetDelayOn ? (DelayChoices.Contains(_s.CaptureWidgetDelay) ? _s.CaptureWidgetDelay : 3) : 0;
            Hide();
            _hiddenAt = DateTime.UtcNow;
            if (mode == "Video")
            {
                var kind = _s.CaptureWidgetVideoFormat == "Gif" || !_host.VideoAvailable() ? RecordingKind.Gif : RecordingKind.Video;
                Drawing.Rectangle? area = _s.CaptureWidgetVideoArea == "FullScreen" ? ScreenUnderWidget() : (Drawing.Rectangle?)null;
                _host.Record(kind, area);
            }
            else if (mode == "AllInOne") _host.Capture(CaptureAction.AllInOne, delay, Extras());
            else
            {
                var a = Enum.TryParse(_s.CaptureWidgetSelection, out CaptureAction x) && Selections.Any(s => s.Action == x) ? x : CaptureAction.Region;
                _host.Capture(a, delay, Extras());
            }
            _returnTimer.Start();
        }

        private Drawing.Rectangle ScreenUnderWidget()
        {
            var c = System.Windows.Forms.Cursor.Position;
            return System.Windows.Forms.Screen.FromPoint(c).Bounds;
        }

        private void ReturnAfterCapture()
        {
            if (_closing) { _returnTimer.Stop(); return; }
            if ((DateTime.UtcNow - _hiddenAt).TotalMilliseconds < 800 || _host.Busy()) return;
            _returnTimer.Stop();
            Show(); // not activated: an editor that just opened stays in front
        }

        /// <summary>Brings the widget forward (tray, editor, a second launch).</summary>
        public void Bring()
        {
            if (!IsVisible) Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
        }

        // ---------------- presets ----------------

        private void ShowPresets(UIElement anchor)
        {
            var m = NcMenu.Create("Presets");
            var list = _s.CapturePresets ?? new List<CapturePreset>();
            if (list.Count == 0) NcMenu.Item(m, "none", "No presets yet", null, enabled: false);
            foreach (var p in list)
            {
                var preset = p;
                string g = HotkeyGesture.TryParse(preset.Hotkey, out var hg) && !hg.IsEmpty ? hg.DisplayText : null;
                NcMenu.Item(m, "preset-" + preset.Id, preset.DisplayName, () => { Hide(); _hiddenAt = DateTime.UtcNow; _host.RunPreset(preset); _returnTimer.Start(); }, g);
            }
            NcMenu.Separator(m);
            NcMenu.Item(m, "edit", "Make or change presets...", () => _host.OpenSettings("presets"));
            PresetMenu = m;
            m.PlacementTarget = anchor;
            m.Placement = PlacementMode.Top;
            m.IsOpen = true;
        }
    }
}
