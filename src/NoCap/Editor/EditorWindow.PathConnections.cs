using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Shapes;

namespace NoCap.Editor
{
    internal sealed partial class EditorWindow
    {
        private (Annotation Item, bool Start, Point At)? _pathSnap;

        private static bool ConnectablePath(Annotation item) => !item.ClosedPath
            && (item.Kind == Tool.Arrow || item.Kind == Tool.Line
                || (item.Kind == Tool.Pen && (item.Anchors?.Count >= 2 || item.Points?.Count >= 2)));

        private static Point EndOf(Annotation item, bool start)
        {
            if (item.Anchors != null) return (start ? item.Anchors[0] : item.Anchors.Last()).At;
            if (item.Kind == Tool.Pen) return start ? item.Points[0] : item.Points.Last();
            return start ? item.A : item.B;
        }

        private Point SnapPathEnd(Annotation source, int index, Point pointer)
        {
            _pathSnap = null;
            if (!ConnectablePath(source) || (index != 0 && index != source.Anchors.Count - 1)
                || (source.Kind == Tool.Arrow && index != 0) || (Keyboard.Modifiers & ModifierKeys.Alt) != 0) return pointer;
            bool sourceStart = index == 0;
            double nearest = 12 * Unit;
            foreach (var target in _doc.Items.Where(ConnectablePath))
            {
                bool same = ReferenceEquals(source, target);
                if ((same && source.Anchors.Count < 3) || (source.Kind == Tool.Arrow && target.Kind == Tool.Arrow)) continue;
                foreach (bool start in new[] { true, false })
                {
                    if ((same && start == sourceStart) || (!start && target.Kind == Tool.Arrow)) continue;
                    var end = EndOf(target, start);
                    double distance = (pointer - end).Length;
                    if (distance > nearest) continue;
                    nearest = distance;
                    _pathSnap = (target, start, end);
                }
            }
            return _pathSnap?.At ?? pointer;
        }

        private void DrawPathSnap(double unit)
        {
            if (_pathSnap == null) return;
            var point = _pathSnap.Value.At;
            double size = 21 * unit;
            var ring = new Ellipse { Width = size, Height = size, StrokeThickness = 2 * unit, IsHitTestVisible = false, Tag = "path-snap" };
            ring.SetResourceReference(Shape.StrokeProperty, "Nc.AccentText");
            ring.SetResourceReference(Shape.FillProperty, "Nc.AccentSoft");
            System.Windows.Controls.Canvas.SetLeft(ring, point.X - size / 2);
            System.Windows.Controls.Canvas.SetTop(ring, point.Y - size / 2);
            _overlay.Children.Add(ring);
        }

        private static void ReverseAnchors(List<PathAnchor> anchors)
        {
            anchors.Reverse();
            foreach (var anchor in anchors) (anchor.In, anchor.Out) = (anchor.Out, anchor.In);
        }

        private void JoinSnappedPath()
        {
            if (_pathSnap == null || !_moved || _selection.Count != 1 || (Keyboard.Modifiers & ModifierKeys.Alt) != 0) return;
            var source = _selection[0];
            var target = _pathSnap.Value;
            if (!_doc.Items.Contains(target.Item)) return;
            var joined = source.Anchors;
            bool sourceStart = _activeAnchor == 0;
            if (ReferenceEquals(source, target.Item))
            {
                var first = joined[0];
                var last = joined.Last();
                first.In = last.In;
                joined.RemoveAt(joined.Count - 1);
                source.ClosedPath = true;
            }
            else
            {
                var other = (target.Item.Anchors ?? PathAnchor.From(target.Item)).Select(a => a.Clone()).ToList();
                if (sourceStart)
                {
                    if (target.Start) ReverseAnchors(other);
                    joined[0].In = other.Last().In;
                    joined.InsertRange(0, other.Take(other.Count - 1));
                }
                else
                {
                    if (!target.Start) ReverseAnchors(other);
                    joined.Last().Out = other[0].Out;
                    joined.AddRange(other.Skip(1));
                }
                if (target.Item.Kind == Tool.Arrow)
                {
                    if (sourceStart) ReverseAnchors(joined);
                    source.Kind = Tool.Arrow;
                }
                _doc.Items.Remove(target.Item);
                if (_hover == target.Item) _hover = null;
            }
            _activeAnchor = 0;
            _pointSelection = null;
            // The drag already recorded the pre-join snapshot. Finish as one undo action.
            MarkDirty();
        }

        internal bool TestDragPathEnd(Annotation item, int index, Point pointer)
        {
            SetSelection(new[] { item });
            _activeAnchor = index;
            BeginLiveChange();
            _moved = true;
            MovePathHandle(item, "pt" + index, pointer, false);
            DrawSelection();
            bool indicator = _overlay.Children.OfType<Ellipse>().Any(x => Equals(x.Tag, "path-snap"));
            JoinSnappedPath();
            _pathSnap = null;
            _moved = false;
            Redraw();
            return indicator;
        }

        private void SplitPathPoint(Annotation item, int index)
        {
            Annotation second = null;
            Commit(() =>
            {
                var points = item.Anchors;
                if (item.ClosedPath)
                {
                    item.Anchors = points.Skip(index).Concat(points.Take(index + 1)).Select(a => a.Clone()).ToList();
                    item.ClosedPath = false;
                    return;
                }
                second = item.Clone();
                second.Anchors = points.Skip(index).Select(a => a.Clone()).ToList();
                item.Anchors = points.Take(index + 1).ToList();
                if (item.Kind == Tool.Arrow) item.Kind = Tool.Line;
                _doc.Items.Insert(_doc.Items.IndexOf(item) + 1, second);
            });
            SetSelection(new[] { second ?? item });
        }
    }
}
