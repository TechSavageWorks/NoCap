using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using NoCap.Themes;
using NoCap.Ui;

namespace NoCap.Editor
{
    /// <summary>
    /// Customise the editor toolbar by drag and drop: drag buttons to reorder them or move them between the toolbar's
    /// left and right sides, drag from Available onto the toolbar to add one, drag off the toolbar to remove one, and
    /// drag in dividers to start new groups. Every change shows in open editors at once and is saved. Keyboard: arrows
    /// pick, Ctrl+arrows move, Delete removes, Enter adds.
    /// </summary>
    internal sealed class ToolbarCustomizer : Window
    {
        internal enum Zone { Left, Right, Available }

        private const string DragFormat = "NoCap.ToolbarChip";

        private readonly AppSettings _settings;
        private readonly Action _save;
        private List<string> _left, _right;
        private readonly Dictionary<Zone, WrapPanel> _panels = new Dictionary<Zone, WrapPanel>();
        private readonly Dictionary<Zone, Border> _zones = new Dictionary<Zone, Border>();
        private readonly TextBlock _hint = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0), MinHeight = 18 };
        private readonly Button _moveLeft, _moveRight, _addRemove, _pin, _addDivider, _reset;
        private readonly Rectangle _marker = new Rectangle { Width = 3, Height = 30, RadiusX = 1.5, RadiusY = 1.5, Margin = new Thickness(1, 3, 1, 3), IsHitTestVisible = false };
        private (Zone Zone, int Index)? _selected;
        private Point _downAt;
        private Border _downChip;

        public ToolbarCustomizer(AppSettings settings, Action save, Window owner)
        {
            _settings = settings;
            _save = save;
            ToolbarLayout.AddNewButtons(settings);
            (_left, _right) = ToolbarLayout.Normalize(settings.EditorToolbarLeft, settings.EditorToolbarRight);

            Title = "Customize the editor toolbar";
            Style = (Style)Application.Current.Resources["NcWindow"];
            Icon = AppIcons.EditorIcon;
            Width = 720; Height = 560; MinWidth = 480; MinHeight = 420;
            ShowInTaskbar = false;
            if (owner != null && owner.IsVisible) { Owner = owner; WindowStartupLocation = WindowStartupLocation.CenterOwner; }
            else WindowStartupLocation = WindowStartupLocation.CenterScreen;
            _marker.SetResourceReference(Shape.FillProperty, "Nc.Accent");

            var root = new DockPanel { Margin = new Thickness(20) };
            var head = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
            head.Children.Add(new TextBlock { Text = "Customize the toolbar", Style = (Style)Application.Current.Resources["Nc.Heading"] });
            head.Children.Add(Muted("Drag buttons to change their order or side. Drag one from Available onto the toolbar to add it, or drag it back to take it off. Use Add divider (or drag a Divider in) to start a new group. Pin a button to keep it on the toolbar for good, even when the window is narrow. Changes show in the editor straight away."));
            DockPanel.SetDock(head, Dock.Top);
            root.Children.Add(head);

            var footer = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
            DockPanel.SetDock(footer, Dock.Bottom);
            _reset = new Button { Content = "Reset to default", ToolTip = "Put every button back where NoCap had it" };
            _reset.Click += (s, e) => Reset();
            DockPanel.SetDock(_reset, Dock.Left);
            footer.Children.Add(_reset);
            var done = new Button { Content = "Done", Style = (Style)Application.Current.Resources["Nc.Primary"], MinWidth = 90, IsDefault = true, IsCancel = true, HorizontalAlignment = HorizontalAlignment.Right };
            done.Click += (s, e) => Close();
            footer.Children.Add(done);
            root.Children.Add(footer);

            var actions = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
            _moveLeft = new Button { Content = Icons.WithText("M10,3.5 L5.5,8 L10,12.5", "Move left"), Margin = new Thickness(0, 0, 6, 0), ToolTip = "Ctrl+Left" };
            _moveLeft.Click += (s, e) => Nudge(-1);
            _moveRight = new Button { Content = Icons.WithText("M6,3.5 L10.5,8 L6,12.5", "Move right"), Margin = new Thickness(0, 0, 6, 0), ToolTip = "Ctrl+Right" };
            _moveRight.Click += (s, e) => Nudge(1);
            _addRemove = new Button { Content = "Remove", Margin = new Thickness(0, 0, 6, 0) };
            _addRemove.Click += (s, e) => AddOrRemoveSelected();
            _pin = new Button { Margin = new Thickness(0, 0, 6, 0), ToolTip = "A pinned button always stays on the toolbar: it can't be taken off by mistake and never moves to More when the window is narrow (P)" };
            _pin.Click += (s, e) => TogglePinSelected();
            _addDivider = new Button { Content = Icons.WithText("M8,2 L8,14 M4.5,8 L2,8 M14,8 L11.5,8", "Add divider"), Margin = new Thickness(0, 0, 6, 0), ToolTip = "Adds a divider after the selected button (or near the end of the left side). Then drag it where you want it." };
            _addDivider.Click += (s, e) => AddDivider();
            System.Windows.Automation.AutomationProperties.SetName(_addDivider, "Add divider");
            actions.Children.Add(_moveLeft); actions.Children.Add(_moveRight); actions.Children.Add(_addRemove); actions.Children.Add(_pin); actions.Children.Add(_addDivider);
            var below = new StackPanel();
            below.Children.Add(actions);
            below.Children.Add(_hint);
            DockPanel.SetDock(below, Dock.Bottom);
            root.Children.Add(below);

            var body = new StackPanel();
            body.Children.Add(Section("Toolbar, left side", Zone.Left, "Drawing tools usually live here. Each group gets a line after it."));
            body.Children.Add(Section("Toolbar, right side", Zone.Right, "Sits at the right end of the toolbar. Save and pinned buttons always stay."));
            body.Children.Add(Section("Available", Zone.Available, "Not on the toolbar. Their keyboard shortcuts still work."));
            root.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false });

            Content = root;
            SourceInitialized += (s, e) => ThemeManager.ApplyTitleBar(this);
            PreviewKeyDown += OnKey;
            Render();
        }

        // ---------- test hooks ----------

        internal IReadOnlyList<string> LeftSide => _left;
        internal IReadOnlyList<string> RightSide => _right;
        internal List<string> Available => AvailableIds();
        internal WrapPanel PanelOf(Zone z) => _panels[z];
        internal string HintText => _hint.Text;

        // ---------- layout of the window ----------

        private static TextBlock Muted(string text)
        {
            var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
            t.SetResourceReference(TextBlock.ForegroundProperty, "Nc.TextMuted");
            return t;
        }

        private UIElement Section(string title, Zone zone, string note)
        {
            var sp = new StackPanel { Margin = new Thickness(0, 8, 0, 4) };
            var t = new TextBlock { Text = title, FontWeight = FontWeights.SemiBold };
            t.SetResourceReference(TextBlock.ForegroundProperty, "Nc.Text");
            sp.Children.Add(t);
            sp.Children.Add(Muted(note));
            var panel = new WrapPanel { MinHeight = 40 };
            var box = new Border
            {
                Child = panel, Padding = new Thickness(6), Margin = new Thickness(0, 6, 0, 0), CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1), AllowDrop = true, MinHeight = 52,
            };
            box.SetResourceReference(Border.BackgroundProperty, zone == Zone.Available ? "Nc.Ground" : "Nc.Panel");
            box.SetResourceReference(Border.BorderBrushProperty, "Nc.Line");
            box.DragEnter += (s, e) => OnDragOver(zone, e);
            box.DragOver += (s, e) => OnDragOver(zone, e);
            box.DragLeave += (s, e) => { HideMarker(); box.SetResourceReference(Border.BorderBrushProperty, "Nc.Line"); };
            box.Drop += (s, e) => OnDrop(zone, e);
            _panels[zone] = panel;
            _zones[zone] = box;
            sp.Children.Add(box);
            return sp;
        }

        private List<string> List(Zone z) => z == Zone.Left ? _left : z == Zone.Right ? _right : null;

        /// <summary>The Available list: every unused button, then a Divider you can always drag in.</summary>
        private List<string> AvailableIds()
        {
            var a = ToolbarLayout.Unused(_left, _right);
            a.Add(ToolbarLayout.Divider);
            return a;
        }

        private void Render()
        {
            foreach (var zone in new[] { Zone.Left, Zone.Right, Zone.Available })
            {
                var panel = _panels[zone];
                panel.Children.Clear();
                var ids = zone == Zone.Available ? AvailableIds() : List(zone);
                for (int i = 0; i < ids.Count; i++) panel.Children.Add(Chip(ids[i], zone, i));
                if (ids.Count == 0 && zone != Zone.Available) panel.Children.Add(Muted("Drop buttons here"));
            }
            UpdateActions();
        }

        private Border Chip(string id, Zone zone, int index)
        {
            bool divider = id == ToolbarLayout.Divider;
            var info = divider ? null : ToolbarLayout.Find(id);
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            if (divider)
            {
                var bar = new Rectangle { Width = 2, Height = 16, Margin = new Thickness(2, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
                bar.SetResourceReference(Shape.FillProperty, "Nc.TextMuted");
                sp.Children.Add(bar);
            }
            else if (info.Icon != null) sp.Children.Add(new ContentControl { Content = Icons.Make(info.Icon), Margin = new Thickness(0, 0, 6, 0), Focusable = false, VerticalAlignment = VerticalAlignment.Center });
            var label = new TextBlock { Text = divider ? "Divider" : info.Label, VerticalAlignment = VerticalAlignment.Center };
            label.SetResourceReference(TextBlock.ForegroundProperty, "Nc.Text");
            sp.Children.Add(label);
            bool userPinned = info != null && zone != Zone.Available && ToolbarLayout.IsUserPinned(_settings, id);
            if (userPinned)
            {
                var pin = new ContentControl { Content = Icons.Make(EditorWindow.PinIcon, 13), Margin = new Thickness(6, 0, 0, 0), Focusable = false, VerticalAlignment = VerticalAlignment.Center };
                sp.Children.Add(pin);
                var pinText = new TextBlock { Text = " pinned", FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
                pinText.SetResourceReference(TextBlock.ForegroundProperty, "Nc.TextMuted");
                sp.Children.Add(pinText);
            }
            if (info != null && info.Locked)
            {
                var lockText = new TextBlock { Text = " (always shown)", FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
                lockText.SetResourceReference(TextBlock.ForegroundProperty, "Nc.TextMuted");
                sp.Children.Add(lockText);
            }
            bool selected = _selected.HasValue && _selected.Value.Zone == zone && _selected.Value.Index == index;
            var chip = new Border
            {
                Child = sp, Padding = new Thickness(8, 5, 10, 5), Margin = new Thickness(3), CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(selected ? 2 : 1), Cursor = Cursors.SizeAll, Focusable = true, Tag = (zone, index, id),
                ToolTip = divider ? (zone == Zone.Available ? "Drag onto the toolbar to start a new group" : "Drag off the toolbar to remove") :
                          zone == Zone.Available ? "Drag onto the toolbar, or double-click to add it" : info.Locked ? "Drag to move it" :
                          userPinned ? "Pinned: drag to move it. Unpin it to take it off" : "Drag to move it, or double-click to take it off",
            };
            chip.SetResourceReference(Border.BackgroundProperty, selected ? "Nc.AccentSoft" : "Nc.Raised");
            chip.SetResourceReference(Border.BorderBrushProperty, selected ? "Nc.Accent" : "Nc.Line");
            System.Windows.Automation.AutomationProperties.SetName(chip, (divider ? "Divider" : info.Label) + (userPinned ? ", pinned" : "") + (zone == Zone.Available ? ", available" : zone == Zone.Left ? ", toolbar left side" : ", toolbar right side"));
            chip.MouseEnter += (s, e) => { if (!IsSelected(chip)) chip.SetResourceReference(Border.BackgroundProperty, "Nc.Hover"); };
            chip.MouseLeave += (s, e) => { if (!IsSelected(chip)) chip.SetResourceReference(Border.BackgroundProperty, "Nc.Raised"); };
            chip.MouseLeftButtonDown += (s, e) =>
            {
                Select(zone, index, focus: true);
                if (e.ClickCount == 2) { AddOrRemoveSelected(); e.Handled = true; return; }
                _downAt = e.GetPosition(this);
                _downChip = chip;
                e.Handled = true;
            };
            chip.MouseMove += (s, e) =>
            {
                if (_downChip != chip || e.LeftButton != MouseButtonState.Pressed) return;
                var p = e.GetPosition(this);
                if (Math.Abs(p.X - _downAt.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(p.Y - _downAt.Y) < SystemParameters.MinimumVerticalDragDistance) return;
                _downChip = null;
                chip.Opacity = 0.45;
                try { DragDrop.DoDragDrop(chip, new DataObject(DragFormat, new DragPayload { Zone = zone, Index = index, Id = id }), DragDropEffects.Move); }
                finally { chip.Opacity = 1; HideMarker(); foreach (var z in _zones.Values) z.SetResourceReference(Border.BorderBrushProperty, "Nc.Line"); }
            };
            chip.MouseLeftButtonUp += (s, e) => _downChip = null;
            chip.GotKeyboardFocus += (s, e) => { if (!IsSelected(chip)) Select(zone, index, focus: false); };
            return chip;
        }

        private bool IsSelected(Border chip) =>
            _selected.HasValue && chip.Tag is ValueTuple<Zone, int, string> t && t.Item1 == _selected.Value.Zone && t.Item2 == _selected.Value.Index;

        internal sealed class DragPayload { public Zone Zone; public int Index; public string Id; }

        // ---------- drag and drop ----------

        private void OnDragOver(Zone zone, DragEventArgs e)
        {
            e.Handled = true;
            if (!(e.Data.GetData(DragFormat) is DragPayload p)) { e.Effects = DragDropEffects.None; return; }
            string refusal = Refusal(p, zone, _settings);
            if (refusal != null) { e.Effects = DragDropEffects.None; HideMarker(); _hint.Text = refusal; return; }
            e.Effects = DragDropEffects.Move;
            _zones[zone].SetResourceReference(Border.BorderBrushProperty, "Nc.Accent");
            if (zone == Zone.Available) { HideMarker(); _hint.Text = p.Id == ToolbarLayout.Divider ? "Drop to remove this divider." : "Drop to take it off the toolbar."; return; }
            ShowMarker(zone, InsertIndexAt(zone, e.GetPosition(_panels[zone])));
            _hint.Text = "";
        }

        private void OnDrop(Zone zone, DragEventArgs e)
        {
            e.Handled = true;
            HideMarker();
            _zones[zone].SetResourceReference(Border.BorderBrushProperty, "Nc.Line");
            if (!(e.Data.GetData(DragFormat) is DragPayload p)) return;
            int at = zone == Zone.Available ? 0 : InsertIndexAt(zone, e.GetPosition(_panels[zone]));
            MoveChip(p.Zone, p.Index, zone, at);
        }

        /// <summary>Why a drop isn't allowed there, or null.</summary>
        private static string Refusal(DragPayload p, Zone target, AppSettings settings) =>
            target == Zone.Available && p.Zone != Zone.Available ? KeepReason(p.Id, settings) : null;

        /// <summary>Why a button can't be taken off the toolbar (Save, or one the user pinned), or null.</summary>
        private static string KeepReason(string id, AppSettings settings)
        {
            var info = ToolbarLayout.Find(id);
            if (info == null) return null;
            if (info.Locked) return info.Label + " always stays on the toolbar.";
            if (ToolbarLayout.IsUserPinned(settings, id)) return info.Label + " is pinned, so it always stays on the toolbar. Unpin it first to take it off.";
            return null;
        }

        /// <summary>
        /// Where a drop at this point (in the zone's panel) would land: before the first chip whose centre is after the
        /// point on the same row, or on a later row.
        /// </summary>
        internal int InsertIndexAt(Zone zone, Point p)
        {
            var chips = _panels[zone].Children.OfType<Border>().ToList();
            for (int i = 0; i < chips.Count; i++)
            {
                var c = chips[i];
                var topLeft = c.TranslatePoint(new Point(0, 0), _panels[zone]);
                var r = new Rect(topLeft, new Size(c.ActualWidth, c.ActualHeight));
                double rowBottom = r.Bottom + c.Margin.Bottom;
                if (p.Y < r.Top - c.Margin.Top) return i;            // the point is on an earlier row
                if (p.Y <= rowBottom && p.X < r.Left + r.Width / 2) return i;
            }
            return chips.Count;
        }

        private void ShowMarker(Zone zone, int index)
        {
            HideMarker();
            var panel = _panels[zone];
            int chipCount = panel.Children.OfType<Border>().Count();
            // the panel may also hold the "Drop buttons here" note, which goes away while dropping
            foreach (var note in panel.Children.OfType<TextBlock>().ToList()) note.Visibility = Visibility.Collapsed;
            int visualIndex = 0, seen = 0;
            for (; visualIndex < panel.Children.Count && seen < index; visualIndex++) if (panel.Children[visualIndex] is Border) seen++;
            panel.Children.Insert(Math.Min(visualIndex, panel.Children.Count), _marker);
        }

        private void HideMarker()
        {
            if (_marker.Parent is Panel p) p.Children.Remove(_marker);
            foreach (var panel in _panels.Values) foreach (var note in panel.Children.OfType<TextBlock>()) note.Visibility = Visibility.Visible;
        }

        /// <summary>
        /// The one place a move happens, for drag and drop, double-click and the keyboard. From Available: adds the
        /// item (a new divider for Divider). To Available: takes it off. Otherwise moves it. Returns false when refused.
        /// </summary>
        internal bool MoveChip(Zone from, int fromIndex, Zone to, int toIndex)
        {
            if (from == Zone.Available)
            {
                if (to == Zone.Available) return false;
                var avail = AvailableIds();
                if (fromIndex < 0 || fromIndex >= avail.Count) return false;
                var target = List(to);
                toIndex = Math.Max(0, Math.Min(target.Count, toIndex));
                target.Insert(toIndex, avail[fromIndex]);
                Commit(to, toIndex);
                return true;
            }
            var source = List(from);
            if (fromIndex < 0 || fromIndex >= source.Count) return false;
            string id = source[fromIndex];
            if (to == Zone.Available)
            {
                string keep = KeepReason(id, _settings);
                if (keep != null) { _hint.Text = keep; return false; }
                source.RemoveAt(fromIndex);
                int availIndex = AvailableIds().IndexOf(id);
                Commit(Zone.Available, id == ToolbarLayout.Divider ? (int?)null : availIndex);
                return true;
            }
            int landed = ToolbarLayout.Move(source, fromIndex, List(to), toIndex);
            Commit(to, landed);
            return true;
        }

        /// <summary>Cleans the layout, saves it (nothing stored while it's the built-in one), updates every editor and redraws.</summary>
        private void Commit(Zone selectZone, int? selectIndex)
        {
            string selectedId = null;
            if (selectIndex.HasValue)
            {
                var ids = selectZone == Zone.Available ? AvailableIds() : List(selectZone);
                if (selectIndex.Value >= 0 && selectIndex.Value < ids.Count) selectedId = ids[selectIndex.Value];
            }
            (_left, _right) = ToolbarLayout.Normalize(_left, _right);
            ToolbarLayout.CleanPins(_settings, _left, _right);
            bool isDefault = ToolbarLayout.IsDefault(_left, _right);
            _settings.EditorToolbarLeft = isDefault ? null : _left.ToList();
            _settings.EditorToolbarRight = isDefault ? null : _right.ToList();
            _settings.EditorToolbarKnown = isDefault ? null : ToolbarLayout.AllIds(); // what's left off now was taken off on purpose
            _save?.Invoke();
            EditorWindow.ApplyToolbarLayoutEverywhere();
            _selected = null;
            if (selectedId != null && selectedId != ToolbarLayout.Divider)
            {
                foreach (var z in new[] { Zone.Left, Zone.Right, Zone.Available })
                {
                    var ids = z == Zone.Available ? AvailableIds() : List(z);
                    int i = ids.IndexOf(selectedId);
                    if (i >= 0) { _selected = (z, i); break; }
                }
            }
            else if (selectIndex.HasValue && selectZone != Zone.Available)
            {
                var ids = List(selectZone);
                if (ids.Count > 0) _selected = (selectZone, Math.Min(selectIndex.Value, ids.Count - 1));
            }
            Render();
            FocusSelected();
        }

        /// <summary>
        /// Puts a new divider on the toolbar and selects it, so it can be dragged or moved with Move left and Move right.
        /// It goes after <paramref name="afterId"/> when given (the button the toolbar was right-clicked on), else after the selected button,
        /// else before the last button on the left side. Returns false when there's nowhere left for one.
        /// </summary>
        internal bool AddDivider(string afterId = null)
        {
            Zone z = Zone.Left;
            int desired = _left.Count - 1;
            if (afterId != null && _left.IndexOf(afterId) >= 0) desired = _left.IndexOf(afterId) + 1;
            else if (afterId != null && _right.IndexOf(afterId) >= 0) { z = Zone.Right; desired = _right.IndexOf(afterId) + 1; }
            else if (afterId == null && _selected.HasValue && _selected.Value.Zone != Zone.Available) { z = _selected.Value.Zone; desired = _selected.Value.Index + 1; }
            var list = List(z);
            int at = ToolbarLayout.DividerSpot(list, desired);
            if (at < 0 && z == Zone.Right) { z = Zone.Left; list = _left; at = ToolbarLayout.DividerSpot(list, list.Count - 1); }
            if (at < 0) { _hint.Text = "There's no room for another divider: every button already has one beside it."; return false; }
            list.Insert(at, ToolbarLayout.Divider);
            Commit(z, at);
            _hint.Text = "Divider added. Drag it, or use Move left and Move right, to put it where you want.";
            return true;
        }

        /// <summary>Redraws after a change made elsewhere (a pin set from the toolbar's right-click menu).</summary>
        internal void Refresh() => Render();

        internal bool IsPinnedChip(string id) => ToolbarLayout.IsUserPinned(_settings, id);

        /// <summary>
        /// Pins the selected button, or unpins it. A button picked under Available is added to the end of the left
        /// side first. Save is always pinned and dividers can't be. Returns false when nothing changed.
        /// </summary>
        internal bool TogglePinSelected()
        {
            string id = SelectedId();
            var info = id == null ? null : ToolbarLayout.Find(id);
            if (info == null || info.Locked || !_selected.HasValue) return false;
            var (z, i) = _selected.Value;
            bool pin = z == Zone.Available || !ToolbarLayout.IsUserPinned(_settings, id);
            if (z == Zone.Available) { _left.Add(id); z = Zone.Left; i = _left.Count - 1; }
            ToolbarLayout.SetPinned(_settings, id, pin);
            Commit(z, i);
            _hint.Text = pin ? info.Label + " is pinned: it stays on the toolbar and never moves to More." : info.Label + " is unpinned: it can be taken off again, and moves to More when space runs out.";
            return true;
        }

        internal void Reset()
        {
            EditorWindow.ResetToolbar(_settings, _save);
            (_left, _right) = ToolbarLayout.Normalize(null, null);
            _selected = null;
            _hint.Text = "Back to NoCap's own layout.";
            Render();
        }

        // ---------- selection and keyboard ----------

        internal void Select(Zone zone, int index, bool focus)
        {
            _selected = (zone, index);
            foreach (var chip in _panels.Values.SelectMany(p => p.Children.OfType<Border>()))
            {
                bool on = IsSelected(chip);
                chip.BorderThickness = new Thickness(on ? 2 : 1);
                chip.SetResourceReference(Border.BackgroundProperty, on ? "Nc.AccentSoft" : "Nc.Raised");
                chip.SetResourceReference(Border.BorderBrushProperty, on ? "Nc.Accent" : "Nc.Line");
            }
            UpdateActions();
            if (focus) FocusSelected();
        }

        private void FocusSelected()
        {
            if (!_selected.HasValue) return;
            var chip = _panels[_selected.Value.Zone].Children.OfType<Border>().ElementAtOrDefault(_selected.Value.Index);
            chip?.Focus();
        }

        private void UpdateActions()
        {
            bool any = _selected.HasValue;
            var z = any ? _selected.Value.Zone : Zone.Available;
            string id = SelectedId();
            var info = id == null ? null : ToolbarLayout.Find(id);
            _moveLeft.IsEnabled = any && z != Zone.Available && (_selected.Value.Index > 0 || z == Zone.Right);
            _moveRight.IsEnabled = any && z != Zone.Available && (_selected.Value.Index < List(z).Count - 1 || z == Zone.Left);
            _addRemove.Content = z == Zone.Available ? "Add to toolbar" : "Remove from toolbar";
            bool userPinned = id != null && z != Zone.Available && ToolbarLayout.IsUserPinned(_settings, id);
            _addRemove.IsEnabled = any && !(info != null && info.Locked) && !userPinned;
            _pin.Content = Icons.WithText(EditorWindow.PinIcon, userPinned ? "Unpin" : z == Zone.Available && info != null ? "Add and pin" : "Pin");
            System.Windows.Automation.AutomationProperties.SetName(_pin, userPinned ? "Unpin" : "Pin");
            _pin.IsEnabled = info != null && !info.Locked;
            _reset.IsEnabled = !ToolbarLayout.IsDefault(_left, _right) || _settings.EditorToolbarPinned != null;
        }

        private string SelectedId()
        {
            if (!_selected.HasValue) return null;
            var ids = _selected.Value.Zone == Zone.Available ? AvailableIds() : List(_selected.Value.Zone);
            int i = _selected.Value.Index;
            return i >= 0 && i < ids.Count ? ids[i] : null;
        }

        /// <summary>Moves the selected button one place; past the end of a side it crosses to the other side.</summary>
        internal void Nudge(int step)
        {
            if (!_selected.HasValue || _selected.Value.Zone == Zone.Available) return;
            var (z, i) = _selected.Value;
            var list = List(z);
            if (step < 0 && i == 0) { if (z == Zone.Right) MoveChip(z, i, Zone.Left, _left.Count); return; }
            if (step > 0 && i == list.Count - 1) { if (z == Zone.Left) MoveChip(z, i, Zone.Right, 0); return; }
            MoveChip(z, i, z, step > 0 ? i + 2 : i - 1);
        }

        internal void AddOrRemoveSelected()
        {
            if (!_selected.HasValue) return;
            var (z, i) = _selected.Value;
            if (z == Zone.Available) MoveChip(Zone.Available, i, Zone.Left, _left.Count);
            else MoveChip(z, i, Zone.Available, 0);
        }

        private void OnKey(object sender, KeyEventArgs e)
        {
            if (!_selected.HasValue) return;
            bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
            var (z, i) = _selected.Value;
            int count = z == Zone.Available ? AvailableIds().Count : List(z).Count;
            switch (e.Key)
            {
                case Key.Left when ctrl: Nudge(-1); e.Handled = true; break;
                case Key.Right when ctrl: Nudge(1); e.Handled = true; break;
                case Key.Left: if (i > 0) Select(z, i - 1, true); e.Handled = true; break;
                case Key.Right: if (i < count - 1) Select(z, i + 1, true); e.Handled = true; break;
                case Key.Delete: if (z != Zone.Available) AddOrRemoveSelected(); e.Handled = true; break;
                case Key.Enter when z == Zone.Available: AddOrRemoveSelected(); e.Handled = true; break;
                case Key.P when Keyboard.Modifiers == ModifierKeys.None: TogglePinSelected(); e.Handled = true; break;
            }
        }
    }
}
