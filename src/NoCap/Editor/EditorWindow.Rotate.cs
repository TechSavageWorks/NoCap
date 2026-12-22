using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using NoCap.Ui;

namespace NoCap.Editor
{
    /// <summary>Turning the selected items: the round handle beside the selection, the panel, the right-click menu and Alt+arrows.</summary>
    internal sealed partial class EditorWindow
    {
        private const double RotateHandleGap = 26;   // screen pixels from the selection to the middle of the handle

        private sealed class RotateDrag
        {
            public List<(Annotation Item, Annotation Before)> Items;
            public Rect Frame;            // the selection's box before the drag, upright
            public double Angle, Turned;  // its angle then, and how far it has been turned since
            public Point Pivot;
            public int Side;              // the side the handle is on: it stays there during the drag
            public double From;           // the pointer's direction from the pivot at the press
        }

        private RotateDrag _rotateStart;
        // several items keep turning round one point, although their outer box changes shape with every step
        private (List<Annotation> Items, Rect Bounds, Point Pivot)? _lastTurn;

        private bool CanRotateSelection => _selection.Any(a => a.CanRotate)
            && (_tool == Tool.Select || DrawingTool(_tool) || (_tool == Tool.Area && _selection.All(a => a.IsPiece)));

        private Rect SelectionBounds
        {
            get
            {
                var all = Rect.Empty;
                foreach (var a in _selection) all.Union(a.Bounds);
                return all;
            }
        }

        private Point SelectionPivot()
        {
            if (_selection.Count == 1 && _selection[0].KeepsAngle) return _selection[0].Pivot;
            var bounds = SelectionBounds;
            if (_lastTurn is var (items, was, pivot) && items.SequenceEqual(_selection)
                && (was.TopLeft - bounds.TopLeft).Length < 0.01 && (was.BottomRight - bounds.BottomRight).Length < 0.01) return pivot;
            return Annotation.Centre(bounds);
        }

        private void NoteTurn(Point pivot) => _lastTurn = (_selection.ToList(), SelectionBounds, pivot);

        /// <summary>The selection's box as it was before turning, and its angle: one item's own box, or the box round several.</summary>
        private (Rect Frame, double Angle, Point Pivot) RotateFrame()
        {
            if (_rotateStart != null) return (_rotateStart.Frame, _rotateStart.Angle + _rotateStart.Turned, _rotateStart.Pivot);
            var one = _selection.Count == 1 ? _selection[0] : null;
            return one != null ? (one.LocalBounds, one.Angle, one.Pivot) : (SelectionBounds, 0, SelectionPivot());
        }

        /// <summary>Where the handle sits: above the selection, or on the first other side with room for it inside the picture.</summary>
        private (Point Edge, Point Handle, int Side) RotateHandle()
        {
            var (r, angle, pivot) = RotateFrame();
            var c = Annotation.Centre(r);
            double gap = RotateHandleGap * Unit;
            var sides = new[]
            {
                (Edge: new Point(c.X, r.Top), Out: new Vector(0, -gap)), (Edge: new Point(c.X, r.Bottom), Out: new Vector(0, gap)),
                (Edge: new Point(r.Right, c.Y), Out: new Vector(gap, 0)), (Edge: new Point(r.Left, c.Y), Out: new Vector(-gap, 0)),
            };
            (Point Edge, Point Handle, int Side) At(int i, double k) =>
                (Annotation.Turn(sides[i].Edge, pivot, angle), Annotation.Turn(sides[i].Edge + sides[i].Out * k, pivot, angle), i);
            if (_rotateStart != null) return At(Math.Abs(_rotateStart.Side) - 1, Math.Sign(_rotateStart.Side));
            var room = ImageRect;
            double margin = Math.Min(6 * Unit, Math.Min(room.Width, room.Height) / 4);
            room.Inflate(-margin, -margin);
            for (int i = 0; i < sides.Length; i++) if (room.Contains(At(i, 1).Handle)) return At(i, 1);
            // the selection fills the picture: the handle goes inside it
            for (int i = 0; i < sides.Length; i++) if (room.Contains(At(i, -1).Handle)) return At(i, -1);
            return At(0, -1);
        }

        private bool OnRotateHandle(Point p)
        {
            if (!CanRotateSelection || _textEditor != null) return false;
            if (_selection.Count == 1 && HitHandle(_selection[0], p, out _)) return false;
            return (RotateHandle().Handle - p).Length <= 9 * Unit;
        }

        /// <summary>A press on the rotate handle starts turning the selection.</summary>
        private bool GrabRotate(Point p)
        {
            if (!OnRotateHandle(p)) return false;
            BeginRotate(p);
            StartDrag(DragMode.Rotate);
            return true;
        }

        private void BeginRotate(Point p)
        {
            var (frame, angle, pivot) = RotateFrame();
            var at = RotateHandle();
            bool inside = Annotation.Turn(at.Handle, pivot, -angle) is Point h && frame.Contains(h);
            _rotateStart = new RotateDrag
            {
                Items = _selection.Select(a => (a, a.Clone())).ToList(), Frame = frame, Angle = angle, Pivot = pivot,
                Side = (at.Side + 1) * (inside ? -1 : 1), From = Direction(pivot, p),
            };
        }

        private static double Direction(Point from, Point to) => Math.Atan2(to.Y - from.Y, to.X - from.X) * 180 / Math.PI;

        /// <summary>Turns the selection to follow the pointer; Shift stops at every 15 degrees.</summary>
        private void DragRotate(Point p, bool snap)
        {
            var d = _rotateStart;
            if (d == null || (p - d.Pivot).Length < 2 * Unit) return;
            double to = d.Angle + Direction(d.Pivot, p) - d.From;
            to = snap ? Math.Round(to / 15) * 15 : Math.Round(to, 1);
            double turned = Annotation.NormalAngle(to - d.Angle);
            if (turned == d.Turned) return;
            if (!_moved) { BeginLiveChange(); _moved = true; }
            d.Turned = turned;
            foreach (var (item, before) in d.Items)
            {
                item.CopyPlaceFrom(before);
                item.Rotate(turned, d.Pivot);
            }
            Redraw();
        }

        private void EndRotate()
        {
            var d = _rotateStart;
            _rotateStart = null;
            if (d != null && _moved) NoteTurn(d.Pivot);
            Redraw();
            RefreshProperties();
        }

        /// <summary>Turns the selected items together, clockwise, round their middle (one undo step).</summary>
        public void RotateSelection(double degrees)
        {
            if (_mode != DragMode.None || Annotation.NormalAngle(degrees) == 0 || !_selection.Any(a => a.CanRotate)) return;
            CommitText();
            var pivot = SelectionPivot();
            var items = _selection.ToList();
            Commit(() => { foreach (var a in items) a.Rotate(degrees, pivot); });
            NoteTurn(pivot);
            RefreshProperties();
        }

        /// <summary>Sets the angle of each selected item that keeps one, round its own middle; 0 sets it upright again.</summary>
        public void SetSelectionAngle(double degrees)
        {
            double angle = Annotation.NormalAngle(degrees);
            if (_mode != DragMode.None || !_selection.Any(a => a.KeepsAngle && a.Angle != angle)) return;
            CommitText();
            var items = _selection.Where(a => a.KeepsAngle).ToList();
            Commit(() => { foreach (var a in items) a.Angle = angle; });
            RefreshProperties();
        }

        private void DrawRotateHandle(double u)
        {
            if (_selection.Count == 0 || !CanRotateSelection || _textEditor != null || _mode == DragMode.Band) return;
            var (edge, at, _) = RotateHandle();
            var stem = new Line { X1 = edge.X, Y1 = edge.Y, X2 = at.X, Y2 = at.Y, StrokeThickness = 1.5 * u, IsHitTestVisible = false };
            stem.SetResourceReference(Shape.StrokeProperty, "Nc.Accent");
            _overlay.Children.Add(stem);
            double size = 18 * u;
            var knob = new Ellipse { Width = size, Height = size, StrokeThickness = 1.5 * u, Fill = Brushes.White, Tag = "rotate" };
            knob.SetResourceReference(Shape.StrokeProperty, "Nc.Accent");
            Canvas.SetLeft(knob, at.X - size / 2); Canvas.SetTop(knob, at.Y - size / 2);
            _overlay.Children.Add(knob);
            var arrow = new Path
            {
                Data = Geometry.Parse(EditorIcons.RotateRight), StrokeThickness = 2, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
                IsHitTestVisible = false, RenderTransform = new MatrixTransform(0.7 * u, 0, 0, 0.7 * u, at.X - 5.6 * u, at.Y - 5.6 * u),
            };
            arrow.SetResourceReference(Shape.StrokeProperty, "Nc.Accent");
            _overlay.Children.Add(arrow);
            if (_rotateStart == null || !_moved) return;
            var text = new TextBlock { Text = AngleText(RotateFrame().Angle), FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White };
            var label = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0xE6, 0x20, 0x24, 0x2A)), CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 2, 6, 2),
                Child = text, IsHitTestVisible = false, Tag = "angle", RenderTransform = new MatrixTransform(u, 0, 0, u, at.X + 16 * u, at.Y - 10 * u),
            };
            _overlay.Children.Add(label);
        }

        private static string AngleText(double angle) => Annotation.NormalAngle(angle).ToString("0.#", CultureInfo.CurrentCulture) + "°";

        // ---------- panel and menu ----------

        private void RotateSection()
        {
            if (!_selection.Any(a => a.CanRotate)) return;
            var p = Section("Rotate");
            p.Children.Add(SquareButton(EditorIcons.RotateLeft, "Rotate left 90°", () => RotateSelection(-90)));
            p.Children.Add(SquareButton(EditorIcons.RotateRight, "Rotate right 90°", () => RotateSelection(90)));
            var first = _selection.FirstOrDefault(a => a.KeepsAngle);
            if (first != null)
            {
                bool same = _selection.Where(a => a.KeepsAngle).All(a => a.Angle == first.Angle);
                string shown = same ? AngleText(first.Angle) : "";
                var box = new TextBox { Text = shown, Width = 62, MinHeight = 30, Margin = new Thickness(0, 0, 4, 4), VerticalContentAlignment = VerticalAlignment.Center, ToolTip = "Angle in degrees, clockwise. Press Enter to apply." };
                AutomationProperties.SetName(box, "Angle");
                void Apply()
                {
                    if (box.Text == shown) return;
                    var typed = box.Text.Replace("°", "").Trim();
                    if (double.TryParse(typed, NumberStyles.Float, CultureInfo.CurrentCulture, out double v) && !double.IsNaN(v) && !double.IsInfinity(v)) SetSelectionAngle(v);
                    else box.Text = shown;
                }
                box.KeyDown += (s, e) => { if (e.Key == Key.Enter) { Apply(); e.Handled = true; } };
                // Only while the box is still in the panel: a new selection rebuilds the panel, and the number was for the old one.
                box.LostKeyboardFocus += (s, e) => { if (p.IsVisible && _props.Children.Contains(p)) Apply(); };
                p.Children.Add(box);
                if (_selection.Any(a => a.Angle != 0)) p.Children.Add(SmallButton("Upright", null, "Set upright again (0°)", () => SetSelectionAngle(0)));
            }
            Hint("Drag the round handle to rotate, with Shift for steps of 15°. Alt+Left and Alt+Right turn by 1°.");
        }

        private void AddRotateItems(ContextMenu m)
        {
            bool any = _selection.Any(a => a.CanRotate);
            NcMenu.Item(m, "rotateright", "Rotate _right 90°", () => RotateSelection(90), null, EditorIcons.RotateRight, any);
            NcMenu.Item(m, "rotateleft", "Rotate _left 90°", () => RotateSelection(-90), null, EditorIcons.RotateLeft, any);
            NcMenu.Item(m, "upright", "Set upri_ght", () => SetSelectionAngle(0), null, null, _selection.Any(a => a.Angle != 0));
        }

        // ---------- test hooks ----------

        /// <summary>The rotate handle's middle, or null when there is none.</summary>
        internal Point? RotateHandlePoint => _overlay.Children.OfType<Ellipse>().Any(x => Equals(x.Tag, "rotate")) ? RotateHandle().Handle : (Point?)null;

        /// <summary>Test hook: presses the rotate handle, moves through the points and lets go. False when the press missed it.</summary>
        internal bool TestRotateDrag(bool snap, params Point[] path)
        {
            if (RotateHandlePoint is not Point at || !OnRotateHandle(at)) return false;
            _moved = false;
            BeginRotate(at);
            _mode = DragMode.Rotate;
            foreach (var p in path) DragRotate(p, snap);
            _mode = DragMode.None;
            EndRotate();
            return true;
        }

        /// <summary>Test hook: drags a resize or tail handle of the one selected item, as the mouse does.</summary>
        internal void TestHandleDrag(string id, Point to)
        {
            var a = _selection.Single();
            _handle = id; _moved = false;
            _handleStartBox = a.HandleBox; _handleStartSource = a.SourceRect;
            UpdateHandleDrag(to, false);
            _moved = false;
        }

        /// <summary>Test hook: where a handle of the one selected item is drawn.</summary>
        internal Point TestHandlePoint(string id) => HandlesOf(_selection.Single()).First(h => h.Id == id).P;
    }
}
