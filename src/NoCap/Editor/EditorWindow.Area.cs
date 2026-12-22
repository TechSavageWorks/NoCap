using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using NoCap.Ui;

namespace NoCap.Editor
{
    /// <summary>
    /// The Select area tool: mark part of the picture with a rectangle, an ellipse or a freehand outline, then move,
    /// copy, cut, delete, duplicate, hide or crop to it. Moving or duplicating lifts the pixels into an ordinary item
    /// (a picture piece), so it can be moved and resized later like any other markup and is kept in project files.
    /// </summary>
    internal sealed partial class EditorWindow
    {
        /// <summary>Stamp id of a piece lifted out of the picture (its PNG travels in StampData).</summary>
        internal const string PieceId = "piece";

        private PixelArea _area;        // the marked area, or null
        private PixelArea _areaDraft;   // being dragged out
        private List<Point> _areaPath;  // freehand outline while dragging

        /// <summary>The marked area (null when none). Tests read it.</summary>
        internal PixelArea Area => _area;

        internal ShapeKind AreaShape =>
            Enum.TryParse(_settings.EditorAreaShape, out ShapeKind k) && k != ShapeKind.Rounded ? k : ShapeKind.Rectangle;

        /// <summary>True when a move, cut or delete leaves a see-through gap; otherwise it's filled with the colour around it.</summary>
        internal bool AreaGapClear => string.Equals(_settings.EditorAreaGap, "Clear", StringComparison.OrdinalIgnoreCase);

        private bool HasArea => _area != null && _doc != null && !_area.PixelBounds(_doc.Image.PixelWidth, _doc.Image.PixelHeight).IsEmpty;

        /// <summary>Marks an area (null clears it). The mouse, Ctrl+A and the self-test come through here.</summary>
        internal void SetArea(PixelArea area)
        {
            _area = area;
            if (_area != null && !HasArea) _area = null;
            DrawSelection();
            RefreshProperties();
        }

        internal void SetAreaShape(ShapeKind shape)
        {
            _settings.EditorAreaShape = shape.ToString();
            _saveSettings?.Invoke();
            RefreshProperties();
        }

        internal void SetAreaGap(bool clear)
        {
            _settings.EditorAreaGap = clear ? "Clear" : "Matching";
            _saveSettings?.Invoke();
            RefreshProperties();
        }

        private Color GapColour(PixelArea a) => AreaGapClear ? Colors.Transparent : PixelArea.Surrounding(_doc.Image, a);

        // ---------- mouse ----------

        private void AreaDown(Point p, MouseButtonEventArgs e)
        {
            bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
            // a piece lifted a moment ago: move it or resize it by its handles
            if (_selection.Count == 1 && _selection[0].IsPiece && HitHandle(_selection[0], p, out _handle))
            {
                _handleStartBox = _selection[0].HandleBox;
                _handleStartSource = _selection[0].SourceRect;
                StartDrag(DragMode.Handle);
                return;
            }
            if (_selection.Count > 0 && _selection.All(a => a.IsPiece) && GrabRotate(p)) return;
            if (_selection.Count > 0 && _selection.Any(a => a.Hit(p)))
            {
                StartDrag(DragMode.Move);
                return;
            }
            if (HasArea && _area.Contains(p))
            {
                // drag inside the area: lift it (Ctrl: a copy) and move it with the mouse, all one undo step
                if (LiftArea(ctrl) == null) return;
                _moved = true;
                StartDrag(DragMode.Move);
                return;
            }
            _selection.Clear();
            _area = null;
            _areaDraft = null;
            _areaPath = AreaShape == ShapeKind.Freeform ? new List<Point> { p } : null;
            StartDrag(DragMode.Area);
            DrawSelection();
            RefreshProperties();
        }

        private void AreaDrag(Point p, ModifierKeys mods)
        {
            var shape = AreaShape;
            if (shape == ShapeKind.Freeform)
            {
                if (_areaPath == null) _areaPath = new List<Point> { _dragStart };
                if ((p - _areaPath[_areaPath.Count - 1]).Length >= 1.5) _areaPath.Add(p);
                _areaDraft = _areaPath.Count >= 2 ? PixelArea.Freeform(_areaPath) : null;
            }
            else
            {
                var end = (mods & ModifierKeys.Shift) != 0 ? Constrain(_dragStart, p, Tool.Rectangle) : p;
                var r = new Rect(_dragStart, end);
                _areaDraft = shape == ShapeKind.Ellipse ? PixelArea.Ellipse(r) : PixelArea.Rectangle(r);
            }
            DrawSelection();
        }

        private void AreaUp()
        {
            var d = _areaDraft;
            _areaDraft = null; _areaPath = null;
            _area = FinishArea(d);
            DrawSelection();
            RefreshProperties();
        }

        /// <summary>A drag ends: rectangles and ellipses snap to whole pixels; a click or a sliver marks nothing.</summary>
        internal static PixelArea FinishArea(PixelArea d)
        {
            if (d == null || d.Box.IsEmpty || d.Box.Width < 2 || d.Box.Height < 2) return null;
            if (d.Shape == ShapeKind.Freeform) return d.IsFreeform ? d : null;
            var b = d.Box;
            double x0 = Math.Round(b.X), y0 = Math.Round(b.Y), x1 = Math.Round(b.Right), y1 = Math.Round(b.Bottom);
            if (x1 - x0 < 2 || y1 - y0 < 2) return null;
            d.Box = new Rect(x0, y0, x1 - x0, y1 - y0);
            return d;
        }

        /// <summary>Test hook: a drag of the area tool along the given points, as the mouse does it.</summary>
        internal PixelArea TestDragArea(ShapeKind shape, params Point[] path)
        {
            if (_tool != Tool.Area) SelectTool(Tool.Area);
            SetAreaShape(shape);
            _dragStart = path[0];
            _areaPath = shape == ShapeKind.Freeform ? new List<Point> { path[0] } : null;
            foreach (var p in path.Skip(1)) AreaDrag(p, ModifierKeys.None);
            AreaUp();
            return _area;
        }

        // ---------- commands ----------

        /// <summary>Lifts the area's pixels into a piece item (one undo step), selected and ready to move. keepOriginal: a copy, the picture is unchanged.</summary>
        internal Annotation LiftArea(bool keepOriginal, Vector? offset = null)
        {
            if (!HasArea) return null;
            CommitText();
            var a = _area;
            var r = a.PixelBounds(_doc.Image.PixelWidth, _doc.Image.PixelHeight);
            var piece = PixelArea.Piece(NeonCompositor.DrawPieces(_doc.Image, _doc.Items), a);
            if (piece == null) return null;
            var item = NewPiece(piece, new Point(r.X, r.Y));
            if (offset != null) item.Offset(offset.Value);
            var image = keepOriginal ? null : PixelArea.Erase(_doc.Image, a, GapColour(a));
            _area = null;
            Commit(() =>
            {
                if (image != null) { ErasePieces(a); _doc.Image = image; LoadImage(); }
                _doc.Items.Add(item);
            });
            _selection.Clear();
            _selection.Add(item);
            DrawSelection();
            RefreshProperties();
            return item;
        }

        private Annotation NewPiece(BitmapSource piece, Point at)
        {
            var item = PieceItem(piece, at);
            item.Colour = _colour; item.Stroke = _stroke;
            return item;
        }

        /// <summary>A picture piece at its real pixel size with its top-left at the given point (also each area of a multi-area capture).</summary>
        internal static Annotation PieceItem(BitmapSource piece, Point at) => new Annotation
        {
            Kind = Tool.Stamp, StampId = PieceId, StampData = PixelArea.Png(piece),
            A = at, B = at + new Vector(piece.PixelWidth, piece.PixelHeight), Colour = Color.FromRgb(0xE5, 0x39, 0x35), Stroke = 3,
        };

        /// <summary>The area as it looks (markup included), cut to its bounds; outside an ellipse or outline is see-through.</summary>
        internal BitmapSource AreaPicture() => HasArea ? PixelArea.Piece(RenderFinal(), _area) : null;

        /// <summary>Read the marked shape only; a missing area never falls back to the whole image here.</summary>
        internal Task<string> GrabAreaTextAsync(bool confirm = true) => ReadTextAsync(AreaPicture, confirm);

        /// <summary>Copies the area as it looks. Ctrl+V in NoCap pastes it back as a piece; other apps get the picture.</summary>
        public void CopyArea()
        {
            var pic = AreaPicture();
            if (pic == null) return;
            var r = _area.PixelBounds(_doc.Image.PixelWidth, _doc.Image.PixelHeight);
            ++_editorCopyVersion;
            bool ok = ClipboardHelper.TrySetImage(pic);
            _copiedShapes = new List<Annotation> { NewPiece(pic, new Point(r.X, r.Y)) };
            _pasteCount = 0;
            _copiedSeq = GetClipboardSequenceNumber();
            Flash(ok ? "Copied the selected area" : "Clipboard busy; the area can still be pasted here");
        }

        /// <summary>Fills the area with the colour around it, or leaves it see-through (as set in the panel). One undo step.</summary>
        public void EraseArea()
        {
            if (!HasArea) return;
            CommitText();
            var a = _area;
            var image = PixelArea.Erase(_doc.Image, a, GapColour(a));
            _area = null;
            Commit(() => { ErasePieces(a); _doc.Image = image; LoadImage(); });
            RefreshProperties();
        }

        /// <summary>Clears the area from the picture pieces over it too (each clip of a multi-area capture is one), each filled
        /// with its own surrounding color. A piece the area covers completely goes. Call inside a Commit.</summary>
        private void ErasePieces(PixelArea area)
        {
            foreach (var item in _doc.Items.Where(i => i.IsPiece && i.Bounds.IntersectsWith(area.Box)).ToList())
            {
                var box = item.Box;
                if (box.Width <= 0 || box.Height <= 0) continue;
                if (area.Shape == ShapeKind.Rectangle && area.Box.Contains(item.Bounds))
                {
                    _doc.Items.Remove(item);
                    _selection.Remove(item);
                    continue;
                }
                var pixels = PixelArea.FromPng(item.StampData);
                var part = area.On(item).Within(box, pixels.PixelWidth, pixels.PixelHeight);
                if (part.PixelBounds(pixels.PixelWidth, pixels.PixelHeight).IsEmpty) continue;
                item.StampData = PixelArea.Png(PixelArea.Erase(pixels, part, AreaGapClear ? Colors.Transparent : PixelArea.Surrounding(pixels, part), true));
            }
        }

        public void CutArea()
        {
            if (!HasArea) return;
            CopyArea();
            EraseArea();
        }

        /// <summary>Crops the picture to the area's bounds; outside an ellipse or freehand outline becomes see-through.</summary>
        public void CropToArea()
        {
            if (!HasArea) return;
            var r = _area.PixelBounds(_doc.Image.PixelWidth, _doc.Image.PixelHeight);
            if (r.Width < 2 || r.Height < 2) return;
            var piece = _area.Shape == ShapeKind.Rectangle ? CropRect(_doc.Image, r) : PixelArea.Piece(_doc.Image, _area);
            _area = null;
            ReplaceImage(piece, pt => new Point(pt.X - r.X, pt.Y - r.Y));
        }

        private static BitmapSource CropRect(BitmapSource image, Int32Rect r)
        {
            var c = new CroppedBitmap(image, r);
            c.Freeze();
            return c;
        }

        /// <summary>A copy of the area as a piece, a little below and right, selected.</summary>
        public Annotation DuplicateArea() => LiftArea(true, new Vector(12, 12));

        /// <summary>Hides the area's box with the smart-redact look (blur or pixelate).</summary>
        public void HideArea()
        {
            if (!HasArea) return;
            var box = _area.Box;
            _area = null;
            RedactArea(box);
            RefreshProperties();
        }

        /// <summary>Marks the whole picture.</summary>
        public void SelectWholePicture()
        {
            if (_tool != Tool.Area) SelectTool(Tool.Area);
            _selection.Clear();
            SetArea(PixelArea.Rectangle(ImageRect));
        }

        public void ClearArea()
        {
            if (_area == null && _areaDraft == null) return;
            _area = null; _areaDraft = null; _areaPath = null;
            DrawSelection();
            RefreshProperties();
        }

        /// <summary>Keys while the area tool is in use. True when the key was used.</summary>
        private bool AreaKey(Key key, bool ctrl, bool shift)
        {
            if (_tool != Tool.Area) return false;
            if (ctrl && key == Key.A) { SelectWholePicture(); return true; }
            if (!HasArea) return false;
            if (ctrl && !shift && key == Key.C) CopyArea();
            else if (ctrl && !shift && key == Key.X) CutArea();
            else if (ctrl && key == Key.D) DuplicateArea();
            else if (!ctrl && (key == Key.Delete || key == Key.Back)) EraseArea();
            else if (!ctrl && key == Key.Enter) CropToArea();
            else if (!ctrl && key == Key.Escape && _mode == DragMode.None) ClearArea();
            else if (!ctrl && (key == Key.Left || key == Key.Right || key == Key.Up || key == Key.Down))
            {
                double step = shift ? 10 : 1;
                _area.Offset(key == Key.Left ? new Vector(-step, 0) : key == Key.Right ? new Vector(step, 0) : key == Key.Up ? new Vector(0, -step) : new Vector(0, step));
                DrawSelection();
            }
            else return false;
            return true;
        }

        // ---------- overlay, panel and menu ----------

        /// <summary>Marching ants: a light line under a dark dashed one shows on any picture.</summary>
        private void DrawArea(double u)
        {
            var a = _areaDraft ?? _area;
            if (a == null || a.Box.IsEmpty) return;
            var geo = a.Geometry;
            _overlay.Children.Add(new Path { Data = geo, Fill = new SolidColorBrush(Color.FromArgb(0x22, 0x33, 0x99, 0xFF)), Stroke = Brushes.White, StrokeThickness = 1.5 * u, Tag = "area", IsHitTestVisible = false });
            _overlay.Children.Add(new Path { Data = geo, Stroke = new SolidColorBrush(Color.FromRgb(0x20, 0x24, 0x2A)), StrokeThickness = 1.5 * u, StrokeDashArray = new DoubleCollection { 4, 4 }, Tag = "area", IsHitTestVisible = false });
        }

        private void AreaSection()
        {
            Hint(HasArea
                ? "Drag inside the area to move it (Ctrl: move a copy). Ctrl+C copies, Ctrl+X cuts, Del clears, Enter crops."
                : "Drag over part of the picture to select it. Ctrl+A selects the whole picture.");
            var shape = AreaShape;
            var p = Section("Shape");
            foreach (var (k, label) in new[] { (ShapeKind.Rectangle, "Rectangle"), (ShapeKind.Ellipse, "Ellipse"), (ShapeKind.Freeform, "Freehand") })
            {
                var b = new ToggleButton { Style = (Style)Application.Current.Resources["Nc.Tool"], Content = label, IsChecked = shape == k, Margin = new Thickness(0, 0, 4, 4), ToolTip = label + " selection" };
                AutomationName(b, label + " selection");
                var kind = k;
                b.Click += (s, e) => SetAreaShape(kind);
                p.Children.Add(b);
            }
            var gap = Section("Space left behind");
            bool clear = AreaGapClear;
            foreach (var (isClear, label, tip) in new[] { (false, "Matching colour", "Fill the space with the colour around it"), (true, "See-through", "Leave the space see-through") })
            {
                var b = new ToggleButton { Style = (Style)Application.Current.Resources["Nc.Tool"], Content = label, IsChecked = clear == isClear, Margin = new Thickness(0, 0, 4, 4), ToolTip = tip };
                AutomationName(b, tip);
                bool c = isClear;
                b.Click += (s, e) => SetAreaGap(c);
                gap.Children.Add(b);
            }
            var act = Section("Selected area");
            bool any = HasArea;
            void Add(string text, string icon, string tip, Action click)
            {
                var b = SmallButton(text, icon, tip, click);
                b.IsEnabled = any;
                act.Children.Add(b);
            }
            Add("Copy", Icons.Copy, "Copy the selected area (Ctrl+C)", CopyArea);
            if (EditorExtensions.GrabText != null)
                Add("Grab text", EditorIcons.GrabText, "Grab text from the selected area", async () => await GrabAreaTextAsync());
            Add("Cut", null, "Cut the selected area (Ctrl+X)", CutArea);
            Add("Clear", EditorIcons.Delete, "Clear the selected area (Del)", EraseArea);
            Add("Duplicate", EditorIcons.Duplicate, "Duplicate the selected area as a movable piece (Ctrl+D)", () => DuplicateArea());
            Add("Crop", Icons.Crop, "Crop to the selected area (Enter)", CropToArea);
            Add("Hide", EditorIcons.Redact, "Blur or pixelate the selected area", HideArea);
            var whole = SmallButton("Select all", Icons.Select, "Select the whole picture (Ctrl+A)", SelectWholePicture);
            act.Children.Add(whole);
        }

        internal ContextMenu BuildAreaMenu(Rect? box = null)
        {
            // Keep the normal annotation selection until a pixel command is chosen.
            Action Command(Action action) => () =>
            {
                if (box.HasValue)
                {
                    SelectTool(Tool.Area);
                    SetArea(PixelArea.Rectangle(box.Value));
                }
                action();
            };
            var m = NcMenu.Create("Area menu");
            NcMenu.Item(m, "areacopy", "_Copy", Command(CopyArea), box.HasValue ? null : "Ctrl+C", Icons.Copy);
            if (EditorExtensions.GrabText != null)
                NcMenu.Item(m, "areagrabtext", "Grab _text from selection", async () => await GrabCurrentTextAsync(), null, EditorIcons.GrabText, box.HasValue || HasArea);
            NcMenu.Item(m, "areacut", "Cu_t", Command(CutArea), box.HasValue ? null : "Ctrl+X");
            NcMenu.Item(m, "areaclear", "C_lear", Command(EraseArea), box.HasValue ? null : "Del", EditorIcons.Delete);
            NcMenu.Item(m, "areaduplicate", "D_uplicate as a piece", Command(() => DuplicateArea()), box.HasValue ? null : "Ctrl+D", EditorIcons.Duplicate);
            NcMenu.Separator(m);
            NcMenu.Item(m, "areacrop", "C_rop to selection", Command(CropToArea), box.HasValue ? null : "Enter", Icons.Crop);
            NcMenu.Item(m, "areahide", "_Blur / redact selection", Command(HideArea), null, EditorIcons.Redact);
            // These act on artwork, so keep the selection instead of switching to the area tool.
            AddMergeItems(m);
            NcMenu.Separator(m);
            NcMenu.Item(m, "areaall", "Select _all", SelectWholePicture, box.HasValue ? null : "Ctrl+A", Icons.Select);
            NcMenu.Item(m, "areanone", "Select _none", () => { if (box.HasValue) SetSelection(Array.Empty<Annotation>()); else ClearArea(); }, "Esc");
            return m;
        }
    }
}
