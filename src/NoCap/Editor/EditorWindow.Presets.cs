using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NoCap.Ui;

namespace NoCap.Editor
{
    /// <summary>Per-tool presets with live previews, and each tool remembering its own look.</summary>
    internal sealed partial class EditorWindow
    {
        private double _amount;

        // ---------- each tool's own look ----------

        /// <summary>Loads a tool's remembered look into the working values used for new items.</summary>
        private void LoadToolStyle(Tool t)
        {
            if (t == Tool.Stamp)
            {
                // stamps keep their own look without a list of named presets
                var s = LookItem(t);
                (_settings.EditorStampLook ?? new ToolPreset { Tool = "Stamp" }).ApplyTo(s);
                LoadBorder(s);
                _colour = s.StampGlowColour;
                return;
            }
            if (!ToolPresets.Has(t)) return;
            var a = LookItem(t);
            ToolPresets.Current(_settings, t).ApplyTo(a);
            LoadBorder(a);
            if (ToolPresets.UsesColour(t)) _colour = a.Colour;
            if (ToolPresets.UsesStroke(t)) _stroke = a.Stroke;
            if (ToolPresets.UsesFill(t)) _fill = a.Fill;
            if (ToolPresets.UsesFont(t)) { _font = string.IsNullOrWhiteSpace(a.Font) ? "Segoe UI" : a.Font; _fontPx = a.FontPx; }
            if (a.SupportsShadow) _shadow = a.Shadow;
            if (t == Tool.Callout) _calloutShape = a.Shape; else if (ToolPresets.UsesShape(t)) _focusShape = a.Shape;
            if (t == Tool.Magnify) { _magnifyZoom = a.Zoom; _magnifyMode = a.Mode; }
            _amount = ToolPresets.UsesAmount(t) ? a.Amount : 0;
        }

        private void LoadBorder(Annotation a)
        {
            if (Annotation.TakesBorder(a.Kind)) { _border = a.BorderColour; _borderWidth = a.BorderWidth; }
            if (Annotation.TakesBorder(a.Kind) || Annotation.TakesOutlineStyle(a.Kind)) { _borderLine = a.BorderLine; _dashLength = a.DashLength; _dashGap = a.DashGap; }
            if (a.Kind == Tool.Stamp) _stampNeonGlow = a.StampNeonGlow;
            _combineNeonCores = Annotation.TakesGlow(a.Kind) && a.CombineNeonCores;
            _feather = Annotation.TakesFeather(a.Kind) ? a.Feather : 0;
            if (Annotation.TakesGlow(a.Kind)) { _glow = a.Glow; _glowStrength = a.GlowStrength; } else { _glow = 0; _glowStrength = 0; }
        }

        /// <summary>Gives a new item (or a look) the tool's working border.</summary>
        private void GiveBorder(Annotation a)
        {
            if (Annotation.TakesBorder(a.Kind)) { a.BorderChoice = _border; a.BorderWidth = _borderWidth; }
            if (Annotation.TakesBorder(a.Kind) || Annotation.TakesOutlineStyle(a.Kind)) { a.BorderLine = _borderLine; a.DashLength = _dashLength; a.DashGap = _dashGap; }
            if (a.Kind == Tool.Stamp) a.StampNeonGlow = _stampNeonGlow;
            if (Annotation.TakesGlow(a.Kind)) a.CombineNeonCores = _combineNeonCores;
            if (Annotation.TakesFeather(a.Kind)) a.Feather = _feather;
            if (Annotation.TakesGlow(a.Kind)) { a.Glow = _glow; a.GlowStrength = _glowStrength; }
        }

        /// <summary>An item of this kind carrying the working values (the tool's look now).</summary>
        private Annotation LookItem(Tool t)
        {
            var a = new Annotation
            {
                Kind = t, Colour = _colour, Stroke = _stroke, Fill = ToolPresets.UsesFill(t) ? _fill : Colors.Transparent, Font = _font, FontPx = _fontPx,
                Shape = t == Tool.Callout ? _calloutShape : _focusShape, Zoom = _magnifyZoom, Mode = t == Tool.Magnify ? _magnifyMode : MagnifyMode.Callout, Amount = ToolPresets.UsesAmount(t) ? _amount : 0,
            };
            a.Shadow = _shadow && a.SupportsShadow;
            GiveBorder(a);
            return a;
        }

        /// <summary>The look a tool would draw with now.</summary>
        public ToolPreset CurrentLook(Tool t) => ToolPreset.From(LookItem(t));

        /// <summary>Remembers the working values as the current tool's look.</summary>
        private void SaveToolStyle()
        {
            if (ToolPresets.Has(_tool)) ToolPresets.SetCurrent(_settings, _tool, CurrentLook(_tool));
            else if (_tool == Tool.Stamp) _settings.EditorStampLook = CurrentLook(Tool.Stamp);
        }

        /// <summary>The kind the presets panel is for: the selection's single kind, or the tool.</summary>
        private Tool? PresetKind
        {
            get
            {
                var kinds = PanelKinds;
                return kinds.Count == 1 && ToolPresets.Has(kinds[0]) ? kinds[0] : (Tool?)null;
            }
        }

        /// <summary>The look shown as "in use": the single selected item's, or the tool's.</summary>
        private ToolPreset ShownLook(Tool kind)
        {
            var items = _selection.Where(a => a.Kind == kind).ToList();
            return items.Count > 0 ? ToolPreset.From(items[0]) : CurrentLook(kind);
        }

        public IReadOnlyList<ToolPreset> PresetsFor(Tool t) => ToolPresets.For(_settings, t);

        // ---------- applying and managing ----------

        /// <summary>Restyles the selected items of that kind (one undo step) and makes it the tool's look.</summary>
        public void ApplyPreset(ToolPreset p)
        {
            if (p == null) return;
            var kind = p.Kind;
            ApplyToSelection(a => a.Kind == kind, a =>
            {
                var src = a.SourceRect; var mode = a.Mode;
                p.ApplyTo(a);
                if (a.Kind == Tool.Magnify && a.Mode != mode) PlaceMagnifierFor(a, src); // a new zoom style keeps the area it enlarges
            });
            ToolPresets.SetCurrent(_settings, kind, p);
            if (_tool == kind) LoadToolStyle(kind);
            _saveSettings?.Invoke();
            RefreshProperties();
        }

        /// <summary>Saves the shown look as a new preset at the end of the tool's list (or replaces one with that name).</summary>
        public ToolPreset SavePreset(Tool kind, string name)
        {
            name = (name ?? "").Trim();
            if (name.Length == 0 || !ToolPresets.Has(kind)) return null;
            var look = ShownLook(kind);
            look.Name = name;
            var list = ToolPresets.For(_settings, kind);
            int at = list.FindIndex(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
            if (at >= 0) list[at] = look; else list.Add(look);
            ToolPresets.SetFor(_settings, kind, list);
            ToolPresets.SetCurrent(_settings, kind, look);
            _saveSettings?.Invoke();
            RefreshProperties();
            return look;
        }

        public bool RenamePreset(Tool kind, string oldName, string newName)
        {
            newName = (newName ?? "").Trim();
            var list = ToolPresets.For(_settings, kind);
            var p = list.FirstOrDefault(x => x.Name == oldName);
            if (p == null || newName.Length == 0 || list.Any(x => x != p && string.Equals(x.Name, newName, StringComparison.OrdinalIgnoreCase))) return false;
            p.Name = newName;
            ToolPresets.SetFor(_settings, kind, list);
            _saveSettings?.Invoke();
            RefreshProperties();
            return true;
        }

        public void RemovePreset(Tool kind, string name)
        {
            var list = ToolPresets.For(_settings, kind);
            if (list.RemoveAll(x => x.Name == name) == 0) return;
            if (list.Count == 0) ToolPresets.Restore(_settings, kind); // never leave a tool with none
            else ToolPresets.SetFor(_settings, kind, list);
            _saveSettings?.Invoke();
            RefreshProperties();
        }

        /// <summary>Moves a preset left (-1) or right (+1) in the tool's list.</summary>
        public void MovePreset(Tool kind, string name, int delta)
        {
            var list = ToolPresets.For(_settings, kind);
            int i = list.FindIndex(x => x.Name == name), j = i + delta;
            if (i < 0 || j < 0 || j >= list.Count) return;
            var p = list[i]; list.RemoveAt(i); list.Insert(j, p);
            ToolPresets.SetFor(_settings, kind, list);
            _saveSettings?.Invoke();
            RefreshProperties();
        }

        public void UpdatePreset(Tool kind, string name)
        {
            var list = ToolPresets.For(_settings, kind);
            int i = list.FindIndex(x => x.Name == name);
            if (i < 0) return;
            var look = ShownLook(kind); look.Name = name;
            list[i] = look;
            ToolPresets.SetFor(_settings, kind, list);
            _saveSettings?.Invoke();
            RefreshProperties();
        }

        public void RestorePresets(Tool kind)
        {
            ToolPresets.Restore(_settings, kind);
            _saveSettings?.Invoke();
            RefreshProperties();
        }

        private bool _highlightQueued;

        /// <summary>After a change made from a list box (line width, font), redraws the panel once the list has closed so the preset in use is marked.</summary>
        private void RefreshPresetHighlight()
        {
            if (_highlightQueued || PresetKind == null) return;
            _highlightQueued = true;
            Dispatcher.BeginInvoke(new Action(() => { _highlightQueued = false; RefreshProperties(); }), System.Windows.Threading.DispatcherPriority.Background);
        }

        // ---------- panel ----------

        private void PresetsSection(Tool kind)
        {
            var p = Section("Presets");
            var shown = ShownLook(kind).LookKey();
            var list = ToolPresets.For(_settings, kind);
            for (int i = 0; i < list.Count; i++)
            {
                var preset = list[i];
                p.Children.Add(PresetTile(kind, preset, preset.LookKey() == shown, i, list.Count));
            }
            var row = new WrapPanel { Margin = new Thickness(0, 2, 0, 0) };
            row.Children.Add(SmallButton("Save as preset", EditorIcons.Styles, "Save the current look as a new " + ToolName(kind).ToLowerInvariant() + " preset", () => PromptSavePreset(kind)));
            Button more = null;
            more = SmallButton("More…", null, "More preset options", () =>
            {
                var m = new PopupMenu(more);
                m.Item("Restore the shipped " + ToolName(kind).ToLowerInvariant() + " presets", () => RestorePresets(kind), enabled: ToolPresets.IsCustomised(_settings, kind));
                m.Show();
            });
            row.Children.Add(more);
            _props.Children.Add(row);
        }

        private UIElement PresetTile(Tool kind, ToolPreset preset, bool inUse, int index, int count)
        {
            var image = new Image { Source = PresetPreview(preset), Width = PreviewW * 0.8, Height = PreviewH * 0.8, Stretch = Stretch.Uniform };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
            var frame = new Border { CornerRadius = new CornerRadius(4), ClipToBounds = true, Child = image, BorderThickness = new Thickness(1) };
            frame.SetResourceReference(Border.BorderBrushProperty, "Nc.Line");
            var name = new TextBlock { Text = preset.Name, FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(1, 3, 1, 0), HorizontalAlignment = HorizontalAlignment.Center };
            name.SetResourceReference(TextBlock.ForegroundProperty, inUse ? "Nc.AccentText" : "Nc.Text");
            if (inUse) name.FontWeight = FontWeights.SemiBold;
            var stack = new StackPanel();
            stack.Children.Add(frame); stack.Children.Add(name);
            var card = new Border { CornerRadius = new CornerRadius(6), Padding = new Thickness(4), BorderThickness = new Thickness(inUse ? 2 : 1), Child = stack };
            card.SetResourceReference(Border.BorderBrushProperty, inUse ? "Nc.Accent" : "Nc.Line");
            card.SetResourceReference(Border.BackgroundProperty, inUse ? "Nc.AccentSoft" : "Nc.Panel");
            var b = new Button
            {
                Content = card, Padding = new Thickness(0), Margin = new Thickness(0, 0, 6, 6), Width = 100, Template = PopupMenu.FlatTemplate(),
                ToolTip = preset.Name + (inUse ? " (in use)" : "") + "\nRight-click to rename, move or remove", Tag = preset.Name,
            };
            AutomationName(b, ToolName(kind) + " preset " + preset.Name + (inUse ? ", in use" : ""));
            b.Click += (s, e) => ApplyPreset(preset);
            b.MouseRightButtonUp += (s, e) => { ShowPresetMenu(b, kind, preset, index, count); e.Handled = true; };
            b.KeyDown += (s, e) => { if (e.Key == Key.Apps || (e.Key == Key.F10 && Keyboard.Modifiers == ModifierKeys.Shift)) { ShowPresetMenu(b, kind, preset, index, count); e.Handled = true; } };
            return b;
        }

        private void ShowPresetMenu(UIElement anchor, Tool kind, ToolPreset preset, int index, int count)
        {
            var m = new PopupMenu(anchor);
            m.Item("Use", () => ApplyPreset(preset));
            m.Item("Update to the current look", () => { UpdatePreset(kind, preset.Name); Flash("Preset updated"); });
            m.Item("Rename…", () => PromptRenamePreset(kind, preset.Name));
            m.Separator();
            m.Item("Move left", () => MovePreset(kind, preset.Name, -1), enabled: index > 0);
            m.Item("Move right", () => MovePreset(kind, preset.Name, +1), enabled: index < count - 1);
            m.Separator();
            m.Item("Remove", () => { RemovePreset(kind, preset.Name); Flash("Preset removed"); }, enabled: count > 1);
            m.Show();
        }

        private void PromptSavePreset(Tool kind)
        {
            var d = new OptionsDialog(this, "Save " + ToolName(kind).ToLowerInvariant() + " preset", "Save",
                "Saves the look " + (_selection.Count == 1 ? "of the selected item" : "you're using now") + " so you can pick it again with one click.");
            var name = d.AddText("Name", ToolPresets.NewName(_settings, kind, ToolName(kind)));
            d.Validate = () => !string.IsNullOrWhiteSpace(name.Text);
            if (d.ShowDialog() == true) { SavePreset(kind, name.Text); Flash("Preset saved"); }
        }

        private void PromptRenamePreset(Tool kind, string oldName)
        {
            var d = new OptionsDialog(this, "Rename preset", "Rename");
            var name = d.AddText("Name", oldName);
            d.Validate = () => !string.IsNullOrWhiteSpace(name.Text);
            if (d.ShowDialog() == true && !RenamePreset(kind, oldName, name.Text)) Flash("A preset with that name already exists");
        }

        /// <summary>Strength rows for the tools whose look has one (blur/pixelate tint, spotlight dim, highlight strength).</summary>
        private void AmountSection(Annotation first, Tool kind)
        {
            if (kind == Tool.Blur || kind == Tool.Pixelate)
            {
                var current = first != null && (first.Kind == Tool.Blur || first.Kind == Tool.Pixelate) ? first.Fill : _fill;
                var p = Section("Tint");
                foreach (var (label, hex) in new[] { ("None", ""), ("Light", "#73FFFFFF"), ("Dark", "#73000000") })
                {
                    var c = ImageOps.ParseColour(hex, Colors.Transparent);
                    p.Children.Add(Choice(label, "Tint " + label, current == c, () => SetTint(c)));
                }
            }
            else if (kind == Tool.Spotlight || kind == Tool.Highlight)
            {
                var current = first != null && first.Kind == kind ? first.Amount : _amount;
                if (current <= 0) current = kind == Tool.Spotlight ? 60 : 44;
                var p = Section(kind == Tool.Spotlight ? "Dim outside" : "Strength");
                var values = kind == Tool.Spotlight ? new double[] { 30, 45, 60, 80 } : new double[] { 30, 45, 65, 85 };
                foreach (var v in values)
                {
                    var value = v;
                    p.Children.Add(Choice(v.ToString(CultureInfo.CurrentCulture) + "%", (kind == Tool.Spotlight ? "Dim " : "Strength ") + v + "%", Math.Abs(current - v) < 3, () => SetAmount(value)));
                }
            }
        }

        private ToggleButton Choice(string text, string automation, bool on, Action click)
        {
            var b = new ToggleButton { Style = (Style)Application.Current.Resources["Nc.Tool"], Content = text, IsChecked = on, Margin = new Thickness(0, 0, 4, 4), MinWidth = 44 };
            AutomationName(b, automation);
            b.Click += (s, e) => click();
            return b;
        }

        public void SetTint(Color c)
        {
            _fill = c;
            SaveToolStyle();
            ApplyToSelection(a => a.Kind == Tool.Blur || a.Kind == Tool.Pixelate, a => a.Fill = c);
            RefreshProperties();
        }

        public void SetAmount(double v)
        {
            _amount = v;
            SaveToolStyle();
            ApplyToSelection(a => ToolPresets.UsesAmount(a.Kind), a => a.Amount = v);
            RefreshProperties();
        }

        // ---------- live previews ----------

        private const int PreviewW = 120, PreviewH = 72;
        private static BitmapSource _previewSample;
        private static readonly Dictionary<string, BitmapSource> PreviewCache = new Dictionary<string, BitmapSource>();

        /// <summary>A small fixed picture with text and colour so every effect shows what it does.</summary>
        internal static BitmapSource PreviewSample()
        {
            if (_previewSample != null) return _previewSample;
            var v = new DrawingVisual();
            using (var dc = v.RenderOpen())
            {
                dc.DrawRectangle(new LinearGradientBrush(Color.FromRgb(0xE3, 0xF2, 0xFD), Color.FromRgb(0xFF, 0xF8, 0xE1), 0), null, new Rect(0, 0, PreviewW, PreviewH));
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x26, 0x32, 0x38)), null, new Rect(0, 0, PreviewW, 12));
                dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(0xEF, 0x53, 0x50)), null, new Point(7, 6), 2.5, 2.5);
                dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(0xFF, 0xCA, 0x28)), null, new Point(15, 6), 2.5, 2.5);
                dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(0x66, 0xBB, 0x6A)), null, new Point(23, 6), 2.5, 2.5);
                var face = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
                void Text(string s, double x, double y, double size, Color c) =>
                    dc.DrawText(new FormattedText(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, size, new SolidColorBrush(c), 1.0), new Point(x, y));
                Text("Account 4821", 8, 17, 11, Color.FromRgb(0x21, 0x21, 0x21));
                Text("jo@example.com", 8, 33, 10, Color.FromRgb(0x15, 0x65, 0xC0));
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x43, 0xA0, 0x47)), null, new Rect(8, 52, 28, 12));
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0xFB, 0x8C, 0x00)), null, new Rect(40, 47, 20, 17));
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x8E, 0x24, 0xAA)), null, new Rect(64, 56, 24, 8));
                Text("OK", 94, 50, 11, Color.FromRgb(0x2E, 0x7D, 0x32));
            }
            var rtb = new RenderTargetBitmap(PreviewW, PreviewH, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(v);
            rtb.Freeze();
            return _previewSample = rtb;
        }

        /// <summary>The preset drawn on the sample by the same code that draws it on a capture (cached per look).</summary>
        internal static BitmapSource PresetPreview(ToolPreset preset)
        {
            var key = preset.LookKey();
            if (PreviewCache.TryGetValue(key, out var cached)) return cached;
            var sample = PreviewSample();
            var a = SampleItem(preset.Kind);
            preset.ApplyTo(a);
            if (a.Kind == Tool.Step || a.Kind == Tool.Text) a.Stroke = Math.Min(a.Stroke, 6); // keep them inside the tile
            if (a.Kind == Tool.Text && a.FontPx > 18) a.FontPx = 18;
            var canvas = new Canvas { Width = PreviewW, Height = PreviewH, ClipToBounds = true };
            canvas.Children.Add(new Image { Source = sample, Width = PreviewW, Height = PreviewH });
            canvas.Children.Add(a.Render(sample));
            canvas.Measure(new Size(PreviewW, PreviewH));
            canvas.Arrange(new Rect(0, 0, PreviewW, PreviewH));
            canvas.UpdateLayout();
            var rtb = new RenderTargetBitmap(PreviewW * 2, PreviewH * 2, 192, 192, PixelFormats.Pbgra32);
            rtb.Render(canvas);
            rtb.Freeze();
            if (PreviewCache.Count > 200) PreviewCache.Clear();
            PreviewCache[key] = rtb;
            return rtb;
        }

        /// <summary>Where each kind sits on the sample so its effect is easy to see.</summary>
        private static Annotation SampleItem(Tool kind)
        {
            var a = new Annotation { Kind = kind, Colour = Colors.Red, Stroke = 4, Number = 1, Text = "Text", Tail = new Point(112, 66) };
            switch (kind)
            {
                case Tool.Arrow: case Tool.Line: a.A = new Point(16, 62); a.B = new Point(100, 18); break;
                case Tool.Text: a.A = new Point(14, 20); a.B = a.A; break;
                case Tool.Step: a.A = new Point(60, 38); a.B = a.A; break;
                case Tool.Callout: a.A = new Point(10, 10); a.B = new Point(84, 46); a.Text = "Hi!"; break;
                case Tool.Pen:
                    a.Points = new List<Point>();
                    for (int i = 0; i <= 24; i++) a.Points.Add(new Point(12 + i * 4, 40 + Math.Sin(i / 3.0) * 16));
                    a.A = a.Points[0]; a.B = a.Points[a.Points.Count - 1];
                    break;
                case Tool.Highlight: a.A = new Point(6, 30); a.B = new Point(96, 46); break;
                case Tool.Spotlight: a.A = new Point(30, 14); a.B = new Point(92, 58); break;
                case Tool.Magnify: a.A = new Point(58, 6); a.B = new Point(114, 62); a.Source = new Point(30, 40); break;
                default: a.A = new Point(10, 14); a.B = new Point(110, 62); break;
            }
            return a;
        }
    }
}
