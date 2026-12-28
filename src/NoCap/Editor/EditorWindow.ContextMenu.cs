using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NoCap.Capture;
using NoCap.Library;
using NoCap.Ui;
using Path = System.IO.Path;

namespace NoCap.Editor
{
    /// <summary>
    /// Right-click menus on the canvas (one for a shape, one for the picture), copying and pasting shapes, and the
    /// recent strip: its right-click menu, dragging a capture out, and scrolling it sideways with the wheel, a tilt
    /// wheel or a touchpad.
    /// </summary>
    internal sealed partial class EditorWindow
    {
        internal ContextMenu BuildTabMenu(EditorDocument tab)
        {
            var menu = NcMenu.Create("Editor tab menu");
            if (tab.AnimatedGifPath != null && EditorExtensions.EditGif != null)
            {
                NcMenu.Item(menu, "editgif", "_Edit GIF", async () => await EditAnimation(tab));
                NcMenu.Separator(menu);
            }
            int index = _docs.IndexOf(tab);
            NcMenu.Item(menu, "closetab", "Close _tab", () => CloseTab(_docs.IndexOf(tab)), icon: EditorIcons.Close, enabled: index >= 0);
            NcMenu.Item(menu, "closeother", "Close _other tabs", () => CloseTabs(_docs.Where(d => d != tab)), enabled: _docs.Count > 1);
            NcMenu.Item(menu, "closeall", "Close _all tabs", Close, enabled: _docs.Count > 0);
            NcMenu.Separator(menu);
            NcMenu.Item(menu, "closeleft", "Close tabs to the _left", () => CloseTabs(_docs.Take(_docs.IndexOf(tab))), enabled: index > 0);
            NcMenu.Item(menu, "closeright", "Close tabs to the _right", () => CloseTabs(_docs.Skip(_docs.IndexOf(tab) + 1)), enabled: index >= 0 && index < _docs.Count - 1);
            return menu;
        }

        private void CloseTabs(IEnumerable<EditorDocument> tabs)
        {
            foreach (var tab in tabs.Reverse().ToArray())
            {
                int index = _docs.IndexOf(tab);
                if (index >= 0 && !CloseTab(index)) break;
            }
        }

        private bool _pointerChord;

        private void InitMenusAndRecentScroll()
        {
            _surface.PreviewMouseRightButtonDown += OnCanvasRightPress;
            _surface.MouseRightButtonUp += OnCanvasRightClick;
            _recentScroller.PreviewMouseWheel += OnRecentWheel;
            SourceInitialized += (s, e) =>
            {
                try { HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook(HorizontalWheelHook); }
                catch (Exception ex) { Log.Warn("Tilt wheel hook: " + ex.Message); }
            };
        }

        // ---------- canvas menus ----------

        private void OnCanvasRightPress(object sender, MouseButtonEventArgs e)
        {
            _pointerChord = TryRemoveHeldPointer(e.LeftButton == MouseButtonState.Pressed);
            if (_pointerChord) e.Handled = true;
        }

        private void OnCanvasRightClick(object sender, MouseButtonEventArgs e)
        {
            if (_pointerChord) { _pointerChord = false; e.Handled = true; return; }
            var p = ImagePoint(e);
            var boxMenu = SelectionBoxMenu(p);
            if (boxMenu != null)
            {
                NcMenu.Show(boxMenu, _surface);
                e.Handled = true;
                return;
            }
            if (_mode != DragMode.None) return;
            if (_band != null) { _band = null; DrawSelection(); }
            CommitText();
            if (_tool == Tool.Area && _area != null && _area.Contains(p) && !_selection.Any(a => a.Hit(p)))
            {
                NcMenu.Show(BuildAreaMenu(), _surface);
                e.Handled = true;
                return;
            }
            var hit = _doc.Items.LastOrDefault(i => i.Hit(p));
            if (hit != null && !_selection.Contains(hit)) SetSelection(new[] { hit });
            var m = BuildCanvasMenu(p, hit);
            NcMenu.Show(m, _surface);
            e.Handled = true;
        }

        internal ContextMenu SelectionBoxMenu(Point p)
        {
            if (_tool != Tool.Select || !_band.HasValue) return null;
            bool inside = _band.Value.Contains(p);
            if (_mode == DragMode.Band) OnUp(_surface, null);
            return _band.HasValue && inside ? BuildAreaMenu(_band) : null;
        }

        internal void TestSelectionBox(Point a, Point b, bool release)
        {
            SelectTool(Tool.Select);
            _band = new Rect(a, b);
            _mode = DragMode.Band;
            if (release) OnUp(_surface, null);
        }

        /// <summary>Apps key or Shift+F10: the menu for the selection (or the picture) beside it.</summary>
        private void ShowCanvasMenuFromKeyboard()
        {
            CommitText();
            if (_band is Rect box && SelectionBoxMenu(box.TopLeft) is ContextMenu menu)
            {
                NcMenu.ShowAt(menu, _layer, box);
                return;
            }
            var area = SelectionArea;
            var hit = _selection.LastOrDefault();
            var p = area.IsEmpty ? new Point(ImageRect.Width / 2, ImageRect.Height / 2) : new Point(area.X + area.Width / 2, area.Y + area.Height / 2);
            var m = BuildCanvasMenu(p, hit);
            var r = area.IsEmpty ? new Rect(p, new Size(1, 1)) : area;
            NcMenu.ShowAt(m, _layer, r);
        }

        /// <summary>The selected items' outer box, inside the picture (empty when nothing is selected).</summary>
        internal Rect SelectionArea
        {
            get
            {
                if (_selection.Count == 0) return Rect.Empty;
                var all = Rect.Empty;
                foreach (var a in _selection) all.Union(a.Bounds);
                all.Intersect(ImageRect);
                return all.IsEmpty || all.Width < 1 || all.Height < 1 ? Rect.Empty : all;
            }
        }

        /// <summary>
        /// The menu for a right-click at <paramref name="p"/> (picture pixels): the shape menu when <paramref name="hit"/>
        /// is a shape, otherwise the picture menu. Every item runs a command the toolbar, panel or keyboard already has.
        /// </summary>
        internal ContextMenu BuildCanvasMenu(Point p, Annotation hit)
        {
            if (hit != null)
            {
                var shapeMenu = BuildShapeMenu();
                PathMenu(shapeMenu, hit, p);
                return shapeMenu;
            }
            var m = NcMenu.Create("Picture menu");
            bool selected = _selection.Count > 0;
            var area = SelectionArea;
            NcMenu.Item(m, "paste", "_Paste", () => { if (HasCopiedShapes) PasteShapes(p); else PasteAsTab(); }, "Ctrl+V", EditorIcons.FromClipboard, CanPaste);
            NcMenu.Item(m, "copyimage", "_Copy image", CopyToClipboard, "Ctrl+C", Icons.Copy);
            NcMenu.Item(m, "openclipboard", "_Open image from clipboard", () => PasteAsTab(), null, EditorIcons.FromClipboard, CaptureModes.ClipboardHasImage());
            NcMenu.Separator(m);
            NcMenu.Item(m, "crop", "C_rop to selection", () => Crop(area), null, Icons.Crop, !area.IsEmpty && area.Width >= 4 && area.Height >= 4);
            NcMenu.Item(m, "selectall", "Select _all", SelectAll, "Ctrl+A", Icons.Select, _doc.Items.Count > 0);
            AddMergeItems(m);
            NcMenu.Separator(m);
            NcMenu.Item(m, "undo", "_Undo", Undo, "Ctrl+Z", Icons.Undo, _doc.UndoStack.Count > 0);
            NcMenu.Item(m, "redo", "Re_do", Redo, "Ctrl+Y", Icons.Redo, _doc.RedoStack.Count > 0);
            NcMenu.Separator(m);
            NcMenu.Item(m, "step", "Add _step marker here", () => AddStepMarker(p), null, Icons.Step);
            NcMenu.Item(m, "redact", "_Blur / redact selection", () => RedactArea(area), null, EditorIcons.Redact, !area.IsEmpty);
            var grab = NcMenu.Item(m, "grabtext", selected ? "Grab _text from selection" : "Grab _text from the picture", async () => await GrabTextAsync(true, area.IsEmpty ? (Rect?)null : area), null, EditorIcons.GrabText);
            if (EditorExtensions.GrabText == null) grab.Visibility = Visibility.Collapsed; // no OCR here (Windows 7 and 8.1)
            var guide = NcMenu.Item(m, "guide", "Add to _guide", () => { var a = CaptureFiles.GuideAction; if (a != null) RunSendTo(a); }, null, Icons.Step);
            if (CaptureFiles.GuideAction == null) guide.Visibility = Visibility.Collapsed;
            return m;
        }

        private ContextMenu BuildShapeMenu()
        {
            var m = NcMenu.Create("Shape menu");
            int n = _selection.Count, total = _doc.Items.Count;
            bool any = n > 0;
            bool onTop = any && _doc.Items.Skip(total - n).All(_selection.Contains);
            bool atBottom = any && _doc.Items.Take(n).All(_selection.Contains);
            NcMenu.Item(m, "copy", "_Copy", CopySelection, "Ctrl+C", Icons.Copy, any);
            NcMenu.Item(m, "cut", "Cu_t", CutSelection, "Ctrl+X", null, any);
            NcMenu.Item(m, "duplicate", "D_uplicate", DuplicateSelection, "Ctrl+D", EditorIcons.Duplicate, any);
            NcMenu.Item(m, "delete", "_Delete", DeleteSelection, "Del", EditorIcons.Delete, any);
            NcMenu.Separator(m);
            NcMenu.Item(m, "front", "Bring to _front", BringToFront, "Ctrl+Shift+]", EditorIcons.Front, any && !onTop);
            NcMenu.Item(m, "back", "Send to _back", SendToBack, "Ctrl+Shift+[", EditorIcons.Back, any && !atBottom);
            AddMergeItems(m);
            NcMenu.Separator(m);
            AddRotateItems(m);
            NcMenu.Separator(m);
            NcMenu.Item(m, "style", "Edit _style…", EditStyle, null, EditorIcons.Styles, any);
            bool presetable = any && !_selection.All(a => a.Kind == Tool.Crop || a.Kind == Tool.CutOut);
            NcMenu.Item(m, "preset", "Save as pr_eset…", SaveSelectionAsPreset, null, null, presetable);
            NcMenu.Separator(m);
            NcMenu.Item(m, "openclipboard", "_Open image from clipboard", () => PasteAsTab(), null, EditorIcons.FromClipboard, CaptureModes.ClipboardHasImage());
            return m;
        }

        private void SelectAll()
        {
            if (_tool != Tool.Select) SelectTool(Tool.Select);
            SetSelection(_doc.Items);
        }

        /// <summary>A numbered step (the Step tool's look and next number) at a point.</summary>
        internal Annotation AddStepMarker(Point p)
        {
            var a = NewItem(Tool.Step, p);
            ToolPresets.Current(_settings, Tool.Step).ApplyTo(a);
            a.Shadow = a.Shadow && a.SupportsShadow;
            AddAnnotation(a);
            return a;
        }

        /// <summary>Hides an area with the smart-redact look (blur or pixelate, as in Settings). Returns the item added, or null.</summary>
        internal Annotation RedactArea(Rect area)
        {
            area.Intersect(ImageRect);
            if (area.IsEmpty || area.Width < 1 || area.Height < 1) return null;
            HideAreas(_doc, new List<Rect> { area });
            Flash("Area hidden");
            return _doc.Items.LastOrDefault();
        }

        private static BitmapSource CropPicture(BitmapSource image, Rect area)
        {
            int x = (int)Math.Max(0, Math.Floor(area.X)), y = (int)Math.Max(0, Math.Floor(area.Y));
            int w = (int)Math.Min(image.PixelWidth - x, Math.Ceiling(area.Right) - x), h = (int)Math.Min(image.PixelHeight - y, Math.Ceiling(area.Bottom) - y);
            if (w < 1 || h < 1) return image;
            var c = new CroppedBitmap(image, new Int32Rect(x, y, w, h));
            c.Freeze();
            return c;
        }

        /// <summary>Edit style: the panel on the right already shows the selection's colour, line, fill and font; this brings it into view and focus.</summary>
        internal void EditStyle()
        {
            if (_panelHost == null) return;
            if (_panelHost.Child is ScrollViewer sv) sv.ScrollToTop();
            RefreshProperties();
            Dispatcher.BeginInvoke(new Action(() =>
            {
                var first = FirstFocusable(_props);
                if (first != null) { first.Focus(); Keyboard.Focus(first); }
            }), DispatcherPriority.Input);
            Flash("Change the look in the panel on the right");
        }

        private static IInputElement FirstFocusable(DependencyObject d)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            {
                var c = VisualTreeHelper.GetChild(d, i);
                if (c is Control ctl && ctl.Focusable && ctl.IsEnabled && ctl.IsVisible && !(c is ScrollViewer)) return ctl;
                var deeper = FirstFocusable(c);
                if (deeper != null) return deeper;
            }
            return null;
        }

        /// <summary>One kind selected: save its look as a preset of that tool. A mix: save it as a quick style.</summary>
        private void SaveSelectionAsPreset()
        {
            var kind = PresetKind;
            if (kind != null) PromptSavePreset(kind.Value);
            else PromptSaveStyle();
        }

        // ---------- copying shapes ----------

        [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();

        private static List<Annotation> _copiedShapes;
        private static uint _copiedSeq;
        private static int _pasteCount;

        /// <summary>
        /// Shapes copied in any editor window can be pasted while the clipboard still holds what NoCap put there.
        /// Copying shapes also puts the finished picture on the clipboard, so pasting into another app is unchanged.
        /// </summary>
        internal static bool HasCopiedShapes => _copiedShapes != null && _copiedShapes.Count > 0 && GetClipboardSequenceNumber() == _copiedSeq;

        private bool CanPaste => HasCopiedShapes || CaptureModes.ClipboardHasImage();

        /// <summary>Copy after every change rewrote the clipboard: copied shapes stay pasteable.</summary>
        private static void NoteOwnClipboardWrite()
        {
            if (_copiedShapes != null) _copiedSeq = GetClipboardSequenceNumber();
        }

        public void CopySelection()
        {
            if (_selection.Count == 0) { CopyToClipboard(); return; }
            CommitText();
            var shapes = _doc.Items.Where(_selection.Contains).Select(a => a.Clone()).ToList();
            ++_editorCopyVersion;
            bool ok = ClipboardHelper.TrySetImage(RenderFinal());
            _copiedShapes = shapes;
            _pasteCount = 0;
            _copiedSeq = GetClipboardSequenceNumber();
            Flash(!ok ? "Clipboard busy; the items can still be pasted here" : shapes.Count == 1 ? "Copied 1 item" : "Copied " + shapes.Count + " items");
        }

        public void CutSelection()
        {
            if (_selection.Count == 0) return;
            CopySelection();
            DeleteSelection();
        }

        /// <summary>Pastes copied shapes (one undo step): at <paramref name="at"/> (their top-left corner), or a little below and right of where they were.</summary>
        public List<Annotation> PasteShapes(Point? at)
        {
            if (!HasCopiedShapes) return new List<Annotation>();
            CommitText();
            var copies = _copiedShapes.Select(a => a.Clone()).ToList();
            var bounds = Rect.Empty;
            foreach (var c in copies) bounds.Union(c.Bounds);
            Vector delta;
            if (at != null) delta = at.Value - bounds.TopLeft;
            else { _pasteCount++; delta = new Vector(12 * _pasteCount, 12 * _pasteCount); }
            var moved = bounds; moved.Offset(delta);
            var img = ImageRect;
            double nx = Math.Max(0, Math.Min(moved.X, img.Width - Math.Min(moved.Width, img.Width)));
            double ny = Math.Max(0, Math.Min(moved.Y, img.Height - Math.Min(moved.Height, img.Height)));
            delta += new Vector(nx - moved.X, ny - moved.Y);
            Commit(() =>
            {
                int next = NextStep();
                foreach (var c in copies)
                {
                    c.Offset(delta);
                    if (c.Kind == Tool.Step) c.Number = next++;
                    _doc.Items.Add(c);
                }
            });
            if (_tool != Tool.Select) SelectTool(Tool.Select);
            SetSelection(copies);
            Flash(copies.Count == 1 ? "Pasted 1 item" : "Pasted " + copies.Count + " items");
            return copies;
        }

        // ---------- open files ----------

        /// <summary>The open editor tab showing that file (image or project), or null.</summary>
        internal static EditorDocument FindOpenDocument(string path)
        {
            var app = Application.Current;
            if (app == null || string.IsNullOrEmpty(path)) return null;
            string full;
            try { full = Path.GetFullPath(path); } catch (Exception) { full = path; }
            foreach (var w in app.Windows.OfType<EditorWindow>())
                if (!w._closing)
                    foreach (var d in w._docs)
                        if (d.IsAt(full) || d.IsAt(path)) return d;
            return null;
        }

        /// <summary>A capture was renamed: open tabs follow it.</summary>
        internal static void FileMoved(string from, string to)
        {
            var app = Application.Current;
            if (app == null) return;
            string oldName = Path.GetFileNameWithoutExtension(from);
            foreach (var w in app.Windows.OfType<EditorWindow>())
            {
                bool changed = false;
                foreach (var d in w._docs)
                {
                    bool hit = false;
                    if (string.Equals(d.SavedPath, from, StringComparison.OrdinalIgnoreCase)) { d.SavedPath = to; hit = true; }
                    if (string.Equals(d.ProjectPath, from, StringComparison.OrdinalIgnoreCase)) { d.ProjectPath = to; hit = true; }
                    if (hit && string.Equals(d.Title, oldName, StringComparison.Ordinal)) d.Title = Path.GetFileNameWithoutExtension(to);
                    changed |= hit;
                }
                if (changed) { w.UpdateTitleAndPath(); w.RefreshTabs(); }
                w.RefreshRecent(force: true);
            }
        }

        // ---------- recent strip: menu and drag out ----------

        // A press on a recent capture, and a drag out of it, must not lose its button: the strip reloads itself
        // (Activated, saves, resizes), and v0.1.10 rebuilt it under the pointer, so a press on an inactive editor
        // (coming from Explorer, where the drop goes) lost its button before the drag could start.
        private bool _recentPressed;
        private List<(string Path, BitmapSource Thumb)> _pendingRecent;

        private void WireRecentItem(Button b, string path)
        {
            Point? pressAt = null;
            bool pickPress = false; // this press was a Ctrl/Shift pick: its release must not also click (open) the capture
            b.PreviewMouseLeftButtonDown += (s, e) =>
            {
                if (OnRecentStar(e.OriginalSource as DependencyObject)) { pressAt = null; return; } // the star handles its own click
                pressAt = e.GetPosition(b); _recentPressed = true; pickPress = false;
                var mods = CaptureFiles.HeldModifiers();
                if ((mods & (ModifierKeys.Control | ModifierKeys.Shift)) == 0) return;
                // Ctrl+click adds or takes one off, Shift+click picks a run from the last one clicked; neither opens it
                SelectRecent(path, (mods & ModifierKeys.Control) != 0, (mods & ModifierKeys.Shift) != 0);
                pickPress = true;
                b.Focus();
                b.CaptureMouse(); // keeps the moves coming for a drag; a captured button turns "pressed" as the mouse moves
                e.Handled = true;
            };
            b.PreviewMouseLeftButtonUp += (s, e) =>
            {
                pressAt = null;
                if (OnRecentStar(e.OriginalSource as DependencyObject)) { pickPress = false; RecentReleased(); return; }
                if (pickPress) { pickPress = false; e.Handled = true; if (b.IsMouseCaptured) b.ReleaseMouseCapture(); } // no Click for a pick
                RecentReleased();
            };
            b.LostMouseCapture += (s, e) => { if (!CaptureFiles.IsDragging) { pressAt = null; RecentReleased(); } };
            b.MouseLeave += (s, e) => { if (e.LeftButton != MouseButtonState.Pressed) { pressAt = null; RecentReleased(); } };
            b.PreviewMouseMove += (s, e) =>
            {
                if (pressAt == null) return;
                if (e.LeftButton != MouseButtonState.Pressed) { pressAt = null; RecentReleased(); return; }
                var at = e.GetPosition(b);
                if (Math.Abs(at.X - pressAt.Value.X) < SystemParameters.MinimumHorizontalDragDistance &&
                    Math.Abs(at.Y - pressAt.Value.Y) < SystemParameters.MinimumVerticalDragDistance) return;
                pressAt = null;
                e.Handled = true;
                // a selected thumbnail drags the whole selection, in strip order; any other drags just itself
                var paths = RecentDragPaths(path);
                var dim = RecentButtons.Where(x => paths.Contains(RecentPathOf(x), StringComparer.OrdinalIgnoreCase)).Cast<UIElement>().ToList();
                try { CaptureFiles.StartDrag(b, paths, dim); } // releases the button's capture, so the drop doesn't also open the file
                finally { RecentReleased(); }
            };
            b.MouseRightButtonUp += (s, e) => { ShowRecentMenu(b, path, keyboard: false); e.Handled = true; };
            b.KeyDown += (s, e) =>
            {
                if (e.Key == Key.Apps || ((e.Key == Key.System ? e.SystemKey : e.Key) == Key.F10 && Keyboard.Modifiers == ModifierKeys.Shift)) { ShowRecentMenu(b, path, keyboard: true); e.Handled = true; }
            };
        }

        /// <summary>True while the strip must keep its buttons (a capture is pressed or being dragged out).</summary>
        internal bool RecentHeld => _recentPressed || CaptureFiles.IsDragging;

        private void RecentReleased()
        {
            _recentPressed = false;
            if (_pendingRecent == null || CaptureFiles.IsDragging) return;
            var items = _pendingRecent;
            _pendingRecent = null;
            Dispatcher.BeginInvoke(new Action(() => { if (!_closing && !RecentHeld) ShowRecent(items); }), DispatcherPriority.Background);
        }

        // ---------- recent strip: selecting several ----------

        private readonly HashSet<string> _recentSelected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private string _recentAnchor, _recentClickSeed;
        private EditorDocument _recentClearedDocument;

        /// <summary>The recent captures in the explicit batch, in strip order.</summary>
        internal List<string> RecentSelection => RecentButtons.Select(RecentPathOf).Where(p => p != null && _recentSelected.Contains(p)).ToList();

        internal static string RecentPathOf(Button b)
        {
            var tip = (b?.ToolTip as string ?? "").Split('\n');
            return tip.Length >= 2 ? Path.Combine(tip[1], tip[0]) : null;
        }

        // Collapse rapid clicks before doing any pixel work. Keep only one STA writer
        // active so a slow clipboard cannot finish an older copy after the latest one.
        private int _editorCopyVersion;
        private System.Threading.Tasks.Task _editorWriter = System.Threading.Tasks.Task.CompletedTask;

        private async void QueueEditorCopy(EditorDocument document, bool explicitCopy = false, bool afterChange = false)
        {
            int version = ++_editorCopyVersion;
            uint sequence = GetClipboardSequenceNumber();
            bool writing = !_editorWriter.IsCompleted;
            bool Current() => !_closing && version == _editorCopyVersion && document == _doc;
            try
            {
                if (!explicitCopy) await System.Windows.Threading.Dispatcher.Yield(DispatcherPriority.Background);
                if (!Current()) return;
                await _editorWriter;
                if (!Current() || (!writing && sequence != GetClipboardSequenceNumber())) return;

                // Plain captures already have the finished pixels. Only markup needs WPF composition.
                var image = document.Items.Count == 0 ? document.Image : RenderDocument(document);
                if (!image.IsFrozen) image = (BitmapSource)image.GetAsFrozen();
                var copy = CapturePipeline.StartClipboardCopy(image);
                _editorWriter = copy;
                var result = await copy;
                if (!Current()) return;
                if (result.Copied && afterChange) { AutoCopyCount++; NoteOwnClipboardWrite(); ShowCopiedHint(); }
                else Flash(result.Copied ? "Copied to clipboard" : "Clipboard busy, try again");
            }
            catch (Exception ex)
            {
                if (_editorWriter.IsFaulted) _editorWriter = System.Threading.Tasks.Task.CompletedTask;
                Log.Warn("Recent clipboard copy failed: " + ex.Message);
                if (Current()) Flash("Could not copy image");
            }
        }

        private int _recentOpenVersion;
        private string _pendingRecentPath;
        private readonly System.Threading.SemaphoreSlim _recentLoader = new System.Threading.SemaphoreSlim(1);

        private async void OpenRecentTile(string path)
        {
            ClearRecentSelection();
            uint clipboardAtClick = GetClipboardSequenceNumber();
            bool previousCopy = !_editorWriter.IsCompleted;
            int version = ++_recentOpenVersion;
            ++_editorCopyVersion;
            _autoCopyTimer?.Stop();
            _pendingRecentPath = path;
            ShowRecentSelection();
            var open = _docs.FirstOrDefault(d => d.IsAt(path));
            if (open != null)
            {
                _pendingRecentPath = null;
                if (open != _doc) SwitchTo(open);
                else { CommitText(); ShowRecentSelection(); }
            }
            else
            {
                // Decode, hash and restore history without blocking pointer input. Discard stale loads.
                await _recentLoader.WaitAsync();
                try
                {
                    if (_closing || version != _recentOpenVersion) return;
                    var loaded = await System.Threading.Tasks.Task.Run(() =>
                    {
                        var doc = new EditorDocument { Title = Path.GetFileNameWithoutExtension(path) };
                        if (ProjectFile.IsProject(path))
                        {
                            var data = ProjectFile.Load(path);
                            doc.ProjectPath = path;
                            if (!string.IsNullOrWhiteSpace(data.Title)) doc.Title = data.Title;
                            doc.RestoreHistory(data);
                        }
                        else
                        {
                            doc.Image = LoadImageFile(path);
                            doc.SavedPath = path;
                            RestoreCaptureHistory(doc);
                        }
                        if (!doc.Image.IsFrozen) doc.Image.Freeze();
                        return doc;
                    });
                    if (_closing || version != _recentOpenVersion) return;
                    _pendingRecentPath = null;
                    _docs.Add(loaded);
                    DropUntouchedBlank(loaded);
                    SwitchTo(loaded);
                }
                catch (Exception ex)
                {
                    if (_closing || version != _recentOpenVersion) return;
                    _pendingRecentPath = null;
                    ShowRecentSelection();
                    NcDialog.Error(this, "Couldn't open the file", path, ex);
                    return;
                }
                finally { _recentLoader.Release(); }
            }
            // Opening a tile marks it as the starting point for a batch. Opening a file from
            // elsewhere in the editor must not silently add it to a later copy, drag or Delete.
            if (_doc?.IsAt(path) == true)
            {
                _recentClickSeed = path;
                if (previousCopy || clipboardAtClick == GetClipboardSequenceNumber()) QueueEditorCopy(_doc);
            }
        }

        /// <summary>Ctrl toggles one, Shift picks the run from the last clicked one (Ctrl+Shift adds the run).</summary>
        internal void SelectRecent(string path, bool ctrl, bool shift)
        {
            if (_pendingRecentPath != null)
            {
                _recentAnchor = _pendingRecentPath;
                _recentSelected.Add(_pendingRecentPath);
                _pendingRecentPath = null;
                ++_recentOpenVersion;
            }
            var order = RecentButtons.Select(RecentPathOf).ToList();
            int to = order.FindIndex(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
            if (to < 0) return;
            path = order[to];
            if (_recentSelected.Count == 0 && _recentClickSeed != null && _doc?.IsAt(_recentClickSeed) == true)
            {
                int seed = order.FindIndex(p => string.Equals(p, _recentClickSeed, StringComparison.OrdinalIgnoreCase));
                if (seed >= 0) { _recentAnchor = order[seed]; _recentSelected.Add(_recentAnchor); }
            }
            _recentClickSeed = null; // do not bring back a tile explicitly toggled off later
            int from = _recentAnchor == null ? -1 : order.FindIndex(p => string.Equals(p, _recentAnchor, StringComparison.OrdinalIgnoreCase));
            if (shift && from >= 0)
            {
                if (!ctrl) _recentSelected.Clear();
                for (int i = Math.Min(from, to); i <= Math.Max(from, to); i++) _recentSelected.Add(order[i]);
            }
            else
            {
                if (!_recentSelected.Remove(path)) _recentSelected.Add(path);
                _recentAnchor = path;
            }
            _recentClearedDocument = _recentSelected.Count == 0 ? _doc : null;
            ShowRecentSelection();
            int n = _recentSelected.Count;
            if (n > 1) Flash(n + " captures selected: drag them out together, or right-click for more");
        }

        internal void ClearRecentSelection()
        {
            bool repaint = _recentSelected.Count > 0 || _recentClearedDocument != null;
            _recentAnchor = _recentClickSeed = null;
            _recentClearedDocument = null;
            _recentSelected.Clear();
            if (repaint) ShowRecentSelection();
        }

        private void ShowRecentSelection()
        {
            if (_recentClickSeed != null && _doc?.IsAt(_recentClickSeed) != true) _recentClickSeed = null;
            if (!ReferenceEquals(_recentClearedDocument, _doc)) _recentClearedDocument = null;
            foreach (var b in RecentButtons)
            {
                if (!(b.Content is Border ring)) continue;
                var path = RecentPathOf(b);
                bool on = _recentSelected.Count > 0
                    ? _recentSelected.Contains(path ?? "")
                    : _pendingRecentPath != null
                        ? string.Equals(_pendingRecentPath, path, StringComparison.OrdinalIgnoreCase)
                        : _recentClearedDocument == null && _doc?.IsAt(path) == true;
                if (on) { ring.SetResourceReference(Border.BorderBrushProperty, "Nc.AccentText"); ring.SetResourceReference(Border.BackgroundProperty, "Nc.AccentSoft"); }
                else { ring.BorderBrush = Brushes.Transparent; ring.Background = null; }
                // a thicker ring, so a picked thumbnail reads as picked on any picture and with the pointer on it
                ring.BorderThickness = new Thickness(on ? 3 : 2);
                ring.Padding = new Thickness(on ? 0 : 1);
                System.Windows.Automation.AutomationProperties.SetItemStatus(b, on ? "Selected" : "");
            }
        }

        /// <summary>What a drag or the menu from this thumbnail takes: the selection when it's part of it, otherwise just it.</summary>
        private string[] RecentDragPaths(string path)
        {
            var sel = RecentSelection;
            return sel.Count > 0 && sel.Contains(path, StringComparer.OrdinalIgnoreCase) ? sel.Where(File.Exists).ToArray() : new[] { path };
        }

        /// <summary>The menu for a recent capture (the same one as the library's); on a selected one it covers the whole selection.</summary>
        internal ContextMenu BuildRecentMenu(string path)
        {
            var paths = RecentDragPaths(path);
            if (paths.Length > 1)
                return CaptureFiles.BuildMenu(new CaptureFiles.MenuTarget
                {
                    Paths = paths,
                    Owner = this,
                    Open = () => { foreach (var p in paths) OpenFileWithErrors(p); },
                    Copy = () => Flash(CaptureFiles.Copy(paths) ? "Copied " + paths.Length + " files" : "Clipboard busy, try again"),
                    ShowInFolder = () =>
                    {
                        try { LibraryNative.ShowInFolder(paths[0]); }
                        catch (Exception ex) { NcDialog.Error(this, "Couldn't open the folder", paths[0], ex); }
                    },
                    Rename = null,
                    Favourite = paths.All(IsRecentFavourite),
                    SetFavourite = on => SetRecentFavourite(paths, on),
                    Delete = () => DeleteRecent(paths),
                });
            return CaptureFiles.BuildMenu(new CaptureFiles.MenuTarget
            {
                Paths = new[] { path },
                Owner = this,
                Open = () => OpenFileWithErrors(path),
                Copy = () => Flash(CaptureFiles.Copy(new[] { path }) ? "Copied " + Path.GetFileName(path) : "Clipboard busy, try again"),
                ShowInFolder = () =>
                {
                    try { LibraryNative.ShowInFolder(path); }
                    catch (Exception ex) { NcDialog.Error(this, "Couldn't open the folder", path, ex); }
                },
                Rename = () => PromptRenameRecent(path),
                Favourite = IsRecentFavourite(path),
                SetFavourite = on => SetRecentFavourite(new[] { path }, on),
                Delete = () => DeleteRecent(new[] { path }),
            });
        }

        // A plain Delete belongs to Recents only when an actual thumbnail opener has keyboard focus.
        // In particular, an item action, scrollbar or unrelated editor control must not delete captures.
        private bool HandleRecentDelete(DependencyObject focused, bool isRepeat)
        {
            if (!(focused is Button button) || !RecentButtons.Contains(button)) return false;
            if (!isRepeat)
            {
                var selected = RecentSelection;
                if (selected.Count > 0) DeleteRecent(selected);
                else if (_recentClearedDocument == null)
                {
                    string path = RecentPathOf(button);
                    if (_doc?.IsAt(path) == true) DeleteRecent(new[] { path });
                }
            }
            return true;
        }

        private void DeleteRecent(IList<string> paths)
        {
            if (!CaptureFiles.ConfirmDelete(this, paths)) return;
            bool ok = CaptureFiles.Delete(this, paths, null, out var error);
            _recentSelected.RemoveWhere(path => paths.Contains(path, StringComparer.OrdinalIgnoreCase) && !File.Exists(path));
            ShowRecentSelection();
            RefreshRecent(force: true);
            if (!ok) NcDialog.Show(this, paths.Count == 1 ? "The file wasn't deleted" : "Some files weren't deleted",
                error ?? "Windows didn't delete every file.", null, "OK", null, false, DialogKind.Warning);
        }

        // ---------- recent strip: favourites ----------

        private HashSet<string> _recentFavourites = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        internal bool IsRecentFavourite(string path) => path != null && _recentFavourites.Contains(path);

        /// <summary>Marks or unmarks recent captures as favourites in the library, and redraws their stars.</summary>
        internal void SetRecentFavourite(IEnumerable<string> paths, bool favourite)
        {
            var list = paths.ToList();
            LibraryService.SetFavourite(list, favourite, _settings.EffectiveCaptureFolder);
            foreach (var p in list) { if (favourite) _recentFavourites.Add(p); else _recentFavourites.Remove(p); }
            ShowRecentStars();
            Flash(list.Count == 1 ? (favourite ? "Added to favourites" : "Removed from favourites")
                : (favourite ? "Added " + list.Count + " captures to favourites" : "Removed " + list.Count + " captures from favourites"));
        }

        /// <summary>The library window (or any other index user) changed a favourite: keep the strip's stars in step.</summary>
        private void OnFavouriteChanged(LibraryIndex index, string path, bool favourite)
        {
            if (!ReferenceEquals(index, LibraryService.Index)) return; // a self-test's own index
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_closing) return;
                if (favourite) _recentFavourites.Add(path); else _recentFavourites.Remove(path);
                ShowRecentStars();
            }));
        }

        /// <summary>
        /// The star in a recent thumbnail's corner: filled for a favourite, an outline while the pointer is over the
        /// thumbnail. A click on it marks or unmarks just that capture and never opens, picks or drags it.
        /// </summary>
        private Border RecentStar(string path)
        {
            var glyph = new TextBlock { FontSize = 12, LineHeight = 12 };
            var host = new Border
            {
                Child = glyph, Padding = new Thickness(3, 0, 3, 1), Margin = new Thickness(0, 2, 2, 0), CornerRadius = new CornerRadius(3),
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Cursor = Cursors.Arrow, Tag = path,
            };
            System.Windows.Automation.AutomationProperties.SetName(host, "Favourite " + Path.GetFileName(path));
            host.MouseEnter += (s, e) => UpdateRecentStar(host);
            host.MouseLeave += (s, e) => UpdateRecentStar(host);
            host.PreviewMouseLeftButtonDown += (s, e) =>
            {
                e.Handled = true; // the button never sees the press: no open, no pick, no drag (WireRecentItem skips it too)
                SetRecentFavourite(new[] { path }, !IsRecentFavourite(path));
            };
            host.PreviewMouseLeftButtonUp += (s, e) => e.Handled = true;
            UpdateRecentStar(host);
            return host;
        }

        private static bool OnRecentStar(DependencyObject d)
        {
            for (; d != null; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            {
                if (d is Button) return false;
                if (d is Border b && b.Tag is string && b.Parent is Grid) return true;
            }
            return false;
        }

        private void UpdateRecentStar(Border host)
        {
            string path = host.Tag as string;
            bool fav = IsRecentFavourite(path);
            var button = (host.Parent as FrameworkElement)?.Parent is Border ring ? ring.Parent as Button : null;
            bool show = fav || host.IsMouseOver || (button != null && button.IsMouseOver);
            host.Visibility = show ? Visibility.Visible : Visibility.Hidden;
            var glyph = (TextBlock)host.Child;
            glyph.Text = fav ? "★" : "☆";
            glyph.SetResourceReference(TextBlock.ForegroundProperty, fav ? "Nc.Warning" : "Nc.Text");
            host.SetResourceReference(Border.BackgroundProperty, host.IsMouseOver ? "Nc.Hover" : "Nc.Panel");
            host.ToolTip = fav ? "Remove from favourites" : "Add to favourites";
            System.Windows.Automation.AutomationProperties.SetItemStatus(host, fav ? "Favourite" : "");
        }

        private void ShowRecentStars()
        {
            foreach (var star in RecentStars) UpdateRecentStar(star);
        }

        /// <summary>The stars in the recent strip, in strip order (the self-test clicks them).</summary>
        internal List<Border> RecentStars => RecentButtons
            .Select(b => ((b.Content as Border)?.Child as Grid)?.Children.OfType<Border>().FirstOrDefault())
            .Where(x => x != null).ToList();

        internal static bool RecentStarShown(Border star) => star.Visibility == Visibility.Visible;

        private void ShowRecentMenu(Button b, string path, bool keyboard)
        {
            var m = BuildRecentMenu(path);
            if (keyboard) NcMenu.ShowAt(m, b, new Rect(0, 0, b.ActualWidth, b.ActualHeight));
            else NcMenu.Show(m, b);
        }

        private void PromptRenameRecent(string path)
        {
            if (!File.Exists(path)) { RefreshRecent(force: true); return; }
            var d = new OptionsDialog(this, "Rename capture", "Rename", "The file stays in " + Path.GetDirectoryName(path) + ".");
            var name = d.AddText("Name", Path.GetFileNameWithoutExtension(path), 240);
            string error = null, moved = path;
            d.Validate = () =>
            {
                error = CaptureFiles.Rename(path, name.Text, _settings.EffectiveCaptureFolder, null, out moved);
                if (error == null) return true;
                name.SetResourceReference(Control.BorderBrushProperty, "Nc.Danger");
                name.ToolTip = error;
                Flash(error);
                return false;
            };
            if (d.ShowDialog() == true) { Flash("Renamed to " + Path.GetFileName(moved)); RefreshRecent(force: true); }
        }

        // ---------- recent strip: sideways scrolling ----------

        private const int WM_MOUSEHWHEEL = 0x020E;
        private DispatcherTimer _recentScrollTimer;
        private double _recentTarget, _recentPos;

        /// <summary>About one thumbnail: the average width of the recent buttons with their gap.</summary>
        internal double RecentStep
        {
            get
            {
                var buttons = _recentPanel.Children.OfType<Grid>().Where(tile => tile.ActualWidth > 0).ToList();
                return buttons.Count > 0 ? buttons.Average(b => b.ActualWidth + b.Margin.Left + b.Margin.Right) : ThumbHeight * 1.6 + 12;
            }
        }

        internal double RecentOffset => _recentScroller.HorizontalOffset;
        internal double RecentScrollTarget => _recentScrollTimer != null && _recentScrollTimer.IsEnabled ? _recentTarget : _recentScroller.HorizontalOffset;
        internal ScrollViewer RecentScroller => _recentScroller;
        internal void ReloadRecent() => RefreshRecent(force: true);
        internal List<Button> RecentButtons => _recentPanel.Children.OfType<Grid>().Select(tile => (Button)tile.Children[0]).ToList();
        internal List<Button> RecentDeleteButtons => _recentPanel.Children.OfType<Grid>().Select(tile => (Button)tile.Children[1]).ToList();
        internal bool RecentScrolling => _recentScrollTimer != null && _recentScrollTimer.IsEnabled;

        /// <summary>The wheel over the strip scrolls it sideways (down = right, toward older captures) and never zooms the picture.</summary>
        private void OnRecentWheel(object sender, MouseWheelEventArgs e)
        {
            e.Handled = true;
            ScrollRecentBy(-e.Delta / 120.0 * RecentStep);
        }

        /// <summary>Tilt wheels and touchpad sideways swipes (WM_MOUSEHWHEEL) over the strip: right = toward older captures.</summary>
        private IntPtr HorizontalWheelHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg != WM_MOUSEHWHEEL || _recentScroller == null || !_recentScroller.IsVisible) return IntPtr.Zero;
            long l = lParam.ToInt64(), w = wParam.ToInt64();
            var screen = new Point((short)(l & 0xFFFF), (short)((l >> 16) & 0xFFFF));
            Point local;
            try { local = _recentScroller.PointFromScreen(screen); }
            catch (InvalidOperationException) { return IntPtr.Zero; }
            if (local.X < 0 || local.Y < 0 || local.X > _recentScroller.ActualWidth || local.Y > _recentScroller.ActualHeight) return IntPtr.Zero;
            int delta = (short)((w >> 16) & 0xFFFF);
            ScrollRecentBy(delta / 120.0 * RecentStep);
            handled = true;
            return IntPtr.Zero;
        }

        /// <summary>Scrolls the strip by that many DIPs, eased over a few frames; quick notches add up.</summary>
        internal void ScrollRecentBy(double pixels)
        {
            if (_recentScroller == null || double.IsNaN(pixels) || Math.Abs(pixels) < 0.01) return;
            bool running = _recentScrollTimer != null && _recentScrollTimer.IsEnabled;
            if (!running) _recentPos = _recentScroller.HorizontalOffset;
            double from = running ? _recentTarget : _recentScroller.HorizontalOffset;
            _recentTarget = Math.Max(0, Math.Min(_recentScroller.ScrollableWidth, from + pixels));
            if (_recentScrollTimer == null)
            {
                _recentScrollTimer = new DispatcherTimer(DispatcherPriority.Render, Dispatcher) { Interval = TimeSpan.FromMilliseconds(15) };
                _recentScrollTimer.Tick += (s, e) =>
                {
                    double diff = _recentTarget - _recentPos;
                    if (Math.Abs(diff) < 0.75 || _closing) { _recentPos = _recentTarget; _recentScrollTimer.Stop(); }
                    else _recentPos += diff * 0.3;
                    _recentScroller.ScrollToHorizontalOffset(_recentPos);
                };
            }
            if (!_recentScrollTimer.IsEnabled) _recentScrollTimer.Start();
        }
    }
}
