using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using NoCap.Editor;

namespace NoCap
{
    // v0.1.11: round tools drawn from the centre (Alt corner to corner, Shift round), spotlight and magnifier shapes
    // (ellipse, rectangle, rounded, freeform) and the magnifier's callout and in-place styles.
    internal static partial class SelfTest
    {
        private const int FW = 600, FH = 400;

        private static void TestFocusTools(AppSettings settings)
        {
            var picture = FocusGradient(FW, FH);
            var basePx = ReadPixels(picture);
            var editor = new EditorWindow(picture, null, "Focus tools", settings, null) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, ShowActivated = false };
            var keptStyles = settings.EditorToolStyles?.Select(p => p.Copy()).ToList();
            try
            {
                editor.Show();
                Pump();
                FocusFromCentre(editor);
                FocusShapesRender(editor, basePx);
                FocusZoomStyles(editor, basePx);
                FocusHandlesAndUndo(editor);
                FocusPanel(editor);
                FocusSettingsPersist(editor, settings);
                FocusOldProject(settings);
            }
            catch (Exception ex) { Fail("focus tools: " + ex); }
            finally { editor.DiscardAndClose(); Pump(); settings.EditorToolStyles = keptStyles; }
        }

        /// <summary>R follows x, G follows y, B stays 128: every pixel says where it came from.</summary>
        private static BitmapSource FocusGradient(int w, int h)
        {
            var px = new int[w * h];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                    px[y * w + x] = (255 << 24) | ((x * 255 / (w - 1)) << 16) | ((y * 255 / (h - 1)) << 8) | 128;
            var b = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, px, w * 4);
            b.Freeze();
            return b;
        }

        private static (double R, double G) GradientAt(double x, double y) => ((x - 0.5) * 255 / (FW - 1), (y - 0.5) * 255 / (FH - 1));

        private static bool Same(int[] a, int[] b, int x, int y) => Math.Abs(R(a[y * FW + x]) - R(b[y * FW + x])) + Math.Abs(G(a[y * FW + x]) - G(b[y * FW + x])) + Math.Abs(Bl(a[y * FW + x]) - Bl(b[y * FW + x])) <= 3;

        /// <summary>The pixel at (x, y) shows the picture at (sx, sy), enlarged.</summary>
        private static bool Shows(int[] px, int x, int y, double sx, double sy)
        {
            var (r, g) = GradientAt(sx, sy);
            int p = px[y * FW + x];
            return Math.Abs(R(p) - r) <= 4 && Math.Abs(G(p) - g) <= 4 && Math.Abs(Bl(p) - 128) <= 3;
        }

        private static bool Dimmed(int[] px, int x, int y) => Bl(px[y * FW + x]) < 110;

        private static bool Near(Rect a, Rect b) => Math.Abs(a.X - b.X) < 0.01 && Math.Abs(a.Y - b.Y) < 0.01 && Math.Abs(a.Width - b.Width) < 0.01 && Math.Abs(a.Height - b.Height) < 0.01;

        private static Annotation Item(EditorWindow e) => e.Items[e.Items.Count - 1];

        private static void Clean(EditorWindow editor, int count) { while (editor.Items.Count > count) editor.Undo(); }

        private static string Box(Rect r) => "(" + Math.Round(r.X) + "," + Math.Round(r.Y) + " " + Math.Round(r.Width) + "x" + Math.Round(r.Height) + ")";

        private static void FocusFromCentre(EditorWindow editor)
        {
            int n = editor.Items.Count;
            var c = new Point(300, 200);
            var to = new[] { new Point(330, 230), new Point(360, 240) };
            bool At(Rect r, double x, double y, double w, double h) => Math.Abs(r.X - x) < 0.01 && Math.Abs(r.Y - y) < 0.01 && Math.Abs(r.Width - w) < 0.01 && Math.Abs(r.Height - h) < 0.01;

            var e = editor.TestDraw(Tool.Ellipse, c, to);
            Check(e != null && At(e.Box, 240, 160, 120, 80), "an ellipse drag starts at its centre: down at (300,200), up at (360,240) gives " + (e == null ? "nothing" : Box(e.Box)));
            e = editor.TestDraw(Tool.Ellipse, c, to, ModifierKeys.Shift);
            Check(e != null && At(e.Box, 240, 140, 120, 120), "Shift keeps a circle round the same centre " + (e == null ? "" : Box(e.Box)));
            e = editor.TestDraw(Tool.Ellipse, c, to, ModifierKeys.Alt);
            Check(e != null && At(e.Box, 300, 200, 60, 40), "Alt draws corner to corner " + (e == null ? "" : Box(e.Box)));
            e = editor.TestDraw(Tool.Ellipse, c, to, ModifierKeys.Alt | ModifierKeys.Shift);
            Check(e != null && At(e.Box, 300, 200, 60, 60), "Alt+Shift: a circle from the corner " + (e == null ? "" : Box(e.Box)));
            e = editor.TestDraw(Tool.Rectangle, c, to);
            Check(e != null && At(e.Box, 300, 200, 60, 40), "rectangles still draw corner to corner " + (e == null ? "" : Box(e.Box)));
            e = editor.TestDraw(Tool.Ellipse, c, new[] { new Point(240, 160) });
            Check(e != null && At(e.Box, 240, 160, 120, 80), "dragging up and left from the centre works too " + (e == null ? "" : Box(e.Box)));
            Clean(editor, n);

            foreach (var shape in new[] { ShapeKind.Ellipse, ShapeKind.Rectangle, ShapeKind.Rounded })
            {
                editor.SelectTool(Tool.Spotlight);
                editor.SetShape(Tool.Spotlight, shape);
                var s = editor.TestDraw(Tool.Spotlight, c, to);
                Check(s != null && s.Shape == shape && At(s.Box, 240, 160, 120, 80), shape + " spotlight is centred where the drag started " + (s == null ? "" : Box(s.Box)));
                s = editor.TestDraw(Tool.Spotlight, c, to, ModifierKeys.Shift);
                Check(s != null && At(s.Box, 240, 140, 120, 120), shape + " spotlight with Shift is round or square " + (s == null ? "" : Box(s.Box)));
                s = editor.TestDraw(Tool.Spotlight, c, to, ModifierKeys.Alt);
                Check(s != null && At(s.Box, 300, 200, 60, 40), shape + " spotlight with Alt goes corner to corner " + (s == null ? "" : Box(s.Box)));
                Clean(editor, n);
            }

            editor.SelectTool(Tool.Magnify);
            editor.SetShape(Tool.Magnify, ShapeKind.Ellipse);
            editor.SetMagnifyMode(MagnifyMode.Callout);
            editor.SetMagnifyZoom(2);
            var toM = new[] { new Point(320, 215), new Point(330, 220) };
            var m = editor.TestDraw(Tool.Magnify, c, toM);
            Check(m != null && m.Mode == MagnifyMode.Callout && At(m.SourceRect, 270, 180, 60, 40), "a callout magnifier enlarges the area round the point where the drag started " + (m == null ? "" : Box(m.SourceRect)));
            Check(m != null && !m.Box.IntersectsWith(m.SourceRect), "and its loupe sits beside it");
            m = editor.TestDraw(Tool.Magnify, c, toM, ModifierKeys.Shift);
            Check(m != null && At(m.SourceRect, 270, 170, 60, 60), "Shift: a round area " + (m == null ? "" : Box(m.SourceRect)));
            m = editor.TestDraw(Tool.Magnify, c, toM, ModifierKeys.Alt);
            Check(m != null && At(m.SourceRect, 300, 200, 30, 20), "Alt: the area corner to corner " + (m == null ? "" : Box(m.SourceRect)));
            editor.SetMagnifyMode(MagnifyMode.InPlace);
            m = editor.TestDraw(Tool.Magnify, c, toM);
            Check(m != null && m.Mode == MagnifyMode.InPlace && At(m.SourceRect, 270, 180, 60, 40) && At(m.Box, 240, 160, 120, 80),
                "in place: the area is enlarged round its own centre " + (m == null ? "" : Box(m.SourceRect) + " -> " + Box(m.Box)));
            Clean(editor, n);

            // freeform: the lasso is kept as an outline in the item's box
            editor.SetShape(Tool.Magnify, ShapeKind.Ellipse);
            editor.SetMagnifyMode(MagnifyMode.Callout);
            editor.SelectTool(Tool.Spotlight);
            editor.SetShape(Tool.Spotlight, ShapeKind.Freeform);
            var lasso = Enumerable.Range(1, 40).Select(i => new Point(300 + 60 * Math.Cos(i * Math.PI / 20), 200 + 50 * Math.Sin(i * Math.PI / 20))).ToList();
            var f = editor.TestDraw(Tool.Spotlight, new Point(360, 200), lasso);
            Check(f != null && f.Shape == ShapeKind.Freeform && f.Outline != null && f.Outline.Count >= 20 && f.Points == null && Math.Abs(f.Box.Width - 120) < 1.5 && Math.Abs(f.Box.Height - 100) < 1.5,
                "a freeform spotlight keeps the lasso as its outline " + (f == null ? "" : Box(f.Box) + ", " + (f.Outline?.Count ?? 0) + " points"));
            var px = ReadPixels(editor.RenderFinal());
            Check(f != null && !Dimmed(px, 300, 200) && Dimmed(px, 245, 155) && Dimmed(px, 100, 100), "inside the lasso is lit, its box's corner and the rest are dimmed");
            Check(editor.TestDraw(Tool.Spotlight, new Point(300, 200), new[] { new Point(301, 200) }) == null, "a click with the lasso adds nothing");
            Clean(editor, n);
            editor.SetShape(Tool.Spotlight, ShapeKind.Ellipse);
            editor.SelectTool(Tool.Select);
        }

        /// <summary>Each shape is drawn inside its box: inside it the picture is lit (spotlight) or enlarged (magnifier), outside it nothing changes.</summary>
        private static void FocusShapesRender(EditorWindow editor, int[] basePx)
        {
            int n = editor.Items.Count;
            var box = new Rect(200, 120, 160, 140);
            var c = Annotation.Centre(box);
            var diamond = new List<Point> { new Point(0.5, 0), new Point(1, 0.5), new Point(0.5, 1), new Point(0, 0.5) };
            // (x, y, inside the shape?) for each shape; the corner probes are well clear of the outline
            var probes = new Dictionary<ShapeKind, (int X, int Y, bool In)[]>
            {
                [ShapeKind.Ellipse] = new[] { (208, 128, false), (352, 252, false), (260, 160, true) },
                [ShapeKind.Rectangle] = new[] { (208, 128, true), (352, 252, true), (260, 160, true) },
                [ShapeKind.Rounded] = new[] { (201, 121, false), (358, 258, false), (208, 128, true) },
                [ShapeKind.Freeform] = new[] { (208, 128, false), (352, 252, false), (250, 190, true) },
            };
            foreach (var kv in probes)
            {
                var shape = kv.Key;
                var outline = shape == ShapeKind.Freeform ? diamond : null;
                editor.AddAnnotation(new Annotation { Kind = Tool.Spotlight, A = box.TopLeft, B = box.BottomRight, Shape = shape, Outline = outline, Colour = Colors.Red, Stroke = 2 });
                var px = ReadPixels(editor.RenderFinal());
                var bad = kv.Value.Where(p => Dimmed(px, p.X, p.Y) == p.In).Select(p => "(" + p.X + "," + p.Y + ")").ToList();
                bool farDim = Dimmed(px, 50, 50) && Dimmed(px, 550, 350) && Dimmed(px, (int)box.X - 3, (int)c.Y);
                Check(bad.Count == 0 && farDim && !Dimmed(px, (int)c.X, (int)c.Y), shape + " spotlight lights only its shape" + (bad.Count == 0 ? "" : ": wrong at " + string.Join(" ", bad)));
                editor.Undo();

                editor.AddAnnotation(new Annotation { Kind = Tool.Magnify, Mode = MagnifyMode.InPlace, A = box.TopLeft, B = box.BottomRight, Source = c, Zoom = 2, Shape = shape, Outline = outline, Colour = Colors.White, Stroke = 2 });
                px = ReadPixels(editor.RenderFinal());
                var wrong = new List<string>();
                foreach (var p in kv.Value)
                {
                    bool enlarged = Shows(px, p.X, p.Y, c.X + (p.X + 0.5 - c.X) / 2, c.Y + (p.Y + 0.5 - c.Y) / 2);
                    bool same = Same(px, basePx, p.X, p.Y);
                    if (p.In ? !enlarged : !same) wrong.Add("(" + p.X + "," + p.Y + ")");
                }
                bool centre = Shows(px, (int)c.X + 30, (int)c.Y + 20, c.X + 15.25, c.Y + 10.25);
                int outsideChanged = 0;
                for (int y = 0; y < FH; y += 3) for (int x = 0; x < FW; x += 3)
                    if ((x < box.X - 3 || x > box.Right + 3 || y < box.Y - 3 || y > box.Bottom + 3) && !Same(px, basePx, x, y)) outsideChanged++;
                Check(wrong.Count == 0 && centre && outsideChanged == 0, shape + " magnifier in place enlarges only inside its shape" +
                    (wrong.Count == 0 && centre ? "" : ": wrong at " + string.Join(" ", wrong) + (centre ? "" : " and the middle")) + (outsideChanged == 0 ? "" : ", " + outsideChanged + " pixels changed outside its box"));
                editor.Undo();

                // the callout's loupe takes the same shape, and its outline on the area too
                var bubble = new Rect(400, 100, 160, 140);
                editor.AddAnnotation(new Annotation { Kind = Tool.Magnify, A = bubble.TopLeft, B = bubble.BottomRight, Source = new Point(150, 300), Zoom = 2, Shape = shape, Outline = outline, Colour = Colors.White, Stroke = 2 });
                px = ReadPixels(editor.RenderFinal());
                var bc = Annotation.Centre(bubble);
                wrong.Clear();
                foreach (var p in kv.Value)
                {
                    int x = p.X + 200, y = p.Y - 20; // the same spots in the bubble
                    bool enlarged = Shows(px, x, y, 150 + (x + 0.5 - bc.X) / 2, 300 + (y + 0.5 - bc.Y) / 2);
                    if (p.In ? !enlarged : !Same(px, basePx, x, y)) wrong.Add("(" + x + "," + y + ")");
                }
                Check(wrong.Count == 0, shape + " callout loupe enlarges the area only inside its shape" + (wrong.Count == 0 ? "" : ": wrong at " + string.Join(" ", wrong)));
                editor.Undo();
            }
            Clean(editor, n);
        }

        private static List<FrameworkElement> Parts(UIElement root)
        {
            var list = new List<FrameworkElement>();
            if (root is Panel p) foreach (UIElement ch in p.Children) list.AddRange(Parts(ch));
            if (root is FrameworkElement fe) list.Add(fe);
            return list;
        }

        /// <summary>Callout joins the area to the loupe; in place has nothing outside the enlarged area.</summary>
        private static void FocusZoomStyles(EditorWindow editor, int[] basePx)
        {
            int n = editor.Items.Count;
            var callout = new Annotation { Kind = Tool.Magnify, A = new Point(400, 100), B = new Point(560, 240), Source = new Point(150, 300), Zoom = 2, Shape = ShapeKind.Ellipse, Colour = Colors.White, Stroke = 3 };
            var inPlace = callout.Clone(); inPlace.Mode = MagnifyMode.InPlace; inPlace.A = new Point(70, 230); inPlace.B = new Point(230, 370);
            var picture = editor.CurrentImage;
            var cParts = Parts(callout.Render(picture));
            var iParts = Parts(inPlace.Render(picture));
            Check(cParts.OfType<Line>().Count(l => "connector".Equals(l.Tag)) == 1 && cParts.Any(x => "source".Equals(x.Tag)), "callout draws a connector and an outline on the area");
            Check(!iParts.OfType<Line>().Any() && !iParts.Any(x => "connector".Equals(x.Tag) || "source".Equals(x.Tag)), "in place draws no connector and no second outline");

            // between the area and the loupe: the callout's connector changes pixels there; in place leaves them alone
            int Corridor(int[] px)
            {
                // along the line from the area's centre to the loupe's, between the two
                int changed = 0;
                for (int i = 0; i <= 50; i++)
                {
                    double t = 0.25 + i / 100.0;
                    int x = (int)(150 + (480 - 150) * t), y = (int)(300 + (170 - 300) * t);
                    for (int dy = -2; dy <= 2; dy++) if (!Same(px, basePx, x, y + dy)) { changed++; break; }
                }
                return changed;
            }
            editor.AddAnnotation(callout);
            int withConnector = Corridor(ReadPixels(editor.RenderFinal()));
            editor.Undo();
            var placed = callout.Clone(); placed.Mode = MagnifyMode.InPlace; placed.A = new Point(70, 230); placed.B = new Point(230, 370);
            editor.AddAnnotation(placed);
            var ipx = ReadPixels(editor.RenderFinal());
            int noConnector = Corridor(ipx);
            editor.Undo();
            Check(withConnector >= 15, "the callout's connector shows between the area and the loupe (" + withConnector + " of 51 spots)");
            Check(noConnector == 0, "in place nothing is drawn between them (" + noConnector + " spots changed)");
            Clean(editor, n);
        }

        private static void FocusHandlesAndUndo(EditorWindow editor)
        {
            int n = editor.Items.Count;
            editor.AddAnnotation(new Annotation { Kind = Tool.Magnify, A = new Point(400, 100), B = new Point(560, 240), Source = new Point(150, 300), Zoom = 2, Shape = ShapeKind.Ellipse, Colour = Colors.White, Stroke = 3 });
            var m = Item(editor);
            var ids = editor.TestHandles(m).Select(h => h.Id).ToList();
            Check(new[] { "nw", "ne", "sw", "se", "source", "snw", "sne", "ssw", "sse" }.All(ids.Contains), "a callout magnifier has handles for the loupe and for the area (" + string.Join(" ", ids) + ")");

            var srcBefore = m.SourceRect; var boxBefore = m.Box;
            editor.TestDragHandle(m, "sse", new Point(srcBefore.Right + 40, srcBefore.Bottom + 35));
            m = Item(editor);
            Check(m.Box == boxBefore && m.SourceRect.Width > srcBefore.Width + 30 && Math.Abs(m.SourceRect.X - srcBefore.X) < 0.5 && Math.Abs(m.SourceRect.Y - srcBefore.Y) < 0.5,
                "the area resizes by its corner and the loupe stays put " + Box(srcBefore) + " -> " + Box(m.SourceRect) + ", zoom " + Math.Round(m.Zoom, 2));
            editor.Undo(); m = Item(editor);
            Check(Math.Abs(m.Zoom - 2) < 1e-9 && Near(m.SourceRect, srcBefore), "undo puts the area back");
            editor.Redo(); m = Item(editor);
            Check(m.Zoom < 2 && m.Box == boxBefore, "redo resizes it again");
            editor.Undo(); m = Item(editor);

            editor.TestDragHandle(m, "se", new Point(boxBefore.Right + 60, boxBefore.Bottom + 50), true);
            m = Item(editor);
            Check(m.Box.Width > boxBefore.Width + 50 && Math.Abs(m.SourceRect.Width - srcBefore.Width) < 0.5 && (Annotation.Centre(m.SourceRect) - Annotation.Centre(srcBefore)).Length < 0.01,
                "the loupe resizes on its own: the area keeps its size and place " + Box(m.SourceRect));
            editor.Undo(); m = Item(editor);

            editor.SetSelection(new[] { m });
            editor.SetMagnifyMode(MagnifyMode.InPlace);
            m = Item(editor);
            Check(m.Mode == MagnifyMode.InPlace && Math.Abs(m.SourceRect.Width - srcBefore.Width) < 0.5 && (Annotation.Centre(m.SourceRect) - Annotation.Centre(srcBefore)).Length < 0.5 && m.Box.Contains(m.SourceRect),
                "switching to in place keeps the area and enlarges it where it is " + Box(m.SourceRect) + " in " + Box(m.Box));
            var placedIds = editor.TestHandles(m).Select(h => h.Id).ToList();
            Check(!placedIds.Contains("source") && !placedIds.Contains("snw") && placedIds.Contains("se"), "in place has only the loupe's handles");
            editor.SetMagnifyZoom(3);
            m = Item(editor);
            Check(Math.Abs(m.SourceRect.Width - srcBefore.Width) < 0.5 && Math.Abs(m.Box.Width - srcBefore.Width * 3) < 0.5, "a new zoom in place keeps the area and grows round it");
            editor.Undo(); m = Item(editor);
            Check(m.Mode == MagnifyMode.InPlace && Math.Abs(m.Zoom - 2) < 1e-9, "undo takes the zoom back");
            editor.Undo(); m = Item(editor);
            Check(m.Mode == MagnifyMode.Callout && m.Box == boxBefore && Near(m.SourceRect, srcBefore), "undo takes the zoom style back");
            editor.Redo(); m = Item(editor);
            Check(m.Mode == MagnifyMode.InPlace, "redo applies it again");
            editor.Undo(); m = Item(editor);

            editor.SetSelection(new[] { m });
            editor.SetShape(Tool.Magnify, ShapeKind.Freeform);
            Check(Item(editor).Shape == ShapeKind.Freeform, "a selected magnifier takes a new shape");
            editor.Undo();
            Check(Item(editor).Shape == ShapeKind.Ellipse, "undo takes the shape back");

            // moving: a callout's area stays, an in-place magnifier moves as one
            m = Item(editor);
            editor.SetSelection(new[] { m });
            editor.MoveSelection(new Vector(10, 5));
            Check(Item(editor).Source == new Point(150, 300), "moving a callout loupe keeps the area");
            Clean(editor, n);
            var ip = new Annotation { Kind = Tool.Magnify, Mode = MagnifyMode.InPlace, A = new Point(100, 100), B = new Point(200, 200), Source = new Point(150, 150), Zoom = 2, Colour = Colors.White, Stroke = 2 };
            editor.AddAnnotation(ip);
            editor.SetSelection(new[] { Item(editor) });
            editor.MoveSelection(new Vector(10, 5));
            Check((Annotation.Centre(Item(editor).SourceRect) - new Point(160, 155)).Length < 0.01, "moving an in-place magnifier moves the area with it");

            // a freeform outline turns with the picture
            var free = new Annotation { Kind = Tool.Spotlight, Shape = ShapeKind.Freeform, A = new Point(0, 0), B = new Point(100, 50), Outline = new List<Point> { new Point(0, 0), new Point(1, 0), new Point(0, 1) } };
            free.Transform(p => new Point(-p.X, p.Y)); // flip
            Check(free.Outline != null && free.Outline[0] == new Point(1, 0) && free.Outline[1] == new Point(0, 0) && free.Box.Width == 100, "a flip mirrors a freeform outline");
            var copy = free.Clone(); copy.Outline[0] = new Point(0.5, 0.5);
            Check(free.Outline[0] == new Point(1, 0), "copies (and undo snapshots) keep their own outline");
            Clean(editor, n);
            editor.SelectTool(Tool.Select);
        }

        private static List<ToggleButton> Toggles(Window w, string prefix) =>
            Descendants(w).OfType<ToggleButton>().Where(b => (AutomationProperties.GetName(b) ?? "").StartsWith(prefix, StringComparison.Ordinal)).ToList();

        private static void FocusPanel(EditorWindow editor)
        {
            editor.SelectTool(Tool.Magnify);
            Pump();
            var styles = Toggles(editor, "Zoom style ").Select(b => AutomationProperties.GetName(b)).ToList();
            Check(styles.Contains("Zoom style Callout") && styles.Contains("Zoom style In place"), "the magnifier's options offer both zoom styles (" + string.Join(", ", styles) + ")");
            var shapes = Toggles(editor, "").Select(b => AutomationProperties.GetName(b)).Where(x => x.EndsWith(" shape")).ToList();
            Check(new[] { "Ellipse shape", "Rectangle shape", "Rounded shape", "Freeform shape" }.All(shapes.Contains), "and four shapes (" + string.Join(", ", shapes) + ")");
            var inPlace = Toggles(editor, "Zoom style In place").FirstOrDefault();
            inPlace?.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump();
            Check(editor.CurrentLook(Tool.Magnify).Mode == "InPlace" && Toggles(editor, "Zoom style In place").Any(b => b.IsChecked == true), "pressing In place makes it the magnifier's style");
            editor.SelectTool(Tool.Spotlight);
            Pump();
            var sp = Toggles(editor, "").Select(b => AutomationProperties.GetName(b)).Where(x => x.EndsWith(" shape")).ToList();
            Check(sp.Contains("Freeform shape") && sp.Contains("Rounded shape") && !Toggles(editor, "Zoom style ").Any(), "the spotlight offers the same shapes and no zoom style");
            editor.SelectTool(Tool.Callout);
            Pump();
            var cs = Toggles(editor, "").Select(b => AutomationProperties.GetName(b)).Where(x => x.EndsWith(" shape")).ToList();
            Check(!cs.Contains("Freeform shape") && cs.Contains("Rounded shape"), "callouts keep their own three shapes");
            editor.SelectTool(Tool.Select);
        }

        /// <summary>Each tool remembers its own shape and the magnifier its zoom style, in settings.json.</summary>
        private static void FocusSettingsPersist(EditorWindow editor, AppSettings settings)
        {
            string file = AppPaths.SettingsFile;
            string kept = File.Exists(file) ? File.ReadAllText(file) : null;
            try
            {
                editor.SelectTool(Tool.Spotlight);
                editor.SetShape(Tool.Spotlight, ShapeKind.Rounded);
                editor.SelectTool(Tool.Magnify);
                editor.SetShape(Tool.Magnify, ShapeKind.Freeform);
                editor.SetMagnifyMode(MagnifyMode.InPlace);
                editor.SelectTool(Tool.Spotlight);
                Check(editor.CurrentLook(Tool.Spotlight).Shape == "Rounded", "the spotlight keeps its own shape when the magnifier changes");
                settings.Save();
                var loaded = AppSettings.Load();
                var mag = ToolPresets.Current(loaded, Tool.Magnify);
                var spot = ToolPresets.Current(loaded, Tool.Spotlight);
                Check(mag.ShapeValue == ShapeKind.Freeform && mag.ModeValue == MagnifyMode.InPlace && spot.ShapeValue == ShapeKind.Rounded,
                    "settings.json keeps each tool's shape and the zoom style (magnifier " + mag.Shape + "/" + mag.Mode + ", spotlight " + spot.Shape + ")");
                var other = new EditorWindow(FocusGradient(FW, FH), null, "Remembered", loaded, null) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, ShowActivated = false };
                try
                {
                    other.SelectTool(Tool.Magnify);
                    var drawn = other.TestDraw(Tool.Magnify, new Point(300, 200), new[] { new Point(340, 230) });
                    Check(drawn != null && drawn.Mode == MagnifyMode.InPlace && drawn.Shape == ShapeKind.Freeform, "a new editor draws with the remembered style and shape");
                }
                finally { other.DiscardAndClose(); }
                var old = new ToolPreset { Tool = "Magnify", Name = "Old", Shape = "Ellipse", Zoom = 2 };
                Check(old.ModeValue == MagnifyMode.Callout, "a look saved before zoom styles is a callout");
            }
            finally
            {
                editor.SelectTool(Tool.Magnify);
                editor.SetShape(Tool.Magnify, ShapeKind.Ellipse);
                editor.SetMagnifyMode(MagnifyMode.Callout);
                editor.SelectTool(Tool.Spotlight);
                editor.SetShape(Tool.Spotlight, ShapeKind.Ellipse);
                editor.SelectTool(Tool.Select);
                if (kept != null) File.WriteAllText(file, kept); else if (File.Exists(file)) File.Delete(file);
            }
        }

        /// <summary>A project saved by v0.1.10 (no zoom style, no outline) opens exactly as it was, and saves back without the new fields.</summary>
        private static void FocusOldProject(AppSettings settings)
        {
            string dir = WorkDir("focus-tools");
            string path = System.IO.Path.Combine(dir, "v0.1.10 magnifier.nocap");
            var picture = FocusGradient(FW, FH);
            const string items = "{\"version\":1,\"items\":[" +
                "{\"kind\":\"Magnify\",\"a\":[400,100],\"b\":[560,240],\"colour\":\"#FFFFFF\",\"stroke\":3,\"tail\":[0,0],\"shape\":\"Ellipse\",\"source\":[150,300],\"zoom\":2}," +
                "{\"kind\":\"Spotlight\",\"a\":[40,40],\"b\":[140,110],\"colour\":\"#E53935\",\"stroke\":4,\"tail\":[0,0],\"shape\":\"Rectangle\",\"source\":[0,0],\"zoom\":2,\"amount\":60}," +
                "{\"kind\":\"Ellipse\",\"a\":[300,300],\"b\":[380,350],\"colour\":\"#1E88E5\",\"stroke\":3,\"tail\":[0,0],\"shape\":\"Rounded\",\"source\":[0,0],\"zoom\":2}]}";
            using (var fs = File.Create(path))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                using (var png = new MemoryStream())
                {
                    var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(picture)); enc.Save(png);
                    png.Position = 0;
                    using (var s = zip.CreateEntry("base.png").Open()) png.CopyTo(s);
                }
                using (var s = zip.CreateEntry("items.json").Open()) { var b = Encoding.UTF8.GetBytes(items); s.Write(b, 0, b.Length); }
                using (var s = zip.CreateEntry("info.json").Open()) { var b = Encoding.UTF8.GetBytes("{\"version\":1,\"title\":\"Old\",\"app\":\"NoCap 0.1.10\",\"hasCaptureInfo\":false}"); s.Write(b, 0, b.Length); }
            }

            var expected = new[]
            {
                new Annotation { Kind = Tool.Magnify, A = new Point(400, 100), B = new Point(560, 240), Colour = Colors.White, Stroke = 3, Shape = ShapeKind.Ellipse, Source = new Point(150, 300), Zoom = 2 },
                new Annotation { Kind = Tool.Spotlight, A = new Point(40, 40), B = new Point(140, 110), Colour = Hex("#E53935"), Stroke = 4, Shape = ShapeKind.Rectangle, Zoom = 2, Amount = 60 },
                new Annotation { Kind = Tool.Ellipse, A = new Point(300, 300), B = new Point(380, 350), Colour = Hex("#1E88E5"), Stroke = 3, Shape = ShapeKind.Rounded, Zoom = 2 },
            };
            var editor = new EditorWindow(Solid(16, 16, Colors.Gray), null, "Old project", settings, null) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, ShowActivated = false };
            try
            {
                editor.OpenFile(path);
                var got = editor.Items;
                Check(got.Count == 3 && got.Select(a => a.Kind).SequenceEqual(expected.Select(a => a.Kind)), "a v0.1.10 project opens with all its items");
                bool fields = got.Count == 3 && got.Zip(expected, (x, y) => x.A == y.A && x.B == y.B && x.Shape == y.Shape && x.Source == y.Source && x.Zoom == y.Zoom && x.Mode == MagnifyMode.Callout && x.Outline == null).All(b => b);
                Check(fields, "its magnifier is a callout and nothing gets an outline");
                var opened = ReadPixels(editor.RenderFinal());
                // the same items made in code, as v0.1.10 knew them, draw the same picture
                var reference = new EditorWindow(picture, null, "Reference", settings, null) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, ShowActivated = false };
                try
                {
                    foreach (var a in expected) reference.AddAnnotation(a.Clone());
                    var refPx = ReadPixels(reference.RenderFinal());
                    Check(opened.SequenceEqual(refPx), "and it draws pixel for pixel as before");
                    var connector = Parts(editor.Items[0].Render(editor.CurrentImage)).OfType<Line>().Any(l => "connector".Equals(l.Tag));
                    Check(connector, "the old magnifier keeps its connector");
                }
                finally { reference.DiscardAndClose(); }

                string again = System.IO.Path.Combine(dir, "saved again.nocap");
                editor.SaveProject(again);
                string json;
                using (var zip = ZipFile.OpenRead(again))
                using (var r = new StreamReader(zip.GetEntry("items.json").Open())) json = r.ReadToEnd();
                Check(!json.Contains("\"mode\"") && !json.Contains("\"outline\""), "saving it again writes no new fields, so v0.1.10 still reads it the same");

                // and the new fields round-trip
                editor.AddAnnotation(new Annotation { Kind = Tool.Magnify, Mode = MagnifyMode.InPlace, A = new Point(100, 100), B = new Point(200, 180), Source = new Point(150, 140), Zoom = 2, Shape = ShapeKind.Freeform,
                    Outline = new List<Point> { new Point(0, 0), new Point(1, 0.25), new Point(0.4, 1) }, Colour = Colors.White, Stroke = 2 });
                string fresh = System.IO.Path.Combine(dir, "zoom styles.nocap");
                editor.SaveProject(fresh);
                var data = ProjectFile.Load(fresh);
                var back = data.Items.LastOrDefault();
                Check(back != null && back.Mode == MagnifyMode.InPlace && back.Shape == ShapeKind.Freeform && back.Outline != null && back.Outline.Count == 3 && back.Outline[1] == new Point(1, 0.25) && data.Version == 1,
                    "a magnifier in place with a freeform outline is saved and opened again (format still 1)");
            }
            finally { editor.DiscardAndClose(); }
        }
    }
}
