using System;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace NoCap.Recording
{
    /// <summary>
    /// The review window's timeline: the recording as a track with cut parts shaded, a selection between in and out
    /// handles, and the playhead. Drag a handle to move it, click or drag anywhere else to scrub.
    /// </summary>
    internal sealed class TimelineControl : FrameworkElement
    {
        private const double Pad = 12, Top = 4, TrackHeight = 30, HandleGrab = 8;
        private enum Drag { None, Playhead, In, Out }
        private Drag _drag;

        public TrimPlan Plan { get; set; }
        public long In { get; set; }
        public long Out { get; set; }
        public long Playhead { get; set; }
        public long Duration => Plan?.Duration ?? 0;

        public event Action<long> Scrubbed;
        public event Action<long, long> SelectionChanged;

        public TimelineControl()
        {
            Focusable = true;
            Height = 54;
            Cursor = Cursors.Hand;
            FocusVisualStyle = (Style)Application.Current.TryFindResource("Nc.Focus");
            Themes.ThemeManager.Changed += InvalidateVisual;
            Unloaded += (s, e) => Themes.ThemeManager.Changed -= InvalidateVisual;
        }

        private double Span => Math.Max(1, ActualWidth - 2 * Pad);
        private double X(long t) => Pad + (Duration > 0 ? Span * t / Duration : 0);
        private long T(double x) => Duration <= 0 ? 0 : Math.Max(0, Math.Min(Duration, (long)((x - Pad) / Span * Duration)));

        private Brush B(string key) => (Brush)TryFindResource(key) ?? Brushes.Gray;

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth;
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, ActualHeight)); // hit-testable everywhere
            var track = new Rect(Pad, Top, Span, TrackHeight);
            dc.DrawRoundedRectangle(B("Nc.Raised"), new Pen(B("Nc.Line"), 1), track, 4, 4);
            if (Duration <= 0) return;

            // selection
            double sx = X(Math.Min(In, Out)), ex = X(Math.Max(In, Out));
            if (ex - sx >= 1) dc.DrawRectangle(B("Nc.AccentSoft"), null, new Rect(sx, Top + 1, ex - sx, TrackHeight - 2));

            // cut parts
            if (Plan != null)
            {
                var cut = B("Nc.DangerSoft");
                var edge = new Pen(B("Nc.Danger"), 1);
                foreach (var r in Plan.Removed)
                {
                    double a = X(r.Start), b = X(r.End);
                    var rect = new Rect(a, Top + 1, Math.Max(1, b - a), TrackHeight - 2);
                    dc.DrawRectangle(cut, null, rect);
                    // diagonal hatching so cut parts don't rely on colour alone
                    dc.PushClip(new RectangleGeometry(rect));
                    for (double x = a - TrackHeight; x < b; x += 7) dc.DrawLine(edge, new Point(x, Top + TrackHeight), new Point(x + TrackHeight, Top));
                    dc.Pop();
                }
            }

            // handles
            var accent = B("Nc.Accent");
            foreach (var t in new[] { In, Out })
            {
                double x = X(t);
                dc.DrawRoundedRectangle(accent, null, new Rect(x - 3, Top - 2, 6, TrackHeight + 4), 2, 2);
                dc.DrawLine(new Pen(Brushes.White, 1), new Point(x, Top + 9), new Point(x, Top + TrackHeight - 9));
            }

            // playhead
            double px = X(Playhead);
            var text = B("Nc.Text");
            dc.DrawLine(new Pen(text, 2), new Point(px, Top - 2), new Point(px, Top + TrackHeight + 2));
            var tri = new StreamGeometry();
            using (var g = tri.Open())
            {
                g.BeginFigure(new Point(px - 5, Top - 4), true, true);
                g.LineTo(new Point(px + 5, Top - 4), true, false);
                g.LineTo(new Point(px, Top + 2), true, false);
            }
            tri.Freeze();
            dc.DrawGeometry(text, null, tri);

            // labels
            var muted = B("Nc.TextMuted");
            double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            var face = new Typeface("Segoe UI");
            var start = new FormattedText(Format(0), CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face, 11, muted, dpi);
            var end = new FormattedText(Format(Duration), CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face, 11, muted, dpi);
            dc.DrawText(start, new Point(Pad, Top + TrackHeight + 4));
            dc.DrawText(end, new Point(w - Pad - end.Width, Top + TrackHeight + 4));
            if (Plan != null && Plan.IsEdited)
            {
                var kept = new FormattedText("After edits: " + Format(Plan.OutputDuration), CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face, 11, muted, dpi);
                dc.DrawText(kept, new Point((w - kept.Width) / 2, Top + TrackHeight + 4));
            }
        }

        public static string Format(long t)
        {
            var ts = TimeSpan.FromTicks(Math.Max(0, t));
            return (ts.TotalHours >= 1 ? ((int)ts.TotalHours) + ":" + ts.Minutes.ToString("00") : ((int)ts.TotalMinutes).ToString()) + ":" + ts.Seconds.ToString("00") + "." + (ts.Milliseconds / 100);
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            Focus();
            double x = e.GetPosition(this).X;
            double di = Math.Abs(x - X(In)), dout = Math.Abs(x - X(Out));
            if (Math.Min(di, dout) <= HandleGrab) _drag = di <= dout ? Drag.In : Drag.Out;
            else _drag = Drag.Playhead;
            CaptureMouse();
            Apply(x);
            e.Handled = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (_drag != Drag.None && IsMouseCaptured) Apply(e.GetPosition(this).X);
            else
            {
                double x = e.GetPosition(this).X;
                Cursor = Math.Min(Math.Abs(x - X(In)), Math.Abs(x - X(Out))) <= HandleGrab ? Cursors.SizeWE : Cursors.Hand;
            }
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            _drag = Drag.None;
            if (IsMouseCaptured) ReleaseMouseCapture();
        }

        private void Apply(double x)
        {
            long t = T(x);
            switch (_drag)
            {
                case Drag.In: In = Math.Min(t, Out); SelectionChanged?.Invoke(In, Out); Scrubbed?.Invoke(In); break;
                case Drag.Out: Out = Math.Max(t, In); SelectionChanged?.Invoke(In, Out); Scrubbed?.Invoke(Out); break;
                case Drag.Playhead: Scrubbed?.Invoke(t); break;
            }
            InvalidateVisual();
        }
    }
}
