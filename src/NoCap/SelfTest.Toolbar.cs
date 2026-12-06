using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NoCap.Capture;
using NoCap.Editor;
using NoCap.Ui;

namespace NoCap
{
    // v0.1.6-0.1.7: the NoCap Editor's own icon, opening it from Settings and taskbar identity, Select at open, Open from clipboard, and the customisable toolbar.
    internal static partial class SelfTest
    {
        private static void TestToolbarRelease(AppSettings settings)
        {
            EditorIcon();
            ToolbarModel();
            EditorToolbarLive(settings);
            SettingsOpensEditor();
            TrayEditorItem();
            ColourFieldsFit();
        }

        private static void ColourFieldsFit()
        {
            var picker = new ColourPicker(Colors.White, new System.Collections.Generic.List<string>(), null);
            var w = new Window { Content = picker, SizeToContent = SizeToContent.WidthAndHeight, WindowStyle = WindowStyle.None, ShowInTaskbar = false, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0 };
            try
            {
                w.Show();
                foreach (var pair in picker.FieldsWithWidestText)
                {
                    pair.Key.Text = pair.Value;
                    w.UpdateLayout();
                    Pump();
                    var host = pair.Key.Template?.FindName("PART_ContentHost", pair.Key) as System.Windows.Controls.ScrollViewer;
                    string name = System.Windows.Automation.AutomationProperties.GetName(pair.Key);
                    Check(host != null && host.ViewportWidth > 0 && host.ExtentWidth <= host.ViewportWidth + 0.5,
                        "the colour picker's " + name + " field shows \"" + pair.Value + "\" whole (" + (host == null ? "no host" : host.ExtentWidth.ToString("0.#") + " of " + host.ViewportWidth.ToString("0.#")) + ")");
                }
            }
            finally { w.Close(); }
        }

        private static void TrayEditorItem()
        {
            var app = Application.Current as NoCapApp;
            if (app == null) { Skip("tray editor item: no app"); return; }
            var tray = app.Tray;
            bool own = tray == null;
            if (own) tray = new TrayIcon(app);
            try
            {
                Check(tray.TrayMenu.ShowImageMargin, "the tray menu has room for icons (0.1.6 hid them)");
                var item = tray.EditorItem;
                Check(item != null && item.Image != null && item.Image.Width >= 16, "the tray's Open editor item shows the editor icon");
                Check(item != null && item.Font.Bold, "and is bold so it stands out");
            }
            finally { if (own) tray.Dispose(); }
        }

        private static void SettingsOpensEditor()
        {
            var app = Application.Current as NoCapApp;
            if (app == null) { Skip("settings editor button: no app"); return; }
            var sw = new SettingsWindow(app) { Width = 960, Height = 700, WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, ShowActivated = false };
            EditorWindow opened = null;
            try
            {
                sw.Show();
                for (int i = 0; i < 5; i++) Pump();
                var b = sw.EditorButton;
                Check(b != null && b.IsVisible && b.ActualWidth > 60, "Settings has an Open NoCap Editor button in its sidebar");
                var img = FindChildren<System.Windows.Controls.Image>(b).FirstOrDefault();
                Check(img != null && img.Source == AppIcons.EditorIcon, "with the editor's icon");
                int before = Application.Current.Windows.OfType<EditorWindow>().Count(w => w.IsVisible);
                b.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, b));
                for (int i = 0; i < 10; i++) Pump();
                opened = Application.Current.Windows.OfType<EditorWindow>().FirstOrDefault(w => w.IsVisible);
                Check(opened != null && Application.Current.Windows.OfType<EditorWindow>().Count(w => w.IsVisible) >= Math.Max(1, before), "clicking it opens the NoCap Editor");
                Check(((System.Windows.Controls.Primitives.ToggleButton)b).IsChecked != true, "and the button doesn't stay pressed");
                sw.Width = 600;
                for (int i = 0; i < 5; i++) Pump();
                Check(b.IsVisible && b.ActualWidth > 60, "it stays in the narrow layout's top bar");
                sw.Navigate("editor");
                Pump();
                Check(FindChildren<System.Windows.Controls.Button>(sw).Any(x => System.Windows.Automation.AutomationProperties.GetName(x) == "Open NoCap Editor"), "Settings > Editor can open it too");
            }
            finally
            {
                sw.Close();
                if (opened != null) { opened.Left = -20000; opened.DiscardAndClose(); }
            }
        }

        private static System.Collections.Generic.IEnumerable<T> FindChildren<T>(DependencyObject root) where T : DependencyObject
        {
            int n = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < n; i++)
            {
                var c = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
                if (c is T t) yield return t;
                foreach (var x in FindChildren<T>(c)) yield return x;
            }
        }

        private static void EditorIcon()
        {
            var ico = BitmapDecoder.Create(new Uri(AppIcons.EditorIconUri), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            var sizes = ico.Frames.Select(f => f.PixelWidth).Distinct().OrderBy(x => x).ToList();
            Check(new[] { 16, 24, 32, 48, 64, 128, 256 }.All(sizes.Contains), "the editor icon has every size (" + string.Join(", ", sizes) + ")");
            Check(AppIcons.EditorIcon != null && AppIcons.WindowIcon != null && !ReferenceEquals(AppIcons.EditorIcon, AppIcons.WindowIcon), "the editor has its own icon, apart from NoCap's");
            var a = ReadPixels(Frame(AppIcons.AppIconUri, 32));
            var b = ReadPixels(Frame(AppIcons.EditorIconUri, 32));
            int differ = 0;
            for (int i = 0; i < a.Length; i++)
            {
                int d = 0;
                for (int sh = 0; sh < 24; sh += 8) d += Math.Abs(((a[i] >> sh) & 255) - ((b[i] >> sh) & 255));
                if (d > 60) differ++;
            }
            Check(differ > 32 * 32 / 6, "and it looks different at 32 px (" + differ + " pixels differ)");
            Check(AppIcons.EditorTrayIcon(16) != null, "the tray's Open editor item gets the editor icon");
            string file = AppIcons.EditorIconFile();
            Check(file != null && File.Exists(file) && file.EndsWith("NoCapEditor.ico", StringComparison.OrdinalIgnoreCase), "Windows gets an editor icon file to show (" + file + ")");
            Check(ExplorerVerb.IconValue(AppPaths.ExecutablePath) == "\"" + file + "\",0", "Edit with NoCap shows the editor icon");

            const string key = @"Software\Classes\NoCapSelfTest\shell\NoCap.Edit";
            try
            {
                ExplorerVerb.Add(AppPaths.ExecutablePath, key);
                using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(key, true)) k.SetValue("Icon", "\"" + AppPaths.ExecutablePath + "\",0"); // as 0.1.4 made it
                Check(ExplorerVerb.RefreshIcon(AppPaths.ExecutablePath, key), "an entry from an earlier NoCap gets the editor icon at start");
                using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(key)) Check((k.GetValue("Icon") as string) == ExplorerVerb.IconValue(AppPaths.ExecutablePath), "and keeps it");
                Check(!ExplorerVerb.RefreshIcon(AppPaths.ExecutablePath, key), "which is only done once");
                Check(!ExplorerVerb.RefreshIcon(@"C:\Other\NoCap.exe", key), "an entry for another copy of NoCap is left alone");
            }
            finally { try { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(@"Software\Classes\NoCapSelfTest", false); } catch { } }
        }

        private static BitmapSource Frame(string uri, int size) =>
            BitmapDecoder.Create(new Uri(uri), BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames.First(f => f.PixelWidth == size);

        private static void ToolbarModel()
        {
            var (l, r) = ToolbarLayout.Normalize(null, null);
            Check(l.SequenceEqual(ToolbarLayout.DefaultLeft) && r.SequenceEqual(ToolbarLayout.DefaultRight) && ToolbarLayout.IsDefault(l, r), "no saved layout gives NoCap's own toolbar");
            Check(ToolbarLayout.DefaultLeft.Concat(ToolbarLayout.DefaultRight).Where(x => x != ToolbarLayout.Divider).OrderBy(x => x)
                .SequenceEqual(ToolbarLayout.Catalog.Select(c => c.Id).OrderBy(x => x)), "the built-in toolbar shows every button once");
            Check(ToolbarLayout.DefaultRight.SequenceEqual(new[] { "theme", "open", "clipboard", "library", "capture", "send", "guide", "copy", "saveas", "save" }), "Open from clipboard sits next to Open, then Library; Guide follows Send to");
            Check(ToolbarLayout.Groups(ToolbarLayout.DefaultLeft).Count == 7, "the left side keeps its 7 groups");

            (l, r) = ToolbarLayout.Normalize(new[] { "|", "Arrow", "bogus", "arrow", "|", "|", "text", "|" }, new[] { "copy" });
            Check(l.SequenceEqual(new[] { "arrow", "|", "text" }), "a stored layout is cleaned: case, unknown buttons, repeats and spare dividers (" + string.Join(",", l) + ")");
            Check(r.SequenceEqual(new[] { "copy", "save" }), "Save comes back if it went missing");
            Check(ToolbarLayout.Unused(l, r).Contains("clipboard") && !ToolbarLayout.Unused(l, r).Contains("arrow"), "buttons not shown are listed as available");

            // v0.1.22: a layout customised before Library (v0.1.11) and Select area (v0.1.15) gets them added in their place
            var old = new AppSettings
            {
                EditorToolbarLeft = new System.Collections.Generic.List<string> { "select", "|", "arrow", "rectangle", "|", "text", "crop" },
                EditorToolbarRight = new System.Collections.Generic.List<string> { "theme", "open", "clipboard", "capture", "send", "copy", "saveas", "save" },
            };
            Check(ToolbarLayout.AddNewButtons(old) && old.EditorToolbarRight.SequenceEqual(new[] { "theme", "open", "clipboard", "library", "capture", "send", "guide", "copy", "saveas", "save" })
                && old.EditorToolbarLeft.Take(3).SequenceEqual(new[] { "select", "area", "|" }),
                "a toolbar customised before Library, Select area and Guide existed gets them all, in their usual places (" + string.Join(",", old.EditorToolbarLeft.Take(3)) + " / " + string.Join(",", old.EditorToolbarRight) + ")");
            Check(!old.EditorToolbarLeft.Contains("blur") && !ToolbarLayout.AddNewButtons(old), "buttons the user took off stay off, and it only happens once");
            old.EditorToolbarRight.Remove("library");
            Check(!ToolbarLayout.AddNewButtons(old) && !old.EditorToolbarRight.Contains("library"), "once the layout knows Library, taking it off sticks");
            var plain = new AppSettings();
            Check(!ToolbarLayout.AddNewButtons(plain) && plain.EditorToolbarLeft == null, "the built-in toolbar isn't touched");

            var a = new System.Collections.Generic.List<string> { "a", "b", "c", "d" };
            ToolbarLayout.Move(a, 0, a, 3);
            Check(a.SequenceEqual(new[] { "b", "c", "a", "d" }), "dropping before a later button lands just before it");
            var b = new System.Collections.Generic.List<string> { "x" };
            ToolbarLayout.Move(a, 3, b, 0);
            Check(a.SequenceEqual(new[] { "b", "c", "a" }) && b.SequenceEqual(new[] { "d", "x" }), "a button can move to the other side");

            // v0.1.37: pin a button so it always stays (like Save)
            var pins = new AppSettings();
            Check(ToolbarLayout.IsPinned(pins, "save") && !ToolbarLayout.IsUserPinned(pins, "save") && !ToolbarLayout.SetPinned(pins, "save", false), "Save is always pinned and can't be unpinned");
            Check(ToolbarLayout.PriorityOf(pins, "eyedropper") == ToolbarLayout.Find("eyedropper").Priority, "an unpinned button keeps its usual place in the More order");
            Check(ToolbarLayout.SetPinned(pins, "eyedropper", true) && !ToolbarLayout.SetPinned(pins, "eyedropper", true) && ToolbarLayout.IsPinned(pins, "eyedropper"), "a button can be pinned, once");
            Check(ToolbarLayout.PriorityOf(pins, "eyedropper") == int.MaxValue, "a pinned button never moves to More");
            Check(!ToolbarLayout.SetPinned(pins, ToolbarLayout.Divider, true) && !ToolbarLayout.SetPinned(pins, "bogus", true), "dividers and unknown ids can't be pinned");
            pins.EditorToolbarPinned.Add("bogus");
            pins.EditorToolbarPinned.Add("eyedropper");
            Check(ToolbarLayout.CleanPins(pins, ToolbarLayout.DefaultLeft, ToolbarLayout.DefaultRight) && pins.EditorToolbarPinned.SequenceEqual(new[] { "eyedropper" }), "stored pins are cleaned of unknown ids and repeats");
            Check(ToolbarLayout.CleanPins(pins, new[] { "arrow" }, new[] { "save" }) && pins.EditorToolbarPinned == null, "a pin goes once its button is off the toolbar");
        }

        private static void EditorToolbarLive(AppSettings settings)
        {
            var savedLeft = settings.EditorToolbarLeft;
            var savedRight = settings.EditorToolbarRight;
            var savedPins = settings.EditorToolbarPinned;
            settings.EditorToolbarLeft = settings.EditorToolbarRight = null;
            settings.EditorToolbarPinned = null;
            int saves = 0;
            var editor = new EditorWindow(SampleImage(400, 300), null, "Toolbar", settings, () => saves++) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, ShowActivated = false, Width = 1900, Height = 700 };
            ToolbarCustomizer customizer = null;
            try
            {
                editor.Show();
                for (int i = 0; i < 10; i++) Pump();
                Check(editor.CurrentTool == Tool.Select, "the editor opens with Select, move and resize picked (his rule)");
                Check(((System.Windows.Controls.Primitives.ToggleButton)editor.ToolbarItem("select")).IsChecked == true, "and its button shows as picked");
                Check(editor.Icon == AppIcons.EditorIcon, "the editor window shows the editor icon");
                var hwnd = new WindowInteropHelper(editor).Handle;
                Check(EditorIdentity.Read(hwnd) == EditorIdentity.AppId, "it has its own taskbar identity (" + EditorIdentity.Read(hwnd) + ")");
                Check((EditorIdentity.ReadRelaunchIcon(hwnd) ?? "").IndexOf("NoCapEditor.ico", StringComparison.OrdinalIgnoreCase) >= 0, "so a pinned or grouped editor shows the editor icon");

                var shown = editor.ToolbarShown;
                Check(shown.SequenceEqual(ToolbarLayout.DefaultLeft.Concat(ToolbarLayout.DefaultRight).Where(x => x != ToolbarLayout.Divider)), "the toolbar shows NoCap's own layout in order (" + shown.Count + " buttons)");

                // Open from clipboard
                ClipboardHelper.TrySetText("no picture here");
                editor.RefreshClipboardButton();
                Check(!editor.ClipboardButtonEnabled, "Open from clipboard is greyed out with only text on the clipboard");
                int tabs = editor.TabCount;
                ClipboardHelper.TrySetImage(SampleImage(80, 60));
                for (int i = 0; i < 10; i++) Pump();   // the clipboard watcher wakes the button
                Check(editor.ClipboardButtonEnabled, "and ready once a picture is copied");
                Check(CaptureModes.ClipboardHasImage(), "a copied picture counts");
                editor.InvokeFromMore((System.Windows.Controls.Button)editor.ToolbarItem("clipboard"));
                for (int i = 0; i < 5; i++) Pump();
                Check(editor.TabCount == tabs + 1, "clicking it opens the picture in a new tab");

                // customising
                customizer = editor.OpenToolbarCustomizer();
                customizer.Left = -20000;
                for (int i = 0; i < 10; i++) Pump();
                Check(customizer.PanelOf(ToolbarCustomizer.Zone.Left).Children.OfType<System.Windows.Controls.Border>().Count() == ToolbarLayout.DefaultLeft.Count, "the customise window shows every button and divider of the left side");
                Check(customizer.Available.SequenceEqual(new[] { ToolbarLayout.Divider }), "with nothing left over but a divider to drag in");

                int idx = customizer.LeftSide.ToList().IndexOf("pen");
                Check(customizer.MoveChip(ToolbarCustomizer.Zone.Left, idx, ToolbarCustomizer.Zone.Available, 0), "dragging Freehand pen off the toolbar works");
                for (int i = 0; i < 3; i++) Pump();
                Check(!editor.ToolbarShown.Contains("pen") && customizer.Available.Contains("pen"), "it leaves the editor's toolbar at once and waits under Available");
                Check(settings.EditorToolbarLeft != null && !settings.EditorToolbarLeft.Contains("pen") && saves > 0, "and the layout is saved");
                editor.SelectTool(Tool.Pen);
                Check(editor.CurrentTool == Tool.Pen, "its shortcut still picks the tool");

                customizer.MoveChip(ToolbarCustomizer.Zone.Available, customizer.Available.IndexOf("pen"), ToolbarCustomizer.Zone.Left, 0);
                Check(customizer.LeftSide.First() == "pen" && editor.ToolbarShown.First() == "pen", "dragging it back to the front puts it first");
                int clip = customizer.RightSide.ToList().IndexOf("clipboard");
                customizer.MoveChip(ToolbarCustomizer.Zone.Right, clip, ToolbarCustomizer.Zone.Left, 1);
                Check(customizer.LeftSide[1] == "clipboard" && editor.ToolbarShown[1] == "clipboard", "a button can cross from the right side to the left");
                customizer.MoveChip(ToolbarCustomizer.Zone.Available, customizer.Available.IndexOf(ToolbarLayout.Divider), ToolbarCustomizer.Zone.Left, 1);
                Check(customizer.LeftSide.Take(3).SequenceEqual(new[] { "pen", ToolbarLayout.Divider, "clipboard" }), "a divider can be dragged in to start a group");

                int save = customizer.RightSide.ToList().IndexOf("save");
                Check(!customizer.MoveChip(ToolbarCustomizer.Zone.Right, save, ToolbarCustomizer.Zone.Available, 0) && customizer.RightSide.Contains("save"), "Save can't be taken off");
                Check(customizer.HintText.Contains("always stays"), "and the window says why");

                customizer.Select(ToolbarCustomizer.Zone.Left, 2, focus: false);
                customizer.Nudge(1);
                Check(customizer.LeftSide[3] == "clipboard", "Move right (Ctrl+Right) moves the picked button one place");
                customizer.Nudge(-1);
                Check(customizer.LeftSide[2] == "clipboard", "and Move left brings it back");

                // the narrow window still sends what doesn't fit to More
                editor.Width = 640;
                for (int i = 0; i < 10; i++) Pump();
                Check(editor.ToolbarMoreShown && editor.ToolbarOverflow.Count > 0, "a customised toolbar still overflows into More when narrow");

                // pin a button (v0.1.37): it always stays on the toolbar, like Save
                var dropper = (System.Windows.Controls.Primitives.ButtonBase)editor.ToolbarItem("eyedropper");
                Check(editor.ToolbarOverflow.Contains(dropper), "Pick a colour waits behind More in a narrow window");
                int savesBeforePin = saves;
                editor.SetToolbarPin("eyedropper", true);
                for (int i = 0; i < 10; i++) Pump();
                Check(!editor.ToolbarOverflow.Contains(dropper) && editor.ToolbarShown.Contains("eyedropper"), "pinned, it stays on the toolbar however narrow the window is");
                Check(settings.EditorToolbarPinned != null && settings.EditorToolbarPinned.Contains("eyedropper") && saves > savesBeforePin, "and the pin is saved");
                int dropperAt = customizer.LeftSide.ToList().IndexOf("eyedropper");
                Check(customizer.IsPinnedChip("eyedropper") && customizer.PanelOf(ToolbarCustomizer.Zone.Left).Children.OfType<System.Windows.Controls.Border>().Any(c => System.Windows.Automation.AutomationProperties.GetName(c).StartsWith("Pick a colour, pinned")), "the customise window marks it pinned");
                Check(!customizer.MoveChip(ToolbarCustomizer.Zone.Left, dropperAt, ToolbarCustomizer.Zone.Available, 0) && customizer.LeftSide.Contains("eyedropper"), "a pinned button can't be taken off");
                Check(customizer.HintText.Contains("pinned") && customizer.HintText.Contains("Unpin"), "and the window says how to take it off (" + customizer.HintText + ")");
                customizer.MoveChip(ToolbarCustomizer.Zone.Left, dropperAt, ToolbarCustomizer.Zone.Left, 0);
                Check(customizer.LeftSide.First() == "eyedropper" && customizer.IsPinnedChip("eyedropper"), "but it can still be moved, and stays pinned");
                customizer.Select(ToolbarCustomizer.Zone.Left, 0, focus: false);
                Check(customizer.TogglePinSelected() && !customizer.IsPinnedChip("eyedropper") && settings.EditorToolbarPinned == null, "Unpin takes the pin off");
                for (int i = 0; i < 10; i++) Pump();
                Check(customizer.MoveChip(ToolbarCustomizer.Zone.Left, 0, ToolbarCustomizer.Zone.Available, 0), "then it can be taken off again");
                customizer.Select(ToolbarCustomizer.Zone.Available, customizer.Available.IndexOf("eyedropper"), focus: false);
                Check(customizer.TogglePinSelected() && customizer.LeftSide.Last() == "eyedropper" && customizer.IsPinnedChip("eyedropper"), "Add and pin puts a button from Available on the toolbar, pinned");
                customizer.Select(ToolbarCustomizer.Zone.Right, customizer.RightSide.ToList().IndexOf("save"), focus: false);
                Check(!customizer.TogglePinSelected(), "Save has no pin to take off");

                // drop position from a point on screen
                customizer.UpdateLayout();
                Check(customizer.InsertIndexAt(ToolbarCustomizer.Zone.Left, new Point(0, 0)) == 0, "dropping at the start of a side lands first");
                Check(customizer.InsertIndexAt(ToolbarCustomizer.Zone.Left, new Point(5000, 5000)) == customizer.LeftSide.Count, "dropping past the end lands last");

                // Add divider (0.1.7): a labelled button and the toolbar's right-click menu
                customizer.Reset();
                int dividersBefore = customizer.LeftSide.Count(x => x == ToolbarLayout.Divider);
                Check(FindChildren<System.Windows.Controls.Button>(customizer).Any(x => System.Windows.Automation.AutomationProperties.GetName(x) == "Add divider" && x.IsVisible), "the customise window has an Add divider button");
                Check(customizer.AddDivider(), "Add divider adds one");
                int added = customizer.LeftSide.Count(x => x == ToolbarLayout.Divider);
                Check(added == dividersBefore + 1 && settings.EditorToolbarLeft != null, "and it's saved on the left side (" + added + " dividers)");
                var leftNow = customizer.LeftSide.ToList();
                bool validSpots = true;
                for (int i = 0; i < leftNow.Count; i++)
                    if (leftNow[i] == ToolbarLayout.Divider && (i == 0 || i == leftNow.Count - 1 || leftNow[i - 1] == ToolbarLayout.Divider)) validSpots = false;
                Check(validSpots, "it lands between two buttons, never at an end or beside another divider");
                Check(customizer.HintText.StartsWith("Divider added"), "and the hint says to drag it into place (" + customizer.HintText + ")");
                string afterId = customizer.LeftSide.First(x => x != ToolbarLayout.Divider);
                Check(customizer.AddDivider(afterId) && customizer.LeftSide[customizer.LeftSide.ToList().IndexOf(afterId) + 1] == ToolbarLayout.Divider, "right-click > Add divider here puts one right after that button");
                Check(editor.ToolbarItemAt(editor.ToolbarItem("save")) == "save", "the toolbar knows which button was right-clicked");
                var full = new System.Collections.Generic.List<string> { "a", ToolbarLayout.Divider, "b" };
                Check(ToolbarLayout.DividerSpot(full, 2) == -1 && ToolbarLayout.DividerSpot(new[] { "a", "b", "c" }, 3) == 2, "no divider goes where there's no room, and one past the end moves inside");

                customizer.Reset();
                Check(settings.EditorToolbarLeft == null && settings.EditorToolbarRight == null && settings.EditorToolbarPinned == null, "Reset to default forgets the custom layout and pins");
                editor.Width = 1900;
                for (int i = 0; i < 5; i++) Pump();
                Check(editor.ToolbarShown.SequenceEqual(shown), "and the editor's toolbar is back as it was");
            }
            finally
            {
                customizer?.Close();
                editor.DiscardAndClose();
                settings.EditorToolbarLeft = savedLeft;
                settings.EditorToolbarRight = savedRight;
                settings.EditorToolbarPinned = savedPins;
            }
        }
    }
}
