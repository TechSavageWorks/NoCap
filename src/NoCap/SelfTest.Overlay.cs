using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using NoCap.Capture;

namespace NoCap
{
    // The region picker: frame cost, no leftover trails, and what it highlights under the pointer.
    internal static partial class SelfTest
    {
        static partial void TestOverlay(AppSettings settings)
        {
            TestOverlayFrames();
            TestOverlayDragFrames();
            var pointer = System.Windows.Forms.Cursor.Position;
            for (int i = 0; i < 4; i++) { TestOverlayFastMouse(false); TestOverlayFastMouse(true); }
            CaptureNative.SetCursorPos(pointer.X, pointer.Y);   // a pointer left over Notepad would steer the next picker
            Pump();
            TestOverlayChain();
            TestOverlayOnRealWindow();
            TestOverlayOnOwnEditor(settings);
            TestPickerLook();   // SelfTest.PickerLook.cs
        }

        private static Bitmap Gradient(int w, int h)
        {
            var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            var row = new int[w];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++) row[x] = unchecked((int)0xFF000000) | ((x * 255 / w) << 16) | ((y * 255 / h) << 8) | ((x ^ y) & 0xFF);
                Marshal.Copy(row, 0, data.Scan0 + y * data.Stride, w);
            }
            bmp.UnlockBits(data);
            return bmp;
        }

        private static void TestOverlayFrames()
        {
            const int W = 3840, H = 2160;   // a 4K screen
            using (var frozen = Gradient(W, H))
            using (var picker = new RegionSelector(frozen, new Rectangle(0, 0, W, H), showMagnifier: true) { UseAutomation = false })
            {
                var full = new[] { new Rectangle(0, 0, W, H) };
                var sw = Stopwatch.StartNew();
                picker.Compose(full);
                double fullMs = sw.Elapsed.TotalMilliseconds;

                picker.TestDirty = new List<Rectangle>();
                var times = new List<double>();
                long pixels = 0;
                for (int i = 0; i < 240; i++)
                {
                    var p = new Point(200 + i * 13 % (W - 400), 150 + i * 7 % (H - 300));
                    picker.TestDirty.Clear();
                    picker.TestMove(p);
                    sw.Restart();
                    picker.Compose(picker.TestDirty);
                    times.Add(sw.Elapsed.TotalMilliseconds);
                    pixels += picker.TestDirty.Sum(r => (long)r.Width * r.Height);
                }
                times.Sort();
                double avg = times.Average(), p95 = times[(int)(times.Count * 0.95)];
                Check(p95 < 8, $"a pointer move on a 4K screen draws in {avg:0.0} ms on average, {p95:0.0} ms at the 95th percentile (60 fps needs under 16.7 ms; a full redraw takes {fullMs:0.0} ms)");
                Check(pixels / times.Count < (long)W * H / 10, $"each move repaints {pixels / times.Count / 1000} thousand pixels, not the whole {W * H / 1000} thousand");

                // no trails: after many partial frames the buffer matches a full redraw exactly
                var rnd = new Random(7);
                var samples = Enumerable.Range(0, 4000).Select(_ => new Point(rnd.Next(W), rnd.Next(H))).ToList();
                // include the strips most likely to leave trails: old crosshair lines and label positions
                for (int x = 0; x < W; x += 37) { samples.Add(new Point(x, 150 + 239 * 7 % (H - 300))); samples.Add(new Point(x, 150 + 120 * 7 % (H - 300))); }
                var partial = samples.Select(s => picker.BackPixel(s.X, s.Y)).ToList();
                picker.Compose(full);
                int diff = samples.Where((s, i) => picker.BackPixel(s.X, s.Y) != partial[i]).Count();
                Check(diff == 0, "partial redraws leave no trails (" + diff + " of " + samples.Count + " sampled pixels differ from a full redraw)");

                var cur = new Point(200 + 239 * 13 % (W - 400), 150 + 239 * 7 % (H - 300));
                var far = new Point(cur.X < W / 2 ? W - 50 : 50, cur.Y < H / 2 ? H - 50 : 50);
                var src = frozen.GetPixel(far.X, far.Y);
                var dim = picker.BackPixel(far.X, far.Y);
                Check(dim.R < src.R || dim.G < src.G || dim.B < src.B || (src.R + src.G + src.B) < 60, "outside the selection the screen is dimmed");
            }
        }

        /// <summary>Dragging a selection across a wide two-monitor desktop: the whole cost of a move, working out what changed included.</summary>
        private static void TestOverlayDragFrames()
        {
            const int W = 5120, H = 1440;
            using (var frozen = Gradient(W, H))
            using (var picker = new RegionSelector(frozen, new Rectangle(0, 0, W, H), showMagnifier: true) { UseAutomation = false })
            {
                picker.Compose(new[] { new Rectangle(0, 0, W, H) });
                picker.TestDirty = new List<Rectangle>();
                picker.TestBeginDrag(new Point(300, 200));
                var times = new List<double>();
                int most = 0;
                var sw = new Stopwatch();
                for (int i = 0; i < 240; i++)
                {
                    picker.TestDirty.Clear();
                    sw.Restart();
                    picker.TestMove(new Point(400 + i * 17, 300 + i * 4));
                    picker.Compose(picker.TestDirty);
                    times.Add(sw.Elapsed.TotalMilliseconds);
                    most = Math.Max(most, picker.TestDirty.Count);
                }
                times.Sort();
                double p95 = times[(int)(times.Count * 0.95)];
                Check(p95 < 8, $"dragging a selection over two 2560 x 1440 screens takes {times.Average():0.0} ms a move on average, {p95:0.0} ms at the 95th percentile (at most {most} strips)");
            }
        }

        /// <summary>
        /// A real drag in the live picker with a mouse that reports 1,000 times a second. Windows hands out paint messages
        /// only when no mouse move is waiting, so a picker that waits for them shows few, uneven frames.
        /// </summary>
        private static void TestOverlayFastMouse(bool atOnce)
        {
            var vs = ScreenCapture.VirtualScreen;
            using (var frozen = Gradient(vs.Width, vs.Height))
            using (var picker = new RegionSelector(frozen, vs, true) { UseAutomation = false })
            {
                picker.TestWaitForPaint = !atOnce;
                picker.Show();
                Pump();
                var from = new Point(vs.Width / 10, vs.Height / 10);
                picker.TestBeginDrag(from);
                Pump();
                var frames = picker.TestFrames = new List<KeyValuePair<long, long>>();
                const int RunMs = 2000;
                int moves = 0;
                picker.TestMoveTicks = picker.TestComposeTicks = picker.TestBlitTicks = picker.TestMovesReceived = 0;
                long begun = Stopwatch.GetTimestamp();
                var loop = new System.Windows.Threading.DispatcherFrame();
                var ui = System.Windows.Threading.Dispatcher.CurrentDispatcher;
                var mouse = new Thread(() =>
                {
                    var sw = Stopwatch.StartNew();
                    while (sw.ElapsedMilliseconds < RunMs)
                    {
                        // out and back along a diagonal, a new spot every millisecond
                        double t = sw.Elapsed.TotalMilliseconds % 1000 / 500;
                        if (t > 1) t = 2 - t;
                        int x = vs.X + from.X + 20 + (int)(t * vs.Width * 0.7), y = vs.Y + from.Y + 20 + (int)(t * vs.Height * 0.7);
                        // injected input: moves made with SetCursorPos reach a window only about 60 times a second
                        ScMouseEvent(0xC001 /* move, absolute, virtual desktop */, (x - vs.X) * 65536 / vs.Width, (y - vs.Y) * 65536 / vs.Height, 0, UIntPtr.Zero);
                        moves++;
                        while (sw.Elapsed.TotalMilliseconds < moves) Thread.SpinWait(50);
                    }
                    ui.BeginInvoke(System.Windows.Threading.DispatcherPriority.Send, new Action(() => loop.Continue = false));
                }) { IsBackground = true };
                var ticks = new List<long>();
                var timer = new System.Windows.Forms.Timer { Interval = 30 };   // the picker's own Esc check runs on one like it
                timer.Tick += (s, e) => ticks.Add(Stopwatch.GetTimestamp());
                timer.Start();
                mouse.Start();
                System.Windows.Threading.Dispatcher.PushFrame(loop);
                timer.Dispose();
                picker.TestFrames = null;
                double seconds = (Stopwatch.GetTimestamp() - begun) / (double)Stopwatch.Frequency;
                if (moves < 200 || frames.Count == 0) { Fail("the fast mouse didn't reach the picker (" + moves + " moves, " + frames.Count + " frames)"); return; }

                double longest = 0;
                int late = 0;
                long last = begun;
                foreach (var f in frames)
                {
                    double gap = (f.Key - last) * 1000.0 / Stopwatch.Frequency;
                    longest = Math.Max(longest, gap);
                    if (gap > 16.7) late++;
                    last = f.Key;
                }
                double timerGap = 0;
                last = begun;
                foreach (var t in ticks) { timerGap = Math.Max(timerGap, (t - last) * 1000.0 / Stopwatch.Frequency); last = t; }
                long screen = (long)vs.Width * vs.Height;
                int whole = frames.Count(f => f.Value > screen * 9 / 10);
                string run = $"{moves} moves in {seconds:0.0} s on {vs.Width} x {vs.Height}: {frames.Count / seconds:0} frames a second, longest wait {longest:0} ms, {whole} whole-screen redraws, {frames.Average(f => f.Value) * 100 / screen:0.0}% of the screen a frame";
                double Ms(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;
                run = (atOnce ? "at once" : "on WM_PAINT") + ": " + run +
                    $"; {picker.TestMovesReceived} moves received, {Ms(picker.TestMoveTicks):0} ms in moves, {Ms(picker.TestComposeTicks):0} ms composing, {Ms(picker.TestBlitTicks):0} ms copying to the window; {late} frames over 16.7 ms late; {ticks.Count} timer ticks, longest wait {timerGap:0} ms";
                Check(frames.Count / seconds >= 120, "a fast mouse drag draws at least 120 frames a second (0.1.133 drew 61 on the same runner: " + run + ")");
                Check(whole == 0, "no move redraws the whole screen (" + run + ")");
            }
        }

        private static void TestOverlayChain()
        {
            var screen = new SnapTarget { Bounds = new Rectangle(0, 0, 1920, 1080), IsScreen = true, Title = "Screen 1", Label = "Screen 1" };
            var win = new SnapTarget { Handle = new IntPtr(1), Bounds = new Rectangle(100, 100, 800, 600), Title = "Report", IsTopLevel = true };
            ElementHit H(string kind, string name, int x, int y, int w, int h) => new ElementHit { Kind = kind, Name = name, Bounds = new Rectangle(x, y, w, h) };
            var hits = new List<ElementHit>
            {
                H("window", "Report", 100, 100, 800, 600),
                H("pane", "Main", 100, 130, 800, 570),
                H("tool bar", "Formatting", 100, 130, 800, 40),
                H("button", "Save", 110, 135, 30, 30),
            };
            var chain = RegionSelector.BuildChain(new Point(120, 150), screen, win, hits, null, null, false);
            Check(string.Join(" > ", chain.Select(c => c.IsTopLevel ? "Window" : c.Label)) == "Screen 1 > Window > Pane: Main > Tool bar: Formatting > Button: Save",
                "under the pointer: screen > window > pane > toolbar > button (" + string.Join(" > ", chain.Select(c => c.IsTopLevel ? "Window" : c.Label)) + ")");
            var moved = RegionSelector.BuildChain(new Point(500, 400), screen, win, new List<ElementHit> { hits[0], hits[1] }, null, null, false);
            Check(moved.Last().Label == "Pane: Main", "moving into another part of the same app highlights that part");

            var maximized = new SnapTarget { Handle = new IntPtr(2), Bounds = new Rectangle(0, 0, 1920, 1080), Title = "Full", IsTopLevel = true };
            Check(RegionSelector.BuildChain(new Point(5, 5), screen, maximized, null, null, null, false).First() == maximized, "a maximized window and its screen are one level, not two");
            var desk = RegionSelector.BuildChain(new Point(5, 5), screen, null, null, null, null, false);
            Check(desk.Count == 1 && desk[0].IsScreen, "over the desktop the screen is highlighted, so a click captures it");
            Check(RegionSelector.BuildChain(new Point(120, 150), screen, win, hits, null, null, true).Count == 2, "window mode stops at the window");

            var title = new SnapTarget { Handle = win.Handle, Bounds = new Rectangle(100, 100, 800, 30), Label = "Title bar" };
            var withTitle = RegionSelector.BuildChain(new Point(300, 110), screen, win, new List<ElementHit> { hits[0] }, null, title, false);
            Check(withTitle.Last().Label == "Title bar" && withTitle.Count == 3, "the title bar is its own level");
            var uiaTitle = RegionSelector.BuildChain(new Point(300, 110), screen, win, new List<ElementHit> { hits[0], H("title bar", "Report", 100, 100, 800, 31) }, null, title, false);
            Check(uiaTitle.Count == 3, "a title bar that UI Automation also reports isn't listed twice");
            var content = new SnapTarget { Handle = win.Handle, Bounds = new Rectangle(100, 130, 800, 570), Label = "Window content" };
            var inContent = RegionSelector.BuildChain(new Point(120, 150), screen, win, new List<ElementHit> { hits[0], hits[2], hits[3] }, null, content, false);
            Check(string.Join(" > ", inContent.Skip(2).Select(c => c.Label)) == "Window content > Tool bar: Formatting > Button: Save", "the content area sits between the window and its controls");

            // what's highlighted first: the title bar takes the window, inside takes the content, the setting takes the control
            int D(List<SnapTarget> c, bool smallest = false) => RegionSelector.DefaultIndex(c, smallest);
            Check(withTitle[D(withTitle)] == win && uiaTitle[D(uiaTitle)] == win, "pointing at the title bar highlights the whole window");
            Check(inContent[D(inContent)].Label == "Window content", "pointing inside highlights the window's content");
            Check(inContent[D(inContent, true)].Label == "Button: Save", "with the smallest-part setting, the control under the pointer");
            Check(chain[D(chain)].Label == "Pane: Main", "without a content area, the first part below the window's top edge is its content");
            var menu = RegionSelector.BuildChain(new Point(300, 135), screen, win, new List<ElementHit> { hits[0], H("menu bar", "Application", 100, 130, 800, 20) }, null, null, false);
            Check(menu[D(menu)] == win, "the menu bar also takes the whole window");
            var tabs = RegionSelector.BuildChain(new Point(300, 110), screen, win, new List<ElementHit> { hits[0], H("pane", "Browser", 100, 100, 800, 600), H("tab", "Tabs", 100, 100, 800, 36) }, null, null, false);
            Check(tabs[D(tabs)] == win, "an app's own bar at the top (a browser's tabs) takes the whole window");
            var page = RegionSelector.BuildChain(new Point(300, 400), screen, win, new List<ElementHit> { hits[0], H("pane", "Browser", 100, 100, 800, 600), H("document", "Page", 100, 180, 800, 520), H("link", "More", 280, 390, 60, 20) }, null, null, false);
            Check(page[D(page)].Label == "Document: Page", "inside a browser, its page is the content (" + page[D(page)].Label + ")");
            Check(desk[D(desk)].IsScreen, "over the desktop, the screen");
            var stray = RegionSelector.BuildChain(new Point(120, 150), screen, win, new List<ElementHit> { hits[0], H("pane", "Popup", 50, 50, 2000, 2000), hits[3] }, null, null, false);
            Check(stray.Last().Label == "Button: Save", "an element larger than its window is clipped to the window");
            var kids = new[] { new SnapTarget { Handle = new IntPtr(5), Bounds = new Rectangle(100, 130, 200, 570), Title = "Report" }, new SnapTarget { Handle = new IntPtr(6), Bounds = new Rectangle(110, 140, 100, 100), Title = "Report" } };
            Check(RegionSelector.BuildChain(new Point(120, 150), screen, win, null, kids, null, false).Count == 4, "without UI Automation, child windows give the levels");

            // the element tree: what's loaded answers instantly, and a button's caption doesn't win over the button
            var tree = new ElementTree();
            var button = new ElementTree.Node { Bounds = new Rectangle(110, 135, 30, 30), Kind = "button", Name = "Save", Leafish = true, Children = new List<ElementTree.Node> { new ElementTree.Node { Bounds = new Rectangle(112, 137, 20, 20), Kind = "text", Name = "Save", Decoration = true, Children = new List<ElementTree.Node>() } } };
            var bar = new ElementTree.Node { Bounds = new Rectangle(100, 130, 800, 40), Kind = "tool bar", Name = "Formatting", Children = new List<ElementTree.Node> { button } };
            var root = new ElementTree.Node { Bounds = win.Bounds, Kind = "window", Name = "Report", Children = new List<ElementTree.Node> { bar, new ElementTree.Node { Bounds = new Rectangle(100, 170, 800, 530), Kind = "document", Name = "Body" } } };
            tree.Seed(win.Handle, root);
            var sw = Stopwatch.StartNew();
            List<ElementHit> found = null;
            for (int i = 0; i < 1000; i++) found = tree.Cached(win.Handle, new Point(120, 150));
            double us = sw.Elapsed.TotalMilliseconds;
            Check(found.Last().Label == "Button: Save" && found.Count == 3, "the cached tree finds the button, not its caption: " + string.Join(" > ", found.Select(f => f.Label)));
            Check(us < 50, $"1000 cached look-ups take {us:0.0} ms, so hovering never waits on UI Automation");
            Check(tree.Cached(win.Handle, new Point(500, 500)).Last().Label == "Document: Body" && tree.Cached(new IntPtr(99), new Point(1, 1)).Count == 0, "the cached tree follows the pointer, and knows nothing of other windows");

            // steady hover: chains found earlier answer a move at once, as deep as they still hold the point
            var seen = new List<List<ElementHit>>
            {
                new List<ElementHit> { hits[0], H("document", "Page", 100, 180, 800, 520), H("group", "Card", 140, 220, 420, 260), H("button", "A button", 160, 300, 160, 40) },
                new List<ElementHit> { hits[0], H("document", "Page", 100, 180, 800, 520), H("link", "More", 600, 390, 60, 20) },
            };
            Check(RegionSelector.DeepestKnown(seen, new Point(200, 320))?.Last().Label == "Button: A button", "a move onto a part found before shows that part at once, not the page first");
            Check(RegionSelector.DeepestKnown(seen, new Point(400, 250))?.Last().Label == "Group: Card", "a move off the button but still on its card stays on the card");
            Check(RegionSelector.DeepestKnown(seen, new Point(800, 600))?.Last().Label == "Document: Page", "elsewhere on the page it's the page");
            Check(RegionSelector.DeepestKnown(seen, new Point(10, 10)) == null && RegionSelector.DeepestKnown(null, new Point(1, 1)) == null, "outside the window nothing is known");
        }

        [DllImport("user32.dll")] private static extern bool MoveWindow(IntPtr hWnd, int x, int y, int w, int h, bool repaint);
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);

        private static void TestOverlayOnRealWindow()
        {
            Process notepad = null;
            try
            {
                try { notepad = Process.Start(new ProcessStartInfo("notepad.exe") { UseShellExecute = true }); }
                catch (Exception ex) { Skip("Notepad couldn't start (" + ex.Message + "): the live hover test needs a real window"); return; }
                IntPtr hwnd = IntPtr.Zero;
                var sw = Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < 15000)
                {
                    try { notepad.Refresh(); hwnd = notepad.MainWindowHandle; } catch { }
                    if (hwnd != IntPtr.Zero) break;
                    Thread.Sleep(100);
                }
                if (hwnd == IntPtr.Zero) { Skip("Notepad showed no window: the live hover test needs a real window"); return; }
                var vs = ScreenCapture.VirtualScreen;
                MoveWindow(hwnd, vs.X + 60, vs.Y + 60, Math.Min(700, vs.Width - 120), Math.Min(500, vs.Height - 120), true);
                SetForegroundWindow(hwnd);
                Thread.Sleep(400);
                var win = Native.VisibleBounds(hwnd);
                var client = CaptureNative.ClientBounds(hwnd);

                using (var frozen = ScreenCapture.CaptureVirtualScreen(out var vb))
                using (var picker = new RegionSelector(frozen, vb, true))
                {
                    picker.Show();
                    Pump();
                    Point C(int x, int y) => new Point(x - vb.X, y - vb.Y);

                    // content: wait for the element lookup to refine it
                    var inside = new Point(client.X + client.Width / 2, client.Y + client.Height / 2);
                    picker.TestMove(C(inside.X, inside.Y));
                    var first = picker.Highlighted;
                    Check(first != null && first.Bounds.Contains(inside) && !first.IsScreen, "hovering Notepad highlights straight away: " + (first?.Label ?? first?.Title ?? "nothing"));
                    sw.Restart();
                    while (sw.ElapsedMilliseconds < 5000 && (picker.Highlighted?.Label ?? "").IndexOf("Window content", StringComparison.Ordinal) >= 0 == false && picker.Chain.Count < 4) Pump();
                    var deep = picker.Highlighted;
                    Check(deep != null && !deep.IsTopLevel && Rectangle.Intersect(deep.Bounds, client).Width * Rectangle.Intersect(deep.Bounds, client).Height * 10L >= (long)client.Width * client.Height * 8,
                        "pointing inside Notepad highlights its content area: " + (deep?.Label ?? "") + " " + deep?.Bounds + " vs " + client);
                    Check(deep != null && Rectangle.Intersect(deep.Bounds, win) == deep.Bounds && (long)deep.Bounds.Width * deep.Bounds.Height < (long)win.Width * win.Height,
                        "the text area is highlighted, inside the window: " + (deep?.Label ?? "") + " " + deep?.Bounds + " (chain: " + string.Join(" > ", picker.Chain.Select(c => c.IsTopLevel ? "Window" : c.Label)) + ")");

                    // the title bar is its own level
                    var caption = new Point(win.X + win.Width / 3, win.Y + Math.Max(8, (client.Y - win.Y) / 4));
                    picker.TestMove(C(caption.X, caption.Y));
                    sw.Restart();
                    while (sw.ElapsedMilliseconds < 3000) { Pump(); if (picker.Chain.Count >= 3) break; }
                    string captionLabels = string.Join(" > ", picker.Chain.Select(c => c.IsTopLevel ? "Window" : c.Label));
                    Check(picker.Chain.Any(c => !c.IsTopLevel && !c.IsScreen && c.Bounds.Contains(caption) && c.Bounds.Height < win.Height / 2), "the title bar is detected as its own part: " + captionLabels);
                    Check(picker.Highlighted != null && picker.Highlighted.IsTopLevel && picker.Highlighted.Handle == hwnd, "pointing at the title bar highlights the whole window: " + (picker.Highlighted?.Label ?? picker.Highlighted?.Title ?? "nothing"));

                    // steady hover: once a part has been found, moving within it shows it at once, with no step back out
                    picker.SmallestFirst = true;
                    picker.TestMove(C(inside.X, inside.Y));
                    var box = new Rectangle(inside.X - 30, inside.Y - 12, 60, 24);
                    picker.TestProbe(hwnd, inside, new List<ElementHit>
                    {
                        new ElementHit { Kind = "window", Name = "Notepad", Bounds = win },
                        new ElementHit { Kind = "document", Name = "Text", Bounds = client },
                        new ElementHit { Kind = "button", Name = "Found earlier", Bounds = box },
                    });
                    Check(picker.Highlighted != null && picker.Highlighted.Bounds == box, "the part the lookup found is highlighted (" + picker.Highlighted?.Label + ")");
                    bool steady = true;
                    for (int dx = 1; dx <= 20; dx++)
                    {
                        picker.TestMove(C(inside.X + dx, inside.Y + (dx % 3)));
                        if (picker.Highlighted == null || picker.Highlighted.Bounds != box) { steady = false; break; }
                    }
                    Check(steady, "moving within that part keeps it highlighted on every move, without flicking back to the page (" + picker.Highlighted?.Label + ")");
                    picker.SmallestFirst = false;

                    // the wheel steps out to the window, then the screen, and back in
                    picker.TestMove(C(inside.X, inside.Y));
                    for (int i = 0; i < 10; i++) picker.TestWheel(+1);
                    Check(picker.Highlighted != null && picker.Highlighted.IsScreen, "wheel up steps out to the whole screen");
                    picker.TestWheel(-1);
                    Check(picker.Highlighted != null && picker.Highlighted.IsTopLevel && picker.Highlighted.Handle == hwnd, "wheel down steps back in to the window");

                    // a click without dragging takes what's highlighted (the window here)
                    picker.TestClick(C(inside.X, inside.Y));
                    Check(picker.SelectedRegion == Rectangle.Intersect(win, vb) && picker.SelectedWindow == hwnd, "a click captures the window under the pointer: " + picker.SelectedRegion);
                }
            }
            catch (Exception ex) { Fail("live hover test: " + ex); }
            finally
            {
                try { if (notepad != null && !notepad.HasExited) notepad.Kill(); } catch { }
            }
        }
    }
}
