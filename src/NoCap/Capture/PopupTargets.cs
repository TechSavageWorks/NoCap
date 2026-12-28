using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Automation;
using System.Windows.Forms;

namespace NoCap.Capture
{
    /// <summary>
    /// Open menus, submenus, drop-down lists and tooltips as capture targets, with their items.
    /// They are read when the picker starts, before it covers the screen: most menus close as soon as another
    /// window takes the focus, and the frozen picture still shows them.
    /// </summary>
    internal static class PopupTargets
    {
        public const string Menu = "Menu", Tooltip = "Tooltip", List = "List", Popup = "Pop-up";
        private const int GWL_STYLE = -16;
        private const int WS_POPUP = unchecked((int)0x80000000), WS_CAPTION = 0x00C00000;
        private const int MN_GETHMENU = 0x01E1;
        private const uint MF_BYPOSITION = 0x400, MF_SEPARATOR = 0x800;
        private const uint SMTO_ABORTIFHUNG = 0x2;
        private const int MaxItems = 120;

        [DllImport("user32.dll")] private static extern int GetMenuItemCount(IntPtr hMenu);
        [DllImport("user32.dll")] private static extern bool GetMenuItemRect(IntPtr hWnd, IntPtr hMenu, uint item, out Native.RECT rect);
        [DllImport("user32.dll")] private static extern uint GetMenuState(IntPtr hMenu, uint id, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetMenuString(IntPtr hMenu, uint id, StringBuilder text, int max, uint flags);
        [DllImport("user32.dll")] private static extern IntPtr SendMessageTimeout(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);
        [DllImport("user32.dll")] private static extern bool GetLayeredWindowAttributes(IntPtr hwnd, out uint key, out byte alpha, out uint flags);

        public static int Style(IntPtr h) => Native.GetWindowLong(h, GWL_STYLE);

        /// <summary>
        /// What kind of pop-up a window is (Menu, Tooltip, List or Pop-up), or null when it's an ordinary window or
        /// something not worth offering: a shadow or glow edge, a click-through overlay, or one covering its monitor.
        /// </summary>
        public static string Kind(string cls, int style, int exStyle, Rectangle bounds, Rectangle monitor)
        {
            cls = cls ?? "";
            if (bounds.Width < 16 || bounds.Height < 12) return null;
            if (cls.IndexOf("Shadow", StringComparison.OrdinalIgnoreCase) >= 0 || cls.IndexOf("Glow", StringComparison.OrdinalIgnoreCase) >= 0
                || cls.IndexOf("BORDEREFFECT", StringComparison.OrdinalIgnoreCase) >= 0) return null;
            if ((exStyle & CaptureNative.WS_EX_TRANSPARENT) != 0 && (exStyle & CaptureNative.WS_EX_LAYERED) != 0) return null;
            if (!monitor.IsEmpty && (long)bounds.Width * bounds.Height >= (long)monitor.Width * monitor.Height * 85 / 100) return null;
            if (cls == "#32768") return Menu;
            if (cls == "tooltips_class32" || cls.IndexOf("ToolTip", StringComparison.OrdinalIgnoreCase) >= 0) return Tooltip;
            if (cls == "ComboLBox" || cls == "ComboLBox32") return List;
            if ((style & WS_POPUP) == 0 || (style & WS_CAPTION) == WS_CAPTION) return null;   // a normal or captioned window
            bool tool = (exStyle & Native.WS_EX_TOOLWINDOW) != 0, topmost = (exStyle & CaptureNative.WS_EX_TOPMOST) != 0;
            if (!tool && !topmost) return null;
            if (cls.IndexOf("Popup", StringComparison.OrdinalIgnoreCase) >= 0 || cls.IndexOf("Menu", StringComparison.OrdinalIgnoreCase) >= 0
                || cls.StartsWith("Net UI Tool Window", StringComparison.Ordinal)) return Menu;
            return Popup;
        }

        /// <summary>A layered window drawn fully transparent (alpha 0): on screen but showing nothing.</summary>
        public static bool IsInvisibleLayered(IntPtr h, int exStyle)
        {
            if ((exStyle & CaptureNative.WS_EX_LAYERED) == 0) return false;
            try { return GetLayeredWindowAttributes(h, out _, out byte alpha, out uint flags) && (flags & 0x2) != 0 && alpha == 0; }
            catch (Exception) { return false; }
        }

        /// <summary>The pop-up window itself and its items, smallest first, then the pop-up. Empty when it isn't one.</summary>
        public static List<SnapTarget> Read(IntPtr h, string cls, string title, Rectangle bounds, string kind, bool askAutomation = true)
        {
            var items = new List<SnapTarget>();
            try
            {
                if (cls == "#32768") items.AddRange(Win32MenuItems(h, bounds));
                else if (kind != Tooltip && askAutomation) items.AddRange(AutomationItems(h, bounds));
            }
            catch (Exception ex) { Log.Warn("Pop-up items: " + ex.Message); }
            var result = items.Where(i => i.Bounds != bounds).OrderBy(i => (long)i.Bounds.Width * i.Bounds.Height).ToList();
            if (PickerItems.IsTrayHost(cls)) foreach (var i in result) i.IsItem = PickerItems.IsSmall(i.Bounds, rowsToo: false);   // the tray's overflow: each icon on its own
            result.Add(new SnapTarget { Handle = h, Bounds = bounds, Title = string.IsNullOrWhiteSpace(title) ? kind : title, Label = kind, IsTopLevel = true, IsPopup = true });
            return result;
        }

        /// <summary>A classic Win32 menu's items, read from the menu itself (no UI Automation needed).</summary>
        internal static List<SnapTarget> Win32MenuItems(IntPtr h, Rectangle bounds)
        {
            var list = new List<SnapTarget>();
            if (SendMessageTimeout(h, MN_GETHMENU, IntPtr.Zero, IntPtr.Zero, SMTO_ABORTIFHUNG, 150, out IntPtr menu) == IntPtr.Zero || menu == IntPtr.Zero) return list;
            int count = Math.Min(GetMenuItemCount(menu), MaxItems);
            var sb = new StringBuilder(260);
            for (uint i = 0; i < count; i++)
            {
                if ((GetMenuState(menu, i, MF_BYPOSITION) & MF_SEPARATOR) != 0) continue;
                if (!GetMenuItemRect(IntPtr.Zero, menu, i, out var rc)) continue;
                var r = Rectangle.Intersect(rc.ToRectangle(), bounds);
                if (r.Width < 4 || r.Height < 4) continue;
                sb.Clear();
                GetMenuString(menu, i, sb, sb.Capacity, MF_BYPOSITION);
                list.Add(new SnapTarget { Handle = h, Bounds = r, Title = Menu, Label = "Menu item: " + Clean(sb.ToString()) });
            }
            return list;
        }

        /// <summary>A WinForms menu of NoCap's own (the tray menu), read straight from its items.</summary>
        internal static List<SnapTarget> OwnMenu(ToolStripDropDown dd, IntPtr h, Rectangle bounds)
        {
            var list = new List<SnapTarget>();
            foreach (ToolStripItem it in dd.Items)
            {
                if (!it.Available || it is ToolStripSeparator) continue;
                var r = Rectangle.Intersect(dd.RectangleToScreen(it.Bounds), bounds);
                if (r.Width < 4 || r.Height < 4) continue;
                list.Add(new SnapTarget { Handle = h, Bounds = r, Title = Menu, Label = "Menu item: " + Clean(it.Text), IsOwn = true });
            }
            list = list.OrderBy(i => (long)i.Bounds.Width * i.Bounds.Height).ToList();
            list.Add(new SnapTarget { Handle = h, Bounds = bounds, Title = "NoCap menu", Label = Menu, IsTopLevel = true, IsPopup = true, IsOwn = true });
            return list;
        }

        /// <summary>
        /// Items inside a modern pop-up (Windows 11, Office, browsers, WPF and Qt menus) from UI Automation, with a
        /// short time limit so a busy app can't hold up the picker.
        /// </summary>
        private static List<SnapTarget> AutomationItems(IntPtr h, Rectangle bounds)
        {
            var task = Task.Run(() =>
            {
                var found = new List<SnapTarget>();
                var cond = new OrCondition(
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.MenuItem),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Hyperlink),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TreeItem));
                var cr = new CacheRequest();
                cr.Add(AutomationElement.BoundingRectangleProperty);
                cr.Add(AutomationElement.NameProperty);
                cr.Add(AutomationElement.ControlTypeProperty);
                using (cr.Activate())
                {
                    var els = AutomationElement.FromHandle(h).FindAll(TreeScope.Descendants, cond);
                    foreach (AutomationElement e in els)
                    {
                        if (found.Count >= MaxItems) break;
                        System.Windows.Rect rr;
                        try { rr = e.Cached.BoundingRectangle; } catch { continue; }
                        if (rr.IsEmpty) continue;
                        var r = Rectangle.Intersect(new Rectangle((int)Math.Round(rr.X), (int)Math.Round(rr.Y), (int)Math.Round(rr.Width), (int)Math.Round(rr.Height)), bounds);
                        if (r.Width < 4 || r.Height < 4) continue;
                        var type = e.Cached.ControlType;
                        string kind = type == ControlType.MenuItem ? "Menu item" : type == ControlType.ListItem ? "List item" : type == ControlType.Button ? "Button" : type == ControlType.TreeItem ? "Tree item" : "Link";
                        string name = Clean(e.Cached.Name);
                        found.Add(new SnapTarget { Handle = h, Bounds = r, Title = Menu, Label = name.Length > 0 ? kind + ": " + name : kind });
                    }
                }
                return found;
            });
            try { return task.Wait(350) ? task.Result : new List<SnapTarget>(); }
            catch (AggregateException) { return new List<SnapTarget>(); }
        }

        private static string Clean(string text)
        {
            text = (text ?? "").Split('\t')[0].Replace("&&", "\u0001").Replace("&", "").Replace("\u0001", "&").Replace('\r', ' ').Replace('\n', ' ').Trim();
            return text.Length > 40 ? text.Substring(0, 39) + "…" : text;
        }
    }
}
