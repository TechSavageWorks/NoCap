using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace NoCap.Editor
{
    internal enum AlignMode { Left, Centre, Right, Top, Middle, Bottom }

    /// <summary>Mouse, keyboard, text editing and selection.</summary>
    internal sealed partial class EditorWindow
    {
        private enum DragMode { None, Draw, Move, Band, Handle, Area, PenAnchor, Pick, Rotate }

        private sealed class TextEdit
        {
            public Annotation Target;
            public bool IsNew;
        }

        private DragMode _mode;
        private Annotation _draft;
        private readonly List<Annotation> _selection = new List<Annotation>();
        private List<Annotation> _bandBase;
        private Rect? _band;
        private string _handle;
        private Rect _handleStartBox;
        private Point _dragStart, _moveOrigin;
        private bool _moved;
        private Annotation _heldPointer;
        private Annotation _selectOnRelease;
        private Annotation _pick;         // pressed with Ctrl or Shift: a click adds or removes it, a drag marks an area over it
        private TextBox _textEditor;
        private TextEdit _textEdit;

        public IReadOnlyList<Annotation> Selection => _selection;

        private static readonly Dictionary<Key, Tool> ToolKeys = new Dictionary<Key, Tool>
        {
            [Key.V] = Tool.Select, [Key.A] = Tool.Arrow, [Key.L] = Tool.Line, [Key.R] = Tool.Rectangle, [Key.E] = Tool.Ellipse,
            [Key.H] = Tool.Highlight, [Key.T] = Tool.Text, [Key.P] = Tool.Pen, [Key.J] = Tool.PathPen, [Key.N] = Tool.Step, [Key.B] = Tool.Blur,
            [Key.X] = Tool.Pixelate, [Key.C] = Tool.Crop, [Key.K] = Tool.Callout, [Key.S] = Tool.Stamp, [Key.I] = Tool.Eyedropper,
            [Key.G] = Tool.Spotlight, [Key.M] = Tool.Magnify, [Key.U] = Tool.CutOut, [Key.Q] = Tool.Area,
        };

        // ---------- tools ----------

        public void SelectTool(Tool t)
        {
            CommitText();
            CancelDrag();
            ClearPen();
            _band = null;
            _tool = t;
            _pointSelection = null;
            LoadToolStyle(t == Tool.PathPen ? Tool.Pen : t);
            foreach (var kv in _toolButtons) kv.Value.IsChecked = kv.Key == t;
            if (t != Tool.Select) _selection.Clear();
            if (t != Tool.Area) { _area = null; _areaDraft = null; _areaPath = null; }
            _surface.Cursor = ToolCursor(t);
            DrawSelection();
            RefreshProperties();
        }

        private Annotation NewItem(Tool kind, Point p)
        {
            var a = new Annotation
            {
                Kind = kind, A = p, B = p, Colour = _colour, Stroke = _stroke, Font = _font, FontPx = _fontPx,
                Fill = ToolPresets.UsesFill(kind) ? _fill : Colors.Transparent, Amount = ToolPresets.UsesAmount(kind) ? _amount : 0,
                Shape = kind == Tool.Callout ? _calloutShape : _focusShape, Zoom = _magnifyZoom, Mode = kind == Tool.Magnify ? _magnifyMode : MagnifyMode.Callout,
                StampId = _stampId, StampData = _stampData, Tail = p, Source = p,
            };
            a.Shadow = _shadow && a.SupportsShadow;
            GiveBorder(a);
            if (kind == Tool.Pen) a.Points = new List<Point> { p };
            return a;
        }

        private static bool UsesFill(Tool k) => k == Tool.Rectangle || k == Tool.Ellipse || k == Tool.Callout || k == Tool.Text;

        private Point ImagePoint(MouseEventArgs e)
        {
            var p = e != null ? e.GetPosition(_layer) : Mouse.GetPosition(_layer);
            return new Point(Math.Max(0, Math.Min(_doc.Image.PixelWidth, p.X)), Math.Max(0, Math.Min(_doc.Image.PixelHeight, p.Y)));
        }

        /// <summary>Image pixels per screen DIP at the current zoom.</summary>
        private double Unit => 1 / Math.Max(0.01, _scale.ScaleX);

        internal FrameworkElement CanvasFocusTarget => _surface;

        // ---------- mouse ----------

        private void OnDown(object sender, MouseButtonEventArgs e)
        {
            if (_band != null) { _band = null; DrawSelection(); }
            if (_gif != null) StopGifPreview();
            CommitText();
            var p = ImagePoint(e);
            var modifiers = Keyboard.Modifiers;
            bool finishPath = (modifiers & ModifierKeys.Control) != 0;
            bool temporaryPointSelect = _tool == Tool.PathPen
                && (finishPath || (_pathDraft == null && (modifiers & ModifierKeys.Alt) != 0));
            if (_tool == Tool.PathPen && (!temporaryPointSelect || _pathDraft != null))
            {
                if (finishPath) FinishPen(false); else PenPoint(p, e.ClickCount);
                e.Handled = true;
                return;
            }
            _dragStart = p; _moveOrigin = p; _moved = false;
            _selectOnRelease = null;
            _pointSelection = null;
            bool add = !temporaryPointSelect && (modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) != 0;
            TrackPointerPress(p);
            if (_heldPointer != null && _tool != Tool.Select)
            {
                SetSelection(new[] { _heldPointer });
                StartDrag(DragMode.Move);
                e.Handled = true;
                return;
            }
            if (!temporaryPointSelect && GrabSelected(p, add, e.ClickCount)) { e.Handled = true; return; }
            switch (temporaryPointSelect ? Tool.Select : _tool)
            {
                case Tool.Select:
                    if (_selection.Count == 1 && HitHandle(_selection[0], p, out _handle))
                    {
                        ActivatePathHandle();
                        _handleStartBox = _selection[0].HandleBox;
                        _handleStartSource = _selection[0].SourceRect;
                        StartDrag(DragMode.Handle);
                        break;
                    }
                    if (!temporaryPointSelect && GrabRotate(p)) break;
                    var hit = _doc.Items.LastOrDefault(i => i.Hit(p));
                    if (hit != null)
                    {
                        if (temporaryPointSelect && SupportsPath(hit))
                        {
                            if (hit.Anchors == null) Commit(() => EnsurePath(hit));
                            SetSelection(new[] { hit });
                            break;
                        }
                        if (!add && e.ClickCount == 2 && SupportsPath(hit)) { InsertPathPoint(hit, p); break; }
                        if (e.ClickCount == 2 && hit.HasText) { _selection.Clear(); _selection.Add(hit); BeginEdit(hit, false); break; }
                        PressItem(hit, add);
                    }
                    else
                    {
                        if (!add) _selection.Clear();
                        _bandBase = _selection.ToList();
                        _band = new Rect(p, p);
                        StartDrag(DragMode.Band);
                    }
                    DrawSelection();
                    RefreshProperties();
                    break;
                case Tool.Area:
                    AreaDown(p, e);
                    break;
                case Tool.Text:
                    BeginEdit(NewItem(Tool.Text, p), true);
                    break;
                case Tool.Step:
                    PlaceNew(NewItem(Tool.Step, p));
                    break;
                case Tool.Eyedropper:
                    SetColour(ImageOps.Sample(_doc.Image, (int)p.X, (int)p.Y));
                    Flash("Colour " + ImageOps.Hex(_colour));
                    break;
                default:
                    _draft = NewItem(_tool, p);
                    StartDrag(DragMode.Draw);
                    break;
            }
            e.Handled = true;
        }

        /// <summary>The Select tool pressed an item. With Ctrl or Shift held nothing changes yet: a click adds or removes the
        /// item on release, and a drag marks an area, so a picture made of clips can be marked like a plain one.</summary>
        private void PressItem(Annotation hit, bool add)
        {
            if (add) { _pick = hit; StartDrag(DragMode.Pick); return; }
            if (!_selection.Contains(hit)) { _selection.Clear(); _selection.Add(hit); }
            else if (_selection.Count > 1) _selectOnRelease = hit;
            StartDrag(DragMode.Move);
        }

        /// <summary>The Ctrl or Shift press moved: past a few screen pixels it becomes the selection box. Items under the box
        /// aren't selected, so Delete or an arrow key can't act on a whole clip when only part of it was marked.</summary>
        private void DragPick(Point p)
        {
            if ((p - _dragStart).Length < 4 * Unit) return;
            _pick = null;
            _selection.Clear();
            _bandBase = null;
            _mode = DragMode.Band;
            DragBand(p);
            RefreshProperties();
        }

        private void DragBand(Point p)
        {
            _band = new Rect(_dragStart, p);
            if (_bandBase != null)
            {
                _selection.Clear();
                _selection.AddRange(_bandBase);
                foreach (var a in _doc.Items) if (!_selection.Contains(a) && a.Bounds.IntersectsWith(_band.Value)) _selection.Add(a);
            }
            DrawSelection();
        }

        /// <summary>Test hook: a press on the top item at a with Ctrl or Shift held, moved along to b and let go. Returns the box it marked.</summary>
        internal Rect? TestPickDrag(Point a, Point b)
        {
            if (_tool != Tool.Select) SelectTool(Tool.Select);
            _band = null; _dragStart = a; _moveOrigin = a; _moved = false;
            // No mouse capture here: taking it sends a move from wherever the real pointer is, which would start the drag.
            _pick = _doc.Items.Last(i => i.Hit(a));
            _mode = DragMode.Pick;
            foreach (var p in new[] { a + (b - a) / 2, b })
                if (_mode == DragMode.Pick) DragPick(p); else DragBand(p);
            OnUp(_surface, null);
            return _band;
        }

        private static Cursor ToolCursor(Tool t) => t == Tool.Select ? Cursors.Arrow : t == Tool.Text ? Cursors.IBeam : t == Tool.Eyedropper ? Cursors.Pen : Cursors.Cross;

        /// <summary>A drawing tool, as opposed to Select, Select area or the colour picker.</summary>
        internal static bool DrawingTool(Tool t) => t != Tool.Select && t != Tool.Area && t != Tool.Eyedropper;

        /// <summary>Adds an item the mouse just drew and, when the setting is on, selects it so it can be moved, resized,
        /// restyled or deleted straight away without switching to Select.</summary>
        private void PlaceNew(Annotation a)
        {
            AddAnnotation(a);
            if (_settings.EditorSelectNewItems && _doc.Items.Contains(a)) SetSelection(new[] { a });
        }

        /// <summary>With a drawing tool and something selected (the item just drawn, or pasted shapes): a press on its
        /// handle resizes it and a press on an item selects or moves it. Empty space drops the selection and draws.</summary>
        private bool GrabSelected(Point p, bool add, int clicks = 1)
        {
            if (!DrawingTool(_tool) || _selection.Count == 0) return false;
            if (!add && _selection.Count == 1 && HitHandle(_selection[0], p, out _handle))
            {
                ActivatePathHandle();
                _handleStartBox = _selection[0].HandleBox;
                _handleStartSource = _selection[0].SourceRect;
                StartDrag(DragMode.Handle);
                return true;
            }
            if (GrabRotate(p)) return true;
            var hit = add ? null : _doc.Items.LastOrDefault(a => a.Hit(p));
            // The pen can start another stroke over an already selected item.
            if (hit != null && (_tool != Tool.Pen || !_selection.Contains(hit)))
            {
                if (clicks == 2 && hit.HasText) { SetSelection(new[] { hit }); BeginEdit(hit, false); return true; }
                if (!_selection.Contains(hit)) SetSelection(new[] { hit });
                else if (_selection.Count > 1) _selectOnRelease = hit;
                StartDrag(DragMode.Move);
                return true;
            }
            _selection.Clear();
            DrawSelection();
            RefreshProperties();
            return false;
        }

        private void StartDrag(DragMode mode)
        {
            _mode = mode;
            _surface.CaptureMouse();
        }

        private void OnMove(object sender, MouseEventArgs e)
        {
            if (_mode == DragMode.None)
            {
                if (OnRotateHandle(ImagePoint(e))) { _surface.Cursor = Cursors.Hand; return; }
                if (_tool == Tool.Select)
                {
                    bool marks = (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) != 0;
                    _surface.Cursor = _selection.Count == 1 && HitHandle(_selection[0], ImagePoint(e), out _) ? Cursors.SizeAll : marks ? Cursors.Cross : Cursors.Arrow;
                }
                else if (DrawingTool(_tool))
                {
                    var at = ImagePoint(e);
                    bool grab = _selection.Count > 0 && ((_selection.Count == 1 && HitHandle(_selection[0], at, out _)) || (_tool != Tool.Pen && _selection.Any(a => a.Hit(at))));
                    _surface.Cursor = grab ? Cursors.SizeAll : ToolCursor(_tool);
                }
                var over = _tool == Tool.Select ? _doc.Items.LastOrDefault(i => i.Hit(ImagePoint(e))) : null;
                if (over != _hover) { _hover = over; DrawSelection(); }
                if (_tool == Tool.Area)
                {
                    var at = ImagePoint(e);
                    bool overPiece = _selection.Count > 0 && _selection.Any(a => a.Hit(at));
                    _surface.Cursor = (_area != null && _area.Contains(at)) || overPiece ? Cursors.SizeAll : Cursors.Cross;
                }
                return;
            }
            var p = ImagePoint(e);
            switch (_mode)
            {
                case DragMode.PenAnchor:
                    ShapePenPoint(p);
                    break;
                case DragMode.Move:
                    var delta = p - _moveOrigin;
                    if (delta.Length < 0.01) return;
                    if (!_moved) { BeginLiveChange(); _moved = true; }
                    foreach (var a in _selection) a.MoveBy(delta);
                    _moveOrigin = p;
                    Redraw();
                    break;
                case DragMode.Rotate:
                    // the pointer may go round outside the picture
                    DragRotate(e.GetPosition(_layer), (Keyboard.Modifiers & ModifierKeys.Shift) != 0);
                    break;
                case DragMode.Handle:
                    UpdateHandleDrag(p, (Keyboard.Modifiers & ModifierKeys.Shift) != 0);
                    break;
                case DragMode.Band:
                    DragBand(p);
                    break;
                case DragMode.Pick:
                    DragPick(p);
                    break;
                case DragMode.Area:
                    AreaDrag(p, Keyboard.Modifiers);
                    break;
                case DragMode.Draw:
                    if (_draft == null) return;
                    DragDraft(p, Keyboard.Modifiers);
                    Redraw();
                    break;
            }
        }

        /// <summary>Before a mouse move or resize changes live items: one undo step for the whole drag.</summary>
        private void BeginLiveChange()
        {
            _doc.UndoStack.Push(_doc.Snapshot());
            _doc.RedoStack.Clear();
            MarkDirty();
        }

        internal static Point Constrain(Point a, Point b, Tool kind)
        {
            var v = b - a;
            if (kind == Tool.Arrow || kind == Tool.Line)
            {
                double angle = Math.Round(Math.Atan2(v.Y, v.X) / (Math.PI / 4)) * (Math.PI / 4);
                return a + new Vector(Math.Cos(angle), Math.Sin(angle)) * v.Length;
            }
            double side = Math.Max(Math.Abs(v.X), Math.Abs(v.Y));
            return a + new Vector(Math.Sign(v.X) * side, Math.Sign(v.Y) * side);
        }

        internal void TrackPointerPress(Point at)
        {
            var hit = _doc.Items.LastOrDefault(item => item.Hit(at));
            _heldPointer = hit != null && hit.IsCapturedPointer ? hit : null;
        }

        internal bool TryRemoveHeldPointer(bool leftPressed)
        {
            var pointer = _heldPointer;
            if (!leftPressed || pointer == null || !_doc.Items.Contains(pointer)) return false;
            CancelDrag();
            _heldPointer = null;
            _selection.Remove(pointer);
            if (_hover == pointer) _hover = null;
            Commit(() => _doc.Items.Remove(pointer));
            RefreshProperties();
            return true;
        }

        private void OnUp(object sender, MouseButtonEventArgs e)
        {
            _heldPointer = null;
            var selectOnRelease = _selectOnRelease;
            _selectOnRelease = null;
            if (_mode == DragMode.None) return;
            var mode = _mode;
            _mode = DragMode.None;
            _surface.ReleaseMouseCapture();
            switch (mode)
            {
                case DragMode.Pick:
                    var picked = _pick;
                    _pick = null;
                    if (picked == null || !_doc.Items.Contains(picked)) return;
                    if (!_selection.Remove(picked)) _selection.Add(picked);
                    DrawSelection();
                    RefreshProperties();
                    return;
                case DragMode.PenAnchor:
                    return;
                case DragMode.Rotate:
                    EndRotate();
                    return;
                case DragMode.Move:
                case DragMode.Handle:
                    if (e != null && mode == DragMode.Handle)
                    {
                        if (_moved) JoinSnappedPath();
                        else FinishPathHandle();
                    }
                    _pathSnap = null;
                    _convertPathPoint = false;
                    if (e != null && !_moved && selectOnRelease != null) SetSelection(new[] { selectOnRelease });
                    Redraw();
                    if (_moved) RefreshProperties();
                    return;
                case DragMode.Area:
                    AreaUp();
                    return;
                case DragMode.Band:
                    _band = _tool == Tool.Select && _band.HasValue ? FinishArea(PixelArea.Rectangle(_band.Value))?.Box : null;
                    _bandBase = null;
                    DrawSelection();
                    RefreshProperties();
                    return;
            }
            var d = _draft; _draft = null;
            if (d == null) { Redraw(); return; }
            FinishDraft(d);
        }

        /// <summary>A drawing drag ends: the item is placed (or the crop or cut out is made).</summary>
        private void FinishDraft(Annotation d)
        {
            if (IsLasso(d)) EndLasso(d);
            bool tiny = (d.B - d.A).Length < 3;
            switch (d.Kind)
            {
                case Tool.Pen:
                    if (d.Points.Count == 1) d.Points.Add(d.Points[0] + new Vector(0.5, 0.5));
                    var pb = d.PointsBox(); d.A = pb.TopLeft; d.B = pb.BottomRight;
                    PlaceNew(d);
                    return;
                case Tool.Crop:
                    if (tiny) Redraw(); else Crop(d.Box);
                    return;
                case Tool.CutOut:
                    if (tiny) { Redraw(); return; }
                    if (_cutHorizontal) CutOut((int)Math.Round(Math.Min(d.A.Y, d.B.Y)), (int)Math.Round(Math.Max(d.A.Y, d.B.Y)), true, Seam);
                    else CutOut((int)Math.Round(Math.Min(d.A.X, d.B.X)), (int)Math.Round(Math.Max(d.A.X, d.B.X)), false, Seam);
                    return;
                case Tool.Stamp:
                    if (tiny)
                    {
                        var size = Stamps.DefaultSize(d.StampId, d.StampData);
                        d.A = new Point(d.A.X - size.Width / 2, d.A.Y - size.Height / 2);
                        d.B = d.A + new Vector(size.Width, size.Height);
                    }
                    else { var r = d.Box; d.A = r.TopLeft; d.B = r.BottomRight; }
                    PlaceNew(d);
                    return;
                case Tool.Callout:
                    PlaceCallout(d, tiny);
                    BeginEdit(d, true);
                    return;
                case Tool.Magnify:
                    PlaceMagnifier(d, tiny);
                    PlaceNew(d);
                    return;
            }
            if (tiny) { Redraw(); return; }
            if (d.Kind != Tool.Arrow && d.Kind != Tool.Line) { var r = d.Box; d.A = r.TopLeft; d.B = r.BottomRight; }
            PlaceNew(d);
        }

        private void CancelDrag()
        {
            _heldPointer = null;
            _pathSnap = null;
            _selectOnRelease = null;
            _pick = null;
            if (_mode == DragMode.None && _draft == null) return;
            _mode = DragMode.None;
            _rotateStart = null;
            _draft = null; _band = null; _bandBase = null; _areaDraft = null; _areaPath = null;
            if (_surface.IsMouseCaptured) _surface.ReleaseMouseCapture();
            Redraw();
        }

        private Rect ImageRect => new Rect(0, 0, _doc.Image.PixelWidth, _doc.Image.PixelHeight);

        private static Rect ClampInside(Rect r, Rect bounds)
        {
            double x = Math.Max(bounds.X, Math.Min(r.X, bounds.Right - r.Width)), y = Math.Max(bounds.Y, Math.Min(r.Y, bounds.Bottom - r.Height));
            return new Rect(x, y, Math.Min(r.Width, bounds.Width), Math.Min(r.Height, bounds.Height));
        }

        private void PlaceCallout(Annotation d, bool tiny)
        {
            var box = tiny ? new Rect(d.A.X, d.A.Y, 220, 84) : d.Box;
            box = ClampInside(box, ImageRect);
            d.A = box.TopLeft; d.B = box.BottomRight;
            var tail = new Point(box.X + box.Width * 0.25, box.Bottom + 46);
            if (tail.Y > ImageRect.Bottom) tail = new Point(box.X + box.Width * 0.25, box.Y - 46);
            d.Tail = new Point(Math.Max(0, Math.Min(ImageRect.Right, tail.X)), Math.Max(0, Math.Min(ImageRect.Bottom, tail.Y)));
        }

        /// <summary>Test hook: a left-button drag from a to b with the current tool, through the same press and release
        /// steps as the mouse. Returns the item drawn, or null when the press grabbed the selection (moved or resized it).</summary>
        internal Annotation TestDrag(Point a, Point b)
        {
            CommitText();
            _dragStart = a; _moveOrigin = a; _moved = false;
            if (GrabSelected(a, false))
            {
                BeginLiveChange();
                if (_mode == DragMode.Move) foreach (var s in _selection) s.MoveBy(b - a);
                else if (_mode == DragMode.Handle) DragHandle(_selection[0], _handle, b, false);
                _mode = DragMode.None;
                if (_surface.IsMouseCaptured) _surface.ReleaseMouseCapture();
                Redraw();
                return null;
            }
            var d = NewItem(_tool, a);
            _draft = d; _mode = DragMode.Draw;
            DragDraft(b, ModifierKeys.None);
            _draft = null; _mode = DragMode.None;
            FinishDraft(d);
            return d;
        }

        /// <summary>Test hook: a magnifier drag from a to b, as the mouse does it. Returns what the drag showed just before release and the item that was added.</summary>
        internal (Annotation Shown, Annotation Added) TestDragMagnifier(Point a, Point b, ModifierKeys mods = ModifierKeys.None)
        {
            SelectTool(Tool.Magnify);
            var d = NewItem(Tool.Magnify, a);
            _dragStart = a;
            var box = DragBox(Tool.Magnify, a, b, mods);
            d.A = box.A; d.B = box.B;
            var shown = DraftPreview(d).Clone();
            PlaceMagnifier(d, (d.B - d.A).Length < 3);
            AddAnnotation(d);
            return (shown, d);
        }

        /// <summary>The drag marks the area to enlarge, which stays where it was dragged; the loupe goes beside it (right, left, below or above, whichever fits).
        /// The drag preview uses this too, so the result on release is exactly what was shown.</summary>
        internal void PlaceMagnifier(Annotation d, bool tiny)
        {
            var img = ImageRect;
            var src = tiny ? new Rect(d.A.X + (d.B.X - d.A.X) / 2 - 40, d.A.Y + (d.B.Y - d.A.Y) / 2 - 40, 80, 80) : d.Box;
            src = ClampInside(src, img);
            PlaceMagnifierFor(d, src);
        }

        /// <summary>Puts a magnifier's loupe for the area src: beside it (callout) or over it, enlarged from its centre (in place).</summary>
        internal void PlaceMagnifierFor(Annotation d, Rect src)
        {
            var img = ImageRect;
            double z = Math.Max(1.25, d.Zoom);
            if (d.Mode == MagnifyMode.InPlace)
            {
                // enlarged where it sits: the loupe is the area grown from its own centre (at most the picture's size), so nothing joins them
                double zi = Math.Min(z, Math.Min(img.Width / Math.Max(1, src.Width), img.Height / Math.Max(1, src.Height)));
                zi = Math.Max(1, zi);
                var c = Annotation.Centre(src);
                d.A = new Point(c.X - src.Width * zi / 2, c.Y - src.Height * zi / 2);
                d.B = new Point(c.X + src.Width * zi / 2, c.Y + src.Height * zi / 2);
                d.Zoom = zi;
                d.Source = c;
                return;
            }
            double w = src.Width * z, h = src.Height * z;
            double cap = Math.Min(1, Math.Min(img.Width * 0.45 / w, img.Height * 0.45 / h));
            w *= cap; h *= cap;
            d.Zoom = Math.Max(1, w / Math.Max(1, src.Width));
            const double gap = 24;
            var options = new[]
            {
                new Rect(src.Right + gap, src.Y + src.Height / 2 - h / 2, w, h),
                new Rect(src.X - gap - w, src.Y + src.Height / 2 - h / 2, w, h),
                new Rect(src.X + src.Width / 2 - w / 2, src.Bottom + gap, w, h),
                new Rect(src.X + src.Width / 2 - w / 2, src.Y - gap - h, w, h),
            };
            var loupe = options.FirstOrDefault(o => o.Left >= 0 && o.Top >= 0 && o.Right <= img.Right && o.Bottom <= img.Bottom);
            if (loupe.IsEmpty || loupe.Width <= 0) loupe = ClampInside(options[0], img);
            d.A = loupe.TopLeft; d.B = loupe.BottomRight;
            d.Source = new Point(src.X + src.Width / 2, src.Y + src.Height / 2);
        }

        // ---------- handles ----------

        private IEnumerable<(string Id, Point P)> HandlesOf(Annotation a)
        {
            if (a.Anchors != null) { foreach (var h in PathHandles(a)) yield return h; yield break; }
            if (a.Kind == Tool.Arrow || a.Kind == Tool.Line) { yield return ("a", a.A); yield return ("b", a.B); yield break; }
            if (a.IsResizable)
            {
                var r = a.HandleBox;
                yield return ("nw", a.ToImage(r.TopLeft)); yield return ("ne", a.ToImage(r.TopRight)); yield return ("sw", a.ToImage(r.BottomLeft)); yield return ("se", a.ToImage(r.BottomRight));
            }
            if (a.Kind == Tool.Callout) yield return ("tail", a.ToImage(a.Tail));
            if (a.Kind == Tool.Magnify && a.Mode == MagnifyMode.Callout)
            {
                // the magnified area moves by its round handle and resizes by its own corners, apart from the loupe
                yield return ("source", a.Source);
                var s = a.SourceRect;
                yield return ("snw", s.TopLeft); yield return ("sne", s.TopRight); yield return ("ssw", s.BottomLeft); yield return ("sse", s.BottomRight);
            }
        }

        private bool HitHandle(Annotation a, Point p, out string id)
        {
            double r = 7 * Unit;
            foreach (var h in HandlesOf(a))
                if (Math.Abs(h.P.X - p.X) <= r && Math.Abs(h.P.Y - p.Y) <= r) {
                    id = h.Id;
                    return true;
                }
            id = null;
            return false;
        }

        private void UpdateHandleDrag(Point point, bool keepAspect)
        {
            if (!_moved)
            {
                // Ignore mouse jitter during Alt-click so a corner conversion is not treated as a drag.
                if (_convertPathPoint && _handle.StartsWith("pt", StringComparison.Ordinal)
                    && (point - _dragStart).Length < 3 * Unit) return;
                BeginLiveChange();
                _moved = true;
            }
            DragHandle(_selection[0], _handle, point, keepAspect);
            Redraw();
        }

        private void DragHandle(Annotation a, string handle, Point p, bool keepAspect)
        {
            if (MovePathHandle(a, handle, p, keepAspect)) return;
            switch (handle)
            {
                case "a": a.A = p; return;
                case "b": a.B = p; return;
                case "tail": a.Tail = a.ToLocal(p); return;
                case "source": a.Source = p; return;
                case "snw": case "sne": case "ssw": case "sse": DragSourceCorner(a, handle, p); return;
            }
            var s = _handleStartBox;
            if (a.Angle != 0) p = Annotation.Turn(p, Annotation.Centre(s), -a.Angle); // on the upright box
            var fixedCorner = handle == "nw" ? s.BottomRight : handle == "ne" ? s.BottomLeft : handle == "sw" ? s.TopRight : s.TopLeft;
            var v = p - fixedCorner;
            if ((keepAspect || a.Kind == Tool.Stamp) && s.Width > 0 && s.Height > 0)
            {
                double k = Math.Max(Math.Abs(v.X) / s.Width, Math.Abs(v.Y) / s.Height);
                v = new Vector(Math.Sign(v.X == 0 ? 1 : v.X) * s.Width * k, Math.Sign(v.Y == 0 ? 1 : v.Y) * s.Height * k);
            }
            var box = new Rect(fixedCorner, fixedCorner + v);
            if (a.Angle != 0) a.SetTurnedBox(box, s); else a.SetBox(box);
            // a callout magnifier's loupe resizes on its own: the area it enlarges keeps its width (the zoom follows)
            if (a.Kind == Tool.Magnify && a.Mode == MagnifyMode.Callout && _handleStartSource.Width > 0)
                a.Zoom = Math.Max(1, a.Box.Width / _handleStartSource.Width);
        }

        // ---------- overlay ----------

        private void DrawSelection()
        {
            _overlay.Children.Clear();
            if (_doc == null) return;
            double u = Unit;
            if (_draft != null && _draft.Kind == Tool.Crop)
            {
                var r = _draft.Box;
                var dim = new Path { Fill = new SolidColorBrush(Color.FromArgb(0x88, 0, 0, 0)) };
                dim.Data = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(ImageRect), new RectangleGeometry(r));
                _overlay.Children.Add(dim);
                AddOutline(r, u);
            }
            if (_draft != null && _draft.Kind == Tool.CutOut)
            {
                var r = _draft.Box;
                var band = _cutHorizontal ? new Rect(0, r.Y, ImageRect.Width, r.Height) : new Rect(r.X, 0, r.Width, ImageRect.Height);
                var fill = new Rectangle { Width = Math.Max(1, band.Width), Height = Math.Max(1, band.Height), Fill = new SolidColorBrush(Color.FromArgb(0x66, 0xE5, 0x39, 0x35)) };
                Canvas.SetLeft(fill, band.X); Canvas.SetTop(fill, band.Y);
                _overlay.Children.Add(fill);
                AddOutline(band, u);
            }
            if (_band != null)
            {
                var bandRect = new Rectangle { Width = Math.Max(1, _band.Value.Width), Height = Math.Max(1, _band.Value.Height), StrokeThickness = u, StrokeDashArray = new DoubleCollection { 3, 2 } };
                bandRect.SetResourceReference(Shape.StrokeProperty, "Nc.AccentText");
                bandRect.SetResourceReference(Shape.FillProperty, "Nc.AccentSoft");
                bandRect.Opacity = 0.6;
                Canvas.SetLeft(bandRect, _band.Value.X); Canvas.SetTop(bandRect, _band.Value.Y);
                _overlay.Children.Add(bandRect);
            }
            if (_settings.EditorEffectOutlines)
            {
                // editor-only guides so blur, pixelate, spotlight and highlight areas can be seen and lined up; never part of the saved image
                foreach (var a in _doc.Items) if (IsEffectArea(a.Kind) && !_selection.Contains(a)) AddEffectOutline(a, u, a == _hover);
                if (_draft != null && IsEffectArea(_draft.Kind)) AddEffectOutline(_draft, u, true);
            }
            else if (_hover != null && !_selection.Contains(_hover) && _doc.Items.Contains(_hover)) AddEffectOutline(_hover, u, true);
            DrawArea(u);
            DrawPenDraft(u);
            DrawPathSnap(u);
            foreach (var a in _selection) AddOutline(a.LocalBounds, u, a);
            if (_selection.Count == 1 && _mode != DragMode.Band)
            {
                DrawCurveGuides(_selection[0], u);
                foreach (var h in HandlesOf(_selection[0]))
                {
                    double size = 9 * u;
                    Shape s = h.Id == "tail" || h.Id == "source" || h.Id.StartsWith("in", StringComparison.Ordinal) || h.Id.StartsWith("out", StringComparison.Ordinal) ? (Shape)new Ellipse() : new Rectangle();
                    s.Width = size; s.Height = size; s.StrokeThickness = 1.5 * u;
                    s.Fill = Brushes.White;
                    if (ReferenceEquals(_pointSelection, _selection[0]) && h.Id == "pt" + _activeAnchor)
                        s.SetResourceReference(Shape.FillProperty, "Nc.Accent");
                    s.SetResourceReference(Shape.StrokeProperty, "Nc.Accent");
                    Canvas.SetLeft(s, h.P.X - size / 2); Canvas.SetTop(s, h.P.Y - size / 2);
                    _overlay.Children.Add(s);
                }
            }
            DrawRotateHandle(u);
        }

        private Annotation _hover;

        /// <summary>Kinds that change the picture without a line of their own, so their edges are hard to see.</summary>
        internal static bool IsEffectArea(Tool k) => k == Tool.Blur || k == Tool.Pixelate || k == Tool.Spotlight || k == Tool.Highlight;

        /// <summary>Number of effect outlines drawn on the overlay (for tests).</summary>
        internal int EffectOutlineCount => _overlay.Children.OfType<Path>().Count(x => "effect".Equals(x.Tag));

        private void AddEffectOutline(Annotation a, double u, bool strong)
        {
            var geo = a.Turned(a.Kind == Tool.Spotlight ? a.ShapeIn(a.Box) : new RectangleGeometry(a.Box));
            if (!strong)
            {
                // a light line under a dark dashed line shows on any picture
                _overlay.Children.Add(new Path { Data = geo, Stroke = new SolidColorBrush(Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF)), StrokeThickness = 1.5 * u, Tag = "effect" });
                _overlay.Children.Add(new Path { Data = geo, Stroke = new SolidColorBrush(Color.FromArgb(0xE6, 0x20, 0x24, 0x2A)), StrokeThickness = 1.5 * u, StrokeDashArray = new DoubleCollection { 4, 3 }, Tag = "effect" });
                return;
            }
            var under = new Path { Data = geo, Stroke = Brushes.White, StrokeThickness = 3 * u, Opacity = 0.9, Tag = "effect" };
            var over = new Path { Data = geo, StrokeThickness = 2 * u, StrokeDashArray = new DoubleCollection { 5, 3 }, Tag = "effect" };
            over.SetResourceReference(Shape.StrokeProperty, "Nc.Accent");
            _overlay.Children.Add(under); _overlay.Children.Add(over);
        }

        private void AddOutline(Rect r, double u, Annotation turned = null)
        {
            var outline = new Rectangle { Width = Math.Max(1, r.Width), Height = Math.Max(1, r.Height), StrokeThickness = 1.5 * u, StrokeDashArray = new DoubleCollection { 4, 3 } };
            outline.SetResourceReference(Shape.StrokeProperty, "Nc.AccentText");
            Canvas.SetLeft(outline, r.X); Canvas.SetTop(outline, r.Y);
            if (turned != null && turned.Angle != 0)
            {
                var c = turned.Pivot;
                outline.RenderTransform = new RotateTransform(turned.Angle, c.X - r.X, c.Y - r.Y);
            }
            _overlay.Children.Add(outline);
        }

        // ---------- text ----------

        private void BeginEdit(Annotation target, bool isNew)
        {
            CommitText();
            var fillColour = target.HasFill ? target.Fill : Colors.White;
            var box = new TextBox
            {
                Text = target.Text ?? "", MinWidth = 120, FontSize = target.FontSize, FontFamily = target.FontFamilyValue, FontWeight = FontWeights.SemiBold, AcceptsReturn = true,
            };
            if (target.Kind == Tool.Callout)
            {
                var r = target.Box;
                box.Width = Math.Max(60, r.Width); box.MinHeight = Math.Max(30, r.Height);
                box.TextWrapping = TextWrapping.Wrap; box.TextAlignment = TextAlignment.Center; box.VerticalContentAlignment = VerticalAlignment.Center;
                box.Foreground = new SolidColorBrush(Annotation.IsLight(fillColour) ? Color.FromRgb(0x1A, 0x1A, 0x1A) : Colors.White);
                box.Background = new SolidColorBrush(Color.FromArgb(0xE6, fillColour.R, fillColour.G, fillColour.B));
                Canvas.SetLeft(box, r.X); Canvas.SetTop(box, r.Y);
            }
            else
            {
                box.Foreground = new SolidColorBrush(target.Colour);
                box.Background = target.HasFill ? new SolidColorBrush(target.Fill) : new SolidColorBrush(Color.FromArgb(0xCC, 0x10, 0x18, 0x24));
                Canvas.SetLeft(box, target.A.X); Canvas.SetTop(box, target.A.Y);
            }
            if (target.Angle != 0)
            {
                // type along the turned text
                var c = target.Pivot;
                box.RenderTransform = new RotateTransform(target.Angle, c.X - Canvas.GetLeft(box), c.Y - Canvas.GetTop(box));
            }
            System.Windows.Automation.AutomationProperties.SetName(box, target.Kind == Tool.Callout ? "Callout text" : "Text");
            _textEditor = box;
            _textEdit = new TextEdit { Target = target, IsNew = isNew };
            _editLayer.Children.Add(box);
            Redraw();
            box.LostKeyboardFocus += (s, e) => { if (_textEditor == box) CommitText(); };
            box.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0) { CommitText(); e.Handled = true; }
                else if (e.Key == Key.Escape) { CancelText(); e.Handled = true; }
            };
            Dispatcher.BeginInvoke(new Action(() => { if (_textEditor == box) { box.Focus(); Keyboard.Focus(box); box.CaretIndex = box.Text.Length; } }), System.Windows.Threading.DispatcherPriority.Input);
        }

        private void CancelText()
        {
            var box = _textEditor;
            if (box == null) return;
            _textEditor = null; _textEdit = null;
            _editLayer.Children.Remove(box);
            Redraw();
        }

        private void CommitText()
        {
            var box = _textEditor;
            if (box == null) return;
            var edit = _textEdit;
            _textEditor = null; _textEdit = null;
            _editLayer.Children.Remove(box);
            string text = (box.Text ?? "").TrimEnd();
            var a = edit.Target;
            if (edit.IsNew)
            {
                if (text.Length > 0 || a.Kind == Tool.Callout) { a.Text = text; PlaceNew(a); }
                else Redraw();
                return;
            }
            if (text == a.Text) { Redraw(); return; }
            if (text.Length == 0 && a.Kind == Tool.Text) { _selection.Remove(a); Commit(() => _doc.Items.Remove(a)); RefreshProperties(); return; }
            Commit(() => a.KeepCorner(() => a.Text = text));
        }

        // ---------- keyboard ----------

        private void OnKey(object sender, KeyEventArgs e)
        {
            var focused = Keyboard.FocusedElement as DependencyObject;
            if (focused is TextBox || focused is ComboBox || focused is ComboBoxItem) return;
            if (focused == RecentLibraryButton && (e.Key == Key.Enter || e.Key == Key.Space)) return;
            var mods = Keyboard.Modifiers;
            bool ctrl = (mods & ModifierKeys.Control) != 0, shift = (mods & ModifierKeys.Shift) != 0;
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            bool handled = true;
            if (key == Key.Delete && mods == ModifierKeys.None && HandleRecentDelete(focused, e.IsRepeat)) { }
            else if (PathKey(key, ctrl)) { }
            else if (ctrl && key == Key.Z) Undo();
            else if (ctrl && key == Key.Y) Redo();
            else if (key == Key.E && mods == ModifierKeys.Control) MergeSelected();
            else if (key == Key.E && mods == (ModifierKeys.Control | ModifierKeys.Shift)) FlattenImage();
            else if (AreaKey(key, ctrl, shift)) { }
            else if (ctrl && !shift && key == Key.C) { if (_selection.Count > 0 && !DrawingTool(_tool)) CopySelection(); else CopyToClipboard(); }
            else if (ctrl && !shift && key == Key.X) CutSelection();
            else if (ctrl && shift && key == Key.OemCloseBrackets) BringToFront();
            else if (ctrl && shift && key == Key.OemOpenBrackets) SendToBack();
            else if ((key == Key.Apps || (shift && !ctrl && key == Key.F10)) && !_recentHost.IsKeyboardFocusWithin) ShowCanvasMenuFromKeyboard();
            else if (ctrl && shift && key == Key.S) SaveAs();
            else if (ctrl && key == Key.S) Save();
            else if (ctrl && key == Key.O) OpenWithDialog();
            else if (ctrl && key == Key.N) NewImage();
            else if (ctrl && key == Key.V) { if (HasCopiedShapes) PasteShapes(null); else PasteAsTab(); }
            else if (ctrl && key == Key.W) CloseTab(ActiveTab);
            else if (ctrl && key == Key.Tab) { if (_docs.Count > 1) SelectTab((ActiveTab + (shift ? _docs.Count - 1 : 1)) % _docs.Count); }
            else if (ctrl && key == Key.A) { if (_tool != Tool.Select) SelectTool(Tool.Select); SetSelection(_doc.Items); }
            else if (ctrl && key == Key.D) DuplicateSelection();
            else if (ctrl && (key == Key.D0 || key == Key.NumPad0)) FitToWindow();
            else if (ctrl && (key == Key.D1 || key == Key.NumPad1)) SetZoom(1);
            else if (ctrl && (key == Key.OemPlus || key == Key.Add)) SetZoom(_zoom * 1.25);
            else if (ctrl && (key == Key.OemMinus || key == Key.Subtract)) SetZoom(_zoom / 1.25);
            else if ((key == Key.Delete || key == Key.Back) && _selection.Count > 0)
            {
                if (!DeleteSelectedPathPoint()) DeleteSelection();
            }
            else if (_selection.Count > 0 && (mods == ModifierKeys.Alt || mods == (ModifierKeys.Alt | ModifierKeys.Shift)) && (key == Key.Left || key == Key.Right) && !(focused is ButtonBase))
            {
                double turn = shift ? 15 : 1;
                RotateSelection(key == Key.Left ? -turn : turn);
            }
            else if (_selection.Count > 0 && (key == Key.Left || key == Key.Right || key == Key.Up || key == Key.Down) && !(focused is ButtonBase))
            {
                double step = shift ? 10 : 1;
                MoveSelection(key == Key.Left ? new Vector(-step, 0) : key == Key.Right ? new Vector(step, 0) : key == Key.Up ? new Vector(0, -step) : new Vector(0, step));
            }
            else if (key == Key.Escape)
            {
                if (_mode != DragMode.None) CancelDrag();
                else if (_band != null || _selection.Count > 0) { _band = null; _selection.Clear(); DrawSelection(); RefreshProperties(); }
                else Close();
            }
            else if (!ctrl && (mods & ModifierKeys.Alt) == 0 && ToolKeys.TryGetValue(key, out var t)) SelectTool(t);
            else handled = false;
            if (handled) e.Handled = true;
        }

        // ---------- selection operations ----------

        public void SetSelection(IEnumerable<Annotation> items)
        {
            _pointSelection = null;
            _band = null;
            var list = items.Where(i => _doc.Items.Contains(i)).Distinct().ToList();
            _selection.Clear();
            _selection.AddRange(list);
            DrawSelection();
            RefreshProperties();
        }

        public void MoveSelection(Vector v)
        {
            if (_selection.Count == 0) return;
            var items = _selection.ToList();
            Commit(() => { foreach (var a in items) a.MoveBy(v); });
        }

        public void DeleteSelection()
        {
            if (_selection.Count == 0) return;
            var items = _selection.ToList();
            _selection.Clear();
            Commit(() => { foreach (var a in items) _doc.Items.Remove(a); });
            RefreshProperties();
        }

        public void DuplicateSelection()
        {
            if (_selection.Count == 0) return;
            var copies = _doc.Items.Where(_selection.Contains).Select(a => a.Clone()).ToList();
            Commit(() =>
            {
                int next = NextStep();
                foreach (var c in copies)
                {
                    c.Offset(new Vector(12, 12));
                    if (c.Kind == Tool.Step) c.Number = next++;
                    _doc.Items.Add(c);
                }
            });
            SetSelection(copies);
        }

        public void BringToFront() => Reorder(true);
        public void SendToBack() => Reorder(false);

        private void Reorder(bool front)
        {
            if (_selection.Count == 0) return;
            Commit(() =>
            {
                var moving = _doc.Items.Where(_selection.Contains).ToList();
                var rest = _doc.Items.Where(i => !_selection.Contains(i)).ToList();
                _doc.Items = front ? rest.Concat(moving).ToList() : moving.Concat(rest).ToList();
            });
        }

        /// <summary>Lines up the selected items' edges or centres with the selection's outer box.</summary>
        public void Align(AlignMode mode)
        {
            if (_selection.Count < 2) return;
            var items = _selection.ToList();
            var all = Rect.Empty;
            foreach (var a in items) all.Union(a.Bounds);
            Commit(() =>
            {
                foreach (var a in items)
                {
                    var b = a.Bounds;
                    double dx = 0, dy = 0;
                    switch (mode)
                    {
                        case AlignMode.Left: dx = all.Left - b.Left; break;
                        case AlignMode.Centre: dx = all.X + all.Width / 2 - (b.X + b.Width / 2); break;
                        case AlignMode.Right: dx = all.Right - b.Right; break;
                        case AlignMode.Top: dy = all.Top - b.Top; break;
                        case AlignMode.Middle: dy = all.Y + all.Height / 2 - (b.Y + b.Height / 2); break;
                        case AlignMode.Bottom: dy = all.Bottom - b.Bottom; break;
                    }
                    a.MoveBy(new Vector(dx, dy));
                }
            });
        }

        /// <summary>Spaces three or more items so the gaps between them are equal (first and last stay put).</summary>
        public void Distribute(bool horizontal)
        {
            if (_selection.Count < 3) return;
            var items = _selection.OrderBy(a => horizontal ? a.Bounds.Left : a.Bounds.Top).ToList();
            double start = horizontal ? items[0].Bounds.Left : items[0].Bounds.Top;
            double end = horizontal ? items.Max(a => a.Bounds.Right) : items.Max(a => a.Bounds.Bottom);
            double total = items.Sum(a => horizontal ? a.Bounds.Width : a.Bounds.Height);
            double gap = (end - start - total) / (items.Count - 1);
            Commit(() =>
            {
                double pos = start;
                foreach (var a in items)
                {
                    var b = a.Bounds;
                    a.MoveBy(horizontal ? new Vector(pos - b.Left, 0) : new Vector(0, pos - b.Top));
                    pos += (horizontal ? b.Width : b.Height) + gap;
                }
            });
        }
    }
}
