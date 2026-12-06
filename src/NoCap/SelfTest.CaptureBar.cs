using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using NoCap.Capture;
using NoCap.Themes;
using Drawing = System.Drawing;

namespace NoCap
{
    // v0.1.42: the capture bar, a small bar at the edge of the screen with every kind of capture (Capture/CaptureBarWindow.cs).
    internal static partial class SelfTest
    {
        private static void TestCaptureBar(AppSettings settings)
        {
            // settings: on by default at the top centre, kept through a save, and an older settings file turns it on too
            var fresh = new AppSettings();
            Check(fresh.CaptureBar && fresh.CaptureBarEdge == "Top" && Math.Abs(fresh.CaptureBarPosition - 0.5) < 1e-9 && fresh.CaptureBarDelay == 0 && !fresh.CaptureBarKeepOpen,
                "the capture bar is on by default, at the top centre, no delay, folding away");
            var old = AppSettings.FromJson("{\"SchemaVersion\":1,\"Theme\":\"Light\"}");
            Check(old.CaptureBar && old.CaptureBarEdge == "Top", "settings from before the capture bar get it switched on at the top");
            var round = new AppSettings { CaptureBar = false, CaptureBarEdge = "Left", CaptureBarPosition = 0.25, CaptureBarDelay = 5, CaptureBarKeepOpen = true }.Clone();
            Check(!round.CaptureBar && round.CaptureBarEdge == "Left" && Math.Abs(round.CaptureBarPosition - 0.25) < 1e-9 && round.CaptureBarDelay == 5 && round.CaptureBarKeepOpen, "its settings survive a save and load");
            Check(CaptureBarWindow.NormalizeEdge("bottom") == "Bottom" && CaptureBarWindow.NormalizeEdge("sideways") == "Top" && CaptureBarWindow.NormalizeEdge(null) == "Top", "an unknown edge falls back to the top");

            // placement and snapping (pure functions)
            var wa = new Drawing.Rectangle(0, 0, 1920, 1040);
            Check(CaptureBarWindow.Position(wa, "Top", 0.5, 200, 50) == new Drawing.Point(860, 0), "top: centred on its place along the edge, against the top");
            Check(CaptureBarWindow.Position(wa, "Bottom", 0.5, 200, 50) == new Drawing.Point(860, 990), "bottom: sits on the taskbar's edge (working area)");
            Check(CaptureBarWindow.Position(wa, "Left", 0.5, 60, 400) == new Drawing.Point(0, 320) && CaptureBarWindow.Position(wa, "Right", 0.5, 60, 400) == new Drawing.Point(1860, 320), "left and right: against the side, centred");
            Check(CaptureBarWindow.Position(wa, "Top", 1.0, 200, 50) == new Drawing.Point(1720, 0) && CaptureBarWindow.Position(wa, "Top", -3, 200, 50) == new Drawing.Point(0, 0), "never past the screen's ends");
            var second = new Drawing.Rectangle(1920, 0, 1280, 984);
            Check(CaptureBarWindow.Position(second, "Right", 0.5, 60, 400).X == 3140, "on a second screen it uses that screen's edge");
            Check(CaptureBarWindow.Snap(wa, new Drawing.Point(900, 10)) == ("Top", 900 / 1920.0), "a drop near the top docks at the top where it was let go");
            Check(CaptureBarWindow.Snap(wa, new Drawing.Point(15, 520)).Edge == "Left" && CaptureBarWindow.Snap(wa, new Drawing.Point(1900, 100)).Edge == "Right" && CaptureBarWindow.Snap(wa, new Drawing.Point(960, 1000)).Edge == "Bottom",
                "drops near the other edges dock there");

            // the real bar, with a fake app behind it
            var s = settings.Clone();
            s.CaptureBar = true; s.CaptureBarEdge = "Top"; s.CaptureBarPosition = 0.5; s.CaptureBarScreen = ""; s.CaptureBarDelay = 0; s.CaptureBarKeepOpen = false;
            s.CaptureFolder = WorkDir("capture-bar");
            foreach (var f in Directory.GetFiles(s.CaptureFolder)) File.Delete(f);
            var runs = new List<(CaptureAction Action, int Delay)>();
            var opened = new List<string>();
            int saves = 0, turnedOff = 0;
            bool busy = false, canRecord = true;
            var host = new CaptureBarHost
            {
                Capture = (a, d) => runs.Add((a, d)),
                CanRun = a => canRecord || (a != CaptureAction.RecordVideo && a != CaptureAction.RecordGif),
                Busy = () => busy,
                OpenEditor = () => opened.Add("editor"),
                OpenLibrary = () => opened.Add("library"),
                OpenSettings = () => opened.Add("settings"),
                OpenFolder = () => opened.Add("folder"),
                OpenFile = p => opened.Add("file:" + Path.GetFileName(p)),
                Save = () => saves++,
                TurnOff = () => turnedOff++,
            };
            ThemeManager.Apply(ThemeManager.Dark);
            var bar = new CaptureBarWindow(s, host);
            var before = Native.GetForegroundWindow();
            try
            {
                bar.Show();
                for (int i = 0; i < 4; i++) Pump();
                var screen = CaptureBarWindow.FindScreen("").WorkingArea;
                var b = bar.LastBounds;
                Check(bar.Handle != IntPtr.Zero && bar.IsVisible && !bar.Expanded, "it starts as a small tab");
                Check(b.Width > 20 && b.Width < 120 && b.Height > 8 && b.Height < 40, "the tab is small (" + b.Width + " x " + b.Height + " pixels)");
                Check(b.Top == screen.Top && Math.Abs(b.Left + b.Width / 2 - (screen.Left + screen.Width / 2)) <= 2, "at the top centre of the main screen (" + b + " in " + screen + ")");
                int ex = bar.ExStyle;
                Check((ex & Native.WS_EX_NOACTIVATE) != 0 && (ex & Native.WS_EX_TOOLWINDOW) != 0 && bar.Topmost, "it never takes the focus, stays off the taskbar and Alt+Tab, and stays on top");
                Check(Native.GetForegroundWindow() != bar.Handle, "showing it leaves the window you were in active");
                Check(bar.Excluded == NoCap.Recording.CaptureExclusion.Supported, NoCap.Recording.CaptureExclusion.Supported ? "it is left out of captures and recordings" : "older Windows: it hides while capturing instead");

                // opens when the pointer comes near, folds away after it leaves
                var tabCentre = new Drawing.Point(b.Left + b.Width / 2, b.Top + b.Height / 2);
                GetCursorPos(out var oldCursor);
                SetCursorPos(tabCentre.X, tabCentre.Y);
                WaitFor(() => bar.Expanded, 1500);
                Check(bar.Expanded, "pointing at the tab opens the bar");
                var open = bar.LastBounds;
                Check(open.Width > 400 && open.Height >= 50 && open.Height < 80, "open, it is a row of buttons (" + open.Width + " x " + open.Height + ")");
                Check(open.Top == screen.Top && Math.Abs(open.Left + open.Width / 2 - (screen.Left + screen.Width / 2)) <= 2, "it opens in place, still against the top edge");
                Check(Native.GetForegroundWindow() != bar.Handle, "opening it doesn't take the focus either");
                SetCursorPos(screen.Left + screen.Width / 2, screen.Top + screen.Height / 2);
                WaitFor(() => !bar.Expanded, 2500);
                Check(!bar.Expanded && bar.LastBounds.Width < 120, "it folds back into the tab once the pointer leaves");
                SetCursorPos(oldCursor.X, oldCursor.Y);

                bar.Expand(); Pump();
                var ids = bar.Buttons.Keys.ToList();
                Check(new[] { "region", "window", "screen", "scrolling", "video", "gif", "delay", "recent", "editor", "library", "more" }.All(ids.Contains), "buttons: " + string.Join(", ", ids));
                Check(bar.Buttons.Values.All(x => !string.IsNullOrEmpty(CaptureBarWindow.LabelOf(x)) && x.ToolTip is string), "every button has a label and a tip");

                // each capture button runs its capture, hides the bar and brings it back when the capture is over
                void Press(string id) => bar.Buttons[id].RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                busy = true;
                Press("region"); Pump();
                Check(runs.LastOrDefault() == (CaptureAction.Region, 0), "Region starts a region capture");
                Check(!bar.IsVisible && bar.WaitingForCapture, "the bar hides while the capture runs");
                WaitMs(900);
                Check(!bar.IsVisible, "and stays hidden while the capture is still open");
                busy = false;
                WaitFor(() => bar.IsVisible, 2000);
                Check(bar.IsVisible && !bar.Expanded, "it comes back, folded, once the capture is over");
                Check(Native.GetForegroundWindow() != bar.Handle, "coming back doesn't take the focus");

                var expect = new Dictionary<string, CaptureAction>
                {
                    ["window"] = CaptureAction.ActiveWindow, ["screen"] = CaptureAction.FullScreen, ["scrolling"] = CaptureAction.Scrolling,
                    ["video"] = CaptureAction.RecordVideo, ["gif"] = CaptureAction.RecordGif,
                };
                foreach (var kv in expect)
                {
                    bar.Expand(); Pump();
                    Press(kv.Key); Pump();
                    Check(runs.LastOrDefault().Action == kv.Value, CaptureBarWindow.LabelOf(bar.Buttons[kv.Key]) + " runs " + kv.Value);
                    WaitFor(() => bar.IsVisible, 2000);
                }

                // the delay button cycles off, 3, 5, 10 and applies to pictures, not to recordings (they count down themselves)
                bar.Expand(); Pump();
                int savesBefore = saves;
                Press("delay"); Pump();
                Check(s.CaptureBarDelay == 3 && saves > savesBefore && CaptureBarWindow.LabelOf(bar.Buttons["delay"]) == "3 s delay" && bar.Buttons["delay"].IsChecked == true, "the clock button sets a 3 second delay and shows it");
                Press("region"); Pump();
                Check(runs.Last() == (CaptureAction.Region, 3), "a region capture from the bar then waits 3 seconds");
                WaitFor(() => bar.IsVisible, 2000);
                bar.Expand(); Pump();
                Press("video"); Pump();
                Check(runs.Last() == (CaptureAction.RecordVideo, 0), "recordings ignore it (they have their own countdown)");
                WaitFor(() => bar.IsVisible, 2000);
                bar.Expand(); Pump();
                Press("delay"); Press("delay"); Pump();
                Check(s.CaptureBarDelay == 10, "then 5, then 10 seconds");
                Press("delay"); Pump();
                Check(s.CaptureBarDelay == 0 && CaptureBarWindow.LabelOf(bar.Buttons["delay"]) == "No delay" && bar.Buttons["delay"].IsChecked != true, "and back to no delay");

                Press("editor"); Press("library"); Pump();
                Check(opened.Contains("editor") && opened.Contains("library"), "Editor and Library open those windows");

                // recent captures: newest first, a click opens it in the editor
                for (int i = 0; i < 3; i++)
                {
                    string path = Path.Combine(s.CaptureFolder, "Bar sample " + i + ".png");
                    Save(SampleImage(320 + i * 40, 200), path);
                    File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(i - 10));
                }
                bar.Expand(); Pump();
                Press("recent"); Pump();
                Check(bar.RecentPopup != null && bar.RecentPopup.IsOpen && bar.Buttons["recent"].IsChecked == true, "Recent opens a panel under the bar");
                Wait(bar.RecentLoaded); Pump();
                var items = bar.RecentItems.ToList();
                Check(items.Count == 3 && (string)items[0].Tag == Path.Combine(s.CaptureFolder, "Bar sample 2.png"), "it lists the latest captures, newest first (" + items.Count + ")");
                if (items.Count > 0) { items[0].RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); Pump(); }
                Check(opened.Contains("file:Bar sample 2.png") && !bar.RecentPopup.IsOpen, "clicking one opens it in the editor and closes the panel");

                // More: the other captures and the bar's own options
                bar.Expand(); Pump();
                Press("more"); Pump();
                var menu = bar.MoreMenu;
                Check(menu != null && menu.IsOpen, "More opens a menu");
                Check(menu != null && new[] { "multi", "fixed", "last", "open", "dock", "keep", "settings", "hide" }.All(id => Editor.NcMenu.Find(menu, id) != null), "with more captures, Dock at, Keep it open, settings and Hide");
                if (menu != null)
                {
                    Click(Editor.NcMenu.Find(menu, "multi")); Pump();
                    Check(runs.Last().Action == CaptureAction.MultiRegion, "Capture several areas runs from it");
                    WaitFor(() => bar.IsVisible, 2000);
                    menu.IsOpen = false;
                }

                // other edges: down the side, across the bottom (a capture from the menu folded it, so open it first)
                bar.SetEdge("Left"); Pump();
                Check(bar.LastBounds.Left == screen.Left && bar.LastBounds.Height > bar.LastBounds.Width, "folded at the left, the tab stands upright against the side (" + bar.LastBounds + ")");
                bar.Expand(); Pump();
                var left = bar.LastBounds;
                Check(left.Left == screen.Left && left.Height > left.Width * 3 && Math.Abs(left.Top + left.Height / 2 - (screen.Top + screen.Height / 2)) <= 2, "docked at the left, the buttons run down the side (" + left + ")");
                bar.SetEdge("Right"); Pump();
                Check(bar.LastBounds.Right == screen.Right, "docked at the right it sits against the right edge");
                bar.SetEdge("Bottom"); Pump();
                Check(bar.LastBounds.Bottom == screen.Bottom && bar.LastBounds.Width > bar.LastBounds.Height, "docked at the bottom it sits on the taskbar's edge");
                bar.DropAt(new Drawing.Point(screen.Left + screen.Width / 4, screen.Top + 5)); Pump();
                var lb = bar.LastBounds;
                Check(s.CaptureBarEdge == "Top" && Math.Abs(s.CaptureBarPosition - 0.25) < 0.01 && lb.Location == CaptureBarWindow.Position(screen, "Top", 0.25, lb.Width, lb.Height),
                    "dragged to a quarter of the way along the top, it docks there (" + s.CaptureBarPosition + ")");

                // keep open
                bar.SetKeepOpen(true); Pump();
                bar.Collapse(); Pump();
                Check(bar.Expanded && s.CaptureBarKeepOpen, "Keep it open stops it folding away");
                bar.SetKeepOpen(false); bar.Collapse(); Pump();
                Check(!bar.Expanded, "and turning that off folds it again");

                // no recording on this PC: no recording buttons
                canRecord = false;
                bar.Refresh(); bar.Expand(); Pump();
                Check(bar.Buttons["video"].Visibility != Visibility.Visible && bar.Buttons["gif"].Visibility != Visibility.Visible, "without recording, Video and GIF are left off");
                canRecord = true;
                bar.Refresh(); Pump();

                // pictures for the README, and both themes draw
                s.CaptureBarEdge = "Top"; s.CaptureBarPosition = 0.5;
                bar.Refresh(); bar.Expand(); Pump();
                var dark = Render(bar);
                Check(dark.PixelWidth > 400, "the bar draws in the dark theme");
                Directory.CreateDirectory(Path.Combine(_dir, "images"));
                Save(dark, Path.Combine(_dir, "images", "capture-bar.png"));
                ThemeManager.Apply(ThemeManager.Light); Pump();
                Check(Render(bar).PixelWidth > 400, "and in the light theme");
                ThemeManager.Apply(ThemeManager.Dark); Pump();
            }
            finally { bar.Close(); Pump(); }

            // the app: Settings > Capture picks the bar, the widget, both or neither, and the tray has an item for it
            var app = Application.Current as NoCapApp;
            if (app == null) { Skip("capture bar setting: no app"); return; }
            bool was = app.Settings.CaptureBar, wasWidget = app.Settings.CaptureWidget;
            var sw = new SettingsWindow(app) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, ShowActivated = false };
            try
            {
                sw.Show(); sw.Navigate("capture"); Pump();
                var box = FindAll<ComboBox>(sw).FirstOrDefault(c => (c.Tag as string) == "capture-launchers");
                Check(box != null, "Settings > Capture has a Show choice: both, the bar, the widget or neither");
                if (box != null)
                {
                    void Pick(string tag) { box.SelectedItem = box.Items.OfType<ComboBoxItem>().First(i => (string)i.Tag == tag); Pump(); Pump(); }
                    Pick("Widget");
                    Check(!app.Settings.CaptureBar && app.CaptureBarWindow == null && app.Settings.CaptureWidget && app.CaptureWidgetWindow != null, "the widget alone: the bar closes and the widget opens");
                    Pick("Bar");
                    Check(app.Settings.CaptureBar && app.CaptureBarWindow != null && app.CaptureBarWindow.IsVisible && !app.Settings.CaptureWidget && app.CaptureWidgetWindow == null, "the bar alone: the bar shows and the widget closes");
                    Pick("Both");
                    Check(app.CaptureBarWindow != null && app.CaptureWidgetWindow != null, "both: the bar and the widget");
                    Pick("None");
                    Check(app.CaptureBarWindow == null && app.CaptureWidgetWindow == null && !app.Settings.CaptureBar && !app.Settings.CaptureWidget, "neither: both closed");
                }
            }
            finally
            {
                sw.Close();
                app.Settings.CaptureBar = false; app.ApplyCaptureBar(); // the rest of the self-test runs without a bar or widget on screen
                app.CaptureWidgetWindow?.Close();
                app.Settings.CaptureBar = was; app.Settings.CaptureWidget = wasWidget;
                Pump();
            }
        }

        private static void Click(MenuItem mi) { if (mi != null) mi.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, mi)); }

        private static void WaitFor(Func<bool> done, int timeoutMs)
        {
            var sw = Stopwatch.StartNew();
            while (!done() && sw.ElapsedMilliseconds < timeoutMs) { Pump(); Thread.Sleep(15); }
        }

        private static void WaitMs(int ms)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < ms) { Pump(); Thread.Sleep(15); }
        }

        private static IEnumerable<T> FindAll<T>(DependencyObject root) where T : DependencyObject
        {
            if (root == null) yield break;
            if (root is T t) yield return t;
            int n = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < n; i++)
                foreach (var x in FindAll<T>(System.Windows.Media.VisualTreeHelper.GetChild(root, i))) yield return x;
        }

        [StructLayout(LayoutKind.Sequential)] private struct BarPoint { public int X, Y; }
        [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
        [DllImport("user32.dll", EntryPoint = "GetCursorPos")] private static extern bool GetCursorPos(out BarPoint p);
    }
}
