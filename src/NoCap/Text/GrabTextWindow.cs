using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Documents;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using NoCap.Themes;
using NoCap.Ui;

namespace NoCap.Text
{
    /// <summary>Small window next to the region with the recognised text: editable, Copy, and a line-break option.</summary>
    internal sealed class GrabTextWindow : Window
    {
        private readonly OcrResult _result;
        private readonly AppSettings _settings;
        private readonly Action _saveSettings;
        private readonly TextBox _box;
        private readonly TextBlock _status;
        private readonly CheckBox _lineBreaks;
        private string _generated;
        private readonly FontMatch _match;
        private readonly CheckBox _useFont;
        internal bool MatchFont { get => _useFont.IsChecked == true; set => _useFont.IsChecked = value; }

        public string CurrentText => _box.Text;
        public bool KeepLineBreaks { get => _lineBreaks.IsChecked == true; set => _lineBreaks.IsChecked = value; }

        public GrabTextWindow(OcrResult result, AppSettings settings, Action saveSettings, System.Drawing.Rectangle region, bool copied, FontMatch match = null)
        {
            _result = result ?? new OcrResult();
            _settings = settings;
            _saveSettings = saveSettings;
            Title = "Grabbed text";
            Style = (Style)Application.Current.Resources["NcWindow"];
            Icon = AppIcons.WindowIcon;
            Width = 440; Height = 300; MinWidth = 320; MinHeight = 264;
            ResizeMode = ResizeMode.CanResizeWithGrip;
            Topmost = true;
            ShowInTaskbar = true;
            var saved = settings.GetWindow("GrabText");
            if (saved != null && saved.Width >= 320 && saved.Height >= 200) { Width = saved.Width; Height = saved.Height; }

            var root = new DockPanel { Margin = new Thickness(14) };

            _status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
            AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
            DockPanel.SetDock(_status, Dock.Top);
            root.Children.Add(_status);

            var bottom = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
            DockPanel.SetDock(bottom, Dock.Bottom);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            var copy = new Button { Content = Icons.WithText(Icons.Copy, "Copy"), Style = (Style)Application.Current.Resources["Nc.Primary"], ToolTip = "Copy the text (Ctrl+Enter copies and closes)", Margin = new Thickness(8, 0, 0, 0) };
            copy.Click += async (s, e) => await CopyAsync();
            var close = new Button { Content = "Close", Margin = new Thickness(8, 0, 0, 0), IsCancel = true };
            close.Click += (s, e) => Close();
            buttons.Children.Add(copy);
            buttons.Children.Add(close);
            DockPanel.SetDock(buttons, Dock.Right);
            bottom.Children.Add(buttons);
            _lineBreaks = new CheckBox { Content = "Keep line breaks", IsChecked = settings.GrabTextKeepLineBreaks, VerticalAlignment = VerticalAlignment.Center, ToolTip = "Off joins everything into one line, handy for pasting into a single field" };
            _lineBreaks.Checked += (s, e) => OnLineBreaksChanged();
            _lineBreaks.Unchecked += (s, e) => OnLineBreaksChanged();
            bottom.Children.Add(_lineBreaks);
            root.Children.Add(bottom);

            _match = match;
            var format = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
            _useFont = new CheckBox { Content = "Match original font", IsEnabled = match != null,
                IsChecked = match != null && settings.GrabTextMatchFont,
                ToolTip = "Estimate one font for this selection. Turn off for plain text. Use Copy after changing the format." };
            format.Children.Add(_useFont);
            var estimate = new TextBlock { Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
                Text = match == null ? "Plain text only" : $"Est. {match.Family} {match.Pixels * 0.75:0.#} pt" +
                    (match.Bold ? " bold" : "") + (match.Italic ? " italic" : "") };
            estimate.SetResourceReference(TextBlock.ForegroundProperty, "Nc.TextMuted");
            format.Children.Add(estimate);
            DockPanel.SetDock(format, Dock.Top);
            root.Children.Add(format);

            _box = new TextBox
            {
                AcceptsReturn = true, AcceptsTab = false, TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalContentAlignment = VerticalAlignment.Top,
                MinHeight = 80, Padding = new Thickness(6),
            };
            AutomationProperties.SetName(_box, "Recognised text");
            root.Children.Add(_box);
            Content = root;

            _generated = _result.ToText(KeepLineBreaks);
            _box.Text = _generated;
            ApplyFont();
            _useFont.Checked += (s, e) => ChangeFormat();
            _useFont.Unchecked += (s, e) => ChangeFormat();
            _box.PreviewKeyDown += async (s, e) =>
            {
                if (e.Key != Key.C || Keyboard.Modifiers != ModifierKeys.Control || !MatchFont || _box.SelectionLength == 0) return;
                e.Handled = true;
                await CopyAsync(_box.SelectedText);
            };
            int lines = _result.Lines.Count(l => !string.IsNullOrWhiteSpace(l.Text));
            if (lines == 0) SetStatus("No text found in that area. Try a larger area or higher-contrast text.", "Nc.Warning");
            else SetStatus((copied ? "Copied " : "Found ") + lines + (lines == 1 ? " line" : " lines") + (copied ? " to the clipboard." : ".") + " Edit it here if you need to.", copied ? "Nc.Success" : "Nc.TextMuted");

            PlaceNear(region);
            PreviewKeyDown += async (s, e) =>
            {
                if (e.Key == Key.Escape) { Close(); e.Handled = true; }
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

        private void SetStatus(string text, string brush)
        {
            _status.Text = text;
            _status.SetResourceReference(TextBlock.ForegroundProperty, brush);
        }

        private void OnLineBreaksChanged()
        {
            if (_box == null) return;
            _settings.GrabTextKeepLineBreaks = KeepLineBreaks;
            _saveSettings?.Invoke();
            if (_box.Text == _generated) _box.Text = _generated = _result.ToText(KeepLineBreaks);
            else if (!KeepLineBreaks) _box.Text = _generated = Regex.Replace(_box.Text, @"\s*\r?\n\s*", " ").Trim();
        }

        private void ApplyFont()
        {
            if (!MatchFont || _match == null)
            {
                _box.ClearValue(FontFamilyProperty);
                _box.ClearValue(FontSizeProperty);
                _box.ClearValue(FontWeightProperty);
                _box.ClearValue(FontStyleProperty);
                return;
            }
            _box.FontFamily = new FontFamily(_match.Family);
            _box.FontSize = _match.Pixels;
            _box.FontWeight = _match.Bold ? FontWeights.Bold : FontWeights.Normal;
            _box.FontStyle = _match.Italic ? FontStyles.Italic : FontStyles.Normal;
        }

        private void ChangeFormat()
        {
            _settings.GrabTextMatchFont = MatchFont;
            _saveSettings?.Invoke();
            ApplyFont();
            SetStatus(MatchFont ? "Choose Copy to include the estimated font." : "Choose Copy for plain text.", "Nc.TextMuted");
        }

        internal static Task<bool> CopyAsync(string text, FontMatch match)
        {
            if (match == null) return ClipboardHelper.TrySetTextAsync(text);
            var run = new Run(text)
            {
                FontFamily = new FontFamily(match.Family), FontSize = match.Pixels,
                FontWeight = match.Bold ? FontWeights.Bold : FontWeights.Normal,
                FontStyle = match.Italic ? FontStyles.Italic : FontStyles.Normal
            };
            var document = new FlowDocument(new Paragraph(run));
            using (var stream = new System.IO.MemoryStream())
            {
                new TextRange(document.ContentStart, document.ContentEnd).Save(stream, DataFormats.Rtf);
                return ClipboardHelper.TrySetTextAsync(text, stream.ToArray());
            }
        }

        private async Task<bool> CopyAsync(string selected = null)
        {
            bool ok = await CopyAsync(selected ?? _box.Text, MatchFont ? _match : null);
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
