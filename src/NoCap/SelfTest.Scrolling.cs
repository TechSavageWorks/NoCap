using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using NoCap.Capture;
using NoCap.Ui;
using DRect = System.Drawing.Rectangle;
using DSize = System.Drawing.Size;

namespace NoCap
{
    /// <summary>
    /// Scrolling capture v0.1.10: the moving band (fixed sidebars, headers and footers kept once), confident matching,
    /// the live preview, Enter/Stop and Esc/Cancel, and a real scrolling capture of NoCap's own Settings > Hotkeys page.
    /// </summary>
    internal static partial class SelfTest
    {
        [DllImport("user32.dll", EntryPoint = "keybd_event")] private static extern void ScKeyEvent(byte vk, byte scan, uint flags, UIntPtr extra);
        [DllImport("user32.dll", EntryPoint = "mouse_event")] private static extern void ScMouseEvent(uint flags, int dx, int dy, uint data, UIntPtr extra);

        private static void TestScrolling(AppSettings settings)
        {
            TestScrollFrames();
            ScrollPreviewPlacement();
            ScrollPreviewSetting();
            ScrollPreviewWindow();
            ScrollSettingsHotkeysPage(settings);
            ScrollKeysAndButtons(settings);
            ScrollArrowsPlacement();
        }

        // ---------------- helpers ----------------

        private static bool ScPumpUntil(Func<bool> done, int ms)
        {
            var sw = Stopwatch.StartNew();
            while (!done() && sw.ElapsedMilliseconds < ms) { Pump(); Thread.Sleep(10); }
            return done();
        }

        private static void ScPumpFor(int ms) => ScPumpUntil(() => false, ms);

        /// <summary>Holds a key for a moment (so a 30 ms poll sees it) and lets it go.</summary>
        private static void ScPress(byte vk)
        {
            ScKeyEvent(vk, 0, 0, UIntPtr.Zero);
            ScPumpFor(150);
            ScKeyEvent(vk, 0, 2 /* KEYUP */, UIntPtr.Zero);
            Pump();
        }

        // Do not pump between down and up: this must work without being seen by the old 30 ms key-state polling.
        private static void ScTap(byte vk)
        {
            ScKeyEvent(vk, 0, 0, UIntPtr.Zero);
            ScKeyEvent(vk, 0, 2 /* KEYUP */, UIntPtr.Zero);
        }

        /// <summary>A real left click at a screen point (the preview never takes focus, so this is how a person reaches it).</summary>
        /// <summary>
        /// A real click at a screen point. The press and release carry the point themselves (absolute, over the whole
        /// desktop), so a capture moving the pointer to wheel the page between the two can't send the click elsewhere.
        /// </summary>
        private static void ScClick(System.Drawing.Point p)
        {
            var vs = System.Windows.Forms.SystemInformation.VirtualScreen;
            int nx = (int)Math.Round((p.X - vs.Left) * 65535.0 / Math.Max(1, vs.Width - 1));
            int ny = (int)Math.Round((p.Y - vs.Top) * 65535.0 / Math.Max(1, vs.Height - 1));
            const uint Move = 0x0001, Down = 0x0002, Up = 0x0004, Absolute = 0x8000, Desk = 0x4000;
            CaptureNative.SetCursorPos(p.X, p.Y);
            ScPumpFor(60);
            ScMouseEvent(Move | Absolute | Desk | Down, nx, ny, 0, UIntPtr.Zero);
            ScPumpFor(40);
            ScMouseEvent(Move | Absolute | Desk | Up, nx, ny, 0, UIntPtr.Zero);
            ScPumpFor(60);
        }

        /// <summary>
        /// Makes sure the preview's buttons can be clicked: when another program's window sits on top of them (the CI
        /// machine sometimes leaves a Windows Snipping overlay up), that window is clicked away, or else the panel is
        /// moved to a clear spot on the screen first.
        /// </summary>
        private static void ScClear(ScrollPreview p)
        {
            if (p == null || p.IsDisposed) return;
            bool Clear() => CaptureNative.WindowFromPoint(ToPoint(ScCentre(p.StopButtonOnScreen))) == p.Handle
                && CaptureNative.WindowFromPoint(ToPoint(ScCentre(p.CancelButtonOnScreen))) == p.Handle;
            if (Clear()) return;
            string under = ScWindowAt(ScCentre(p.StopButtonOnScreen));
            // a snipping overlay goes away on a click: click the panel's title (which does nothing) through it
            for (int i = 0; i < 2 && !Clear(); i++)
            {
                ScClick(new System.Drawing.Point(p.Left + 20, p.Top + 14));
                ScPumpFor(300);
            }
            if (Clear()) { Line("    note: " + under + " covered the preview; one click closed it"); return; }
            var wa = System.Windows.Forms.Screen.PrimaryScreen.WorkingArea;
            foreach (var at in new[] { new System.Drawing.Point(wa.Left + 8, wa.Top + 8), new System.Drawing.Point(wa.Right - p.Width - 8, wa.Top + 8),
                new System.Drawing.Point(wa.Left + 8, wa.Bottom - p.Height - 8), new System.Drawing.Point(wa.Right - p.Width - 8, wa.Bottom - p.Height - 8) })
            {
                p.Location = at;
                ScPumpFor(80);
                if (Clear()) { Line("    note: " + under + " covered the preview's buttons, so the panel was moved to " + at + " to click them"); return; }
            }
            Line("    note: " + under + " covers the preview's buttons wherever the panel goes");
        }

        private static Native.POINT ToPoint(System.Drawing.Point p) => new Native.POINT { X = p.X, Y = p.Y };

        /// <summary>
        /// Before a capture: when another program's window lies over the window to be scrolled (the CI machine sometimes
        /// leaves a Windows Snipping overlay up, which takes the mouse wheel), click it away on the window's title bar.
        /// </summary>
        private static void ScUncover(IntPtr hwnd, DRect area)
        {
            var centre = new System.Drawing.Point(area.Left + area.Width / 2, area.Top + area.Height / 2);
            for (int i = 0; i < 2; i++)
            {
                var top = CaptureNative.GetAncestor(CaptureNative.WindowFromPoint(ToPoint(centre)), 2 /* GA_ROOT */);
                if (top == hwnd) return;
                Line("    note: " + ScWindowAt(centre) + " lay over the window to capture; clicking its title bar");
                ScClick(new System.Drawing.Point(area.Left + 80, area.Top + 10));
                ScPumpFor(300);
            }
        }

        /// <summary>What window is on top at a screen point (to explain a click that missed).</summary>
        private static string ScWindowAt(System.Drawing.Point p)
        {
            var h = CaptureNative.WindowFromPoint(new Native.POINT { X = p.X, Y = p.Y });
            return h == IntPtr.Zero ? "no window" : "\"" + Native.WindowText(h) + "\" (" + Native.ClassName(h) + ")";
        }

        private static string ScWindowName(IntPtr h) => h == IntPtr.Zero ? "none" : "\"" + Native.WindowText(h) + "\" (" + Native.ClassName(h) + ")";

        /// <summary>A plain NoCap window at <paramref name="r"/> (screen pixels), brought in front with a real click on it.</summary>
        private static (Window Window, IntPtr Handle) ScFrontWindow(DRect r)
        {
            double dpi = Dpi.Scale;
            var w = new Window { Title = "NoCap self-test window in front", WindowStyle = WindowStyle.ToolWindow, ShowInTaskbar = false, Topmost = true,
                                 WindowStartupLocation = WindowStartupLocation.Manual, Left = r.Left / dpi, Top = r.Top / dpi, Width = r.Width / dpi, Height = r.Height / dpi };
            w.Show();
            ScPumpFor(150);
            var h = new WindowInteropHelper(w).Handle;
            var b = Native.VisibleBounds(h);
            ScClick(new System.Drawing.Point(b.Left + b.Width / 2, b.Top + b.Height / 2));
            ScPumpUntil(() => Native.GetForegroundWindow() == h, 1000);
            return (w, h);
        }

        private static System.Drawing.Point ScCentre(DRect r) => new System.Drawing.Point(r.Left + r.Width / 2, r.Top + r.Height / 2);

        private static AppSettings ScSettings(AppSettings baseSettings, bool preview = true)
        {
            var s = baseSettings.Clone();
            s.ScrollDirection = "Down"; s.ScrollHorizontal = false;
            s.ShowScrollPreview = preview;
            s.ScrollStepDelayMs = 150;
            s.ScrollMaxLength = 20000;
            s.DimOutsideCaptureArea = true;
            return s;
        }

        private static bool ScNear(int a, int b)
        {
            for (int sh = 0; sh < 24; sh += 8)
                if (Math.Abs(((a >> sh) & 0xFF) - ((b >> sh) & 0xFF)) > 24) return false;
            return true;
        }

        /// <summary>
        /// How many times a strip grabbed from the screen occurs in the stitched picture at column <paramref name="atX"/>
        /// (2% of its pixels may differ). Hits on neighbouring rows count once.
        /// </summary>
        private static int ScCount(int[] img, int w, int h, int[] strip, int sw, int sh, int atX)
        {
            if (atX < 0 || atX + sw > w || sh <= 0) return -1;
            int allowed = sw * sh / 50, hits = 0, lastHit = -100;
            for (int y = 0; y + sh <= h; y++)
            {
                int bad = 0;
                for (int k = 0; k < sh && bad <= allowed; k++)
                {
                    int row = (y + k) * w + atX, srow = k * sw;
                    for (int x = 0; x < sw && bad <= allowed; x++) if (!ScNear(img[row + x], strip[srow + x])) bad++;
                }
                if (bad <= allowed) { if (y - lastHit > 3) hits++; lastHit = y; }
            }
            return hits;
        }

        private static IEnumerable<T> ScDescendants<T>(DependencyObject root) where T : DependencyObject
        {
            if (root == null) yield break;
            int n = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < n; i++)
            {
                var c = VisualTreeHelper.GetChild(root, i);
                if (c is T t) yield return t;
                foreach (var d in ScDescendants<T>(c)) yield return d;
            }
        }

        /// <summary>The screen pixels of an element (inset by a pixel so its edges don't depend on rounding).</summary>
        private static (DRect Rect, int[] Pixels) ScGrab(FrameworkElement e, double dpi)
        {
            var tl = e.PointToScreen(new Point(0, 0));
            var r = new DRect((int)Math.Ceiling(tl.X) + 1, (int)Math.Ceiling(tl.Y) + 1, (int)Math.Floor(e.ActualWidth * dpi) - 2, (int)Math.Floor(e.ActualHeight * dpi) - 2);
            if (r.Width <= 0 || r.Height <= 0) return (r, new int[0]);
            CaptureNative.FlushComposition();
            Thread.Sleep(40);
            using (var bmp = ScreenCapture.CaptureRect(r, false)) return (r, CaptureGeometry.ReadPixels(bmp));
        }

        // ---------------- placement ----------------

        private static void ScrollPreviewPlacement()
        {
            var wa = new DRect(0, 0, 1920, 1040);
            var want = new DSize(300, 520); var least = new DSize(220, 230);
            var r1 = ScrollPreview.Arrange(new DRect(100, 100, 800, 600), wa, want, least, 12, 8, out bool b1);
            Check(b1 && r1 == new DRect(912, 100, 300, 520), "preview placement: beside the area on the right, where there's most room (" + r1 + ")");
            var r2 = ScrollPreview.Arrange(new DRect(1000, 100, 800, 600), wa, want, least, 12, 8, out bool b2);
            Check(b2 && r2.Right == 988 && r2.Width == 300, "preview placement: on the left when the area is near the right edge (" + r2 + ")");
            var r3 = ScrollPreview.Arrange(new DRect(8, 50, 1904, 300), wa, want, least, 12, 8, out bool b3);
            Check(b3 && r3.Top == 362 && r3.Height == 520, "preview placement: below a wide, short area (" + r3 + ")");
            var r4 = ScrollPreview.Arrange(new DRect(0, 0, 1920, 1040), wa, want, least, 12, 8, out bool b4);
            Check(!b4 && r4.Size == least && wa.Contains(r4) && !r4.Contains(new System.Drawing.Point(960, 520)), "preview placement: a full-screen area gets a small corner panel away from its centre (" + r4 + ")");
            var rnd = new Random(7);
            bool allOk = true;
            for (int i = 0; i < 400 && allOk; i++)
            {
                int w = rnd.Next(60, 1900), h = rnd.Next(60, 1030);
                var a = new DRect(rnd.Next(0, 1920 - w), rnd.Next(0, 1040 - h), w, h);
                var r = ScrollPreview.Arrange(a, wa, want, least, 12, 8, out bool beside);
                allOk = wa.Contains(r) && r.Width >= Math.Min(least.Width, 1904) && (!beside || !r.IntersectsWith(DRect.Inflate(a, 5, 5)));
                if (!allOk) Line("    placement failed for " + a + " -> " + r);
            }
            Check(allOk, "preview placement: 400 random areas: always on the monitor, never over the area when it says beside");
        }

        private static void ScrollPreviewSetting()
        {
            Check(new AppSettings().ShowScrollPreview, "live preview while scrolling is on by default");
            Check(AppSettings.FromJson("{\"Theme\":\"Dark\"}").ShowScrollPreview, "settings from an older version get the live preview on");
            var s = new AppSettings { ShowScrollPreview = false };
            Check(!s.Clone().ShowScrollPreview, "turning the live preview off is kept");
        }

        // ---------------- the preview window on its own ----------------

        private static void ScrollPreviewWindow()
        {
            var wa = System.Windows.Forms.Screen.PrimaryScreen.WorkingArea;
            var area = new DRect(wa.Left + 20, wa.Top + 20, Math.Min(400, wa.Width / 3), Math.Min(300, wa.Height / 2));
            using (var pv = new ScrollPreview())
            {
                bool shown = pv.PlaceBeside(area);
                pv.Show();
                ScPumpFor(150);
                Check(shown && pv.Beside && !pv.Bounds.IntersectsWith(DRect.Inflate(area, 4, 4)), "live preview: opens beside the area, not over it (" + pv.Bounds + " vs " + area + ")");
                Check(pv.Bounds.Left >= area.Right, "live preview: on the side with the most room (the right)");
                Check(Native.GetForegroundWindow() != pv.Handle, "live preview: doesn't take focus from the window being scrolled");
                if (Environment.OSVersion.Version.Build >= 19041)
                {
                    Check(pv.Excluded, "live preview: Windows leaves it out of screen captures");
                    var stop = pv.StopButtonOnScreen;
                    using (var bmp = ScreenCapture.CaptureRect(new DRect(stop.Left + stop.Width / 2, stop.Top + stop.Height / 2, 1, 1), false))
                    {
                        int px = CaptureGeometry.ReadPixels(bmp)[0] & 0xFFFFFF;
                        Check(px != 0x1765C5, "live preview: a screen grab where it sits shows what's behind it (" + px.ToString("X6") + ")");
                    }
                }
                else Skip("leaving the preview out of captures needs Windows 10 2004 or later; it is only shown outside the area");

                var st = new ScrollStitcher(SfW, SfH, SfOptions());
                st.Add(SfWindow(0)); pv.UpdateFrom(st, false);
                st.Add(SfWindow(30)); pv.UpdateFrom(st, false);
                Pump();
                Check(pv.Updates == 2 && pv.ShownFrames == 2 && pv.ShownLength == st.Length && pv.CounterText.StartsWith("2 frames"),
                    "live preview: updates with the stitched picture and counter (" + pv.CounterText + ")");
                Check(pv.ShownImage != null && pv.ShownImage.Width <= pv.Width && pv.ShownImage.Height <= pv.Height, "live preview: the picture is scaled to fit the panel");
                Save(ScRenderForm(pv), Path.Combine(WorkDir("scrolling"), "preview.png"));

                ScClear(pv);
                var stopAt = ScCentre(pv.StopButtonOnScreen);
                string under = ScWindowAt(stopAt);
                ScClick(stopAt);
                Check(ScPumpUntil(() => pv.StopRequested, 3000) && !pv.CancelRequested, "live preview: a real click on Stop asks to finish with what's captured (at " + stopAt + " on " + under + ")");
                ScClick(ScCentre(pv.CancelButtonOnScreen));
                Check(ScPumpUntil(() => pv.CancelRequested, 3000), "live preview: a real click on Cancel asks to cancel");
                Check(Native.GetForegroundWindow() != pv.Handle, "live preview: clicking it doesn't take focus either");
            }
        }

        private static System.Windows.Media.Imaging.BitmapSource ScRenderForm(System.Windows.Forms.Form f)
        {
            using (var bmp = new System.Drawing.Bitmap(f.Width, f.Height))
            {
                f.DrawToBitmap(bmp, new DRect(0, 0, f.Width, f.Height));
                return CaptureGeometry.ToBgraSource(bmp);
            }
        }

        // ---------------- James's case: Settings > Hotkeys ----------------

        /// <summary>
        /// Scroll-captures NoCap's own Settings window on the Hotkeys page, made short enough to scroll, with the real
        /// capture (scroll pattern, mouse wheel, and scroll-it-yourself finished with the preview's Stop). Each hotkey row
        /// label and the sidebar's Open NoCap Editor button, grabbed from the screen, must appear exactly once, and the
        /// picture must be as tall as the window plus the distance the page scrolled. Then once more in a window so short
        /// that the sidebar wraps into two columns and the area's centre lands on it.
        /// </summary>
        private static void ScrollSettingsHotkeysPage(AppSettings settings)
        {
            var app = Application.Current as NoCapApp;
            if (app == null) { Skip("scrolling the Settings window: no app"); return; }
            var wa = System.Windows.Forms.Screen.PrimaryScreen.WorkingArea;
            var sw = new SettingsWindow(app) { WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = true };
            try
            {
                sw.Show();
                double dpi = Dpi.For(sw);
                sw.Left = wa.Left / dpi + 10; sw.Top = wa.Top / dpi + 30;
                sw.Width = Math.Max(730, Math.Min(760, wa.Width / dpi - 300));
                ScrollSettingsCase(sw, settings, Math.Min(600, wa.Height / dpi - 100), new[] { "scroll pattern", "mouse wheel", "scroll it yourself" });
                ScrollSettingsCase(sw, settings, Math.Min(440, wa.Height / dpi - 100), new[] { "short window" });
            }
            finally { ScrollingCapture.PreviewShown = null; sw.Close(); }
        }

        private static void ScrollSettingsCase(SettingsWindow sw, AppSettings settings, double height, string[] modes)
        {
            var dir = WorkDir("scrolling");
            var wa = System.Windows.Forms.Screen.PrimaryScreen.WorkingArea;
            double dpi = Dpi.For(sw);
            sw.Height = height;
            sw.Navigate("hotkeys");
            sw.Activate();
            ScPumpFor(400);
            sw.UpdateLayout();
            IntPtr hwnd = new WindowInteropHelper(sw).Handle;
            var scroller = sw.PageScroller;
            string size = (int)sw.ActualWidth + " x " + (int)sw.ActualHeight;
            Check(scroller.ScrollableHeight > 300, "settings capture " + size + ": the Hotkeys page has to scroll (" + scroller.ScrollableHeight.ToString("0") + " px more than shows)");
            var bounds = Native.VisibleBounds(hwnd);
            CaptureNative.SetCursorPos(bounds.Right + 6, bounds.Bottom - 6);

            // grab each row label (and the sidebar's button) from the screen, scrolled into view
            var names = new[] { CaptureAction.RecordVideo, CaptureAction.RecordGif, CaptureAction.GrabText, CaptureAction.OpenLibrary, CaptureAction.Region, CaptureAction.OpenClipboard }
                .Select(HotkeyManager.Describe).Where(d => !Enum.IsDefined(typeof(CaptureAction), d)).ToList();
            var templates = new List<(string Name, DRect Rect, int[] Pixels)>();
            foreach (var name in names)
            {
                var tb = ScDescendants<TextBlock>(scroller).FirstOrDefault(t => t.Text == name);
                if (tb == null) { Line("    no row labelled " + name); continue; }
                tb.BringIntoView();
                ScPumpFor(120);
                sw.UpdateLayout();
                var g = ScGrab(tb, dpi);
                if (g.Pixels.Length > 0) templates.Add((name, g.Rect, g.Pixels));
            }
            var editor = ScGrab((FrameworkElement)sw.EditorButton, dpi);
            Check(templates.Count >= 4, "settings capture " + size + ": " + templates.Count + " row labels to look for (" + string.Join("; ", templates.Select(t => t.Name)) + ")");

            foreach (var mode in modes)
            {
                int failedBefore = _failed;
                var trace = new List<string>();
                try { ScrollSettingsMode(sw, scroller, hwnd, dpi, wa, dir, size, settings, templates, editor, mode, trace); }
                finally
                {
                    if (_failed > failedBefore)
                        foreach (var t in trace.Take(160)) Line("    trace: " + t);
                    else
                        foreach (var t in trace.Skip(Math.Max(0, trace.Count - 4))) Line("    how it ended: " + t);
                }
            }
        }

        /// <summary>For a "nothing moved with the wheel" note: what WPF has under that point in the window, what
        /// holds the mouse capture and the keyboard focus, so a wheel that reaches the window but moves nothing
        /// shows which element took it.</summary>
        private static string ScWheelTarget(Window w, string note)
        {
            try
            {
                if (note == null || !note.StartsWith("nothing moved with the wheel at ")) return "";
                var m = System.Text.RegularExpressions.Regex.Match(note, @"\{X=(-?\d+),Y=(-?\d+)\}");
                if (!m.Success) return "";
                var at = w.PointFromScreen(new Point(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value)));
                var hit = w.InputHitTest(at) as DependencyObject;
                var chain = new List<string>();
                for (var d = hit; d != null && chain.Count < 8; d = d is Visual || d is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
                {
                    var name = d.GetType().Name;
                    if (d is TextBlock tb && !string.IsNullOrEmpty(tb.Text)) name += " \"" + (tb.Text.Length > 30 ? tb.Text.Substring(0, 30) : tb.Text) + "\"";
                    chain.Add(name);
                }
                return " [under the wheel: " + (chain.Count == 0 ? "nothing" : string.Join(" < ", chain)) + "; mouse captured by " + (Mouse.Captured?.GetType().Name ?? "none")
                    + "; focus " + (Keyboard.FocusedElement?.GetType().Name ?? "none") + "; window active " + w.IsActive + "]";
            }
            catch (Exception ex) { return " [under the wheel: " + ex.GetType().Name + "]"; }
        }

        private static void ScrollSettingsMode(SettingsWindow sw, ScrollViewer scroller, IntPtr hwnd, double dpi, DRect wa, string dir, string size, AppSettings settings,
            List<(string Name, DRect Rect, int[] Pixels)> templates, (DRect Rect, int[] Pixels) editor, string mode, List<string> trace)
        {
            {
                scroller.ScrollToTop();
                ScPumpFor(250);
                sw.UpdateLayout();
                var area = Native.VisibleBounds(hwnd);
                int scrollerLeft = (int)Math.Round(scroller.PointToScreen(new Point(0, 0)).X) - area.X;
                int expected = area.Height + (int)Math.Round((scroller.ExtentHeight - scroller.ViewportHeight) * dpi);
                var s = ScSettings(settings);
                ScUncover(hwnd, area);
                ScrollPreview seen = null; DRect seenBounds = DRect.Empty; bool seenVisible = false;
                ScrollingCapture.PreviewShown = p => { seen = p; seenBounds = p.Bounds; seenVisible = p.Visible; };
                ScrollingCapture.Trace = t => trace.Add(t + (scroller.Dispatcher.CheckAccess() ? " [page at " + scroller.VerticalOffset.ToString("0") + " of " + scroller.ScrollableHeight.ToString("0") + "]" + ScWheelTarget(sw, t) : ""));
                Task<ScrollingCapture.Outcome> run;
                try
                {
                    bool manual = mode == "scroll it yourself";
                    run = ScrollingCapture.RunAsync(area, mode == "mouse wheel" ? IntPtr.Zero : hwnd, s, manual);
                    if (manual) ScDriveByHand(run, scroller, area, () => seen);
                    if (!ScPumpUntil(() => run.IsCompleted, 150000))
                    {
                        Check(false, "settings capture (" + mode + "): finishes (page at " + scroller.VerticalOffset.ToString("0") + " of " + scroller.ScrollableHeight.ToString("0") + ")");
                        ScPress(0x1B);
                        ScPumpUntil(() => run.IsCompleted, 20000);
                        return;
                    }
                }
                finally { ScrollingCapture.PreviewShown = null; ScrollingCapture.Trace = null; }
                var o = run.Result;
                if (o.Cancelled || o.Stitch == null) { Check(false, "settings capture (" + mode + "): kept a picture (" + o.StopReason + ")"); return; }
                var st = o.Stitch;
                Save(CaptureGeometry.ToBgraSource(st.Pixels, st.Width, st.Height), Path.Combine(dir, "settings-hotkeys-" + mode.Replace(' ', '-') + ".png"));
                string what = "settings capture (" + mode + ", " + size + ", " + st.Frames + " frames, " + o.StopReason + ")";
                Check(st.BandLeft >= scrollerLeft - 1 && st.BandLeft <= scrollerLeft + 40, what + ": the sidebar is fixed; only the page beside it is stitched (moving columns from " + st.BandLeft + ", page at " + scrollerLeft + ")");
                Check(Math.Abs(st.Height - expected) <= 16, what + ": height " + st.Height + " is the window plus the scrolled distance (" + expected + ")");
                foreach (var t in templates)
                {
                    int n = ScCount(st.Pixels, st.Width, st.Height, t.Pixels, t.Rect.Width, t.Rect.Height, t.Rect.X - area.X);
                    Check(n == 1, what + ": \"" + t.Name + "\" appears once (" + n + ")");
                }
                if (editor.Pixels.Length > 0)
                {
                    int n = ScCount(st.Pixels, st.Width, st.Height, editor.Pixels, editor.Rect.Width, editor.Rect.Height, editor.Rect.X - area.X);
                    Check(n == 1, what + ": the sidebar's Open NoCap Editor button appears once (" + n + ")");
                }
                Check(seen != null && seenVisible, what + ": the live preview opened");
                if (seen != null)
                {
                    bool room = wa.Right - area.Right >= 240 || area.Left - wa.Left >= 240 || wa.Bottom - area.Bottom >= 250 || area.Top - wa.Top >= 250;
                    if (room) Check(!seenBounds.IntersectsWith(DRect.Inflate(area, 4, 4)), what + ": the preview sat beside the area (" + seenBounds + ")");
                    else Skip("no room beside the area on this screen for the preview");
                    Check(seen.Updates >= 2 && seen.ShownFrames == st.Frames, what + ": the preview followed the capture (" + seen.Updates + " updates, showed " + seen.ShownFrames + " frames)");
                    Check(seen.IsDisposed, what + ": the preview is closed afterwards");
                }
            }
        }

        /// <summary>Scroll it yourself: wheel the page down a little at a time like a person, then press the preview's Stop.</summary>
        private static void ScDriveByHand(Task run, ScrollViewer scroller, DRect area, Func<ScrollPreview> preview)
        {
            var clock = Stopwatch.StartNew();
            long next = 900, atEnd = -1;
            // wheel over the page itself, as a person would: when the sidebar wraps into two columns, the area's
            // centre lands on the sidebar, which doesn't scroll
            var centre = ScCentre(area);
            try
            {
                var mid = scroller.PointToScreen(new Point(scroller.ActualWidth / 2, scroller.ActualHeight / 2));
                var onPage = new System.Drawing.Point((int)Math.Round(mid.X), (int)Math.Round(mid.Y));
                if (area.Contains(onPage)) centre = onPage;
            }
            catch (InvalidOperationException) { }   // not on screen: keep the area's centre
            while (!run.IsCompleted && clock.ElapsedMilliseconds < 90000)
            {
                Pump(); Thread.Sleep(10);
                long now = clock.ElapsedMilliseconds;
                if (now < next) continue;
                next = now + 900;
                if (scroller.VerticalOffset >= scroller.ScrollableHeight - 0.5)
                {
                    if (atEnd < 0) { atEnd = now; continue; }
                    if (now - atEnd < 1500) continue;
                    var p = preview();
                    if (p != null && !p.IsDisposed) { ScClear(p); ScClick(ScCentre(p.StopButtonOnScreen)); }
                    else ScPress(0x0D);
                    return;
                }
                CaptureNative.SetCursorPos(centre.X, centre.Y);
                ScPumpFor(40);
                CaptureNative.Wheel(-2, false);
                ScPumpFor(40);
                CaptureNative.SetCursorPos(area.Right + 6, area.Bottom - 6);
            }
        }

        // ---------------- direction arrows ----------------

        private static void ScrollArrowsPlacement()
        {
            var screen = new DRect(0, 0, 1920, 1080);
            var area = new DRect(400, 200, 800, 600);
            var d = ScrollArrows.Place(area, screen, "Down", 44, 14, true);
            var r = ScrollArrows.Place(area, screen, "Right", 44, 14, true);
            var b = ScrollArrows.Place(area, screen, "Both", 44, 14, true);
            Check(area.Contains(d) && area.Contains(r) && area.Contains(b) && d.Bottom == area.Bottom - 14 && r.Right == area.Right - 14 && Math.Abs(d.X + 22 - 800) <= 1 && Math.Abs(r.Y + 22 - 500) <= 1,
                "scroll arrows placement: left out of captures, they sit inside the area: down at the bottom centre, right at the right middle (" + d + ", " + r + ", " + b + ")");
            var od = ScrollArrows.Place(area, screen, "Down", 44, 14, false);
            var or = ScrollArrows.Place(area, screen, "Right", 44, 14, false);
            Check(!od.IntersectsWith(area) && !or.IntersectsWith(area) && od.Top == area.Bottom + 14 && or.Left == area.Right + 14,
                "scroll arrows placement: otherwise just outside the area (" + od + ", " + or + ")");
            var full = ScrollArrows.Place(screen, screen, "Down", 44, 14, false);
            Check(screen.Contains(full), "scroll arrows placement: a full-screen area keeps them on the screen (" + full + ")");
            Check(new AppSettings().ScrollArrows && AppSettings.FromJson("{\"Theme\":\"Dark\"}").ScrollArrows, "scroll arrows: on by default, also for settings from an older version");
            var wa = new DRect(0, 0, 1920, 1080);
            var wIn = ScrollWarning.Place(new DRect(400, 200, 800, 600), wa, new System.Drawing.Size(420, 92), 12, true);
            var wOut = ScrollWarning.Place(new DRect(400, 200, 800, 600), wa, new System.Drawing.Size(420, 92), 12, false);
            var wTop = ScrollWarning.Place(new DRect(400, 0, 800, 600), wa, new System.Drawing.Size(420, 92), 12, false);
            var wSmall = ScrollWarning.Place(new DRect(400, 200, 300, 150), wa, new System.Drawing.Size(420, 92), 12, true);
            Check(new DRect(400, 200, 800, 600).Contains(wIn) && Math.Abs(wIn.X + wIn.Width / 2 - 800) <= 1 && wIn.Top < 200 + 300,
                "scrolled too far placement: inside the area, centred, in its upper part (" + wIn + ")");
            Check(wOut.Bottom == 200 - 12 && wTop.Top == 600 + 12, "scrolled too far placement: otherwise just above the area, or below it at the top of the screen (" + wOut + ", " + wTop + ")");
            Check(new DRect(400, 200, 300, 150).Contains(wSmall), "scrolled too far placement: narrowed to fit a small area (" + wSmall + ")");
            var s = new AppSettings();
            Check(s.OffersScrollArrows(CaptureAction.Scrolling) && s.OffersScrollArrows(CaptureAction.ScrollingAuto) && !s.OffersScrollArrows(CaptureAction.ScrollingManual),
                "scroll arrows: the scrolling capture shortcut and NoCap scrolls offer them; scroll it yourself doesn't");
            s.ScrollArrows = false;
            Check(!s.OffersScrollArrows(CaptureAction.Scrolling) && !s.Clone().ScrollArrows, "scroll arrows: turning them off is kept");
        }

        // ---------------- Enter, Esc, Stop and Cancel in a real run ----------------

        private static void ScrollKeysAndButtons(AppSettings settings)
        {
            var wa = System.Windows.Forms.Screen.PrimaryScreen.WorkingArea;
            var stack = new StackPanel();
            for (int i = 0; i < 90; i++)
                stack.Children.Add(new TextBlock { Text = "Row " + i + ": " + new string((char)('a' + i % 26), 4 + i % 30), Margin = new Thickness(12, 4, 12, 4), FontSize = 14 });
            // Give the viewport a hit-test surface between labels as well as over the text.
            var sv = new ScrollViewer { Content = stack, Background = Brushes.White, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            var side = new Border { Background = Brushes.LightSteelBlue, Child = new TextBlock { Text = "Fixed sidebar", Margin = new Thickness(12) } };
            grid.Children.Add(side);
            Grid.SetColumn(sv, 1); grid.Children.Add(sv);
            var w = new Window { Title = "NoCap scrolling keys test", Content = grid, Background = Brushes.White, WindowStartupLocation = WindowStartupLocation.Manual, Width = 600, Height = 400 };
            try
            {
                w.Show();
                double dpi = Dpi.For(w);
                w.Left = wa.Left / dpi + 10; w.Top = wa.Top / dpi + 30;
                w.Activate();
                ScPumpFor(300);
                Keyboard.ClearFocus();
                IntPtr hwnd = new WindowInteropHelper(w).Handle;
                var area = Native.VisibleBounds(hwnd);
                CaptureNative.SetCursorPos(area.Right + 6, area.Bottom - 6);

                ScrollArrows arrowsSeen = null;
                string[] lastTrace = new string[0];
                ScrollingCapture.Outcome Run(bool manual, bool preview, Action<ScrollPreview> during, string what, bool arrows = false, bool waitOne = false, int endMs = 30000, double startOffset = 0)
                {
                    ScUncover(hwnd, area);
                    // Park away from both the target and overlay, then wait for WPF to apply its queued scroll.
                    // A frame captured while the fixture is still resetting can look like the user's first scroll.
                    CaptureNative.SetCursorPos(area.Right + 6, area.Bottom - 6);
                    var expectedOffset = Math.Min(startOffset, sv.ScrollableHeight);
                    sv.ScrollToVerticalOffset(expectedOffset);
                    w.UpdateLayout();
                    ScPumpFor(200);
                    if (!ScPumpUntil(() => Math.Abs(sv.VerticalOffset - expectedOffset) <= 0.5, 2000))
                    {
                        Check(false, what + ": fixture offset settled at " + expectedOffset + " (actual " + sv.VerticalOffset + ")");
                        return null;
                    }
                    ScrollPreview seen = null;
                    arrowsSeen = null;
                    ScrollingCapture.PreviewShown = p => seen = p;
                    ScrollingCapture.ArrowsShown = a => arrowsSeen = a;
                    var trace = new Queue<string>();
                    ScrollingCapture.Trace = note =>
                    {
                        if (trace.Count == 30) trace.Dequeue();
                        trace.Enqueue(note + " [page at " + (sv.Dispatcher.CheckAccess() ? sv.VerticalOffset.ToString("0") : "?") + "]");
                    };
                    try
                    {
                        var run = ScrollingCapture.RunAsync(area, hwnd, ScSettings(settings, preview), manual, arrows);
                        if (preview) ScPumpUntil(() => run.IsCompleted || (seen != null && seen.ShownFrames >= (manual || waitOne ? 1 : 2)), 20000);
                        else ScPumpFor(3000);
                        if (!run.IsCompleted) during(seen);
                        if (!ScPumpUntil(() => run.IsCompleted, endMs))
                        {
                            Check(false, what + ": the capture ended (offset " + sv.VerticalOffset + ", arrow " +
                                (arrowsSeen?.Chosen ?? "not chosen") + ", showing " + arrowsSeen?.Showing +
                                ", trace: " + string.Join(" | ", trace) + ")");
                            ScPress(0x1B);
                            ScPumpUntil(() => run.IsCompleted, 10000);
                            return null;
                        }
                        if (preview) Check(seen != null && seen.IsDisposed, what + ": the preview opened and is closed afterwards");
                        else Check(seen == null, what + ": with the setting off, no preview opens");
                        return run.Result;
                    }
                    finally { ScrollingCapture.PreviewShown = null; ScrollingCapture.ArrowsShown = null; ScrollingCapture.Trace = null; lastTrace = trace.ToArray(); }
                }

                var esc = Run(false, true, p => ScTap(ScrollRunKeys.Escape), "quick Esc");
                Check(esc != null && esc.Cancelled && esc.Image == null && esc.Stitch == null && esc.StopReason == "cancelled with Esc",
                    "one quick Esc discards and exits an automatic scroll capture (" + esc?.StopReason + ")");
                var enter = Run(false, true, p => ScTap(ScrollRunKeys.Enter), "quick Enter");
                Check(enter != null && !enter.Cancelled && enter.Image != null && enter.Stitch.Height >= area.Height && enter.StopReason.Contains("Enter"),
                    "Enter stops a scrolling capture and keeps what's captured (" + (enter?.Stitch?.Height ?? 0) + " rows, " + enter?.StopReason + ")");
                double beforeSpace = -1;
                var space = Run(true, true, p =>
                {
                    beforeSpace = sv.VerticalOffset;
                    ScTap(ScrollRunKeys.Space);
                }, "quick Space");
                Check(space != null && !space.Cancelled && space.Image != null && space.Stitch.Frames == 1
                    && space.StopReason == "finished with Space" && sv.VerticalOffset == beforeSpace,
                    "quick Space finishes a manual capture without scrolling the target window (" + space?.StopReason + ")");

                var cancel = Run(true, true, p => { if (p != null) { ScClear(p); ScClick(ScCentre(p.CancelButtonOnScreen)); } }, "preview Cancel");
                Check(cancel != null && cancel.Cancelled && cancel.Image == null, "the preview's Cancel button cancels a scroll-it-yourself capture");
                var stop = Run(false, true, p => { if (p != null) { ScClear(p); ScClick(ScCentre(p.StopButtonOnScreen)); } }, "preview Stop");
                Check(stop != null && !stop.Cancelled && stop.Image != null && stop.Stitch.Frames >= 2, "the preview's Stop button finishes with what's captured (" + (stop?.Stitch?.Frames ?? 0) + " frames" + (stop != null && stop.Stitch != null && stop.Stitch.Frames < 2 ? "; " + stop.StopReason + "; last notes: " + string.Join(" | ", lastTrace) : "") + ")");
                var off = Run(true, false, p => ScTap(ScrollRunKeys.Escape), "no preview");
                Check(off != null && off.Cancelled && off.Image == null && off.StopReason == "cancelled with Esc",
                    "quick Esc still cancels and saves nothing with the preview turned off (" + off?.StopReason + ")");
                var early = ScSettings(settings, preview: false);
                early.ScrollDirection = "Both";
                var earlyRun = ScrollingCapture.RunAsync(area, hwnd, early, pickerJustClosed: true);
                ScTap(ScrollRunKeys.Space);
                if (ScPumpUntil(() => earlyRun.IsCompleted, 8000))
                {
                    var result = earlyRun.Result;
                    Check(!result.Cancelled && result.Image != null && result.Stitch.Frames == 1 && result.StopReason == "finished with Space",
                        "Space before the first frame of down-and-right capture keeps the first frame (" + result.StopReason + ")");
                }
                else
                {
                    Check(false, "Space before the first down-and-right frame stops the capture");
                    ScPress(ScrollRunKeys.Escape);
                    ScPumpUntil(() => earlyRun.IsCompleted, 10000);
                }

                // Once the capture exits, Windows must let a new owner register all three keys.
                using (var registration = new HotkeyManager())
                {
                    foreach (var key in new[] { ScrollRunKeys.Space, ScrollRunKeys.Enter, ScrollRunKeys.Escape })
                    {
                        bool available = Native.RegisterHotKey(registration.Handle, key, Native.MOD_NOREPEAT, (uint)key);
                        Check(available, "scrolling capture releases shortcut " + key + " on exit");
                        if (available) Native.UnregisterHotKey(registration.Handle, key);
                    }
                }

                // v0.1.52: the capture starts with direction arrows; a click scrolls that way to the end by itself
                DRect downAt = DRect.Empty, rightAt = DRect.Empty; bool excluded = false, goneAfterClick = false;
                var clicked = Run(false, true, p =>
                {
                    if (arrowsSeen == null) return;
                    downAt = arrowsSeen.BoundsOf("Down"); rightAt = arrowsSeen.BoundsOf("Right"); excluded = arrowsSeen.Excluded;
                    if (downAt.IsEmpty) return;
                    ScClick(ScCentre(downAt));
                    ScPumpUntil(() => !arrowsSeen.Showing, 3000);
                    goneAfterClick = !arrowsSeen.Showing && arrowsSeen.Chosen == "Down";
                }, "arrow click", arrows: true, waitOne: true, endMs: 150000);   // NoCap scrolls this test window ~50 px a step, like the settings captures
                Check(!downAt.IsEmpty && !rightAt.IsEmpty, "scroll arrows: a down and a right arrow show when the capture starts (" + downAt + ", " + rightAt + ")");
                if (!downAt.IsEmpty)
                    Check(excluded ? area.Contains(downAt) : !downAt.IntersectsWith(area),
                        "scroll arrows: inside the area where Windows leaves them out of captures, otherwise outside it (" + (excluded ? "left out" : "not left out") + ", " + downAt + " vs " + area + ")");
                Check(goneAfterClick, "scroll arrows: clicking the down arrow picks down and the arrows go");
                Check(clicked != null && !clicked.Cancelled && !clicked.Manual && clicked.Direction == "Down" && clicked.Stitch != null && clicked.Stitch.Height > area.Height * 3 && sv.VerticalOffset >= sv.ScrollableHeight - 1,
                    "scroll arrows: after the click NoCap scrolls down by itself to the end (" + clicked?.Direction + ", " + (clicked?.Stitch?.Height ?? 0) + " rows, " + clicked?.StopReason + ", page at " + sv.VerticalOffset.ToString("0") + " of " + sv.ScrollableHeight.ToString("0")
                    + (sv.VerticalOffset < sv.ScrollableHeight - 1 ? "; last notes: " + string.Join(" | ", lastTrace) : "") + ")");

                var clickedUp = Run(false, true, p =>
                {
                    var at = arrowsSeen?.BoundsOf("Up") ?? DRect.Empty;
                    Check(!at.IsEmpty && at.Top < area.Top + area.Height / 2, "scroll arrows: Up is shown near the top");
                    if (at.IsEmpty) return;
                    var centre = ScCentre(at);
                    bool hit = ScPumpUntil(() =>
                    {
                        var target = CaptureNative.WindowFromPoint(ToPoint(centre));
                        return target != IntPtr.Zero && Native.WindowText(target) == "Scroll up automatically";
                    }, 2000);
                    Check(hit, "scroll arrows: real Up window owns the click point (" + ScWindowAt(centre) + ")");
                    if (!hit) { ScPress(0x1B); return; }
                    ScClick(centre);
                    bool chosen = ScPumpUntil(() => arrowsSeen?.Chosen == "Up" && !arrowsSeen.Showing, 3000);
                    Check(chosen, "scroll arrows: a physical click picks Up and the arrows go");
                    if (!chosen) ScPress(0x1B);
                }, "up arrow click", arrows: true, waitOne: true, endMs: 60000, startOffset: 240);
                // The shorter run still probes the input surface, then checks other wheel targets and the
                // end-of-page settling delay. On hosted Windows it can reach offset zero before that pass finishes.
                Check(clickedUp?.Direction == "Up" && !clickedUp.Manual && clickedUp.Stitch?.Height > area.Height
                    && sv.VerticalOffset <= 1 && clickedUp.StopReason == "reached the end",
                    "scroll arrows: Up captures from the current position to the top (" + (clickedUp?.Stitch?.Height ?? 0)
                        + " rows, offset " + sv.VerticalOffset.ToString("0") + ", " + clickedUp?.StopReason + ")");

                var manualUp = Run(true, true, p =>
                {
                    var at = ScCentre(area);
                    CaptureNative.SetCursorPos(at.X, at.Y);
                    ScPumpFor(80);
                    CaptureNative.Wheel(2, false);
                    ScPumpUntil(() => p != null && p.ShownFrames >= 2, 3000);
                    ScPress(0x0D);
                }, "manual upward wheel", startOffset: 240);
                Check(manualUp?.Direction == "Up" && manualUp.Manual && manualUp.Stitch?.Height > area.Height,
                    "manual scrolling: the first upward movement sets the capture direction (" + manualUp?.StopReason + ")");

                // scrolling with the wheel instead: the arrows go and it's scroll-it-yourself, Enter finishes
                bool goneAfterWheel = false;
                var wheeled = Run(false, true, p =>
                {
                    var c = ScCentre(new DRect(area.X + 150, area.Y + 40, area.Width - 200, area.Height - 120));
                    for (int k = 0; k < 4; k++)
                    {
                        CaptureNative.SetCursorPos(c.X, c.Y); ScPumpFor(40);
                        CaptureNative.Wheel(-2, false); ScPumpFor(700);
                    }
                    goneAfterWheel = arrowsSeen != null && !arrowsSeen.Showing && arrowsSeen.Chosen == null;
                    CaptureNative.SetCursorPos(area.Right + 6, area.Bottom - 6);
                    ScPress(0x0D);
                }, "arrows then wheel", arrows: true, waitOne: true);
                Check(goneAfterWheel, "scroll arrows: turning the wheel over the page hides them");
                Check(wheeled != null && !wheeled.Cancelled && wheeled.Manual && wheeled.Stitch != null && wheeled.Stitch.Frames >= 2,
                    "scroll arrows: and the capture carries on as scroll-it-yourself (" + (wheeled?.Stitch?.Frames ?? 0) + " frames, " + wheeled?.StopReason + ")");

                // the wheel turned over an arrow goes to the page under it
                bool passedOn = false; string passDetail = "";
                // Windows sends the wheel to the window under the pointer only with "Scroll inactive windows when I hover
                // over them" on (the Windows 10 and 11 default); with it off the turn goes to the focused window, and
                // WPF drops it while the pointer is over another window (the arrow). Then nothing can pass it on.
                object routing = null;
                try { routing = Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Control Panel\Desktop", "MouseWheelRouting", null); } catch { }
                bool underPointer = routing == null || Convert.ToInt32(routing) == 2;
                var overArrow = Run(false, true, p =>
                {
                    if (arrowsSeen == null) return;
                    var at = arrowsSeen.BoundsOf("Down");
                    if (at.IsEmpty || !area.Contains(at)) { passedOn = true; Skip("arrows sit outside the area here (Windows can't leave them out of captures)"); ScPress(0x1B); return; }
                    var c = ScCentre(at);
                    CaptureNative.SetCursorPos(c.X, c.Y); ScPumpFor(60);
                    CaptureNative.Wheel(-2, false);
                    // Windows sends the turn to the arrow, which hides the arrows and passes it on to the page
                    passedOn = ScPumpUntil(() => sv.VerticalOffset > 0 && !arrowsSeen.Showing, 3000);
                    passDetail = "page at " + sv.VerticalOffset.ToString("0") + ", arrows " + (arrowsSeen.Showing ? "still up" : "gone") + ", the arrow " + (arrowsSeen.WheelTurned ? "got" : "never got") + " the wheel; target " + Native.ClassName(arrowsSeen.WheelTarget) + " (" + Native.WindowText(arrowsSeen.WheelTarget) + "), posted " + arrowsSeen.WheelPosted;
                    CaptureNative.SetCursorPos(area.Right + 6, area.Bottom - 6);
                    ScPress(0x1B);
                }, "wheel over an arrow", arrows: true, waitOne: true);
                if (underPointer || passedOn) Check(passedOn, "scroll arrows: the wheel turned over an arrow scrolls the page under it and hides the arrows (" + passDetail + ")");
                else Skip("the wheel over an arrow: this machine sends the wheel to the focused window, not the one under the pointer (MouseWheelRouting " + routing + "; " + passDetail + ")");
                Check(arrowsSeen == null || !arrowsSeen.Showing, "scroll arrows: gone once the capture ends");

                // scrolling yourself past the end of the last view: a bold banner in the area says to go back, and goes
                // once a view joins again
                ScrollWarning warning = null; DRect warnAt = DRect.Empty; bool warnUp = false, warnGone = false;
                ScrollingCapture.WarningShown = wv => { warning = wv; warnAt = wv.Bounds; };
                try
                {
                    var tooFar = Run(true, true, p =>
                    {
                        // a jump well past the view (a flick, a drag of the scrollbar; queued wheel turns can arrive as one
                        // 48 px step in a WPF page), then back to a place that overlaps what's joined
                        double view = sv.ViewportHeight;
                        sv.ScrollToVerticalOffset(view * 1.8);
                        warnUp = ScPumpUntil(() => warning != null && warning.Visible, 5000);
                        sv.ScrollToVerticalOffset(view * 0.5);
                        warnGone = warnUp && ScPumpUntil(() => !warning.Visible, 5000);
                        CaptureNative.SetCursorPos(area.Right + 6, area.Bottom - 6);
                        ScPress(0x0D);
                    }, "scrolled too far");
                    Check(warnUp, "scrolled too far: a warning banner goes up when the view can't join (page at " + sv.VerticalOffset.ToString("0") + ")");
                    if (warning != null)
                        Check(warning.Excluded ? area.Contains(warnAt) : !warnAt.IntersectsWith(area),
                            "scrolled too far: the banner sits in the area where Windows leaves it out of captures, otherwise just outside (" + (warning.Excluded ? "left out" : "not left out") + ", " + warnAt + " vs " + area + ")");
                    Check(warning != null && warning.Detail.Contains("up"), "scrolled too far: it says to scroll back up");
                    Check(warnGone, "scrolled too far: scrolling back up until a view joins takes it away");
                    Check(tooFar != null && !tooFar.Cancelled && tooFar.Stitch != null && tooFar.Stitch.Frames >= 2 && (warning == null || warning.IsDisposed),
                        "scrolled too far: the capture carries on and finishes, and the banner is closed (" + (tooFar?.Stitch?.Frames ?? 0) + " frames, " + tooFar?.StopReason + ")");
                }
                finally { ScrollingCapture.WarningShown = null; }
            }
            finally { ScrollingCapture.PreviewShown = null; w.Close(); }
        }
    }
}
