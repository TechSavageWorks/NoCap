using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using NoCap.Ui;

namespace NoCap.Editor
{
    internal sealed partial class EditorWindow
    {
        private Annotation _pathDraft;
        private int _activeAnchor;
        private Annotation _pointSelection;
        private bool _convertPathPoint;

        private void PenPoint(Point point, int clicks)
        {
            if (_pathDraft == null)
            {
                SetSelection(Array.Empty<Annotation>());
                _pathDraft = new Annotation { Kind = Tool.Pen, A = point, B = point, Colour = _colour, Stroke = _stroke, Anchors = new List<PathAnchor>() };
            }
            var anchors = _pathDraft.Anchors;
            bool close = anchors.Count >= 3 && (anchors[0].At - point).Length <= 8 * Unit;
            if (close || (clicks >= 2 && anchors.Count >= 2))
            {
                FinishPen(close);
                return;
            }
            if (anchors.Count > 0 && (Keyboard.Modifiers & ModifierKeys.Shift) != 0)
                point = Constrain(anchors.Last().At, point, Tool.Line);
            anchors.Add(new PathAnchor(point));
            StartDrag(DragMode.PenAnchor);
            Redraw();
        }

        private void ShapePenPoint(Point pointer)
        {
            var anchor = _pathDraft.Anchors.Last();
            if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0)
                pointer = Constrain(anchor.At, pointer, Tool.Line);
            var offset = pointer - anchor.At;
            if (offset.Length < 2 * Unit) offset = new Vector();
            anchor.In = anchor.At - offset;
            anchor.Out = anchor.At + offset;
            Redraw();
        }

        private void FinishPen(bool closed)
        {
            var path = _pathDraft;
            _pathDraft = null;
            CancelDrag();
            if (path == null || path.Anchors.Count < 2) { Redraw(); return; }
            path.ClosedPath = closed;
            AddAnnotation(path);
        }

        private void ClearPen()
        {
            if (_pathDraft == null) return;
            _pathDraft = null;
            Redraw();
        }

        private static bool SupportsPath(Annotation item) =>
            item.Kind == Tool.Line || item.Kind == Tool.Arrow || item.Kind == Tool.Rectangle || item.Kind == Tool.Ellipse
            || (item.Kind == Tool.Pen && (item.Anchors?.Count >= 2 || item.Points?.Count >= 2));

        private static void EnsurePath(Annotation item)
        {
            if (item.Anchors != null) return;
            var anchors = PathAnchor.From(item);
            foreach (var a in anchors) a.Map(item.ToImage); // a path is turned by its points
            item.Angle = 0;
            item.Anchors = anchors;
            item.ClosedPath = item.Kind == Tool.Ellipse || item.Kind == Tool.Rectangle;
        }

        private void PathMenu(ContextMenu menu, Annotation item, Point at)
        {
            if (!SupportsPath(item)) return;
            NcMenu.Item(menu, "editpoints", "Edit _points", () =>
            {
                if (item.Anchors == null) Commit(() => EnsurePath(item));
                SelectTool(Tool.Select);
                SetSelection(new[] { item });
            }, null, EditorIcons.PathPen);
            bool onPath = item.Hit(at);
            NcMenu.Item(menu, "addpoint", "_Add point here", () => InsertPathPoint(item, at), null, EditorIcons.PathPen, onPath);
            var anchors = item.Anchors;
            if (anchors == null) return;
            int index = anchors.FindIndex(a => (a.At - at).Length <= 8 * Unit);
            if (index < 0) return;
            NcMenu.Item(menu, "splitpoint", "_Split at point", () => SplitPathPoint(item, index), null, EditorIcons.CutOut,
                item.ClosedPath || (index > 0 && index < anchors.Count - 1));
            NcMenu.Item(menu, "removepoint", "_Remove point", () => RemovePathPoint(item, index), null, EditorIcons.Delete,
                anchors.Count > (item.ClosedPath ? 3 : 2));
            NcMenu.Item(menu, "smoothpoint", "_Smooth point", () => Commit(() => SmoothPoint(item, index)), null, EditorIcons.PathPen);
            NcMenu.Item(menu, "cornerpoint", "Make _corner", () => Commit(() => anchors[index].In = anchors[index].Out = anchors[index].At), null, EditorIcons.PathPen);
        }

        private void InsertPathPoint(Annotation item, Point at)
        {
            Commit(() =>
            {
                EnsurePath(item);
                _activeAnchor = PathAnchor.Insert(item.Anchors, item.ClosedPath, at);
            });
            SelectTool(Tool.Select);
            SetSelection(new[] { item });
            _pointSelection = item;
            DrawSelection();
        }

        private void RemovePathPoint(Annotation item, int index)
        {
            if (item.Anchors.Count <= (item.ClosedPath ? 3 : 2))
            {
                Flash("A path needs at least two points, or three when closed.");
                return;
            }
            Commit(() => item.Anchors.RemoveAt(index));
            _activeAnchor = Math.Min(index, item.Anchors.Count - 1);
            DrawSelection();
        }

        private bool DeleteSelectedPathPoint()
        {
            if (_selection.Count != 1 || !ReferenceEquals(_pointSelection, _selection[0])) return false;
            RemovePathPoint(_pointSelection, _activeAnchor);
            return true;
        }

        private static void SmoothPoint(Annotation item, int index)
        {
            var points = item.Anchors;
            var anchor = points[index];
            var previous = !item.ClosedPath && index == 0 ? anchor : points[(index + points.Count - 1) % points.Count];
            var next = !item.ClosedPath && index == points.Count - 1 ? anchor : points[(index + 1) % points.Count];
            Vector tangent = (next.At - previous.At) / 6;
            anchor.In = anchor.At - tangent;
            anchor.Out = anchor.At + tangent;
        }

        private IEnumerable<(string Id, Point P)> PathHandles(Annotation item)
        {
            var points = item.Anchors;
            int active = Math.Max(0, Math.Min(_activeAnchor, points.Count - 1));
            for (int i = 0; i < points.Count; i++) yield return ("pt" + i, points[i].At);
            var a = points[active];
            if ((item.ClosedPath || active > 0) && a.At != a.In) yield return ("in" + active, a.In);
            if ((item.ClosedPath || active < points.Count - 1) && a.At != a.Out) yield return ("out" + active, a.Out);
        }

        private void ActivatePathHandle()
        {
            _convertPathPoint = (Keyboard.Modifiers & ModifierKeys.Alt) != 0;
            if (_handle.StartsWith("pt", StringComparison.Ordinal))
            {
                _activeAnchor = int.Parse(_handle.Substring(2));
                _pointSelection = _selection[0];
                DrawSelection();
            }
        }

        private void FinishPathHandle()
        {
            if (!_convertPathPoint || _pointSelection == null || !_handle.StartsWith("pt", StringComparison.Ordinal)) return;
            var anchor = _pointSelection.Anchors[_activeAnchor];
            if (anchor.In != anchor.At || anchor.Out != anchor.At)
                Commit(() => anchor.In = anchor.Out = anchor.At);
        }

        private bool MovePathHandle(Annotation item, string id, Point point, bool constrain)
        {
            if (item.Anchors == null) return false;
            if (id.StartsWith("pt", StringComparison.Ordinal))
            {
                var anchor = item.Anchors[int.Parse(id.Substring(2))];
                if (constrain) point = Constrain(anchor.At, point, Tool.Line);
                if (_convertPathPoint)
                {
                    anchor.In = anchor.At - (point - anchor.At);
                    anchor.Out = point;
                }
                else anchor.Move(SnapPathEnd(item, _activeAnchor, point));
            }
            else
            {
                bool incoming = id.StartsWith("in", StringComparison.Ordinal);
                var a = item.Anchors[int.Parse(id.Substring(incoming ? 2 : 3))];
                if (constrain) point = Constrain(a.At, point, Tool.Line);
                Vector tangent = point - a.At;
                if (incoming) a.In = point; else a.Out = point;
                if (!_convertPathPoint && (Keyboard.Modifiers & ModifierKeys.Alt) == 0 && tangent.Length > 0.01)
                {
                    tangent.Normalize();
                    if (incoming) a.Out = a.At - tangent * (a.Out - a.At).Length;
                    else a.In = a.At - tangent * (a.In - a.At).Length;
                }
            }
            return true;
        }

        private void DrawCurveGuides(Annotation item, double unit)
        {
            if (item.Anchors == null) return;
            int active = Math.Max(0, Math.Min(_activeAnchor, item.Anchors.Count - 1));
            var anchor = item.Anchors[active];
            foreach (var handle in PathHandles(item).Where(h => !h.Id.StartsWith("pt", StringComparison.Ordinal)))
            {
                var guide = new Line { X1 = anchor.At.X, Y1 = anchor.At.Y, X2 = handle.P.X, Y2 = handle.P.Y, StrokeThickness = unit };
                guide.SetResourceReference(Shape.StrokeProperty, "Nc.Accent");
                _overlay.Children.Add(guide);
            }
        }

        private void DrawPenDraft(double unit)
        {
            if (_pathDraft == null || _pathDraft.Anchors.Count == 0) return;
            _overlay.Children.Add(new Path
            {
                Data = PathAnchor.GeometryOf(_pathDraft.Anchors, false), Stroke = new SolidColorBrush(_pathDraft.Colour),
                StrokeThickness = _pathDraft.Stroke, StrokeLineJoin = PenLineJoin.Round,
            });
            var last = _pathDraft.Anchors.Last();
            if (last.In != last.Out)
            {
                var tangent = new Line { X1 = last.In.X, Y1 = last.In.Y, X2 = last.Out.X, Y2 = last.Out.Y, StrokeThickness = unit };
                tangent.SetResourceReference(Shape.StrokeProperty, "Nc.Accent");
                _overlay.Children.Add(tangent);
            }
            foreach (var node in _pathDraft.Anchors)
            {
                var marker = new Rectangle { Width = 7 * unit, Height = 7 * unit, Fill = Brushes.White, StrokeThickness = unit };
                marker.SetResourceReference(Shape.StrokeProperty, "Nc.Accent");
                Canvas.SetLeft(marker, node.At.X - marker.Width / 2);
                Canvas.SetTop(marker, node.At.Y - marker.Height / 2);
                _overlay.Children.Add(marker);
            }
        }

        internal void TestDrawPenCurve(Point start, Point handle, Point end)
        {
            PenPoint(start, clicks: 1);
            ShapePenPoint(handle);
            OnUp(null, null);
            PenPoint(end, clicks: 1);
            OnUp(null, null);
            PathKey(Key.Enter, ctrl: false);
        }

        internal void TestConvertPathPoint(Annotation item, int index, Point mouseEnd)
        {
            SetSelection(new[] { item });
            _pointSelection = item;
            _activeAnchor = index;
            _handle = "pt" + index;
            _convertPathPoint = true;
            _dragStart = item.Anchors[index].At;
            _moved = false;
            UpdateHandleDrag(mouseEnd, keepAspect: false);
            if (!_moved) FinishPathHandle();
            _moved = _convertPathPoint = false;
        }

        private bool PathKey(Key key, bool ctrl)
        {
            if (_pathDraft == null) return false;
            if (key == Key.Enter) { FinishPen(false); return true; }
            if (key == Key.Escape) { CancelDrag(); ClearPen(); return true; }
            if (key == Key.Back || (ctrl && key == Key.Z))
            {
                CancelDrag();
                _pathDraft.Anchors.RemoveAt(_pathDraft.Anchors.Count - 1);
                if (_pathDraft.Anchors.Count == 0) ClearPen(); else Redraw();
                return true;
            }
            return false;
        }
    }
}
