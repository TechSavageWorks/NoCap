using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NoCap.Editor;

namespace NoCap
{
    /// <summary>Picture templates and tool style sets (v0.1.30).</summary>
    internal static partial class SelfTest
    {
        private static Button GalleryButton(Window d, string automation) =>
            FindChildren<Button>(d).FirstOrDefault(b => AutomationProperties.GetName(b) == automation);

        private static void Click(Button b) => b?.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

        private static void EditorTemplates(EditorWindow editor, AppSettings settings)
        {
            var dir = WorkDir("editor");
            settings.EditorPictureTemplates = null; settings.EditorStyleSets = null; settings.EditorEffects = null; settings.EditorToolStyles = null;

            // ---- picture templates: shipped ones, applying them in order ----
            var shipped = Templates.BuiltInPictures;
            Check(shipped.Count >= 8 && shipped.All(t => !t.IsEmpty && t.BuiltIn && t.Summary.Length > 0)
                  && shipped.Select(t => t.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() == shipped.Count, "NoCap ships at least eight picture templates, each named once and described (" + shipped.Count + ")");
            var pic = Solid(200, 120, Hex("#1E88E5"));
            foreach (var t in shipped)
            {
                var r = Templates.Apply(pic, t, Colors.Red, out var shift);
                Check(r != null && !SamePixels(ReadPixels(r), ReadPixels(pic)) && shift.X >= 0 && shift.Y >= 0, "picture template " + t.Name + " changes the picture (" + r?.PixelWidth + " x " + r?.PixelHeight + ")");
            }
            var framed = shipped.First(t => t.Name == "Framed");
            var byHand = ImageOps.DropShadow(ImageOps.Border(pic, framed.Border, Colors.Red), framed.Shadow);
            var together = Templates.Apply(pic, framed, Colors.Red, out var fs);
            Check(SamePixels(ReadPixels(byHand), ReadPixels(together)), "a template gives exactly the border and then the shadow added by hand");
            var expect = ImageOps.BorderShift(framed.Border); var sh = ImageOps.ShadowShift(framed.Shadow);
            Check(fs.X == expect.X + sh.X && fs.Y == expect.Y + sh.Y, "a template moves the markup by every effect's shift together (" + fs + ")");
            var tornThenBorder = new PictureTemplate { Name = "x", Torn = new TornOptions { Sides = (int)Sides.Bottom }, Border = new BorderOptions { Width = 4, Colour = "#000000", Sides = (int)Sides.Top } };
            var tb = Templates.Apply(pic, tornThenBorder, Colors.Red, out _);
            var tbp = ReadPixels(tb);
            int clearBottom = Enumerable.Range(0, tb.PixelWidth).Count(x => A(tbp[(tb.PixelHeight - 1) * tb.PixelWidth + x]) < 255);
            Check(tb.PixelHeight == 124 && clearBottom > tb.PixelWidth / 2, "torn edges come before the border (" + clearBottom + " clear in the bottom row)");

            // ---- applying one in the editor: one undo step, markup moves with the picture ----
            editor.AddTab(SampleImage(400, 260), null, "Templates", null);
            try
            {
                var arrow = new Annotation { Kind = Tool.Arrow, A = new Point(20, 20), B = new Point(120, 90), Colour = Colors.Red, Stroke = 4 };
                editor.AddAnnotation(arrow);
                int undoBefore = editor.Tabs[editor.ActiveTab].UndoStack.Count;
                Check(editor.ApplyPictureTemplate(framed), "Framed applies in the editor");
                var res = editor.CurrentImage;
                Check(res.PixelWidth == together.PixelWidth - 200 + 400 && editor.Tabs[editor.ActiveTab].UndoStack.Count == undoBefore + 1, "the template is one undo step and grows the picture (" + res.PixelWidth + " x " + res.PixelHeight + ")");
                Check(Math.Abs(arrow.A.X - (20 + fs.X)) < 0.01 && Math.Abs(arrow.A.Y - (20 + fs.Y)) < 0.01, "markup moves with the picture (" + arrow.A + ")");
                editor.Undo();
                Check(editor.CurrentImage.PixelWidth == 400 && editor.Items.Any(i => i.Kind == Tool.Arrow && Math.Abs(i.A.X - 20) < 0.01), "undo takes the whole template off, markup and all");

                // the gallery: a card per template, a live preview, Apply
                editor.PromptPictureTemplates(d =>
                {
                    var cards = FindChildren<Button>(d).Where(b => (AutomationProperties.GetName(b) ?? "").StartsWith("Picture template ", StringComparison.Ordinal)).ToList();
                    Check(cards.Count == shipped.Count, "the picture templates gallery shows every template (" + cards.Count + ")");
                    Check(!d.Accept(), "Apply needs a template picked first");
                    var before = d.Preview.Source as BitmapSource;
                    Click(GalleryButton(d, "Picture template Torn bottom"));
                    var after = d.Preview.Source as BitmapSource;
                    Check(after != null && !ReferenceEquals(before, after) && after.PixelHeight > 0, "picking a template previews it on the picture");
                    Save(Render(d), Path.Combine(dir, "picture-templates.png"));
                    Check(d.Accept(), "Apply puts the picked template on");
                });
                res = editor.CurrentImage;
                Check(res.PixelWidth > 400 && A(ReadPixels(res)[(res.PixelHeight - 1) * res.PixelWidth + res.PixelWidth / 3]) < 255, "the torn bottom from the gallery is applied (" + res.PixelWidth + " x " + res.PixelHeight + ")");
                editor.Undo();

                // saving the effects as a template
                settings.EditorEffects = new EffectSettings
                {
                    Border = new BorderOptions { Width = 5, Colour = "#43A047", Radius = 6 },
                    Shadow = new ShadowOptions { Direction = "Glow", Blur = 10, Strength = 40 },
                    Torn = new TornOptions { Sides = (int)Sides.Top },
                };
                var saved = editor.PromptSavePictureTemplate(d =>
                {
                    Check(d.Field<TextBox>("Name").Text == "My template", "a new template gets a free name");
                    Check(d.Field<CheckBox>("Use the border").IsChecked == true && d.Field<CheckBox>("Use the drop shadow").IsChecked == true && d.Field<CheckBox>("Use torn edges").IsChecked == false, "border and shadow are ticked, torn edges not");
                    d.Field<CheckBox>("Use the border").IsChecked = false; d.Field<CheckBox>("Use the drop shadow").IsChecked = false;
                    d.FlushChanged();
                    Check(!d.Accept(), "a template needs at least one effect");
                    d.Field<CheckBox>("Use the border").IsChecked = true;
                    d.Field<TextBox>("Name").Text = "Framed";
                    Check(!d.Accept(), "a shipped template's name is refused");
                    d.Field<TextBox>("Name").Text = "Green card";
                    d.FlushChanged();
                    Check(d.Preview.Source is BitmapSource pv && pv.PixelWidth > 0, "the save dialog previews the template");
                    Check(d.Accept(), "Save keeps the template");
                });
                var mine = Templates.Pictures(settings).FirstOrDefault(t => t.Name == "Green card");
                Check(saved != null && mine != null && !mine.BuiltIn && mine.Border?.Width == 5 && mine.Shadow == null && mine.Torn == null, "the saved template holds just the ticked effects");
                var round = settings.Clone();
                Check(round.EditorPictureTemplates?.Count == 1 && round.EditorPictureTemplates[0].Border?.Colour == "#43A047", "your own templates are kept in settings");
                Check(Templates.RenamePicture(settings, "Green card", "Green frame") && !Templates.RenamePicture(settings, "Green frame", "Framed")
                      && Templates.RemovePicture(settings, "Green frame") && Templates.Pictures(settings).Count == shipped.Count, "your own templates can be renamed and removed, shipped names stay taken");

                // ---- tool style sets ----
                var sets = Templates.BuiltInStyleSets;
                Check(sets.Count >= 6 && sets.All(s => s.LookFor(Tool.Arrow) != null && s.LookFor(Tool.Text) != null && s.LookFor(Tool.Callout) != null && s.LookFor(Tool.Blur) == null),
                      "NoCap ships at least six style sets covering the drawing tools and leaving blur alone (" + sets.Count + ")");
                Check(sets.Select(s => EditorWindow.StyleSetPreview(s)).Select(ReadPixels).Distinct(new PixelsEq()).Count() == sets.Count, "every style set previews differently");

                var box = new Annotation { Kind = Tool.Rectangle, A = new Point(150, 40), B = new Point(260, 120), Colour = Colors.Red, Stroke = 4 };
                editor.AddAnnotation(box);
                var blur = new Annotation { Kind = Tool.Blur, A = new Point(10, 150), B = new Point(80, 200), Stroke = 6 };
                editor.AddAnnotation(blur);
                var blurLook = ToolPresets.Current(settings, Tool.Blur).LookKey();
                var ocean = sets.First(s => s.Name == "Ocean blue");
                editor.SelectTool(Tool.Arrow);
                editor.SetSelection(new[] { box });
                int changed = editor.ApplyStyleSet(ocean, wholePicture: false);
                Check(changed == 1 && ImageOps.Hex(box.Colour) == "#1E88E5" && ImageOps.Hex(editor.Items.First(i => i.Kind == Tool.Arrow).Colour) == ImageOps.Hex(Colors.Red), "a style set restyles the selected item only (" + changed + ")");
                Check(ToolPresets.Current(settings, Tool.Arrow).Colour == "#1E88E5" && ToolPresets.Current(settings, Tool.Callout).Fill == "#E3F2FD" && ToolPresets.Current(settings, Tool.Blur).LookKey() == blurLook,
                      "a style set becomes every drawing tool's look and leaves blur's");
                Check(editor.CurrentLook(Tool.Arrow).Colour == "#1E88E5", "the tool in use takes the set's look straight away");
                editor.Undo();
                Check(editor.Items.Any(i => i.Kind == Tool.Rectangle && ImageOps.Hex(i.Colour) == ImageOps.Hex(Colors.Red)), "undo puts the item's look back");

                editor.SetSelection(new Annotation[0]);
                editor.PromptStyleSets(d =>
                {
                    var cards = FindChildren<Button>(d).Where(b => (AutomationProperties.GetName(b) ?? "").StartsWith("Style set ", StringComparison.Ordinal)).ToList();
                    Check(cards.Count == sets.Count, "the style sets gallery shows every set (" + cards.Count + ")");
                    Check(!d.Accept(), "a set must be picked first");
                    Click(GalleryButton(d, "Style set Forest green"));
                    var restyle = d.Field<CheckBox>("Restyle everything already drawn on this picture");
                    Check(restyle != null && restyle.IsEnabled && restyle.IsChecked == false, "restyling the whole picture is offered, off by default");
                    restyle.IsChecked = true;
                    Save(Render(d), Path.Combine(dir, "style-sets.png"));
                    Check(d.Accept(), "Use this set applies it");
                });
                Check(editor.Items.Where(i => i.Kind == Tool.Arrow || i.Kind == Tool.Rectangle).All(i => ImageOps.Hex(i.Colour) == "#2E7D32") && editor.Items.Where(i => i.Kind == Tool.Blur).All(i => i.Stroke == 6),
                      "Restyle everything changes every drawn item but leaves blur");
                editor.Undo();

                // saving your own set from the tools' looks
                ToolPresets.SetCurrent(settings, Tool.Step, new ToolPreset { Tool = "Step", Colour = "#FF6F00", Stroke = 5 });
                var own = editor.PromptSaveStyleSet(d =>
                {
                    Check(d.Field<TextBox>("Name").Text == "My style set", "a new style set gets a free name");
                    d.Field<TextBox>("Name").Text = "Ocean blue";
                    Check(!d.Accept(), "a shipped set's name is refused");
                    d.Field<TextBox>("Name").Text = "Team orange";
                    Check(d.Accept(), "Save keeps the set");
                });
                var ownSet = Templates.StyleSets(settings).FirstOrDefault(s => s.Name == "Team orange");
                Check(own != null && ownSet != null && !ownSet.BuiltIn && ownSet.LookFor(Tool.Step)?.Colour == "#FF6F00" && ownSet.LookFor(Tool.Arrow)?.Colour == "#2E7D32",
                      "your own set keeps every tool's look as it is now");
                Check(settings.Clone().EditorStyleSets?.Count == 1, "your own sets are kept in settings");
                Check(Templates.RemoveStyleSet(settings, "Team orange") && Templates.StyleSets(settings).Count == sets.Count, "your own sets can be removed");
            }
            finally
            {
                editor.CloseTab(editor.ActiveTab, ask: false);
                settings.EditorPictureTemplates = null; settings.EditorStyleSets = null; settings.EditorEffects = null; settings.EditorToolStyles = null;
            }
        }

        private sealed class PixelsEq : System.Collections.Generic.IEqualityComparer<int[]>
        {
            public bool Equals(int[] a, int[] b) => SamePixels(a, b);
            public int GetHashCode(int[] a) => a.Length == 0 ? 0 : a[a.Length / 2] ^ a.Length;
        }
    }
}
