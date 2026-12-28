using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using NoCap.Ui;

namespace NoCap.Editor
{
    /// <summary>
    /// Round tools drawn from the centre, the freeform (lasso) shape of spotlights and magnifiers, and the magnifier's two modes.
    /// Mouse-down is the centre of an ellipse, spotlight or magnifier and the drag sets its half-size; Alt draws corner to corner instead,
    /// and Shift keeps a circle or square either way.
    /// </summary>
    internal sealed partial class EditorWindow
    {
        private MagnifyMode _magnifyMode = MagnifyMode.Callout;
        private Rect _handleStartSource;

        /// <summary>Tools whose drag starts at the centre (the round ones, and the spotlight and magnifier whatever their shape).</summary>
        internal static bool DrawsFromCentre(Tool k) => k == Tool.Ellipse || k == Tool.Spotlight || k == Tool.Magnify;

        /// <summary>The two corners a drawing drag from start to p gives, with the keys held.</summary>
        internal static (Point A, Point B) DragBox(Tool kind, Point start, Point p, ModifierKeys mods)
        {
            bool shift = (mods & ModifierKeys.Shift) != 0, alt = (mods & ModifierKeys.Alt) != 0;
            if (DrawsFromCentre(kind) && !alt)
            {
                var v = p - start;
                double hx = Math.Abs(v.X), hy = Math.Abs(v.Y);
                if (shift) hx = hy = Math.Max(hx, hy);
                return (new Point(start.X - hx, start.Y - hy), new Point(start.X + hx, start.Y + hy));
            }
            if (shift && kind != Tool.CutOut) p = Constrain(start, p, kind);
            return (start, p);
        }

        /// <summary>A spotlight or magnifier drawn as a lasso.</summary>
        private static bool IsLasso(Annotation d) => (d.Kind == Tool.Spotlight || d.Kind == Tool.Magnify) && d.Shape == ShapeKind.Freeform;

        /// <summary>The mouse moved during a drawing drag.</summary>
        private void DragDraft(Point p, ModifierKeys mods)
        {
            var d = _draft;
            if (d.Kind == Tool.Pen)
            {
                if ((p - d.Points[d.Points.Count - 1]).Length >= 1.5) d.Points.Add(p);
                d.B = p;
                return;
            }
            if (IsLasso(d))
            {
                // the lasso follows the mouse; its box and outline are measured as it goes so the preview is the real thing
                if (d.Points == null) d.Points = new List<Point> { _dragStart };
                if ((p - d.Points[d.Points.Count - 1]).Length >= 1.5) d.Points.Add(p);
                var outline = Annotation.NormaliseOutline(d.Points, out var box);
                if (outline != null) { d.Outline = outline; d.A = box.TopLeft; d.B = box.BottomRight; }
                return;
            }
            var r = DragBox(d.Kind, _dragStart, p, mods);
            d.A = r.A; d.B = r.B;
        }

        /// <summary>A lasso ends: the item keeps its outline (0..1 in its box), not the mouse path.</summary>
        private static void EndLasso(Annotation d)
        {
            var outline = Annotation.NormaliseOutline(d.Points, out var box);
            d.Points = null;
            if (outline == null || box.Width < 3 || box.Height < 3) { d.Outline = null; d.B = d.A; return; }
            d.Outline = outline;
            d.A = box.TopLeft; d.B = box.BottomRight;
        }

        /// <summary>Resizes a callout magnifier's area by one of its corners; the area keeps the loupe's proportions, so the zoom changes and the loupe stays put.</summary>
        private void DragSourceCorner(Annotation a, string handle, Point p)
        {
            var s = _handleStartSource;
            var box = a.Box;
            var fixedCorner = handle == "snw" ? s.BottomRight : handle == "sne" ? s.BottomLeft : handle == "ssw" ? s.TopRight : s.TopLeft;
            var v = p - fixedCorner;
            double aspect = box.Width / Math.Max(1, box.Height);
            double w = Math.Max(Math.Abs(v.X), Math.Abs(v.Y) * aspect);
            w = Math.Max(4, Math.Min(w, box.Width));
            double h = w / aspect;
            var r = new Rect(fixedCorner, fixedCorner + new Vector((v.X < 0 ? -1 : 1) * w, (v.Y < 0 ? -1 : 1) * h));
            a.Zoom = Math.Max(1, box.Width / w);
            a.Source = Annotation.Centre(r);
        }

        /// <summary>Switches magnifiers between a callout loupe and enlarging in place; the area they enlarge stays the same.</summary>
        public void SetMagnifyMode(MagnifyMode mode)
        {
            _magnifyMode = mode;
            SaveToolStyle();
            ApplyToSelection(a => a.Kind == Tool.Magnify && a.Mode != mode, a =>
            {
                var src = a.SourceRect;
                a.Mode = mode;
                PlaceMagnifierFor(a, src);
            });
            RefreshProperties();
        }

        /// <summary>Changes the zoom; a magnifier in place keeps its area and grows or shrinks around it.</summary>
        internal void SetMagnifyZoom(double zoom)
        {
            _magnifyZoom = zoom;
            SaveToolStyle();
            ApplyToSelection(a => a.Kind == Tool.Magnify, a =>
            {
                var src = a.SourceRect;
                a.Zoom = zoom;
                if (a.Mode == MagnifyMode.InPlace) PlaceMagnifierFor(a, src);
            });
            RefreshProperties();
        }

        /// <summary>The shape for new callouts, or for new spotlights and magnifiers, and for the selected ones (one undo step).</summary>
        internal void SetShape(Tool kind, ShapeKind shape)
        {
            if (kind == Tool.Callout) _calloutShape = shape; else _focusShape = shape;
            SaveToolStyle();
            ApplyToSelection(a => (a.Kind == Tool.Callout && shape != ShapeKind.Freeform) || a.Kind == Tool.Spotlight || a.Kind == Tool.Magnify, a => a.Shape = shape);
            RefreshProperties();
        }

        private void ModeSection(Annotation first)
        {
            var current = first != null && first.Kind == Tool.Magnify ? first.Mode : _magnifyMode;
            var p = Section("Zoom style");
            foreach (var (mode, label, icon, tip) in new[]
            {
                (MagnifyMode.Callout, "Callout", FocusIcons.MagnifyCallout, "An outline on the area, joined to an enlarged loupe beside it"),
                (MagnifyMode.InPlace, "In place", FocusIcons.MagnifyInPlace, "The area is enlarged right where it is, with nothing joining it"),
            })
            {
                var b = new ToggleButton { Style = (Style)Application.Current.Resources["Nc.Tool"], Content = Icons.WithText(icon, label), IsChecked = mode == current, Margin = new Thickness(0, 0, 4, 4), ToolTip = tip };
                AutomationName(b, "Zoom style " + label);
                var m = mode;
                b.Click += (s, e) => SetMagnifyMode(m);
                p.Children.Add(b);
            }
        }

        /// <summary>Shapes offered for a kind: callouts have their bubble, spotlights and magnifiers the freeform lasso.</summary>
        internal static ShapeKind[] ShapesFor(Tool kind) => kind == Tool.Callout
            ? new[] { ShapeKind.Rounded, ShapeKind.Rectangle, ShapeKind.Ellipse }
            : new[] { ShapeKind.Ellipse, ShapeKind.Rectangle, ShapeKind.Rounded, ShapeKind.Freeform };

        private static string ShapeIcon(ShapeKind o, Tool kind) =>
            o == ShapeKind.Ellipse ? Icons.Ellipse : o == ShapeKind.Rectangle ? Icons.Rectangle : o == ShapeKind.Freeform ? FocusIcons.Lasso
            : kind == Tool.Callout ? EditorIcons.Callout : FocusIcons.Rounded;

        private static string ShapeLabel(ShapeKind o, Tool kind) =>
            o == ShapeKind.Rounded ? (kind == Tool.Callout ? "Bubble" : "Rounded") : o == ShapeKind.Freeform ? "Freeform" : o.ToString();

        /// <summary>Test hook: a drawing drag with the given tool from start through each point of path, with these keys held, run by the same code as the mouse.
        /// Returns the item it added (null if none).</summary>
        internal Annotation TestDraw(Tool tool, Point start, IList<Point> path, ModifierKeys mods = ModifierKeys.None)
        {
            if (_tool != tool) SelectTool(tool);
            int before = _doc.Items.Count;
            var last = _doc.Items.LastOrDefault();
            _dragStart = start;
            _draft = NewItem(tool, start);
            _mode = DragMode.Draw;
            foreach (var p in path) DragDraft(new Point(Math.Max(0, Math.Min(_doc.Image.PixelWidth, p.X)), Math.Max(0, Math.Min(_doc.Image.PixelHeight, p.Y))), mods);
            var d = _draft;
            _draft = null; _mode = DragMode.None;
            FinishDraft(d);
            CommitText();
            var added = _doc.Items.LastOrDefault();
            return _doc.Items.Count > before && added != last ? added : null;
        }

        /// <summary>Test hook: the handles a selected item shows.</summary>
        internal IReadOnlyList<(string Id, Point P)> TestHandles(Annotation a) => HandlesOf(a).ToList();

        /// <summary>Test hook: a handle drag on the selected item, as the mouse does it (one undo step).</summary>
        internal void TestDragHandle(Annotation a, string handle, Point to, bool keepAspect = false)
        {
            SetSelection(new[] { a });
            _handleStartBox = a.HandleBox;
            _handleStartSource = a.SourceRect;
            BeginLiveChange();
            DragHandle(a, handle, to, keepAspect);
            Redraw();
        }
    }

    /// <summary>Icons for the shape and zoom style choices (same 16 x 16 grid as Ui/Icons).</summary>
    internal static class FocusIcons
    {
        public const string Rounded = "M5,3.5 H11 A2.5,2.5 0 0 1 13.5,6 V10 A2.5,2.5 0 0 1 11,12.5 H5 A2.5,2.5 0 0 1 2.5,10 V6 A2.5,2.5 0 0 1 5,3.5 Z";
        public const string Lasso = "M3,7 C3,3.5 8,2.5 11.5,4 C14.5,5.5 13.5,9.5 10,10.5 C7,11.5 4.5,11 3.5,9.5 C3,8.8 3,7.8 3,7 Z M5,11 C4.5,12.5 5.5,13.5 6.5,14";
        public const string MagnifyCallout = "M4,4 A2,2 0 1 0 4,8 A2,2 0 1 0 4,4 Z M10.5,6.5 A3.5,3.5 0 1 0 10.5,13.5 A3.5,3.5 0 1 0 10.5,6.5 Z M5.6,7.4 L8,8.6";
        public const string MagnifyInPlace = "M8,2.5 A5.5,5.5 0 1 0 8,13.5 A5.5,5.5 0 1 0 8,2.5 Z M8,6 A2,2 0 1 0 8,10 A2,2 0 1 0 8,6 Z";
    }
}
