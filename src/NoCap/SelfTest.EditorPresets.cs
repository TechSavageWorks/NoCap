using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NoCap.Editor;

namespace NoCap
{
    /// <summary>Tool presets with live previews, effect outlines and fit-to-window on resize.</summary>
    internal static partial class SelfTest
    {
        private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
        {
            if (root == null) yield break;
            int n = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < n; i++)
            {
                var c = VisualTreeHelper.GetChild(root, i);
                yield return c;
                foreach (var d in Descendants(c)) yield return d;
            }
        }

        private static List<string> NamedButtons(Window w, string prefix) =>
            Descendants(w).OfType<Button>().Select(b => AutomationProperties.GetName(b) ?? "").Where(n => n.StartsWith(prefix, StringComparison.Ordinal)).ToList();

        private static int Diff(BitmapSource a, BitmapSource b)
        {
            var pa = ReadPixels(a); var pb = ReadPixels(b);
            int count = 0;
            for (int i = 0; i < Math.Min(pa.Length, pb.Length); i++)
                if (Math.Abs(R(pa[i]) - R(pb[i])) + Math.Abs(G(pa[i]) - G(pb[i])) + Math.Abs(Bl(pa[i]) - Bl(pb[i])) > 24) count++;
            return count;
        }

        private static void EditorPresets(EditorWindow editor, AppSettings settings)
        {
            settings.EditorPresets = null; settings.EditorToolStyles = null;
            foreach (Tool t in Enum.GetValues(typeof(Tool)))
            {
                bool has = ToolPresets.Has(t);
                if (has) Check(ToolPresets.BuiltIn(t).Count >= 4, t + " ships with at least four presets");
            }
            Check(!ToolPresets.Has(Tool.Crop) && !ToolPresets.Has(Tool.Select) && ToolPresets.Has(Tool.Blur) && ToolPresets.Has(Tool.Spotlight), "presets are offered for drawing and effect tools only");

            // live previews: drawn by the real effect code, and different looks look different
            var plain = EditorWindow.PreviewSample();
            BitmapSource Preview(Tool t, string name) => EditorWindow.PresetPreview(ToolPresets.BuiltIn(t).First(p => p.Name == name));
            var blurLight = Preview(Tool.Blur, "Light"); var blurHeavy = Preview(Tool.Blur, "Heavy"); var frosted = Preview(Tool.Blur, "Frosted");
            Check(blurLight.PixelWidth == 240 && blurLight.PixelHeight == 144, "preset previews are sharp at 2x (" + blurLight.PixelWidth + " x " + blurLight.PixelHeight + ")");
            int lh = Diff(blurLight, blurHeavy), hf = Diff(blurHeavy, frosted);
            Check(lh > 200 && hf > 200, "blur presets preview differently: light vs heavy " + lh + " px, heavy vs frosted " + hf + " px");
            int pc = Diff(Preview(Tool.Pixelate, "Fine"), Preview(Tool.Pixelate, "Blocky"));
            Check(pc > 200, "pixelate fine vs blocky previews differ (" + pc + " px)");
            int sp = Diff(Preview(Tool.Spotlight, "Soft oval"), Preview(Tool.Spotlight, "Dark box"));
            Check(sp > 200, "spotlight presets preview differently (" + sp + " px)");
            var big = new RenderTargetBitmap(240, 144, 192, 192, PixelFormats.Pbgra32);
            var img = new Image { Source = plain, Width = 120, Height = 72 }; img.Measure(new Size(120, 72)); img.Arrange(new Rect(0, 0, 120, 72)); big.Render(img);
            int failed = 0;
            foreach (Tool t in Enum.GetValues(typeof(Tool)))
                foreach (var p in ToolPresets.BuiltIn(t))
                    if (Diff(EditorWindow.PresetPreview(p), big) < 40) { failed++; Line("  preview shows nothing: " + t + " / " + p.Name); }
            Check(failed == 0, "every shipped preset shows its effect in its preview (" + failed + " blank)");

            // the panel shows the presets as tiles, and marks the one in use
            editor.SelectTool(Tool.Blur); Pump();
            var tiles = NamedButtons(editor, "Blur preset ");
            Check(tiles.Count == ToolPresets.BuiltIn(Tool.Blur).Count && tiles.Count(n => n.EndsWith(", in use")) == 1, "blur panel shows " + tiles.Count + " preset tiles with one marked in use");
            Check(NamedButtons(editor, "Quick style ").Count == 0, "effect tools no longer show the Aa quick-style chips");
            Save(Render(editor), System.IO.Path.Combine(WorkDir("editor"), "editor-blur-presets.png"));
            editor.SelectTool(Tool.Pixelate); Pump();
            Check(NamedButtons(editor, "Pixelate preset ").Count >= 4, "pixelate panel shows its presets");

            // each tool remembers its own look
            editor.SelectTool(Tool.Blur);
            editor.ApplyPreset(ToolPresets.BuiltIn(Tool.Blur).First(p => p.Name == "Heavy"));
            Check(editor.CurrentLook(Tool.Blur).Stroke == 12, "choosing a preset sets the tool's look");
            editor.SelectTool(Tool.Arrow);
            editor.ApplyPreset(ToolPresets.BuiltIn(Tool.Arrow).First(p => p.Name == "Blue"));
            editor.SelectTool(Tool.Blur);
            Check(editor.CurrentLook(Tool.Blur).Stroke == 12, "blur keeps its preset after using another tool");
            editor.SelectTool(Tool.Arrow);
            Check(editor.CurrentLook(Tool.Arrow).Colour == "#1E88E5", "arrow keeps its own colour");
            Check(settings.Clone().EditorToolStyles.Any(s => s.Tool == "Blur" && s.Stroke == 12), "each tool's last look survives a settings round trip");
            editor.SelectTool(Tool.Blur); Pump();
            Check(NamedButtons(editor, "Blur preset Heavy, in use").Count == 1, "the last used preset is marked when the tool is picked again");

            // applying to a selection is one undo step
            var blur = new Annotation { Kind = Tool.Blur, A = new Point(100, 100), B = new Point(220, 160), Stroke = 3 };
            editor.AddAnnotation(blur);
            editor.SelectTool(Tool.Select);
            editor.SetSelection(new[] { blur });
            editor.ApplyPreset(ToolPresets.BuiltIn(Tool.Blur).First(p => p.Name == "Frosted"));
            var styled = editor.Items.Last();
            Check(styled.Stroke == 16 && styled.Fill.A > 0, "a preset restyles the selected blur (strength and frost tint)");
            var withTint = editor.RenderFinal();
            editor.Undo();
            Check(editor.Items.Last().Stroke == 3 && editor.Items.Last().Fill.A == 0, "a preset change is one undo step");
            Check(Diff(withTint, editor.RenderFinal()) > 100, "the frost tint shows in the saved image");
            editor.Undo();

            // save, rename, move, remove, restore
            editor.SelectTool(Tool.Blur);
            editor.SetStroke(8);
            var mine = editor.SavePreset(Tool.Blur, "Self-test blur");
            var list = editor.PresetsFor(Tool.Blur).ToList();
            Check(mine != null && list.Last().Name == "Self-test blur" && list.Last().Stroke == 8 && list.Count == ToolPresets.BuiltIn(Tool.Blur).Count + 1, "save as preset adds the current look at the end");
            Check(settings.Clone().EditorPresets.Any(p => p.Name == "Self-test blur"), "saved preset survives a settings round trip");
            editor.MovePreset(Tool.Blur, "Self-test blur", -1);
            list = editor.PresetsFor(Tool.Blur).ToList();
            Check(list[list.Count - 2].Name == "Self-test blur", "a preset can be moved");
            Check(editor.RenamePreset(Tool.Blur, "Self-test blur", "Mine") && editor.PresetsFor(Tool.Blur).Any(p => p.Name == "Mine"), "a preset can be renamed");
            Check(!editor.RenamePreset(Tool.Blur, "Mine", "heavy"), "renaming refuses a name already used");
            editor.RemovePreset(Tool.Blur, "Light");
            Check(editor.PresetsFor(Tool.Blur).All(p => p.Name != "Light"), "a shipped preset can be removed");
            Check(ToolPresets.BuiltIn(Tool.Pixelate).Count == editor.PresetsFor(Tool.Pixelate).Count, "other tools keep their own lists");
            editor.RestorePresets(Tool.Blur);
            Check(!ToolPresets.IsCustomised(settings, Tool.Blur) && editor.PresetsFor(Tool.Blur).Any(p => p.Name == "Light"), "the shipped presets can be restored");

            // spotlight dim and highlight strength are part of the look and the project file
            editor.SelectTool(Tool.Spotlight);
            editor.ApplyPreset(ToolPresets.BuiltIn(Tool.Spotlight).First(p => p.Name == "Dark box"));
            var look = editor.CurrentLook(Tool.Spotlight);
            Check(look.Amount == 80 && look.Shape == "Rectangle", "spotlight preset sets its dim and shape");
            settings.EditorPresets = null; settings.EditorToolStyles = null;
            editor.SelectTool(Tool.Arrow);
        }

        private static void EditorOutlines(EditorWindow editor, AppSettings settings)
        {
            Check(!new AppSettings().EditorEffectOutlines, "effect area borders are off by default");
            Check(!AppSettings.FromJson("{\"EditorEffectOutlines\":true}").EditorEffectOutlines, "settings saved with the old always-on border start with it off");
            Check(AppSettings.FromJson("{\"EditorEffectBorders\":true}").EditorEffectOutlines, "a border turned on is kept");
            settings.EditorEffectOutlines = false;
            foreach (var k in new[] { Tool.Pixelate, Tool.Blur, Tool.Spotlight, Tool.Highlight })
            {
                editor.SelectTool(k); Pump();
                Check(editor.HasPanelCheck(EditorWindow.GuideText), k + " settings have the editor guide on/off");
            }
            editor.SelectTool(Tool.Arrow); Pump();
            Check(!editor.HasPanelCheck(EditorWindow.GuideText), "arrow settings have no editor guide on/off");
            editor.SetEffectBorders(true);
            Check(settings.EditorEffectOutlines, "the tool panel turns the border on");
            settings.EditorEffectOutlines = true;
            var items = new[]
            {
                new Annotation { Kind = Tool.Blur, A = new Point(40, 40), B = new Point(200, 120), Stroke = 6 },
                new Annotation { Kind = Tool.Pixelate, A = new Point(260, 40), B = new Point(420, 120), Stroke = 6 },
                new Annotation { Kind = Tool.Highlight, A = new Point(40, 200), B = new Point(200, 230), Colour = Hex("#FFEB3B") },
                new Annotation { Kind = Tool.Arrow, A = new Point(500, 300), B = new Point(600, 360), Colour = Colors.Red, Stroke = 4 },
            };
            var before = editor.RenderFinal();
            foreach (var a in items) editor.AddAnnotation(a);
            editor.SelectTool(Tool.Select);
            editor.SetSelection(new Annotation[0]);
            Pump();
            Check(editor.EffectOutlineCount == 6, "blur, pixelate and highlight areas get an editor outline, arrows don't (" + editor.EffectOutlineCount + " lines)");
            var withOutlines = editor.RenderFinal();
            Save(Render(editor), System.IO.Path.Combine(WorkDir("editor"), "editor-effect-outlines.png"));
            settings.EditorEffectOutlines = false;
            editor.SetSelection(new Annotation[0]);
            Pump();
            Check(editor.EffectOutlineCount == 0, "outlines can be turned off");
            var without = editor.RenderFinal();
            Check(Diff(withOutlines, without) == 0, "outlines are never part of the saved or copied image");
            var px = ReadPixels(withOutlines); int w = withOutlines.PixelWidth;
            var bpx = ReadPixels(before);
            Check(Px(px, w, 40, 80) == Px(bpx, w, 40, 80) || Math.Abs(R(Px(px, w, 40, 80)) - R(Px(bpx, w, 40, 80))) < 40, "the area's edge in the saved image has no line drawn on it");
            settings.EditorEffectOutlines = true;
            for (int i = 0; i < items.Length; i++) editor.Undo();
            editor.SelectTool(Tool.Arrow);
        }

        /// <summary>Real borders: every tool that can have one gets colour, width and line style, kept per tool, in presets and in project files.</summary>
        private static void EditorBorders(EditorWindow editor, AppSettings settings)
        {
            settings.EditorToolStyles = null; settings.EditorStampLook = null;
            foreach (var k in new[] { Tool.Pixelate, Tool.Blur, Tool.Highlight, Tool.Spotlight, Tool.Text, Tool.Step, Tool.Stamp })
            {
                editor.SelectTool(k); Pump();
                Check(editor.HasPanelSection("Border"), k + " settings have a Border section");
            }
            foreach (var k in new[] { Tool.Rectangle, Tool.Ellipse, Tool.Callout, Tool.Magnify })
            {
                editor.SelectTool(k); Pump();
                Check(editor.HasPanelSection("Outline style") && !editor.HasPanelSection("Border"), k + " settings have an outline style (their line is their border)");
            }
            editor.SelectTool(Tool.Arrow); Pump();
            Check(!editor.HasPanelSection("Border") && !editor.HasPanelSection("Outline style"), "arrow settings have no border");

            Check(new Annotation { Kind = Tool.Step }.HasBorder && new Annotation { Kind = Tool.Step }.BorderColour == Colors.White, "a numbered step keeps its white ring by default");
            Check(!new Annotation { Kind = Tool.Pixelate }.HasBorder && !new Annotation { Kind = Tool.Arrow, BorderColour = Colors.Red }.HasBorder, "other items have no border unless one is chosen, and arrows never do");

            // the tool remembers its border; a new item gets it; another tool doesn't
            editor.SelectTool(Tool.Pixelate); Pump();
            editor.SetBorder(Colors.White); editor.SetBorderWidth(4); editor.SetBorderLine(LineStyle.Dashed); Pump();
            Check(editor.HasPanelSection("Border width") && editor.HasPanelSection("Border style"), "width and style show once a border is on");
            var look = editor.CurrentLook(Tool.Pixelate);
            Check(look.Border == "#FFFFFF" && look.BorderWidth == 4 && look.Line == "Dashed", "pixelate remembers its border (" + look.Border + ", " + look.BorderWidth + ", " + look.Line + ")");
            editor.SelectTool(Tool.Blur); Pump();
            Check(string.IsNullOrEmpty(editor.CurrentLook(Tool.Blur).Border), "blur keeps its own border (none)");
            editor.SelectTool(Tool.Step); Pump();
            editor.SetBorder(Colors.Transparent); Pump();
            Check(editor.CurrentLook(Tool.Step).Border == "none", "a step's ring can be turned off");
            editor.SelectTool(Tool.Pixelate); Pump();
            Check(editor.CurrentLook(Tool.Pixelate).Border == "#FFFFFF", "switching back brings the border back");
            Check(settings.Clone().EditorToolStyles.Any(t => t.Tool == "Pixelate" && t.Border == "#FFFFFF" && t.BorderWidth == 4), "tool borders survive a settings round trip");
            editor.SelectTool(Tool.Stamp); Pump();
            editor.SetBorder(Hex("#E53935"));
            Check(settings.EditorStampLook?.Border == "#E53935", "the stamp tool remembers its border");

            // presets carry it, and it counts as part of the look
            var plain = ToolPresets.BuiltIn(Tool.Pixelate)[0];
            var framed = plain.Copy(); framed.Border = "#FFFFFF"; framed.BorderWidth = 4;
            Check(plain.LookKey() != framed.LookKey(), "a border makes a different look");
            var probe = new Annotation { Kind = Tool.Pixelate };
            framed.ApplyTo(probe);
            Check(probe.HasBorder && probe.BorderWidth == 4 && ToolPreset.From(probe).LookKey() == framed.LookKey(), "a preset with a border applies and reads back the same");
            var oldStep = new Annotation { Kind = Tool.Step, BorderColour = Colors.Transparent };
            new ToolPreset { Tool = "Step", Colour = "#E53935", Stroke = 4 }.ApplyTo(oldStep);
            Check(oldStep.BorderColour == Colors.White, "a step look saved before borders existed still has the white ring");

            // drawn into the picture
            var box = new Annotation { Kind = Tool.Pixelate, A = new Point(300, 300), B = new Point(420, 380), Stroke = 6 };
            var boxed = box.Clone(); boxed.BorderColour = Colors.White; boxed.BorderWidth = 4;
            var hl = new Annotation { Kind = Tool.Highlight, A = new Point(500, 300), B = new Point(620, 340), Colour = Hex("#FFEB3B"), BorderColour = Hex("#1E88E5"), BorderWidth = 3 };
            var spot = new Annotation { Kind = Tool.Spotlight, A = new Point(640, 40), B = new Point(820, 160), Shape = ShapeKind.Rectangle, BorderColour = Hex("#E53935"), BorderWidth = 4 };
            var text = new Annotation { Kind = Tool.Text, A = new Point(40, 420), Text = "Framed", Colour = Hex("#212121"), Stroke = 3, FontPx = 20, BorderColour = Hex("#43A047"), BorderWidth = 3 };
            var rect = new Annotation { Kind = Tool.Rectangle, A = new Point(40, 300), B = new Point(200, 380), Colour = Hex("#E53935"), Stroke = 4, BorderLine = LineStyle.Dotted };
            var before = editor.RenderFinal();
            editor.AddAnnotation(spot); // first, so it dims the picture and not the other items
            editor.AddAnnotation(box);
            var plainPx = ReadPixels(editor.RenderFinal());
            editor.Undo();
            foreach (var a in new[] { boxed, hl, text, rect }) editor.AddAnnotation(a);
            editor.SetSelection(new Annotation[0]); Pump();
            var final = editor.RenderFinal();
            var px = ReadPixels(final); int w = final.PixelWidth;
            Check(Near(Px(px, w, 301, 340), Colors.White, 12) && !Near(Px(plainPx, w, 301, 340), Colors.White, 12), "a pixelate border is drawn into the saved picture");
            Check(Near(Px(px, w, 360, 340), Color.FromRgb(R(Px(plainPx, w, 360, 340)), G(Px(plainPx, w, 360, 340)), Bl(Px(plainPx, w, 360, 340))), 3), "the border doesn't change the inside");
            Check(Near(Px(px, w, 501, 320), Hex("#1E88E5"), 20), "a highlight border is drawn");
            Check(Near(Px(px, w, 640, 100), Hex("#E53935"), 30), "a spotlight border is drawn round the lit part");
            var tb = text.Bounds;
            Check(Near(Px(px, w, (int)tb.X + 1, (int)(tb.Y + tb.Height / 2)), Hex("#43A047"), 60), "text gets a box border");
            Save(final, System.IO.Path.Combine(WorkDir("editor"), "editor-borders.png"));
            Save(Render(editor), System.IO.Path.Combine(WorkDir("editor"), "editor-borders-window.png"));

            // project files keep borders, a turned-off step ring and line styles
            var path = System.IO.Path.Combine(WorkDir("editor"), "borders.nocap");
            var noRing = new Annotation { Kind = Tool.Step, A = new Point(700, 400), Number = 1, Colour = Hex("#E53935"), Stroke = 4, BorderColour = Colors.Transparent };
            ProjectFile.Save(path, before, new[] { boxed, hl, spot, text, rect, noRing, new Annotation { Kind = Tool.Step, A = new Point(760, 400), Number = 2, Colour = Hex("#E53935"), Stroke = 4 } }, null, "Borders");
            var back = ProjectFile.Load(path).Items;
            Check(back.Count == 7 && back[0].BorderColour == Colors.White && back[0].BorderWidth == 4 && back[1].BorderColour == Hex("#1E88E5")
                  && back[3].BorderColour == Hex("#43A047") && back[4].BorderLine == LineStyle.Dotted, "project files keep borders and line styles");
            Check(!back[5].HasBorder && back[6].BorderColour == Colors.White, "a step with its ring off stays off; one with the usual ring keeps it");

            // dash length, gap and dot spacing
            editor.SelectTool(Tool.Rectangle); Pump();
            editor.SetBorderLine(LineStyle.Solid); Pump();
            Check(!editor.HasPanelSection("Dash length") && !editor.HasPanelSection("Dot spacing"), "a solid outline has no dash settings");
            editor.SetBorderLine(LineStyle.Dashed); Pump();
            Check(editor.HasPanelSection("Dash length") && editor.HasPanelSection("Gap between dashes"), "a dashed outline shows dash length and gap");
            editor.SetDash(12, 6); Pump();
            var dl = editor.CurrentLook(Tool.Rectangle);
            Check(dl.Line == "Dashed" && dl.DashLength == 12 && dl.DashGap == 6, "the rectangle remembers its dash length and gap (" + dl.DashLength + ", " + dl.DashGap + ")");
            editor.SetBorderLine(LineStyle.Dotted); Pump();
            Check(editor.HasPanelSection("Dot spacing") && !editor.HasPanelSection("Dash length"), "a dotted outline shows dot spacing");
            editor.SetDash(null, 10); Pump();
            Check(editor.CurrentLook(Tool.Rectangle).DashGap == 10, "dot spacing is kept");
            var dashedRect = new Annotation { Kind = Tool.Rectangle, A = new Point(10, 10), B = new Point(110, 60), Colour = Colors.Red, Stroke = 4, BorderLine = LineStyle.Dashed, DashLength = 12, DashGap = 6 };
            var arr = (dashedRect.Render(before) as System.Windows.Shapes.Shape)?.StrokeDashArray;
            Check(arr != null && arr.Count == 2 && Math.Abs(arr[0] - 3) < 0.01 && Math.Abs(arr[1] - 1.5) < 0.01, "a 12 px dash and 6 px gap on a 4 px line draw as 3 and 1.5 line widths");
            var auto = Annotation.DashArray(LineStyle.Dashed, 0, 0, 4);
            Check(auto[0] == 3 && auto[1] == 2, "Auto keeps the usual 3 on, 2 off");
            var dots = Annotation.DashArray(LineStyle.Dotted, 0, 20, 4);
            Check(dots[0] == 0 && Math.Abs(dots[1] - 5) < 0.01 && Annotation.DashArray(LineStyle.Dotted, 0, 1, 4)[1] > 1, "dot spacing is centre to centre, never so tight the dots merge");
            Check(Annotation.DashArray(LineStyle.Solid, 12, 6, 4) == null, "solid ignores dash settings");
            var probe2 = new Annotation { Kind = Tool.Highlight };
            new ToolPreset { Tool = "Highlight", Colour = "#FFEB3B", Border = "#212121", Line = "Dashed", DashLength = 8, DashGap = 4 }.ApplyTo(probe2);
            Check(probe2.DashLength == 8 && probe2.DashGap == 4 && ToolPreset.From(probe2).LookKey() != ToolPreset.From(new Annotation { Kind = Tool.Highlight, BorderColour = Hex("#212121"), BorderLine = LineStyle.Dashed }).LookKey(),
                "presets carry dash length and gap, and they are part of the look");
            var dashPath = System.IO.Path.Combine(WorkDir("editor"), "dashes.nocap");
            ProjectFile.Save(dashPath, before, new[] { dashedRect }, null, "Dashes");
            var dashBack = ProjectFile.Load(dashPath).Items;
            Check(dashBack.Count == 1 && dashBack[0].DashLength == 12 && dashBack[0].DashGap == 6 && dashBack[0].BorderLine == LineStyle.Dashed, "project files keep dash length and gap");
            editor.SetBorderLine(LineStyle.Solid); editor.SetDash(0, 0);

            for (int i = 0; i < 5; i++) editor.Undo();
            settings.EditorToolStyles = null; settings.EditorStampLook = null;
            editor.SelectTool(Tool.Arrow); Pump();
        }

        private static void EditorFit(EditorWindow editor)
        {
            var oldW = editor.Width; var oldH = editor.Height;
            editor.FitToWindow(); Pump();
            Check(editor.FollowsWindow && editor.Zoom <= 1.0001, "fit to window never enlarges past 100% (" + Math.Round(editor.Zoom * 100) + "%)");
            editor.Width = 760; editor.Height = 560; Pump();
            var small = editor.Zoom;
            Check(small < 0.95, "making the editor smaller scales the picture down to fit (" + Math.Round(small * 100) + "%)");
            editor.Width = 1100; editor.Height = 800; Pump();
            Check(editor.Zoom > small, "making it bigger again scales the picture back up (" + Math.Round(editor.Zoom * 100) + "%)");
            editor.Width = 3000; editor.Height = 2000; Pump();
            Check(editor.Zoom <= 1.0001, "a big window still shows the picture at 100% at most");
            editor.ZoomTo(0.5); Pump();
            editor.Width = 800; editor.Height = 600; Pump();
            Check(!editor.FollowsWindow && Math.Abs(editor.Zoom - 0.5) < 0.001, "after zooming by hand the zoom stays put when the window changes");
            editor.FitToWindow(); Pump();
            Check(editor.FollowsWindow, "Fit to window follows the window again");
            editor.Width = oldW; editor.Height = oldH; Pump();
        }
    }
}
