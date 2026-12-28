using System;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;
using NoCap.Themes;

namespace NoCap.Capture
{
    /// <summary>
    /// Small topmost note that never takes focus or clicks (so an open menu or tooltip stays open), used for the
    /// delayed-capture countdown and the scrolling-capture status. On Windows 10 2004+ it is also left out of captures.
    /// </summary>
    internal sealed class CaptureToast : Form
    {
        private string _big = "", _small = "";
        private readonly Color _back, _fore, _muted, _accent;
        private readonly float _scale;

        public CaptureToast(Size size)
        {
            var palette = ThemeManager.IsDark ? ThemeManager.DarkColors : ThemeManager.LightColors;
            _back = ColorTranslator.FromHtml(palette["Nc.Panel"]);
            _fore = ColorTranslator.FromHtml(palette["Nc.Text"]);
            _muted = ColorTranslator.FromHtml(palette["Nc.TextMuted"]);
            _accent = ColorTranslator.FromHtml(palette["Nc.Accent"]);
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            // on top through WS_EX_TOPMOST in CreateParams, never the TopMost property: WinForms applies that with a
            // SetWindowPos that activates the form, which took the focus from the window being captured or recorded
            _scale = (float)Math.Max(1.0, NoCap.Ui.Dpi.Scale);
            Size = new Size((int)(size.Width * _scale), (int)(size.Height * _scale));
            BackColor = _back;
            Opacity = 0.94;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
            Text = "NoCap";
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE | CaptureNative.WS_EX_TOPMOST | CaptureNative.WS_EX_TRANSPARENT | CaptureNative.WS_EX_LAYERED;
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            CaptureNative.ExcludeFromCapture(Handle);
        }

        public void SetText(string big, string small)
        {
            _big = big ?? ""; _small = small ?? "";
            Invalidate();
            Update();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            using (var line = new Pen(_accent, 2)) g.DrawRectangle(line, 1, 1, Width - 3, Height - 3);
            var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter };
            if (_big.Length > 0)
            {
                using (var f = new Font("Segoe UI", Height * 0.34f, FontStyle.Bold, GraphicsUnit.Pixel))
                using (var b = new SolidBrush(_fore))
                    g.DrawString(_big, f, b, new RectangleF(0, 0, Width, Height * 0.68f), fmt);
                using (var f = new Font("Segoe UI", 12f * _scale, FontStyle.Regular, GraphicsUnit.Pixel))
                using (var b = new SolidBrush(_muted))
                    g.DrawString(_small, f, b, new RectangleF(4, Height * 0.62f, Width - 8, Height * 0.34f), fmt);
            }
            else
            {
                using (var f = new Font("Segoe UI", 13f * _scale, FontStyle.Regular, GraphicsUnit.Pixel))
                using (var b = new SolidBrush(_fore))
                    g.DrawString(_small, f, b, new RectangleF(8, 0, Width - 16, Height), fmt);
            }
        }

        /// <summary>Bottom centre of the monitor under the pointer, scaled for its DPI.</summary>
        public void PlaceNearPointer()
        {
            Native.GetCursorPos(out var p);
            var wa = Screen.FromPoint(new Point(p.X, p.Y)).WorkingArea;
            Location = new Point(wa.Left + (wa.Width - Width) / 2, wa.Bottom - Height - 48);
        }

        /// <summary>A spot near <paramref name="avoid"/> but outside it, so the note isn't captured. False when there is no such spot.</summary>
        public bool PlaceOutside(Rectangle avoid)
        {
            foreach (var screen in Screen.AllScreens)
            {
                var wa = screen.WorkingArea;
                var candidates = new[]
                {
                    new Point(avoid.Left + (avoid.Width - Width) / 2, avoid.Bottom + 10),
                    new Point(avoid.Left + (avoid.Width - Width) / 2, avoid.Top - Height - 10),
                    new Point(avoid.Right + 10, avoid.Top),
                    new Point(avoid.Left - Width - 10, avoid.Top),
                    new Point(wa.Right - Width - 12, wa.Bottom - Height - 12),
                    new Point(wa.Left + 12, wa.Top + 12),
                };
                foreach (var c in candidates)
                {
                    var r = new Rectangle(c, Size);
                    if (wa.Contains(r) && !r.IntersectsWith(avoid)) { Location = c; return true; }
                }
            }
            return false;
        }
    }

    /// <summary>The countdown before a delayed capture. Esc cancels it.</summary>
    internal static class DelayCountdown
    {
        /// <summary>Counts down, then hides the countdown and waits until it's off the screen. False when Esc cancelled.</summary>
        public static async Task<bool> WaitAsync(int seconds)
        {
            if (seconds <= 0) return true;
            var toast = new CaptureToast(new Size(150, 110));
            bool cancelled = false;
            try
            {
                toast.PlaceNearPointer();
                toast.Show();
                for (int left = seconds; left > 0 && !cancelled; left--)
                {
                    toast.SetText(left.ToString(), "Esc cancels");
                    for (int t = 0; t < 10; t++)
                    {
                        await Task.Delay(100);
                        if (CaptureNative.EscapePressed()) { cancelled = true; break; }
                    }
                }
            }
            finally
            {
                toast.Hide();
                toast.Close();
                toast.Dispose();
            }
            CaptureNative.FlushComposition();
            await Task.Delay(150); // let the desktop repaint where the countdown was
            return !cancelled;
        }
    }
}
