using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NoCap.Ui;

namespace NoCap.Editor
{
    /// <summary>Picture templates (torn edges, border and shadow in one click) and tool style sets (a look for every drawing tool at once).</summary>
    internal sealed partial class EditorWindow
    {
        // ---------- picture templates ----------

        public IReadOnlyList<PictureTemplate> PictureTemplates => Templates.Pictures(_settings);

        /// <summary>Applies a picture template to the picture (one undo step); markup moves with the picture.</summary>
        public bool ApplyPictureTemplate(PictureTemplate t)
        {
            if (t == null || t.IsEmpty) return false;
            CommitText();
            var img = Templates.Apply(_doc.Image, t, _colour, out var shift);
            if (img == null || ReferenceEquals(img, _doc.Image)) return false;
            ReplaceImage(img, Shifted(shift));
            Flash(t.Name);
            return true;
        }

        /// <summary>The effects last set up in the Border, Drop shadow and Torn edges dialogs as a template.</summary>
        internal PictureTemplate TemplateFromEffects(string name, bool torn, bool border, bool shadow)
        {
            var e = Effects;
            var b = border ? e.Border.Copy() : null;
            if (b != null && string.IsNullOrEmpty(b.Colour)) b.Colour = ImageOps.Hex(_colour); // keep the colour it has now
            return new PictureTemplate { Name = (name ?? "").Trim(), Torn = torn ? e.Torn.Copy() : null, Border = b, Shadow = shadow ? e.Shadow.Copy() : null };
        }

        internal void PromptPictureTemplates() => PromptPictureTemplates(null);

        /// <summary>The picture templates gallery: each one previewed on this picture. <paramref name="drive"/> (self-test) works the open dialog.</summary>
        internal void PromptPictureTemplates(Action<OptionsDialog> drive)
        {
            CommitText();
            var d = new OptionsDialog(this, "Picture templates", "Apply",
                "A finished look for the whole picture in one click. Click a template to see it on your picture, then Apply (or double-click it).") { Width = 640 };
            var preview = d.AddPreview(580, 190);
            var small = EffectPreviewSource(out double f);
            double tf = Math.Min(1.0, Math.Min(132.0 / small.PixelWidth, 76.0 / small.PixelHeight));
            var thumb = tf >= 1 ? small : Frozen(new TransformedBitmap(small, new ScaleTransform(tf, tf)));
            var gallery = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
            d.AddWide(new ScrollViewer { Content = gallery, MaxHeight = 330, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
            PictureTemplate chosen = null;
            var cards = new List<(Border Card, string Name)>();

            void Choose(PictureTemplate t)
            {
                chosen = t;
                preview.Source = t == null ? small : Templates.Apply(small, Templates.Scaled(t, f), _colour, out _);
                foreach (var c in cards) MarkCard(c.Card, t != null && c.Name == t.Name);
            }

            void Build()
            {
                gallery.Children.Clear(); cards.Clear();
                foreach (var t in Templates.Pictures(_settings))
                {
                    var template = t;
                    var image = Templates.Apply(thumb, Templates.Scaled(t, f * tf), _colour, out _);
                    var b = GalleryCard(image, t.Name, 150, 92, "Picture template " + t.Name,
                        t.Name + "\n" + t.Summary + (t.BuiltIn ? "" : "\nRight-click to rename or remove"), out var card);
                    cards.Add((card, t.Name));
                    b.Click += (s, e) => Choose(template);
                    b.MouseDoubleClick += (s, e) => { Choose(template); d.Accept(); };
                    if (!t.BuiltIn)
                    {
                        void Menu()
                        {
                            var m = new PopupMenu(b);
                            m.Item("Rename…", () => { if (PromptRename("Rename template", template.Name, n => Templates.RenamePicture(_settings, template.Name, n))) Build(); });
                            m.Item("Remove", () => { Templates.RemovePicture(_settings, template.Name); SaveSettings(); if (chosen?.Name == template.Name) Choose(null); Build(); });
                            m.Show();
                        }
                        b.MouseRightButtonUp += (s, e) => { Menu(); e.Handled = true; };
                        b.KeyDown += (s, e) => { if (e.Key == Key.Apps || (e.Key == Key.F10 && Keyboard.Modifiers == ModifierKeys.Shift)) { Menu(); e.Handled = true; } };
                    }
                    gallery.Children.Add(b);
                }
                if (chosen != null) Choose(cards.Any(c => c.Name == chosen.Name) ? chosen : null);
            }

            d.AddFooterButton("Save my effects as a template…", () =>
            {
                var saved = PromptSavePictureTemplate(null);
                if (saved == null) return;
                Build();
                Choose(Templates.Pictures(_settings).FirstOrDefault(p => p.Name == saved.Name));
            });
            Build();
            d.Changed += () => { if (chosen == null) preview.Source = small; };
            d.Validate = () => chosen != null;
            if (!RunEffectDialog(d, drive) || chosen == null) return;
            ApplyPictureTemplate(chosen);
        }

        /// <summary>
        /// Saves the effects last set up in Border, Drop shadow and Torn edges as a picture template, with a preview.
        /// Returns the saved template, or null when cancelled.
        /// </summary>
        internal PictureTemplate PromptSavePictureTemplate(Action<OptionsDialog> drive)
        {
            var d = new OptionsDialog(this, "Save picture template", "Save",
                "Saves the effects as you last set them up in Border, Drop shadow and Torn edges (Effects menu), so you can put them all on a picture with one click. Tick the ones this template should use.");
            var preview = d.AddPreview();
            var name = d.AddText("Name", Templates.NewName(Templates.Pictures(_settings).Select(p => p.Name), "My template"));
            var torn = d.AddCheck("Use torn edges", false);
            var border = d.AddCheck("Use the border", true);
            var shadow = d.AddCheck("Use the drop shadow", true);
            var small = EffectPreviewSource(out double f);
            PictureTemplate Read() => TemplateFromEffects(name.Text, torn.IsChecked == true, border.IsChecked == true, shadow.IsChecked == true);
            d.Changed += () =>
            {
                var t = Read();
                preview.Source = t.IsEmpty ? small : Templates.Apply(small, Templates.Scaled(t, f), _colour, out _);
            };
            PictureTemplate chosen = null;
            d.Validate = () =>
            {
                var t = Read();
                if (t.Name.Length == 0) { name.Focus(); return false; }
                if (t.IsEmpty) { border.Focus(); return false; }
                if (Templates.BuiltInPictures.Any(p => string.Equals(p.Name, t.Name, StringComparison.OrdinalIgnoreCase))) { Flash("NoCap already has a template with that name"); name.Focus(); name.SelectAll(); return false; }
                chosen = t;
                return true;
            };
            if (!RunEffectDialog(d, drive) || chosen == null) return null;
            if (!Templates.SavePicture(_settings, chosen)) return null;
            SaveSettings();
            Flash("Template saved");
            return chosen;
        }

        // ---------- tool style sets ----------

        public IReadOnlyList<StyleSet> StyleSets => Templates.StyleSets(_settings);

        /// <summary>
        /// Makes the set's looks every tool's look, restyles the selected items (or, with <paramref name="wholePicture"/>, every
        /// item on the picture) in one undo step, and returns how many items changed.
        /// </summary>
        public int ApplyStyleSet(StyleSet set, bool wholePicture)
        {
            if (set == null) return 0;
            CommitText();
            foreach (Tool t in Enum.GetValues(typeof(Tool)))
            {
                var look = set.LookFor(t);
                if (look != null) ToolPresets.SetCurrent(_settings, t, look);
            }
            var targets = (wholePicture ? _doc.Items : _selection).Where(a => !a.IsPiece && set.LookFor(a.Kind) != null).ToList();
            if (targets.Count > 0)
                Commit(() =>
                {
                    foreach (var a in targets)
                    {
                        var src = a.SourceRect; var mode = a.Mode;
                        set.LookFor(a.Kind).ApplyTo(a);
                        if (a.Kind == Tool.Magnify && a.Mode != mode) PlaceMagnifierFor(a, src);
                    }
                });
            if (ToolPresets.Has(_tool)) LoadToolStyle(_tool);
            _saveSettings?.Invoke();
            RefreshProperties();
            Flash(set.Name);
            return targets.Count;
        }

        /// <summary>Every tool's look now as a style set.</summary>
        internal StyleSet CurrentStyleSet(string name)
        {
            SaveToolStyle();
            var looks = Enum.GetValues(typeof(Tool)).Cast<Tool>().Where(ToolPresets.Has).Select(t =>
            {
                var p = t == _tool ? CurrentLook(t) : ToolPresets.Current(_settings, t);
                p.Tool = t.ToString(); p.Name = (name ?? "").Trim();
                return p;
            }).ToList();
            return new StyleSet { Name = (name ?? "").Trim(), Looks = looks };
        }

        internal void PromptStyleSets() => PromptStyleSets(null);

        /// <summary>The tool style sets gallery. <paramref name="drive"/> (self-test) works the open dialog.</summary>
        internal void PromptStyleSets(Action<OptionsDialog> drive)
        {
            CommitText();
            var d = new OptionsDialog(this, "Tool style sets", "Use this set",
                "Sets the look of every drawing tool at once: arrows, lines, shapes, pen, highlighter, text, callouts, steps and the magnifier. Blur, pixelate and spotlight keep theirs. Selected items take the new look too.") { Width = 640 };
            var gallery = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
            d.AddWide(new ScrollViewer { Content = gallery, MaxHeight = 360, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
            var restyle = d.AddCheck("Restyle everything already drawn on this picture", false);
            restyle.IsEnabled = _doc.Items.Any(a => !a.IsPiece && ToolPresets.Has(a.Kind));
            StyleSet chosen = null;
            var cards = new List<(Border Card, string Name)>();

            void Choose(StyleSet s)
            {
                chosen = s;
                foreach (var c in cards) MarkCard(c.Card, s != null && c.Name == s.Name);
            }

            void Build()
            {
                gallery.Children.Clear(); cards.Clear();
                foreach (var s in Templates.StyleSets(_settings))
                {
                    var set = s;
                    var b = GalleryCard(StyleSetPreview(s), s.Name, 150, 90, "Style set " + s.Name, s.Name + (s.BuiltIn ? "" : "\nRight-click to rename or remove"), out var card);
                    cards.Add((card, s.Name));
                    b.Click += (o, e) => Choose(set);
                    b.MouseDoubleClick += (o, e) => { Choose(set); d.Accept(); };
                    if (!s.BuiltIn)
                    {
                        void Menu()
                        {
                            var m = new PopupMenu(b);
                            m.Item("Rename…", () => { if (PromptRename("Rename style set", set.Name, n => Templates.RenameStyleSet(_settings, set.Name, n))) Build(); });
                            m.Item("Remove", () => { Templates.RemoveStyleSet(_settings, set.Name); SaveSettings(); if (chosen?.Name == set.Name) Choose(null); Build(); });
                            m.Show();
                        }
                        b.MouseRightButtonUp += (o, e) => { Menu(); e.Handled = true; };
                        b.KeyDown += (o, e) => { if (e.Key == Key.Apps || (e.Key == Key.F10 && Keyboard.Modifiers == ModifierKeys.Shift)) { Menu(); e.Handled = true; } };
                    }
                    gallery.Children.Add(b);
                }
                if (chosen != null) Choose(cards.Any(c => c.Name == chosen.Name) ? chosen : null);
            }

            d.AddFooterButton("Save my tool looks as a set…", () =>
            {
                var saved = PromptSaveStyleSet(null);
                if (saved == null) return;
                Build();
                Choose(Templates.StyleSets(_settings).FirstOrDefault(x => x.Name == saved.Name));
            });
            Build();
            d.Validate = () => chosen != null;
            if (!RunEffectDialog(d, drive) || chosen == null) return;
            ApplyStyleSet(chosen, restyle.IsChecked == true);
        }

        /// <summary>Saves every tool's current look as a style set. Returns it, or null when cancelled.</summary>
        internal StyleSet PromptSaveStyleSet(Action<OptionsDialog> drive)
        {
            var d = new OptionsDialog(this, "Save style set", "Save",
                "Saves the look every tool has now (colour, line, fill, font, shadow, shape) as one set, so you can switch all your tools to it with one click.");
            var name = d.AddText("Name", Templates.NewName(Templates.StyleSets(_settings).Select(s => s.Name), "My style set"));
            StyleSet chosen = null;
            d.Validate = () =>
            {
                var n = (name.Text ?? "").Trim();
                if (n.Length == 0) { name.Focus(); return false; }
                if (Templates.BuiltInStyleSets.Any(s => string.Equals(s.Name, n, StringComparison.OrdinalIgnoreCase))) { Flash("NoCap already has a set with that name"); name.Focus(); name.SelectAll(); return false; }
                chosen = CurrentStyleSet(n);
                return true;
            };
            if (!RunEffectDialog(d, drive) || chosen == null) return null;
            if (!Templates.SaveStyleSet(_settings, chosen)) return null;
            SaveSettings();
            Flash("Style set saved");
            return chosen;
        }

        private const int SetPreviewW = 120, SetPreviewH = 72;

        /// <summary>An arrow, a box, a step, a highlight and a label drawn with the set's looks by the real drawing code.</summary>
        internal static BitmapSource StyleSetPreview(StyleSet set)
        {
            var canvas = new Canvas { Width = SetPreviewW, Height = SetPreviewH, ClipToBounds = true };
            var bg = new Border { Width = SetPreviewW, Height = SetPreviewH, Background = new SolidColorBrush(Color.FromRgb(0xF7, 0xF9, 0xFA)) };
            canvas.Children.Add(bg);
            var sample = PreviewSample();
            void Draw(Tool kind, Point a, Point b, Action<Annotation> tweak = null)
            {
                var look = set.LookFor(kind);
                if (look == null) return;
                var item = new Annotation { Kind = kind, A = a, B = b, Number = 1, Text = "Note" };
                look.ApplyTo(item);
                tweak?.Invoke(item);
                canvas.Children.Add(item.Render(sample));
            }
            Draw(Tool.Highlight, new Point(8, 46), new Point(62, 60));
            Draw(Tool.Rectangle, new Point(64, 8), new Point(112, 36), a => a.Stroke = Math.Min(a.Stroke, 5));
            Draw(Tool.Arrow, new Point(14, 64), new Point(60, 26), a => a.Stroke = Math.Min(a.Stroke, 6));
            Draw(Tool.Step, new Point(18, 18), new Point(18, 18), a => a.Stroke = Math.Min(a.Stroke, 4));
            Draw(Tool.Text, new Point(70, 44), new Point(70, 44), a => { a.FontPx = 13; a.Stroke = Math.Min(a.Stroke, 3); });
            canvas.Measure(new Size(SetPreviewW, SetPreviewH));
            canvas.Arrange(new Rect(0, 0, SetPreviewW, SetPreviewH));
            canvas.UpdateLayout();
            var rtb = new RenderTargetBitmap(SetPreviewW * 2, SetPreviewH * 2, 192, 192, PixelFormats.Pbgra32);
            rtb.Render(canvas);
            rtb.Freeze();
            return rtb;
        }

        // ---------- gallery parts ----------

        private static BitmapSource Frozen(BitmapSource b) { b.Freeze(); return b; }

        /// <summary>A gallery card: a picture on a checkerboard-free panel and its name underneath.</summary>
        private static Button GalleryCard(ImageSource image, string name, double width, double height, string automation, string tip, out Border card)
        {
            var img = new Image { Source = image, Width = width - 12, Height = height, Stretch = Stretch.Uniform };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            var frame = new Border { CornerRadius = new CornerRadius(4), ClipToBounds = true, Child = img, BorderThickness = new Thickness(1) };
            frame.SetResourceReference(Border.BorderBrushProperty, "Nc.Line");
            frame.SetResourceReference(Border.BackgroundProperty, "Nc.Raised");
            var label = new TextBlock { Text = name, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(1, 4, 1, 0), HorizontalAlignment = HorizontalAlignment.Center };
            label.SetResourceReference(TextBlock.ForegroundProperty, "Nc.Text");
            var stack = new StackPanel();
            stack.Children.Add(frame); stack.Children.Add(label);
            card = new Border { CornerRadius = new CornerRadius(6), Padding = new Thickness(5), BorderThickness = new Thickness(1), Child = stack };
            MarkCard(card, false);
            var b = new Button { Content = card, Padding = new Thickness(0), Margin = new Thickness(0, 0, 8, 8), Width = width, Template = PopupMenu.FlatTemplate(), ToolTip = tip, Tag = name };
            AutomationName(b, automation);
            return b;
        }

        private static void MarkCard(Border card, bool on)
        {
            card.BorderThickness = new Thickness(on ? 2 : 1);
            card.Margin = new Thickness(on ? 0 : 1);
            card.SetResourceReference(Border.BorderBrushProperty, on ? "Nc.Accent" : "Nc.Line");
            card.SetResourceReference(Border.BackgroundProperty, on ? "Nc.AccentSoft" : "Nc.Panel");
        }

        /// <summary>Asks for a new name; <paramref name="rename"/> returns false when the name is taken.</summary>
        private bool PromptRename(string title, string oldName, Func<string, bool> rename)
        {
            var d = new OptionsDialog(this, title, "Rename");
            var name = d.AddText("Name", oldName);
            d.Validate = () => !string.IsNullOrWhiteSpace(name.Text);
            if (d.ShowDialog() != true) return false;
            if (!rename(name.Text)) { Flash("That name is already used"); return false; }
            SaveSettings();
            return true;
        }

        // ---------- sidebar ----------

        private void TemplatesSection()
        {
            var p = Section("Templates");
            p.Children.Add(SmallButton("Picture templates", EditorIcons.Effects, "Picture templates: a border, shadow or torn edge for the whole picture in one click", () => PromptPictureTemplates()));
            p.Children.Add(SmallButton("Tool style sets", EditorIcons.Styles, "Tool style sets: one look for every drawing tool at once", () => PromptStyleSets()));
        }
    }
}
