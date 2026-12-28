using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NoCap.Editor;

namespace NoCap
{
    internal static partial class SelfTest
    {
        /// <summary>Turning items: the handle, the panel, the menu, and that turned items still resize, hit, save and follow the picture.</summary>
        private static void TestEditorRotate(AppSettings settings, string dir)
        {
            const int w = 300, h = 240;
            bool Near(Point a, Point b, double by = 0.05) => (a - b).Length <= by;
            Point Mid(Rect r) => new Point(r.X + r.Width / 2, r.Y + r.Height / 2);
            var white = unchecked((int)0xFFFFFFFF);
            var red = unchecked((int)0xFFFF0000);
            var editor = new EditorWindow(Solid(w, h, Colors.White), null, "Rotate", settings, null) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, ShowActivated = false };
            try
            {
                var doc = editor.Tabs[0];
                int At(double x, double y) => ReadPixels(editor.RenderFinal())[(int)y * w + (int)x];
                void Clear() { editor.SetSelection(editor.Items.ToList()); editor.DeleteSelection(); }
                Annotation Box(Tool kind = Tool.Rectangle) => new Annotation { Kind = kind, A = new Point(100, 100), B = new Point(200, 140), Stroke = 4, Colour = Colors.Red, Fill = Colors.Red };
                Annotation Add(Annotation a) { editor.AddAnnotation(a); editor.SetSelection(new[] { a }); return a; }

                // quarter turns, one undo step each
                editor.SelectTool(Tool.Select);
                var box = Add(Box());
                var upright = ReadPixels(editor.RenderFinal());
                int history = doc.UndoStack.Count;
                editor.RotateSelection(90);
                Check(box.Angle == 90 && Near(Mid(box.Bounds), new Point(150, 120)) && box.Bounds.Height > box.Bounds.Width
                    && At(150, 75) == red && At(110, 120) == white && doc.UndoStack.Count == history + 1,
                    "rotate: a rectangle turns round its middle in one undo step (" + box.Bounds + ")");
                Check(box.Hit(new Point(150, 75)) && !box.Hit(new Point(110, 120)), "rotate: a click lands on the item where it is drawn");
                for (int i = 0; i < 3; i++) editor.RotateSelection(90);
                Check(box.Angle == 0 && ReadPixels(editor.RenderFinal()).SequenceEqual(upright), "rotate: four quarter turns end exactly where they began");
                editor.Undo();
                Check(editor.Items.Single().Angle == 270, "rotate: undo takes back one turn");
                Clear();

                // the round handle
                box = Add(Box(Tool.Ellipse));
                history = doc.UndoStack.Count;
                var handle = editor.RotateHandlePoint;
                Check(handle != null && Math.Abs(handle.Value.X - 150) < 0.1 && handle.Value.Y < box.Bounds.Top, "rotate: a selected item has a handle above it (" + handle + ")");
                Check(editor.TestRotateDrag(false, new Point(190, 90), new Point(230, 120)) && Math.Abs(box.Angle - 90) < 0.11 && doc.UndoStack.Count == history + 1,
                    "rotate: dragging the handle a quarter of the way round turns the item 90 degrees in one undo step (" + box.Angle + ")");
                handle = editor.RotateHandlePoint;
                Check(handle != null && handle.Value.X > box.Bounds.Right && Math.Abs(handle.Value.Y - 120) < 0.5, "rotate: the handle goes round with the item (" + handle + ")");
                Check(editor.TestRotateDrag(true, new Point(203, 170)) && Math.Abs(box.Angle % 15) < 0.001 && box.Angle == 135, "rotate: Shift stops at every 15 degrees (" + box.Angle + ")");
                Check(!editor.TestRotateDrag(false) || box.Angle == 135, "rotate: pressing the handle without moving changes nothing");
                Clear();
                // drawing tools keep the item they just drew selected, with the handle
                editor.SelectTool(Tool.Ellipse);
                editor.AddAnnotation(box = Box(Tool.Ellipse));
                editor.SetSelection(new[] { box });
                Check(editor.RotateHandlePoint != null && editor.TestRotateDrag(false, new Point(230, 120)) && Math.Abs(box.Angle - 90) < 0.11,
                    "rotate: an ellipse can be turned while the Ellipse tool is still in use");
                editor.SelectTool(Tool.Select);
                Clear();
                var whole = Add(new Annotation { Kind = Tool.Rectangle, A = new Point(0, 0), B = new Point(w, h), Stroke = 4, Colour = Colors.Red });
                Check(editor.RotateHandlePoint is Point inside && new Rect(0, 0, w, h).Contains(inside), "rotate: an item as large as the picture has its handle inside the picture");
                Clear();

                // resizing a turned item
                box = Add(Box());
                editor.SetSelectionAngle(30);
                var corner = editor.TestHandlePoint("nw");
                var target = editor.TestHandlePoint("se") + new Vector(12, 18);
                editor.TestHandleDrag("se", target);
                Check(box.Angle == 30 && Near(editor.TestHandlePoint("nw"), corner) && Near(editor.TestHandlePoint("se"), target),
                    "rotate: resizing a turned item keeps the opposite corner in place and follows the pointer");
                editor.SetSelectionAngle(0);
                Check(box.Angle == 0, "rotate: an item can be set upright again");
                Clear();
                var callout = Add(new Annotation { Kind = Tool.Callout, A = new Point(80, 60), B = new Point(200, 110), Tail = new Point(110, 160), Stroke = 2, Colour = Colors.Red, Fill = Colors.White, Text = "Note" });
                editor.SetSelectionAngle(20);
                editor.TestHandleDrag("tail", new Point(60, 190));
                Check(Near(editor.TestHandlePoint("tail"), new Point(60, 190)), "rotate: a turned callout's tail follows the pointer");
                editor.TestHandleDrag("se", editor.TestHandlePoint("se") + new Vector(20, 10));
                Check(Near(editor.TestHandlePoint("tail"), new Point(60, 190)), "rotate: resizing a turned callout leaves its tail tip alone");
                Clear();

                // lines and paths turn by their points
                var arrow = Add(new Annotation { Kind = Tool.Arrow, A = new Point(100, 120), B = new Point(200, 120), Stroke = 4, Colour = Colors.Red });
                editor.RotateSelection(90);
                Check(Near(arrow.A, new Point(150, 70)) && Near(arrow.B, new Point(150, 170)) && arrow.Angle == 0, "rotate: an arrow turns round its middle and keeps its end handles");
                Clear();
                var pen = Add(new Annotation { Kind = Tool.Pen, A = new Point(100, 100), B = new Point(140, 120), Points = new[] { new Point(100, 100), new Point(140, 100), new Point(140, 120) }.ToList(), Stroke = 4, Colour = Colors.Red });
                editor.RotateSelection(90);
                Check(Near(pen.Points[0], new Point(130, 90)) && Near(pen.Points[2], new Point(110, 130)), "rotate: a pen stroke turns");
                Clear();
                box = Add(Box());
                editor.SetSelectionAngle(30);
                var turnedBounds = box.Bounds;
                MenusClick(editor.BuildCanvasMenu(new Point(150, 120), box), "editpoints");
                Check(box.Anchors.Count == 4 && box.Angle == 0 && Near(box.Anchors[0].At, Annotation.Turn(new Point(100, 100), new Point(150, 120), 30)),
                    "rotate: editing the points of a turned rectangle starts from where it is drawn (" + turnedBounds + " > " + box.Bounds + ")");
                Clear();

                // several items turn together
                var left = Box(); left.A = new Point(60, 100); left.B = new Point(100, 120);
                var right = Box(); right.A = new Point(200, 100); right.B = new Point(240, 120);
                var lens = new Annotation { Kind = Tool.Magnify, A = new Point(130, 90), B = new Point(170, 130), Source = new Point(20, 20), Stroke = 2, Colour = Colors.Red };
                foreach (var a in new[] { left, right, lens }) editor.AddAnnotation(a);
                editor.SetSelection(new[] { left, right });
                editor.RotateSelection(90);
                Check(left.Angle == 90 && right.Angle == 90 && Near(left.Pivot, new Point(150, 40)) && Near(right.Pivot, new Point(150, 180)), "rotate: selected items turn together round their shared middle");
                editor.RotateSelection(-90);
                for (int i = 0; i < 24; i++) editor.RotateSelection(15);
                Check(Near(left.Pivot, new Point(80, 110)) && Near(right.Pivot, new Point(220, 110)) && left.Angle == 0, "rotate: several items turned right round in small steps come back to where they were");
                editor.SetSelection(new[] { lens });
                Check(editor.RotateHandlePoint == null && !MenusEnabled(editor.BuildCanvasMenu(new Point(150, 110), lens), "rotateright") && !editor.HasPanelSection("Rotate"),
                    "rotate: a magnifier stays upright, so it offers no rotation");
                Clear();

                // the panel and the right-click menu
                box = Add(Box());
                Check(editor.HasPanelSection("Rotate"), "rotate: the panel has a Rotate section for the selection");
                MenusClick(editor.BuildCanvasMenu(new Point(150, 120), box), "rotateleft");
                Check(box.Angle == 270 && MenusEnabled(editor.BuildCanvasMenu(new Point(150, 120), box), "upright"), "rotate: the right-click menu turns the item left");
                MenusClick(editor.BuildCanvasMenu(new Point(150, 120), box), "upright");
                Check(box.Angle == 0 && !MenusEnabled(editor.BuildCanvasMenu(new Point(150, 120), box), "upright"), "rotate: the right-click menu sets it upright");

                // saved projects
                editor.SetSelectionAngle(33.5);
                string file = Path.Combine(dir, "rotate.nocap");
                ProjectFile.Save(file, doc.Image, doc.Items, doc.Info, doc.Title);
                Check(ProjectFile.Load(file).Items.Single().Angle == 33.5, "rotate: a saved project keeps the angle");

                // the whole picture turned, flipped and resized under a turned item
                Point[] Corners(Annotation a) => new[] { a.Box.TopLeft, a.Box.TopRight, a.Box.BottomRight, a.Box.BottomLeft }.Select(a.ToImage).ToArray();
                bool Same(Point[] a, Point[] b) => a.All(p => b.Any(q => Near(p, q))) && b.All(p => a.Any(q => Near(p, q)));
                var before = Corners(box);
                editor.Rotate(true);
                Check(Same(Corners(editor.Items.Single()), before.Select(p => new Point(h - p.Y, p.X)).ToArray()), "rotate: a turned item stays on its spot when the picture is rotated");
                editor.Undo();
                editor.Flip(true);
                Check(Same(Corners(editor.Items.Single()), before.Select(p => new Point(w - p.X, p.Y)).ToArray()), "rotate: a turned item leans the other way when the picture is flipped");
                editor.Undo();
                editor.ResizeImage(w * 2, h * 2);
                Check(Same(Corners(editor.Items.Single()), before.Select(p => new Point(p.X * 2, p.Y * 2)).ToArray()), "rotate: a turned item grows with the picture");
                editor.Undo();
                Clear();

                // text keeps its place when its size changes
                var text = Add(new Annotation { Kind = Tool.Text, A = new Point(80, 100), B = new Point(80, 100), Text = "Turned text", Stroke = 4, Colour = Colors.Red, FontPx = 20 });
                editor.SetSelectionAngle(40);
                var start = text.ToImage(text.A);
                editor.SetFont(null, 28);
                Check(text.FontPx == 28 && Near(text.ToImage(text.A), start), "rotate: turned text grows from the same corner");
                Clear();

                // a picture piece: its pixels turn, and an area cleared on it clears what is seen there
                var piece = Add(EditorWindow.PieceItem(Solid(100, 40, Colors.Blue), new Point(100, 100)));
                editor.RotateSelection(90);
                var blue = unchecked((int)0xFF0000FF);
                Check(At(150, 80) == blue && At(110, 120) == white, "rotate: a picture piece turns");
                editor.SelectTool(Tool.Area);
                editor.SetAreaGap(true);
                editor.SetArea(PixelArea.Rectangle(new Rect(140, 75, 20, 15)));
                editor.EraseArea();
                Check(At(150, 82) != blue && At(150, 120) == blue && At(150, 155) == blue, "rotate: clearing an area on a turned piece clears that spot");
                editor.SetAreaGap(false);
                editor.SelectTool(Tool.Select);
                Clear();

                // effects that read the picture: only their shape turns
                var stripes = new int[w * h];
                for (int i = 0; i < stripes.Length; i++) stripes[i] = (i % w) / 2 % 2 == 0 ? white : unchecked((int)0xFF000000);
                var pattern = System.Windows.Media.Imaging.BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, stripes, w * 4);
                pattern.Freeze();
                editor.AddTab(pattern, null, "Stripes", null);
                foreach (var kind in new[] { Tool.Blur, Tool.Pixelate })
                    foreach (double feather in new[] { 0.0, 4.0 })
                    {
                        var effect = Add(new Annotation { Kind = kind, A = new Point(100, 100), B = new Point(200, 140), Stroke = 6, Colour = Colors.Red, Feather = feather });
                        editor.RotateSelection(90);
                        var px = ReadPixels(editor.RenderFinal());
                        bool Gray(int x, int y) { int v = px[y * w + x] & 255; return v > 60 && v < 200; }
                        Check(Gray(150, 90) && Gray(151, 120) && Gray(150, 150) && px[120 * w + 110] == stripes[120 * w + 110] && px[120 * w + 190] == stripes[120 * w + 190],
                            "rotate: a turned " + kind + (feather > 0 ? " with soft edges" : "") + " covers its turned box and nothing else");
                        Clear();
                    }
                Add(new Annotation { Kind = Tool.Spotlight, A = new Point(100, 100), B = new Point(200, 140), Shape = ShapeKind.Rectangle, Colour = Colors.Red });
                editor.RotateSelection(90);
                var lit = ReadPixels(editor.RenderFinal());
                int bright = Enumerable.Range(0, w).First(x => x > 145 && stripes[x] == white), dark = Enumerable.Range(0, w).First(x => x > 108 && stripes[x] == white);
                Check(lit[80 * w + bright] == white && lit[120 * w + dark] != white, "rotate: a spotlight's lit area turns");
                Clear();

                RotatePictures(editor, settings, dir);
            }
            finally { editor.DiscardAndClose(); }
        }

        /// <summary>Pictures to look at: every kind of item turned, and the handle and panel in both themes.</summary>
        private static void RotatePictures(EditorWindow editor, AppSettings settings, string dir)
        {
            string images = Path.Combine(_dir, "images");
            Directory.CreateDirectory(images);
            editor.AddTab(SampleImage(900, 560), null, "Turned", null);
            Rect Cell(int i) => new Rect(40 + i % 4 * 215, 60 + i / 4 * 165, 150, 70);
            var kinds = new[] { Tool.Rectangle, Tool.Ellipse, Tool.Highlight, Tool.Text, Tool.Callout, Tool.Step, Tool.Blur, Tool.Pixelate, Tool.Stamp, Tool.Arrow, Tool.Rectangle, Tool.Blur };
            for (int i = 0; i < kinds.Length; i++)
            {
                var r = Cell(i);
                var a = new Annotation
                {
                    Kind = kinds[i], A = r.TopLeft, B = r.BottomRight, Tail = new Point(r.X + 30, r.Bottom + 40), Colour = Color.FromRgb(0xE5, 0x39, 0x35), Stroke = 5, Text = "Turned", Number = 3,
                    StampId = Stamps.BuiltIn[0].Id, Shadow = i < 6 || i == 8,
                };
                if (kinds[i] == Tool.Callout) a.Fill = Colors.LightYellow;
                if (kinds[i] == Tool.Step) { a.A = Annotation.Centre(r); a.B = a.A; }
                if (i == 10) { a.Glow = 16; a.Shadow = false; }
                if (i == 11) { a.Feather = 8; a.BorderColour = Colors.Orange; a.BorderWidth = 3; }
                editor.AddAnnotation(a);
                a.Rotate(25, a.Pivot);
            }
            Save(editor.RenderFinal(), Path.Combine(images, "rotate-items.png"));
            editor.SetSelection(editor.Items.ToList());
            editor.DeleteSelection();
            var shown = new Annotation { Kind = Tool.Ellipse, A = new Point(300, 170), B = new Point(420, 430), Colour = Color.FromRgb(0xE5, 0x39, 0x35), Stroke = 4 };
            editor.AddAnnotation(shown);
            editor.SetSelection(new[] { shown });
            editor.SetSelectionAngle(25);
            var root = (FrameworkElement)editor.Content;
            root.Measure(new Size(1040, 900));
            root.Arrange(new Rect(0, 0, 1040, 900));
            root.UpdateLayout();
            var buttons = Descendants(root).OfType<Button>().Where(b => (b.ToolTip as string)?.StartsWith("Rotate ", StringComparison.Ordinal) == true && (b.ToolTip as string).EndsWith("90°", StringComparison.Ordinal)).ToList();
            var angle = Descendants(root).OfType<TextBox>().FirstOrDefault(t => System.Windows.Automation.AutomationProperties.GetName(t) == "Angle");
            Check(buttons.Count == 2 && buttons.All(b => b.ActualWidth >= 30) && angle?.Text == "25°", "rotate: the panel shows both quarter-turn buttons and the angle (" + buttons.Count + ", " + angle?.Text + ")");
            var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(1040, 900, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(root);
            Save(rtb, Path.Combine(images, "rotate-editor.png"));
        }
    }
}
