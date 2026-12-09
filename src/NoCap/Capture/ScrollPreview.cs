using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using NoCap.Themes;

namespace NoCap.Capture
{
    /// <summary>
    /// The live preview of a scrolling capture (like Snagit's): a small always-on-top panel beside the area showing the
    /// stitched picture as it grows, shrunk to fit and kept on its newest part, with a frame and size counter and Stop
    /// (keep what's captured) and Cancel buttons. It never takes focus, so the scrolled window keeps it. It sits beside
    /// the area on the side with the most room on that monitor (a corner away from the area when there's none) and is
    /// left out of screen captures on Windows 10 2004+; where Windows can't leave it out, it is only shown outside the area.
    /// </summary>
    internal sealed class ScrollPreview : Form
    {
        /// <summary>Panel size in DIPs: what it would like, and the least that's still useful.</summary>
        public static readonly Size Wanted = new Size(300, 520), Least = new Size(220, 230);

        private readonly Color _back, _line, _fore, _muted, _accent, _onAccent, _ground, _hover;
        private readonly float _s;
        private Bitmap _image;
        private int _imageLength, _imageShown;   // scaled rows (or columns) in all, and how many of them are shown
        private bool _horizontal, _up;
        private string _title = "Scrolling capture", _counter = "Starting…", _hint = ScrollingCapture.KeysHint;
        private int _hot;   // 1 = Stop under the pointer, 2 = Cancel
        private int _pressed;

        public bool StopRequested { get; private set; }
        public bool CancelRequested { get; private set; }
        /// <summary>True when Windows leaves the panel out of screen captures.</summary>
        public bool Excluded { get; private set; }
        /// <summary>True when the panel is entirely outside the captured area.</summary>
        public bool Beside { get; private set; }
        public int Updates { get; private set; }
        public int ShownFrames { get; private set; }
        public int ShownLength { get; private set; }
        public string CounterText => _counter;

        public ScrollPreview()
        {
            var palette = ThemeManager.IsDark ? ThemeManager.DarkColors : ThemeManager.LightColors;
            Color C(string key) => ColorTranslator.FromHtml(palette[key]);
            _back = C("Nc.Panel"); _line = C("Nc.Line"); _fore = C("Nc.Text"); _muted = C("Nc.TextMuted");
            _accent = C("Nc.Accent"); _onAccent = C("Nc.OnAccent"); _ground = C("Nc.Ground"); _hover = C("Nc.Hover");
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            // CreateParams supplies WS_EX_TOPMOST without WinForms activating this preview.
            _s = (float)Math.Max(1.0, NoCap.Ui.Dpi.Scale);
            Size = new Size(Px(Wanted.Width), Px(Wanted.Height));
            BackColor = _back;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Text = "NoCap scrolling capture preview";
        }

        private int Px(double dip) => (int)Math.Round(dip * _s);

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE | CaptureNative.WS_EX_TOPMOST;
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
            const int WM_MOUSEACTIVATE = 0x21, MA_NOACTIVATE = 3;
            if (m.Msg == WM_MOUSEACTIVATE) { m.Result = (IntPtr)MA_NOACTIVATE; return; }
            if (m.Msg == Native.WM_DPICHANGED) { m.Result = IntPtr.Zero; return; }
            base.WndProc(ref m);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { _image?.Dispose(); _image = null; }
            base.Dispose(disposing);
        }

        // ---------------- placement ----------------

        /// <summary>
        /// Places the panel beside <paramref name="area"/> on its monitor. False when it would have to cover part of the
        /// area and Windows can't leave it out of captures (older Windows): then it isn't shown.
        /// </summary>
        public bool PlaceBeside(Rectangle area)
        {
            CreateHandle();   // so Excluded is known
            var wa = Screen.FromRectangle(area).WorkingArea;
            var r = Arrange(area, wa, new Size(Px(Wanted.Width), Px(Wanted.Height)), new Size(Px(Least.Width), Px(Least.Height)), Px(12), Px(8), out bool beside);
            Bounds = r;
            Beside = beside;
            return beside || Excluded;
        }

        /// <summary>
        /// Where the panel goes (pure, for the self-test): on the side of the area with the most room on its monitor's
        /// working area, <paramref name="gap"/> away from the area (clear of its outline), at most <paramref name="wanted"/>
        /// and at least <paramref name="least"/> in size. When no side has room, the least-size panel goes in the corner
        /// of the monitor that covers least of the area and is farthest from its centre (where the wheel scrolls), and
        /// <paramref name="beside"/> is false if it still overlaps.
        /// </summary>
        internal static Rectangle Arrange(Rectangle area, Rectangle wa, Size wanted, Size least, int gap, int margin, out bool beside)
        {
            int maxW = Math.Min(wanted.Width, wa.Width - 2 * margin), maxH = Math.Min(wanted.Height, wa.Height - 2 * margin);
            int Clamp(int v, int lo, int hi) => Math.Max(lo, Math.Min(hi, v));
            var found = new List<Rectangle>();
            // right, left: as tall as wanted, level with the area's top
            int roomRight = wa.Right - margin - (area.Right + gap), roomLeft = area.Left - gap - (wa.Left + margin);
            int roomBelow = wa.Bottom - margin - (area.Bottom + gap), roomAbove = area.Top - gap - (wa.Top + margin);
            int y = Clamp(area.Top, wa.Top + margin, wa.Bottom - margin - maxH);
            if (roomRight >= least.Width && maxH >= least.Height) { int w = Math.Min(maxW, roomRight); found.Add(new Rectangle(area.Right + gap, y, w, maxH)); }
            if (roomLeft >= least.Width && maxH >= least.Height) { int w = Math.Min(maxW, roomLeft); found.Add(new Rectangle(area.Left - gap - w, y, w, maxH)); }
            if (roomBelow >= least.Height && maxW >= least.Width)
            {
                int h = Math.Min(maxH, roomBelow);
                found.Add(new Rectangle(Clamp(area.Right - maxW, wa.Left + margin, wa.Right - margin - maxW), area.Bottom + gap, maxW, h));
            }
            if (roomAbove >= least.Height && maxW >= least.Width)
            {
                int h = Math.Min(maxH, roomAbove);
                found.Add(new Rectangle(Clamp(area.Right - maxW, wa.Left + margin, wa.Right - margin - maxW), area.Top - gap - h, maxW, h));
            }
            Rectangle best = Rectangle.Empty;
            foreach (var r in found)
                if (best.IsEmpty || (long)r.Width * r.Height > (long)best.Width * best.Height) best = r;
            if (!best.IsEmpty) { beside = true; return best; }

            // no room beside it: the corner that covers least of the area, away from its centre
            int cw = Math.Min(least.Width, wa.Width - 2 * margin), ch = Math.Min(least.Height, wa.Height - 2 * margin);
            var centre = new Point(area.Left + area.Width / 2, area.Top + area.Height / 2);
            var corners = new[]
            {
                new Rectangle(wa.Left + margin, wa.Top + margin, cw, ch),
                new Rectangle(wa.Right - margin - cw, wa.Top + margin, cw, ch),
                new Rectangle(wa.Left + margin, wa.Bottom - margin - ch, cw, ch),
                new Rectangle(wa.Right - margin - cw, wa.Bottom - margin - ch, cw, ch),
            };
            long Cover(Rectangle r) { var i = Rectangle.Intersect(r, area); return i.IsEmpty ? 0 : (long)i.Width * i.Height; }
            double Away(Rectangle r) { double dx = r.Left + r.Width / 2.0 - centre.X, dy = r.Top + r.Height / 2.0 - centre.Y; return dx * dx + dy * dy; }
            best = corners[0];
            foreach (var r in corners)
            {
                bool better = (r.Contains(centre) ? 1 : 0) < (best.Contains(centre) ? 1 : 0)
                    || ((r.Contains(centre) == best.Contains(centre)) && (Cover(r) < Cover(best) || (Cover(r) == Cover(best) && Away(r) > Away(best))));
                if (better) best = r;
            }
            beside = !best.IntersectsWith(Rectangle.Inflate(area, gap / 2, gap / 2));   // clear of the area's outline too
            return best;
        }

        // ---------------- content ----------------

        public void SetHint(string hint) { _hint = hint ?? ""; Invalidate(); }

        /// <summary>Shows the stitched picture so far, shrunk to fit and on its newest part, with the counter.</summary>
        public void UpdateFrom(ScrollStitcher stitcher, bool horizontal, string title = null, bool up = false)
        {
            if (stitcher == null || stitcher.Frames == 0 || IsDisposed) return;
            if (title != null) _title = title;
            var box = ImageBox;
            int boxAcross = horizontal ? box.Height : box.Width, boxAlong = horizontal ? box.Width : box.Height;
            var px = stitcher.SampleTail(boxAcross, boxAlong, out int w, out int h);
            if (px.Length == 0) return;
            if (horizontal) { px = ScrollStitcher.Transpose(px, w, h); int t = w; w = h; h = t; }
            if (up) px = ScrollingCapture.ReverseRows(px, w, h);
            var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                for (int y = 0; y < h; y++) Marshal.Copy(px, y * w, data.Scan0 + y * data.Stride, w);
            }
            finally { bmp.UnlockBits(data); }
            _image?.Dispose();
            _image = bmp;
            _horizontal = horizontal;
            _up = up;
            double scale = Math.Min(1.0, boxAcross / (double)stitcher.Width);
            _imageLength = (int)Math.Round(stitcher.Length * scale);
            _imageShown = horizontal ? w : h;
            ShownFrames = stitcher.Frames;
            ShownLength = stitcher.Length;
            _counter = stitcher.Frames + (stitcher.Frames == 1 ? " frame · " : " frames · ") + stitcher.Length.ToString("N0") + (horizontal ? " px wide" : " px tall");
            Updates++;
            Invalidate();
            Update();
        }

        private Rectangle ImageBox => new Rectangle(Px(12), Px(58), Width - Px(24), Height - Px(58) - Px(56));
        private Rectangle StopRect => new Rectangle(Width - Px(12) - Px(76), Height - Px(12) - Px(30), Px(76), Px(30));
        private Rectangle CancelRect => new Rectangle(Width - Px(12) - Px(76) - Px(8) - Px(76), Height - Px(12) - Px(30), Px(76), Px(30));

        /// <summary>The Stop and Cancel buttons on screen (for the self-test's clicks).</summary>
        internal Rectangle StopButtonOnScreen => RectangleToScreen(StopRect);
        internal Rectangle CancelButtonOnScreen => RectangleToScreen(CancelRect);
        internal Bitmap ShownImage => _image;

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            using (var line = new Pen(_line, 1)) g.DrawRectangle(line, 0, 0, Width - 1, Height - 1);
            var left = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
            var right = new StringFormat(left) { Alignment = StringAlignment.Far };
            var centre = new StringFormat(left) { Alignment = StringAlignment.Center };
            using (var title = new Font("Segoe UI Semibold", 13f * _s, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var small = new Font("Segoe UI", 12f * _s, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var fore = new SolidBrush(_fore))
            using (var muted = new SolidBrush(_muted))
            {
                int counterW = (int)Math.Ceiling(g.MeasureString(_counter, small).Width) + Px(4);
                g.DrawString(_counter, small, muted, new RectangleF(Width - Px(12) - counterW, Px(10), counterW, Px(22)), right);
                g.DrawString(_title, title, fore, new RectangleF(Px(12), Px(10), Math.Max(Px(40), Width - Px(30) - counterW), Px(22)), left);
                g.DrawString(_hint, small, muted, new RectangleF(Px(12), Px(32), Width - Px(24), Px(20)), left);

                // the picture: on the ground colour, inside a hairline, newest part showing
                var box = ImageBox;
                using (var ground = new SolidBrush(_ground)) g.FillRectangle(ground, box);
                if (_image != null)
                {
                    int x = box.Left + (_horizontal ? box.Width - _image.Width : (box.Width - _image.Width) / 2);
                    int y = box.Top + (_horizontal ? (box.Height - _image.Height) / 2 : (!_up && _imageShown >= box.Height ? box.Height - _image.Height : 0));
                    g.InterpolationMode = InterpolationMode.NearestNeighbor;
                    g.PixelOffsetMode = PixelOffsetMode.Half;
                    g.DrawImageUnscaled(_image, x, y);
                    if (_imageLength > _imageShown && _imageLength > 0)
                    {
                        // where the shown part sits in the whole: a slim position bar along the far edge
                        using (var track = new SolidBrush(_line))
                        using (var thumb = new SolidBrush(_muted))
                        {
                            if (_horizontal)
                            {
                                var t = new Rectangle(box.Left, box.Bottom - Px(3), box.Width, Px(3));
                                g.FillRectangle(track, t);
                                int tw = Math.Max(Px(12), t.Width * _imageShown / _imageLength);
                                g.FillRectangle(thumb, new Rectangle(t.Right - tw, t.Top, tw, t.Height));
                            }
                            else
                            {
                                var t = new Rectangle(box.Right - Px(3), box.Top, Px(3), box.Height);
                                g.FillRectangle(track, t);
                                int th = Math.Max(Px(12), t.Height * _imageShown / _imageLength);
                                g.FillRectangle(thumb, new Rectangle(t.Left, _up ? t.Top : t.Bottom - th, t.Width, th));
                            }
                        }
                    }
                }
                using (var line = new Pen(_line, 1)) g.DrawRectangle(line, box.Left, box.Top, box.Width - 1, box.Height - 1);

                // Cancel (quiet) and Stop (the one accent)
                var cancel = CancelRect;
                using (var b = new SolidBrush(_hot == 2 ? _hover : _back)) g.FillRectangle(b, cancel);
                using (var line = new Pen(_line, 1)) g.DrawRectangle(line, cancel.Left, cancel.Top, cancel.Width - 1, cancel.Height - 1);
                g.DrawString("Cancel", small, fore, cancel, centre);
                var stop = StopRect;
                using (var b = new SolidBrush(_hot == 1 ? ControlPaint.Dark(_accent, 0.08f) : _accent)) g.FillRectangle(b, stop);
                using (var onAccent = new SolidBrush(_onAccent)) g.DrawString("Stop", small, onAccent, stop, centre);
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int hot = StopRect.Contains(e.Location) ? 1 : CancelRect.Contains(e.Location) ? 2 : 0;
            if (hot != _hot) { _hot = hot; Cursor = hot != 0 ? Cursors.Hand : Cursors.Default; Invalidate(); }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hot != 0) { _hot = 0; Invalidate(); }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            _pressed = StopRect.Contains(e.Location) ? 1 : CancelRect.Contains(e.Location) ? 2 : 0;
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left) return;
            int at = StopRect.Contains(e.Location) ? 1 : CancelRect.Contains(e.Location) ? 2 : 0;
            // a press that began on the other button doesn't count; one Windows didn't report (a first click) does
            if (at != 0 && (at == _pressed || _pressed == 0))
            {
                if (at == 1) RequestStop(); else RequestCancel();
            }
            _pressed = 0;
        }

        /// <summary>Finish with what's captured (the Stop button, Space or Enter).</summary>
        public void RequestStop() { StopRequested = true; _hint = "Finishing…"; Invalidate(); }

        /// <summary>Throw the capture away (the Cancel button, or Esc).</summary>
        public void RequestCancel() { CancelRequested = true; _hint = "Cancelling…"; Invalidate(); }
    }
}
