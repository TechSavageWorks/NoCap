using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace NoCap.Recording
{
    /// <summary>Icons for the recorder and review windows, in the same 16 x 16 line style as Ui/Icons.</summary>
    internal static class RecIcons
    {
        public const string Pause = "M5.5,3 V13 M10.5,3 V13";
        public const string Play = "M4.5,2.5 L13,8 L4.5,13.5 Z";
        public const string Loop = "M3,9 V6.5 A2.5,2.5 0 0 1 5.5,4 H12 M10,2 L12,4 L10,6 M13,7 V9.5 A2.5,2.5 0 0 1 10.5,12 H4 M6,10 L4,12 L6,14";
        public const string Stop = "M3.5,3.5 H12.5 V12.5 H3.5 Z";
        public const string Cancel = "M4,4 L12,12 M12,4 L4,12";
        public const string Mic = "M8,1.5 A2.5,2.5 0 0 0 5.5,4 V7.5 A2.5,2.5 0 0 0 10.5,7.5 V4 A2.5,2.5 0 0 0 8,1.5 Z M3,7.5 A5,5 0 0 0 13,7.5 M8,12.5 V14.5 M5.5,14.5 H10.5";
        public const string Speaker = "M2,6 H5 L9,2.5 V13.5 L5,10 H2 Z M11.5,5.5 A3.5,3.5 0 0 1 11.5,10.5 M13.2,3.5 A6,6 0 0 1 13.2,12.5";
        public const string Cut = "M4,3 A1.8,1.8 0 1 0 4,6.6 A1.8,1.8 0 1 0 4,3 Z M4,9.4 A1.8,1.8 0 1 0 4,13 A1.8,1.8 0 1 0 4,9.4 Z M5.6,5.6 L14,12 M5.6,10.4 L14,4";
        public const string Keep = "M2.5,3 V13 M13.5,3 V13 M5,8 H11 M9,6 L11,8 L9,10 M7,6 L5,8 L7,10";
        public const string Trash = "M3,4.5 H13 M6,4.5 V2.5 H10 V4.5 M4.5,4.5 L5.3,14 H10.7 L11.5,4.5";
        public const string Frame = "M2,3 H14 V13 H2 Z M2,11 L6,7 L9,10 L11,8 L14,11";
        public const string Film = "M2,2.5 H14 V13.5 H2 Z M4.5,2.5 V13.5 M11.5,2.5 V13.5 M2,6 H4.5 M2,10 H4.5 M11.5,6 H14 M11.5,10 H14";
        public const string Gif = "M2,3 H14 V13 H2 Z M5,6.5 H7 M5,6.5 V9.5 H7 V8.2 M9,6.5 V9.5 M11,9.5 V6.5 H12.8 M11,8 H12.3";
        public const string MarkIn = "M4,2.5 V13.5 M4,8 H12 M9,5 L12,8 L9,11";
        public const string MarkOut = "M12,2.5 V13.5 M12,8 H4 M7,5 L4,8 L7,11";
    }

    /// <summary>Keeps NoCap's own recording windows out of the recording.</summary>
    internal static class CaptureExclusion
    {
        private const uint WDA_EXCLUDEFROMCAPTURE = 0x11;

        /// <summary>Windows 10 version 2004 (build 19041) and later support excluding a window from screen capture.</summary>
        public static bool Supported
        {
            get
            {
                var v = Environment.OSVersion.Version;
                return v.Major > 10 || (v.Major == 10 && v.Build >= 19041);
            }
        }

        /// <summary>True when the window is now invisible to capture (BitBlt included).</summary>
        public static bool TryExclude(IntPtr hwnd)
        {
            if (!Supported || hwnd == IntPtr.Zero) return false;
            try { return SetWindowDisplayAffinity(hwnd, WDA_EXCLUDEFROMCAPTURE); }
            catch (EntryPointNotFoundException) { return false; }
        }

        [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint dwAffinity);
    }

    /// <summary>
    /// A dashed frame just outside the recorded area. Click-through, never activated, excluded from capture where
    /// Windows allows, and drawn outside the area anyway so it never appears in the recording.
    /// </summary>
    internal sealed class RecordingBorder : Form
    {
        public const int Thickness = 4;
        private bool _paused;
        public Rectangle Area { get; }

        public bool Excluded { get; private set; }

        public RecordingBorder(Rectangle area)
        {
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            // on top through WS_EX_TOPMOST in CreateParams, never the TopMost property: WinForms applies that with a
            // SetWindowPos that activates the form, which took the focus from the window being captured or recorded
            BackColor = Color.FromArgb(255, 0, 255);
            TransparencyKey = BackColor;
            Area = area;
            Bounds = Rectangle.Inflate(area, Thickness, Thickness);
            Text = "NoCap recording area";
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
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
            Excluded = CaptureExclusion.TryExclude(Handle);
        }

        protected override void WndProc(ref Message m)
        {
            const int WM_NCHITTEST = 0x84, HTTRANSPARENT = -1;
            if (m.Msg == WM_NCHITTEST) { m.Result = (IntPtr)HTTRANSPARENT; return; }
            if (m.Msg == Native.WM_DPICHANGED) { m.Result = IntPtr.Zero; return; }
            base.WndProc(ref m);
        }

        public void SetPaused(bool paused)
        {
            if (_paused == paused) return;
            _paused = paused;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            // a solid band of the accent colour with a thin white edge on each side, readable on light and dark screens
            var accent = _paused ? Color.FromArgb(0xF0, 0xB5, 0x4A) : Color.FromArgb(0xE5, 0x39, 0x35);
            using (var white = new SolidBrush(Color.White))
            using (var band = new SolidBrush(accent))
            {
                g.FillRectangle(white, 0, 0, Width, Thickness);
                g.FillRectangle(white, 0, Height - Thickness, Width, Thickness);
                g.FillRectangle(white, 0, 0, Thickness, Height);
                g.FillRectangle(white, Width - Thickness, 0, Thickness, Height);
                int t = Thickness - 2;
                g.FillRectangle(band, 1, 1, Width - 2, t);
                g.FillRectangle(band, 1, Height - 1 - t, Width - 2, t);
                g.FillRectangle(band, 1, 1, t, Height - 2);
                g.FillRectangle(band, Width - 1 - t, 1, t, Height - 2);
            }
        }
    }
}
