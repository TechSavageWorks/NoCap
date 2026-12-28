using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using NoCap.Editor;
using NoCap.Themes;
using NoCap.Ui;

namespace NoCap.Guides
{
    /// <summary>
    /// The guide builder: title and summary on top, the numbered steps on the left (drag, Alt+Up/Down, duplicate,
    /// delete), and the selected step on the right (title, instructions, command, engineer note, picture with click
    /// markers and hidden areas). Everything saves on its own a moment after each change.
    /// </summary>
    internal sealed partial class GuideWindow : Window
    {
        public enum ExportFormat { Word, Html, Markdown, Pdf }

        public Guide Guide { get; }
        public GuideStore Store { get; }
        private readonly AppSettings _settings;
        private readonly Action _saveSettings;
        private readonly Action _capture;
        private readonly Func<bool> _isCapturing;

        // header
        private readonly TextBox _title = new TextBox { FontSize = 18, FontWeight = FontWeights.SemiBold, MinHeight = 36, VerticalContentAlignment = VerticalAlignment.Center };
        private readonly TextBox _summary = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 48, MaxHeight = 96, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        private readonly ToggleButton _collect = new ToggleButton();
        private readonly TextBlock _collectText = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        private readonly Ellipse _collectDot = new Ellipse { Width = 9, Height = 9, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        private readonly ComboBox _variant = new ComboBox { MinWidth = 170 };

        // steps list
        private readonly StackPanel _rows = new StackPanel();
        private readonly ScrollViewer _rowScroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = true };
        private readonly CheckBox _markPointer = new CheckBox { Content = "Mark the pointer on new captures", Margin = new Thickness(0, 10, 0, 0) };
        private readonly Dictionary<GuideStep, Border> _rowOf = new Dictionary<GuideStep, Border>();
        private readonly Dictionary<string, BitmapSource> _thumbs = new Dictionary<string, BitmapSource>();

        // selected step
        private readonly Grid _detail = new Grid();
        private readonly StackPanel _detailBody = new StackPanel();
        private readonly TextBlock _empty = new TextBlock { TextWrapping = TextWrapping.Wrap, MaxWidth = 460, Margin = new Thickness(24), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center };
        private readonly TextBlock _stepHeading = new TextBlock();
        private readonly TextBox _stepTitle = new TextBox();
        private readonly TextBox _stepText = new TextBox { AcceptsReturn = true, AcceptsTab = false, TextWrapping = TextWrapping.Wrap, MinHeight = 90, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        private readonly TextBox _command = new TextBox { AcceptsReturn = true, AcceptsTab = true, TextWrapping = TextWrapping.NoWrap, MinHeight = 60, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        private readonly CheckBox _commandEngineer = new CheckBox { Content = "Engineer only (left out of the client-facing version)" };
        private readonly TextBox _note = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 48, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        private readonly CheckBox _engineerOnly = new CheckBox { Content = "Engineer-only step (the client-facing version leaves the whole step out)" };

        // picture
        private readonly Border _pictureCard = new Border();
        private readonly Grid _pictureGrid = new Grid();
        private readonly Image _picture = new Image { Stretch = Stretch.Fill };
        private readonly Image _marks = new Image { Stretch = Stretch.Fill, IsHitTestVisible = false };
        private readonly Canvas _overlay = new Canvas { Background = Brushes.Transparent };
        private readonly Rectangle _dragBox = new Rectangle { StrokeThickness = 2, StrokeDashArray = new DoubleCollection { 4, 3 }, Visibility = Visibility.Collapsed };
        private readonly ToggleButton _markTool = new ToggleButton { Content = "Place click marker" };
        private readonly ToggleButton _hideTool = new ToggleButton { Content = "Hide an area" };
        private readonly Button _redactButton = new Button { Content = "Hide client details" };
        private readonly StackPanel _noPicture = new StackPanel();
        private Point? _dragStart;
        private BitmapSource _currentImage;

        // status
        private readonly TextBlock _status = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly StackPanel _statusLinks = new StackPanel { Orientation = Orientation.Horizontal };

        private readonly DispatcherTimer _saveTimer;
        private GuideStep _selected;
        private bool _loading;
        private Point _dragFrom;
        private GuideStep _dragStep;

        public GuideWindow(Guide guide, GuideStore store, AppSettings settings, Action saveSettings, Action capture = null, Func<bool> isCapturing = null)
        {
            Guide = guide;
            Store = store;
            _settings = settings ?? new AppSettings();
            _saveSettings = saveSettings ?? (() => { });
            _capture = capture;
            _isCapturing = isCapturing ?? (() => false);

            Title = "Guide - " + guide.DisplayTitle;
            Style = (Style)Application.Current.Resources["NcWindow"];
            Icon = AppIcons.WindowIcon;
            Width = 1180; Height = 800; MinWidth = 900; MinHeight = 560;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            WindowPlacementHelper.Restore(this, _settings, "Guide");

            _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
            _saveTimer.Tick += (s, e) => { _saveTimer.Stop(); SaveNow(); };

            _loading = true;
            Content = BuildShell();
            _title.Text = guide.Title;
            ShowBrand();
            _summary.Text = guide.Summary;
            _markPointer.IsChecked = _settings.GuideMarkPointer;
            _variant.SelectedIndex = string.Equals(_settings.GuideExportVariant, "Client", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
            _loading = false;
            RebuildRows();
            Select(Guide.Steps.FirstOrDefault());
            CollectingChanged();

            Loaded += (s, e) => { GuideSession.Opened(this); ThemeManager.ApplyTitleBar(this); };
            Closing += (s, e) => { SaveNow(); WindowPlacementHelper.Save(this, _settings, "Guide"); _saveSettings(); };
            Closed += (s, e) => GuideSession.Closed(this);
            PreviewKeyDown += OnWindowKey;
        }

        public bool Collecting => GuideSession.Collector == this;
        public GuideStep Selected => _selected;
        public int SelectedIndex => _selected == null ? -1 : Guide.Steps.IndexOf(_selected);
        public string StatusText => _status.Text;
        public GuideVariant Variant => _variant.SelectedIndex == 1 ? GuideVariant.ClientFacing : GuideVariant.Engineering;
        /// <summary>Self-test: the selected step's picture size (empty when it has none) and the rows in the step list.</summary>
        internal Size PictureSize => _currentImage == null ? Size.Empty : new Size(_currentImage.PixelWidth, _currentImage.PixelHeight);
        internal int RowCount => _rows.Children.Count;
        internal string RowTitle(int i) => ((TextBlock)((StackPanel)((Grid)((Border)_rows.Children[i]).Child).Children[2]).Children[0]).Text;

        // ===================== layout =====================

        private UIElement BuildShell()
        {
            var root = new DockPanel();

            // status bar
            var status = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(16, 6, 16, 6) };
            status.SetResourceReference(Border.BorderBrushProperty, "Nc.Line");
            status.SetResourceReference(Border.BackgroundProperty, "Nc.Panel");
            var statusDock = new DockPanel();
            DockPanel.SetDock(_statusLinks, Dock.Right);
            statusDock.Children.Add(_statusLinks);
            _status.SetResourceReference(TextBlock.ForegroundProperty, "Nc.TextMuted");
            statusDock.Children.Add(_status);
            status.Child = statusDock;
            DockPanel.SetDock(status, Dock.Bottom);
            root.Children.Add(status);

            // header
            var header = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(16, 12, 16, 12) };
            header.SetResourceReference(Border.BorderBrushProperty, "Nc.Line");
            header.SetResourceReference(Border.BackgroundProperty, "Nc.Panel");
            var hg = new Grid();
            hg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            hg.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            hg.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            hg.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            AutomationProperties.SetName(_title, "Guide title");
            _title.ToolTip = "Guide title";
            _title.TextChanged += (s, e) => { if (_loading) return; Guide.Title = _title.Text; Title = "Guide - " + Guide.DisplayTitle; Changed(); };
            var titleRow = new DockPanel();
            var strip = BuildBrandStrip();
            DockPanel.SetDock(strip, Dock.Left);
            titleRow.Children.Add(strip);
            titleRow.Children.Add(_title);
            hg.Children.Add(titleRow);

            var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            _collect.Style = (Style)Application.Current.Resources["Nc.Tool"];
            var collectContent = new StackPanel { Orientation = Orientation.Horizontal };
            collectContent.Children.Add(_collectDot);
            collectContent.Children.Add(_collectText);
            _collect.Content = collectContent;
            _collect.ToolTip = "While this is on, every capture you take (PrtScn, the tray, any capture shortcut) becomes the next step here instead of opening the editor.";
            AutomationProperties.SetName(_collect, "Add captures as steps");
            _collect.Click += (s, e) => GuideSession.SetCollector(this, _collect.IsChecked == true);
            actions.Children.Add(_collect);
            var captureBtn = new Button { Content = "Capture a step", Margin = new Thickness(8, 0, 0, 0), Style = (Style)Application.Current.Resources["Nc.Primary"], ToolTip = "Hide this window, pick a region, and add it as the next step" };
            captureBtn.Click += (s, e) => CaptureStep();
            captureBtn.IsEnabled = _capture != null;
            actions.Children.Add(captureBtn);
            var recordBtn = new Button { Content = "Record steps", Margin = new Thickness(8, 0, 0, 0), ToolTip = "Hide this window and record what you do: each click, typing, shortcut and app you open becomes the next step here" };
            AutomationProperties.SetName(recordBtn, "Record steps into this guide");
            recordBtn.Click += (s, e) => GuideRecordingSession.Start(this);
            actions.Children.Add(recordBtn);
            _variant.Items.Add("Engineering version");
            _variant.Items.Add("Client-facing version");
            _variant.Margin = new Thickness(16, 0, 0, 0);
            _variant.ToolTip = "Which version to export. Client-facing leaves out engineer-only steps, commands and notes.";
            AutomationProperties.SetName(_variant, "Version to export");
            _variant.SelectionChanged += (s, e) => { if (_loading) return; _settings.GuideExportVariant = _variant.SelectedIndex == 1 ? "Client" : "Engineering"; _saveSettings(); };
            actions.Children.Add(_variant);
            var export = new Button { Content = "Export", Margin = new Thickness(8, 0, 0, 0), ToolTip = "PDF, Word document, interactive HTML checklist or Markdown" };
            export.Click += (s, e) => ShowExportMenu(export);
            actions.Children.Add(export);
            var more = new Button { Content = "More", Margin = new Thickness(8, 0, 0, 0), MinWidth = 60 };
            more.Click += (s, e) => ShowMoreMenu(more);
            actions.Children.Add(more);
            Grid.SetColumn(actions, 1);
            hg.Children.Add(actions);

            var summaryLabel = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
            AutomationProperties.SetName(_summary, "Summary");
            _summary.ToolTip = "Summary (optional): what this guide is for, who it is for, what you need before you start";
            _summary.TextChanged += (s, e) => { if (_loading) return; Guide.Summary = _summary.Text; Changed(); };
            var sl = new TextBlock { Text = "Summary", Style = (Style)Application.Current.Resources["Nc.Label"], Margin = new Thickness(0, 0, 0, 4) };
            DockPanel.SetDock(sl, Dock.Top);
            summaryLabel.Children.Add(sl);
            summaryLabel.Children.Add(_summary);
            Grid.SetRow(summaryLabel, 1); Grid.SetColumnSpan(summaryLabel, 2);
            hg.Children.Add(summaryLabel);
            header.Child = hg;
            DockPanel.SetDock(header, Dock.Top);
            root.Children.Add(header);

            // body: steps | detail
            var body = new Grid { Margin = new Thickness(16) };
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(320), MinWidth = 240 });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            body.Children.Add(BuildStepsPanel());
            var detailHost = BuildDetail();
            Grid.SetColumn(detailHost, 2);
            body.Children.Add(detailHost);
            root.Children.Add(body);
            return root;
        }

        private UIElement BuildStepsPanel()
        {
            var card = new Border { Style = (Style)Application.Current.Resources["Nc.Card"], Padding = new Thickness(8) };
            var dock = new DockPanel();
            var head = new DockPanel { Margin = new Thickness(6, 2, 4, 8) };
            var addText = new Button { Content = "Add step", MinWidth = 0, ToolTip = "Add a step without a picture (you can paste or open one later)" };
            addText.Click += (s, e) => AddTextStep();
            DockPanel.SetDock(addText, Dock.Right);
            head.Children.Add(addText);
            head.Children.Add(new TextBlock { Text = "Steps", Style = (Style)Application.Current.Resources["Nc.Heading"], VerticalAlignment = VerticalAlignment.Center });
            DockPanel.SetDock(head, Dock.Top);
            dock.Children.Add(head);

            var tools = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
            tools.Children.Add(SmallButton("Up", "Move the step up (Alt+Up)", () => MoveSelected(-1)));
            tools.Children.Add(SmallButton("Down", "Move the step down (Alt+Down)", () => MoveSelected(1)));
            tools.Children.Add(SmallButton("Duplicate", "Copy this step and its picture (Ctrl+D)", () => DuplicateSelected()));
            tools.Children.Add(SmallButton("Delete", "Delete this step (Delete)", () => DeleteSelected(ask: true)));
            var foot = new StackPanel();
            foot.Children.Add(tools);
            _markPointer.ToolTip = "When a capture is added as a step, put a numbered click marker where the pointer was (you can move or remove it).";
            _markPointer.Click += (s, e) => { _settings.GuideMarkPointer = _markPointer.IsChecked == true; _saveSettings(); };
            foot.Children.Add(_markPointer);
            DockPanel.SetDock(foot, Dock.Bottom);
            dock.Children.Add(foot);

            _rowScroll.Content = _rows;
            _rowScroll.AllowDrop = true;
            _rowScroll.DragOver += OnRowDragOver;
            _rowScroll.Drop += OnRowDrop;
            _rowScroll.PreviewKeyDown += OnListKey;
            AutomationProperties.SetName(_rowScroll, "Steps");
            dock.Children.Add(_rowScroll);
            card.Child = dock;
            return card;
        }

        private static Button SmallButton(string text, string tip, Action action)
        {
            var b = new Button { Content = text, ToolTip = tip, MinWidth = 0, Margin = new Thickness(0, 0, 6, 6), Padding = new Thickness(10, 0, 10, 0) };
            AutomationProperties.SetName(b, tip);
            b.Click += (s, e) => action();
            return b;
        }

        private UIElement BuildDetail()
        {
            var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            var p = _detailBody;
            p.Margin = new Thickness(0, 0, 8, 0);
            _stepHeading.Style = (Style)Application.Current.Resources["Nc.Heading"];
            _stepHeading.Margin = new Thickness(0, 0, 0, 10);
            p.Children.Add(_stepHeading);

            p.Children.Add(Label("Step title"));
            AutomationProperties.SetName(_stepTitle, "Step title");
            _stepTitle.TextChanged += (s, e) => Edit(st => { st.Title = _stepTitle.Text; RefreshRowText(st); });
            p.Children.Add(_stepTitle);

            p.Children.Add(Label("Instructions: spell out every action in this step"));
            AutomationProperties.SetName(_stepText, "Instructions");
            _stepText.TextChanged += (s, e) => Edit(st => st.Text = _stepText.Text);
            p.Children.Add(_stepText);

            p.Children.Add(Label("Command or code (optional)"));
            _command.FontFamily = (FontFamily)Application.Current.Resources["CodeFont"];
            AutomationProperties.SetName(_command, "Command or code");
            _command.TextChanged += (s, e) => Edit(st => st.Command = _command.Text);
            p.Children.Add(_command);
            _commandEngineer.Margin = new Thickness(0, 6, 0, 0);
            _commandEngineer.Click += (s, e) => Edit(st => st.CommandEngineerOnly = _commandEngineer.IsChecked == true);
            p.Children.Add(_commandEngineer);

            p.Children.Add(Label("Engineer note (optional, never in the client-facing version)"));
            AutomationProperties.SetName(_note, "Engineer note");
            _note.TextChanged += (s, e) => Edit(st => st.EngineerNote = _note.Text);
            p.Children.Add(_note);
            _engineerOnly.Margin = new Thickness(0, 8, 0, 0);
            _engineerOnly.Click += (s, e) => Edit(st => { st.EngineerOnly = _engineerOnly.IsChecked == true; RefreshRowText(st); });
            p.Children.Add(_engineerOnly);

            p.Children.Add(Label("Picture"));
            p.Children.Add(BuildPicture());

            _empty.SetResourceReference(TextBlock.ForegroundProperty, "Nc.TextMuted");
            _empty.Text = "No steps yet.\n\nTurn on \"Add captures as steps\" and capture as usual: each capture becomes the next step, with a marker where you clicked. "
                        + "Or press Capture a step, or Add step for a text-only step. In the editor, Send to > Add as a guide step adds the picture you are working on.";
            scroll.Content = p;
            _detail.Children.Add(scroll);
            _detail.Children.Add(_empty);
            return _detail;
        }

        private static TextBlock Label(string text) =>
            new TextBlock { Text = text, Style = (Style)Application.Current.Resources["Nc.Label"], Margin = new Thickness(0, 14, 0, 4) };

        private UIElement BuildPicture()
        {
            var stack = new StackPanel();
            var tools = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
            foreach (var t in new[] { _markTool, _hideTool })
            {
                t.Style = (Style)Application.Current.Resources["Nc.Tool"];
                t.Margin = new Thickness(0, 0, 6, 6);
                t.BorderThickness = new Thickness(1);
                t.SetResourceReference(Control.BorderBrushProperty, "Nc.Line");
                tools.Children.Add(t);
            }
            _markTool.ToolTip = "Click to place a marker. Shift+click adds one. Drag an existing marker to move it. Right-click a mark to remove it.";
            _hideTool.ToolTip = "Drag over the picture to hide an area (blocked out in every export). Right-click a hidden area to remove it.";
            _markTool.Click += (s, e) => { if (_markTool.IsChecked == true) _hideTool.IsChecked = false; UpdateCursor(); };
            _hideTool.Click += (s, e) => { if (_hideTool.IsChecked == true) _markTool.IsChecked = false; UpdateCursor(); };
            _redactButton.ToolTip = "Find email, IP and MAC addresses, serials, keys and similar in this picture and hide them";
            _redactButton.Margin = new Thickness(0, 0, 6, 6);
            _redactButton.Click += async (s, e) => await AutoRedactAsync(new[] { _selected });
            tools.Children.Add(_redactButton);
            tools.Children.Add(SmallButton("Marker style", "Change the selected marker or set the style for new markers", EditMarkerStyle));
            tools.Children.Add(SmallButton("Hide fill", "Match the surrounding background or choose a solid colour", EditHideFill));
            tools.Children.Add(SmallButton("Clear marks", "Remove this step's markers and hidden areas", () => Edit(st => { st.Markers.Clear(); st.Hidden.Clear(); SelectMark(null, null); RefreshMarks(); })));
            tools.Children.Add(SmallButton("Edit in editor", "Open the picture in the NoCap editor for arrows, text, blur and crop; save there to update the step", OpenInEditor));
            tools.Children.Add(SmallButton("Replace", "Use the picture on the clipboard instead (or pick a file when the clipboard has none)", () => ReplaceFromClipboard(askIfEmpty: false)));
            tools.Children.Add(SmallButton("Remove picture", "Make this a text-only step", RemovePicture));
            stack.Children.Add(tools);

            _pictureGrid.Children.Add(_picture);
            _pictureGrid.Children.Add(_marks);
            _dragBox.SetResourceReference(Shape.StrokeProperty, "Nc.AccentText");
            _overlay.Children.Add(_dragBox);
            _focusMark.SetResourceReference(Shape.StrokeProperty, "Nc.AccentText");
            _overlay.Children.Add(_focusMark);
            _pictureGrid.Children.Add(_overlay);
            _overlay.MouseLeftButtonDown += OnPictureDown;
            _overlay.MouseMove += OnPictureMove;
            _overlay.MouseLeftButtonUp += OnPictureUp;
            _overlay.MouseRightButtonUp += OnPictureRight;
            _overlay.LostMouseCapture += (s, e) => CommitPendingDrag();
            var view = new Viewbox { Child = _pictureGrid, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, MaxHeight = 560, HorizontalAlignment = HorizontalAlignment.Left };
            _pictureCard.Child = view;
            _pictureCard.BorderThickness = new Thickness(1);
            _pictureCard.CornerRadius = new CornerRadius(6);
            _pictureCard.Padding = new Thickness(1);
            _pictureCard.HorizontalAlignment = HorizontalAlignment.Left;
            _pictureCard.SetResourceReference(Border.BorderBrushProperty, "Nc.Line");
            _pictureCard.SetResourceReference(Border.BackgroundProperty, "Nc.Canvas");
            stack.Children.Add(_pictureCard);

            var none = new TextBlock { Text = "This step has no picture. Paste one, open a file, or capture while \"Add captures as steps\" is on and drag the new step here.", Style = (Style)Application.Current.Resources["Nc.Muted"], Margin = new Thickness(0, 0, 0, 8) };
            _noPicture.Children.Add(none);
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(SmallButton("Paste picture", "Use the picture on the clipboard", () => ReplaceFromClipboard()));
            row.Children.Add(SmallButton("Open picture", "Use a picture file", ReplaceFromFile));
            _noPicture.Children.Add(row);
            var outer = new StackPanel();
            outer.Children.Add(stack);
            outer.Children.Add(_noPicture);
            _pictureStack = stack;
            return outer;
        }

        private StackPanel _pictureStack;

        // ===================== steps list =====================

        private void RebuildRows()
        {
            _rows.Children.Clear();
            _rowOf.Clear();
            for (int i = 0; i < Guide.Steps.Count; i++)
            {
                var row = BuildRow(Guide.Steps[i], i + 1);
                _rowOf[Guide.Steps[i]] = row;
                _rows.Children.Add(row);
            }
            HighlightSelection();
            _empty.Visibility = Guide.Steps.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            ((UIElement)_detail.Children[0]).Visibility = Guide.Steps.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            UpdateStatus();
        }

        private Border BuildRow(GuideStep step, int number)
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(32) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(76) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var badge = new Border { Width = 24, Height = 24, CornerRadius = new CornerRadius(12), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left };
            badge.SetResourceReference(Border.BackgroundProperty, "Nc.Accent");
            var num = new TextBlock { Text = number.ToString(), FontWeight = FontWeights.Bold, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            num.SetResourceReference(TextBlock.ForegroundProperty, "Nc.OnAccent");
            badge.Child = num;
            g.Children.Add(badge);

            var thumbHost = new Border { Width = 68, Height = 42, CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1), ClipToBounds = true, VerticalAlignment = VerticalAlignment.Center };
            thumbHost.SetResourceReference(Border.BorderBrushProperty, "Nc.Line");
            thumbHost.SetResourceReference(Border.BackgroundProperty, "Nc.Canvas");
            var thumb = Thumb(step);
            if (thumb != null) thumbHost.Child = new Image { Source = thumb, Stretch = Stretch.UniformToFill };
            else
            {
                var t = new TextBlock { Text = "Text", FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                t.SetResourceReference(TextBlock.ForegroundProperty, "Nc.TextMuted");
                thumbHost.Child = t;
            }
            Grid.SetColumn(thumbHost, 1);
            g.Children.Add(thumbHost);

            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0) };
            var title = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = FontWeights.SemiBold };
            var sub = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 11.5 };
            sub.SetResourceReference(TextBlock.ForegroundProperty, "Nc.TextMuted");
            text.Children.Add(title);
            text.Children.Add(sub);
            Grid.SetColumn(text, 2);
            g.Children.Add(text);

            var row = new Border { Child = g, Padding = new Thickness(6), Margin = new Thickness(0, 0, 0, 4), CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), Focusable = true, Tag = step, Cursor = Cursors.Hand };
            row.FocusVisualStyle = (Style)Application.Current.Resources["Nc.Focus"];
            KeyboardNavigation.SetIsTabStop(row, true);
            row.MouseLeftButtonDown += (s, e) => { Select(step); row.Focus(); _dragFrom = e.GetPosition(this); _dragStep = step; };
            row.MouseMove += (s, e) =>
            {
                if (e.LeftButton != MouseButtonState.Pressed || _dragStep != step) return;
                var d = e.GetPosition(this) - _dragFrom;
                if (Math.Abs(d.Y) < SystemParameters.MinimumVerticalDragDistance && Math.Abs(d.X) < SystemParameters.MinimumHorizontalDragDistance) return;
                _dragStep = null;
                DragDrop.DoDragDrop(row, new DataObject(typeof(GuideStep).FullName, step), DragDropEffects.Move);
            };
            row.MouseLeftButtonUp += (s, e) => _dragStep = null;
            SetRowText(row, step, number);
            return row;
        }

        private void SetRowText(Border row, GuideStep step, int number)
        {
            var g = (Grid)row.Child;
            var text = (StackPanel)g.Children[2];
            var title = (TextBlock)text.Children[0];
            var sub = (TextBlock)text.Children[1];
            title.Text = string.IsNullOrWhiteSpace(step.Title) ? "Step " + number : step.Title.Trim();
            var parts = new List<string>();
            if (step.EngineerOnly) parts.Add("Engineer only");
            if (!string.IsNullOrWhiteSpace(step.Command)) parts.Add("Command");
            if (!string.IsNullOrWhiteSpace(step.Source)) parts.Add(step.Source.Trim());
            sub.Text = parts.Count == 0 ? (step.HasImage ? "Picture" : "Text only") : string.Join(" · ", parts);
            AutomationProperties.SetName(row, "Step " + number + ": " + title.Text);
        }

        private void RefreshRowText(GuideStep step)
        {
            if (_rowOf.TryGetValue(step, out var row)) SetRowText(row, step, Guide.Steps.IndexOf(step) + 1);
            if (step == _selected) _stepHeading.Text = "Step " + (Guide.Steps.IndexOf(step) + 1) + (step.EngineerOnly ? "  (engineer only)" : "");
        }

        private void HighlightSelection()
        {
            foreach (var kv in _rowOf)
            {
                bool sel = kv.Key == _selected;
                kv.Value.SetResourceReference(Border.BackgroundProperty, sel ? "Nc.AccentSoft" : "Nc.Panel");
                kv.Value.SetResourceReference(Border.BorderBrushProperty, sel ? "Nc.AccentText" : "Nc.Panel");
            }
        }

        private BitmapSource Thumb(GuideStep step)
        {
            if (!step.HasImage) return null;
            string path = Store.ImagePath(Guide, step);
            if (path == null || !File.Exists(path)) return null;
            string key = path + "|" + File.GetLastWriteTimeUtc(path).Ticks;
            if (_thumbs.TryGetValue(key, out var cached)) return cached;
            var full = Store.LoadImage(Guide, step);
            if (full == null) return null;
            double scale = Math.Min(1.0, 84.0 / Math.Max(1, full.PixelHeight));
            var small = scale < 1 ? (BitmapSource)new TransformedBitmap(full, new ScaleTransform(scale, scale)) : full;
            var thumb = new WriteableBitmap(small);  // keeps only the small copy
            thumb.Freeze();
            _thumbs[key] = thumb;
            return thumb;
        }

        public void Select(GuideStep step)
        {
            CommitPendingDrag();
            _selected = step;
            HighlightSelection();
            _loading = true;
            try
            {
                bool has = step != null;
                _detailBody.IsEnabled = has;
                _stepTitle.Text = step?.Title ?? "";
                _stepText.Text = step?.Text ?? "";
                _command.Text = step?.Command ?? "";
                _commandEngineer.IsChecked = step?.CommandEngineerOnly ?? true;
                _note.Text = step?.EngineerNote ?? "";
                _engineerOnly.IsChecked = step?.EngineerOnly ?? false;
                _stepHeading.Text = has ? "Step " + (Guide.Steps.IndexOf(step) + 1) + (step.EngineerOnly ? "  (engineer only)" : "") : "";
                LoadPicture();
            }
            finally { _loading = false; }
            if (step != null && _rowOf.TryGetValue(step, out var row)) row.BringIntoView();
        }

        private void LoadPicture()
        {
            CommitPendingDrag();
            SelectMark(null, null);
            _currentImage = _selected != null ? Store.LoadImage(Guide, _selected) : null;
            bool has = _currentImage != null;
            _pictureStack.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
            _noPicture.Visibility = has || _selected == null ? Visibility.Collapsed : Visibility.Visible;
            _redactButton.Visibility = EditorExtensions.SmartRedact != null ? Visibility.Visible : Visibility.Collapsed;
            if (!has) { _picture.Source = null; _marks.Source = null; return; }
            _picture.Source = _currentImage;
            _pictureGrid.Width = _currentImage.PixelWidth;
            _pictureGrid.Height = _currentImage.PixelHeight;
            _overlay.Width = _currentImage.PixelWidth;
            _overlay.Height = _currentImage.PixelHeight;
            RefreshMarks();
        }

        private void RefreshMarks(bool markerMoved = false)
        {
            if (_currentImage == null || _selected == null) { _marks.Source = null; return; }
            int w = _currentImage.PixelWidth, h = _currentImage.PixelHeight;
            if (!markerMoved || _hiddenDrawing == null)
            {
                _hiddenDrawing = new DrawingGroup();
                using (var covers = _hiddenDrawing.Open()) GuideRender.DrawHidden(covers, _selected, _currentImage);
                _hiddenDrawing.Freeze();
            }
            var group = new DrawingGroup();
            using (var dc = group.Open())
            {
                dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h)); // keeps the drawing the picture's size
                dc.PushClip(new RectangleGeometry(new Rect(0, 0, w, h)));
                dc.DrawDrawing(_hiddenDrawing);
                GuideRender.DrawMarkers(dc, _selected, Guide.Steps.IndexOf(_selected) + 1, w, h);
                dc.Pop();
            }
            group.Freeze();
            _marks.Source = new DrawingImage(group);
            UpdateMarkFocus();
        }

        // ===================== editing =====================

        private void Edit(Action<GuideStep> change)
        {
            if (_loading || _selected == null) return;
            change(_selected);
            Changed();
        }

        private void Changed()
        {
            _saveTimer.Stop();
            _saveTimer.Start();
            _status.Text = "Saving…";
        }

        /// <summary>Writes guide.json now (also on close). Errors are shown in the status bar and logged.</summary>
        public void SaveNow()
        {
            _saveTimer.Stop();
            try { Store.Save(Guide); UpdateStatus("Saved"); }
            catch (Exception ex) { Log.Error("Guide save failed", ex); _status.Text = "Couldn't save the guide: " + ex.Message; }
        }

        private void UpdateStatus(string prefix = null)
        {
            int n = Guide.Steps.Count;
            string text = (prefix != null ? prefix + ". " : "") + (n == 1 ? "1 step" : n + " steps");
            if (Collecting) text += ". New captures are added as steps";
            _status.Text = text;
        }

        private void ShowStatus(string text, string openPath = null, string folder = null)
        {
            _status.Text = text;
            _statusLinks.Children.Clear();
            if (openPath != null) _statusLinks.Children.Add(LinkButton("Open", () => ShellOpen(openPath)));
            if (folder != null) _statusLinks.Children.Add(LinkButton("Show in folder", () => ShellOpen("explorer.exe", "/select,\"" + (openPath ?? folder) + "\"")));
        }

        private static Button LinkButton(string text, Action a)
        {
            var b = new Button { Content = text, Style = (Style)Application.Current.Resources["Nc.Link"], MinWidth = 0, MinHeight = 24, Margin = new Thickness(8, 0, 0, 0) };
            b.Click += (s, e) => a();
            return b;
        }

        private void ShellOpen(string file, string args = null)
        {
            try { Process.Start(new ProcessStartInfo(file) { Arguments = args ?? "", UseShellExecute = true }); }
            catch (Exception ex) { NcDialog.Error(this, "Couldn't open it", file, ex); }
        }

        /// <summary>
        /// Adds a picture as the next step, with an optional click marker. Captures go to the end, the order they
        /// happened in; in a guide started from a template they first fill the template's steps that have no picture
        /// yet, in order (never one before a step that already has its picture).
        /// </summary>
        public GuideStep AddCapture(BitmapSource image, Point? click, string source)
        {
            var step = NextTemplateStep();
            bool filled = step != null;
            if (!filled) step = new GuideStep();
            step.Source = source ?? "";
            step.Markers.Clear();
            step.Hidden.Clear();
            Store.SetImage(Guide, step, image);
            if (click.HasValue) step.Markers.Add(Guide.NewMarker(click.Value.X, click.Value.Y));
            if (!filled) Guide.Steps.Add(step);
            RebuildRows();
            Select(step);
            SaveNow();
            int number = Guide.Steps.IndexOf(step) + 1;
            ShowStatus(filled ? "Picture added to step " + number + ", " + StepName(step) : "Step " + number + " added" + (Collecting ? ". New captures are added as steps" : ""));
            return step;
        }

        /// <summary>Adds steps the guide recorder wrote (pictures copied in, markers in picture pixels) after the last step.</summary>
        public void AddRecordedSteps(IList<RecordedStep> steps)
        {
            if (steps == null || steps.Count == 0) return;
            int first = Guide.Steps.Count;
            foreach (var rs in steps) GuideRecordingSession.Attach(Store, Guide, rs);
            RebuildRows();
            Select(Guide.Steps[first]);
            SaveNow();
            ShowStatus(steps.Count == 1 ? "1 recorded step added as step " + (first + 1) : steps.Count + " recorded steps added as steps " + (first + 1) + " to " + Guide.Steps.Count);
        }

        /// <summary>The template step the next capture fills: the first one without a picture after the last one with a picture. Null outside templates.</summary>
        internal GuideStep NextTemplateStep()
        {
            if (string.IsNullOrEmpty(Guide.FromTemplate)) return null;
            int last = Guide.Steps.FindLastIndex(x => x.HasImage);
            return Guide.Steps.Skip(last + 1).FirstOrDefault(x => !x.HasImage);
        }

        private static string StepName(GuideStep s) => string.IsNullOrWhiteSpace(s.Title) ? "untitled" : "\"" + s.Title.Trim() + "\"";

        public GuideStep AddTextStep()
        {
            var step = new GuideStep();
            int at = _selected != null ? Guide.Steps.IndexOf(_selected) + 1 : Guide.Steps.Count;
            Guide.Steps.Insert(at, step);
            RebuildRows();
            Select(step);
            SaveNow();
            _stepTitle.Focus();
            return step;
        }

        public void MoveSelected(int delta)
        {
            if (_selected == null) return;
            int from = Guide.Steps.IndexOf(_selected);
            MoveStep(from, from + delta);
        }

        public void MoveStep(int from, int to)
        {
            if (from < 0 || from >= Guide.Steps.Count) return;
            to = Math.Max(0, Math.Min(Guide.Steps.Count - 1, to));
            if (from == to) return;
            var step = Guide.Steps[from];
            Guide.MoveStep(from, to);
            RebuildRows();
            Select(step);
            if (_rowOf.TryGetValue(step, out var row)) row.Focus();
            SaveNow();
        }

        public GuideStep DuplicateSelected()
        {
            if (_selected == null) return null;
            try
            {
                var copy = Store.Duplicate(Guide, _selected);
                RebuildRows();
                Select(copy);
                SaveNow();
                return copy;
            }
            catch (Exception ex) { NcDialog.Error(this, "Couldn't copy the step", "The picture file couldn't be copied.", ex); return null; }
        }

        public void DeleteSelected(bool ask)
        {
            if (_selected == null) return;
            int i = Guide.Steps.IndexOf(_selected);
            if (ask && NcDialog.Ask(this, "Delete step " + (i + 1) + "?", "The step and its picture are removed from this guide.", null, "Delete", "Cancel", true, DialogKind.Confirm) != true) return;
            Store.DeleteStep(Guide, _selected);
            RebuildRows();
            Select(Guide.Steps.Count == 0 ? null : Guide.Steps[Math.Min(i, Guide.Steps.Count - 1)]);
            SaveNow();
        }

        private void OnListKey(object sender, KeyEventArgs e)
        {
            if (Keyboard.FocusedElement is TextBox) return;
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            bool alt = (Keyboard.Modifiers & ModifierKeys.Alt) != 0;
            int i = SelectedIndex;
            if (key == Key.Up && alt) { MoveSelected(-1); e.Handled = true; }
            else if (key == Key.Down && alt) { MoveSelected(1); e.Handled = true; }
            else if (key == Key.Up && i > 0) { Select(Guide.Steps[i - 1]); _rowOf[_selected].Focus(); e.Handled = true; }
            else if (key == Key.Down && i >= 0 && i < Guide.Steps.Count - 1) { Select(Guide.Steps[i + 1]); _rowOf[_selected].Focus(); e.Handled = true; }
            else if (key == Key.Delete) { DeleteSelected(ask: true); e.Handled = true; }
        }

        private void OnWindowKey(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.D && (Keyboard.Modifiers & ModifierKeys.Control) != 0 && !(Keyboard.FocusedElement is TextBox)) { DuplicateSelected(); e.Handled = true; }
            else if (e.Key == Key.Escape && (_markTool.IsChecked == true || _hideTool.IsChecked == true)) { _markTool.IsChecked = _hideTool.IsChecked = false; UpdateCursor(); e.Handled = true; }
        }

        private void OnRowDragOver(object sender, DragEventArgs e)
        {
            e.Effects = e.Data.GetDataPresent(typeof(GuideStep).FullName) ? DragDropEffects.Move : DragDropEffects.None;
            e.Handled = true;
        }

        private void OnRowDrop(object sender, DragEventArgs e)
        {
            if (!(e.Data.GetData(typeof(GuideStep).FullName) is GuideStep step)) return;
            int from = Guide.Steps.IndexOf(step);
            if (from < 0) return;
            int to = Guide.Steps.Count - 1;
            for (int i = 0; i < _rows.Children.Count; i++)
            {
                var row = (FrameworkElement)_rows.Children[i];
                var p = e.GetPosition(row);
                if (p.Y < row.ActualHeight / 2) { to = i > from ? i - 1 : i; break; }
            }
            MoveStep(from, to);
            e.Handled = true;
        }

        private void CommitPendingDrag()
        {
            _dragStart = null;
            _movingMarker = null;
            _dragBox.Visibility = Visibility.Collapsed;
            if (_overlay.IsMouseCaptured) _overlay.ReleaseMouseCapture();
        }

        // ===================== picture marks =====================

        private void UpdateCursor() => _overlay.Cursor = _markTool.IsChecked == true || _hideTool.IsChecked == true ? Cursors.Cross : Cursors.Arrow;

        private void OnPictureDown(object sender, MouseButtonEventArgs e)
        {
            if (_selected == null || _currentImage == null) return;
            var p = e.GetPosition(_overlay);
            var marker = MarkerAt(p);
            if (marker != null && _hideTool.IsChecked != true)
            {
                SelectMark(marker, null);
                _grabOffset = p - new Point(marker.X, marker.Y);
                if (_overlay.CaptureMouse()) _movingMarker = marker;
                e.Handled = true;
            }
            else if (_markTool.IsChecked == true)
            {
                SetMarker(p, add: (Keyboard.Modifiers & ModifierKeys.Shift) != 0);
                e.Handled = true;
            }
            else if (_hideTool.IsChecked == true)
            {
                _dragStart = p;
                _overlay.CaptureMouse();
                Canvas.SetLeft(_dragBox, p.X); Canvas.SetTop(_dragBox, p.Y);
                _dragBox.Width = _dragBox.Height = 0;
                _dragBox.StrokeThickness = Math.Max(2, _currentImage.PixelWidth / 400.0);
                _dragBox.Visibility = Visibility.Visible;
                e.Handled = true;
            }
            else SelectMark(null, BoxAt(p));
        }

        private void OnPictureMove(object sender, MouseEventArgs e)
        {
            var p = e.GetPosition(_overlay);
            if (_movingMarker != null)
            {
                MoveMarker(_movingMarker, p - _grabOffset);
                e.Handled = true;
                return;
            }
            if (_hideTool.IsChecked != true && MarkerAt(p) != null) _overlay.Cursor = Cursors.SizeAll;
            else UpdateCursor();
            if (_dragStart == null) return;
            var r = new Rect(_dragStart.Value, p);
            Canvas.SetLeft(_dragBox, r.X); Canvas.SetTop(_dragBox, r.Y);
            _dragBox.Width = r.Width; _dragBox.Height = r.Height;
        }

        private void OnPictureUp(object sender, MouseButtonEventArgs e)
        {
            if (_movingMarker != null)
            {
                MoveMarker(_movingMarker, e.GetPosition(_overlay) - _grabOffset);
                CommitPendingDrag();
                e.Handled = true;
                return;
            }
            if (_dragStart == null) return;
            var r = new Rect(_dragStart.Value, e.GetPosition(_overlay));
            CommitPendingDrag();
            if (r.Width >= 4 && r.Height >= 4) HideArea(r);
        }

        private void OnPictureRight(object sender, MouseButtonEventArgs e)
        {
            if (_selected == null || _currentImage == null) return;
            var p = e.GetPosition(_overlay);
            var m = MarkerAt(p);
            if (m != null) { Edit(st => { st.Markers.Remove(m); SelectMark(null, null); RefreshMarks(); }); e.Handled = true; return; }
            var b = BoxAt(p);
            if (b != null) { Edit(st => { st.Hidden.Remove(b); SelectMark(null, null); RefreshMarks(); }); e.Handled = true; }
        }

        /// <summary>Puts the step's click marker at a picture point (or adds another one).</summary>
        public void SetMarker(Point p, bool add)
        {
            Edit(st =>
            {
                if (!add) st.Markers.Clear();
                var m = Guide.NewMarker(Math.Round(p.X, 1), Math.Round(p.Y, 1));
                st.Markers.Add(m);
                SelectMark(m, null);
                RefreshMarks();
            });
        }

        public void HideArea(Rect r)
        {
            if (_currentImage != null) r.Intersect(new Rect(0, 0, _currentImage.PixelWidth, _currentImage.PixelHeight));
            if (r.IsEmpty || r.Width <= 0 || r.Height <= 0) return;
            var box = Guide.NewHiddenArea(r);
            Edit(st => { st.Hidden.Add(box); SelectMark(null, box); RefreshMarks(); });
        }

        /// <summary>Runs smart redact (Windows OCR) over the pictures of the given steps and hides what it finds.</summary>
        public async Task<int> AutoRedactAsync(IEnumerable<GuideStep> steps)
        {
            var find = EditorExtensions.SmartRedact;
            if (find == null) { ShowStatus("Finding client details needs Windows 10 or later with text recognition"); return 0; }
            int total = 0;
            foreach (var step in steps.Where(s => s != null && s.HasImage).ToList())
            {
                var img = Store.LoadImage(Guide, step);
                if (img == null) continue;
                _status.Text = "Looking for client details in step " + (Guide.Steps.IndexOf(step) + 1) + "…";
                IList<Rect> rects;
                try { rects = await find(img); }
                catch (Exception ex) { Log.Error("Guide smart redact failed", ex); ShowStatus("Couldn't scan the picture: " + ex.Message); continue; }
                var bounds = new Rect(0, 0, img.PixelWidth, img.PixelHeight);
                foreach (var r0 in rects ?? new List<Rect>())
                {
                    var r = r0; r.Inflate(2, 2); r.Intersect(bounds);
                    if (r.IsEmpty || r.Width < 1 || r.Height < 1) continue;
                    if (step.Hidden.Any(h => Math.Abs(h.X - r.X) < 1 && Math.Abs(h.Y - r.Y) < 1 && Math.Abs(h.Width - r.Width) < 1)) continue;
                    step.Hidden.Add(Guide.NewHiddenArea(r));
                    total++;
                }
            }
            if (!IsLoaded) return total;
            RefreshMarks();
            SaveNow();
            ShowStatus(total == 0 ? "No client details were found" : total == 1 ? "1 area hidden" : total + " areas hidden");
            return total;
        }

        private void OpenInEditor()
        {
            if (_selected == null || _currentImage == null) return;
            string path = Store.ImagePath(Guide, _selected);
            try
            {
                var editor = new EditorWindow(_currentImage, path, Guide.DisplayTitle + " - step " + (Guide.Steps.IndexOf(_selected) + 1), _settings, _saveSettings);
                editor.Show();
                editor.Activate();
                ShowStatus("Save in the editor (Ctrl+S) to update the step's picture. Click markers and hidden areas stay on top");
            }
            catch (Exception ex) { NcDialog.Error(this, "Couldn't open the editor", "The details below are also in the log.", ex); }
        }

        /// <summary>The editor saved a file: when it is one of this guide's step pictures, show the new picture.</summary>
        public void ImageFileChanged(string path)
        {
            var step = Guide.Steps.FirstOrDefault(s => s.HasImage && string.Equals(Store.ImagePath(Guide, s), path, StringComparison.OrdinalIgnoreCase));
            if (step == null) return;
            if (_rowOf.TryGetValue(step, out var row))
            {
                int i = _rows.Children.IndexOf(row);
                var fresh = BuildRow(step, i + 1);
                _rows.Children.RemoveAt(i);
                _rows.Children.Insert(i, fresh);
                _rowOf[step] = fresh;
                HighlightSelection();
            }
            if (step == _selected) LoadPicture();
            ShowStatus("Step " + (Guide.Steps.IndexOf(step) + 1) + " picture updated from the editor");
        }

        public bool ReplaceFromClipboard(bool askIfEmpty = true)
        {
            if (_selected == null) return false;
            BitmapSource img = null;
            try { if (Clipboard.ContainsImage()) img = Clipboard.GetImage(); } catch (Exception ex) { Log.Warn("Clipboard picture: " + ex.Message); }
            if (img == null) { if (askIfEmpty) ShowStatus("The clipboard has no picture"); else ReplaceFromFile(); return false; }
            SetPicture(img);
            return true;
        }

        private void ReplaceFromFile()
        {
            if (_selected == null) return;
            var dlg = new Microsoft.Win32.OpenFileDialog { Title = "Picture for this step", Filter = "Pictures|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff|All files|*.*" };
            if (dlg.ShowDialog(this) != true) return;
            try
            {
                var img = new BitmapImage();
                img.BeginInit();
                img.CacheOption = BitmapCacheOption.OnLoad;
                img.UriSource = new Uri(dlg.FileName);
                img.EndInit();
                img.Freeze();
                SetPicture(img);
            }
            catch (Exception ex) { NcDialog.Error(this, "Couldn't open the picture", dlg.FileName, ex); }
        }

        /// <summary>Replaces the selected step's picture (markers and hidden areas no longer match, so they are cleared).</summary>
        public void SetPicture(BitmapSource img)
        {
            if (_selected == null || img == null) return;
            var step = _selected;
            step.Markers.Clear();
            step.Hidden.Clear();
            Store.SetImage(Guide, step, img);
            ImageFileChanged(Store.ImagePath(Guide, step));
            SaveNow();
        }

        private void RemovePicture()
        {
            if (_selected == null || !_selected.HasImage) return;
            if (NcDialog.Ask(this, "Remove this step's picture?", "The step keeps its title, instructions and command.", null, "Remove", "Cancel", true, DialogKind.Confirm) != true) return;
            Store.RemoveImage(Guide, _selected);
            var step = _selected;
            RebuildRows();
            Select(step);
            SaveNow();
        }

        // ===================== steps mode =====================

        /// <summary>Called by <see cref="GuideSession"/> when this window starts or stops taking captures.</summary>
        public void CollectingChanged()
        {
            bool on = Collecting;
            _collect.IsChecked = on;
            _collectText.Text = on ? "Adding captures as steps" : "Add captures as steps";
            _collectDot.SetResourceReference(Shape.FillProperty, on ? "Nc.AccentText" : "Nc.Line");
            UpdateStatus();
        }

        private void CaptureStep()
        {
            if (_capture == null) return;
            GuideSession.SetCollector(this, true);
            WindowState = WindowState.Minimized;
            var started = DateTime.Now;
            bool sawCapture = false;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
            timer.Tick += (s, e) =>
            {
                bool busy = _isCapturing();
                sawCapture |= busy;
                if (busy || (!sawCapture && (DateTime.Now - started).TotalSeconds < 2)) return;
                timer.Stop();
                WindowState = WindowState.Normal;
                Activate();
            };
            Dispatcher.BeginInvoke(new Action(() => { _capture(); timer.Start(); }), DispatcherPriority.ApplicationIdle);
        }

        // ===================== export, templates =====================

        private void ShowExportMenu(UIElement anchor)
        {
            var m = new PopupMenu(anchor);
            m.Header(Variant == GuideVariant.ClientFacing ? "Client-facing version" : "Engineering version");
            m.Item("PDF document (.pdf)", () => ExportWithDialog(ExportFormat.Pdf));
            m.Item("Word document (.docx)", () => ExportWithDialog(ExportFormat.Word));
            m.Item("Interactive checklist (.html)", () => ExportWithDialog(ExportFormat.Html));
            m.Item("Markdown with pictures (.md)", () => ExportWithDialog(ExportFormat.Markdown));
            m.Show();
        }

        private void ShowMoreMenu(UIElement anchor)
        {
            var m = new PopupMenu(anchor);
            m.Item("Guide branding", EditBranding);
            m.Item("Save as template…", SaveAsTemplate);
            if (EditorExtensions.SmartRedact != null) m.Item("Hide client details in every picture", async () => await AutoRedactAsync(Guide.Steps));
            m.Item("Replace client details in text with placeholders", SanitizeText);
            m.Separator();
            m.Item("All guides and templates", GuideHost.ShowHome);
            m.Item("Open this guide's folder", () => ShellOpen(Store.FolderFor(Guide)));
            m.Separator();
            m.Item("Delete this guide…", DeleteGuide);
            m.Show();
        }

        private static string SafeFileName(string name)
        {
            var bad = System.IO.Path.GetInvalidFileNameChars();
            var s = new string((name ?? "").Select(c => bad.Contains(c) ? ' ' : c).ToArray()).Trim();
            return string.IsNullOrWhiteSpace(s) ? "Guide" : s;
        }

        private void ExportWithDialog(ExportFormat format)
        {
            SaveNow();
            var v = Variant;
            string ext = format == ExportFormat.Word ? ".docx" : format == ExportFormat.Html ? ".html" : format == ExportFormat.Pdf ? ".pdf" : ".md";
            string filter = format == ExportFormat.Word ? "Word document (*.docx)|*.docx" : format == ExportFormat.Html ? "Web page checklist (*.html)|*.html"
                : format == ExportFormat.Pdf ? "PDF document (*.pdf)|*.pdf" : "Markdown (*.md)|*.md";
            string folder = !string.IsNullOrWhiteSpace(_settings.GuideExportFolder) && Directory.Exists(_settings.GuideExportFolder)
                ? _settings.GuideExportFolder : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Title = "Export guide",
                Filter = filter,
                FileName = SafeFileName(Guide.DisplayTitle) + (v == GuideVariant.ClientFacing ? " (client)" : "") + ext,
                InitialDirectory = folder,
                AddExtension = true,
            };
            if (dlg.ShowDialog(this) != true) return;
            try
            {
                Mouse.OverrideCursor = Cursors.Wait;
                Export(format, v, dlg.FileName);
                _settings.GuideExportFolder = System.IO.Path.GetDirectoryName(dlg.FileName);
                _saveSettings();
                ShowStatus("Exported " + System.IO.Path.GetFileName(dlg.FileName), dlg.FileName, System.IO.Path.GetDirectoryName(dlg.FileName));
            }
            catch (Exception ex)
            {
                Log.Error("Guide export failed", ex);
                NcDialog.Error(this, "Couldn't export the guide", "Check the folder exists and the file isn't open in another program.", ex);
            }
            finally { Mouse.OverrideCursor = null; }
        }

        /// <summary>Writes the export with no dialog (also used by the self-test).</summary>
        public void Export(ExportFormat format, GuideVariant v, string path)
        {
            var steps = GuideExport.Prepare(Guide, Store, v);
            switch (format)
            {
                case ExportFormat.Word: GuideExport.WriteDocx(Guide, v, steps, path); break;
                case ExportFormat.Html: GuideExport.WriteHtml(Guide, v, steps, path); break;
                case ExportFormat.Pdf: GuidePdf.Write(Guide, v, steps, path); break;
                default: GuideExport.WriteMarkdown(Guide, v, steps, path); break;
            }
        }

        private void SaveAsTemplate()
        {
            SaveNow();
            var d = new TemplateDialog(Guide.DisplayTitle) { Owner = this };
            if (d.ShowDialog() != true) return;
            try
            {
                var t = Store.Copy(Guide, asTemplate: true, keepImages: d.KeepPictures, title: d.TemplateName);
                int replaced = d.Sanitize ? GuideSanitizer.Sanitize(t) : 0;
                Store.Save(t);
                ShowStatus("Saved the template \"" + t.DisplayTitle + "\"" + (d.Sanitize ? (replaced == 1 ? ". 1 client detail replaced with a placeholder" : ". " + replaced + " client details replaced with placeholders") : ""));
            }
            catch (Exception ex) { NcDialog.Error(this, "Couldn't save the template", "The details below are also in the log.", ex); }
        }

        private void SanitizeText()
        {
            int n = GuideSanitizer.Sanitize(Guide);
            var step = _selected;
            _loading = true; _title.Text = Guide.Title; _summary.Text = Guide.Summary; _loading = false;
            ShowBrand();
            RebuildRows();
            Select(step);
            SaveNow();
            ShowStatus(n == 0 ? "No client details were found in the text" : n == 1 ? "1 client detail replaced with a placeholder" : n + " client details replaced with placeholders");
        }

        private void DeleteGuide()
        {
            if (NcDialog.Ask(this, "Delete this guide?", "\"" + Guide.DisplayTitle + "\" and its pictures are deleted. Files you exported stay where they are.", null, "Delete", "Cancel", true, DialogKind.Confirm) != true) return;
            try
            {
                _saveTimer.Stop();
                if (Collecting) GuideSession.SetCollector(this, false);
                Store.Delete(Guide);
                _deleted = true;
                Close();
            }
            catch (Exception ex) { NcDialog.Error(this, "Couldn't delete the guide", Store.FolderFor(Guide), ex); }
        }

        private bool _deleted;
        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            if (_deleted) { _saveTimer.Stop(); WindowPlacementHelper.Save(this, _settings, "Guide"); return; }
            base.OnClosing(e);
        }
    }

    /// <summary>Save as template: a name, keep the pictures or not, and whether to swap client details for placeholders.</summary>
    internal sealed class TemplateDialog : Window
    {
        private readonly TextBox _name = new TextBox();
        private readonly CheckBox _pictures = new CheckBox { Content = "Keep the pictures", IsChecked = false, Margin = new Thickness(0, 12, 0, 0) };
        private readonly CheckBox _sanitize = new CheckBox { Content = "Replace client details in the text with placeholders (emails, IP and MAC addresses, keys...)", IsChecked = true, Margin = new Thickness(0, 8, 0, 0) };

        public string TemplateName => string.IsNullOrWhiteSpace(_name.Text) ? "Untitled template" : _name.Text.Trim();
        public bool KeepPictures => _pictures.IsChecked == true;
        public bool Sanitize => _sanitize.IsChecked == true;

        public TemplateDialog(string name)
        {
            Title = "Save as template";
            Style = (Style)Application.Current.Resources["NcWindow"];
            Icon = AppIcons.WindowIcon;
            Width = 480; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            var p = new StackPanel { Margin = new Thickness(20) };
            p.Children.Add(new TextBlock { Text = "Save as template", Style = (Style)Application.Current.Resources["Nc.Heading"] });
            p.Children.Add(new TextBlock { Text = "A template keeps each step's title, instructions, command and notes so you can start the next guide from it.", Style = (Style)Application.Current.Resources["Nc.Muted"], Margin = new Thickness(0, 6, 0, 12) });
            p.Children.Add(new TextBlock { Text = "Template name", Style = (Style)Application.Current.Resources["Nc.Label"], Margin = new Thickness(0, 0, 0, 4) });
            _name.Text = name + " template";
            AutomationProperties.SetName(_name, "Template name");
            p.Children.Add(_name);
            _sanitize.Content = new TextBlock { Text = (string)_sanitize.Content, TextWrapping = TextWrapping.Wrap };
            p.Children.Add(_pictures);
            p.Children.Add(_sanitize);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
            var ok = new Button { Content = "Save template", IsDefault = true, Style = (Style)Application.Current.Resources["Nc.Primary"] };
            ok.Click += (s, e) => DialogResult = true;
            var cancel = new Button { Content = "Cancel", IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
            buttons.Children.Add(ok);
            buttons.Children.Add(cancel);
            p.Children.Add(buttons);
            Content = p;
            Loaded += (s, e) => { ThemeManager.ApplyTitleBar(this); _name.Focus(); _name.SelectAll(); };
        }
    }
}
