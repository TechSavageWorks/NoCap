using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using NoCap.Editor;
using NoCap.Library;

namespace NoCap
{
    // v0.1.11: dragging captures out of the recent strip and the library with a real (injected) mouse, onto a WPF
    // window that records what it got and onto a real File Explorer folder window. v0.1.10 only built the data
    // object in its test, so a drag that never started on a real desktop went out unnoticed.
    internal static partial class SelfTest
    {
        [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
        [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(DoPoint p);
        [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder sb, int max);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd, StringBuilder sb, int max);
        [DllImport("user32.dll")] private static extern bool EnumWindows(DoEnumProc fn, IntPtr lp);
        [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, DoEnumProc fn, IntPtr lp);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out DoRect r);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);
        [DllImport("user32.dll", EntryPoint = "PostMessageW")] private static extern bool DoPostMessage(IntPtr hwnd, int msg, IntPtr wp, IntPtr lp);
        [DllImport("user32.dll", EntryPoint = "SetForegroundWindow")] private static extern bool DoSetForeground(IntPtr hwnd);
        [DllImport("user32.dll", EntryPoint = "SendInput")] private static extern uint DoSendInput(uint count, DoInput[] inputs, int size);

        private delegate bool DoEnumProc(IntPtr hwnd, IntPtr lp);

        [StructLayout(LayoutKind.Sequential)] private struct DoPoint { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)] private struct DoRect { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct DoMouseInput { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr extra; }

        [StructLayout(LayoutKind.Sequential)]
        private struct DoKeyInput { public ushort vk, scan; public uint flags, time; public IntPtr extra; public uint pad1, pad2; }

        [StructLayout(LayoutKind.Explicit)]
        private struct DoInputUnion { [FieldOffset(0)] public DoMouseInput mi; [FieldOffset(0)] public DoKeyInput ki; }

        [StructLayout(LayoutKind.Sequential)]
        private struct DoInput { public uint type; public DoInputUnion u; }

        private const uint DoMove = 0x0001, DoLeftDown = 0x0002, DoLeftUp = 0x0004, DoAbsolute = 0x8000, DoVirtualDesk = 0x4000;
        private static readonly IntPtr DoTopmost = new IntPtr(-1), DoNotTopmost = new IntPtr(-2);

        /// <summary>A WPF window that takes drops like any app with a file or picture box, and records what each drop carried.</summary>
        private sealed class DropRecorder : Window
        {
            public readonly List<(string[] Formats, string[] Files, bool Png)> Drops = new List<(string[], string[], bool)>();
            public int Enters;

            public DropRecorder(string title)
            {
                Title = title; AllowDrop = true; Topmost = true; ShowActivated = false; ShowInTaskbar = false;
                WindowStyle = WindowStyle.ToolWindow; ResizeMode = ResizeMode.NoResize;
                WindowStartupLocation = WindowStartupLocation.Manual;
                Background = new SolidColorBrush(Color.FromRgb(40, 70, 110));
                Content = new TextBlock { Text = "Drop here", Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                DragEnter += (s, e) => { Enters++; e.Effects = e.AllowedEffects & DragDropEffects.Copy; e.Handled = true; };
                DragOver += (s, e) => { e.Effects = e.AllowedEffects & DragDropEffects.Copy; e.Handled = true; };
                Drop += (s, e) =>
                {
                    string[] formats = new string[0], files = new string[0];
                    bool png = false;
                    try
                    {
                        formats = e.Data.GetFormats(false);
                        files = e.Data.GetData(DataFormats.FileDrop) as string[] ?? new string[0];
                        png = e.Data.GetData("PNG") is Stream st && st.Length > 8;
                    }
                    catch (Exception ex) { formats = new[] { "error: " + ex.Message }; }
                    Drops.Add((formats, files, png));
                    e.Effects = DragDropEffects.Copy;
                    e.Handled = true;
                };
            }
        }

        private static void TestDragOutReal(AppSettings settings)
        {
            string work = WorkDir("dragout");
            string oldFolder = settings.CaptureFolder;
            bool oldRecent = settings.EditorShowRecent;
            double oldHeight = settings.EditorRecentHeight;
            string captures = Path.Combine(work, "captures");
            Directory.CreateDirectory(captures);
            settings.CaptureFolder = captures;
            settings.EditorShowRecent = true;
            settings.EditorRecentHeight = 80;
            EditorWindow editor = null;
            DropRecorder target = null;
            LibraryWindow library = null;
            ThumbnailCache thumbs = null;
            try
            {
                CloseScreenSnipping();
                var files = MenusSampleFiles(captures, 6);
                editor = new EditorWindow(SampleImage(480, 320), null, "Drag out", settings, null)
                {
                    WindowStartupLocation = WindowStartupLocation.Manual, Left = 30, Top = 30, Width = 900, Height = 640,
                };
                editor.Show(); editor.Activate();
                Pump(); editor.UpdateLayout();
                editor.ReloadRecent();
                var sw = Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < 10000 && editor.RecentButtons.Count < files.Count) { Pump(); Thread.Sleep(20); }
                Check(editor.RecentButtons.Count >= files.Count, "the recent strip shows the test captures (" + editor.RecentButtons.Count + ")");
                if (editor.RecentButtons.Count == 0) return;

                target = new DropRecorder("NoCap drop test") { Left = editor.Left + 470, Top = editor.Top + 110, Width = 380, Height = 260 };
                target.Show();
                Pump();

                // 1. recent strip -> a window that takes files and pictures. The strip reloads itself while the
                // capture is pressed (v0.1.10 rebuilt it under the pointer, so the press lost its button).
                var button = editor.RecentButtons[0];
                string expected = DragPathOf(button);
                int tabs = editor.TabCount;
                var before = editor.RecentButtons;
                var from = ScreenCentre(button);
                var to = ScreenCentre(target);
                if (!DragCovered(from, editor, "the recent strip"))
                {
                    bool ran = RealDrag(from, to, () => editor.Dispatcher.BeginInvoke(new Action(editor.ReloadRecent)));
                    var drop = target.Drops.LastOrDefault();
                    Check(ran && target.Drops.Count == 1, "a real mouse drag from the recent strip reaches the window (drops: " + target.Drops.Count + ", enters: " + target.Enters + DragSummary() + ")");
                    if (drop.Formats != null) DragFormatChecks(drop, new[] { expected }, "recent strip");
                    Check(CaptureFiles.LastDrag?.Result == DragDropEffects.Copy, "the drag reports a copy (" + CaptureFiles.LastDrag?.Result + ")");
                    DragCardChecks("recent strip", 1, Path.GetFileName(expected));
                    Check(Math.Abs(button.Opacity - 1) < 0.001, "the recent capture is back to full strength after the drag (" + button.Opacity + ")");
                    Check(editor.TabCount == tabs, "pressing to drag didn't also open the capture in the editor");
                    Check(File.Exists(expected), "the capture stays where it was (copy, not move)");
                    sw.Restart();
                    while (sw.ElapsedMilliseconds < 4000 && ReferenceEquals(before[0], editor.RecentButtons.FirstOrDefault())) { Pump(); Thread.Sleep(20); }
                    Check(!ReferenceEquals(before[0], editor.RecentButtons.FirstOrDefault()), "the reload that came in during the press was shown once the drag ended");
                }

                // 1b. A plain click and then Ctrl+click must leave both tiles picked and drag both files.
                if (editor.RecentButtons.Count >= 3 && !DragCovered(ScreenCentre(editor.RecentButtons[1]), editor, "the recent strip"))
                {
                    var b1 = editor.RecentButtons[1]; var b2 = editor.RecentButtons[2];
                    string p1 = DragPathOf(b1), p2 = DragPathOf(b2);
                    // a real click activates the window it lands on before Ctrl is read; on the build machine another
                    // process can stay in front (then Windows hides the keyboard from NoCap), so bring the editor forward first
                    editor.Activate(); DoSetForeground(new WindowInteropHelper(editor).Handle);
                    GetWindowRect(new WindowInteropHelper(editor).Handle, out var er);
                    RealCtrlClick(new Point((er.Left + er.Right) / 2, er.Top + 12), ctrl: false); // a click on its title bar, as a hand would
                    for (int i = 0; i < 5; i++) { Pump(); Thread.Sleep(20); }
                    Line("  info before the Ctrl+clicks the editor is " + (editor.IsActive ? "active" : "not active"));
                    RealCtrlClick(ScreenCentre(b1), ctrl: false);
                    Check(editor.Tabs[editor.ActiveTab].IsAt(p1), "a real plain click opens the first Recents capture");
                    int tabsBefore = editor.TabCount;
                    var added = editor.RecentButtons.First(b => string.Equals(DragPathOf(b), p2, StringComparison.OrdinalIgnoreCase));
                    RealCtrlClick(ScreenCentre(added));
                    var sel = editor.RecentSelection;
                    Check(sel.Count == 2 && sel.Contains(p1, StringComparer.OrdinalIgnoreCase) && sel.Contains(p2, StringComparer.OrdinalIgnoreCase) && editor.TabCount == tabsBefore,
                        "a real Ctrl+click keeps the plain-picked Recents capture and adds the second without opening it (" + sel.Count + " selected)");
                    int dropsBefore = target.Drops.Count;
                    var dragTile = editor.RecentButtons.First(b => string.Equals(DragPathOf(b), p2, StringComparison.OrdinalIgnoreCase));
                    RealDrag(ScreenCentre(dragTile), ScreenCentre(target), null);
                    var both = target.Drops.Count > dropsBefore ? target.Drops.Last() : default;
                    Check(both.Files != null && both.Files.Length == 2 && both.Files.Contains(p1, StringComparer.OrdinalIgnoreCase) && both.Files.Contains(p2, StringComparer.OrdinalIgnoreCase),
                        "dragging one of the two selected recent captures drops both (" + (both.Files == null ? "no drop" : both.Files.Length + " files") + ")");
                    DragCardChecks("recent strip, two selected", 2, "2 captures");
                    editor.ClearRecentSelection();
                }

                var importTile = editor.RecentButtons.FirstOrDefault(b => !editor.Tabs.Any(tab => tab.SavedPath == DragPathOf(b)));
                if (importTile != null)
                {
                    string importPath = DragPathOf(importTile);
                    var start = ScreenCentre(importTile);
                    var canvas = editor.PointToScreen(new Point(180, 220));
                    if (!DragCovered(start, editor, "the editor import source") && !DragCovered(canvas, editor, "the editor drop target"))
                    {
                        bool dragged = RealDrag(start, canvas, null);
                        Check(dragged && editor.Tabs.Any(tab => tab.SavedPath == importPath)
                            && CaptureFiles.LastDrag?.Result == DragDropEffects.Copy,
                            "a real mouse drop over the editor canvas opens an editable tab");
                    }
                }

                DragFromExplorer(work, editor, files[0], target);
                // 2. library -> the same window, one capture and then two selected
                var s = settings.Clone();
                s.LibraryReadText = false;
                var index = new LibraryIndex(new LibraryStore(Path.Combine(work, "library-store")));
                thumbs = new ThumbnailCache(Path.Combine(work, "library-thumbs"));
                library = new LibraryWindow(s, null, index, thumbs, () => captures, false)
                {
                    WindowStartupLocation = WindowStartupLocation.Manual, Left = 10, Top = 10, Width = 980, Height = 680,
                };
                library.Show(); library.Activate();
                Wait(library.Ready);
                Pump(); library.UpdateLayout(); Pump();
                target.Topmost = false; target.Topmost = true;
                target.Left = library.Left + library.Width - 400; target.Top = library.Top + 380; target.Height = 240;
                Pump();
                var first = library.Results.FirstOrDefault();
                var tile = first == null ? null : library.TileFor(first);
                Check(tile != null, "the library shows a tile for the newest capture");
                if (tile != null)
                {
                    int drops = target.Drops.Count;
                    from = ScreenCentre(tile);
                    to = ScreenCentre(target);
                    if (!DragCovered(from, library, "the library tile"))
                    {
                        bool ran = RealDrag(from, to, () => library.Dispatcher.BeginInvoke(new Action(library.RefreshNow)));
                        var drop = target.Drops.Count > drops ? target.Drops.Last() : default;
                        Check(ran && target.Drops.Count == drops + 1, "a real mouse drag from a library tile reaches the window (drops: " + (target.Drops.Count - drops) + DragSummary() + ")");
                        if (drop.Formats != null) DragFormatChecks(drop, new[] { first.Path }, "library");
                        Check(CaptureFiles.LastDrag?.Result == DragDropEffects.Copy && File.Exists(first.Path), "the library drag copies and leaves the capture in place");
                        DragCardChecks("library", 1, Path.GetFileName(first.Path));
                        Check(Math.Abs(tile.Opacity - 1) < 0.001, "the library tile is back to full strength after the drag (" + tile.Opacity + ")");

                        // two selected: both files go
                        var second = library.Results.Skip(1).FirstOrDefault();
                        if (second != null)
                        {
                            RealCtrlClick(ScreenCentre(library.TileFor(first) ?? tile), ctrl: false);
                            Check(library.Selection.SequenceEqual(new[] { first }), "a real plain click selects the first Library capture");
                            Pump();
                            var secondTile = library.TileFor(second);
                            if (secondTile != null)
                            {
                                RealCtrlClick(ScreenCentre(secondTile)); // a real Ctrl+click, as a hand would
                                Check(library.IsSelected(first) && library.IsSelected(second), "a real Ctrl+click on a library tile adds it to the selection");
                            }
                            library.Select(first, false, false);
                            library.Select(second, true, false);
                            // the drag presses where the Ctrl+click just was: inside the double-click time Windows makes it a
                            // double-click (ClickCount 2), which opens the capture and narrows the selection, so wait it out
                            var settle = Stopwatch.StartNew();
                            while (settle.ElapsedMilliseconds < System.Windows.Forms.SystemInformation.DoubleClickTime + 150) { Pump(); Thread.Sleep(10); }
                            drops = target.Drops.Count;
                            DragPreview.Animate = true; // the build machines have Windows animations off; desktops have them on
                            try { RealDrag(ScreenCentre(library.TileFor(second) ?? tile), to, null); }
                            finally { DragPreview.Animate = null; }
                            var two = target.Drops.Count > drops ? target.Drops.Last() : default;
                            Check(two.Files != null && two.Files.Length == 2 && two.Files.Contains(first.Path, StringComparer.OrdinalIgnoreCase) && two.Files.Contains(second.Path, StringComparer.OrdinalIgnoreCase),
                                "dragging two selected tiles drops both files (" + (two.Files == null ? "no drop" : two.Files.Length + " files") + ")");
                            DragCardChecks("library, two selected", 2, "2 captures");
                        }
                    }
                }
                target.Close(); target = null;
                Pump();

                // 3. a real File Explorer folder window: the drop copies the file into the folder
                DragToExplorer(work, "recent strip", editor, () => editor.RecentButtons.FirstOrDefault(), b => DragPathOf((Button)b));
                if (library != null && library.Results.Count > 0)
                {
                    var item = library.Results[0];
                    library.Select(item, false, false);
                    Pump();
                    DragToExplorer(work, "library", library, () => library.TileFor(item), _ => item.Path);
                }
            }
            finally
            {
                target?.Close();
                library?.Close();
                editor?.DiscardAndClose();
                Pump();
                thumbs?.Dispose();
                settings.CaptureFolder = oldFolder;
                settings.EditorShowRecent = oldRecent;
                settings.EditorRecentHeight = oldHeight;
            }
        }

        /// <summary>v0.1.14: the card that follows the pointer during a real drag, and the faded source.</summary>
        private static void DragCardChecks(string where, int count, string title)
        {
            var d = CaptureFiles.LastDrag;
            if (d == null) { Fail(where + ": no drag was recorded"); return; }
            Check(d.PreviewError == null, where + ": the card came up without an error (" + (d.PreviewError ?? "none") + ")");
            Check(d.PreviewShown && d.PreviewMoves >= 5, where + ": a card with the thumbnail follows the pointer during the drag (" + d.PreviewMoves + " moves)");
            Check(d.PreviewIsItem, where + ": what moves is the dragged thumbnail itself, not a separate card");
            Check(d.PreviewDistance < 3, where + ": it stays under the pointer at the spot it was grabbed (" + Math.Round(d.PreviewDistance, 1) + " px off)");
            Check(d.PreviewAccepted, where + ": over a window that takes the drop, the card says " + DragPreview.CopyText);
            Check(d.PreviewCount == count && string.Equals(d.PreviewTitle, title, StringComparison.OrdinalIgnoreCase), where + ": the card names what's dragged (\"" + d.PreviewTitle + "\", " + d.PreviewCount + ")");
            Check(d.PreviewClosed, where + ": the card is gone once the drop is done");
            Check(d.SourceDimmed, where + ": the dragged thumbnail fades while it's out");
        }

        private static string DragPathOf(Button b)
        {
            var tip = (b.ToolTip as string ?? "").Split('\n');
            return tip.Length >= 2 ? Path.Combine(tip[1], tip[0]) : null;
        }

        private static string DragSummary()
        {
            var d = CaptureFiles.LastDrag;
            if (d == null) return "; no drag started";
            return "; last drag " + d.Result + (d.Error != null ? " error " + d.Error : "") + " at " + d.Ended.ToString("HH:mm:ss.fff");
        }

        private static void DragFormatChecks((string[] Formats, string[] Files, bool Png) drop, string[] expected, string where)
        {
            var f = new HashSet<string>(drop.Formats, StringComparer.OrdinalIgnoreCase);
            Check(drop.Files.Length == expected.Length && expected.All(e => drop.Files.Contains(e, StringComparer.OrdinalIgnoreCase)),
                where + ": the drop carries the capture file itself (" + string.Join(", ", drop.Files.Select(Path.GetFileName)) + ")");
            Check(f.Contains(DataFormats.FileDrop) && f.Contains("FileNameW") && f.Contains("FileName") && f.Contains(CaptureFiles.PreferredDropEffect),
                where + ": FileDrop (CF_HDROP), FileName, FileNameW and Preferred DropEffect for Explorer, the desktop and upload boxes (" + string.Join(", ", drop.Formats) + ")");
            if (expected.Length == 1)
                Check(!drop.Png && !f.Contains("PNG") && !f.Contains(DataFormats.Bitmap) && !f.Contains(DataFormats.Dib), where + ": file drop without competing clipboard image formats");
        }

        private static Point ScreenCentre(FrameworkElement e) => e.PointToScreen(new Point(e.ActualWidth / 2, e.ActualHeight / 2));

        /// <summary>True (and a failed check naming the window) when another window covers the point the drag starts from.</summary>
        private static bool DragCovered(Point at, Window owner, string what)
        {
            var mine = new WindowInteropHelper(owner).Handle;
            IntPtr root = IntPtr.Zero;
            StringBuilder cls = null, title = null;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                var hit = WindowFromPoint(new DoPoint { X = (int)at.X, Y = (int)at.Y });
                root = GetAncestor(hit, 2); // GA_ROOT
                if (root == mine) return false;
                cls = new StringBuilder(256); GetClassName(root, cls, 256);
                title = new StringBuilder(256); GetWindowText(root, title, 256);
                // The build machine's PrtScn can open Windows' Screen Snipping at any moment; close it and look again
                if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" || Process.GetProcessesByName("ScreenClippingHost").Length == 0) break;
                foreach (var p in Process.GetProcessesByName("ScreenClippingHost")) { try { p.Kill(); p.WaitForExit(2000); Line("  info closed Windows' Screen Snipping, which covered " + what); } catch (Exception) { } }
                var sw = Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < 600) { Pump(); Thread.Sleep(20); }
                owner.Activate(); Pump();
            }
            Fail(what + " is covered by another window (" + cls + " \"" + title + "\"), so a real drag can't start there");
            return true;
        }

        /// <summary>
        /// Presses at <paramref name="from"/>, moves past the system drag distance in small steps, crosses to
        /// <paramref name="to"/>, hovers there and lets go, all with SendInput from another thread while this (the UI)
        /// thread pumps, as a real mouse would. <paramref name="whilePressed"/> runs once the button is down.
        /// False when the input thread didn't finish.
        /// </summary>
        private static bool RealDrag(Point from, Point to, Action whilePressed)
        {
            bool done = false;
            Exception error = null;
            var t = new Thread(() =>
            {
                try
                {
                    DoMoveTo(from); Thread.Sleep(120);
                    DoMoveTo(new Point(from.X + 1, from.Y)); Thread.Sleep(60); // a hover first, as a hand would
                    DoButton(DoLeftDown); Thread.Sleep(150);
                    if (whilePressed != null) { whilePressed(); Thread.Sleep(900); } // the reload lands while the button is held
                    double dx = SystemParameters.MinimumHorizontalDragDistance + 2;
                    for (int i = 1; i <= 6; i++) { DoMoveTo(new Point(from.X + 1 + dx * i / 3, from.Y - i)); Thread.Sleep(35); }
                    var mid = new Point(from.X + 1 + dx * 2, from.Y - 6);
                    for (int i = 1; i <= 24; i++) { DoMoveTo(new Point(mid.X + (to.X - mid.X) * i / 24, mid.Y + (to.Y - mid.Y) * i / 24)); Thread.Sleep(30); }
                    for (int i = 0; i < 10; i++) { DoMoveTo(new Point(to.X + (i % 2) * 2, to.Y + (i % 3))); Thread.Sleep(45); }
                    DoButton(DoLeftUp);
                    var sw = Stopwatch.StartNew();
                    Thread.Sleep(150);
                    while (CaptureFiles.IsDragging && sw.ElapsedMilliseconds < 4000) Thread.Sleep(50);
                    if (CaptureFiles.IsDragging) { DoKey(0x1B); DoButton(DoLeftUp); } // never leave the OLE loop waiting
                }
                catch (Exception ex) { error = ex; }
                finally { done = true; }
            }) { IsBackground = true, Name = "NoCap self-test mouse" };
            t.Start();
            var clock = Stopwatch.StartNew();
            while (!done && clock.ElapsedMilliseconds < 30000) { Pump(); Thread.Sleep(5); }
            for (int i = 0; i < 20; i++) { Pump(); Thread.Sleep(10); }
            if (error != null) Line("  info mouse input failed: " + error.Message);
            return done && error == null;
        }

        /// <summary>A real Ctrl+click at a point (Ctrl held round the press and release).</summary>
        private static void RealCtrlClick(Point at, bool ctrl = true)
        {
            bool done = false;
            var t = new Thread(() =>
            {
                try
                {
                    DoMoveTo(at); Thread.Sleep(100);
                    var down = new DoInput { type = 1 }; down.u.ki = new DoKeyInput { vk = 0x11 };
                    if (ctrl) { DoSendInput(1, new[] { down }, Marshal.SizeOf(typeof(DoInput))); Thread.Sleep(60); }
                    DoButton(DoLeftDown); Thread.Sleep(60); DoButton(DoLeftUp); Thread.Sleep(60);
                }
                catch (Exception) { }
                finally
                {
                    var up = new DoInput { type = 1 }; up.u.ki = new DoKeyInput { vk = 0x11, flags = 2 };
                    if (ctrl) DoSendInput(1, new[] { up }, Marshal.SizeOf(typeof(DoInput)));
                    done = true;
                }
            }) { IsBackground = true };
            t.Start();
            var clock = Stopwatch.StartNew();
            while (!done && clock.ElapsedMilliseconds < 5000) { Pump(); Thread.Sleep(5); }
            for (int i = 0; i < 10; i++) { Pump(); Thread.Sleep(10); }
        }

        private static void DoMoveTo(Point p)
        {
            int vx = GetSystemMetrics(76), vy = GetSystemMetrics(77), vw = GetSystemMetrics(78), vh = GetSystemMetrics(79);
            var input = new DoInput { type = 0 };
            input.u.mi = new DoMouseInput
            {
                dx = (int)Math.Round((p.X - vx) * 65535.0 / Math.Max(1, vw - 1)),
                dy = (int)Math.Round((p.Y - vy) * 65535.0 / Math.Max(1, vh - 1)),
                dwFlags = DoMove | DoAbsolute | DoVirtualDesk,
            };
            if (DoSendInput(1, new[] { input }, Marshal.SizeOf(typeof(DoInput))) != 1) throw new InvalidOperationException("SendInput refused a mouse move (" + Marshal.GetLastWin32Error() + ")");
        }

        private static void DoButton(uint flags)
        {
            var input = new DoInput { type = 0 };
            input.u.mi = new DoMouseInput { dwFlags = flags };
            if (DoSendInput(1, new[] { input }, Marshal.SizeOf(typeof(DoInput))) != 1) throw new InvalidOperationException("SendInput refused a button");
        }

        private static void DoKey(ushort vk)
        {
            var down = new DoInput { type = 1 }; down.u.ki = new DoKeyInput { vk = vk };
            var up = new DoInput { type = 1 }; up.u.ki = new DoKeyInput { vk = vk, flags = 2 };
            DoSendInput(2, new[] { down, up }, Marshal.SizeOf(typeof(DoInput)));
        }

        private static void DragFromExplorer(string work, EditorWindow editor, string sample, Window otherTarget)
        {
            string folder = Path.Combine(work, "Explorer import " + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(folder);
            string name = "NoCap import sample";
            string path = Path.Combine(folder, name + ".png");
            File.Copy(sample, path);
            IntPtr window = IntPtr.Zero;
            try
            {
                otherTarget.Hide();
                Process.Start(new ProcessStartInfo("explorer.exe", "\"" + folder + "\"") { UseShellExecute = false });
                if (!ScPumpUntil(() => (window = FindExplorerWindow(Path.GetFileName(folder), folder)) != IntPtr.Zero, 15000))
                {
                    Skip("Explorer -> editor: no File Explorer window opened on the test folder");
                    return;
                }
                var editorOrigin = editor.PointToScreen(new Point(0, 0));
                var destination = editor.PointToScreen(new Point(180, 220));
                SetWindowPos(window, DoTopmost, (int)editorOrigin.X + 480, (int)editorOrigin.Y + 90, 530, 430, 0x0040);
                DoSetForeground(window);
                var condition = new System.Windows.Automation.OrCondition(
                    new System.Windows.Automation.PropertyCondition(System.Windows.Automation.AutomationElement.NameProperty, name),
                    new System.Windows.Automation.PropertyCondition(System.Windows.Automation.AutomationElement.NameProperty, name + ".png"));
                System.Windows.Automation.AutomationElement item = null;
                if (!ScPumpUntil(() =>
                {
                    item = System.Windows.Automation.AutomationElement.FromHandle(window)
                        ?.FindFirst(System.Windows.Automation.TreeScope.Descendants, condition);
                    return item != null && !item.Current.BoundingRectangle.IsEmpty;
                }, 6000))
                {
                    Skip("Explorer -> editor: the file item wasn't exposed by this Explorer window");
                    return;
                }
                Rect bounds = item.Current.BoundingRectangle;
                var start = new Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);
                IntPtr hit = WindowFromPoint(new DoPoint { X = (int)start.X, Y = (int)start.Y });
                if (GetAncestor(hit, 2) != window || DragCovered(destination, editor, "the editor destination for Explorer")) return;
                Check(RealDrag(start, destination, null) && ScPumpUntil(() => editor.Tabs.Any(tab => tab.SavedPath == path), 2500),
                    "a real drag from File Explorer opens a new image tab");
                Check(File.Exists(path), "a file dragged into the editor stays in its original folder");
            }
            finally
            {
                if (window != IntPtr.Zero) DoPostMessage(window, 0x10, IntPtr.Zero, IntPtr.Zero);
                otherTarget.Show();
                Pump();
            }
        }

        /// <summary>Opens a File Explorer window on an empty folder, drags a capture into its file list and checks the file was copied there.</summary>
        private static void DragToExplorer(string work, string where, Window source, Func<FrameworkElement> element, Func<FrameworkElement, string> pathOf)
        {
            string folder = Path.Combine(work, "Explorer drop " + where.Replace(' ', '-') + " " + DateTime.Now.ToString("HHmmss"));
            Directory.CreateDirectory(folder);
            IntPtr win = IntPtr.Zero;
            bool wasTopmost = source.Topmost;
            try
            {
                // the source must not be topmost: pressing on it activates it, and an active topmost window would jump
                // above Explorer (the first CI run dropped onto the editor itself). Explorer is made topmost instead.
                source.Topmost = false;
                source.Activate();
                for (int i = 0; i < 5; i++) { Pump(); Thread.Sleep(20); }
                try { Process.Start(new ProcessStartInfo("explorer.exe", "\"" + folder + "\"") { UseShellExecute = false }); }
                catch (Exception ex) { Skip(where + " -> File Explorer: explorer.exe didn't start (" + ex.Message + "); the drop onto a WPF window above is the check here"); return; }
                string name = Path.GetFileName(folder);
                var sw = Stopwatch.StartNew();
                while (win == IntPtr.Zero && sw.ElapsedMilliseconds < 15000) { Pump(); Thread.Sleep(200); win = FindExplorerWindow(name, folder); }
                if (win == IntPtr.Zero) { Skip(where + " -> File Explorer: no Explorer window opened on the folder on this machine (no shell?); the drop onto a WPF window above is the check here"); return; }
                // over the right part of the source window, leaving the capture we drag from uncovered. Explorer
                // restores its own saved size and place just after it opens, so place it until it stays there.
                var srcTopLeft = source.PointToScreen(new Point(0, 0));
                int x = (int)srcTopLeft.X + 470, y = (int)srcTopLeft.Y + 90;
                Point drop = default;
                bool hittable = false;
                string under = "";
                for (int attempt = 0; attempt < 8 && !hittable; attempt++)
                {
                    for (int i = 0; i < 12; i++) { Pump(); Thread.Sleep(40); }
                    SetWindowPos(win, DoTopmost, x, y, 520, 420, 0x0040); // SWP_SHOWWINDOW
                    DoSetForeground(win);
                    for (int i = 0; i < 8; i++) { Pump(); Thread.Sleep(40); }
                    var view = FindChild(win, "SHELLDLL_DefView");
                    GetWindowRect(view != IntPtr.Zero ? view : win, out var r);
                    drop = new Point((r.Left + r.Right) / 2, view != IntPtr.Zero ? (r.Top + r.Bottom) / 2 : r.Top + (r.Bottom - r.Top) * 2 / 3);
                    var hit = WindowFromPoint(new DoPoint { X = (int)drop.X, Y = (int)drop.Y });
                    hittable = GetAncestor(hit, 2) == win;
                    var cls = new StringBuilder(64); GetClassName(hit, cls, 64);
                    var top = new StringBuilder(64); GetClassName(GetAncestor(hit, 2), top, 64);
                    under = cls + " in " + top + (view == IntPtr.Zero ? " (no file list found)" : "") + " at " + (int)drop.X + "," + (int)drop.Y + ", Explorer at " + r.Left + "," + r.Top + "-" + r.Right + "," + r.Bottom;
                }
                Line("  info Explorer window for the " + where + " drop: " + under);
                if (!hittable) { Skip(where + " -> File Explorer: its window wouldn't stay on top at the drop point on this machine (" + under + "); the drop onto a WPF window above is the check here"); return; }
                var e = element();
                if (e == null) { Fail(where + " -> File Explorer: nothing to drag"); return; }
                string path = pathOf(e);
                var from = ScreenCentre(e);
                if (DragCovered(from, source, where + " (with Explorer open)")) return;
                int tabsBefore = (source as EditorWindow)?.TabCount ?? 0;
                RealDrag(from, drop, null);
                if (source is EditorWindow ed && ed.TabCount != tabsBefore) Line("  info the drop opened the capture in the editor instead (it landed on the editor, not Explorer)");
                string copied = Path.Combine(folder, Path.GetFileName(path ?? ""));
                sw.Restart();
                while (!File.Exists(copied) && sw.ElapsedMilliseconds < 10000) { Pump(); Thread.Sleep(100); }
                bool same = File.Exists(copied) && path != null && new FileInfo(copied).Length == new FileInfo(path).Length;
                Check(same, where + " -> a real File Explorer folder window: the drop copies the capture into the folder (" + (File.Exists(copied) ? "copied" : "not there; files: " + string.Join(", ", Directory.GetFiles(folder).Select(Path.GetFileName))) + DragSummary() + ")");
                Check(path != null && File.Exists(path), where + " -> File Explorer: the capture itself stays (copy, not move)");
            }
            finally
            {
                source.Topmost = wasTopmost;
                if (win != IntPtr.Zero) { SetWindowPos(win, DoNotTopmost, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010); DoPostMessage(win, 0x0010, IntPtr.Zero, IntPtr.Zero); } // WM_CLOSE
                for (int i = 0; i < 10; i++) { Pump(); Thread.Sleep(30); }
            }
        }

        private static IntPtr FindExplorerWindow(string name, string folder)
        {
            IntPtr found = IntPtr.Zero;
            EnumWindows((h, lp) =>
            {
                if (!IsWindowVisible(h)) return true;
                var cls = new StringBuilder(64); GetClassName(h, cls, 64);
                if (cls.ToString() != "CabinetWClass" && cls.ToString() != "ExploreWClass") return true;
                var title = new StringBuilder(512); GetWindowText(h, title, 512);
                string t = title.ToString();
                if (t.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0 || string.Equals(t, folder, StringComparison.OrdinalIgnoreCase)) { found = h; return false; }
                return true;
            }, IntPtr.Zero);
            return found;
        }

        private static IntPtr FindChild(IntPtr parent, string className)
        {
            IntPtr found = IntPtr.Zero;
            EnumChildWindows(parent, (h, lp) =>
            {
                var cls = new StringBuilder(64); GetClassName(h, cls, 64);
                if (cls.ToString() == className && IsWindowVisible(h)) { found = h; return false; }
                return true;
            }, IntPtr.Zero);
            return found;
        }
    }
}
