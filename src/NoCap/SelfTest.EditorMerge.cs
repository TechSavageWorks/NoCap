using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Controls;
using NoCap.Editor;

namespace NoCap
{
    internal static partial class SelfTest
    {
        private static void TestEditorMerge(AppSettings settings, string dir)
        {
            const int w = 192, h = 156;
            var editor = new EditorWindow(Solid(w, h, Colors.White), null, "Combine", settings, null);
            try
            {
                var doc = editor.Tabs[0];
                var background = doc.Image;
                var blank = editor.BuildCanvasMenu(new Point(), null);
                editor.MergeSelected();
                editor.FlattenImage();
                Check(!MenusEnabled(blank, "merge") && !MenusEnabled(blank, "flatten") && !doc.Dirty && doc.UndoStack.Count == 0,
                    "combine: a plain image has no applicable commands or empty history entries");

                // Two crossing pieces, with other artwork below, between and above them.
                Annotation Piece(int x, int y, int width, int height, Color color) =>
                    EditorWindow.PieceItem(Solid(width, height, color), new Point(x, y));
                var under = Piece(17, 15, 8, 8, Colors.Green);
                var horizontal = Piece(8, 62, 158, 64, Colors.DarkBlue);
                var middle = Piece(112, 35, 10, 12, Colors.Red);
                var vertical = Piece(59, 8, 32, 101, Colors.Gold);
                var over = Piece(67, 73, 8, 8, Colors.Magenta);
                foreach (var a in new[] { under, horizontal, middle, vertical, over }) editor.AddAnnotation(a);
                editor.SetSelection(new[] { vertical });
                int history = doc.UndoStack.Count;
                editor.MergeSelected();
                Check(!MenusEnabled(editor.BuildCanvasMenu(vertical.A, vertical), "merge") && doc.UndoStack.Count == history,
                    "combine: one selected item cannot be merged");

                editor.SetSelection(new[] { vertical, horizontal });
                var before = ReadPixels(editor.RenderFinal());
                var picture = editor.BuildCanvasMenu(new Point(180, 10), null);
                var shape = editor.BuildCanvasMenu(vertical.A, vertical);
                var area = editor.BuildAreaMenu(editor.SelectionArea);
                Check(new[] { picture, shape, area }.All(m => MenusEnabled(m, "merge") && MenusEnabled(m, "flatten"))
                    && NcMenu.Find(picture, "merge").InputGestureText == "Ctrl+E"
                    && NcMenu.Find(shape, "flatten").InputGestureText == "Ctrl+Shift+E",
                    "combine: right-clicking blank space, an item or the selection box exposes both shortcuts");

                MenusClick(picture, "merge");
                var merged = editor.Selection.Single();
                Check(merged.IsPiece && editor.Items.SequenceEqual(new[] { under, middle, merged, over })
                    && doc.Image == background && merged.Box == new Rect(8, 8, 158, 118)
                    && doc.UndoStack.Count == history + 1 && doc.RedoStack.Count == 0,
                    "combine: the selection becomes one movable piece in the upper selected slot at native size (" + merged.Box + ")");
                var patch = PixelArea.FromPng(merged.StampData);
                var pixels = ReadPixels(patch);
                Check(pixels[10 * patch.PixelWidth + 12] == 0 && pixels[30 * patch.PixelWidth + 108] == 0
                    && pixels[70 * patch.PixelWidth + 62] == unchecked((int)0xFFFFD700)
                    && ReadPixels(editor.RenderFinal()).SequenceEqual(before),
                    "combine: gaps stay transparent, unrelated items stay separate, and drawing order wins over click order");
                editor.MoveSelection(new Vector(4, 8));
                Check(editor.Selection.Single().A == new Point(12, 16) && middle.A == new Point(112, 35)
                    && ReadPixels(editor.RenderFinal())[10 * w + 60] == -1, "combine: the merged artwork moves together and uncovers the background");
                editor.Undo();
                editor.Undo();
                Check(editor.Items.Count == 5 && doc.Image == background && ReadPixels(editor.RenderFinal()).SequenceEqual(before),
                    "combine: undo restores all separate items and their original pixels");
                editor.Redo();
                Check(editor.Items.Count == 4 && ReadPixels(editor.RenderFinal()).SequenceEqual(before),
                    "combine: redo restores the merged result");

                editor.SetSelection(new[] { editor.Items.First() });
                MenusClick(editor.BuildCanvasMenu(new Point(), editor.Items.First()), "flatten");
                Check(editor.Items.Count == 0 && editor.Selection.Count == 0 && doc.Image != background
                    && doc.Image.PixelWidth == w && doc.Image.PixelHeight == h && ReadPixels(doc.Image).SequenceEqual(before)
                    && doc.UndoStack.Count == history + 2 && doc.RedoStack.Count == 0,
                    "combine: flatten includes unselected artwork, keeps exact pixels and takes one undo step");
                var file = Path.Combine(dir, "combine.nocap");
                ProjectFile.Save(file, doc.Image, doc.Items, doc.Info, doc.Title, doc.UndoStack, doc.RedoStack);
                var saved = ProjectFile.Load(file);
                Check(saved.Items.Count == 0 && ReadPixels(saved.Image).SequenceEqual(before) && saved.Undo[0].Items.Count == 4
                    && saved.Undo[1].Items.Count == 5 && saved.Undo[0].Items[2].StampData.SequenceEqual(merged.StampData),
                    "combine: a reopened project preserves the flattened pixels and both editable history states");
                editor.Undo();
                Check(editor.Items.Count == 4 && doc.Image == background && ReadPixels(editor.RenderFinal()).SequenceEqual(before),
                    "combine: undo flatten restores the base and editable artwork");
                editor.Redo();
                Check(editor.Items.Count == 0 && ReadPixels(editor.RenderFinal()).SequenceEqual(before),
                    "combine: redo flatten restores the exact composition");

                // Exercise the selection panel at its minimum width, with a shape and a
                // shadowed piece. Transparent artwork must not include the selection guides.
                var second = editor.AddTab(Solid(w, h, Colors.Transparent), null, "Effects", null);
                var shadow = Piece(32, 27, 55, 40, Colors.Blue);
                shadow.Shadow = true;
                var box = new Annotation { Kind = Tool.Rectangle, A = new Point(98, 52), B = new Point(160, 100),
                    Stroke = 4, Colour = Colors.Green, Fill = Colors.Gold };
                editor.AddAnnotation(shadow);
                editor.AddAnnotation(box);
                editor.SetSelection(new[] { shadow, box });
                var artwork = ReadPixels(editor.RenderFinal());
                double previousWidth = settings.EditorPanelWidth;
                try
                {
                    editor.SetPanelWidth(EditorWindow.MinPanelWidth, save: false);
                    var root = (FrameworkElement)editor.Content;
                    root.Measure(new Size(650, 520));
                    root.Arrange(new Rect(0, 0, 650, 520));
                    root.UpdateLayout();
                    var buttons = Descendants(root).OfType<Button>().Where(b => b.Content as string == "Merge" || b.Content as string == "Flatten").ToList();
                    Check(buttons.Count == 2 && buttons.All(b => b.IsEnabled && b.ActualWidth > 55 && b.ActualHeight >= 26),
                        "combine: Merge and Flatten are both visible in the narrow selection panel");
                    buttons.Single(b => b.Content as string == "Merge").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                finally { settings.EditorPanelWidth = previousWidth; }
                Check(second.Items.Count == 1 && second.Items[0].IsPiece && second.Items[0].Box.Left < shadow.A.X
                    && ReadPixels(editor.RenderFinal()).SequenceEqual(artwork),
                    "combine: merging shapes and picture pieces retains the shadow and transparent edges");
                editor.FlattenImage();
                Check(second.Items.Count == 0 && ReadPixels(second.Image).SequenceEqual(artwork)
                    && doc.UndoStack.Count == history + 2 && ReadPixels(doc.Image).SequenceEqual(before),
                    "combine: flatten affects only the active tab");

                // A sampling tool needs the pixels under it, but the rest of that
                // source piece must remain separate from the new, transparent piece.
                var source = Piece(8, 8, 64, 64, Colors.Magenta);
                var mosaic = new Annotation { Kind = Tool.Pixelate, A = new Point(20, 20), B = new Point(50, 50), Stroke = 4 };
                var corner = Piece(185, 147, 16, 16, Colors.Gold);
                editor.AddAnnotation(source);
                editor.AddAnnotation(mosaic);
                editor.AddAnnotation(corner);
                editor.SetSelection(new[] { mosaic, corner });
                var sampled = ReadPixels(editor.RenderFinal());
                editor.MergeSelected();
                var tile = editor.Selection.Single();
                var data = ReadPixels(PixelArea.FromPng(tile.StampData));
                Check(editor.Items.Count == 2 && editor.Items[0] == source && tile.Box.Right == w && tile.Box.Bottom == h
                    && data[10 * (int)tile.Box.Width + 10] == unchecked((int)0xFFFF00FF)
                    && data[39 * (int)tile.Box.Width + 39] == 0 && ReadPixels(editor.RenderFinal()).SequenceEqual(sampled),
                    "combine: a merged effect samples the picture below, preserves gaps and clips to the canvas edge");
            }
            finally { editor.DiscardAndClose(); }
        }
    }
}
