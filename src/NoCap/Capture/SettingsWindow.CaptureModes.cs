using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using NoCap.Capture;
using NoCap.Ui;
using WinForms = System.Windows.Forms;

namespace NoCap
{
    /// <summary>Capture modes area of Settings: the "Capture modes" card on the Capture page and the Presets page.</summary>
    internal sealed partial class SettingsWindow
    {
        private bool _presetRecording;
        /// <summary>The page's scroller (scrolling capture self-test).</summary>
        internal ScrollViewer PageScroller => _scroller;
        /// <summary>Stacked layers: the Presets navigation icon (same 16 x 16 line style as Ui/Icons).</summary>
        private const string PresetsIcon = "M8,2 L14,5 L8,8 L2,5 Z M2,8 L8,11 L14,8 M2,11 L8,14 L14,11";

        // ---------------- Capture page: capture modes card ----------------

        private FrameworkElement CaptureModesCard()
        {
            // fixed-size region
            var size = new ComboBox { MinWidth = 170 };
            AutomationProperties.SetName(size, "Fixed-size region size");
            foreach (var sz in CaptureGeometry.FixedSizes) size.Items.Add(new ComboBoxItem { Content = sz.Width + " × " + sz.Height, Tag = sz });
            var customItem = new ComboBoxItem { Content = "Custom size", Tag = null };
            size.Items.Add(customItem);
            var current = CaptureModes.FixedSize(S);
            size.SelectedItem = size.Items.OfType<ComboBoxItem>().FirstOrDefault(i => i.Tag is System.Drawing.Size s && s == current) ?? customItem;

            var width = new TextBox { Text = current.Width.ToString(), Width = 72, HorizontalContentAlignment = HorizontalAlignment.Center };
            var height = new TextBox { Text = current.Height.ToString(), Width = 72, HorizontalContentAlignment = HorizontalAlignment.Center };
            AutomationProperties.SetName(width, "Custom width in pixels");
            AutomationProperties.SetName(height, "Custom height in pixels");
            var times = new TextBlock { Text = "×", Margin = new Thickness(8, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            var px = new TextBlock { Text = "pixels", Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            px.SetResourceReference(TextBlock.ForegroundProperty, "Nc.TextMuted");
            var customPanel = new StackPanel { Orientation = Orientation.Horizontal, Children = { width, times, height, px } };
            var customRow = Row("Custom size", "16 to 10000 pixels each way.", customPanel);
            customRow.Visibility = size.SelectedItem == customItem ? Visibility.Visible : Visibility.Collapsed;
            void ApplyCustom()
            {
                bool okW = int.TryParse(width.Text.Trim(), out int w) && w >= 16 && w <= 10000;
                bool okH = int.TryParse(height.Text.Trim(), out int h) && h >= 16 && h <= 10000;
                if (okW) S.FixedRegionWidth = w; else width.SetResourceReference(Control.BorderBrushProperty, "Nc.Warning");
                if (okH) S.FixedRegionHeight = h; else height.SetResourceReference(Control.BorderBrushProperty, "Nc.Warning");
                if (okW) width.ClearValue(Control.BorderBrushProperty);
                if (okH) height.ClearValue(Control.BorderBrushProperty);
                _app.SaveSettingsSoon();
            }
            width.TextChanged += (s, e) => ApplyCustom();
            height.TextChanged += (s, e) => ApplyCustom();
            size.SelectionChanged += (s, e) =>
            {
                if ((size.SelectedItem as ComboBoxItem)?.Tag is System.Drawing.Size sz)
                {
                    S.FixedRegionWidth = sz.Width; S.FixedRegionHeight = sz.Height;
                    width.Text = sz.Width.ToString(); height.Text = sz.Height.ToString();
                    customRow.Visibility = Visibility.Collapsed;
                    _app.SaveSettingsSoon();
                }
                else customRow.Visibility = Visibility.Visible;
            };

            var delay = Combo("Countdown before a delayed capture", Enumerable.Range(1, 10).Select(n => (n == 1 ? "1 second" : n + " seconds", n)),
                CaptureModes.DelaySeconds(S), v => S.CaptureDelaySeconds = v);
            var mode = Combo("How scrolling capture scrolls", new[] { ("You scroll with the mouse wheel", "Mouse"), ("NoCap scrolls automatically", "Auto") },
                S.ScrollsItself ? "Auto" : "Mouse", v => S.ScrollMode = v);
            var direction = Combo("Scrolling capture direction", new[] { ("Down", "Down"), ("Up", "Up"), ("Right", "Right"), ("Down and right (wide pages)", "Both") },
                S.EffectiveScrollDirection, v => { S.ScrollDirection = v; S.ScrollHorizontal = v == "Right"; });
            var lengths = new[] { 10000, 20000, 30000, 50000 };
            var maxLength = Combo("Longest scrolling capture", lengths.Select(n => (n.ToString("N0") + " pixels", n)),
                lengths.Contains(S.ScrollMaxLength) ? S.ScrollMaxLength : 20000, v => S.ScrollMaxLength = v);
            var waits = new[] { 150, 250, 400, 700, 1000 };
            var stepWait = Combo("Wait after each scroll", waits.Select(n => (n + " ms", n)),
                waits.Contains(S.ScrollStepDelayMs) ? S.ScrollStepDelayMs : 250, v => S.ScrollStepDelayMs = v);

            return Card("Capture modes",
                Row("Fixed-size region", "A frame of this size follows the pointer; click to capture. Tab changes the size while picking.", size),
                customRow,
                Row("Delayed capture", "Time to open a menu or show a tooltip before the screen is captured. Esc cancels the countdown.", delay),
                Check("Leave the gaps transparent in multi-area captures", "Only PNG keeps transparency; other formats get white gaps.", S.MultiRegionTransparent, v => S.MultiRegionTransparent = v),
                Row("Scrolling capture", "By default you scroll the window yourself with the mouse wheel and NoCap joins the pieces as you go. Or NoCap scrolls it for you. Enter finishes and keeps what's captured; Esc goes back to picking the area, and Esc again cancels. The tray and editor menus also offer the other way, and each way can have its own shortcut.", mode),
                Check("Start with direction arrows", "The scrolling capture shortcut (and NoCap scrolls) shows arrows in the area first: click one and NoCap scrolls that way to the end, or just scroll with the wheel and the arrows go while NoCap joins the pieces as you go. Off: it starts the way chosen above.", S.ScrollArrows, v => S.ScrollArrows = v),
                Row("Scrolling capture direction", "Down and right (wide pages) needs NoCap to scroll; when you scroll yourself it goes down.", direction),
                Row("Longest scrolling capture", null, maxLength),
                Row("Wait after each scroll", "When NoCap scrolls: give slow pages time to draw before each piece is taken.", stepWait),
                Check("Show live preview while scrolling", "A small panel beside the area shows the picture growing, with Stop and Cancel buttons. It never shows in the capture.", S.ShowScrollPreview, v => S.ShowScrollPreview = v),
                Check("Dim the screen outside the area", "While a scrolling capture, video or GIF runs, the area keeps a coloured outline. This also shades everything else. Neither shows in the capture.", S.DimOutsideCaptureArea, v => S.DimOutsideCaptureArea = v));
        }

        private ComboBox Combo<T>(string name, IEnumerable<(string Text, T Value)> items, T current, Action<T> set)
        {
            var c = new ComboBox { MinWidth = 170 };
            AutomationProperties.SetName(c, name);
            foreach (var it in items) c.Items.Add(new ComboBoxItem { Content = it.Text, Tag = it.Value });
            c.SelectedItem = c.Items.OfType<ComboBoxItem>().FirstOrDefault(i => Equals(i.Tag, current)) ?? (c.Items.Count > 0 ? c.Items[0] : null);
            c.SelectionChanged += (s, e) =>
            {
                if ((c.SelectedItem as ComboBoxItem)?.Tag is T v) { set(v); _app.SaveSettingsSoon(); }
            };
            return c;
        }

        // ---------------- Presets page ----------------

        private FrameworkElement BuildPresets()
        {
            EndPresetRecording();
            if (S.CapturePresets == null) S.CapturePresets = new List<CapturePreset>();
            var list = new StackPanel();
            foreach (var p in S.CapturePresets.ToList()) list.Children.Add(PresetCard(p));
            if (S.CapturePresets.Count == 0)
            {
                var none = PageSub("No presets yet. Add one for a capture you take often, for example a fixed size straight to the clipboard.");
                list.Children.Add(none);
            }

            var add = new Button { Content = Icons.WithText(Icons.Camera, "Add a preset"), Style = (Style)Application.Current.Resources["Nc.Primary"], HorizontalAlignment = HorizontalAlignment.Left };
            add.Click += (s, e) =>
            {
                var p = CapturePreset.New("New preset " + (S.CapturePresets.Count + 1), CaptureAction.Region);
                p.OpenEditor = S.OpenEditor; p.AutoSave = S.AutoSave; p.CopyToClipboard = S.CopyToClipboard; p.IncludeCursor = S.IncludeCursor;
                S.CapturePresets.Add(p);
                _app.SaveSettingsSoon();
                Navigate("presets");
                _scroller.ScrollToEnd();
            };
            var evidence = new Button { Content = "Add Ticket evidence", Margin = new Thickness(8, 0, 0, 0) };
            evidence.Click += (s, e) =>
            {
                S.CapturePresets.Add(CapturePreset.TicketEvidence());
                _app.SaveSettingsSoon();
                Navigate("presets");
                _scroller.ScrollToEnd();
            };
            var actions = new WrapPanel { Children = { add, evidence } };
            var page = Page("Presets", "Save capture and output settings together. Run a preset from the tray, capture widget, or its shortcut.", list, actions);
            page.Unloaded += (s, e) => EndPresetRecording();
            return page;
        }

        private FrameworkElement PresetCard(CapturePreset p)
        {
            var name = new TextBox { Text = p.Name ?? "", MinWidth = 240 };
            AutomationProperties.SetName(name, "Preset name");
            name.TextChanged += (s, e) => { p.Name = name.Text; _app.SaveSettingsSoon(); };

            var action = Combo("Capture", CapturePresets.Actions.Select(a => (HotkeyManager.Describe(a), a)), p.ActionValue, v => p.Action = v.ToString());
            action.MinWidth = 240;
            var delay = Combo("Countdown first", new[] { ("No countdown", 0) }.Concat(Enumerable.Range(1, 10).Select(n => (n == 1 ? "1 second" : n + " seconds", n))),
                Math.Max(0, Math.Min(10, p.DelaySeconds)), v => p.DelaySeconds = v);
            var format = Combo("Save as", new[] { ("As in Capture settings", "") }
                .Concat(Output.ImageFormats.All.Select(f => (f.Label, f.Key))),
                string.IsNullOrWhiteSpace(p.ImageFormat) ? "" : ImageFiles.Extension(p.ImageFormat), v => p.ImageFormat = v);

            var pattern = new TextBox { Text = p.FileNamePattern ?? "", MinWidth = 220 };
            AutomationProperties.SetName(pattern, "Preset file name pattern");
            var sample = new CaptureInfo { AppName = "PowerShell", WindowTitle = "PowerShell", Mode = "Region" };
            var example = new TextBlock { FontSize = 12, Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap };
            example.SetResourceReference(TextBlock.ForegroundProperty, "Nc.TextMuted");
            void ShowExample()
            {
                string stem = ImageFiles.NameFromPattern(string.IsNullOrWhiteSpace(pattern.Text) ? S.FileNamePattern : pattern.Text, sample, DateTime.Now);
                string ext = ImageFiles.Extension(string.IsNullOrWhiteSpace(p.ImageFormat) ? S.ImageFormat : p.ImageFormat);
                example.Text = stem + "." + ext;
            }
            ShowExample();
            pattern.TextChanged += (s, e) =>
            {
                p.FileNamePattern = string.IsNullOrWhiteSpace(pattern.Text) ? null : pattern.Text.Trim();
                ShowExample();
                _app.SaveSettingsSoon();
            };
            format.SelectionChanged += (s, e) => ShowExample();

            var folder = new TextBlock { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
            void ShowFolder() => folder.Text = p.SaveFolder ?? "Capture settings folder";
            ShowFolder();
            var browse = new Button { Content = "Browse…", Margin = new Thickness(0, 0, 8, 0) };
            browse.Click += (s, e) =>
            {
                using (var dialog = new WinForms.FolderBrowserDialog
                {
                    Description = "Choose where this preset saves captures",
                    SelectedPath = p.SaveFolder ?? S.EffectiveCaptureFolder,
                    ShowNewFolderButton = true
                })
                {
                    if (dialog.ShowDialog() != WinForms.DialogResult.OK) return;
                    p.SaveFolder = dialog.SelectedPath;
                    ShowFolder();
                    _app.SaveSettingsSoon();
                }
            };
            var useDefault = new Button { Content = "Use Capture settings", Style = (Style)Application.Current.Resources["Nc.Link"] };
            useDefault.Click += (s, e) => { p.SaveFolder = null; ShowFolder(); _app.SaveSettingsSoon(); };
            var status = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 0, 0, 4), Visibility = Visibility.Collapsed };
            AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
            var hotkey = PresetHotkeyBox(p, status);
            var clear = new Button { Content = "Clear", Style = (Style)Application.Current.Resources["Nc.Link"], ToolTip = "No shortcut for this preset" };
            clear.Click += (s, e) => SetPresetHotkey(p, hotkey, status, "");
            ShowPresetProblem(p, status);

            var run = new Button { Content = Icons.WithText(Icons.Camera, "Capture now"), Margin = new Thickness(0, 0, 8, 0) };
            run.Click += (s, e) => _app.RunPreset(p);
            var delete = new Button { Content = "Delete", Style = (Style)Application.Current.Resources["Nc.Link"] };
            delete.Click += (s, e) =>
            {
                if (NcDialog.Ask(this, "Delete this preset?", "\"" + p.DisplayName + "\" will be removed and its shortcut stops working.", null, "Delete", "Keep", true, DialogKind.Confirm) != true) return;
                S.CapturePresets.Remove(p);
                _app.SaveSettingsSoon();
                _app.TryRegisterHotkeys();
                Navigate("presets");
            };
            AutomationProperties.SetName(run, "Capture now with " + p.DisplayName);
            AutomationProperties.SetName(delete, "Delete " + p.DisplayName);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0), Children = { run, delete } };

            return Card(null,
                Row("Name", null, name),
                Row("Capture", null, action),
                Row("Countdown first", "For menus and tooltips.", delay),
                Row("Save as", null, format),
                Row("File name pattern", "Blank uses Capture settings. Fields include {source}, {date}, and {time}.",
                    new StackPanel { Children = { pattern, example } }),
                Row("Save folder", "Used when automatic saving is on.", new StackPanel
                {
                    Children = { folder, new WrapPanel { Margin = new Thickness(0, 4, 0, 0), Children = { browse, useDefault } } }
                }),
                Check("Include the mouse pointer", null, p.IncludeCursor, v => p.IncludeCursor = v),
                Check("Save it automatically", null, p.AutoSave, v => p.AutoSave = v),
                Check("Copy it to the clipboard", null, p.CopyToClipboard, v => p.CopyToClipboard = v),
                Check("Open it in the editor", null, p.OpenEditor, v => p.OpenEditor = v),
                Row("Shortcut", "Click, then press the keys. Backspace clears it.", new StackPanel { Orientation = Orientation.Horizontal, Children = { hotkey, clear } }),
                status,
                buttons);
        }

        private TextBox PresetHotkeyBox(CapturePreset p, TextBlock status)
        {
            var box = new TextBox
            {
                Text = Display(p.Hotkey), IsReadOnly = true, Width = 200, Cursor = Cursors.Hand, IsReadOnlyCaretVisible = false,
                HorizontalContentAlignment = HorizontalAlignment.Center, FontWeight = FontWeights.SemiBold,
            };
            AutomationProperties.SetName(box, "Preset shortcut");
            box.GotKeyboardFocus += (s, e) =>
            {
                if (!_presetRecording && !_recording) _app.SuspendHotkeys(); // so pressing the current keys doesn't take a capture
                _presetRecording = true;
                box.Text = "Press keys...";
                box.SetResourceReference(Control.BorderBrushProperty, "Nc.AccentText");
            };
            box.LostKeyboardFocus += (s, e) =>
            {
                box.ClearValue(Control.BorderBrushProperty);
                EndPresetRecording();
                box.Text = Display(p.Hotkey);
                ShowPresetProblem(p, status);
            };
            box.PreviewKeyDown += (s, e) => { e.Handled = true; OnPresetKey(p, box, status, e, false); };
            box.PreviewKeyUp += (s, e) => { if (e.Key == Key.Snapshot || e.SystemKey == Key.Snapshot) { e.Handled = true; OnPresetKey(p, box, status, e, true); } };
            return box;
        }

        private static string Display(string gesture) => HotkeyGesture.TryParse(gesture, out var g) ? g.DisplayText : "Not set";

        private void EndPresetRecording()
        {
            if (!_presetRecording) return;
            _presetRecording = false;
            _app.TryRegisterHotkeys();
        }

        private void OnPresetKey(CapturePreset p, TextBox box, TextBlock status, KeyEventArgs e, bool fromKeyUp)
        {
            Key key = e.Key == Key.System ? e.SystemKey : e.Key == Key.ImeProcessed ? e.ImeProcessedKey : e.Key;
            if (key == Key.Escape) { Keyboard.ClearFocus(); if (_navButtons.TryGetValue(_page, out var nav)) nav.Focus(); return; }
            if (key == Key.Tab) { box.MoveFocus(new TraversalRequest(Keyboard.Modifiers == ModifierKeys.Shift ? FocusNavigationDirection.Previous : FocusNavigationDirection.Next)); return; }
            if ((key == Key.Back || key == Key.Delete) && Keyboard.Modifiers == ModifierKeys.None) { SetPresetHotkey(p, box, status, ""); return; }
            if (key == Key.LeftCtrl || key == Key.RightCtrl || key == Key.LeftShift || key == Key.RightShift || key == Key.LeftAlt || key == Key.RightAlt || key == Key.LWin || key == Key.RWin)
            {
                box.Text = ModifierText() + "...";
                return;
            }
            if (fromKeyUp && key != Key.Snapshot) return;
            var vk = (WinForms.Keys)KeyInterop.VirtualKeyFromKey(key);
            bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0, shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0, alt = (Keyboard.Modifiers & ModifierKeys.Alt) != 0;
            bool win = Keyboard.IsKeyDown(Key.LWin) || Keyboard.IsKeyDown(Key.RWin);
            bool plainTypingKey = !ctrl && !alt && !win && ((key >= Key.A && key <= Key.Z) || (key >= Key.D0 && key <= Key.D9) || key == Key.Space || key == Key.Enter || (key >= Key.NumPad0 && key <= Key.NumPad9));
            if (plainTypingKey)
            {
                PresetStatus(status, "Add Ctrl, Alt or Win to that key, so typing it doesn't take a capture.", true);
                return;
            }
            SetPresetHotkey(p, box, status, new HotkeyGesture(vk, ctrl, shift, alt, win).ToString());
        }

        private void SetPresetHotkey(CapturePreset p, TextBox box, TextBlock status, string gestureText)
        {
            HotkeyGesture.TryParse(gestureText, out var g);
            if (!g.IsEmpty)
            {
                string usedBy = CapturePresets.FindConflict(S, g, null, p.Id);
                if (usedBy != null)
                {
                    PresetStatus(status, g.DisplayText + " is already used for " + usedBy + ". Pick other keys or change that one first.", true);
                    if (_presetRecording) box.Text = "Press keys...";
                    return;
                }
                if (_presetRecording && !_app.IsHotkeyAvailable(g))
                {
                    PresetStatus(status, g.DisplayText + " is in use by another app or by Windows. Pick other keys.", true);
                    return;
                }
            }
            p.Hotkey = g.IsEmpty ? "" : g.ToString();
            _app.SaveSettingsSoon();
            box.Text = g.DisplayText;
            PresetStatus(status, g.IsEmpty ? "No shortcut. Run it from the tray menu's Presets list." : "Saved. " + g.DisplayText + " now runs this preset.", false);
            if (!_presetRecording) { _app.TryRegisterHotkeys(); ShowPresetProblem(p, status); }
        }

        private void ShowPresetProblem(CapturePreset p, TextBlock status)
        {
            if (_app.PresetHotkeyFailures.TryGetValue(p.Id ?? "", out var problem)) PresetStatus(status, problem, true);
        }

        private static void PresetStatus(TextBlock t, string text, bool warning)
        {
            t.Text = text;
            t.SetResourceReference(TextBlock.ForegroundProperty, warning ? "Nc.Warning" : "Nc.Success");
            t.Visibility = Visibility.Visible;
        }
    }
}
