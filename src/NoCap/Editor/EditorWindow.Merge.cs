using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using NoCap.Ui;

namespace NoCap.Editor
{
    internal sealed partial class EditorWindow
    {
        private void AddMergeItems(ContextMenu menu)
        {
            NcMenu.Item(menu, "merge", "_Merge selected", MergeSelected, "Ctrl+E", EditorIcons.Merge, _selection.Count >= 2);
            NcMenu.Item(menu, "flatten", "F_latten image", FlattenImage, "Ctrl+Shift+E", EditorIcons.Flatten, _doc.Items.Count > 0);
        }

        private void AddMergeItems(PopupMenu menu)
        {
            menu.Item("Merge selected", MergeSelected, EditorIcons.Merge, "Ctrl+E", _selection.Count >= 2);
            menu.Item("Flatten image", FlattenImage, EditorIcons.Flatten, "Ctrl+Shift+E", _doc.Items.Count > 0);
        }

        // WPF's descendant bounds omit the pixels drawn outside a visual by its
        // effects. Include each effect at its own level (e.g. feather inside shadow).
        private static Rect ArtworkBounds(Visual visual)
        {
            var bounds = VisualTreeHelper.GetContentBounds(visual);
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(visual); i++)
            {
                var child = (Visual)VisualTreeHelper.GetChild(visual, i);
                var drawn = ArtworkBounds(child);
                if (!drawn.IsEmpty) bounds.Union(child.TransformToAncestor(visual).TransformBounds(drawn));
            }
            if (bounds.IsEmpty) return bounds;
            var effect = VisualTreeHelper.GetEffect(visual);
            if (effect is BlurEffect blur) bounds.Inflate(blur.Radius, blur.Radius);
            if (effect is DropShadowEffect shadow)
            {
                var radius = shadow.BlurRadius + shadow.ShadowDepth;
                bounds.Inflate(radius, radius);
            }
            return bounds;
        }

        // Render just the chosen artwork on a transparent layer. Sampling tools still need
        // the same source pixels as in the editor, including any unselected picture pieces.
        private Annotation RenderMergedPiece(IList<Annotation> items)
        {
            var size = ImageRect.Size;
            var layer = new Canvas { Width = size.Width, Height = size.Height, ClipToBounds = true };
            NeonCompositor.AddItems(layer, _doc.Image, items, _doc.Items);
            layer.Measure(size);
            layer.Arrange(ImageRect);
            layer.UpdateLayout();

            // Use the drawn extent, including shadows, glows and callout tails. Render only
            // this tile, aligned to original image pixels regardless of the editor zoom.
            var bounds = ArtworkBounds(layer);
            bounds.Intersect(ImageRect);
            if (bounds.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0) return null;
            int x = (int)Math.Floor(bounds.Left), y = (int)Math.Floor(bounds.Top);
            int width = (int)Math.Ceiling(bounds.Right) - x, height = (int)Math.Ceiling(bounds.Bottom) - y;
            // Re-arrange after translating so WPF applies the tile offset before drawing.
            layer.RenderTransform = new TranslateTransform(-x, -y);
            layer.Arrange(ImageRect);
            var pixels = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            pixels.Render(layer);
            pixels.Freeze();
            return NewPiece(pixels, new Point(x, y));
        }

        internal void MergeSelected()
        {
            if (_mode != DragMode.None || _selection.Count < 2) return;
            CommitText();
            var selected = new HashSet<Annotation>(_selection);
            var items = _doc.Items.Where(selected.Contains).ToList();
            if (items.Count < 2) return;
            Annotation piece;
            try { piece = RenderMergedPiece(items); }
            catch (Exception ex)
            {
                NcDialog.Error(this, "Couldn't merge selected items", "The selected items couldn't be rendered as a picture.", ex);
                return;
            }
            if (piece == null) { Flash("The selection is outside the image"); return; }

            // Keep the top selected item's place in the stack and leave other items editable.
            if (_tool != Tool.Select) SelectTool(Tool.Select);
            Commit(() =>
            {
                _doc.Items[_doc.Items.IndexOf(items.Last())] = piece;
                _doc.Items.RemoveAll(selected.Contains);
                _selection.Clear();
                _selection.Add(piece);
                _pointSelection = null;
            });
            RefreshProperties();
            Flash("Merged " + items.Count + " items");
        }

        internal void FlattenImage()
        {
            if (_mode != DragMode.None) return;
            CommitText();
            if (_doc.Items.Count == 0) return;
            BitmapSource image;
            try { image = RenderDocument(_doc); }
            catch (Exception ex)
            {
                NcDialog.Error(this, "Couldn't flatten image", "The picture and its items couldn't be combined.", ex);
                return;
            }

            // Snapshot the original image AND the artwork together. This is one normal edit,
            // so undo, redo, project history and capture autosave all use their usual paths.
            if (_tool != Tool.Select) SelectTool(Tool.Select);
            Commit(() =>
            {
                _doc.Image = image;
                _doc.Items.Clear();
                _selection.Clear();
                _pointSelection = null;
                LoadImage();
            });
            RefreshProperties();
            Flash("Image flattened");
        }
    }
}
