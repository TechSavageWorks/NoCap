using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NoCap.Editor;

namespace NoCap
{
    internal static partial class SelfTest
    {
        /// <summary>The Select area tool: marking a rectangle, ellipse or freehand area, then copy, clear, move, duplicate, paste and crop.</summary>
        private static void EditorSelectArea(EditorWindow editor, AppSettings settings)
        {
            var keep = (settings.EditorAreaShape, settings.EditorAreaGap);
            var red = Color.FromRgb(0xE5, 0x39, 0x35);
            var square = new Rect(40, 30, 60, 40);
            editor.AddTab(Solid(240, 160, Colors.White, new Int32Rect(40, 30, 60, 40), red), null, "Select area", null);
            Pump();
            var doc = editor.Tabs[editor.ActiveTab];
            BitmapSource Pic() => doc.Image;
            int At(BitmapSource b, int x, int y) => Px(ReadPixels(b), b.PixelWidth, x, y);
            try
            {
                settings.EditorAreaGap = "Matching";

                // masks are by pixel centre: exact for rectangles, close to pi*a*b for an ellipse, half the square for a triangle
                Check(PixelArea.Rectangle(square).Count(240, 160) == 2400, "a 60 x 40 area holds exactly 2,400 pixels");
                int ell = PixelArea.Ellipse(new Rect(0, 0, 100, 60)).Count(240, 160);
                Check(Math.Abs(ell - Math.PI * 50 * 30) < 60, "an ellipse area holds the pixels inside it (" + ell + ", expected about " + (int)(Math.PI * 50 * 30) + ")");
                int tri = PixelArea.Freeform(new[] { new Point(0, 0), new Point(100, 0), new Point(0, 100) }).Count(240, 160);
                Check(Math.Abs(tri - 5000) < 120, "a freehand outline holds the pixels inside it (" + tri + ", expected about 5,000)");
                Check(PixelArea.Rectangle(new Rect(200, 140, 100, 100)).PixelBounds(240, 160).Equals(new Int32Rect(200, 140, 40, 20)), "an area past the edge is cut to the picture");

                // dragging marks an area, snapped to whole pixels; a click marks nothing
                var area = editor.TestDragArea(ShapeKind.Rectangle, new Point(39.6, 30.2), new Point(70, 50), new Point(100.3, 69.8));
                Check(editor.CurrentTool == Tool.Area && area != null && area.Box == square, "dragging the select area tool marks the area, snapped to whole pixels (" + area?.Box + ")");
                Check(editor.TestDragArea(ShapeKind.Rectangle, new Point(10, 10), new Point(10.5, 10.4)) == null, "a click with the select area tool marks nothing");
                var lasso = editor.TestDragArea(ShapeKind.Freeform, new Point(120, 20), new Point(160, 20), new Point(200, 20), new Point(200, 60), new Point(200, 100), new Point(160, 100), new Point(120, 100));
                int lassoPx = lasso?.Count(240, 160) ?? 0;
                Check(lasso != null && lasso.IsFreeform && Math.Abs(lassoPx - 6400) < 200, "a freehand drag marks the outline it followed (" + lassoPx + " px)");
                Check(settings.EditorAreaShape == "Freeform", "the chosen shape is remembered in settings");
                editor.SetAreaShape(ShapeKind.Rectangle);

                // copy gives exactly the area as it looks
                editor.SetArea(PixelArea.Rectangle(square));
                var copy = editor.AreaPicture();
                Check(copy != null && copy.PixelWidth == 60 && copy.PixelHeight == 40 && Near(At(copy, 0, 0), red, 2) && Near(At(copy, 59, 39), red, 2), "copying an area gives just that part of the picture");

                // Exercise the same pixel input the OCR service receives without depending on the runner's installed languages.
                var originalGrab = EditorExtensions.GrabText;
                try
                {
                    BitmapSource received = null;
                    EditorExtensions.GrabText = image =>
                    {
                        received = image;
                        return Task.FromResult(new NoCap.Text.OcrResult());
                    };
                    foreach (bool release in new[] { false, true })
                    {
                        editor.TestSelectionBox(square.BottomRight, square.TopLeft, release);
                        var boxMenu = editor.SelectionBoxMenu(square.TopLeft);
                        Check(boxMenu != null && new[] { "areagrabtext", "areacopy", "areacrop", "areahide" }.All(NcMenu.Ids(boxMenu).Contains),
                            "Select box offers area actions during or after drag: " + release);
                        editor.GrabCurrentTextAsync(false).GetAwaiter().GetResult();
                        Check(received?.PixelWidth == 60 && received.PixelHeight == 40 && Near(At(received, 0, 0), red, 2),
                            "Select box OCR uses exact pixels");
                        Check(editor.SelectionBoxMenu(new Point(1, 1)) == null, "outside the box keeps the canvas menu");
                    }
                    editor.TestSelectionBox(square.TopLeft, square.TopLeft, true);
                    Check(editor.SelectionBoxMenu(square.TopLeft) == null, "click does not leave a box");
                    editor.SelectTool(Tool.Area);
                    editor.SetArea(PixelArea.Rectangle(square));
                    Pump();
                    Check(NamedButtons(editor, "").Contains("Grab text from the selected area") &&
                        NcMenu.Ids(editor.BuildAreaMenu()).Contains("areagrabtext"), "both selection menus expose Grab text");
                    editor.GrabCurrentTextAsync(false).GetAwaiter().GetResult();
                    Check(received != null && received.PixelWidth == 60 && received.PixelHeight == 40 &&
                        Near(At(received, 59, 39), red, 2), "toolbar Grab text sends only the selected rectangle");
                    editor.SetArea(PixelArea.Ellipse(square));
                    editor.GrabAreaTextAsync(false).GetAwaiter().GetResult();
                    Check(received != null && received.PixelWidth == 60 && received.PixelHeight == 40 &&
                        A(At(received, 0, 0)) == 0 && Near(At(received, 30, 20), red, 2),
                        "Grab text preserves the shape mask instead of reading outside an ellipse");
                    editor.SetArea(null);
                    received = null;
                    editor.GrabAreaTextAsync(false).GetAwaiter().GetResult();
                    Check(received == null, "selected-area Grab text never reads the entire image if the area is gone");
                    editor.GrabCurrentTextAsync(false).GetAwaiter().GetResult();
                    Check(received != null && received.PixelWidth == 240 && received.PixelHeight == 160,
                        "toolbar Grab text still reads the whole image when no area is selected");
                    EditorExtensions.GrabText = null;
                    Check(!NcMenu.Ids(editor.BuildAreaMenu()).Contains("areagrabtext"),
                        "the area menu omits Grab text when Windows text recognition is unavailable");
                }
                finally
                {
                    EditorExtensions.GrabText = originalGrab;
                    editor.SetArea(PixelArea.Rectangle(square));
                }

                // clear: filled with the colour around it, in one undo step
                int undo = doc.UndoStack.Count;
                editor.EraseArea();
                var cleared = At(Pic(), 70, 50);
                Check(Near(cleared, Colors.White, 2) && A(cleared) == 255 && Pic().PixelWidth == 240 && Near(At(Pic(), 110, 50), Colors.White, 2), "clearing an area fills it with the colour around it");
                Check(doc.UndoStack.Count == undo + 1 && editor.Area == null, "clearing is one undo step, and the marked area goes");
                editor.Undo();
                Check(Near(At(Pic(), 70, 50), red, 2), "undo brings the cleared part back");

                // see-through
                settings.EditorAreaGap = "Clear";
                editor.SetArea(PixelArea.Rectangle(square));
                editor.EraseArea();
                Check(A(At(Pic(), 70, 50)) == 0 && A(At(Pic(), 30, 50)) == 255, "with See-through the cleared part is transparent and the rest is untouched");
                editor.Undo();
                settings.EditorAreaGap = "Matching";

                // move: lifted into a piece that moves like any item, the space beneath filled
                editor.SetArea(PixelArea.Rectangle(square));
                int items = editor.Items.Count;
                undo = doc.UndoStack.Count;
                var piece = editor.LiftArea(false);
                Check(piece != null && piece.IsPiece && editor.Items.Count == items + 1 && editor.Selection.Count == 1 && editor.Selection[0] == piece && doc.UndoStack.Count == undo + 1,
                    "moving an area lifts it into a selected piece, in one undo step");
                editor.MoveSelection(new Vector(100, 0));
                var flat = editor.RenderFinal();
                Check(Near(At(flat, 140, 30), red, 2) && Near(At(flat, 199, 69), red, 2) && Near(At(flat, 139, 30), Colors.White, 2) && Near(At(flat, 200, 69), Colors.White, 2),
                    "the moved piece lands pixel for pixel where it was moved to");
                Check(Near(At(flat, 70, 50), Colors.White, 2) && Near(At(flat, 40, 30), Colors.White, 2), "the space it left is filled with the colour around it");
                editor.Undo(); editor.Undo();
                Check(editor.Items.Count == items && Near(At(editor.RenderFinal(), 70, 50), red, 2), "undo puts the moved part back");

                // duplicate keeps the original
                editor.SelectTool(Tool.Area);
                editor.SetArea(PixelArea.Rectangle(square));
                var dup = editor.DuplicateArea();
                flat = editor.RenderFinal();
                Check(dup != null && dup.IsPiece && Near(At(flat, 41, 31), red, 2) && Near(At(flat, 111, 81), red, 2) && Near(At(flat, 112, 82), Colors.White, 2), "duplicating an area keeps the original and adds a copy beside it");
                editor.Undo();

                // flipping the picture mirrors a piece's own pixels too (white strip left of the red square ends up on its right)
                editor.SetArea(PixelArea.Rectangle(new Rect(30, 30, 70, 40)));
                var strip = editor.LiftArea(false);
                editor.Flip(true);
                flat = editor.RenderFinal();
                Check(strip != null && Near(At(flat, 145, 50), red, 2) && Near(At(flat, 205, 50), Colors.White, 2), "flipping the picture mirrors a piece's pixels as well as its place");
                editor.Undo(); editor.Undo();
                editor.SelectTool(Tool.Area);

                // a copied area pastes back into NoCap as a piece
                editor.SetArea(PixelArea.Rectangle(square));
                editor.CopyArea();
                if (EditorWindow.HasCopiedShapes)
                {
                    var pasted = editor.PasteShapes(null);
                    Check(pasted.Count == 1 && pasted[0].IsPiece && Math.Abs(pasted[0].Box.Width - 60) < 0.5, "Ctrl+V pastes a copied area back as a piece");
                    editor.Undo();
                }
                else Line("  clipboard busy: pasting a copied area not checked");

                // crop to an ellipse: its box, with the corners see-through
                editor.SelectTool(Tool.Area);
                editor.SetArea(PixelArea.Ellipse(square));
                editor.CropToArea();
                Check(Pic().PixelWidth == 60 && Pic().PixelHeight == 40 && A(At(Pic(), 0, 0)) == 0 && Near(At(Pic(), 30, 20), red, 2) && A(At(Pic(), 30, 20)) == 255,
                    "cropping to an ellipse keeps its box and makes the corners see-through");
                editor.Undo();
                Check(Pic().PixelWidth == 240 && Pic().PixelHeight == 160, "undo brings back the whole picture");

                // the panel and the right-click menu offer the commands
                editor.SelectTool(Tool.Area);
                editor.SetArea(PixelArea.Rectangle(square));
                Pump();
                var names = NamedButtons(editor, "");
                var wanted = new[] { "Copy the selected area (Ctrl+C)", "Cut the selected area (Ctrl+X)", "Clear the selected area (Del)", "Crop to the selected area (Enter)" };
                Check(wanted.All(names.Contains), "the panel offers copy, cut, clear and crop for the area");
                var ids = NcMenu.Ids(editor.BuildAreaMenu());
                Check(new[] { "areacopy", "areacut", "areaclear", "areacrop" }.All(ids.Contains), "the area's right-click menu offers copy, cut, clear and crop");
                Save(Render(editor), System.IO.Path.Combine(WorkDir("editor"), "editor-select-area.png"));
                editor.SelectTool(Tool.Select);
                Check(editor.Area == null, "picking another tool drops the marked area");
            }
            finally
            {
                settings.EditorAreaShape = keep.Item1; settings.EditorAreaGap = keep.Item2;
                int i = editor.Tabs.ToList().IndexOf(doc);
                if (i >= 0) editor.CloseTab(i, false);
                Pump();
            }
            EditorAreaOverClips(editor, settings);
        }

        /// <summary>Ctrl or Shift and drag with Select marks an area over the clips of a multi-area capture, and its commands act on the clips' pixels.</summary>
        private static void EditorAreaOverClips(EditorWindow editor, AppSettings settings)
        {
            var keepGap = settings.EditorAreaGap;
            Color red = Color.FromRgb(0xE5, 0x39, 0x35), blue = Color.FromRgb(0x1E, 0x40, 0xAF);
            editor.AddTab(Solid(240, 160, Colors.White, new Int32Rect(0, 0, 1, 1), Colors.White), null, "Clips", null);
            Pump();
            var doc = editor.Tabs[editor.ActiveTab];
            int At(int x, int y) { var b = editor.RenderFinal(); return Px(ReadPixels(b), b.PixelWidth, x, y); }
            try
            {
                settings.EditorAreaGap = "Matching";
                // a red clip with a blue square in it, and a second plain clip
                var clip = EditorWindow.PieceItem(Solid(100, 100, red, new Int32Rect(30, 30, 20, 20), blue), new Point(20, 20));
                var other = EditorWindow.PieceItem(Solid(60, 60, blue, new Int32Rect(0, 0, 1, 1), blue), new Point(160, 40));
                editor.AddAnnotation(clip);
                editor.AddAnnotation(other);
                editor.SelectTool(Tool.Select);
                editor.SetSelection(new[] { other });
                int undo = doc.UndoStack.Count;

                editor.TestPickDrag(new Point(60, 60), new Point(60, 60));
                Check(editor.Selection.Count == 2, "clips: a Ctrl or Shift click still adds a clip to the selection (" + editor.Selection.Count + " selected)");
                editor.TestPickDrag(new Point(60, 60), new Point(60, 60));
                Check(editor.Selection.Count == 1 && editor.Selection[0] == other, "clips: a second Ctrl or Shift click takes it out again (" + editor.Selection.Count + " selected)");

                var box = editor.TestPickDrag(new Point(45, 45), new Point(85, 85));
                Check(box == new Rect(45, 45, 40, 40) && editor.CurrentTool == Tool.Select && editor.Selection.Count == 0 && clip.A == new Point(20, 20) && doc.UndoStack.Count == undo,
                    "clips: Ctrl or Shift and drag marks an area on top of a clip without moving or selecting it (" + box + ")");
                var menu = editor.SelectionBoxMenu(new Point(60, 60));
                Check(menu != null && new[] { "areacopy", "areacut", "areaclear", "areaduplicate", "areacrop" }.All(NcMenu.Ids(menu).Contains), "clips: right-clicking the marked area offers its commands");

                MenusClick(menu, "areaduplicate");
                var dup = editor.Selection.SingleOrDefault();
                var pixels = dup == null ? null : PixelArea.FromPng(dup.StampData);
                Check(pixels != null && pixels.PixelWidth == 40 && Near(Px(ReadPixels(pixels), 40, 0, 0), red, 2) && Near(Px(ReadPixels(pixels), 40, 10, 10), blue, 2), "clips: duplicating the area copies the clip's pixels, not the blank canvas");
                editor.Undo();

                editor.TestPickDrag(new Point(45, 45), new Point(85, 85));
                MenusClick(editor.SelectionBoxMenu(new Point(60, 60)), "areaclear");
                Check(Near(At(60, 60), red, 2) && Near(At(25, 25), red, 2) && Near(At(180, 60), blue, 2) && editor.Items.Count == 2, "clips: clearing the area fills it with the clip's own color and leaves the other clip alone");
                editor.Undo();
                Check(Near(At(60, 60), blue, 2), "clips: one undo brings the cleared part back");

                // out past the clip's right edge, across the gap and over all of the second clip
                editor.SetSelection(Array.Empty<Annotation>());
                editor.TestPickDrag(new Point(100, 30), new Point(230, 110));
                settings.EditorAreaGap = "Clear";
                MenusClick(editor.SelectionBoxMenu(new Point(140, 60)), "areaclear");
                Check(editor.Items.Count == 1 && A(At(110, 60)) == 0 && A(At(180, 60)) == 0 && Near(At(60, 60), blue, 2) && Near(At(110, 25), red, 2), "clips: an area across clips clears its part of each, and a fully covered clip goes");
                editor.Undo();
                Check(editor.Items.Count == 2 && Near(At(180, 60), blue, 2) && Near(At(110, 60), red, 2), "clips: undo restores every clip");
                settings.EditorAreaGap = "Matching";

                editor.SelectTool(Tool.Area);
                editor.SetArea(PixelArea.Rectangle(new Rect(45, 45, 40, 40)));
                var lifted = editor.LiftArea(false);
                editor.MoveSelection(new Vector(0, 70));
                Check(lifted != null && Near(At(60, 60), red, 2) && Near(At(60, 130), blue, 2), "clips: moving an area with Select area takes the clip's pixels along");
            }
            finally
            {
                settings.EditorAreaGap = keepGap;
                int i = editor.Tabs.ToList().IndexOf(doc);
                if (i >= 0) editor.CloseTab(i, false);
                Pump();
            }
        }
    }
}
