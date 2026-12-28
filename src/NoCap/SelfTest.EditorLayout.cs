using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using NoCap.Capture;
using NoCap.Editor;
using DPoint = System.Drawing.Point;
using DRect = System.Drawing.Rectangle;

namespace NoCap
{
    /// <summary>Copy after every change, the resizable sidebar and recent strip, and picking NoCap's own editor in the picker.</summary>
    internal static partial class SelfTest
    {
        private static void EditorAutoCopy(EditorWindow editor, AppSettings settings)
        {
            bool was = settings.EditorAutoCopy;
            try
            {
                settings.EditorAutoCopy = true;
                int before = editor.AutoCopyCount;
                editor.AddAnnotation(new Annotation { Kind = Tool.Rectangle, A = new Point(20, 20), B = new Point(120, 90), Colour = Colors.Red, Stroke = 3 });
                editor.AddAnnotation(new Annotation { Kind = Tool.Ellipse, A = new Point(140, 20), B = new Point(220, 90), Colour = Colors.Blue, Stroke = 3 });
                var sw = Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < 3000 && editor.AutoCopyCount == before) { Pump(); Thread.Sleep(20); }
                for (int i = 0; i < 20; i++) { Pump(); Thread.Sleep(20); }
                Check(editor.AutoCopyCount == before + 1, "two quick changes copy the picture once by themselves (" + (editor.AutoCopyCount - before) + ")");
                var final = editor.RenderFinal();
                System.Windows.Media.Imaging.BitmapSource clip = null;
                try { clip = Clipboard.ContainsImage() ? Clipboard.GetImage() : null; } catch (Exception ex) { Skip("clipboard couldn't be read here: " + ex.Message); }
                if (clip != null) Check(clip.PixelWidth == final.PixelWidth && clip.PixelHeight == final.PixelHeight, "the clipboard holds the edited picture (" + clip.PixelWidth + " x " + clip.PixelHeight + ")");

                settings.EditorAutoCopy = false;
                int off = editor.AutoCopyCount;
                editor.Undo();
                for (int i = 0; i < 30; i++) { Pump(); Thread.Sleep(20); }
                Check(editor.AutoCopyCount == off, "with the option off, changes aren't copied");
                editor.Undo();
            }
            finally { settings.EditorAutoCopy = was; }
        }

        private static void EditorResize(EditorWindow editor, AppSettings settings)
        {
            if (editor.Width < 1000 || editor.Height < 680) { editor.Width = Math.Max(editor.Width, 1000); editor.Height = Math.Max(editor.Height, 680); Pump(); editor.UpdateLayout(); } // room for the layout checks (a small capture opens a small editor since 0.1.8)
            double panel = settings.EditorPanelWidth, recent = settings.EditorRecentHeight;
            bool showRecent = settings.EditorShowRecent;
            try
            {
                editor.SetPanelWidth(320); Pump(); editor.UpdateLayout();
                Check(Math.Abs(editor.PanelActualWidth - 320) < 2 && settings.EditorPanelWidth == 320, "the tool settings sidebar can be made wider (" + editor.PanelActualWidth + " px), and the width is kept");
                editor.SetPanelWidth(5000); Pump();
                Check(settings.EditorPanelWidth <= EditorWindow.MaxPanelWidth, "the sidebar stops at " + EditorWindow.MaxPanelWidth + " px");
                editor.SetPanelWidth(10); Pump();
                Check(settings.EditorPanelWidth == EditorWindow.MinPanelWidth, "the sidebar can't be squeezed below " + EditorWindow.MinPanelWidth + " px");

                settings.EditorShowRecent = true;
                editor.SetRecentHeight(150); Pump(); editor.UpdateLayout();
                Check(Math.Abs(editor.RecentActualHeight - 150) < 2 && settings.EditorRecentHeight == 150, "the recent captures strip can be made taller (" + editor.RecentActualHeight + " px), and the height is kept");
                editor.SetRecentHeight(1); Pump();
                Check(settings.EditorRecentHeight == EditorWindow.MinRecentHeight, "the strip can't be squeezed below " + EditorWindow.MinRecentHeight + " px");
            }
            finally
            {
                editor.SetPanelWidth(panel > 0 ? panel : 236);
                settings.EditorShowRecent = showRecent;
                editor.SetRecentHeight(recent > 0 ? recent : 70);
                Pump();
            }
        }

        /// <summary>Hovering NoCap's own editor in the picker finds its buttons, and a click takes the editor window.</summary>
        private static void TestOverlayOnOwnEditor(AppSettings settings)
        {
            OwnWindowParts.Install();
            var vs = ScreenCapture.VirtualScreen;
            var editor = new EditorWindow(SampleImage(400, 260), null, "Own window", settings, null)
            {
                WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = true, Topmost = true,
            };
            var tool = new Window { Width = 160, Height = 80, WindowStyle = WindowStyle.ToolWindow, ShowInTaskbar = false, Title = "Toast", Left = vs.X + 20, Top = vs.Y + 20, ShowActivated = false };
            try
            {
                editor.Show();
                double dpi = Math.Max(1, Ui.Dpi.Scale);
                editor.Left = vs.X / dpi + 40; editor.Top = vs.Y / dpi + 40; editor.Width = 900; editor.Height = 620;
                tool.Show();
                for (int i = 0; i < 10; i++) { Pump(); Thread.Sleep(30); }
                IntPtr hwnd = new WindowInteropHelper(editor).Handle;
                Check(ScreenCapture.IsCapturableOwnWindow(hwnd, editor.Title) && !ScreenCapture.IsCapturableOwnWindow(new WindowInteropHelper(tool).Handle, tool.Title),
                    "the editor counts as a window to capture; a tool window (like a toast) doesn't");

                var copy = Descendants(editor).OfType<Button>().FirstOrDefault(b => (b.ToolTip as string ?? "").StartsWith("Copy the finished image", StringComparison.Ordinal));
                if (copy == null) { Fail("the editor's Copy button wasn't found"); return; }
                var c = copy.PointToScreen(new Point(copy.ActualWidth / 2, copy.ActualHeight / 2));
                var at = new DPoint((int)c.X, (int)c.Y);

                using (var frozen = ScreenCapture.CaptureVirtualScreen(out var vb))
                using (var picker = new RegionSelector(frozen, vb, true))
                {
                    picker.Show();
                    Pump();
                    DPoint C(DPoint p) => new DPoint(p.X - vb.X, p.Y - vb.Y);
                    picker.TestMove(C(at));
                    var h = picker.Highlighted;
                    string chain = string.Join(" > ", picker.Chain.Select(t => t.IsScreen ? "Screen" : t.IsTopLevel ? "Window" : t.Label));
                    Check(h != null && !h.IsTopLevel && !h.IsScreen && h.Bounds.Contains(at) && h.Bounds.Width >= 300, "hovering inside the editor highlights its content first: " + (h?.Label ?? "nothing") + " " + h?.Bounds + " (" + chain + ")");
                    for (int i = 0; i < 10 && picker.Highlighted != null && picker.Highlighted.Bounds.Width >= 300; i++) picker.TestWheel(-1);
                    h = picker.Highlighted;
                    Check(h != null && h.IsOwn && !h.IsTopLevel && h.Bounds.Contains(at) && h.Bounds.Width < 300 && h.Bounds.Height < 80,
                        "wheel down reaches the editor's Copy button: " + (h?.Label ?? "nothing") + " " + h?.Bounds + " (" + chain + ")");
                    Check(picker.Chain.Any(t => t.IsTopLevel && t.Handle == hwnd) && picker.Chain.Count >= 4, "the editor window and its parts are levels under the pointer: " + chain);
                    for (int i = 0; i < 10 && picker.Highlighted != null && !picker.Highlighted.IsTopLevel; i++) picker.TestWheel(+1);
                    Check(picker.Highlighted != null && picker.Highlighted.IsTopLevel && picker.Highlighted.Handle == hwnd, "wheel up reaches the whole editor window");
                    picker.TestClick(C(at));
                    Check(picker.SelectedWindow == hwnd && !picker.SelectedRegion.IsEmpty, "a click captures the editor (" + picker.SelectedRegion + ")");
                }
            }
            catch (Exception ex) { Fail("own editor in the picker: " + ex); }
            finally { tool.Close(); editor.DiscardAndClose(); Pump(); }
        }
    
        /// <summary>A magnifier lands exactly where the drag showed it: the area dragged over stays put, the loupe sits beside it.</summary>
        private static void EditorMagnifierStays(EditorWindow editor)
        {
            int before = editor.Items.Count;
            // Alt drags corner to corner (every magnifier drag before v0.1.11); without Alt the drag starts at the centre (TestFocusTools)
            var (shown, added) = editor.TestDragMagnifier(new Point(100, 120), new Point(180, 180), System.Windows.Input.ModifierKeys.Alt);
            var src = added.SourceRect;
            Check(Math.Abs(src.X - 100) < 1 && Math.Abs(src.Y - 120) < 1 && Math.Abs(src.Right - 180) < 1 && Math.Abs(src.Bottom - 180) < 1,
                "the magnified area is the area dragged over (" + src + ")");
            Check(shown.A == added.A && shown.B == added.B && shown.Source == added.Source && Math.Abs(shown.Zoom - added.Zoom) < 1e-9,
                "the magnifier doesn't move when the mouse is let go (shown " + shown.Box + ", added " + added.Box + ")");
            Check(!added.Box.IntersectsWith(src), "the loupe sits beside the area, not on it");
            var (_, click) = editor.TestDragMagnifier(new Point(300, 200), new Point(300, 200));
            Check(Math.Abs(click.Source.X - 300) < 1 && Math.Abs(click.Source.Y - 200) < 1, "a click magnifies around the spot clicked");
            while (editor.Items.Count > before) editor.Undo();
            editor.SelectTool(Tool.Select);
        }

        /// <summary>Cut out joins the parts with no line by default; a line, its colour and width, and the edge depth and size are settings.</summary>
        private static void EditorCutOutSeams(EditorWindow editor, AppSettings settings)
        {
            var keep = (settings.EditorSeamStyle, settings.EditorSeamDepth, settings.EditorSeamSize, settings.EditorSeamLine, settings.EditorSeamLineColour, settings.EditorSeamLineWidth);
            try
            {
                var fresh = new AppSettings();
                Check(fresh.EditorSeamStyle == "Straight" && !fresh.EditorSeamLine, "cut out joins the edges with no line by default");
                // two flat colours: no line means every pixel is one of them
                var topC = Hex("#1E88E5"); var bottomC = Hex("#FDD835");
                int Argb(Color k) => (k.A << 24) | (k.R << 16) | (k.G << 8) | k.B;
                int top = Argb(topC), bottom = Argb(bottomC), red = Argb(Colors.Red);
                var img = Solid(120, 200, topC, new Int32Rect(0, 100, 120, 100), bottomC);
                var plain = ReadPixels(ImageOps.CutOut(img, 80, 120, true, new SeamOptions()));
                bool clean = true;
                for (int y = 0; y < 160; y++) for (int x = 0; x < 120; x++) { var c = Px(plain, 120, x, y); if (c != top && c != bottom) clean = false; }
                Check(clean && Px(plain, 120, 60, 79) == top && Px(plain, 120, 60, 80) == bottom, "with no line the two parts meet directly");
                var lined = ReadPixels(ImageOps.CutOut(img, 80, 120, true, new SeamOptions { Line = true, LineColour = Colors.Red, LineWidth = 3 }));
                Check(Px(lined, 120, 60, 79) == red && Px(lined, 120, 60, 80) == red && Px(lined, 120, 60, 81) == red && Px(lined, 120, 60, 77) == top,
                    "a 3 px red line marks the join when turned on");
                var shade = ReadPixels(ImageOps.CutOut(img, 80, 120, true, SeamOptions.Of(SeamStyle.Straight, line: true)));
                Check(Near(Px(shade, 120, 60, 80), Color.FromRgb((byte)(bottomC.R * 0.55), (byte)(bottomC.G * 0.55), (byte)(bottomC.B * 0.55)), 2), "the shade line still darkens the join like before");

                int Reach(SeamOptions o)
                {
                    var px = ReadPixels(ImageOps.CutOut(img, 80, 120, true, o));
                    int lo = 160, hi = 0;
                    for (int x = 0; x < 120; x++) for (int y = 0; y < 160; y++) if (Px(px, 120, x, y) == bottom) { lo = Math.Min(lo, y); hi = Math.Max(hi, y); break; }
                    return hi - lo;
                }
                int shallow = Reach(new SeamOptions { Style = SeamStyle.Wave, Depth = 3, Size = 30 });
                int deep = Reach(new SeamOptions { Style = SeamStyle.Wave, Depth = 15, Size = 30 });
                Check(deep > shallow + 15 && shallow <= 7, "edge depth changes how far a wavy edge reaches (" + shallow + " vs " + deep + " px)");
                int torn = Reach(new SeamOptions { Style = SeamStyle.Torn, Depth = 12, Size = 24 });
                Check(torn >= 8, "a torn edge reaches about its depth (" + torn + " px)");

                settings.EditorSeamStyle = "Wave"; settings.EditorSeamDepth = 12; settings.EditorSeamSize = 54; settings.EditorSeamLine = true; settings.EditorSeamLineColour = "#E53935"; settings.EditorSeamLineWidth = 2;
                var s = editor.Seam;
                Check(s.Style == SeamStyle.Wave && s.Depth == 12 && s.Size == 54 && s.Line && s.LineColour == Hex("#E53935") && s.LineWidth == 2, "the editor cuts with the seam chosen in its sidebar");
                editor.SelectTool(Tool.CutOut); Pump();
                editor.SetSeam(o => o.EditorSeamLine = false); Pump();
                Check(!editor.Seam.Line, "turning the line off sticks");
                editor.SelectTool(Tool.Select);
            }
            finally
            {
                (settings.EditorSeamStyle, settings.EditorSeamDepth, settings.EditorSeamSize, settings.EditorSeamLine, settings.EditorSeamLineColour, settings.EditorSeamLineWidth) = keep;
            }
        }
}
}
