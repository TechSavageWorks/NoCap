using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using NoCap.Recording;

namespace NoCap.Capture
{
    /// <summary>
    /// Keeps a scrolling, video or GIF capture's area visible while it runs: a bold frame just outside the area and,
    /// optionally, the rest of the screen dimmed. Every part lies outside the area, lets clicks and the mouse wheel
    /// through, and is also left out of screen captures where Windows allows it (Windows 10 2004+), so none of it
    /// ends up in the picture on any version of Windows.
    /// </summary>
    internal sealed class AreaMarker : IDisposable
    {
        private readonly RecordingBorder _border;
        private readonly List<Form> _dim = new List<Form>();

        public AreaMarker(Rectangle area, bool dimOutside)
        {
            _border = new RecordingBorder(area);
            if (!dimOutside) return;
            var screen = ScreenCapture.VirtualScreen;
            var outer = Rectangle.Inflate(area, RecordingBorder.Thickness, RecordingBorder.Thickness);
            foreach (var r in Around(screen, outer)) _dim.Add(new DimPanel(r));
        }

        public Rectangle Area => _border.Area;
        public int DimPanels => _dim.Count;
        public bool Excluded => _border.Excluded;

        /// <summary>The parts of the screen outside the hole: above, below, left and right of it.</summary>
        internal static IEnumerable<Rectangle> Around(Rectangle screen, Rectangle hole)
        {
            hole = Rectangle.Intersect(screen, hole);
            if (hole.IsEmpty) { yield return screen; yield break; }
            if (hole.Top > screen.Top) yield return new Rectangle(screen.Left, screen.Top, screen.Width, hole.Top - screen.Top);
            if (hole.Bottom < screen.Bottom) yield return new Rectangle(screen.Left, hole.Bottom, screen.Width, screen.Bottom - hole.Bottom);
            if (hole.Left > screen.Left) yield return new Rectangle(screen.Left, hole.Top, hole.Left - screen.Left, hole.Height);
            if (hole.Right < screen.Right) yield return new Rectangle(hole.Right, hole.Top, screen.Right - hole.Right, hole.Height);
        }

        public void Show()
        {
            foreach (var d in _dim) d.Show();
            _border.Show();
        }

        public void SetPaused(bool paused) => _border.SetPaused(paused);

        public void Dispose()
        {
            foreach (var d in _dim) { try { d.Close(); d.Dispose(); } catch { } }
            _dim.Clear();
            try { _border.Close(); _border.Dispose(); } catch { }
        }

        private sealed class DimPanel : Form
        {
            public DimPanel(Rectangle bounds)
            {
                AutoScaleMode = AutoScaleMode.None;
                FormBorderStyle = FormBorderStyle.None;
                StartPosition = FormStartPosition.Manual;
                ShowInTaskbar = false;
                // on top through WS_EX_TOPMOST in CreateParams, never the TopMost property: WinForms applies that with a
            // SetWindowPos that activates the form, which took the focus from the window being captured or recorded
                BackColor = Color.Black;
                Opacity = 0.35;
                Bounds = bounds;
                Text = "NoCap capture area";
            }

            protected override bool ShowWithoutActivation => true;

            protected override CreateParams CreateParams
            {
                get
                {
                    var cp = base.CreateParams;
                    cp.ExStyle |= 0x80000 /* LAYERED */ | 0x20 /* TRANSPARENT */ | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE | 0x8 /* TOPMOST */;
                    return cp;
                }
            }

            protected override void OnHandleCreated(EventArgs e)
            {
                base.OnHandleCreated(e);
                CaptureExclusion.TryExclude(Handle);
            }

            protected override void WndProc(ref Message m)
            {
                const int WM_NCHITTEST = 0x84, HTTRANSPARENT = -1;
                if (m.Msg == WM_NCHITTEST) { m.Result = (IntPtr)HTTRANSPARENT; return; }
                if (m.Msg == Native.WM_DPICHANGED) { m.Result = IntPtr.Zero; return; }
                base.WndProc(ref m);
            }
        }
    }
}
