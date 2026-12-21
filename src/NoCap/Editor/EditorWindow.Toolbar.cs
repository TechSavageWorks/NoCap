using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using NoCap.Capture;
using NoCap.Ui;

namespace NoCap.Editor
{
    /// <summary>The toolbar's More menu: groups that don't fit the window's width wait there instead of wrapping onto more rows.</summary>
    internal sealed partial class EditorWindow
    {
        private OverflowPanel _toolbarPanel;
        private Button _moreButton;
        private UIElement _menuAnchorOverride;
        private readonly Dictionary<ButtonBase, string> _menuIcons = new Dictionary<ButtonBase, string>();
        private readonly Dictionary<string, FrameworkElement> _toolbarItems = new Dictionary<string, FrameworkElement>();
        private Button _clipboardButton;

        /// <summary>The toolbar's button for an item id, whether or not the layout shows it (test hook).</summary>
        internal FrameworkElement ToolbarItem(string id) => _toolbarItems.TryGetValue(id, out var e) ? e : null;

        /// <summary>The item ids the toolbar shows now, left side then right side, in order (test hook).</summary>
        internal List<string> ToolbarShown =>
            ToolbarLayout.Catalog.Select(c => c.Id).Where(id => _toolbarItems.TryGetValue(id, out var e) && IsOnToolbar(e))
                .OrderBy(id => OverflowPanel.GetAlignRight(TopOf(_toolbarItems[id])) ? 1 : 0)
                .ThenBy(id => _toolbarPanel.Children.IndexOf(TopOf(_toolbarItems[id])))
                .ThenBy(id => TopOf(_toolbarItems[id]) is Panel g ? g.Children.IndexOf(_toolbarItems[id]) : 0).ToList();

        internal bool ClipboardButtonEnabled => _clipboardButton != null && _clipboardButton.IsEnabled;

        private bool IsOnToolbar(FrameworkElement e) => e.Parent == _toolbarPanel || (e.Parent is Panel g && g.Parent == _toolbarPanel);
        private UIElement TopOf(FrameworkElement e) => e.Parent == _toolbarPanel ? e : (UIElement)e.Parent;

        /// <summary>
        /// Lays the toolbar out from the saved layout (or the built-in one): the left side in groups with a line after
        /// each, the right side one button at a time. Buttons left off stay alive (their shortcuts still work).
        /// </summary>
        internal void ApplyToolbarLayout()
        {
            if (_toolbarPanel == null) return;
            if (ToolbarLayout.AddNewButtons(_settings)) _saveSettings?.Invoke(); // a layout from an older version gets the buttons added since
            var (left, right) = ToolbarLayout.Normalize(_settings.EditorToolbarLeft, _settings.EditorToolbarRight);
            if (ToolbarLayout.CleanPins(_settings, left, right)) _saveSettings?.Invoke();
            foreach (var e in _toolbarItems.Values) if (e.Parent is Panel owner) owner.Children.Remove(e);
            foreach (var old in _toolbarPanel.Children.Cast<UIElement>().Where(c => c != _moreButton).ToList()) _toolbarPanel.Children.Remove(old);

            foreach (var group in ToolbarLayout.Groups(left))
            {
                var elements = group.Where(_toolbarItems.ContainsKey).Select(id => (UIElement)_toolbarItems[id]).ToArray();
                if (elements.Length == 0) continue;
                var g = Group(elements);
                OverflowPanel.SetPriority(g, group.Max(id => ToolbarLayout.PriorityOf(_settings, id)));
                _toolbarPanel.Children.Add(g);
            }
            for (int i = 0; i < right.Count; i++)
            {
                string id = right[i];
                UIElement e;
                int priority;
                if (id == ToolbarLayout.Divider)
                {
                    var sep = new Rectangle { Width = 1, Height = 22, Margin = new Thickness(6, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
                    sep.SetResourceReference(Shape.FillProperty, "Nc.Line");
                    e = sep;
                    string next = right.Skip(i + 1).FirstOrDefault(x => x != ToolbarLayout.Divider);
                    priority = next != null ? Math.Min(ToolbarLayout.PriorityOf(_settings, next), int.MaxValue - 1) : 10;
                }
                else
                {
                    if (!_toolbarItems.TryGetValue(id, out var fe)) continue;
                    e = fe;
                    priority = ToolbarLayout.PriorityOf(_settings, id);
                }
                OverflowPanel.SetPriority(e, priority);
                OverflowPanel.SetAlignRight(e, true);
                _toolbarPanel.Children.Add(e);
            }
            _toolbarPanel.InvalidateMeasure();
        }

        /// <summary>Every open editor window picks up a changed layout at once.</summary>
        internal static void ApplyToolbarLayoutEverywhere()
        {
            foreach (var w in Application.Current.Windows.OfType<EditorWindow>()) w.ApplyToolbarLayout();
        }

        private void InitToolbarCustomizing(Border bar)
        {
            // right-click anywhere on the toolbar: the usual place to customise a toolbar
            bar.PreviewMouseRightButtonUp += (s, e) =>
            {
                e.Handled = true;
                var anchor = e.OriginalSource as UIElement ?? bar;
                var m = new PopupMenu(anchor);
                m.Item("Customize toolbar...", OpenToolbarCustomizerVoid, Icons.Gear);
                string clicked = ToolbarItemAt(e.OriginalSource as DependencyObject);
                var clickedInfo = clicked == null ? null : ToolbarLayout.Find(clicked);
                if (clickedInfo != null && clickedInfo.Locked)
                    m.Item(clickedInfo.Label + " is always on the toolbar", () => { }, PinIcon, enabled: false);
                else if (clickedInfo != null)
                {
                    bool pinned = ToolbarLayout.IsUserPinned(_settings, clicked);
                    m.Item((pinned ? "Unpin " : "Pin ") + clickedInfo.Label + (pinned ? "" : " to the toolbar"), () => SetToolbarPin(clicked, !pinned), PinIcon);
                }
                m.Item("Add divider" + (clicked != null ? " here" : ""), () => OpenToolbarCustomizer().AddDivider(clicked), "M8,2 L8,14 M4.5,8 L2,8 M14,8 L11.5,8");
                bool custom = _settings.EditorToolbarLeft != null || _settings.EditorToolbarRight != null || _settings.EditorToolbarPinned != null;
                m.Item("Reset toolbar to default", () => ResetToolbar(_settings, _saveSettings), enabled: custom);
                m.Show();
            };
            ToolTipService.SetShowOnDisabled(_clipboardButton, true);
            Activated += (s, e) => RefreshClipboardButton();
            SourceInitialized += (s, e) => WatchClipboard();
            RefreshClipboardButton();
        }

        /// <summary>The id of the toolbar button that <paramref name="source"/> is in, or null.</summary>
        internal string ToolbarItemAt(DependencyObject source)
        {
            for (var d = source; d != null; d = d is Visual || d is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
                foreach (var kv in _toolbarItems)
                    if (ReferenceEquals(kv.Value, d)) return kv.Key;
            return null;
        }

        /// <summary>A push pin, for Pin to the toolbar.</summary>
        internal const string PinIcon = "M5.5,2 L10.5,2 M6.5,2 L6.5,6.5 L4,9.5 L12,9.5 L9.5,6.5 L9.5,2 M8,9.5 L8,14.5";

        /// <summary>
        /// Pins a toolbar button (it can't be taken off and never moves to More) or unpins it, saves, and updates every
        /// editor and an open customise window. Save is always pinned.
        /// </summary>
        internal void SetToolbarPin(string id, bool pinned)
        {
            if (!ToolbarLayout.SetPinned(_settings, id, pinned)) return;
            _saveSettings?.Invoke();
            ApplyToolbarLayoutEverywhere();
            foreach (var c in Application.Current.Windows.OfType<ToolbarCustomizer>()) c.Refresh();
        }

        internal static void ResetToolbar(AppSettings settings, Action save)
        {
            settings.EditorToolbarPinned = null;
            settings.EditorToolbarLeft = null;
            settings.EditorToolbarRight = null;
            settings.EditorToolbarKnown = null;
            save?.Invoke();
            ApplyToolbarLayoutEverywhere();
        }

        internal ToolbarCustomizer OpenToolbarCustomizer()
        {
            var open = Application.Current.Windows.OfType<ToolbarCustomizer>().FirstOrDefault();
            if (open != null) { open.Activate(); return open; }
            var c = new ToolbarCustomizer(_settings, _saveSettings, this);
            c.Show();
            return c;
        }

        void OpenToolbarCustomizerVoid() => OpenToolbarCustomizer();

        // ---------- open image from clipboard ----------

        private const int WM_CLIPBOARDUPDATE = 0x031D, WM_DESTROY = 0x0002;

        private void WatchClipboard()
        {
            try
            {
                var hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd == IntPtr.Zero || !AddClipboardFormatListener(hwnd)) return;
                HwndSource.FromHwnd(hwnd)?.AddHook((IntPtr h, int msg, IntPtr wp, IntPtr lp, ref bool handled) =>
                {
                    if (msg == WM_CLIPBOARDUPDATE) Dispatcher.BeginInvoke(new Action(RefreshClipboardButton));
                    else if (msg == WM_DESTROY) RemoveClipboardFormatListener(h);
                    return IntPtr.Zero;
                });
            }
            catch (Exception ex) { Log.Warn("Clipboard watch unavailable: " + ex.Message); }
        }

        /// <summary>The clipboard button is greyed out, with a tip saying why, while the clipboard holds no picture.</summary>
        internal void RefreshClipboardButton()
        {
            if (_clipboardButton == null) return;
            bool has = CaptureModes.ClipboardHasImage();
            _clipboardButton.IsEnabled = has;
            _clipboardButton.ToolTip = has ? "Open the picture on the clipboard in a new tab (Ctrl+V)" : "The clipboard has no picture right now. Copy one, then click here.";
        }

        [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
        private static extern bool AddClipboardFormatListener(IntPtr hwnd);

        [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
        private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);

        /// <summary>Where a toolbar button's own menu opens: under More while the button itself is hidden there.</summary>
        private UIElement MenuAnchor(UIElement button) => _menuAnchorOverride ?? button;

        /// <summary>The buttons now behind More, in toolbar order (test hook and the menu itself).</summary>
        internal List<ButtonBase> ToolbarOverflow =>
            (_toolbarPanel?.Hidden ?? new List<UIElement>()).SelectMany(Buttons).Where(b => b.Visibility == Visibility.Visible).ToList();

        internal bool ToolbarMoreShown => _toolbarPanel != null && _toolbarPanel.Hidden.Count > 0;
        internal double ToolbarRowHeight => _toolbarPanel?.ActualHeight ?? 0;

        private static IEnumerable<ButtonBase> Buttons(UIElement e)
        {
            if (e is ButtonBase b) { yield return b; yield break; }
            if (e is Panel p) foreach (UIElement c in p.Children) foreach (var x in Buttons(c)) yield return x;
        }

        private void ShowToolbarMore()
        {
            var m = new PopupMenu(_moreButton);
            AddMergeItems(m);
            m.Separator();
            UIElement lastGroup = null;
            foreach (var group in _toolbarPanel.Hidden)
            {
                foreach (var b in Buttons(group).Where(x => x.Visibility == Visibility.Visible))
                {
                    if (lastGroup != null && lastGroup != group) m.Separator();
                    lastGroup = group;
                    string name = AutomationProperties.GetName(b);
                    if (string.IsNullOrEmpty(name)) name = b.ToolTip as string ?? "";
                    if (b is ToggleButton t && t.IsChecked == true && t.Style == (Style)Application.Current.Resources["Nc.Tool"] && _toolButtons.ContainsValue(t)) name = "✓ " + name;
                    _menuIcons.TryGetValue(b, out var icon);
                    var target = b;
                    m.Item(name, () => InvokeFromMore(target), icon, enabled: b.IsEnabled);
                }
            }
            m.Separator();
            m.Item("Customize toolbar...", OpenToolbarCustomizerVoid, Icons.Gear);
            m.Show();
        }

        /// <summary>Runs a hidden toolbar button as if it were clicked; its own menu (Image, Effects, Send to) opens under More.</summary>
        internal void InvokeFromMore(ButtonBase b)
        {
            _menuAnchorOverride = _moreButton;
            try { b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, b)); }
            finally { _menuAnchorOverride = null; }
        }
    }
}
