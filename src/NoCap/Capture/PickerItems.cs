using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Automation;

namespace NoCap.Capture
{
    /// <summary>
    /// Which picker levels count as one small item (a desktop icon, a file in Explorer, a taskbar or tray button):
    /// those are highlighted first, so pointing at an icon takes just the icon. Everything else keeps the window and
    /// content rules of <see cref="RegionSelector.DefaultIndex"/>.
    /// </summary>
    internal static class PickerItems
    {
        /// <summary>The taskbars, the notification area and its overflow: every button in them is an item.</summary>
        private static readonly HashSet<string> TrayClasses = new HashSet<string>(StringComparer.Ordinal)
        {
            "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "NotifyIconOverflowWindow", "TopLevelWindowForOverflowXamlIsland",
        };

        public static bool IsTrayHost(string windowClass) => windowClass != null && TrayClasses.Contains(windowClass);

        private static int _listItem, _dataItem, _button, _splitButton, _menuItem;

        private static void LoadIds()
        {
            if (_listItem != 0) return;
            _dataItem = ControlType.DataItem.Id;
            _button = ControlType.Button.Id;
            _splitButton = ControlType.SplitButton.Id;
            _menuItem = ControlType.MenuItem.Id;
            _listItem = ControlType.ListItem.Id;
        }

        /// <summary>Icon-sized (a tile or an icon with its label), or a row of a list in details view.</summary>
        public static bool IsSmall(Rectangle r, bool rowsToo = true) =>
            r.Width >= 4 && r.Height >= 4 && ((r.Width <= 400 && r.Height <= 400) || (rowsToo && r.Height <= 64 && r.Width <= 4000));

        /// <summary>
        /// One item: a list or data item (Explorer's files in any view, desktop icons), or a button in the taskbar or
        /// notification area. Only when it's small: a list item the size of a page is a container, not an item.
        /// </summary>
        public static bool IsItem(ElementHit h, bool trayHost)
        {
            if (h == null || h.TypeId == 0) return false;
            LoadIds();
            int t = h.TypeId;
            if (t == _listItem || t == _dataItem) return IsSmall(h.Bounds);
            if (trayHost && (t == _button || t == _splitButton || t == _menuItem)) return IsSmall(h.Bounds, rowsToo: false);
            return false;
        }
    }
}
