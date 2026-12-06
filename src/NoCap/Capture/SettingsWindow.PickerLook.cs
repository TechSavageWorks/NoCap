using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using NoCap.Capture;
using NoCap.Editor;
using Drawing = System.Drawing;

namespace NoCap
{
    /// <summary>
    /// Settings > Capture look: themes for the capture selector (shipped ones and your own), and every part of its
    /// look (outline, crosshair, dimming, label, magnifier, pointer), with a live sample drawn by <see cref="PickerPaint"/>.
    /// </summary>
    internal sealed partial class SettingsWindow
    {
        // a selection with a crosshair through it
        private const string PickerLookIcon = "M3.5,4.5 H12.5 V11.5 H3.5 Z M8,1 V3.5 M8,12.5 V15 M0.5,8 H2.5 M13.5,8 H15.5";

        private FrameworkElement PickerLookLink()
        {
            var b = new Button { Content = "Change the colours, lines and themes of the capture selector", Style = (Style)Application.Current.Resources["Nc.Link"], HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(-6, 0, 0, 4) };
            b.Click += (s, e) => Navigate("pickerlook");
            return b;
        }

        private Image _pickerPreview;
        private ComboBox _pickerThemes;
        private bool _pickerSyncing;

        /// <summary>The look being edited: a copy of settings, saved after every change.</summary>
        private PickerLook EditLook => S.PickerLook ?? (S.PickerLook = new PickerLook());

        private FrameworkElement BuildPickerLook()
        {
            S.PickerThemes = S.PickerThemes ?? new List<PickerTheme>();
            var host = new StackPanel();

            void Rebuild()
            {
                // controls show the look's values; a theme change rebuilds them all
                host.Children.Clear();
                foreach (var c in LookCards()) host.Children.Add(c);
            }

            _pickerPreview = new Image { Stretch = Stretch.Uniform, MaxWidth = 560, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 8) };
            RenderOptions.SetBitmapScalingMode(_pickerPreview, BitmapScalingMode.NearestNeighbor);
            AutomationProperties.SetName(_pickerPreview, "Capture look sample");
            _pickerPreview.Tag = "picker-preview";

            _pickerThemes = new ComboBox { MinWidth = 220 };
            AutomationProperties.SetName(_pickerThemes, "Capture look theme");
            FillThemeList();
            _pickerThemes.SelectionChanged += (s, e) =>
            {
                if (_pickerSyncing || !(_pickerThemes.SelectedItem is ComboBoxItem i) || !(i.Tag is PickerLook look)) return;
                S.PickerLook = look.Copy();
                _app.SaveSettingsSoon();
                Rebuild();
                RefreshPickerPreview();
            };

            var name = new TextBox { MinWidth = 180, Margin = new Thickness(0, 0, 8, 0) };
            AutomationProperties.SetName(name, "Name for your theme");
            var save = new Button { Content = "Save as my theme", Padding = new Thickness(10, 4, 10, 4) };
            var delete = new Button { Content = "Delete", Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(8, 0, 0, 0) };
            var reset = new Button { Content = "Back to " + PickerLook.UsualName, Style = (Style)Application.Current.Resources["Nc.Link"], HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(-6, 4, 0, 0) };
            AutomationProperties.SetName(save, "Save as my theme");
            AutomationProperties.SetName(delete, "Delete my theme");
            var note = new TextBlock { FontSize = 12, Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap };
            note.SetResourceReference(TextBlock.ForegroundProperty, "Nc.TextMuted");
            void UpdateDelete() => delete.IsEnabled = S.PickerThemes.Any(t => t.Look != null && t.Look.SameAs(EditLook));
            save.Click += (s, e) =>
            {
                string n = (name.Text ?? "").Trim();
                if (n.Length == 0) { note.Text = "Type a name first."; name.Focus(); return; }
                if (PickerLook.FindBuiltIn(n) != null) { note.Text = "\"" + n + "\" is one of NoCap's own themes; choose another name."; return; }
                S.PickerThemes.RemoveAll(t => string.Equals(t.Name, n, StringComparison.OrdinalIgnoreCase));
                S.PickerThemes.Add(new PickerTheme { Name = n, Look = EditLook.Copy() });
                _app.SaveSettingsSoon();
                note.Text = "Saved \"" + n + "\".";
                name.Text = "";
                FillThemeList();
                UpdateDelete();
            };
            delete.Click += (s, e) =>
            {
                var mine = S.PickerThemes.FirstOrDefault(t => t.Look != null && t.Look.SameAs(EditLook));
                if (mine == null) return;
                S.PickerThemes.Remove(mine);
                _app.SaveSettingsSoon();
                note.Text = "Deleted \"" + mine.Name + "\". The look stays until you choose another.";
                FillThemeList();
                UpdateDelete();
            };
            reset.Click += (s, e) =>
            {
                S.PickerLook = null;
                _app.SaveSettingsSoon();
                FillThemeList();
                Rebuild();
                RefreshPickerPreview();
            };
            _pickerLookChanged = () => { FillThemeList(); UpdateDelete(); };
            UpdateDelete();

            var saveRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0), Children = { name, save, delete } };
            var magnifier = Check("Show the magnifier", "A zoomed view with the exact pixel position and colour.", S.ShowMagnifier, v => { S.ShowMagnifier = v; RefreshPickerPreview(); });

            var themeCard = Card("Theme",
                Row("Theme", "NoCap's own themes, then yours. Change anything below to make it your own.", _pickerThemes),
                _pickerPreview, magnifier, saveRow, note, reset);
            Rebuild();
            RefreshPickerPreview();
            return Page("Capture look", "How the capture selector looks while you pick a region, a window or an item.", themeCard, host);
        }

        private Action _pickerLookChanged;

        private void FillThemeList()
        {
            if (_pickerThemes == null) return;
            _pickerSyncing = true;
            _pickerThemes.Items.Clear();
            ComboBoxItem match = null;
            foreach (var b in PickerLook.BuiltIn)
            {
                var item = new ComboBoxItem { Content = b.Key, Tag = b.Value };
                _pickerThemes.Items.Add(item);
                if (match == null && b.Value.SameAs(EditLook)) match = item;
            }
            foreach (var t in S.PickerThemes.Where(t => t.Look != null && !string.IsNullOrWhiteSpace(t.Name)).OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                var item = new ComboBoxItem { Content = t.Name + " (yours)", Tag = t.Look };
                _pickerThemes.Items.Add(item);
                if (match == null && t.Look.SameAs(EditLook)) match = item;
            }
            if (match == null)
            {
                match = new ComboBoxItem { Content = "Custom", Tag = EditLook.Copy(), IsEnabled = false };
                _pickerThemes.Items.Add(match);
            }
            _pickerThemes.SelectedItem = match;
            _pickerSyncing = false;
        }

        /// <summary>Draws the sample again (and names the theme) after a change.</summary>
        private void RefreshPickerPreview()
        {
            if (_pickerPreview == null) return;
            using (var bmp = PickerPaint.Preview(EditLook, S.ShowMagnifier))
                _pickerPreview.Source = ImageFiles.ToBitmapSource(bmp);
        }

        /// <summary>Saves the look after a control changed it and shows the result.</summary>
        private void PickerChanged()
        {
            _app.SaveSettingsSoon();
            RefreshPickerPreview();
            _pickerLookChanged?.Invoke();
        }

        private IEnumerable<UIElement> LookCards()
        {
            var l = EditLook;
            yield return Card("Outline",
                Row("Colour", "Round what's highlighted and the area you drag.", PickerColour("Outline colour", l.Outline, c => l.OutlineColour = c)),
                Row("Thickness", null, PickerSlider("Outline thickness", 1, 12, 1, l.OutlinePx, " px", v => l.OutlineWidth = v)),
                Row("Line", null, PickerLine("Outline line", l.OutlineStyle, v => l.OutlineLine = v)),
                Check("Black or white line underneath", "Keeps the outline visible on any picture, whatever its colour.", l.Contrast, v => { l.OutlineContrast = v; PickerChanged(); }),
                Check("Handles on the corners and edges", null, l.ShowHandles, v => { l.Handles = v; PickerChanged(); }),
                Row("Picked areas", "The outline and number badge of each area when you pick several (Ctrl+click).", PickerColour("Picked areas colour", l.Picked, c => l.PickedColour = c)));

            var crossColour = Row("Colour", null, PickerColour("Crosshair colour", l.CrossColour, c => l.CrosshairColour = c));
            var crossWidth = Row("Thickness", null, PickerSlider("Crosshair thickness", 1, 6, 1, l.CrossPx, " px", v => l.CrosshairWidth = v));
            var crossLine = Row("Line", null, PickerLine("Crosshair line", l.CrossStyle, v => l.CrosshairLine = v));
            var crossOpacity = Row("Opacity", null, PickerSlider("Crosshair opacity", 10, 100, 5, Math.Round(l.CrossAlpha / 2.55), "%", v => l.CrosshairOpacity = (int)v));
            void CrossEnable(bool on) => crossColour.IsEnabled = crossWidth.IsEnabled = crossLine.IsEnabled = crossOpacity.IsEnabled = on;
            CrossEnable(l.ShowCrosshair);
            yield return Card("Crosshair",
                Check("Show the crosshair", "Lines across every screen through the pointer.", l.ShowCrosshair, v => { l.Crosshair = v; CrossEnable(v); PickerChanged(); }),
                crossColour, crossWidth, crossLine, crossOpacity);

            yield return Card("Dimming",
                Row("Colour", "Laid over everything outside the selection.", PickerColour("Dimming colour", l.Dim, c => l.DimColour = c)),
                Row("Strength", "0% leaves the screen as it is.", PickerSlider("Dimming strength", 0, 90, 5, Math.Round(l.DimAlpha / 2.55), "%", v => l.DimOpacity = (int)v)));

            var labelBack = Row("Background", null, PickerColour("Label background", l.LabelBackColour, c => l.LabelBack = c));
            var labelText = Row("Text", null, PickerColour("Label text colour", l.LabelTextColour, c => l.LabelText = c));
            var labelOpacity = Row("Opacity", "Also the magnifier's background.", PickerSlider("Label opacity", 30, 100, 5, Math.Round(l.LabelAlpha / 2.55), "%", v => l.LabelOpacity = (int)v));
            var labelSize = Row("Text size", null, PickerSlider("Label text size", 8, 16, 1, l.LabelPt, " pt", v => l.LabelSize = v));
            void LabelEnable(bool on) => labelSize.IsEnabled = on;
            LabelEnable(l.ShowLabel);
            yield return Card("Label",
                Check("Show the size and name label", "Width × height and what's highlighted, with hints before you start.", l.ShowLabel, v => { l.Label = v; LabelEnable(v); PickerChanged(); }),
                labelBack, labelText, labelOpacity, labelSize);

            yield return Card("Magnifier",
                Row("Zoom", "Screen pixels for each picture pixel.", PickerSlider("Magnifier zoom", 4, 16, 1, l.Zoom, "×", v => l.MagnifierZoom = (int)v)),
                Row("Size", "Picture pixels across.", PickerSlider("Magnifier size", 9, 31, 2, l.Cells, " px", v => l.MagnifierCells = (int)v)),
                Check("Grid between pixels", null, l.Grid, v => { l.MagnifierGrid = v; PickerChanged(); }));

            var cursor = new ComboBox { MinWidth = 180 };
            foreach (var c in PickerLook.Cursors)
                cursor.Items.Add(new ComboBoxItem { Content = c == "Cross" ? "Cross" : c == "Arrow" ? "Arrow" : "Hidden (the crosshair shows it)", Tag = c });
            cursor.SelectedItem = cursor.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == l.CursorKind) ?? cursor.Items[0];
            AutomationProperties.SetName(cursor, "Mouse pointer while picking");
            cursor.SelectionChanged += (s, e) => { if (cursor.SelectedItem is ComboBoxItem i) { l.Cursor = (string)i.Tag; PickerChanged(); } };
            yield return Card("Mouse pointer", Row("Pointer while picking", null, cursor));
        }

        private FrameworkElement PickerColour(string label, Drawing.Color value, Action<string> set)
        {
            var chip = new Border { Width = 26, Height = 18, CornerRadius = new CornerRadius(3), BorderThickness = new Thickness(1) };
            chip.SetResourceReference(Border.BorderBrushProperty, "Nc.Line");
            var button = new Button { Content = chip, Padding = new Thickness(6, 3, 6, 3), ToolTip = "Choose a colour" };
            var hex = new TextBox { Width = 90, Margin = new Thickness(8, 0, 0, 0), VerticalContentAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(button, "Choose " + label.ToLowerInvariant());
            AutomationProperties.SetName(hex, label + " hex value");
            bool syncing = false;
            void Show(Color c, bool text)
            {
                chip.Background = new SolidColorBrush(c);
                if (text) { syncing = true; hex.Text = PickerLook.Hex(Drawing.Color.FromArgb(c.R, c.G, c.B)); syncing = false; }
            }
            void Apply(Color c, bool text)
            {
                Show(c, text);
                set(PickerLook.Hex(Drawing.Color.FromArgb(c.R, c.G, c.B)));
                PickerChanged();
            }
            var current = Color.FromRgb(value.R, value.G, value.B);
            Show(current, true);
            button.Click += (s, e) =>
            {
                var start = chip.Background is SolidColorBrush b ? b.Color : current;
                S.EditorSavedColours = S.EditorSavedColours ?? new List<string>();
                ColourPickerPopup.Show(button, start, S.EditorSavedColours, () => _app.SaveSettingsSoon(), c => Apply(Color.FromRgb(c.R, c.G, c.B), true), c => Apply(Color.FromRgb(c.R, c.G, c.B), true));
            };
            hex.TextChanged += (s, e) =>
            {
                if (syncing) return;
                var t = (hex.Text ?? "").Trim().TrimStart('#');
                if (t.Length != 6) return;
                var parsed = PickerLook.ParseColour(t, Drawing.Color.Empty);
                if (parsed.IsEmpty) return;
                Apply(Color.FromRgb(parsed.R, parsed.G, parsed.B), false);
            };
            return new StackPanel { Orientation = Orientation.Horizontal, Children = { button, hex } };
        }

        private FrameworkElement PickerSlider(string label, double min, double max, double step, double value, string unit, Action<double> set)
        {
            var slider = new Slider { Minimum = min, Maximum = max, Value = value, Width = 180, IsSnapToTickEnabled = true, TickFrequency = step, SmallChange = step, LargeChange = step * 2 };
            AutomationProperties.SetName(slider, label);
            var text = new TextBlock { Text = value + unit, Width = 48, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            slider.ValueChanged += (s, e) =>
            {
                text.Text = slider.Value + unit;
                set(slider.Value);
                PickerChanged();
            };
            return new StackPanel { Orientation = Orientation.Horizontal, Children = { slider, text } };
        }

        private FrameworkElement PickerLine(string label, string value, Action<string> set)
        {
            var combo = new ComboBox { MinWidth = 140 };
            foreach (var l in PickerLook.Lines) combo.Items.Add(new ComboBoxItem { Content = l == "DashDot" ? "Dash and dot" : l, Tag = l });
            combo.SelectedItem = combo.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == value) ?? combo.Items[0];
            AutomationProperties.SetName(combo, label);
            combo.SelectionChanged += (s, e) => { if (combo.SelectedItem is ComboBoxItem i) { set((string)i.Tag); PickerChanged(); } };
            return combo;
        }
    }
}
