using System;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using NoCap.Themes;
using NoCap.Ui;

namespace NoCap.Text
{
    /// <summary>Editable OCR preview with a plain text mode and local font estimates.</summary>
    internal sealed class GrabTextWindow : Window
    {
        private readonly AppSettings _settings;
        private readonly Action _saveSettings;
        private readonly RichTextBox _box;
        private readonly TextBlock _status;
        private readonly CheckBox _lineBreaks, _useFont;
        private readonly ComboBox _fonts;
        private readonly TextBox _size;
        private readonly DockPanel _format;
        private FontMatch[] _matches;
        private FontMatch _chosen;
        private string _separate, _joined;

        internal bool MatchFont { get => _useFont.IsChecked == true; set => _useFont.IsChecked = value; }
        internal int FontChoice { get => _fonts.SelectedIndex; set => _fonts.SelectedIndex = value; }
        internal double PointSize { get => (_chosen?.Pixels ?? 0) * 0.75; set { _size.Text = value.ToString(CultureInfo.CurrentCulture); CommitSize(); } }
        public bool KeepLineBreaks { get => _lineBreaks.IsChecked == true; set => _lineBreaks.IsChecked = value; }

        public string CurrentText
        {
            get
            {
                // WPF includes a paragraph terminator, even in an empty document. Keep user-entered trailing lines.
                string text = new TextRange(_box.Document.ContentStart, _box.Document.ContentEnd).Text;
                return text.EndsWith("\r\n", StringComparison.Ordinal) ? text.Substring(0, text.Length - 2) : text;
            }
        }

        public GrabTextWindow(OcrResult result, AppSettings settings, Action saveSettings, System.Drawing.Rectangle region, bool copied, FontMatch match = null, Task<FontMatch> estimate = null)
        {
            result = result ?? new OcrResult();
            _settings = settings;
            _saveSettings = saveSettings;
            _separate = result.ToText(true);
            _joined = result.ToText(false);
            bool pending = match == null && estimate != null && !settings.GrabTextMatchFont;
            Title = "Grabbed text";
            Style = (Style)Application.Current.Resources["NcWindow"];
            Icon = AppIcons.WindowIcon;
            Width = 440; Height = 332; MinWidth = 320; MinHeight = 300;
            ResizeMode = ResizeMode.CanResizeWithGrip;
            Topmost = true;
            ShowInTaskbar = true;
            var saved = settings.GetWindow("GrabText");
            if (saved != null && saved.Width >= 320 && saved.Height >= 200) { Width = saved.Width; Height = Math.Max(MinHeight, saved.Height); }

            var root = new DockPanel { Margin = new Thickness(14) };
            _status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) };
            AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
            DockPanel.SetDock(_status, Dock.Top);
            root.Children.Add(_status);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
            var copy = new Button { Content = Icons.WithText(Icons.Copy, "Copy"), Style = (Style)Application.Current.Resources["Nc.Primary"], ToolTip = "Copy the text (Ctrl+Enter copies and closes)" };
            copy.Click += async (s, e) => await CopyAsync();
            var close = new Button { Content = "Close", Margin = new Thickness(8, 0, 0, 0), IsCancel = true };
            close.Click += (s, e) => Close();
            buttons.Children.Add(copy);
            buttons.Children.Add(close);
            DockPanel.SetDock(buttons, Dock.Bottom);
            root.Children.Add(buttons);

            var options = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
            _useFont = new CheckBox { Content = "Match original font", IsEnabled = match != null,
                IsChecked = match != null && settings.GrabTextMatchFont, Margin = new Thickness(0, 0, 12, 0),
                ToolTip = "Compare estimated fonts in the preview. Turn off for plain text." };
            _lineBreaks = new CheckBox { Content = "Keep line breaks", IsChecked = settings.GrabTextKeepLineBreaks,
                ToolTip = "Off joins the lines for pasting into a single field" };
            options.Children.Add(_useFont);
            options.Children.Add(_lineBreaks);
            DockPanel.SetDock(options, Dock.Top);
            root.Children.Add(options);

            _format = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            var units = new TextBlock { Text = "pt", Margin = new Thickness(5, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(units, Dock.Right);
            _format.Children.Add(units);
            _size = new TextBox { Width = 58, Margin = new Thickness(8, 0, 0, 0), TextAlignment = TextAlignment.Right,
                ToolTip = "Size in points. Enter a size for all lines, or clear to restore the estimate." };
            AutomationProperties.SetName(_size, "Font size in points");
            DockPanel.SetDock(_size, Dock.Right);
            _format.Children.Add(_size);
            _fonts = new ComboBox { ToolTip = "Estimated matches, closest first. Choose one to preview it." };
            AutomationProperties.SetName(_fonts, "Estimated fonts, closest first");
            SetChoices(match);
            _format.Children.Add(_fonts);
            DockPanel.SetDock(_format, Dock.Top);
            root.Children.Add(_format);

            _box = new RichTextBox { AcceptsReturn = true, AcceptsTab = false, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                BorderThickness = new Thickness(0), Padding = new Thickness(6), Background = Brushes.Transparent };
            _box.SetResourceReference(ForegroundProperty, "Nc.Text");
            _box.SetResourceReference(RichTextBox.CaretBrushProperty, "Nc.Text");
            _box.SetResourceReference(RichTextBox.SelectionBrushProperty, "Nc.Accent");
            AutomationProperties.SetName(_box, "Recognised text");
            var frame = new Border { Child = _box, CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1) };
            frame.SetResourceReference(Border.BackgroundProperty, "Nc.Ground");
            frame.SetResourceReference(Border.BorderBrushProperty, "Nc.Line");
            _box.IsKeyboardFocusWithinChanged += (s, e) => frame.SetResourceReference(Border.BorderBrushProperty, _box.IsKeyboardFocusWithin ? "Nc.AccentText" : "Nc.Line");
            root.Children.Add(frame);
            Content = root;

            RefreshPreview(KeepLineBreaks ? _separate : _joined);
            _lineBreaks.Checked += (s, e) => OnLineBreaksChanged();
            _lineBreaks.Unchecked += (s, e) => OnLineBreaksChanged();
            _useFont.Checked += (s, e) => ChangeFormat();
            _useFont.Unchecked += (s, e) => ChangeFormat();
            _fonts.SelectionChanged += (s, e) =>
            {
                if (FontChoice < 0) return;
                _chosen = _matches[FontChoice];
                if (MatchFont) ChangeFormat();
            };
            _size.LostKeyboardFocus += (s, e) => CommitSize();
            _size.KeyDown += (s, e) => { if (e.Key == Key.Enter) { CommitSize(); e.Handled = true; } };
            DataObject.AddPastingHandler(_box, (s, e) =>
            {
                if (e.DataObject.GetDataPresent(DataFormats.UnicodeText)) e.FormatToApply = DataFormats.UnicodeText;
                else e.CancelCommand();
            });
            CommandManager.AddPreviewExecutedHandler(_box, async (s, e) =>
            {
                if (e.Command != ApplicationCommands.Copy || _box.Selection.IsEmpty) return;
                e.Handled = true;
                await CopyAsync(true);
            });
            int lines = result.Lines.Count(l => !string.IsNullOrWhiteSpace(l.Text));
            if (lines == 0) SetStatus("No text found. Try a larger area or higher contrast.", "Nc.Warning");
            else SetStatus((copied ? "Copied " : "Found ") + lines + (lines == 1 ? " line" : " lines") +
                (match == null && !pending ? ". Plain text only." : ". Edit here, then choose Copy."), copied ? "Nc.Success" : "Nc.TextMuted");

            if (pending)
            {
                _useFont.Content = "Matching fonts...";
                Loaded += async (s, e) =>
                {
                    var found = await estimate;
                    if (!IsLoaded) return;
                    _useFont.Content = "Match original font";
                    if (found == null) { _useFont.ToolTip = "No font estimate available."; return; }
                    SetChoices(found);
                    _useFont.IsEnabled = true;
                };
            }
            PlaceNear(region);
            PreviewKeyDown += async (s, e) =>
            {
                if (e.Key == Key.Escape && !_fonts.IsDropDownOpen) { Close(); e.Handled = true; }
                else if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control) { e.Handled = true; if (await CopyAsync() && IsVisible) Close(); }
            };
            Loaded += (s, e) => { _box.Focus(); _box.SelectAll(); Activate(); };
            Closing += (s, e) =>
            {
                settings.SetWindow(new WindowPlacement { Name = "GrabText", Left = Left, Top = Top, Width = ActualWidth, Height = ActualHeight });
                _saveSettings?.Invoke();
            };
            SourceInitialized += (s, e) => ThemeManager.ApplyTitleBar(this);
        }

        private void SetChoices(FontMatch match)
        {
            _matches = match == null ? Array.Empty<FontMatch>() : new[] { match }.Concat(match.Alternatives ?? Array.Empty<FontMatch>()).ToArray();
            _chosen = match;
            foreach (var font in _matches)
                _fonts.Items.Add(font.LineMatches?.Length > 1 ? "Estimated by line" : Description(font));
            if (match != null) FontChoice = 0;
        }

        private void SetStatus(string text, string brush)
        {
            _status.Text = text;
            _status.SetResourceReference(TextBlock.ForegroundProperty, brush);
        }

        private static FontWeight WeightOf(FontMatch font) => font.Weight > 0
            ? FontWeight.FromOpenTypeWeight(font.Weight) : (font.Bold ? FontWeights.Bold : FontWeights.Normal);

        private static string Description(FontMatch font)
        {
            var weight = WeightOf(font);
            return "Est. " + font.Family + (weight == FontWeights.Normal ? "" : " " + weight) + (font.Italic ? " Italic" : "");
        }

        private void OnLineBreaksChanged()
        {
            _settings.GrabTextKeepLineBreaks = KeepLineBreaks;
            _saveSettings?.Invoke();
            // Remember the last edited pair. Never replace edits to joined text with the original OCR.
            string text = CurrentText;
            if (KeepLineBreaks)
            {
                if (text == _joined) text = _separate;
            }
            else
            {
                _separate = text;
                text = _joined = Regex.Replace(text, @"[ \t]*\r?\n[ \t]*", " ");
            }
            RefreshPreview(text);
            SetStatus("Choose Copy to update the clipboard.", "Nc.TextMuted");
        }

        private string SizeLabel => _chosen?.LineMatches?.Length > 1 && KeepLineBreaks ? "Mixed" : PointSize.ToString("0.##");

        private void CommitSize()
        {
            if (_chosen == null || _size.Text == SizeLabel || FontChoice < 0) return;
            var font = _matches[FontChoice];
            if (string.IsNullOrWhiteSpace(_size.Text)) _chosen = font;
            else if (double.TryParse(_size.Text, NumberStyles.Number, CultureInfo.CurrentCulture, out double points) &&
                points >= 1 && points <= 300)
                _chosen = new FontMatch { Family = font.Family, Weight = font.Weight, Bold = font.Bold, Italic = font.Italic, Pixels = points / 0.75 };
            else
            {
                _size.Text = SizeLabel;
                SetStatus("Use a size between 1 and 300 pt.", "Nc.Warning");
                return;
            }
            ChangeFormat();
        }

        private void ChangeFormat()
        {
            if (_settings.GrabTextMatchFont != MatchFont)
            {
                _settings.GrabTextMatchFont = MatchFont;
                _saveSettings?.Invoke();
            }
            RefreshPreview(CurrentText);
            SetStatus(MatchFont ? "Choose Copy to include the estimated font." : "Choose Copy for plain text.", "Nc.TextMuted");
        }

        private void RefreshPreview(string text)
        {
            _format.Visibility = MatchFont && _chosen != null ? Visibility.Visible : Visibility.Collapsed;
            _size.Text = SizeLabel;
            _box.Document = MakeDocument(text, MatchFont ? _chosen : null, false);
            TextOptions.SetTextFormattingMode(_box, MatchFont ? TextFormattingMode.Ideal : TextFormattingMode.Display);
        }

        private static FlowDocument MakeDocument(string text, FontMatch match, bool exporting)
        {
            var lines = Regex.Split(text, @"\r\n|\r|\n");
            var paragraph = new Paragraph { Margin = new Thickness(0) };
            for (int i = 0; i < lines.Length; i++)
            {
                if (i > 0) paragraph.Inlines.Add(new LineBreak());
                var font = match?.LineMatches?.Length == lines.Length ? match.LineMatches[i] ?? match : match;
                var run = new Run(lines[i]);
                if (font != null)
                {
                    run.FontFamily = new FontFamily(font.Family);
                    run.FontSize = font.Pixels;
                    run.FontWeight = WeightOf(font);
                    run.FontStyle = font.Italic ? FontStyles.Italic : FontStyles.Normal;
                    // RTF only has a bold switch. Use the actual Windows face name for intermediate weights.
                    if (exporting && run.FontWeight != FontWeights.Normal && run.FontWeight != FontWeights.Bold)
                    {
                        var face = new Typeface(run.FontFamily, run.FontStyle, run.FontWeight, FontStretches.Normal);
                        if (face.TryGetGlyphTypeface(out var glyph) && glyph.Win32FamilyNames.TryGetValue(CultureInfo.GetCultureInfo("en-US"), out var name)
                            && !string.Equals(name, font.Family, StringComparison.OrdinalIgnoreCase))
                        {
                            run.FontFamily = new FontFamily(name);
                            run.FontWeight = FontWeights.Normal;
                        }
                    }
                }
                paragraph.Inlines.Add(run);
            }
            return new FlowDocument(paragraph) { PagePadding = new Thickness(0) };
        }

        internal static Task<bool> CopyAsync(string text, FontMatch match)
        {
            if (match == null) return ClipboardHelper.TrySetTextAsync(text);
            var document = MakeDocument(text, match, true);
            using (var stream = new System.IO.MemoryStream())
            {
                new TextRange(document.ContentStart, document.ContentEnd).Save(stream, DataFormats.Rtf);
                return ClipboardHelper.TrySetTextAsync(text, stream.ToArray());
            }
        }

        private async Task<bool> CopyAsync(bool selectionOnly = false)
        {
            CommitSize();
            string text = CurrentText;
            var font = MatchFont ? _chosen : null;
            if (selectionOnly)
            {
                var selected = _box.Selection;
                var prefix = new TextRange(_box.Document.ContentStart, selected.Start).Text;
                int length = Math.Min(selected.Text.Length, Math.Max(0, text.Length - prefix.Length));
                text = selected.Text.Substring(0, length);
                if (font?.LineMatches?.Length > 1 && KeepLineBreaks)
                {
                    int first = prefix.Count(c => c == '\n');
                    var styles = font.LineMatches.Skip(first).Take(1 + text.Count(c => c == '\n')).ToArray();
                    font = new FontMatch { Family = font.Family, Pixels = font.Pixels, Weight = font.Weight, Bold = font.Bold, Italic = font.Italic, LineMatches = styles };
                }
            }
            bool ok = await CopyAsync(text, font);
            SetStatus(ok ? "Copied to the clipboard." : "The clipboard is busy. Try again in a moment.", ok ? "Nc.Success" : "Nc.Warning");
            return ok;
        }

        /// <summary>Just below the region (or above it when there's no room), kept on the region's monitor.</summary>
        private void PlaceNear(System.Drawing.Rectangle region)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            if (region.Width <= 0 || region.Height <= 0) { WindowStartupLocation = WindowStartupLocation.CenterScreen; return; }
            double scale = Math.Max(0.5, Dpi.Scale);
            var wa = System.Windows.Forms.Screen.FromRectangle(region).WorkingArea;
            var work = new Rect(wa.X / scale, wa.Y / scale, wa.Width / scale, wa.Height / scale);
            double left = region.Left / scale, top = region.Bottom / scale + 8;
            if (top + Height > work.Bottom) top = region.Top / scale - Height - 8;
            if (top < work.Top) top = work.Bottom - Height;
            Left = Math.Max(work.Left, Math.Min(left, work.Right - Width));
            Top = Math.Max(work.Top, Math.Min(top, work.Bottom - Height));
        }
    }
}
