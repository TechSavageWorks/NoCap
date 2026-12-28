using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using NoCap.Capture;
using NoCap.Editor;
using DRect = System.Drawing.Rectangle;
using Keys = System.Windows.Forms.Keys;

namespace NoCap
{
    // The NoCap Editor on its own, panning, remote-window shortcuts, naming by host, the capture outline and scrolling directions.
    internal static partial class SelfTest
    {
        private static void TestNextRelease(AppSettings settings)
        {
            TestColourPicker();
            RemoteShortcuts();
            NamingByHost();
            ScrollSettings();
            OutlineAndDim();
            JoinedColumns();
            ExplorerEntry();
            StandaloneEditor(settings);
            EditorPanning(settings);
            SmallCaptureWindow(settings);
        }

        private static void RemoteShortcuts()
        {
            Check(RemoteKeyHook.IsRemoteApp("ScreenConnect.WindowsClient", RemoteKeyHook.DefaultApps), "ScreenConnect counts as a remote window");
            Check(RemoteKeyHook.IsRemoteApp("MSTSC", RemoteKeyHook.DefaultApps), "Remote Desktop counts, whatever the case");
            Check(!RemoteKeyHook.IsRemoteApp("notepad", RemoteKeyHook.DefaultApps) && !RemoteKeyHook.IsRemoteApp("", RemoteKeyHook.DefaultApps), "other apps don't");

            HotkeyGesture.TryParse("PrintScreen", out var prt);
            HotkeyGesture.TryParse("Ctrl+PrintScreen", out var ctrlPrt);
            int region = 0, full = 0;
            var bindings = new List<KeyValuePair<HotkeyGesture, Action>>
            {
                new KeyValuePair<HotkeyGesture, Action>(prt, () => region++),
                new KeyValuePair<HotkeyGesture, Action>(ctrlPrt, () => full++),
            };
            using (var hook = new RemoteKeyHook(() => true, () => RemoteKeyHook.DefaultApps, () => bindings))
            {
                var none = (false, false, false, false);
                var ctrl = (true, false, false, false);
                Check(hook.Decide(Keys.PrintScreen, true, none), "PrtScn is taken from the remote window");
                Check(hook.Decide(Keys.PrintScreen, true, none), "its auto-repeat is taken too");
                Check(hook.IsHeld(Keys.PrintScreen), "and it counts as held (for hold to capture)");
                Check(hook.Decide(Keys.PrintScreen, false, none) && !hook.IsHeld(Keys.PrintScreen), "its release is taken, so the remote side never sees half a press");
                Check(!hook.Decide(Keys.PrintScreen, false, none), "a release NoCap didn't take goes through");
                Check(!hook.Decide(Keys.A, true, none) && !hook.Decide(Keys.A, false, none), "other keys go to the remote computer");
                Check(!hook.Decide(Keys.PrintScreen, true, (false, true, false, false)), "PrtScn with modifiers NoCap doesn't use goes through");
                Check(hook.Decide(Keys.PrintScreen, true, ctrl), "Ctrl+PrtScn is taken for its own shortcut");
                hook.Decide(Keys.PrintScreen, false, ctrl);
                for (int i = 0; i < 5; i++) Pump();
                Check(region == 1 && full == 1 && hook.Taken == 2, "each shortcut ran once (" + region + ", " + full + ", " + hook.Taken + ")");
            }
        }

        private static void NamingByHost()
        {
            Check(CaptureInfoBuilder.RemoteHost("ScreenConnect.WindowsClient", "OFFICE-DC1 - ScreenConnect") == "OFFICE-DC1", "the remote computer comes from ScreenConnect's title");
            Check(CaptureInfoBuilder.RemoteHost("mstsc", "OFFICE-DC1.example.com - Remote Desktop Connection") == "OFFICE-DC1.example.com", "and from Remote Desktop's");
            Check(CaptureInfoBuilder.RemoteHost("vmconnect", "SRV-TEST on HYPERV1 - Virtual Machine Connection") == "SRV-TEST", "Hyper-V gives the machine, not the host");
            Check(CaptureInfoBuilder.RemoteHost("mstsc", "Remote Desktop Connection") == null, "an unconnected client has no remote computer");
            Check(CaptureInfoBuilder.RemoteHost("notepad", "notes - Notepad") == null, "an ordinary window has none");

            var now = new DateTime(2026, 12, 5, 13, 45, 10);
            var remote = new CaptureInfo { AppName = "ScreenConnect", Host = "OFFICE-DC1", WindowTitle = "OFFICE-DC1 - ScreenConnect", Mode = "Region" };
            var local = new CaptureInfo { AppName = "Notepad", WindowTitle = "a:b*c?.txt - Notepad", Mode = "Region" };
            Check(ImageFiles.NameFromPattern(null, remote, now) == "OFFICE-DC1 2026-12-05 13.45.10", "by default a capture is named for the remote computer");
            Check(ImageFiles.NameFromPattern(null, local, now) == "Notepad 2026-12-05 13.45.10", "otherwise for the app");
            Check(ImageFiles.NameFromPattern(null, null, now) == "NoCap 2026-12-05 13.45.10", "with nothing known, NoCap");
            Check(ImageFiles.NameFromPattern("{title}", local, now) == "a b c .txt - Notepad", "characters Windows won't take in a name are replaced");
            Check(ImageFiles.NameFromPattern("{host}", local, now) == "NoCap 2026-12-05 13.45.10", "an empty name falls back to NoCap and the time");
            Check(ImageFiles.NameFromPattern(ImageFiles.ClassicNamePattern, remote, now) == "NoCap 2026-12-05 13.45.10", "the classic pattern still works");
            Check(ImageFiles.NameFromPattern("{title} {title} {title} {title} {title}", new CaptureInfo { WindowTitle = new string('x', 300) }, now).Length <= 150, "long names are cut to 150 characters");
        }

        private static void ScrollSettings()
        {
            var s = new AppSettings();
            Check(s.DimOutsideCaptureArea && s.EffectiveScrollDirection == "Down", "new settings dim outside the area and scroll down");
            s.ScrollDirection = null; s.ScrollHorizontal = true;
            Check(s.EffectiveScrollDirection == "Right", "older settings' horizontal choice still means right");
            s.ScrollDirection = "Both";
            Check(s.EffectiveScrollDirection == "Both", "down and right can be chosen");
            s.ScrollDirection = "Sideways";
            Check(s.EffectiveScrollDirection == "Right", "an unknown value falls back to the older choice");
            Check(CaptureModes.Handles(CaptureAction.ScrollingManual) && HotkeyManager.Describe(CaptureAction.ScrollingManual) != CaptureAction.ScrollingManual.ToString(),
                "the scroll-it-yourself capture is routed and described");
            Check(CapturePresets.Actions.Contains(CaptureAction.ScrollingManual), "a preset can run it");
            // v0.1.11: "Scrolling capture" follows your own mouse wheel by default; NoCap scrolling it is a choice
            var fresh = new AppSettings();
            Check(!fresh.ScrollsItself && fresh.IsManualScroll(CaptureAction.Scrolling), "scrolling capture is scroll-it-yourself by default");
            var older = AppSettings.FromJson("{\"Theme\":\"Dark\"}");
            Check(older != null && !older.ScrollsItself, "settings from an older NoCap get the mouse-wheel default");
            fresh.ScrollMode = "Auto";
            Check(fresh.Clone().ScrollsItself && !fresh.IsManualScroll(CaptureAction.Scrolling), "NoCap scrolling it can be chosen and is kept");
            Check(fresh.IsManualScroll(CaptureAction.ScrollingManual) && !new AppSettings().IsManualScroll(CaptureAction.ScrollingAuto),
                "the explicit scroll-it-yourself and NoCap-scrolls captures ignore the setting");
            fresh.ScrollMode = "Sideways";
            Check(!fresh.ScrollsItself, "an unknown mode means you scroll");
            Check(CaptureModes.Handles(CaptureAction.ScrollingAuto) && HotkeyManager.Describe(CaptureAction.ScrollingAuto) != CaptureAction.ScrollingAuto.ToString()
                && CapturePresets.Actions.Contains(CaptureAction.ScrollingAuto) && AppSettings.HoldChoices.Contains(CaptureAction.ScrollingAuto),
                "the NoCap-scrolls capture is routed, described, and can be a preset or the hold action");
            Check(CaptureModesTray.OtherScrollAction(new AppSettings()) == CaptureAction.ScrollingAuto && CaptureModesTray.OtherScrollAction(fresh.Clone()) == CaptureAction.ScrollingAuto,
                "menus offer NoCap scrolling as the other way by default");
            fresh.ScrollMode = "Auto";
            Check(CaptureModesTray.OtherScrollAction(fresh) == CaptureAction.ScrollingManual, "and scroll-it-yourself when NoCap scrolls by default");
        }

        private static void OutlineAndDim()
        {
            var screen = new DRect(0, 0, 100, 80);
            var hole = new DRect(10, 20, 30, 40);
            var parts = AreaMarker.Around(screen, hole).ToList();
            long area = parts.Sum(r => (long)r.Width * r.Height);
            Check(parts.Count == 4 && area == 100 * 80 - 30 * 40 && parts.All(r => !r.IntersectsWith(hole)), "the dim covers everything but the area (" + parts.Count + " parts)");
            Check(AreaMarker.Around(screen, new DRect(0, 0, 100, 80)).Count() == 0, "a full-screen area leaves nothing to dim");
            Check(AreaMarker.Around(screen, new DRect(200, 200, 10, 10)).Single() == screen, "an area off this screen dims all of it");

            var vs = ScreenCapture.VirtualScreen;
            var a = new DRect(vs.X + 100, vs.Y + 100, 200, 120);
            // one of NoCap's own windows in front, put there by a real click, as when the user starts the capture from it:
            // the outline and the dim must leave it in front (the TopMost property used to activate them)
            var front = ScFrontWindow(new DRect(vs.X + 400, vs.Y + 300, 240, 140));
            using (var marker = new AreaMarker(a, true))
            {
                var before = Native.GetForegroundWindow();
                marker.Show();
                for (int i = 0; i < 5; i++) Pump();
                ScPumpFor(150);
                var after = Native.GetForegroundWindow();
                Check(before == front.Handle && after == front.Handle, "the outline and dim leave the window in front where it was (before: " + ScWindowName(before) + ", after: " + ScWindowName(after) + ")");
                Check(marker.DimPanels >= 1, "dim panels are shown around the area (" + marker.DimPanels + ")");
                if (Environment.OSVersion.Version.Build >= 19041) Check(marker.Excluded, "the outline is left out of captures");
                else Skip("leaving windows out of captures needs Windows 10 2004 or later");
                marker.SetPaused(true);
            }
            using (var marker = new AreaMarker(a, false)) { marker.Show(); Check(marker.DimPanels == 0, "with dimming off, only the outline shows"); }
            front.Window.Close();
        }

        private static void JoinedColumns()
        {
            // a page 100 wide and up to 50 tall, seen 40 wide; columns start at 0, 30 and 60
            int pageW = 100, frameW = 40;
            Func<int, int, int> page = (x, y) => unchecked((int)0xFF000000) | (x * 2 << 16) | (y * 4 << 8) | ((x * 7 + y) & 0xFF);
            StitchResult Column(int left, int height)
            {
                var px = new int[frameW * height];
                for (int y = 0; y < height; y++) for (int x = 0; x < frameW; x++) px[y * frameW + x] = page(left + x, y);
                return new StitchResult { Width = frameW, Height = height, Pixels = px, Frames = 2 };
            }
            var across = new StitchResult { Width = pageW, Height = 50 };
            across.Shifts.AddRange(new[] { 30, 30 });
            var joined = ScrollingCapture.JoinColumns(new[] { Column(0, 50), Column(30, 50), Column(60, 40) }, across, frameW);
            bool same = true;
            for (int y = 0; y < 40 && same; y++) for (int x = 0; x < pageW; x++) if (joined.Pixels[y * joined.Width + x] != page(x, y)) { same = false; break; }
            Check(joined.Width == pageW && joined.Height == 50 && same, "columns join side by side into the whole page (" + joined.Width + " x " + joined.Height + ")");
            Check(joined.Pixels[45 * joined.Width + 90] == unchecked((int)0xFFFFFFFF), "a shorter column is padded with white");
            var one = Column(0, 30);
            Check(ScrollingCapture.JoinColumns(new[] { one }, across, frameW) == one, "a single column is used as it is");
        }

        private static void ExplorerEntry()
        {
            const string key = @"Software\Classes\NoCapSelfTest\shell\NoCap.Edit";
            string exe = AppPaths.ExecutablePath;
            try
            {
                Check(ExplorerVerb.Command(@"C:\Apps\NoCap.exe") == "\"C:\\Apps\\NoCap.exe\" --editor \"%1\"", "Edit with NoCap opens the picture in the editor");
                Check(!ExplorerVerb.IsAdded(key) && ExplorerVerb.Target(key) == null, "nothing is there to begin with");
                Check(ExplorerVerb.Add(exe, key) && ExplorerVerb.IsAdded(key) && string.Equals(ExplorerVerb.Target(key), exe, StringComparison.OrdinalIgnoreCase), "it can be added for this copy of NoCap");
                Check(ExplorerVerb.Remove(key) && !ExplorerVerb.IsAdded(key), "and removed again");
                Check(NoCapApp.EditorFileArgs(new[] { "--editor", exe.Replace("NoCap.exe", "missing.png") }).Count == 0, "a missing picture isn't opened");
                string png = Path.Combine(WorkDir("next"), "edit with.png");
                Save(SampleImage(40, 30), png);
                Check(NoCapApp.EditorFileArgs(new[] { "--editor", png }).SequenceEqual(new[] { png }), "the picture after --editor is opened");
            }
            finally { try { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(@"Software\Classes\NoCapSelfTest", false); } catch { } }
        }

        private static void StandaloneEditor(AppSettings settings)
        {
            var start = EditorWindow.StartCapture;
            var requests = new List<CaptureAction>();
            EditorWindow.StartCapture = a => requests.Add(a);
            EditorWindow editor = null;
            try
            {
                editor = EditorWindow.OpenStandalone(settings, null);
                editor.Left = -20000;
                for (int i = 0; i < 5; i++) Pump();
                Check(editor.TabCount == 1 && editor.CurrentIsBlank, "the editor opens on its own with a blank picture");
                Check(editor.CaptureButtonShown, "it has a Capture button");
                Check(EditorWindow.OpenStandalone(settings, null) == editor, "opening it again brings the same window forward");
                string png = Path.Combine(WorkDir("next"), "opened.png");
                Save(SampleImage(120, 90), png);
                editor.OpenFile(png);
                for (int i = 0; i < 5; i++) Pump();
                Check(editor.TabCount == 1 && !editor.CurrentIsBlank, "opening a picture replaces the untouched blank tab");
                editor.NewImage();
                Check(editor.TabCount == 2 && editor.CurrentIsBlank, "Ctrl+N adds a blank picture");
            }
            finally
            {
                editor?.DiscardAndClose();
                EditorWindow.StartCapture = start;
            }
        }

        private static void EditorPanning(AppSettings settings)
        {
            var editor = new EditorWindow(SampleImage(1600, 1200), null, "Pan", settings, null) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, ShowActivated = false, Width = 700, Height = 520 };
            try
            {
                editor.Show();
                for (int i = 0; i < 20; i++) Pump();   // the first fit-to-window runs once the window has rendered
                editor.ZoomTo(2);
                for (int i = 0; i < 10; i++) Pump();
                editor.UpdateLayout();
                var room = editor.ScrollRoom;
                var before = editor.ScrollOffset;
                Check(!editor.SpacePanReady && !editor.IsPanning, "nothing pans until Space or the middle button is held");
                editor.BeginPan(new Point(400, 300), MouseButton.Middle);
                editor.PanTo(new Point(300, 220));
                for (int i = 0; i < 5; i++) Pump();
                var after = editor.ScrollOffset;
                Check(editor.IsPanning && Math.Abs(after.X - before.X - 100) < 1 && Math.Abs(after.Y - before.Y - 80) < 1,
                    "dragging moves the picture with the pointer (" + (after - before) + ", room " + room + ")");
                editor.PanTo(new Point(100000, 100000));
                for (int i = 0; i < 5; i++) Pump();
                Check(editor.ScrollOffset.X == 0 && editor.ScrollOffset.Y == 0, "panning stops at the picture's edge");
                editor.EndPan();
                Check(!editor.IsPanning && editor.Tabs[0].Items.Count == 0, "letting go ends the pan without drawing anything");
            }
            finally { editor.DiscardAndClose(); }
        }

        private static void SmallCaptureWindow(AppSettings settings)
        {
            var editor = new EditorWindow(SampleImage(120, 60), null, "Small", settings, null) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, ShowActivated = false };
            try
            {
                var work = SystemParameters.WorkArea;
                Check(Math.Abs(editor.Width - editor.MinWidth) < 1 && Math.Abs(editor.Height - editor.MinHeight) < 1,
                    "a small capture opens the editor at its minimum size, not a wide empty window (" + Math.Round(editor.Width) + " x " + Math.Round(editor.Height) + ")");
                Check(editor.MinWidth >= 560 && editor.MinHeight >= 460, "the editor can't be shrunk past its minimum size");
                editor.Show();
                editor.Width = editor.MinWidth;
                for (int i = 0; i < 10; i++) Pump();
                editor.UpdateLayout();
                int narrow = editor.ToolbarOverflow.Count;
                Check(editor.ToolbarMoreShown && narrow > 0, "a narrow editor puts the rest of the toolbar under More (" + narrow + ")");
                editor.Width = Math.Max(1900, work.Width);
                for (int i = 0; i < 10; i++) Pump();
                editor.UpdateLayout();
                Check(editor.ToolbarOverflow.Count < narrow, "a wider editor brings buttons back out of More (" + narrow + " -> " + editor.ToolbarOverflow.Count + ")");
            }
            finally { editor.DiscardAndClose(); }
        }
    }
}
