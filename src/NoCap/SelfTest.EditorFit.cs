using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using NoCap.Capture;
using NoCap.Themes;

namespace NoCap
{
    // v0.1.8: the editor takes the shape of each capture, also when the capture joins an open editor as a tab.
    internal static partial class SelfTest
    {
        private static void TestEditorFit(AppSettings settings)
        {
            var work = new Rect(0, 0, 2560, 1352);
            var chrome = new Size(285, 230);
            var min = new Size(560, 460);
            var b = Editor.EditorWindow.CaptureWindowBounds(new Size(890, 883), chrome, work, min, null, out double z);
            Check(z == 1 && Math.Abs(b.Width - (890 + 285)) < 0.5 && Math.Abs(b.Height - (883 + 230)) < 0.5,
                "an 890 x 883 capture opens at 100% with the picture area exactly its size (" + b.Width + " x " + b.Height + ")");
            b = Editor.EditorWindow.CaptureWindowBounds(new Size(4000, 1000), chrome, work, min, null, out z);
            double picW = b.Width - chrome.Width, picH = b.Height - chrome.Height;
            Check(z < 1 && Math.Abs(picW / picH - 4.0) < 0.05, "a capture too big for the screen keeps its shape when fitted (" + Math.Round(picW) + " x " + Math.Round(picH) + ")");
            b = Editor.EditorWindow.CaptureWindowBounds(new Size(600, 500), chrome, work, min, new Point(2500, 1300), out z);
            Check(b.Right <= work.Right && b.Bottom <= work.Bottom, "the window stays on the screen when centred near its edge");

            bool tabs = settings.EditorOpenInTabs;
            settings.EditorOpenInTabs = true;
            Editor.EditorWindow wide = null;
            try
            {
                wide = new Editor.EditorWindow(SampleImage(1500, 400), null, "Wide", settings, null) { ShowActivated = false };
                wide.Show();
                for (int i = 0; i < 5; i++) Pump();
                double wideW = wide.Width;
                var square = new Editor.EditorWindow(SampleImage(400, 380), null, "Square", settings, null) { ShowActivated = false };
                Check(Editor.EditorWindow.OpenAsTab(square), "a new capture joins the open editor as a tab");
                for (int i = 0; i < 5; i++) Pump();
                Check(wide.Width < wideW - 100 && wide.Width < 800, "the editor takes the new capture's shape (" + Math.Round(wideW) + " -> " + Math.Round(wide.Width) + " wide)");
                Check(wide.Zoom >= 0.95, "and shows it at or near 100% on this " + Math.Round(SystemParameters.WorkArea.Height) + " px high screen (" + Math.Round(wide.Zoom * 100) + "%)");
            }
            finally
            {
                settings.EditorOpenInTabs = tabs;
                wide?.DiscardAndClose();
            }
            TestEditorCanvasScrollbars(settings);
        }

        private static void TestEditorCanvasScrollbars(AppSettings settings)
        {
            var originalTheme = ThemeManager.Requested;
            var previousRecent = settings.EditorShowRecent;
            settings.EditorShowRecent = false;
            CloseScreenSnipping();
            var work = SystemParameters.WorkArea;
            var editor = new Editor.EditorWindow(SampleImage(1400, 1200), null, "Canvas scrollbar test", settings, null)
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = work.X + 45, Top = work.Y + 28, Width = 790, Height = 575, Topmost = true
            };
            try
            {
                editor.Show(); editor.Activate(); ScPumpFor(300);
                var viewer = Descendants(editor).OfType<ScrollViewer>().Single(v => v.Name == "EditorCanvasScrollViewer");
                var canvasStyle = (Style)viewer.Resources[typeof(ScrollBar)];
                var h = new WindowInteropHelper(editor).Handle;
                Native.SetForegroundWindow(h);
                Check(!ReferenceEquals(editor.RecentScroller.TryFindResource(typeof(ScrollBar)), canvasStyle),
                    "canvas rail: other areas retain their existing scrollbar style");

                var fixtures = Path.Combine(_dir, "editor-scrollbar");
                Directory.CreateDirectory(fixtures);
                foreach (var theme in new[] { ThemeManager.Dark, ThemeManager.Light })
                {
                    ThemeManager.Apply(theme);
                    editor.ZoomTo(8);
                    viewer.ScrollToHorizontalOffset(0); viewer.ScrollToVerticalOffset(0);
                    CaptureNative.SetCursorPos((int)work.Left + 5, (int)work.Top + 5);
                    editor.UpdateLayout(); ScPumpFor(150);
                    var bars = Descendants(viewer).OfType<ScrollBar>().Where(b => b.IsVisible).ToArray();
                    Check(bars.Length == 2 && bars.Any(b => b.Orientation == Orientation.Horizontal) && bars.Any(b => b.Orientation == Orientation.Vertical),
                        "canvas rail (" + theme + "): both orientations show when the zoomed image overflows");
                    Save(Render(editor), Path.Combine(fixtures, "canvas-scrollbar-" + theme.ToLowerInvariant() + ".png"));

                    foreach (var bar in bars)
                    {
                        bool vertical = bar.Orientation == Orientation.Vertical;
                        string label = "canvas rail (" + theme + ", " + bar.Orientation + ")";
                        var track = bar.Template.FindName("PART_Track", bar) as Track;
                        var rail = bar.Template.FindName("Rail", bar) as Border;
                        var thumb = track?.Thumb;
                        var painted = thumb?.Template?.FindName("ThumbFill", thumb) as Border;
                        double thickness = vertical ? bar.ActualWidth : bar.ActualHeight;
                        double length = thumb == null ? 0 : vertical ? thumb.ActualHeight : thumb.ActualWidth;
                        Check(thickness >= 17.5 && length >= 23.5 && painted != null
                            && (vertical ? painted.ActualWidth : painted.ActualHeight) >= 12,
                            label + ": 18 DIP rail and at least 24 DIP grab length even at 800%");
                        Check(!bar.IsMouseOver && rail?.Background is SolidColorBrush trackColor
                            && painted?.Background is SolidColorBrush thumbColor && Contrast(thumbColor.Color.ToString(), trackColor.Color.ToString()) >= 4.5,
                            label + ": thumb is clearly visible at rest, at least 4.5:1 against the rail");
                        if (track == null || thumb == null || painted == null) continue;

                        double Position() => vertical ? viewer.VerticalOffset : viewer.HorizontalOffset;
                        void Reset()
                        {
                            if (vertical) viewer.ScrollToVerticalOffset(0); else viewer.ScrollToHorizontalOffset(0);
                            editor.UpdateLayout(); Pump();
                        }
                        void Click(FrameworkElement e)
                        {
                            var at = ScreenCentre(e);
                            ScClick(new System.Drawing.Point((int)Math.Round(at.X), (int)Math.Round(at.Y)));
                        }
                        var lineBefore = bar.Template.FindName("LineBefore", bar) as RepeatButton;
                        var lineAfter = bar.Template.FindName("LineAfter", bar) as RepeatButton;
                        if (lineBefore == null || lineAfter == null) { Check(false, label + ": both line buttons exist"); continue; }
                        Reset();
                        Click(lineAfter);
                        double afterLine = Position();
                        Click(lineBefore);
                        Check(afterLine > 0 && Position() < afterLine, label + ": actual arrow clicks scroll one step in each direction");
                        Reset();
                        Click(track.IncreaseRepeatButton);
                        double afterPage = Position();
                        Click(track.DecreaseRepeatButton);
                        Check(afterPage >= (vertical ? viewer.ViewportHeight : viewer.ViewportWidth) * 0.85 && Position() < afterPage,
                            label + ": real track clicks scroll a page in either direction");
                        Reset();
                        var start = ScreenCentre(thumb);
                        var end = track.PointToScreen(new Point(track.ActualWidth / 2, track.ActualHeight / 2));
                        Check(!DragCovered(start, editor, label) && RealDrag(start, end, null) && Position() > afterPage,
                            label + ": dragging the thumb scrolls the image in the right direction");
                        Reset();
                        CaptureNative.SetCursorPos((int)work.Left + 5, (int)work.Top + 5);
                        ScPumpFor(70); // leave both thumbs at rest for the next orientation's contrast check
                    }
                    if (theme == ThemeManager.Dark) TestEditorWheelAxes(editor, viewer);
                    editor.FitToWindow(); editor.UpdateLayout(); ScPumpFor(100);
                    Check(!Descendants(viewer).OfType<ScrollBar>().Any(b => b.IsVisible),
                        "canvas rail (" + theme + "): Fit hides the rails when the entire capture is visible");
                }
            }
            finally
            {
                editor.DiscardAndClose();
                settings.EditorShowRecent = previousRecent;
                ThemeManager.Apply(originalTheme);
            }
        }


        private static void TestEditorWheelAxes(Editor.EditorWindow editor, ScrollViewer viewer)
        {
            if (SystemParameters.WheelScrollLines == 0)
            {
                Skip("editor wheel gestures: Windows mouse wheel scrolling is disabled on this fixture");
                return;
            }
            viewer.ScrollToHorizontalOffset(0); viewer.ScrollToVerticalOffset(0);
            var at = viewer.PointToScreen(new Point(viewer.ActualWidth / 3, viewer.ActualHeight / 3));
            CaptureNative.SetCursorPos((int)Math.Round(at.X), (int)Math.Round(at.Y));
            ScPumpFor(120);
            if (DragCovered(at, editor, "editor wheel canvas")) return;

            void Turn(int notches, byte modifier = 0)
            {
                if (modifier != 0) ScKeyEvent(modifier, 0, 0, UIntPtr.Zero);
                try { ScPumpFor(60); CaptureNative.Wheel(notches, false); ScPumpFor(170); }
                finally { if (modifier != 0) ScKeyEvent(modifier, 0, 2, UIntPtr.Zero); }
                ScPumpFor(60);
            }

            double zoom = editor.Zoom;
            Turn(-2);
            double y = viewer.VerticalOffset;
            Check(y > 0 && viewer.HorizontalOffset == 0 && editor.Zoom == zoom,
                "editor wheel: plain wheel scrolls vertically, not sideways or zoom");
            Turn(-2, 0x10);
            double x = viewer.HorizontalOffset;
            Check(x > 0 && viewer.VerticalOffset == y && editor.Zoom == zoom,
                "editor wheel: real Shift+wheel down moves the canvas right without vertical motion");
            Turn(2, 0x10);
            Check(viewer.HorizontalOffset < x && viewer.VerticalOffset == y && editor.Zoom == zoom,
                "editor wheel: Shift+wheel up reverses horizontally without vertical motion");
            Turn(-1, 0x11);
            Check(editor.Zoom < zoom, "editor wheel: Ctrl+wheel still zooms");
        }

    }
}
