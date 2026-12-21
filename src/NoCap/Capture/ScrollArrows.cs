using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using NoCap.Themes;

namespace NoCap.Capture
{
    /// <summary>
    /// The direction arrows a scrolling capture offers when it starts: round buttons in the picked area (up at the top,
    /// down at the bottom, right at the right edge, and down-right when both axes scroll). Clicking one
    /// asks NoCap to scroll that way by itself to the end; turning the mouse wheel instead (over the page or over an
    /// arrow) hides them, and the capture carries on as scroll-it-yourself. The buttons never take focus, so the page keeps
    /// it, and they are left out of screen captures on Windows 10 2004+; where Windows can't leave them out they sit just
    /// outside the area instead.
    /// </summary>
    internal sealed class ScrollArrows : IDisposable
    {
        /// <summary>Button size in DIPs, and the gap between a button and the area's edge.</summary>
        public const int SizeDip = 44, GapDip = 14;

        private readonly Dictionary<string, Arrow> _arrows = new Dictionary<string, Arrow>();
        private readonly Rectangle _area;
        private readonly float _s;

        /// <summary>"Up", "Down", "Right" or "Both" once an arrow was clicked; null until then.</summary>
        public string Chosen { get; private set; }
        /// <summary>True once the wheel was turned over an arrow (the turn is passed on to the page underneath).</summary>
        public bool WheelTurned { get; private set; }
        internal IntPtr WheelTarget { get; private set; }
        internal bool WheelPosted { get; private set; }
        /// <summary>True while the arrows are up.</summary>
        public bool Showing { get; private set; }
        /// <summary>True when Windows leaves the arrows out of screen captures (then they sit inside the area).</summary>
        public bool Excluded { get; private set; }

        public ScrollArrows(Rectangle area)
        {
            _area = area;
            _s = (float)Math.Max(1.0, NoCap.Ui.Dpi.Scale);
            int size = (int)Math.Round(SizeDip * _s);
            foreach (var dir in new[] { "Up", "Down", "Right", "Both" })
            {
                var a = new Arrow(this, dir, size);
                // An unseen Form can defer CreateControl. Exclusion is known only after its handle exists.
                _ = a.Handle;
                _arrows[dir] = a;
            }
            Excluded = true;
            foreach (var a in _arrows.Values) Excluded &= a.Excluded;
            var screen = Screen.FromRectangle(area).Bounds;
            foreach (var kv in _arrows) kv.Value.Bounds = Place(area, screen, kv.Key, size, (int)Math.Round(GapDip * _s), Excluded);
        }

        /// <summary>
        /// Where an arrow goes (pure, for the self-test). Inside the area when Windows leaves it out of captures: Down at
        /// the bottom centre, Right at the middle of the right edge, Both in the bottom right corner, each a gap in from the
        /// edge. Otherwise just outside those edges, kept on the screen (so on a full-screen area it ends up inside).
        /// </summary>
        internal static Rectangle Place(Rectangle area, Rectangle screen, string dir, int size, int gap, bool inside)
        {
            int cx = area.Left + area.Width / 2 - size / 2, cy = area.Top + area.Height / 2 - size / 2;
            int bottom = inside ? area.Bottom - gap - size : area.Bottom + gap;
            int right = inside ? area.Right - gap - size : area.Right + gap;
            Rectangle r;
            switch (dir)
            {
                case "Up": r = new Rectangle(cx, inside ? area.Top + gap : area.Top - gap - size, size, size); break;
                case "Down": r = new Rectangle(cx, bottom, size, size); break;
                case "Right": r = new Rectangle(right, cy, size, size); break;
                default: r = new Rectangle(right, bottom, size, size); break;
            }
            // keep it on the screen; a small area may push Right and Both on top of Down, so Both moves up a little
            r.X = Math.Max(screen.Left, Math.Min(screen.Right - size, r.X));
            r.Y = Math.Max(screen.Top, Math.Min(screen.Bottom - size, r.Y));
            return r;
        }

        /// <summary>Shows the arrows for the ways that can scroll.</summary>
        public void Show(bool vertical, bool right, bool both)
        {
            if (Chosen != null || WheelTurned) return;
            Set("Up", vertical); Set("Down", vertical); Set("Right", right); Set("Both", both);
            Showing = vertical || right || both;
        }

        /// <summary>Changes which arrows show while they're up (once it's known what really scrolls).</summary>
        public void Offer(bool vertical, bool right, bool both)
        {
            if (!Showing) return;
            Show(vertical, right, both);
        }

        private void Set(string dir, bool on)
        {
            var a = _arrows[dir];
            if (on && !a.Visible) a.Show();
            else if (!on && a.Visible) a.Hide();
        }

        public void Hide()
        {
            Showing = false;
            foreach (var a in _arrows.Values) if (a.Visible) a.Hide();
        }

        // Older Windows cannot exclude overlay windows. A full-screen selection can leave no space outside it.
        public Action HideForFrame()
        {
            if (!Showing || Excluded) return null;
            List<Arrow> hidden = null;
            foreach (var arrow in _arrows.Values)
            {
                if (!arrow.Visible || arrow.Excluded || !arrow.Bounds.IntersectsWith(_area)) continue;
                if (hidden == null) hidden = new List<Arrow>();
                hidden.Add(arrow);
                arrow.Hide();
            }
            if (hidden == null) return null;
            return () => { foreach (var arrow in hidden) arrow.Show(); };
        }

        /// <summary>For the self-test: where an arrow is on screen, or empty when it isn't showing.</summary>
        internal Rectangle BoundsOf(string dir) => _arrows.TryGetValue(dir, out var a) && a.Visible ? a.Bounds : Rectangle.Empty;

        public void Dispose()
        {
            foreach (var a in _arrows.Values) { try { a.Close(); a.Dispose(); } catch { } }
            _arrows.Clear();
            Showing = false;
        }

        private void Clicked(string dir)
        {
            if (!Showing || Chosen != null) return;
            Chosen = dir;
            Hide();
        }

        [DllImport("user32.dll", EntryPoint = "PostMessageW")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool PostMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ScreenToClient(IntPtr window, ref Native.POINT point);

        private void Wheel(int message, IntPtr wParam, IntPtr lParam)
        {
            if (!Showing) return;
            WheelTurned = true;
            Hide();

            // Forward the original delta and modifier keys to the window now under the arrow.
            // Reinjecting a global wheel event can route it to a different window after the arrow closes.
            long coordinate = lParam.ToInt64();
            var point = new Native.POINT { X = unchecked((short)coordinate), Y = unchecked((short)(coordinate >> 16)) };
            WheelTarget = CaptureNative.WindowFromPoint(point);
            if (WheelTarget == IntPtr.Zero) return;

            WheelPosted = PostWheel(WheelTarget, point, message, wParam, lParam);
            if (!WheelPosted)
                Log.Warn("Could not forward the scroll arrow's wheel event to the window underneath.");
        }

        // Automatic fallback for a wheel turn that left the view unchanged. Only use the
        // foreground window under the selected spot while the cursor is still there.
        internal static bool WheelAt(Point spot, int notches, bool horizontal)
        {
            if (!Native.GetCursorPos(out var point) || point.X != spot.X || point.Y != spot.Y) return false;
            var target = CaptureNative.WindowFromPoint(point);
            if (target == IntPtr.Zero || CaptureNative.GetAncestor(target, CaptureNative.GA_ROOT) != Native.GetForegroundWindow()) return false;
            const int WM_MOUSEWHEEL = 0x020A, WM_MOUSEHWHEEL = 0x020E;
            var delta = new IntPtr(unchecked(notches * CaptureNative.WHEEL_DELTA << 16));
            return PostWheel(target, point, horizontal ? WM_MOUSEHWHEEL : WM_MOUSEWHEEL, delta, Coordinates(point));
        }

        private static IntPtr Coordinates(Native.POINT p) =>
            new IntPtr(unchecked((int)((uint)(ushort)p.X | ((uint)(ushort)p.Y << 16))));

        private static bool PostWheel(IntPtr target, Native.POINT point, int message, IntPtr wParam, IntPtr lParam)
        {
            // Refresh the hovered control in the same window queue. Mouse moves use
            // client coordinates, wheel messages use the original screen coordinates.
            if (ScreenToClient(target, ref point))
            {
                const int WM_MOUSEMOVE = 0x0200;
                var keys = new IntPtr(wParam.ToInt64() & 0xFFFF);
                PostMessage(target, WM_MOUSEMOVE, keys, Coordinates(point));
            }
            return PostMessage(target, message, wParam, lParam);
        }

        /// <summary>One round button.</summary>
        private sealed class Arrow : Form
        {
            private readonly ScrollArrows _owner;
            private readonly string _dir;
            private readonly Color _fill, _fillHot, _mark, _ring;
            private bool _hot;

            public bool Excluded { get; private set; }

            public Arrow(ScrollArrows owner, string dir, int size)
            {
                _owner = owner; _dir = dir;
                var palette = ThemeManager.IsDark ? ThemeManager.DarkColors : ThemeManager.LightColors;
                Color C(string key) => ColorTranslator.FromHtml(palette[key]);
                _fill = C("Nc.Accent"); _mark = C("Nc.OnAccent"); _ring = Color.FromArgb(200, 255, 255, 255);
                _fillHot = ControlPaint.Light(_fill, 0.25f);
                AutoScaleMode = AutoScaleMode.None;
                FormBorderStyle = FormBorderStyle.None;
                StartPosition = FormStartPosition.Manual;
                ShowInTaskbar = false;
                Size = new Size(size, size);
                BackColor = _fill;
                Cursor = Cursors.Hand;
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
                Text = dir == "Up" ? "Scroll up automatically" : dir == "Down" ? "Scroll down automatically" : dir == "Right" ? "Scroll right automatically" : "Scroll down and right automatically";
                AccessibleName = Text;
                using (var path = new GraphicsPath()) { path.AddEllipse(0, 0, size, size); Region = new Region(path); }
            }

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
                const int WM_MOUSEACTIVATE = 0x21, MA_NOACTIVATE = 3, WM_MOUSEWHEEL = 0x20A, WM_MOUSEHWHEEL = 0x20E;
                if (m.Msg == WM_MOUSEACTIVATE) { m.Result = (IntPtr)MA_NOACTIVATE; return; }
                if (m.Msg == Native.WM_DPICHANGED) { m.Result = IntPtr.Zero; return; }
                if (m.Msg == WM_MOUSEWHEEL || m.Msg == WM_MOUSEHWHEEL)
                {
                    m.Result = IntPtr.Zero;
                    _owner.Wheel(m.Msg, m.WParam, m.LParam);
                    return;
                }
                base.WndProc(ref m);
            }

            protected override void OnMouseEnter(EventArgs e) { _hot = true; Invalidate(); base.OnMouseEnter(e); }
            protected override void OnMouseLeave(EventArgs e) { _hot = false; Invalidate(); base.OnMouseLeave(e); }

            protected override void OnMouseUp(MouseEventArgs e)
            {
                base.OnMouseUp(e);
                if (e.Button == MouseButtons.Left && ClientRectangle.Contains(e.Location)) _owner.Clicked(_dir);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                float w = Width;
                using (var fill = new SolidBrush(_hot ? _fillHot : _fill)) g.FillEllipse(fill, 0, 0, w - 1, w - 1);
                using (var ring = new Pen(_ring, Math.Max(1f, w / 30f))) g.DrawEllipse(ring, w / 30f, w / 30f, w - 1 - w / 15f, w - 1 - w / 15f);
                // a chevron arrow pointing the way it scrolls
                var st = g.Save();
                g.TranslateTransform(w / 2, w / 2);
                g.RotateTransform(_dir == "Up" ? 180 : _dir == "Down" ? 0 : _dir == "Right" ? -90 : -45);
                using (var pen = new Pen(_mark, w / 11f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                {
                    float a = w * 0.2f;
                    g.DrawLine(pen, 0, -a, 0, a);
                    g.DrawLines(pen, new[] { new PointF(-a * 0.8f, a * 0.2f), new PointF(0, a), new PointF(a * 0.8f, a * 0.2f) });
                }
                g.Restore(st);
            }
        }
    }
}
