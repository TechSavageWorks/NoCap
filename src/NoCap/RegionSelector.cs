using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using System.Windows.Forms;
using NoCap.Capture;

namespace NoCap
{
    /// <summary>What the picker selects: a dragged or clicked area, a fixed-size frame, or several areas at once.</summary>
    internal enum PickerMode { Region, Fixed, Multi }

    /// <summary>
    /// Full-screen region picker over a frozen copy of every monitor. Drag to select, click to take the highlighted
    /// element (UI Automation: buttons, panes, a browser's page; desktop icons, files and taskbar buttons on their own;
    /// a shape found in the picture where nothing else answers) or window. The mouse wheel or Tab walks up to the
    /// parent element, Shift+Tab or wheel down back toward the child; Space or W switches to whole windows only. Arrow
    /// keys nudge the pointer by a pixel (Shift: 10), Enter starts or ends a selection, Esc drops a selection under way (a
    /// drag, or the areas picked with Ctrl or Shift) and otherwise cancels, right-click (or
    /// the menu key) opens a menu of other captures.
    /// Ctrl or Shift with a click or drag (or <see cref="PickerMode.Multi"/>) collects several items and areas: a second
    /// Ctrl/Shift+click on the same item drops it again. Plain drags on picked areas move them or resize them from
    /// their grips. In ordinary Region mode an unmodified new pick still finishes; Several areas waits for Enter.
    /// Backspace removes the last.
    /// <see cref="PickerMode.Fixed"/> shows a frame of <see cref="FixedSize"/> that follows the pointer; click to take it.
    /// Works in physical pixels, so mixed-DPI monitors line up.
    /// </summary>
    internal sealed class RegionSelector : Form
    {
        private readonly Bitmap _frozen;
        // GDI surfaces: a frame copies only the strips that changed (crosshair, outline, label, magnifier) from these
        private readonly DibSurface _frozenSurface, _dimSurface, _back;
        private Rectangle[] _paintRects;
        private long _lastFrame;   // when the last frame was drawn (Stopwatch ticks); 0 before the first
        private bool _late;        // the pointer moved since, but the strips to redraw aren't worked out yet
        private static readonly long FrameTicks = System.Diagnostics.Stopwatch.Frequency * 6 / 1000;
        private List<Rectangle> _drawn = new List<Rectangle>();
        private Rectangle _drawnSel = Rectangle.Empty;
        // the look (Settings > Capture look): pens, fonts and drawing of each overlay part
        private readonly PickerPaint _paint;
        private bool _pickedScreen;
        private readonly Rectangle _virtual;
        private readonly List<SnapTarget> _targets;
        private readonly bool _magnifier;
        private bool _windowMode;
        private bool _dragging;
        private bool _dragAdd;   // Ctrl or Shift was down when this click or drag began: add to the picked set
        private Point _dragStart;
        private Point _cursor;
        private readonly Cursor _pickerCursor;
        private int _activePick = -1;
        private Rectangle[] _arrangementUndo;
        private SelectionGrip _editGrip, _hoverGrip;
        private Point _editStart;
        private Rectangle _editPreview, _drawnActive;
        private bool EditingPick => _editGrip != SelectionGrip.None;
        private bool MovingPointer => _dragging || EditingPick;
        private Rectangle ActiveBox => _activePick < 0 ? Rectangle.Empty : EditingPick ? _editPreview : _multi[_activePick];

        // element chain under the pointer: [top-level window, ..., innermost element]; _chainIndex is the highlighted one
        private List<SnapTarget> _chain = new List<SnapTarget>();
        private int _chainIndex = -1;
        private bool _smallestFirst;   // settings: highlight the deepest level instead of the window's content
        internal bool SmallestFirst { get => _smallestFirst; set => _smallestFirst = value; }
        private bool _walked;
        private Point _chainPoint = new Point(int.MinValue, int.MinValue);
        // Every element chain the probe found during this pick, per window. The screen is frozen, so they stay true:
        // a move answers at once from the deepest one known at the point, instead of falling back to a shallower level
        // until the probe catches up (that back and forth was the hover flicker in browsers and other apps).
        private readonly Dictionary<IntPtr, List<List<ElementHit>>> _seen = new Dictionary<IntPtr, List<List<ElementHit>>>();
        internal const int SeenPerWindow = 400;
        private ElementProbeWorker _probe;
        private readonly List<Rectangle> _multi = new List<Rectangle>();   // client coordinates
        private readonly Rectangle[] _monitors;
        private readonly List<SnapTarget> _screens;
        private readonly List<SnapTarget> _desktopIcons;          // read once: the desktop doesn't change under a frozen screen
        private readonly Dictionary<IntPtr, bool> _trayHosts = new Dictionary<IntPtr, bool>();
        private Rectangle _blobBox = Rectangle.Empty, _blobClip = Rectangle.Empty;   // the last shape found in the picture (client coordinates)
        // remote-access windows (Remote Desktop, ScreenConnect, GoToAssist ...): their parts come from the picture
        private readonly Dictionary<IntPtr, bool> _remote = new Dictionary<IntPtr, bool>();
        private readonly Dictionary<Rectangle, PictureParts> _pictureParts = new Dictionary<Rectangle, PictureParts>();
        /// <summary>For the self-test: decides which windows count as remote views instead of their program's name.</summary>
        internal Func<IntPtr, bool> IsRemoteWindowOverride { get; set; }
        private System.Windows.Controls.ContextMenu _menu;
        private Point _menuPoint;                                 // screen point the menu was opened for
        private MouseButtons _menuDismissedBy = MouseButtons.None;
        private readonly EscapeWatch _esc = new EscapeWatch();   // Esc even when Windows kept the picker out of the foreground
        private Timer _escTimer;
        private int _menuSeenAt = Environment.TickCount - 10000;  // the last time the right-click menu was open

        public Rectangle SelectedRegion { get; private set; } = Rectangle.Empty;   // screen coordinates (multi: the bounding box)
        public Bitmap SelectedImage { get; private set; }
        public string SelectedTitle { get; private set; } = "";
        /// <summary>The top-level window the selection belongs to (for capture info and scrolling), or zero.</summary>
        public IntPtr SelectedWindow { get; private set; }
        /// <summary>Every selected area in screen coordinates (one entry unless several areas were picked).</summary>
        public List<Rectangle> SelectedRegions { get; } = new List<Rectangle>();

        public PickerMode Mode { get; set; } = PickerMode.Region;
        public Size FixedSize { get; set; } = new Size(1280, 720);
        /// <summary>Multi-area result: gaps transparent (true) or white (false).</summary>
        public bool MultiTransparent { get; set; }
        /// <summary>Ctrl/Shift+click or drag in region mode collects several items and areas.</summary>
        public bool AllowMulti { get; set; } = true;
        /// <summary>Look inside windows with UI Automation (falls back to child windows when that finds nothing).</summary>
        public bool UseAutomation { get; set; } = true;
        /// <summary>Hint shown before anything is highlighted, instead of the default one.</summary>
        public string Prompt { get; set; }

        public RegionSelector(Bitmap frozen, Rectangle virtualBounds, bool showMagnifier, bool startInWindowMode = false, PickerLook look = null)
        {
            _paint = new PickerPaint(look ?? (System.Windows.Application.Current as NoCapApp)?.Settings?.PickerLook);
            _frozen = frozen;
            _virtual = virtualBounds;
            _magnifier = showMagnifier;
            _windowMode = startInWindowMode;
            ContentAreas.ClearCache();
            _smallestFirst = (System.Windows.Application.Current as NoCapApp)?.Settings?.PickSmallestPart ?? false;
            _targets = ScreenCapture.SnapTargets();
            _desktopIcons = ListViewItems.DesktopIcons();
            _frozenSurface = DibSurface.From(frozen);
            _dimSurface = _frozenSurface.Veiled(_paint.Look.Dim, _paint.Look.DimAlpha);
            _back = new DibSurface(frozen.Width, frozen.Height);
            var screens = Screen.AllScreens;
            _monitors = screens.Select(s => s.Bounds).ToArray();
            _screens = screens.Select((sc, i) => new SnapTarget
            {
                Bounds = Rectangle.Intersect(sc.Bounds, virtualBounds), IsScreen = true,
                Title = screens.Length == 1 ? "Screen" : "Screen " + (i + 1) + (sc.Primary ? " (main)" : ""),
                Label = screens.Length == 1 ? "Screen" : "Screen " + (i + 1) + (sc.Primary ? " (main)" : ""),
            }).ToList();

            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            KeyPreview = true;
            Cursor = _pickerCursor = _paint.Cursor();
            Bounds = virtualBounds;
            // painted from GDI back buffers (see OnPaint), so no WinForms double buffer: that would repaint the whole bounding box
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.Opaque, true);
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.DoubleBuffer, false);
            Text = "NoCap region";
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= Native.WS_EX_TOOLWINDOW;
                return cp;
            }
        }

        protected override void WndProc(ref Message m)
        {
            // Spanning monitors with different DPI must not resize the overlay.
            if (m.Msg == Native.WM_DPICHANGED) { m.Result = IntPtr.Zero; return; }
            if (m.Msg == WM_PAINT)
            {
                if (_late) MarkChanges();
                _paintRects = UpdateRects();
            }
            base.WndProc(ref m);
        }

        private static RegionSelector _open;
        private static IntPtr _openHandle;
        /// <summary>The open picker's window (left out of what can be picked), or zero.</summary>
        internal static IntPtr OpenHandle => _openHandle;

        /// <summary>Brings an open picker to the front, if there is one.</summary>
        public static void BringOpenToFront()
        {
            var p = _open;
            if (p == null || p.IsDisposed || !p.Visible) return;
            try { p.TopMost = true; p.Activate(); Native.SetForegroundWindow(p.Handle); } catch (Exception ex) { Log.Warn("Couldn't bring the picker forward: " + ex.Message); }
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            if (_open == this) { _open = null; _openHandle = IntPtr.Zero; }
            base.OnFormClosed(e);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            _open = this;
            _openHandle = Handle;
            Bounds = _virtual;
            Activate();
            Native.SetForegroundWindow(Handle);
            if (UseAutomation && Mode != PickerMode.Fixed) _probe = new ElementProbeWorker(OnProbeDone);
            _escTimer = new Timer { Interval = 30 };
            _escTimer.Tick += (s, ev) => WatchEscape();
            _escTimer.Start();
            var p = PointToClient(Cursor.Position);
            UpdateCursor(p, force: true);
            Invalidate();
        }

        // ---------- input ----------
        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (MenuOpen) return;   // the highlight stays where the menu was opened
            long at = System.Diagnostics.Stopwatch.GetTimestamp();
            UpdatePointer(e.Location);
            TestMovesReceived++;
            TestMoveTicks += System.Diagnostics.Stopwatch.GetTimestamp() - at;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (MenuOpen)
            {
                // a click beside the open menu closes it and does nothing else (a right-click opens it again there)
                CloseMenu();
                _menuDismissedBy = e.Button;
                return;
            }
            if (e.Button == MouseButtons.Right)
            {
                // the menu opens on release, like Windows' own; a right press during a drag drops the drag
                if (EditingPick) EndPickEdit(e.Location, commit: false);
                if (_dragging) { _dragging = false; UpdateCursor(e.Location, force: true); Invalidate(); }
                return;
            }
            if (e.Button != MouseButtons.Left) return;
            if (Mode == PickerMode.Fixed) { UpdateCursor(e.Location); FinishFixed(); return; }
            BeginPointer(e.Location, AddKeyHeld());
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (_menuDismissedBy == e.Button && e.Button != MouseButtons.Right) { _menuDismissedBy = MouseButtons.None; return; }   // the release of a click that closed the menu
            _menuDismissedBy = MouseButtons.None;
            if (e.Button == MouseButtons.Right)
            {
                if (_dragging) return;
                UpdateCursor(e.Location, force: true);
                // opened once this mouse-up is fully handled: WinForms releases the mouse capture after OnMouseUp, and
                // that release took the capture from the just-opened WPF menu, which closed it at once (0.1.10)
                var at = e.Location;
                BeginInvoke((Action)(() => { if (!IsDisposed && Visible && !_dragging && !MenuOpen) ShowMenu(at); }));
                return;
            }
            if (e.Button == MouseButtons.Left) EndPointer(e.Location);
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (EditingPick && !Capture && !IsDisposed && !Disposing) EndPickEdit(_cursor, commit: false);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (MovingPointer || Mode == PickerMode.Fixed || MenuOpen) return;
            WalkChain(e.Delta > 0 ? -1 : 1); // wheel up: the bigger parent; wheel down: back toward the child
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if ((keyData & Keys.KeyCode) == Keys.Tab)
            {
                bool back = (keyData & Keys.Shift) != 0;
                if (Mode == PickerMode.Fixed) CycleFixedSize(back ? -1 : 1);
                else if (!MovingPointer) WalkChain(back ? 1 : -1);
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            int step = e.Shift ? 10 : 1;
            if (MenuOpen)
            {
                // the menu has the keyboard only when its window could come in front; otherwise the picker passes
                // keys on (Esc closes the menu only, access letters and Enter choose)
                if (PickerMenu.HandleKey(_menu, e.KeyCode)) e.Handled = true;
                return;
            }
            // Finishing is a separate, deliberate action after releasing the mouse.
            if (EditingPick) { e.Handled = true; e.SuppressKeyPress = true; return; }
            switch (e.KeyCode)
            {
                case Keys.ControlKey:
                case Keys.ShiftKey:
                    if (!_dragging && _multi.Count > 0) UpdateCursor(_cursor, force: true);
                    return;
                case Keys.Escape: break;   // WatchEscape acts on it: the same press must not count twice
                case Keys.Apps:
                    if (!_dragging) ShowMenu(_cursor);
                    break;
                case Keys.F10:
                    if (!e.Shift) return;
                    if (!_dragging) ShowMenu(_cursor);
                    break;
                case Keys.Space:
                case Keys.W:
                    if (Mode == PickerMode.Fixed) break;
                    _windowMode = !_windowMode;
                    UpdateCursor(_cursor, force: true);
                    Invalidate();
                    break;
                case Keys.Left: Nudge(-step, 0); break;
                case Keys.Right: Nudge(step, 0); break;
                case Keys.Up: Nudge(0, -step); break;
                case Keys.Down: Nudge(0, step); break;
                case Keys.Back:
                    if (_multi.Count > 0 && !_dragging) RemovePick(_multi.Count - 1);
                    break;
                case Keys.Delete:
                    if (_activePick >= 0 && !_dragging) RemovePick(_activePick);
                    break;
                case Keys.Z:
                    if (!e.Control || _dragging || _arrangementUndo == null) return;
                    ArrangeFrames(PickerMenuCommand.UndoArrangement);
                    e.SuppressKeyPress = true;
                    break;
                case Keys.Enter:
                    if (Mode == PickerMode.Fixed) FinishFixed();
                    else if (!_dragging && _multi.Count > 0 && !e.Control) FinishMulti();
                    else if (_dragging) EndDrag(_cursor);
                    else { _dragAdd = e.Control || e.Shift; BeginDrag(_cursor); }
                    break;
                default: return;
            }
            e.Handled = true;
        }

        protected override void OnKeyUp(KeyEventArgs e)
        {
            base.OnKeyUp(e);
            if (!MovingPointer && !MenuOpen && _multi.Count > 0 &&
                (e.KeyCode == Keys.ControlKey || e.KeyCode == Keys.ShiftKey))
                UpdateCursor(_cursor, force: true);
        }

        private void Nudge(int dx, int dy)
        {
            var p = new Point(
                Math.Max(0, Math.Min(_virtual.Width - 1, _cursor.X + dx)),
                Math.Max(0, Math.Min(_virtual.Height - 1, _cursor.Y + dy)));
            Cursor.Position = PointToScreen(p);
            UpdateCursor(p);
        }

        private SelectionGrip PickAt(Point p, out int index)
        {
            index = -1;
            if (Mode == PickerMode.Fixed || !AllowMulti) return SelectionGrip.None;
            // Active handles and body are painted on top, with newest remaining picks first.
            if (_activePick >= 0)
            {
                var box = _multi[_activePick];
                var grip = MultiSelectionEdit.HitHandle(box, p);
                if (grip != SelectionGrip.None) { index = _activePick; return grip; }
                if (box.Contains(p)) { index = _activePick; return SelectionGrip.Move; }
            }
            for (int i = _multi.Count - 1; i >= 0; i--)
                if (_multi[i].Contains(p)) { index = i; return SelectionGrip.Move; }
            return SelectionGrip.None;
        }

        private void BeginPointer(Point p, bool add)
        {
            if (MovingPointer) return;
            if (!add)
            {
                _editGrip = PickAt(p, out var hit);
                if (EditingPick)
                {
                    _activePick = hit;
                    _editStart = p;
                    _editPreview = _multi[hit];
                    UpdatePointer(p);
                    return;
                }
            }
            _dragAdd = add;
            BeginDrag(p);
        }

        private void UpdatePointer(Point p)
        {
            if (EditingPick)
                _editPreview = MultiSelectionEdit.Apply(_multi[_activePick], _editGrip, _editStart, p, _frozen.Size);
            UpdateCursor(p, force: EditingPick);
        }

        private void EndPointer(Point p)
        {
            if (EditingPick) EndPickEdit(p, commit: true);
            else if (_dragging) EndDrag(p);
        }

        private void EndPickEdit(Point p, bool commit)
        {
            if (commit)
            {
                var rect = MultiSelectionEdit.Apply(_multi[_activePick], _editGrip, _editStart, p, _frozen.Size);
                if (rect != _multi[_activePick])
                {
                    _multi[_activePick] = rect;
                    _arrangementUndo = null;
                }
            }
            _editGrip = SelectionGrip.None;
            UpdateCursor(p, force: true);
        }

        private void RemovePick(int index)
        {
            _multi.RemoveAt(index);
            _arrangementUndo = null;
            if (_activePick == index) _activePick = _multi.Count - 1;
            else if (_activePick > index) _activePick--;
            UpdateCursor(_cursor, force: true);
            Invalidate();
        }

        private void BeginDrag(Point p)
        {
            _dragging = true;
            _dragStart = p;
            UpdateCursor(p, force: true);
        }

        private bool Collecting => Mode == PickerMode.Multi || (Mode == PickerMode.Region && AllowMulti && (_dragAdd || _multi.Count > 0));

        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vk);

        /// <summary>Ctrl or Shift is down now. The keyboard as it is, not only as this window saw it: Ctrl pressed before
        /// the picker took the focus still counts.</summary>
        private static bool AddKeyHeld()
        {
            if ((ModifierKeys & (Keys.Control | Keys.Shift)) != 0) return true;
            try { return (GetAsyncKeyState(0x11) & 0x8000) != 0 || (GetAsyncKeyState(0x10) & 0x8000) != 0; }
            catch (Exception) { return false; }
        }

        private void EndDrag(Point p)
        {
            _dragging = false;
            var rect = Normalize(_dragStart, p);
            string title = null;
            if (rect.Width < 3 && rect.Height < 3)
            {
                // A click: take the highlighted element or window (the chain is kept while the button is down).
                var hover = Hover;
                if (hover == null) { UpdateCursor(p, force: true); Invalidate(); return; }
                rect = ToClient(hover.Bounds);
                title = hover.Title ?? "";
                if (!Collecting) { SelectedWindow = TopOf(hover); _pickedScreen = hover.IsScreen; }
            }
            rect.Intersect(new Rectangle(0, 0, _frozen.Width, _frozen.Height));
            if (Collecting)
            {
                if (rect.Width >= 1 && rect.Height >= 1)
                {
                    int at = _multi.IndexOf(rect);
                    if (at < 0) { _multi.Add(rect); _activePick = _multi.Count - 1; _arrangementUndo = null; }
                    else if (_dragAdd || Mode == PickerMode.Multi) RemovePick(at); // explicitly re-pick the same bounds to remove
                }
                // In region mode a click or drag without Ctrl or Shift is the last one: take everything picked so far.
                if (Mode == PickerMode.Region && !_dragAdd && _multi.Count > 0) { FinishMulti(); return; }
                UpdateCursor(p, force: true);
                Invalidate();
                return;
            }
            if (title != null) SelectedTitle = title;
            Finish(rect);
        }

        private void Finish(Rectangle clientRect)
        {
            clientRect.Intersect(new Rectangle(0, 0, _frozen.Width, _frozen.Height));
            if (clientRect.Width < 1 || clientRect.Height < 1) { Cancel(); return; }
            SelectedImage = _frozen.Clone(clientRect, PixelFormat.Format32bppArgb);
            SelectedRegion = ToScreen(clientRect);
            SelectedRegions.Clear();
            SelectedRegions.Add(SelectedRegion);
            if (SelectedWindow == IntPtr.Zero && !_pickedScreen) SelectedWindow = WindowAt(Center(SelectedRegion), out _);
            if (string.IsNullOrEmpty(SelectedTitle) && SelectedWindow != IntPtr.Zero) SelectedTitle = Native.WindowText(SelectedWindow);
            DialogResult = DialogResult.OK;
            Close();
        }

        private void FinishFixed() => Finish(FixedRect());

        private void FinishMulti()
        {
            var bounds = CaptureGeometry.Bounding(_multi);
            if (bounds.IsEmpty) { Cancel(); return; }
            SelectedImage = CaptureGeometry.ComposeMulti(_frozen, _multi, MultiTransparent);
            SelectedRegion = ToScreen(bounds);
            SelectedRegions.Clear();
            SelectedRegions.AddRange(_multi.Select(ToScreen));
            SelectedWindow = WindowAt(Center(SelectedRegions[0]), out var title);
            SelectedTitle = title ?? "";
            DialogResult = DialogResult.OK;
            Close();
        }

        /// <summary>Esc, read from the keyboard itself: the picker's key events never come when another window kept the
        /// foreground. The menu handles its own Esc (it only closes the menu), so a press while it's open, or just after
        /// it closed, is left alone.</summary>
        private void WatchEscape()
        {
            if (IsDisposed || !Visible) return;
            bool menu = MenuOpen;
            if (menu) _menuSeenAt = Environment.TickCount;
            if (!_esc.Pressed()) return;
            if (menu || unchecked(Environment.TickCount - _menuSeenAt) < 300) return;
            Escape();
        }

        /// <summary>The first Esc drops a selection under way (a drag, or areas added with Ctrl or Shift) and keeps picking;
        /// with nothing selected, Esc cancels the capture.</summary>
        internal void Escape()
        {
            if (IsDisposed) return;
            if (EditingPick)
            {
                EndPickEdit(_cursor, commit: false);
                return;
            }
            if (_dragging)
            {
                _dragging = false;
                Log.Info("Picker: Esc dropped the selection");
                UpdateCursor(_cursor, force: true);
                Invalidate();
                return;
            }
            if (_multi.Count > 0)
            {
                Log.Info("Picker: Esc dropped " + _multi.Count + " picked area(s)");
                _multi.Clear();
                _activePick = -1;
                _arrangementUndo = null;
                UpdateCursor(_cursor, force: true);
                Invalidate();
                return;
            }
            Cancel();
        }

        /// <summary>A selection is under way (Esc would drop it rather than cancel).</summary>
        internal bool HasSelection => MovingPointer || _multi.Count > 0;

        private void Cancel()
        {
            _escTimer?.Stop();
            CloseMenu();
            DialogResult = DialogResult.Cancel;
            Close();
        }

        // ---------- right-click menu ----------

        internal bool MenuOpen => _menu != null && _menu.IsOpen;

        private void CloseMenu()
        {
            if (_menu != null && _menu.IsOpen) _menu.IsOpen = false;
        }

        /// <summary>Opens the right-click menu for a point (client coordinates).</summary>
        private void ShowMenu(Point client)
        {
            CloseMenu();
            if (Capture) Capture = false;   // the menu takes the mouse from here
            if (_multi.Count > 1 && PickAt(client, out int anchor) != SelectionGrip.None)
            {
                _activePick = anchor;
                UpdateCursor(client, force: true);
            }
            _menuPoint = ToScreen(client);
            var app = System.Windows.Application.Current as NoCapApp;
            var s = app?.Settings;
            var lr = s?.LastRegion;
            var opts = new PickerMenu.Options
            {
                Settings = s,
                WindowUnderPointer = TopAt(_menuPoint) != null,
                HasLastRegion = lr != null && lr.Length == 4 && lr[2] >= 2 && lr[3] >= 2 && Rectangle.Intersect(new Rectangle(lr[0], lr[1], lr[2], lr[3]), _virtual).Width >= 2,
                GrabText = app != null && app.ActionHandlers.ContainsKey(CaptureAction.GrabText),
                ArrangeFrames = _multi.Count > 1,
                CanSpaceAcross = MultiSelectionArrange.CanSpace(_multi, true, null, _frozen.Size),
                CanSpaceDown = MultiSelectionArrange.CanSpace(_multi, false, null, _frozen.Size),
                CanGapAcross = MultiSelectionArrange.CanSpace(_multi, true, MultiSelectionArrange.StandardGap, _frozen.Size),
                CanGapDown = MultiSelectionArrange.CanSpace(_multi, false, MultiSelectionArrange.StandardGap, _frozen.Size),
                CanUndoArrangement = _arrangementUndo != null,
            };
            try
            {
                var menu = PickerMenu.Build(opts, RunMenu);
                menu.Closed += (x, e) =>
                {
                    if (_menu != menu) return;
                    // give the keyboard back to the picker (Esc, Space, arrows) if it's still open
                    if (!IsDisposed && Visible) { try { Activate(); Native.SetForegroundWindow(Handle); } catch (Exception ex) { Log.Warn("Picker focus after menu: " + ex.Message); } }
                };
                _menu = menu;
                PickerMenu.Open(menu);
            }
            catch (Exception ex) { Log.Error("Picker menu couldn't open", ex); PickerMenu.Note("failed: " + ex); }
        }

        private void RunMenu(PickerMenuCommand cmd)
        {
            CloseMenu();
            if (IsDisposed) return;
            Log.Info("Picker menu: " + cmd);
            if (ArrangeFrames(cmd)) return;
            switch (cmd)
            {
                case PickerMenuCommand.Region: return;   // keep selecting
                case PickerMenuCommand.Cancel: Cancel(); return;
                case PickerMenuCommand.FullScreen:
                {
                    var scope = (System.Windows.Application.Current as NoCapApp)?.Settings?.FullScreenScope;
                    var r = scope == "AllMonitors" ? _virtual : ScreenAt(_menuPoint).Bounds;
                    _pickedScreen = true; SelectedWindow = IntPtr.Zero; SelectedTitle = "Full screen";
                    _dragging = false;
                    Finish(ToClient(r));
                    return;
                }
                case PickerMenuCommand.ThisWindow:
                {
                    var top = TopAt(_menuPoint);
                    if (top == null) return;
                    _pickedScreen = false; SelectedWindow = top.Handle; SelectedTitle = top.Title ?? "";
                    _dragging = false;
                    Finish(ToClient(top.Bounds));
                    return;
                }
                case PickerMenuCommand.LastRegion:
                {
                    var lr = (System.Windows.Application.Current as NoCapApp)?.Settings?.LastRegion;
                    if (lr == null || lr.Length != 4) return;
                    var r = Rectangle.Intersect(new Rectangle(lr[0], lr[1], lr[2], lr[3]), _virtual);
                    if (r.Width < 2 || r.Height < 2) return;
                    _dragging = false;
                    Finish(ToClient(r));
                    return;
                }
            }
            var follow = PickerMenu.FollowUp(cmd);
            if (follow == null) return;
            Cancel();
            PickerMenu.RunAfter(follow.Value.action, follow.Value.delay);
        }

        private bool ArrangeFrames(PickerMenuCommand cmd)
        {
            if (cmd < PickerMenuCommand.AlignLeft || cmd > PickerMenuCommand.UndoArrangement) return false;
            if (MovingPointer || _multi.Count < 2) return true;

            Rectangle[] Align(bool horizontal, FrameAnchor edge) => MultiSelectionArrange.Align(_multi, _activePick, horizontal, edge, _frozen.Size);
            Rectangle[] Space(bool horizontal, int? gap = null) => MultiSelectionArrange.Space(_multi, horizontal, gap, _frozen.Size);
            Rectangle[] boxes;
            switch (cmd)
            {
                case PickerMenuCommand.AlignLeft: boxes = Align(true, FrameAnchor.Start); break;
                case PickerMenuCommand.AlignHorizontalCenters: boxes = Align(true, FrameAnchor.Center); break;
                case PickerMenuCommand.AlignRight: boxes = Align(true, FrameAnchor.End); break;
                case PickerMenuCommand.AlignTop: boxes = Align(false, FrameAnchor.Start); break;
                case PickerMenuCommand.AlignVerticalCenters: boxes = Align(false, FrameAnchor.Center); break;
                case PickerMenuCommand.AlignBottom: boxes = Align(false, FrameAnchor.End); break;
                case PickerMenuCommand.SpaceAcross: boxes = Space(true); break;
                case PickerMenuCommand.SpaceDown: boxes = Space(false); break;
                case PickerMenuCommand.GapAcross: boxes = Space(true, MultiSelectionArrange.StandardGap); break;
                case PickerMenuCommand.GapDown: boxes = Space(false, MultiSelectionArrange.StandardGap); break;
                default: boxes = _arrangementUndo; break;
            }
            if (boxes == null || boxes.SequenceEqual(_multi)) return true;

            _arrangementUndo = cmd == PickerMenuCommand.UndoArrangement ? null : _multi.ToArray();
            _multi.Clear();
            _multi.AddRange(boxes);
            UpdateCursor(_cursor, force: true);
            Invalidate();   // one redraw for the group command, never a full redraw during a drag
            return true;
        }

        private Rectangle ToClient(Rectangle screen) => new Rectangle(screen.X - _virtual.X, screen.Y - _virtual.Y, screen.Width, screen.Height);
        private Rectangle ToScreen(Rectangle client) => new Rectangle(client.X + _virtual.X, client.Y + _virtual.Y, client.Width, client.Height);
        private Point ToScreen(Point client) => new Point(client.X + _virtual.X, client.Y + _virtual.Y);
        private static Point Center(Rectangle r) => new Point(r.X + r.Width / 2, r.Y + r.Height / 2);

        private static Rectangle Normalize(Point a, Point b) =>
            Rectangle.FromLTRB(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X) + 1, Math.Max(a.Y, b.Y) + 1);

        // ---------- what's under the pointer ----------

        private SnapTarget Hover => _chainIndex >= 0 && _chainIndex < _chain.Count ? _chain[_chainIndex] : null;

        /// <summary>The window in the chain (the level below the screen), or null over the desktop.</summary>
        private SnapTarget ChainTop => _chain.FirstOrDefault(t => t.IsTopLevel);

        private static IntPtr TopOf(SnapTarget t)
        {
            if (t == null || t.IsScreen) return IntPtr.Zero;
            if (t.IsTopLevel) return t.Handle;
            IntPtr root = CaptureNative.GetAncestor(t.Handle, CaptureNative.GA_ROOT);
            return root != IntPtr.Zero ? root : t.Handle;
        }

        /// <summary>The topmost window under the point; null over the desktop.</summary>
        private SnapTarget TopAt(Point screen)
        {
            var t = _targets.FirstOrDefault(x => x.IsTopLevel && x.Bounds.Contains(screen));
            return t == null || t.IsDesktop ? null : t;
        }

        private SnapTarget ScreenAt(Point screen) =>
            _screens.FirstOrDefault(s => s.Bounds.Contains(screen)) ?? _screens.FirstOrDefault() ?? new SnapTarget { Bounds = _virtual, IsScreen = true, Title = "Screen", Label = "Screen" };

        private IntPtr WindowAt(Point screen, out string title)
        {
            var top = TopAt(screen);
            title = top?.Title;
            return top?.Handle ?? IntPtr.Zero;
        }

        /// <summary>
        /// The levels under the pointer, outermost first: the screen, the window, its title bar or content area,
        /// then panes and controls (UI Automation when it answered, child windows otherwise). Levels that would select
        /// the same pixels are merged.
        /// </summary>
        internal static List<SnapTarget> BuildChain(Point p, SnapTarget screen, SnapTarget top, IList<ElementHit> hits, IEnumerable<SnapTarget> childWindows, SnapTarget part, bool windowMode,
            bool trayHost = false, SnapTarget desktopItem = null)
        {
            var chain = new List<SnapTarget>();
            if (top == null || !Near(top.Bounds, screen.Bounds)) chain.Add(screen);
            if (top == null)
            {
                // the desktop: an icon under the pointer is the level inside the screen
                if (desktopItem != null && !windowMode && desktopItem.Bounds.Contains(p)) AddNested(chain, desktopItem);
                return chain;
            }
            chain.Add(top);
            if (windowMode) return chain;
            if (hits != null && hits.Count >= 2)
            {
                for (int i = 1; i < hits.Count; i++)
                {
                    var r = Rectangle.Intersect(hits[i].Bounds, top.Bounds);
                    if (r.Width < 4 || r.Height < 4 || !r.Contains(p)) continue;
                    AddNested(chain, new SnapTarget { Handle = top.Handle, Bounds = r, Title = top.Title, Label = hits[i].Label, IsItem = PickerItems.IsItem(hits[i], trayHost) && r == hits[i].Bounds });
                }
            }
            else
            {
                foreach (var c in (childWindows ?? Enumerable.Empty<SnapTarget>()).Where(c => c.Bounds.Contains(p)).OrderByDescending(c => (long)c.Bounds.Width * c.Bounds.Height))
                    AddNested(chain, c);
            }
            if (part != null && part.Bounds.Contains(p)) InsertNested(chain, part);
            return chain;
        }

        /// <summary>
        /// The level highlighted before the wheel is turned. Over the title bar or menu bar (the app's own bar at the
        /// top included): the whole window. Inside: the window's content, which is the first level below the window that
        /// starts under its top edge (the client area, or a browser's page). With smallestFirst, inside means the
        /// control under the pointer instead. Over the desktop: the screen.
        /// </summary>
        internal static int DefaultIndex(IList<SnapTarget> chain, bool smallestFirst)
        {
            if (chain == null || chain.Count == 0) return -1;
            int win = -1;
            for (int i = 0; i < chain.Count; i++) if (chain[i].IsTopLevel) { win = i; break; }
            // one small item (a desktop icon, a file, a taskbar or tray button) is taken on its own, even inside a part of it
            if (!smallestFirst)
                for (int i = chain.Count - 1; i > win; i--)
                    if (chain[i].IsItem) return i;
            if (win < 0) return chain.Count - 1;
            if (chain[win].IsPopup) return smallestFirst ? chain.Count - 1 : win;   // an open menu: the whole menu, items one turn of the wheel in
            var top = chain[win].Bounds;
            int topEdge = top.Top + 8;
            for (int i = win + 1; i < chain.Count; i++)
                if (IsBar(chain[i].Label)) return win;
            // a remote view: the outermost part found in its picture (the remote window or dialog under the pointer)
            if (!smallestFirst)
                for (int i = win + 1; i < chain.Count; i++)
                    if (chain[i].IsFound) return i;
            for (int i = win + 1; i < chain.Count; i++)
                if (chain[i].Bounds.Top >= topEdge) return smallestFirst ? chain.Count - 1 : i;
            return win;   // every level touches the top: the pointer is on the app's own title or tab bar
        }

        private static bool IsBar(string label) =>
            !string.IsNullOrEmpty(label) && (label.StartsWith("Title bar", StringComparison.OrdinalIgnoreCase) || label.StartsWith("Menu bar", StringComparison.OrdinalIgnoreCase));

        /// <summary>Two boxes that select practically the same pixels.</summary>
        internal static bool Near(Rectangle a, Rectangle b, int slack = 3) =>
            Math.Abs(a.Left - b.Left) <= slack && Math.Abs(a.Top - b.Top) <= slack && Math.Abs(a.Right - b.Right) <= slack && Math.Abs(a.Bottom - b.Bottom) <= slack;

        private static bool Inside(Rectangle inner, Rectangle outer, int slack = 3) =>
            inner.Left >= outer.Left - slack && inner.Top >= outer.Top - slack && inner.Right <= outer.Right + slack && inner.Bottom <= outer.Bottom + slack;

        private static void AddNested(List<SnapTarget> chain, SnapTarget t)
        {
            var last = chain[chain.Count - 1];
            if (Near(t.Bounds, last.Bounds))
            {
                // the same box: keep the more specific name, never replace the window or screen
                if (!last.IsTopLevel && !last.IsScreen) { t.IsItem |= last.IsItem; chain[chain.Count - 1] = t; }
                return;
            }
            if (!Inside(t.Bounds, last.Bounds)) return; // not inside its parent: an off-screen or overlapping element
            chain.Add(t);
        }

        /// <summary>Puts the title bar or content area between the window and the elements inside it.</summary>
        private static void InsertNested(List<SnapTarget> chain, SnapTarget part)
        {
            int at = chain.FindLastIndex(c => Inside(part.Bounds, c.Bounds));
            if (at < 0) return;
            if (Near(part.Bounds, chain[at].Bounds)) return;
            if (at + 1 < chain.Count)
            {
                var next = chain[at + 1];
                if (Near(next.Bounds, part.Bounds)) return;          // UI Automation already has it (e.g. a TitleBar element)
                if (!Inside(next.Bounds, part.Bounds)) return;       // the elements don't fit inside it: theirs is the better picture
            }
            chain.Insert(at + 1, part);
        }

        /// <summary>The title bar, menu bar (between the title bar and the client area) or content area of a window, whichever holds the point.</summary>
        private static SnapTarget WindowPart(SnapTarget top, Point p)
        {
            if (top == null) return null;
            var tb = top.Bounds;
            var client = Rectangle.Intersect(CaptureNative.ClientBounds(top.Handle), tb);
            if (client.Width < 8 || client.Height < 8) return null;
            // the app draws its own title bar inside the client area (Chrome, Edge, store apps, Office, Explorer)
            if (Near(client, tb, 2) || client.Top <= tb.Top + 2) return top.IsOwn ? null : CustomFramePart(top, ContentAreas.Find(top.Handle, tb), p);
            if (client.Contains(p)) return new SnapTarget { Handle = top.Handle, Bounds = client, Title = top.Title, Label = "Window content" };
            if (p.Y >= client.Top || p.X < tb.Left || p.X >= tb.Right) return null; // a side or bottom border
            // above the client area: the caption, and a classic menu bar under it
            var caption = CaptureNative.TitleBarBounds(top.Handle);
            int captionBottom = caption.Height > 0 ? Math.Min(Math.Max(caption.Bottom, tb.Top), client.Top) : client.Top;
            if (p.Y < captionBottom)
            {
                var bar = Rectangle.FromLTRB(tb.Left, tb.Top, tb.Right, captionBottom);
                return bar.Height >= 8 ? new SnapTarget { Handle = top.Handle, Bounds = bar, Title = top.Title, Label = "Title bar" } : null;
            }
            var menu = Rectangle.FromLTRB(client.Left, captionBottom, client.Right, client.Top);
            return menu.Height >= 8 ? new SnapTarget { Handle = top.Handle, Bounds = menu, Title = top.Title, Label = "Menu bar" } : null;
        }

        /// <summary>
        /// For a window that draws its own title bar: its content area when the point is in it, or the strip above it
        /// (title bar, tabs and toolbars) when the point is there. Null when the content isn't known.
        /// </summary>
        internal static SnapTarget CustomFramePart(SnapTarget top, Rectangle content, Point p)
        {
            if (top == null || content.IsEmpty) return null;
            var tb = top.Bounds;
            content = Rectangle.Intersect(content, tb);
            if (content.Width < 8 || content.Height < 8 || Near(content, tb, 2)) return null;
            if (content.Contains(p)) return new SnapTarget { Handle = top.Handle, Bounds = content, Title = top.Title, Label = "Window content" };
            if (p.Y >= content.Top || p.X < tb.Left || p.X >= tb.Right) return null; // beside or below the content: no part of its own
            var bar = Rectangle.FromLTRB(tb.Left, tb.Top, tb.Right, content.Top);
            return bar.Height >= 8 ? new SnapTarget { Handle = top.Handle, Bounds = bar, Title = top.Title, Label = "Title bar and toolbars" } : null;
        }

        private readonly Dictionary<IntPtr, List<SnapTarget>> _childWindows = new Dictionary<IntPtr, List<SnapTarget>>();

        private List<SnapTarget> ChildWindowsOf(SnapTarget top)
        {
            if (!_childWindows.TryGetValue(top.Handle, out var list))
                _childWindows[top.Handle] = list = _targets.Where(t => !t.IsTopLevel && TopOf(t) == top.Handle).ToList();
            return list;
        }

        /// <summary>Rebuilds the chain for the point from what is known right now (child windows, elements already looked up).</summary>
        private void Rebuild(Point screenPoint, IList<ElementHit> hits = null, bool lookUp = true)
        {
            var keep = _walked ? Hover?.Bounds : null;
            var top = TopAt(screenPoint);
            // NoCap's own windows: their parts were read from WPF up front, and UI Automation isn't asked about them
            if (hits == null && top != null && !top.IsOwn && !top.IsPopup && !_windowMode && _probe != null)
            {
                hits = _probe.Tree.Cached(top.Handle, screenPoint);
                var known = _seen.TryGetValue(top.Handle, out var chains) ? DeepestKnown(chains, screenPoint) : null;
                if (known != null && known.Count > (hits?.Count ?? 0)) hits = known;
            }
            var children = top == null || _windowMode ? null : ChildWindowsOf(top);
            var part = _windowMode || (top?.IsPopup ?? false) ? null : WindowPart(top, screenPoint);
            _chainPoint = screenPoint;
            var icon = top == null && !_windowMode ? DesktopIconAt(screenPoint) : null;
            _chain = BuildChain(screenPoint, ScreenAt(screenPoint), top, hits, children, part, _windowMode, IsTrayHost(top), icon);
            if (top != null) AddDetected(screenPoint, top);
            int idx = keep.HasValue ? _chain.FindLastIndex(c => c.Bounds == keep.Value && c.Bounds.Contains(screenPoint)) : -1;
            if (idx < 0) _walked = false;
            _chainIndex = idx >= 0 ? idx : DefaultIndex(_chain, _smallestFirst);
            if (lookUp && top != null && !top.IsOwn && !top.IsPopup && !_windowMode) _probe?.Request(top.Handle, screenPoint);
        }

        /// <summary>The desktop icon under the point (the smallest, if they overlap), or null.</summary>
        private SnapTarget DesktopIconAt(Point screen)
        {
            SnapTarget best = null;
            foreach (var i in _desktopIcons)
                if (i.Bounds.Contains(screen) && (best == null || (long)i.Bounds.Width * i.Bounds.Height < (long)best.Bounds.Width * best.Bounds.Height)) best = i;
            return best;
        }

        private bool IsTrayHost(SnapTarget top)
        {
            if (top == null) return false;
            if (!_trayHosts.TryGetValue(top.Handle, out bool tray)) _trayHosts[top.Handle] = tray = PickerItems.IsTrayHost(Native.ClassName(top.Handle));
            return tray;
        }

        /// <summary>
        /// Where UI Automation gives nothing small under the pointer (an app that draws its own controls), the shape the
        /// picture shows there (an icon and its label, a drawn button) becomes the smallest level: one wheel turn in.
        /// </summary>
        private void AddDetected(Point screenPoint, SnapTarget top)
        {
            if (!UseAutomation || _windowMode || Mode == PickerMode.Fixed || top.IsPopup || _chain.Count == 0) return;
            bool remote = IsRemoteView(top);
            if (top.IsOwn && !remote) return;   // (the self-test's stand-in remote view is one of NoCap's own windows)
            var last = _chain[_chain.Count - 1];
            if (last.IsItem || last.IsScreen) return;
            if (!last.IsTopLevel && last.Bounds.Width <= 2 * VisualBlob.Reach && last.Bounds.Height <= 2 * VisualBlob.Reach) return;   // already a small part
            var p = new Point(screenPoint.X - _virtual.X, screenPoint.Y - _virtual.Y);
            if (remote) last = AddPictureParts(screenPoint, top, last);
            if (last.Bounds.Width <= 2 * VisualBlob.Reach && last.Bounds.Height <= 2 * VisualBlob.Reach && !last.IsTopLevel) return;
            var clip = ToClient(last.Bounds);
            Rectangle box;
            if (clip == _blobClip && _blobBox.Contains(p)) box = _blobBox;   // steady: anywhere inside the shape found last keeps it
            else
            {
                try { box = VisualBlob.Find(_frozenSurface, p, clip); }
                catch (Exception ex) { Log.Warn("Shape detection: " + ex.Message); box = Rectangle.Empty; }
                if (!box.IsEmpty) { _blobBox = box; _blobClip = clip; }
            }
            if (box.IsEmpty) return;
            var screenBox = ToScreen(box);
            if (Near(screenBox, last.Bounds) || !Inside(screenBox, last.Bounds)) return;
            _chain.Add(new SnapTarget { Handle = top.Handle, Bounds = screenBox, Title = top.Title, Label = DetectedLabel });
        }

        /// <summary>
        /// Inside a remote view UI Automation sees one picture, so the remote windows, dialogs, panels and buttons under
        /// the pointer are found in it (<see cref="PictureParts"/>), outermost first. Returns the new innermost level.
        /// </summary>
        private SnapTarget AddPictureParts(Point screenPoint, SnapTarget top, SnapTarget last)
        {
            var clip = ToClient(last.Bounds);
            clip.Intersect(new Rectangle(0, 0, _frozenSurface.Width, _frozenSurface.Height));
            if (clip.Width < PictureParts.MinSide * 2 || clip.Height < PictureParts.MinSide * 2) return last;
            if (!_pictureParts.TryGetValue(clip, out var parts))
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                try { parts = PictureParts.From(_frozenSurface, clip); }
                catch (Exception ex) { Log.Warn("Remote parts: " + ex.Message); parts = null; }
                _pictureParts[clip] = parts;
                Log.Info("Remote view " + clip.Width + "x" + clip.Height + ": edges read in " + sw.ElapsedMilliseconds + " ms");
            }
            if (parts == null) return last;
            List<Rectangle> found;
            try { found = parts.At(new Point(screenPoint.X - _virtual.X - clip.X, screenPoint.Y - _virtual.Y - clip.Y)); }
            catch (Exception ex) { Log.Warn("Remote parts: " + ex.Message); return last; }
            foreach (var r in found)
            {
                var screenBox = ToScreen(new Rectangle(r.X + clip.X, r.Y + clip.Y, r.Width, r.Height));
                if (!screenBox.Contains(screenPoint) || Near(screenBox, _chain[_chain.Count - 1].Bounds, PictureParts.Merge)) continue;
                AddNested(_chain, new SnapTarget { Handle = top.Handle, Bounds = screenBox, Title = top.Title, Label = PartLabel, IsFound = true });
            }
            return _chain[_chain.Count - 1];
        }

        internal const string PartLabel = "Remote part (found in the picture)";

        /// <summary>Whether the window shows a remote screen: its program is in the remote-access list (Settings > Hotkeys) or one NoCap knows.</summary>
        internal bool IsRemoteView(SnapTarget top)
        {
            if (top == null) return false;
            if (IsRemoteWindowOverride != null) return IsRemoteWindowOverride(top.Handle);
            if (top.IsOwn) return false;
            if (!_remote.TryGetValue(top.Handle, out bool remote))
            {
                string process = ProcessOf(top.Handle);
                var apps = (System.Windows.Application.Current as NoCapApp)?.Settings?.RemoteApps;
                remote = RemoteKeyHook.IsRemoteApp(process, RemoteKeyHook.DefaultApps) || RemoteKeyHook.IsRemoteApp(process, apps);
                _remote[top.Handle] = remote;
                if (remote) Log.Info("Picker: " + process + " is a remote view; its parts are found in the picture");
            }
            return remote;
        }

        private static string ProcessOf(IntPtr hwnd)
        {
            Native.GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0) return null;
            try { using (var p = System.Diagnostics.Process.GetProcessById((int)pid)) return p.ProcessName; }
            catch { return null; }
        }

        internal const string DetectedLabel = "Item (found in the picture)";

        private void OnProbeDone(IntPtr window, Point screenPoint, List<ElementHit> hits)
        {
            if (hits.Count < 2) return; // nothing finer than the window itself: keep the child-window chain
            try
            {
                if (IsDisposed || !IsHandleCreated) return;
                BeginInvoke(new Action(() => ApplyProbe(window, screenPoint, hits)));
            }
            catch (InvalidOperationException) { } // also covers ObjectDisposedException: the picker closed meanwhile
        }

        /// <summary>The longest run, from the window down, of a chain found earlier whose levels all hold the point.</summary>
        internal static List<ElementHit> DeepestKnown(IList<List<ElementHit>> chains, Point p)
        {
            List<ElementHit> best = null;
            int bestLen = 0;
            if (chains == null) return null;
            for (int c = chains.Count - 1; c >= 0; c--)   // newest first: on a tie the latest answer wins
            {
                var chain = chains[c];
                int n = 0;
                while (n < chain.Count && chain[n].Bounds.Contains(p)) n++;
                if (n > bestLen) { bestLen = n; best = chain; }
            }
            return best == null || bestLen < 2 ? null : best.GetRange(0, bestLen);
        }

        internal void Remember(IntPtr window, List<ElementHit> hits)
        {
            if (hits == null || hits.Count < 2) return;
            if (!_seen.TryGetValue(window, out var list)) _seen[window] = list = new List<List<ElementHit>>();
            if (list.Count >= SeenPerWindow) list.RemoveAt(0);
            list.Add(hits);
        }

        private void ApplyProbe(IntPtr window, Point screenPoint, List<ElementHit> hits)
        {
            if (IsDisposed || _windowMode || Mode == PickerMode.Fixed || MovingPointer) return;
            Remember(window, hits);   // worth keeping even when the pointer has moved on
            // a lookup that ran out of time can stop above a part found before at this very point: keep the deeper one
            var known = _seen.TryGetValue(window, out var seenHere) ? DeepestKnown(seenHere, screenPoint) : null;
            if (known != null && known.Count > hits.Count && Enumerable.Range(0, hits.Count).All(i => known[i].Bounds == hits[i].Bounds)) hits = known;
            if (screenPoint != _chainPoint || ChainTop?.Handle != window) return;
            var before = Hover?.Bounds;
            int count = _chain.Count;
            var keepWalked = _walked;
            _walked = true; // keep the highlighted level if it's still there, otherwise the deepest
            Rebuild(screenPoint, hits, lookUp: false);
            if (!keepWalked) { _walked = false; _chainIndex = DefaultIndex(_chain, _smallestFirst); }
            if (Hover?.Bounds != before || _chain.Count != count) Repaint();
        }

        private void WalkChain(int delta)
        {
            if (_chain.Count == 0) return;
            int i = Math.Max(0, Math.Min(_chain.Count - 1, _chainIndex + delta));
            if (i == _chainIndex) return;
            _chainIndex = i;
            _walked = true;
            Repaint();
        }

        private void UpdateCursor(Point p, bool force = false)
        {
            if (!force && p == _cursor) return;
            _cursor = p;
            if (Mode == PickerMode.Fixed) { _chain = new List<SnapTarget>(); _chainIndex = -1; }
            else if (!MovingPointer) Rebuild(ToScreen(p)); // instant from what's known; the element lookup refines it off the UI thread
            _hoverGrip = EditingPick ? _editGrip : !_dragging && _multi.Count > 0 && !AddKeyHeld()
                ? PickAt(p, out _) : SelectionGrip.None;
            switch (_hoverGrip)
            {
                case SelectionGrip.Move: Cursor = Cursors.SizeAll; break;
                case SelectionGrip.Left:
                case SelectionGrip.Right: Cursor = Cursors.SizeWE; break;
                case SelectionGrip.Top:
                case SelectionGrip.Bottom: Cursor = Cursors.SizeNS; break;
                case SelectionGrip.Left | SelectionGrip.Top:
                case SelectionGrip.Right | SelectionGrip.Bottom: Cursor = Cursors.SizeNWSE; break;
                case SelectionGrip.Right | SelectionGrip.Top:
                case SelectionGrip.Left | SelectionGrip.Bottom: Cursor = Cursors.SizeNESW; break;
                default: Cursor = _pickerCursor; break;
            }
            Repaint();
        }

        private Rectangle FixedRect() => ToClient(CaptureGeometry.ClampFixed(ToScreen(_cursor), FixedSize, _monitors, _virtual));

        private void CycleFixedSize(int delta)
        {
            var sizes = CaptureGeometry.FixedSizes;
            int i = Array.FindIndex(sizes, s => s == FixedSize);
            i = i < 0 ? (delta > 0 ? 0 : sizes.Length - 1) : (i + delta + sizes.Length) % sizes.Length;
            FixedSize = sizes[i];
            Invalidate();
        }

        private Rectangle CurrentRect()
        {
            if (Mode == PickerMode.Fixed) return FixedRect();
            if (_dragging) return Normalize(_dragStart, _cursor);
            if (_hoverGrip != SelectionGrip.None) return Rectangle.Empty;
            var h = Hover;
            return h != null ? ToClient(h.Bounds) : Rectangle.Empty;
        }

        // ---------- painting ----------
        // Each frame invalidates only what moved: the crosshair strips, the selection's outline and the band between
        // its old and new edges, the label and the magnifier. OnPaint rebuilds those rectangles in a back buffer from
        // the frozen and dimmed screens (plain BitBlts), draws the overlay on top, and copies them to the window.

        private const int WM_PAINT = 0x000F;
        private int MagSize => _paint.MagSize;
        private int LabelHeight => _paint.LabelHeight;
        private const int LabelWidth = PickerPaint.LabelWidth;
        /// <summary>The look this picker draws with (for the self-test).</summary>
        internal PickerLook Look => _paint.Look;
        private int ClientW => _virtual.Width;
        private int ClientH => _virtual.Height;

        /// <summary>For the self-test: collects what a frame would repaint instead of invalidating the window.</summary>
        internal List<Rectangle> TestDirty { get; set; }

        /// <summary>For the self-test: when each frame reached the window (Stopwatch ticks) and how many pixels it repainted.</summary>
        internal List<KeyValuePair<long, long>> TestFrames { get; set; }
        /// <summary>For the self-test: ticks spent on mouse moves, composing and copying to the window, and the moves received.</summary>
        internal long TestMoveTicks, TestComposeTicks, TestBlitTicks, TestMovesReceived;
        /// <summary>For the self-test: true waits for WM_PAINT, as 0.1.133 did.</summary>
        internal bool TestWaitForPaint { get; set; }

        /// <summary>
        /// Shows the current state. Windows sends WM_PAINT only when no mouse move is waiting, so with a fast mouse a
        /// frame that waits for it can come many moves late: once a frame is due it's drawn here and now. Moves in
        /// between only note that something changed, which leaves time for the keyboard and timers.
        /// </summary>
        private void Repaint()
        {
            if (TestDirty != null || !IsHandleCreated || _lastFrame == 0 || TestWaitForPaint) { MarkChanges(); return; }
            if (System.Diagnostics.Stopwatch.GetTimestamp() - _lastFrame >= FrameTicks) { MarkChanges(); Update(); return; }
            _late = true;
            Invalidate(new Rectangle(_cursor, new Size(1, 1)));   // a WM_PAINT for when the mouse rests sooner than that
        }

        /// <summary>Invalidates what differs between the frame on screen and the current state.</summary>
        private void MarkChanges()
        {
            _late = false;
            var sel = CurrentRect();
            var active = ActiveBox;
            var now = OverlayRects(sel);
            using (var rgn = new Region(Rectangle.Empty))
            {
                foreach (var r in _drawn) rgn.Union(r);
                foreach (var r in now) rgn.Union(r);
                if (sel != _drawnSel)
                {
                    using (var x = new Region(sel)) { x.Xor(_drawnSel); rgn.Union(x); }
                }
                if (active != _drawnActive)
                {
                    using (var x = new Region(active)) { x.Xor(_drawnActive); rgn.Union(x); }
                }
                _drawn = now;
                _drawnSel = sel;
                _drawnActive = active;
                if (TestDirty != null) using (var m = new Matrix()) TestDirty.AddRange(rgn.GetRegionScans(m).Select(Rectangle.Round));
                else if (IsHandleCreated) Invalidate(rgn);
            }
        }

        /// <summary>Everything the overlay draws this frame, as rectangles (the dimmed or clear screen shows elsewhere).</summary>
        private List<Rectangle> OverlayRects(Rectangle sel)
        {
            var list = new List<Rectangle>();
            if (_paint.Look.ShowCrosshair)
            {
                int c = _paint.CrossReach;   // 1 for the usual 1 px line: a 3 px strip
                list.Add(new Rectangle(0, _cursor.Y - c, ClientW, 2 * c + 1));
                list.Add(new Rectangle(_cursor.X - c, 0, 2 * c + 1, ClientH));
            }
            AddOutlineRects(list, sel);
            var active = ActiveBox;
            if (!active.IsEmpty)
            {
                AddOutlineRects(list, active);
                // The badge and handles can extend outside the selected pixels.
                list.Add(new Rectangle(active.X + 3, active.Y + 3, 110, 24));
                foreach (var grip in MultiSelectionEdit.Grips)
                {
                    var handle = MultiSelectionEdit.Handle(active, grip);
                    if (!handle.IsEmpty) list.Add(handle);
                }
            }
            var labelBox = LabelBox(sel);
            if (_paint.Look.ShowLabel) { var label = LabelRect(labelBox); label.Inflate(2, 2); list.Add(label); }
            if (_magnifier) { var m = MagnifierRect(labelBox); m.Inflate(2, 2); list.Add(m); }
            return list;
        }

        private void AddOutlineRects(List<Rectangle> list, Rectangle box)
        {
            if (box.IsEmpty) return;
            int p = _paint.Reach, s = 2 * p + 1;
            list.Add(new Rectangle(box.Left - p, box.Top - p, box.Width + 2 * p, s));
            list.Add(new Rectangle(box.Left - p, box.Bottom - 1 - p, box.Width + 2 * p, s));
            list.Add(new Rectangle(box.Left - p, box.Top - p, s, box.Height + 2 * p));
            list.Add(new Rectangle(box.Right - 1 - p, box.Top - p, s, box.Height + 2 * p));
        }

        private Rectangle LabelBox(Rectangle hover) => EditingPick ? _editPreview : hover;

        /// <summary>
        /// Where the lens goes: beside the pointer, but outside the capture frame (and clear of its size label) when
        /// the pointer's monitor has room for that; only a frame with no room around it gets the lens on top.
        /// </summary>
        internal Rectangle MagnifierRect(Rectangle sel)
        {
            if (!_magnifier) return Rectangle.Empty;
            Point screenPoint = ToScreen(_cursor);
            var monitor = Rectangle.Intersect(_virtual, CaptureGeometry.MonitorFor(screenPoint, _monitors, _virtual));
            var frame = sel.IsEmpty ? Rectangle.Empty : ToScreen(sel);
            var label = sel.IsEmpty || !_paint.Look.ShowLabel ? Rectangle.Empty : ToScreen(LabelRect(sel));
            return ToClient(CaptureGeometry.PlaceMagnifier(screenPoint, new Size(MagSize, MagSize + PickerPaint.MagInfo),
                monitor.Width > 0 && monitor.Height > 0 ? monitor : _virtual, frame, label));
        }

        private Rectangle LabelRect(Rectangle sel)
        {
            int h = LabelHeight;
            int x = sel.IsEmpty ? _cursor.X + 12 : sel.Left;
            int y = sel.IsEmpty ? _cursor.Y - h - 10 : sel.Top - h - 6;
            if (y < 2) y = sel.IsEmpty ? _cursor.Y + 12 : sel.Top + 6;
            if (!Collecting) return new Rectangle(x, y, LabelWidth, h);

            // Keep the finish hint visible when editing next to a monitor edge or on a narrow display.
            var monitor = ToClient(Rectangle.Intersect(_virtual, CaptureGeometry.MonitorFor(ToScreen(_cursor), _monitors, _virtual)));
            if (monitor.Width < 24 || monitor.Height < h + 8) return new Rectangle(x, y, LabelWidth, h);
            int width = Math.Min(LabelWidth, monitor.Width - 8);
            if (y < monitor.Top + 4) y = sel.IsEmpty ? _cursor.Y + 12 : sel.Bottom + 6;
            return new Rectangle(Math.Max(monitor.Left + 4, Math.Min(x, monitor.Right - 4 - width)),
                Math.Max(monitor.Top + 4, Math.Min(y, monitor.Bottom - 4 - h)), width, h);
        }

        /// <summary>The window's update region as rectangles (null: use the paint's bounding box).</summary>
        private Rectangle[] UpdateRects()
        {
            IntPtr hrgn = CaptureNative.CreateRectRgn(0, 0, 0, 0);
            try
            {
                if (CaptureNative.GetUpdateRgn(Handle, hrgn, false) <= 1) return null; // error or empty
                using (var r = Region.FromHrgn(hrgn))
                using (var m = new Matrix())
                {
                    var scans = r.GetRegionScans(m);
                    return scans.Length == 0 || scans.Length > 200 ? null : scans.Select(Rectangle.Round).ToArray();
                }
            }
            catch (Exception ex) { Log.Warn("Overlay update region unreadable: " + ex.Message); return null; }
            finally { Native.DeleteObject(hrgn); }
        }

        protected override void OnPaintBackground(PaintEventArgs e) { }

        protected override void OnPaint(PaintEventArgs e)
        {
            var rects = _paintRects ?? new[] { e.ClipRectangle };
            _paintRects = null;
            _lastFrame = System.Diagnostics.Stopwatch.GetTimestamp();
            long at = System.Diagnostics.Stopwatch.GetTimestamp();
            Compose(rects);
            long composed = System.Diagnostics.Stopwatch.GetTimestamp();
            TestComposeTicks += composed - at;
            IntPtr hdc = e.Graphics.GetHdc();
            try { foreach (var r in rects) _back.PaintTo(hdc, r); }
            finally { e.Graphics.ReleaseHdc(hdc); }
            TestBlitTicks += System.Diagnostics.Stopwatch.GetTimestamp() - composed;
            TestFrames?.Add(new KeyValuePair<long, long>(System.Diagnostics.Stopwatch.GetTimestamp(), rects.Sum(r => (long)r.Width * r.Height)));
        }

        /// <summary>Draws the given rectangles of the frame into the back buffer.</summary>
        internal void Compose(IList<Rectangle> rects)
        {
            var bounds = new Rectangle(0, 0, _back.Width, _back.Height);
            var sel = CurrentRect();
            var clipRects = new List<Rectangle>(rects.Count);
            foreach (var raw in rects)
            {
                var r = Rectangle.Intersect(raw, bounds);
                if (r.Width <= 0 || r.Height <= 0) continue;
                clipRects.Add(r);
                _back.CopyFrom(_dimSurface, r);
                for (int i = 0; i < _multi.Count; i++)
                    _back.CopyFrom(_frozenSurface, Rectangle.Intersect(i == _activePick ? ActiveBox : _multi[i], r));
                if (!sel.IsEmpty) _back.CopyFrom(_frozenSurface, Rectangle.Intersect(sel, r));
            }
            if (clipRects.Count == 0) return;
            using (var g = Graphics.FromHdc(_back.Dc))
            using (var clip = new Region(Rectangle.Empty))
            {
                foreach (var r in clipRects) clip.Union(r);
                g.Clip = clip;
                DrawOverlay(g, sel);
            }
        }

        private void DrawOverlay(Graphics g, Rectangle sel)
        {
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            for (int i = 0; i < _multi.Count; i++)
            {
                if (i == _activePick) continue;
                var box = _multi[i];
                _paint.DrawOutline(g, box, picked: true);
                _paint.DrawBadge(g, (i + 1).ToString(), box.Location);
            }
            if (!sel.IsEmpty) _paint.DrawOutline(g, sel, showPreviewHandles: !Collecting);
            if (_activePick >= 0)
            {
                var active = ActiveBox;
                _paint.DrawOutline(g, active, picked: true);
                _paint.DrawBadge(g, (_activePick + 1).ToString(), active.Location);
                _paint.DrawEditHandles(g, active);
            }

            g.PixelOffsetMode = PixelOffsetMode.Default;
            _paint.DrawCrosshair(g, _cursor, ClientW, ClientH);

            var labelBox = LabelBox(sel);
            DrawLabel(g, labelBox);
            if (_magnifier) DrawMagnifier(g, labelBox);
        }

        private string LabelFor(Rectangle sel)
        {
            if (Mode == PickerMode.Fixed)
                return $"{FixedSize.Width} × {FixedSize.Height} · click to capture · Tab changes the size · arrows nudge";
            if (EditingPick) return $"{sel.Width} × {sel.Height} · Release to keep the edit · Esc to undo the drag";
            if (sel.IsEmpty)
            {
                if (Collecting) return _multi.Count == 0 ? "Click or drag to add areas · Enter captures" : Mode == PickerMode.Region
                    ? $"{_multi.Count} picked · Enter captures · Ctrl adds{(_multi.Count > 1 ? " · Right-click to arrange" : "")}"
                    : $"{_multi.Count} picked · Enter captures{(_multi.Count > 1 ? " · Right-click to arrange" : " · Drag to edit")}";
                if (!string.IsNullOrEmpty(Prompt)) return Prompt;
                return _windowMode ? "Window mode · Space for elements" : "Drag a region or click what's highlighted · wheel for bigger or smaller parts · Space for windows · Ctrl+click picks several";
            }
            string size = $"{sel.Width} × {sel.Height}";
            if (_dragging) return size;
            var h = Hover;
            string what = h == null ? "" : !string.IsNullOrEmpty(h.Label) ? h.Label : (h.Title ?? "");
            if (h != null && h.IsTopLevel && !string.IsNullOrEmpty(h.Title)) what = "Window: " + h.Title;
            string level = _chain.Count > 1 ? $"  ({_chainIndex + 1}/{_chain.Count})" : "";
            string more = Collecting
                ? _multi.Count > 1 ? " · Right-click to arrange" : _multi.Contains(sel) ? " · Ctrl+click removes" : $" · {_multi.Count} picked, Enter finishes"
                : "";
            return size + (what.Length == 0 ? "" : "  " + Trim(what, 44)) + level + more;
        }

        private void DrawLabel(Graphics g, Rectangle sel) => _paint.DrawLabel(g, LabelRect(sel), LabelFor(sel));

        private static string Trim(string s, int n) => s.Length <= n ? s : s.Substring(0, n - 1) + "…";

        private void DrawMagnifier(Graphics g, Rectangle sel)
        {
            // placed whole on the pointer's monitor, outside the frame where it fits; on a screen too small for it, drawn smaller (CaptureGeometry.PlaceMagnifier)
            var r = MagnifierRect(sel);
            if (r.Width <= 0 || r.Height <= 0) return;
            Color px = _frozenSurface.Pixel(_cursor.X, _cursor.Y);
            string info = $"{_cursor.X + _virtual.X}, {_cursor.Y + _virtual.Y}\n#{px.R:X2}{px.G:X2}{px.B:X2}";
            int fullH = MagSize + PickerPaint.MagInfo;
            if (r.Width == MagSize && r.Height == fullH) { _paint.DrawMagnifier(g, r, _frozen, _cursor, px, info); return; }
            var state = g.Save();
            try
            {
                g.TranslateTransform(r.X, r.Y);
                g.ScaleTransform(r.Width / (float)MagSize, r.Height / (float)fullH);
                _paint.DrawMagnifier(g, new Rectangle(0, 0, MagSize, fullH), _frozen, _cursor, px, info);
            }
            finally { g.Restore(state); }
        }

        // ---------- self-test hooks ----------
        internal IReadOnlyList<SnapTarget> Chain => _chain;
        internal int ChainIndex => _chainIndex;
        internal SnapTarget Highlighted => Hover;
        internal void TestMove(Point client) => UpdatePointer(client);
        internal void TestWheel(int delta) => WalkChain(delta > 0 ? -1 : 1);
        internal void TestClick(Point client) { BeginPointer(client, AddKeyHeld()); EndPointer(client); }
        internal void TestBeginDrag(Point client) => BeginDrag(client);
        /// <summary>A click with Ctrl or Shift held (add: true) or without (add: false), whatever the keyboard says.</summary>
        internal void TestClick(Point client, bool add) { BeginPointer(client, add); EndPointer(client); }
        internal IReadOnlyList<Rectangle> Picked => _multi;
        /// <summary>A drag from a to b (client coordinates) with Ctrl or Shift held (add: true) or without.</summary>
        internal void TestDrag(Point a, Point b, bool add) { BeginPointer(a, add); EndPointer(b); }
        internal void TestPickerKey(Keys key) => OnKeyDown(new KeyEventArgs(key));

        /// <summary>Pointer messages through the live WinForms picker, with an optional held left button.</summary>
        internal void TestPickerMouse(Point p, int message, bool pressed)
        {
            var lp = (IntPtr)((p.Y << 16) | (p.X & 0xFFFF));
            RsSendMessage(Handle, message, pressed ? (IntPtr)1 : IntPtr.Zero, lp);
        }
        internal Rectangle TestPickerLabel => LabelRect(LabelBox(CurrentRect()));

        internal void TestSavePickerFrame(string path)
        {
            var bounds = new Rectangle(0, 0, _back.Width, _back.Height);
            Compose(new[] { bounds });
            using (var frame = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppRgb))
            {
                using (var g = Graphics.FromImage(frame))
                {
                    var dc = g.GetHdc();
                    try { _back.PaintTo(dc, bounds); }
                    finally { g.ReleaseHdc(dc); }
                }
                frame.Save(path, ImageFormat.Png);
            }
        }

        internal Color BackPixel(int x, int y) => _back.Pixel(x, y);
        internal ElementTree ProbeTree => _probe?.Tree;
        internal Point ChainPoint => _chainPoint;
        internal void TestProbe(IntPtr window, Point screenPoint, List<ElementHit> hits) => ApplyProbe(window, screenPoint, hits);
        internal IReadOnlyList<SnapTarget> DesktopIcons => _desktopIcons;
        internal System.Windows.Controls.ContextMenu TestMenu => _menu;
        /// <summary>The same as a right-button release at the point (client coordinates).</summary>
        internal void TestRightClick(Point client) { UpdateCursor(client); ShowMenu(client); }

        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SendMessageW")] private static extern IntPtr RsSendMessage(IntPtr hWnd, int msg, IntPtr wp, IntPtr lp);

        /// <summary>For the self-test: a right-click as Windows delivers it to this window (down, then up), without real input.</summary>
        internal void TestRightClickMessages(Point client)
        {
            var lp = (IntPtr)((client.Y << 16) | (client.X & 0xFFFF));
            RsSendMessage(Handle, 0x0204 /* WM_RBUTTONDOWN */, (IntPtr)0x0002, lp);
            RsSendMessage(Handle, 0x0205 /* WM_RBUTTONUP */, IntPtr.Zero, lp);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                try { CloseMenu(); } catch (InvalidOperationException) { }
                _escTimer?.Stop(); _escTimer?.Dispose(); _escTimer = null;
                _probe?.Dispose(); _probe = null;
                _frozenSurface.Dispose(); _dimSurface.Dispose(); _back.Dispose();
                _paint.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
