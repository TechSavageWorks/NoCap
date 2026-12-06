using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace NoCap.Capture
{
    // The current stable view must still be the rejected view when this timer fires.
    // Recovery clears even a warning that hasn't been shown yet.
    internal sealed class ScrollGapNotice
    {
        private long? _rejectedAt;
        private bool _visible;

        public bool Reject(long now)
        {
            if (_rejectedAt.HasValue) return false;
            _rejectedAt = now;
            return true;
        }

        public bool ShowIfDue(long now)
        {
            if (_visible || !_rejectedAt.HasValue || now - _rejectedAt.Value < 400) return false;
            _visible = true;
            return true;
        }

        public bool Clear()
        {
            bool wasVisible = _visible;
            _rejectedAt = null;
            _visible = false;
            return wasVisible;
        }
    }

    /// <summary>
    /// The "view doesn't line up" warning of a scroll-it-yourself capture: a bold banner in the capture area with an arrow
    /// pointing back (up, or left for a sideways capture), shown while the newest view can't be joined because the
    /// scroll went past the end of the last one. It goes as soon as a view joins again. Clicks and the wheel go through
    /// it to the page, it never takes focus, and it is left out of screen captures on Windows 10 2004+; where Windows
    /// can't leave it out it sits just outside the area instead (the capture keeps reading the area meanwhile).
    /// </summary>
    internal sealed class ScrollWarning : Form
    {
        public static readonly Size SizeDip = new Size(420, 92);
        public const int GapDip = 12;

        private readonly bool _horizontal;
        private readonly float _s;
        private static readonly Color Back = Color.FromArgb(0xB9, 0x1C, 0x1C), Fore = Color.White, Soft = Color.FromArgb(0xFE, 0xE2, 0xE2);

        /// <summary>True when Windows leaves the banner out of screen captures (then it sits inside the area).</summary>
        public bool Excluded { get; private set; }
        public string Title => "View doesn’t line up";
        public string Detail => _horizontal ? "Scroll back left a little until this goes away" : "Scroll back up a little until this goes away";

        public ScrollWarning(Rectangle area, bool horizontal)
        {
            _horizontal = horizontal;
            _s = (float)Math.Max(1.0, NoCap.Ui.Dpi.Scale);
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            BackColor = Back;
            Opacity = 0.94;
            Text = "NoCap: scrolling view doesn’t line up";
            AccessibleName = Title + ". " + Detail;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
            CreateHandle();   // so Excluded is known before it's placed
            var size = new Size((int)Math.Round(SizeDip.Width * _s), (int)Math.Round(SizeDip.Height * _s));
            Bounds = Place(area, Screen.FromRectangle(area).Bounds, size, (int)Math.Round(GapDip * _s), Excluded);
            using (var path = Rounded(new Rectangle(0, 0, Width, Height), (int)(12 * _s))) Region = new Region(path);
        }

        /// <summary>
        /// Where the banner goes (pure, for the self-test). Inside the area when Windows leaves it out of captures:
        /// centred across, a third of the way down, narrowed to fit a small area. Otherwise just above the area, or just
        /// below it when there's no room above, always on the screen.
        /// </summary>
        internal static Rectangle Place(Rectangle area, Rectangle screen, Size size, int gap, bool inside)
        {
            int w = Math.Min(size.Width, Math.Max(80, (inside ? area.Width : screen.Width) - 2 * gap)), h = size.Height;
            int x = area.Left + (area.Width - w) / 2, y;
            if (inside) y = Math.Max(area.Top + gap, Math.Min(area.Bottom - gap - h, area.Top + area.Height / 3 - h / 2));
            else y = area.Top - gap - h >= screen.Top ? area.Top - gap - h : area.Bottom + gap;
            x = Math.Max(screen.Left, Math.Min(screen.Right - w, x));
            y = Math.Max(screen.Top, Math.Min(screen.Bottom - h, y));
            return new Rectangle(x, y, w, h);
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                // click-through: the wheel and clicks belong to the page under it
                cp.ExStyle |= Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE | CaptureNative.WS_EX_TOPMOST | CaptureNative.WS_EX_TRANSPARENT | CaptureNative.WS_EX_LAYERED;
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Excluded = NoCap.Recording.CaptureExclusion.TryExclude(Handle);
        }

        protected override void WndProc(ref Message m)
        {
            const int WM_MOUSEACTIVATE = 0x21, MA_NOACTIVATE = 3, WM_NCHITTEST = 0x84, HTTRANSPARENT = -1;
            if (m.Msg == WM_MOUSEACTIVATE) { m.Result = (IntPtr)MA_NOACTIVATE; return; }
            if (m.Msg == WM_NCHITTEST) { m.Result = (IntPtr)HTTRANSPARENT; return; }
            if (m.Msg == Native.WM_DPICHANGED) { m.Result = IntPtr.Zero; return; }
            base.WndProc(ref m);
        }

        private static GraphicsPath Rounded(Rectangle r, int radius)
        {
            var p = new GraphicsPath();
            int d = radius * 2;
            p.AddArc(r.Left, r.Top, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Top, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            float pad = 16 * _s, icon = Height - 2 * pad;
            // a white circle with a red arrow pointing back the way to scroll
            using (var circle = new SolidBrush(Fore)) g.FillEllipse(circle, pad, pad, icon, icon);
            var st = g.Save();
            g.TranslateTransform(pad + icon / 2, pad + icon / 2);
            g.RotateTransform(_horizontal ? -90 : 0);
            using (var pen = new Pen(Back, icon / 9f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                float a = icon * 0.24f;
                g.DrawLine(pen, 0, a, 0, -a);
                g.DrawLines(pen, new[] { new PointF(-a * 0.8f, -a * 0.2f), new PointF(0, -a), new PointF(a * 0.8f, -a * 0.2f) });
            }
            g.Restore(st);
            float tx = pad * 2 + icon, tw = Width - tx - pad;
            var fmt = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap, LineAlignment = StringAlignment.Center };
            using (var big = new Font("Segoe UI Semibold", 22f * _s, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var small = new Font("Segoe UI", 14f * _s, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var fore = new SolidBrush(Fore))
            using (var soft = new SolidBrush(Soft))
            {
                g.DrawString(Title, big, fore, new RectangleF(tx, pad - 2 * _s, tw, 30 * _s), fmt);
                g.DrawString(Detail, small, soft, new RectangleF(tx, pad + 30 * _s, tw, 24 * _s), fmt);
            }
        }
    }
}
