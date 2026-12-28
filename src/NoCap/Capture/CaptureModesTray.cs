using System;
using System.Windows.Forms;

namespace NoCap.Capture
{
    /// <summary>The capture modes' entries in the tray menu, including a Presets submenu that follows the settings.</summary>
    internal static class CaptureModesTray
    {
        public static void Install(ContextMenuStrip menu, NoCapApp app, int index)
        {
            if (index < 0 || index > menu.Items.Count) index = menu.Items.Count;
            var fixedRegion = Item("Capture fixed-size region", () => app.Capture(CaptureAction.FixedRegion));
            var multi = Item("Capture several areas", () => app.Capture(CaptureAction.MultiRegion));
            var scrolling = Item("Scrolling capture", () => app.Capture(CaptureAction.Scrolling));
            // "Scrolling capture" runs the mode chosen in Settings; this item offers the other one
            var other = Item(OtherScrollText(false), () => app.Capture(OtherScrollAction(app.Settings)));
            var openFile = Item("Open image file...", () => app.Capture(CaptureAction.OpenFile));
            var openClip = Item("Open image from clipboard", () => app.Capture(CaptureAction.OpenClipboard));
            var presets = new ToolStripMenuItem("Presets");
            presets.DropDownItems.Add(new ToolStripMenuItem("No presets yet") { Enabled = false }); // filled on open

            var items = new ToolStripItem[] { fixedRegion, multi, scrolling, other, presets, new ToolStripSeparator(), openFile, openClip };
            for (int i = 0; i < items.Length; i++) menu.Items.Insert(index + i, items[i]);

            menu.Opening += (s, e) =>
            {
                var st = app.Settings;
                if (st == null) return;
                fixedRegion.ShortcutKeyDisplayString = Display(st.GetHotkey(CaptureAction.FixedRegion));
                multi.ShortcutKeyDisplayString = Display(st.GetHotkey(CaptureAction.MultiRegion));
                scrolling.ShortcutKeyDisplayString = Display(st.GetHotkey(CaptureAction.Scrolling));
                other.Text = OtherScrollText(st.ScrollsItself);
                other.ShortcutKeyDisplayString = Display(st.GetHotkey(OtherScrollAction(st)));
                openFile.ShortcutKeyDisplayString = Display(st.GetHotkey(CaptureAction.OpenFile));
                openClip.ShortcutKeyDisplayString = Display(st.GetHotkey(CaptureAction.OpenClipboard));
                FillPresets(presets, app);
            };
        }

        /// <summary>The scrolling capture that isn't the chosen mode: NoCap scrolls when you scroll yourself by default, and the reverse.</summary>
        internal static CaptureAction OtherScrollAction(AppSettings s) =>
            s != null && s.ScrollsItself ? CaptureAction.ScrollingManual : CaptureAction.ScrollingAuto;

        internal static string OtherScrollText(bool scrollsItself) => HotkeyManager.Describe(scrollsItself ? CaptureAction.ScrollingManual : CaptureAction.ScrollingAuto);

        private static void FillPresets(ToolStripMenuItem parent, NoCapApp app)
        {
            parent.DropDownItems.Clear();
            var list = app.Settings.CapturePresets;
            if (list == null || list.Count == 0) parent.DropDownItems.Add(new ToolStripMenuItem("No presets yet") { Enabled = false });
            else
            {
                foreach (var p in list)
                {
                    var preset = p;
                    var item = Item(preset.DisplayName, () => app.RunPreset(preset));
                    item.ShortcutKeyDisplayString = Display(preset.Hotkey);
                    parent.DropDownItems.Add(item);
                }
            }
            parent.DropDownItems.Add(new ToolStripSeparator());
            parent.DropDownItems.Add(Item("Edit presets...", () => app.ShowSettings("presets")));
        }

        private static ToolStripMenuItem Item(string text, Action action)
        {
            var i = new ToolStripMenuItem(text);
            i.Click += (s, e) => action();
            return i;
        }

        private static string Display(string gesture) => HotkeyGesture.TryParse(gesture, out var g) && !g.IsEmpty ? g.DisplayText : "";
    }
}
