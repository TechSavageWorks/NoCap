using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Automation;
using System.Windows.Media.Imaging;

namespace NoCap.Capture
{
    /// <summary>
    /// Scrolls a window or element step by step, captures each step and stitches the frames (see <see cref="ScrollStitcher"/>).
    /// Scrolls with UI Automation's ScrollPattern when the element offers it, otherwise with mouse-wheel input at the
    /// area. Up, down, right, or both (down each column, then across, for pages that are wide and tall). In the manual mode
    /// the user scrolls and NoCap joins the frames as they go. Every frame waits for the page to stop moving first, and a
    /// frame that can't be lined up is never appended: NoCap looks again, then scrolls back and takes a smaller step, and
    /// stops if even that can't be placed, so nothing is repeated or guessed. The area stays outlined (and the rest of the
    /// screen dimmed) while it runs, and a live preview beside it shows the picture growing. Enter or Stop finishes with
    /// what's captured; Esc or Cancel throws it away.
    /// </summary>
    internal sealed class ScrollingCapture
    {
        public const int MaxFrames = 400;
        public const int MaxColumns = 30;

        public sealed class Outcome
        {
            public BitmapSource Image;
            public StitchResult Stitch;
            public string StopReason = "";
            public int Columns = 1;
            /// <summary>Esc or the preview's Cancel: nothing is kept (Image and Stitch are null).</summary>
            public bool Cancelled;
            /// <summary>Cancelled with Esc rather than the preview's Cancel: the caller goes back to picking the area
            /// (a second Esc there cancels the capture).</summary>
            public bool PickAgain;
            /// <summary>True when the person scrolled (no arrow was clicked, or none was offered in a manual run).</summary>
            public bool Manual;
            /// <summary>The way it went: Up, Down, Right or Both.</summary>
            public string Direction = "";
        }

        /// <summary>Test hook: called with the scroll-back banner each time it goes up.</summary>
        internal static Action<ScrollWarning> WarningShown;
        /// <summary>Test hook: called with the direction arrows once they are on screen.</summary>
        internal static Action<ScrollArrows> ArrowsShown;
        /// <summary>Test hook: called with the live preview once it is on screen.</summary>
        internal static Action<ScrollPreview> PreviewShown;
        /// <summary>Test hook: a line for each step (how it scrolled, how the frame matched).</summary>
        internal static Action<string> Trace;

        private static void Note(string line) { try { Trace?.Invoke(line); } catch { } }

        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
        private static extern bool SystemParametersInfoUInt(uint action, uint param, out uint value, uint winIni);

        /// <summary>Where Windows sends the wheel (Settings, Mouse, "Scroll inactive windows"), for the trace.</summary>
        internal static string WheelRouting()
        {
            const uint SPI_GETMOUSEWHEELROUTING = 0x201C;
            try
            {
                if (!SystemParametersInfoUInt(SPI_GETMOUSEWHEELROUTING, 0, out var v, 0)) return "unknown";
                return v == 0 ? "the focused window" : v == 1 ? "the focused window, else the one under the pointer" : v == 2 ? "the window under the pointer" : "routing " + v;
            }
            catch { return "unknown"; }
        }

        /// <summary>
        /// What the person can do while it runs: Enter or the preview's Stop finishes with what's captured, Esc or Cancel
        /// throws it away. Keys are watched every 30 ms (a quick tap still counts); a key already down when the capture
        /// starts counts only once it has been let go.
        /// </summary>
        private sealed class RunControl : IDisposable
        {
            public ScrollPreview Preview;
            public CaptureToast Toast;
            public bool Stop, Cancel, ByEsc;
            public ScrollArrows Arrows;   // the direction arrows, while they're offered
            public ScrollWarning Warning; // the last stable view did not line up

            /// <summary>Shows the gap banner for the current stable rejected view.</summary>
            public void Warn(Rectangle area, bool horizontal, bool up)
            {
                if (Warning == null || Warning.IsDisposed) Warning = new ScrollWarning(area, horizontal, up);
                if (!Warning.Visible) { Warning.Show(); try { WarningShown?.Invoke(Warning); } catch (Exception ex) { Log.Warn("Scroll warning hook: " + ex.Message); } }
            }

            public void Unwarn() { if (Warning != null && !Warning.IsDisposed && Warning.Visible) Warning.Hide(); }

            public int[] ReadFrame(Rectangle area, bool horizontal)
            {
                var restoreArrows = Arrows?.HideForFrame();
                bool cover = Warning != null && Warning.Visible && !Warning.Excluded && Warning.Bounds.IntersectsWith(area);
                if (restoreArrows == null && !cover) return Grab(area, horizontal);
                try
                {
                    if (cover) Warning.Hide();
                    CaptureNative.FlushComposition();
                    return Grab(area, horizontal);
                }
                finally
                {
                    restoreArrows?.Invoke();
                    if (cover && !Stop && !Cancel && Warning != null && !Warning.IsDisposed) Warning.Show();
                }
            }
            private bool _escArmed, _enterArmed;
            private readonly System.Windows.Threading.DispatcherTimer _keys;

            public RunControl()
            {
                _escArmed = !CaptureNative.EscapePressed();
                _enterArmed = !CaptureNative.EnterPressed();
                _keys = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(30) };
                _keys.Tick += (s, e) => Poll();
                _keys.Start();
            }

            /// <summary>True once the person asked to stop or cancel.</summary>
            public bool Poll()
            {
                bool esc = CaptureNative.EscapePressed(), enter = CaptureNative.EnterPressed();
                if (esc && _escArmed && !Cancel) { Cancel = true; ByEsc = true; }
                if (enter && _enterArmed) Stop = true;
                if (!esc) _escArmed = true;
                if (!enter) _enterArmed = true;
                if (Preview != null && !Preview.IsDisposed)
                {
                    if (Preview.CancelRequested) Cancel = true;
                    if (Preview.StopRequested) Stop = true;
                }
                if (Stop || Cancel) Unwarn();
                return Stop || Cancel;
            }

            public string Reason => Cancel ? "cancelled" : "stopped with Enter or Stop";

            /// <summary>Progress: in the preview when it's shown, otherwise in the note.</summary>
            public void Show(ScrollStitcher stitcher, bool horizontal, string label, string hint, bool up = false)
            {
                if (Preview != null && !Preview.IsDisposed)
                {
                    if (hint != null) Preview.SetHint(hint);
                    if (stitcher != null) Preview.UpdateFrom(stitcher, horizontal, label, up);
                    return;
                }
                Toast?.SetText(null, label + (stitcher != null ? ": " + stitcher.Frames : "") + (hint != null ? " · " + hint : ""));
            }

            public void Dispose() => _keys.Stop();
        }

        /// <summary>One direction's worth of state: what scrolls, how far each step goes, and the stitcher.</summary>
        private sealed class Pass
        {
            public Rectangle Area;
            public Point Center;              // where the wheel turns
            public List<Point> OtherSpots = new List<Point>();   // where else to try when the wheel there moves nothing
            public readonly HashSet<Point> Tried = new HashSet<Point>();   // spots tried since the last frame that moved
            public bool Horizontal, Up;
            public ScrollPattern Pattern;
            public bool PatternUnproven;
            public bool DirectWheel;  // a normal turn moved nothing, try the control under the pointer
            public int Notches = 3;
            public int Delay;
            public Native.POINT StartCursor;
            public RunControl Control;
            public string Label = "Scrolling capture";
        }

        /// <summary>
        /// Runs a scrolling capture of <paramref name="area"/>. <paramref name="manual"/>: the person scrolls. With
        /// <paramref name="offerArrows"/> the capture starts with direction arrows in the area: a click on one has NoCap
        /// scroll that way to the end, while scrolling with the wheel hides them and carries on as scroll-it-yourself.
        /// </summary>
        public static async Task<Outcome> RunAsync(Rectangle area, IntPtr window, AppSettings s, bool manual = false, bool offerArrows = false)
        {
            string direction = s.EffectiveScrollDirection;
            int delay = Math.Max(80, Math.Min(2000, s.ScrollStepDelayMs <= 0 ? 250 : s.ScrollStepDelayMs));
            int maxLength = Math.Max(2000, Math.Min(100000, s.ScrollMaxLength <= 0 ? 20000 : s.ScrollMaxLength));
            var center = new Point(area.X + area.Width / 2, area.Y + area.Height / 2);
            Native.GetCursorPos(out var startCursor);
            // keys count from the start, so an Esc while NoCap looks for what scrolls isn't lost
            var control = new RunControl();

            // the centre may be over a fixed part (a sidebar): look for what scrolls at a few spots, centre first
            var spots = Spots(area);
            ScrollPattern vertical = null, horizontal = null;
            Task<(ScrollPattern V, Point At, ScrollPattern H)> probe = null;
            if (offerArrows && window != IntPtr.Zero) probe = ProbeBothAsync(window, spots);   // runs while the arrows are up
            else if (!manual && window != IntPtr.Zero)
            {
                if (direction != "Right") { var f = await FindPatternAsync(window, spots, false); vertical = f.Pattern; if (f.Pattern != null) center = f.At; }
                if (direction == "Right" || direction == "Both") horizontal = (await FindPatternAsync(window, direction == "Right" ? spots : new List<Point> { center }, true)).Pattern;
                Note("area " + area + "; scroll pattern " + (vertical != null ? "found at " + center : "not found") + ((direction == "Right" || direction == "Both") ? ", sideways " + (horizontal != null ? "found" : "not found") : ""));
            }
            if (window != IntPtr.Zero) Native.SetForegroundWindow(window);

            var marker = new AreaMarker(area, s.DimOutsideCaptureArea);
            marker.Show();
            control.Toast = new CaptureToast(new Size(340, 44));
            if (s.ShowScrollPreview)
            {
                var preview = new ScrollPreview();
                if (preview.PlaceBeside(area))
                {
                    preview.SetHint(offerArrows ? ArrowsHint : manual ? ManualHint(direction == "Right", direction == "Up") : "Enter stops · Esc picks again");
                    preview.Show();
                    control.Preview = preview;
                    try { PreviewShown?.Invoke(preview); } catch (Exception ex) { Log.Warn("Scroll preview hook: " + ex.Message); }
                }
                else preview.Dispose();   // older Windows and no room beside the area: it would end up in the picture
            }
            if (control.Preview == null && control.Toast.PlaceOutside(area)) control.Toast.Show();
            var outcome = new Outcome();
            async Task Auto(string dir)
            {
                outcome.Direction = dir;
                if (dir == "Both")
                {
                    outcome.Stitch = await BothAsync(area, center, vertical, horizontal, delay, maxLength, startCursor, control, outcome);
                    return;
                }
                bool h = dir == "Right";
                var pass = new Pass { Area = area, Center = center, Horizontal = h, Up = dir == "Up", Pattern = h ? horizontal : vertical, Delay = delay, StartCursor = startCursor, Control = control };
                pass.OtherSpots.AddRange(spots.Where(p => p != center));
                if (pass.Pattern != null && !pass.Up)
                {
                    await Task.Run(() => TryScrollToStart(pass.Pattern, h));
                    await Task.Delay(delay);
                }
                var r = await AutoPassAsync(pass, maxLength, outcome);
                outcome.Stitch = OrientResult(r, h, pass.Up);
            }
            try
            {
                if (offerArrows)
                {
                    var arrows = new ScrollArrows(area);
                    control.Arrows = arrows;
                    arrows.Show(true, true, false);
                    try { ArrowsShown?.Invoke(arrows); } catch (Exception ex) { Log.Warn("Scroll arrows hook: " + ex.Message); }
                    var ui = TaskScheduler.FromCurrentSynchronizationContext();
                    // once it's known what scrolls, offer only those ways (and both at once when both do)
                    _ = probe?.ContinueWith(t =>
                    {
                        if (t.IsFaulted || t.IsCanceled) return;
                        var (v, _, hz) = t.Result;
                        if (v != null || hz != null) arrows.Offer(v != null, hz != null, v != null && hz != null);
                        Note("arrows: " + (v != null ? "down " : "") + (hz != null ? "right" : ""));
                    }, ui);
                    var r = await ManualAsync(area, direction, maxLength, control, outcome);
                    if (r != null || arrows.Chosen == null)
                    {
                        outcome.Stitch = r; outcome.Manual = true;
                    }
                    else
                    {
                        Note("arrow clicked: " + arrows.Chosen);
                        if (probe != null)
                        {
                            var found = await probe;
                            vertical = found.V; horizontal = found.H;
                            if (found.V != null) center = found.At;
                        }
                        if (window != IntPtr.Zero) Native.SetForegroundWindow(window);
                        await Auto(arrows.Chosen);
                    }
                }
                else if (manual)
                {
                    var r = await ManualAsync(area, direction, maxLength, control, outcome);
                    outcome.Stitch = r; outcome.Manual = true;
                }
                else await Auto(direction);
            }
            finally
            {
                control.Dispose();
                control.Arrows?.Dispose();
                if (control.Warning != null) { try { control.Warning.Close(); control.Warning.Dispose(); } catch { } }
                control.Toast.Hide(); control.Toast.Close(); control.Toast.Dispose();
                if (control.Preview != null) { try { control.Preview.Close(); control.Preview.Dispose(); } catch { } }
                marker.Dispose();
                CaptureNative.SetCursorPos(startCursor.X, startCursor.Y);
            }
            if (control.Cancel || outcome.Stitch == null)
            {
                outcome.Cancelled = true;
                outcome.PickAgain = control.Cancel && control.ByEsc;
                outcome.Stitch = null;
                outcome.StopReason = outcome.PickAgain ? "cancelled with Esc" : "cancelled";
                Log.Info("Scrolling capture (" + (manual ? "manual, " : "") + (offerArrows ? "arrows, " : "") + direction + ") cancelled");
                return outcome;
            }
            var st = outcome.Stitch;
            outcome.Image = await Task.Run(() => CaptureGeometry.ToBgraSource(st.Pixels, st.Width, st.Height));
            Log.Info("Scrolling capture (" + (outcome.Manual ? "manual, " : "") + (offerArrows ? "arrows, " : "") + outcome.Direction + "): " + st.Frames + " frames, " + outcome.Columns + " column(s), " + st.Width + "x" + st.Height
                + ", header " + st.Header + ", footer " + st.Footer + ", moving columns " + st.BandLeft + "-" + st.BandRight + ", floating bars " + st.OverlayRows
                + ", nested rows " + st.NestedRows + ", no-overlap " + st.NoOverlapCount + ", " + outcome.StopReason);
            return outcome;
        }

        internal const string ArrowsHint = "Click an arrow for NoCap to scroll, or scroll yourself · Enter finishes · Esc picks again";

        /// <summary>What scrolls down (and where) and what scrolls sideways, looked for one after the other.</summary>
        private static async Task<(ScrollPattern V, Point At, ScrollPattern H)> ProbeBothAsync(IntPtr window, List<Point> spots)
        {
            var v = await FindPatternAsync(window, spots, false);
            var h = await FindPatternAsync(window, spots, true);
            return (v.Pattern, v.At, h.Pattern);
        }

        /// <summary>Spots in the area to look for something that scrolls: the centre, then left, right, above and below it.</summary>
        internal static List<Point> Spots(Rectangle a)
        {
            var list = new List<Point>();
            foreach (var (fx, fy) in new[] { (0.5, 0.5), (0.75, 0.5), (0.25, 0.5), (0.5, 0.3), (0.5, 0.7), (0.75, 0.3), (0.75, 0.7), (0.9, 0.5) })
            {
                var p = new Point(a.X + (int)(a.Width * fx), a.Y + (int)(a.Height * fy));
                if (!list.Contains(p)) list.Add(p);
            }
            return list;
        }

        /// <summary>The first spot where UI Automation finds something that scrolls this way, within about four seconds in all.</summary>
        private static async Task<(ScrollPattern Pattern, Point At)> FindPatternAsync(IntPtr window, IList<Point> spots, bool horizontal)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            foreach (var at in spots)
            {
                if (clock.ElapsedMilliseconds > 4000) break;
                var probe = Task.Run(() =>
                {
                    var chain = ElementProbe.Chain(window, at, 1500);
                    return ElementProbe.FindScrollable(chain, horizontal, out _);
                });
                if (await Task.WhenAny(probe, Task.Delay(2500)) == probe && !probe.IsFaulted && probe.Result != null) return (probe.Result, at);
            }
            return (null, spots.Count > 0 ? spots[0] : Point.Empty);
        }

        private static StitchOptions Options(Rectangle area, bool horizontal, int maxLength)
        {
            var o = new StitchOptions { MaxLength = maxLength, AppendWithoutOverlap = false };
            int across = horizontal ? area.Height : area.Width;
            // a scrollbar's thumb moves between frames; leave the edges out of the row comparison
            int edge = Math.Min(across / 8, (int)Math.Round(24 * NoCap.Ui.Dpi.Scale));
            o.IgnoreLeft = edge; o.IgnoreRight = edge;
            o.PointerRadius = (int)Math.Round(48 * NoCap.Ui.Dpi.Scale);   // a list row or a two-line item under the pointer
            return o;
        }

        private static ScrollStitcher NewStitcher(Rectangle area, bool horizontal, StitchOptions o) =>
            horizontal ? new ScrollStitcher(area.Height, area.Width, o) : new ScrollStitcher(area.Width, area.Height, o);

        /// <summary>
        /// Scrolls one way until the end, stitching as it goes. The result is in stitch orientation (transposed when
        /// horizontal). A frame that can't be lined up confidently is looked at once more (the page may still have been
        /// drawing); if it still doesn't fit, the step is undone and halved; at the smallest step, or after four back-offs
        /// in a row, the capture stops there rather than guess.
        /// </summary>
        private const int SettleMs = 1500;
        private const int MaxSpots = 6;

        private static async Task<StitchResult> AutoPassAsync(Pass p, int maxLength, Outcome outcome)
        {
            var stitcher = NewStitcher(p.Area, p.Horizontal, Options(p.Area, p.Horizontal, maxLength));
            var c = p.Control;
            p.PatternUnproven = p.Pattern != null;
            Park(p.Area, p.StartCursor);
            int backoffs = 0;
            bool backedOff = false, looked = false, settled = false;
            int lastNotches = 0; bool lastByPattern = false;
            int grewFrom = 0, shiftBefore = 0;   // the last increase in notches, and the shift before it
            for (int frame = 0; ; frame++)
            {
                c.Poll();
                if (c.Cancel || (c.Stop && stitcher.Frames > 0)) { outcome.StopReason = c.Reason; break; }
                var px = await GrabSettledAsync(p.Area, p.Horizontal);
                if (p.Up) px = ReverseRows(px, p.Area.Width, p.Area.Height);
                StitchStep step = null;
                if (backedOff)
                {
                    backedOff = false;   // back where the last good frame was: take the smaller step from here
                }
                else if (p.PatternUnproven && stitcher.Frames > 0 && stitcher.IsUnmoved(px))
                {
                    // the element's own scrolling didn't move what was picked: use the mouse wheel instead
                    Note("the scroll pattern moved nothing; using the mouse wheel at " + p.Center);
                    p.Pattern = null; p.PatternUnproven = false;
                }
                else if (stitcher.Frames > 0 && lastNotches > 0 && stitcher.IsUnmoved(px) && TryAnotherSpot(p, stitcher, lastByPattern))
                {
                    // nothing moved, but maybe not because the page ended: the wheel may be over a sidebar or a box
                    // that keeps the wheel for itself, or the element's own scrolling stopped. Scroll again from elsewhere.
                }
                else if (stitcher.Frames > 0 && lastNotches > 0 && !settled && stitcher.IsUnmoved(px))
                {
                    // nowhere moved: the app may just be busy and still have the wheel turns queued. Wait once before calling it the end.
                    settled = true;
                    Note("nothing moved anywhere; waiting once in case the page is busy");
                    if (await WaitOrInterrupt(c, SettleMs)) { outcome.StopReason = c.Reason; break; }
                    continue;
                }
                else
                {
                    if (stitcher.Frames > 0) p.PatternUnproven = false;
                    step = stitcher.Add(px);
                    Note("frame " + frame + " (" + (stitcher.Frames > 1 || step.Shift > 0 ? (lastByPattern ? "pattern" : "wheel at " + p.Center) + ", " + lastNotches + " notches" : "first") + "): "
                        + (step.IsEnd ? "unchanged, the end" : step.Rejected ? "rejected, " + step.Detail : step.Detail)
                        + " | header " + stitcher.Header + ", footer " + stitcher.Footer + ", columns " + stitcher.BandLeft + "-" + stitcher.BandRight + ", length " + stitcher.Length);
                    if (step.IsEnd) { outcome.StopReason = "reached the end"; break; }
                    if (step.Truncated) { c.Show(stitcher, p.Horizontal, p.Label, null, p.Up); outcome.StopReason = "reached the " + maxLength + " pixel limit"; break; }
                    if (step.Rejected)
                    {
                        if (!looked)
                        {
                            // the page may still have been drawing: look again at the same place before giving up on this step
                            looked = true;
                            if (await WaitOrInterrupt(c, p.Delay)) { outcome.StopReason = c.Reason; break; }
                            continue;
                        }
                        looked = false;
                        // the step went too far to line up (or the page jumped): go back and take a smaller one
                        if (lastNotches <= 1 || ++backoffs > 4) { outcome.StopReason = "couldn't line up the next part, so it stopped there"; break; }
                        Note("backing off " + lastNotches + " notches, then " + Math.Max(1, lastNotches / 2));
                        c.Show(null, p.Horizontal, p.Label, "Lining up…");
                        await ScrollAsync(p, -lastNotches, lastByPattern);
                        p.Notches = Math.Max(1, lastNotches / 2);
                        backedOff = true;
                        if (await WaitOrInterrupt(c, p.Delay)) { outcome.StopReason = c.Reason; break; }
                        continue;
                    }
                    backoffs = 0; looked = false; settled = false;
                    p.Tried.Clear();
                }
                c.Show(stitcher, p.Horizontal, p.Label, step != null && step.Shift > 0 ? "Enter stops · Esc picks again" : null, p.Up);
                if (frame + 1 >= MaxFrames) { outcome.StopReason = "took " + MaxFrames + " steps"; break; }
                if (c.Poll()) { outcome.StopReason = c.Reason; break; }

                // aim for each step to move about two thirds of the visible body, so consecutive frames overlap well
                if (step != null && step.Nested)
                {
                    // The next wheel turn may stay in a short list or pass back to the page.
                    // Never extrapolate a page-sized step from the list's last few pixels.
                    p.Notches = 1;
                    grewFrom = 0;
                }
                else if (step != null && step.Shift > 0)
                {
                    int body = stitcher.BodyHeight;
                    // towards the number of notches that moves about two thirds of it, at most doubling per step. Some
                    // windows scroll the same distance however many notches one wheel turn carries (WPF's ScrollViewer moves
                    // 48 px a turn): when more notches didn't move it further, stop adding them, or a later turn landing on
                    // another scroller can jump a whole page
                    bool moreHelped = grewFrom <= 0 || step.Shift > shiftBefore * 1.2;
                    if (!moreHelped) { p.Notches = grewFrom; grewFrom = -1; }
                    else if (grewFrom > 0) grewFrom = 0;   // it did: more may help again
                    if (moreHelped && step.Shift < body * 0.45 && grewFrom >= 0)
                    {
                        int want = Math.Max(1, Math.Min(20, (int)Math.Floor(body * 0.65 * lastNotches / step.Shift)));
                        int next = Math.Min(want, lastNotches * 2);
                        if (next > lastNotches) { grewFrom = lastNotches; shiftBefore = step.Shift; p.Notches = next; }
                    }
                    else if (moreHelped && step.Shift > body * 0.8 && p.Notches > 1)
                        p.Notches = Math.Max(1, (int)Math.Floor(body * 0.65 * lastNotches / step.Shift));
                }
                lastByPattern = await ScrollAsync(p, p.Notches, null, () =>
                {
                    var framePixels = Grab(p.Area, p.Horizontal);
                    return !stitcher.IsUnmoved(p.Up ? ReverseRows(framePixels, p.Area.Width, p.Area.Height) : framePixels);
                });
                lastNotches = p.Notches;
                if (await WaitOrInterrupt(c, p.Delay)) { outcome.StopReason = c.Reason; break; }
            }
            return stitcher.Frames > 0 ? stitcher.Finish() : null;
        }

        /// <summary>
        /// After a scroll that moved nothing: picks another spot for the wheel (and drops the element's own scrolling if
        /// that was used), since the wheel may have landed on a box that keeps it. Spots in the moving part come first:
        /// its margin, its middle, its scrollbar edge. False once six spots moved nothing, so the page really ended.
        /// </summary>
        private static bool TryAnotherSpot(Pass p, ScrollStitcher stitcher, bool byPattern)
        {
            // The input can be routed to a different control even over a working spot.
            // After waiting for the normal turn, try the window queue once before moving on.
            if (!byPattern && !p.DirectWheel && p.Tried.Count == 0)
            {
                p.DirectWheel = true;
                p.Notches = 1;
                Note("wheel moved nothing; trying the control at " + p.Center);
                return true;
            }
            p.Tried.Add(p.Center);
            try
            {
                var under = CaptureNative.WindowFromPoint(new Native.POINT { X = p.Center.X, Y = p.Center.Y });
                var front = Native.GetForegroundWindow();
                Note("nothing moved with the wheel at " + p.Center + " (on " + Native.ClassName(under) + " \"" + Native.WindowText(under) + "\"; in front "
                     + Native.ClassName(front) + " \"" + Native.WindowText(front) + "\"; wheel goes to " + WheelRouting() + ")");
            }
            catch { }
            if (p.Tried.Count > MaxSpots) return false;   // that many places moved nothing: the page has ended
            var options = new List<Point>();
            // Some controls keep consuming wheel turns at their limit. Try the known page
            // just outside the list before probing more places inside the same control.
            var section = stitcher.LastInset;
            int depth = p.Horizontal ? p.Area.Width : p.Area.Height;
            if (section != null || stitcher.BodyHeight < depth / 2)
            {
                int middle = (stitcher.BandLeft + stitcher.BandRight) / 2;
                void OnPage(int from, int to)
                {
                    if (to - from < 12) return;
                    int along = (from + to) / 2;
                    if (p.Up) along = p.Area.Height - 1 - along;
                    options.Add(p.Horizontal ? new Point(p.Area.X + along, p.Area.Y + middle) : new Point(p.Area.X + middle, p.Area.Y + along));
                }
                // If scrolling started inside a small control, the surrounding page may
                // still be classified as header and footer until it moves for the first time.
                OnPage(section == null ? 0 : stitcher.Header, section?.Top ?? stitcher.Header);
                OnPage(section?.Bottom ?? stitcher.Header + stitcher.BodyHeight, section == null ? depth : stitcher.Header + stitcher.BodyHeight);
            }
            if (stitcher.BandRight - stitcher.BandLeft < stitcher.Width || stitcher.Header > 0 || stitcher.Footer > 0)
            {
                // across the moving part at its middle, then a quarter and three quarters along: text boxes and lists that
                // keep the wheel for themselves rarely sit under all of them at once
                foreach (int quarter in new[] { 2, 1, 3 })
                {
                    int along = stitcher.Header + stitcher.BodyHeight * quarter / 4;
                    if (p.Up) along = p.Area.Height - 1 - along;
                    foreach (int across in new[] { stitcher.BandLeft + 6, (stitcher.BandLeft + stitcher.BandRight) / 2, stitcher.BandRight - 6 })
                        options.Add(p.Horizontal ? new Point(p.Area.X + along, p.Area.Y + across) : new Point(p.Area.X + across, p.Area.Y + along));
                }
            }
            options.AddRange(p.OtherSpots);
            foreach (var spot in options)
            {
                if (p.Tried.Contains(spot) || !p.Area.Contains(spot)) continue;
                if (byPattern || p.Pattern != null) { p.Pattern = null; p.PatternUnproven = false; }
                p.Center = spot;
                // Alternate routes on the remaining probes. Keep whichever one works
                // for subsequent turns and for reversing a step that went too far.
                p.DirectWheel = !p.DirectWheel;
                Note("nothing moved; trying the " + (p.DirectWheel ? "control" : "mouse wheel") + " at " + spot);
                return true;
            }
            return false;
        }

        /// <summary>
        /// Scrolls forward (positive) or back (negative) by notches: with the scroll pattern when it works (or when
        /// byPattern says the step being undone used it), otherwise with the mouse wheel at the area. True when the pattern was used.
        /// </summary>
        private static async Task<bool> ScrollAsync(Pass p, int notches, bool? byPattern, Func<bool> moved = null)
        {
            if (p.Up) notches = -notches;
            bool usePattern = p.Pattern != null && byPattern != false;
            if (usePattern && await Task.Run(() => TryScrollPattern(p.Pattern, p.Horizontal, notches))) return true;
            if (byPattern == null) { p.Pattern = null; p.PatternUnproven = false; }   // fall back to the wheel for the rest
            Native.GetCursorPos(out var before);
            CaptureNative.SetCursorPos(p.Center.X, p.Center.Y);
            await Task.Delay(30);
            // wheel: negative is down (or left); scrolling forward means down or right
            int ticks = p.Horizontal ? notches : -notches;
            if (!p.DirectWheel || !ScrollArrows.WheelAt(p.Center, ticks, p.Horizontal))
                CaptureNative.Wheel(ticks, p.Horizontal);
            await Task.Delay(40);
            // Windows may handle the wheel a moment late, and it goes wherever the pointer is then: keep the pointer
            // on the spot until the page starts moving (or a short while passes) before moving it out of the way
            if (moved != null)
                for (int waited = 40; waited < 600 && !moved(); waited += 50) await Task.Delay(50);
            Park(p.Area, before);
            return false;
        }

        /// <summary>
        /// The user scrolls; each new view is joined on as soon as it's on screen, without waiting for the page to stop
        /// (a view part way through a smooth scroll lines up like any other). Enter (or Stop) finishes, Esc (or Cancel) cancels.
        /// A scroll-back hint is shown only while the same settled, rejected view is still on screen.
        /// </summary>
        private static string ManualHint(bool horizontal, bool up, bool joined = false) =>
            (horizontal ? "Scroll right yourself" : up ? "Scroll up yourself" : joined ? "Scroll down yourself" : "Scroll up or down yourself") + " · Enter finishes · Esc picks again";

        private static async Task<StitchResult> ManualAsync(Rectangle area, string direction, int maxLength, RunControl c, Outcome outcome)
        {
            bool horizontal = direction == "Right", up = direction == "Up";
            var options = Options(area, horizontal, maxLength);
            var stitcher = NewStitcher(area, horizontal, options);
            var initial = await GrabSettledAsync(area, horizontal, c);
            int initialPointer = PointerRow(area, horizontal);
            int ReversePointer(int row) => row < 0 ? -1 : area.Height - 1 - row;
            stitcher.Add(up ? ReverseRows(initial, area.Width, area.Height) : initial,
                up ? ReversePointer(initialPointer) : initialPointer);
            // Use the same overlap rules for both directions until the first vertical join establishes which way the page went.
            ScrollStitcher upward = null;
            if (!up && !horizontal)
            {
                upward = NewStitcher(area, false, options);
                upward.Add(ReverseRows(initial, area.Width, area.Height), ReversePointer(initialPointer));
            }
            string hint = ManualHint(horizontal, up);
            c.Show(stitcher, horizontal, "Scrolling capture", c.Arrows != null && c.Arrows.Showing ? ArrowsHint : hint, up);
            bool joinedAny = false;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var gap = new ScrollGapNotice();
            int rows = horizontal ? area.Width : area.Height;
            int[] prevGrab = null, lastTried = null;
            while (true)
            {
                if (c.Poll()) { outcome.StopReason = c.Cancel ? c.Reason : "finished"; break; }
                // an arrow clicked before anything was scrolled: NoCap scrolls that way instead (the caller takes over)
                if (!joinedAny && c.Arrows?.Chosen != null) { c.Unwarn(); return null; }
                if (clock.Elapsed.TotalMinutes > 10) { outcome.StopReason = "ran for 10 minutes"; break; }
                await Task.Delay(35);
                if (c.Poll()) { outcome.StopReason = c.Cancel ? c.Reason : "finished"; break; }
                var px = c.ReadFrame(area, horizontal);
                // An unchanged frame needs no second scan or match. A changed view cancels the old timer
                // before classification, even if it arrived exactly when the old warning was due.
                if (SameFrame(lastTried, px))
                {
                    prevGrab = px;
                    if (gap.ShowIfDue(clock.ElapsedMilliseconds))
                    {
                        c.Warn(area, horizontal, up);
                        string nudge = horizontal ? "left" : up ? "down" : "up";
                        c.Show(null, horizontal, "Scrolling capture", "View doesn’t line up: try scrolling back " + nudge + " slowly", up);
                        Note("warning: the still view did not line up");
                    }
                    continue;
                }

                if (gap.Clear())
                {
                    c.Unwarn();
                    c.Show(null, horizontal, "Scrolling capture", !joinedAny && c.Arrows?.Showing == true ? ArrowsHint : hint, up);
                }
                bool settled = prevGrab != null && NearlySame(prevGrab, px, rows);
                prevGrab = px;
                // Do not keep the previous view cached when an unsettled new one has appeared.
                lastTried = null;
                var oriented = up ? ReverseRows(px, area.Width, area.Height) : px;
                if (stitcher.IsUnmoved(oriented)) // returned to the last accepted view without needing another join
                {
                    lastTried = px;
                    continue;
                }
                // the pointer is over the page while you scroll: a hover highlight or tooltip under it isn't a scroll
                int pointer = PointerRow(area, horizontal);
                if (up) pointer = ReversePointer(pointer);
                if (stitcher.ChangedOnlyNearPointer(oriented, pointer)) { lastTried = px; continue; }
                var step = stitcher.Add(oriented, pointer, settled);
                if (step.Rejected && upward != null)
                {
                    var reverseStep = upward.Add(ReverseRows(px, area.Width, area.Height), ReversePointer(pointer), settled);
                    if (!reverseStep.Rejected && reverseStep.Shift > 0)
                    {
                        stitcher = upward;
                        up = true;
                        c.Warning?.Dispose();
                        c.Warning = null;
                        step = reverseStep;
                    }
                }
                if (step.Truncated) { c.Show(stitcher, horizontal, "Scrolling capture", null, up); outcome.StopReason = "reached the " + maxLength + " pixel limit"; break; }
                if (!step.Rejected)
                {
                    // you scrolled: the arrows go, it's scroll-it-yourself from here
                    if (!joinedAny)
                    {
                        c.Arrows?.Hide();
                        hint = ManualHint(horizontal, up, joined: true);
                    }
                    joinedAny = true;
                    upward = null;
                    lastTried = px;
                    c.Show(stitcher, horizontal, "Scrolling capture", hint, up);
                    continue;
                }
                if (!settled) continue;   // caught mid-scroll or mid-draw: the next look, once it holds still, gets another try
                lastTried = px;
                gap.Reject(clock.ElapsedMilliseconds);
                Note("manual view did not join: " + step.Detail);
            }
            c.Unwarn();
            outcome.Direction = horizontal ? "Right" : up ? "Up" : "Down";
            // The accumulated pixels are no longer used by the preview. Very tall results can be
            // assembled and oriented without blocking the dispatcher while the capture finishes.
            return c.Cancel ? null : await Task.Run(() => OrientResult(stitcher.Finish(), horizontal, up));
        }

        internal static bool SameFrame(int[] previous, int[] current)
        {
            if (previous == null || current == null || previous.Length != current.Length) return false;
            for (int i = 0; i < current.Length; i++) if (previous[i] != current[i]) return false;
            return true;
        }

        /// <summary>
        /// Wide and tall: scrolls down each column from the top, then right by about half the width, until the right
        /// edge. Columns are lined up with a horizontal stitch of their top views and joined side by side.
        /// </summary>
        private static async Task<StitchResult> BothAsync(Rectangle area, Point center, ScrollPattern vertical, ScrollPattern horizontal,
            int delay, int maxLength, Native.POINT startCursor, RunControl control, Outcome outcome)
        {
            var across = new ScrollStitcher(area.Height, area.Width, Options(area, true, 100000));
            var columns = new List<StitchResult>();
            var right = new Pass { Area = area, Center = center, Horizontal = true, Pattern = horizontal, Delay = delay, StartCursor = startCursor, Control = control, Notches = 4 };
            if (horizontal != null) { await Task.Run(() => TryScrollToStart(horizontal, true)); await Task.Delay(delay); }
            for (int col = 0; col < MaxColumns; col++)
            {
                if (control.Poll()) { outcome.StopReason = control.Reason; break; }
                // to the top of this column
                var down = new Pass { Area = area, Center = center, Horizontal = false, Pattern = vertical, Delay = delay, StartCursor = startCursor, Control = control, Label = "Column " + (col + 1) };
                await ToTopAsync(down);
                var top = await GrabSettledAsync(area, true);
                if (col > 0)
                {
                    var step = across.Add(top);
                    if (step.IsEnd) { outcome.StopReason = "reached the right edge"; break; }
                    if (step.Rejected)
                    {
                        // went too far right to line up: go back and try a smaller step
                        await ScrollAsync(right, -right.Notches, null);
                        if (right.Notches <= 1) { outcome.StopReason = "couldn't line up the next column, so it stopped there"; break; }
                        right.Notches = Math.Max(1, right.Notches / 2);
                        await WaitOrInterrupt(control, delay);
                        await ScrollAsync(right, right.Notches, null);
                        await WaitOrInterrupt(control, delay);
                        col--;
                        continue;
                    }
                    if (step.Truncated) { outcome.StopReason = "reached the width limit"; break; }
                }
                else across.Add(top);
                var colOutcome = new Outcome();
                var column = await AutoPassAsync(down, maxLength, colOutcome);
                if (column != null) columns.Add(column);
                if (control.Poll()) { outcome.StopReason = control.Reason; break; }
                // right by about half the width for the next column
                await ToTopAsync(down);
                await ScrollAsync(right, right.Notches, null);
                await WaitOrInterrupt(control, delay);
            }
            var layout = across.Finish();
            outcome.Columns = columns.Count;
            return JoinColumns(columns, layout, area.Width);
        }

        /// <summary>Back to the top: the pattern's 0%, or the wheel upward until nothing moves.</summary>
        private static async Task ToTopAsync(Pass p)
        {
            if (p.Pattern != null && await Task.Run(() => { try { p.Pattern.SetScrollPercent(ScrollPattern.NoScroll, 0); return true; } catch { return false; } }))
            {
                await Task.Delay(p.Delay);
                return;
            }
            int[] before = Grab(p.Area, false);
            for (int i = 0; i < 60; i++)
            {
                await ScrollAsync(new Pass { Area = p.Area, Center = p.Center, Horizontal = false, Delay = p.Delay, StartCursor = p.StartCursor }, -20, false);
                await Task.Delay(Math.Min(p.Delay, 200));
                var now = Grab(p.Area, false);
                if (now.SequenceEqual(before)) break;
                before = now;
            }
            await Task.Delay(p.Delay);
        }

        /// <summary>
        /// Lays columns side by side. The horizontal stitch of their top views says how far each column moved and which
        /// columns stay put at the left and right; columns of different heights are padded with white at the bottom.
        /// </summary>
        internal static StitchResult JoinColumns(IList<StitchResult> columns, StitchResult across, int frameWidth)
        {
            if (columns.Count == 0) throw new InvalidOperationException("No columns.");
            if (columns.Count == 1) return columns[0];
            int left = across.Header, rightFixed = across.Footer;
            var shifts = across.Shifts;
            int n = Math.Min(columns.Count, shifts.Count + 1);
            int width = frameWidth;
            for (int i = 1; i < n; i++) width += shifts[i - 1];
            int height = columns.Take(n).Max(c => c.Height);
            var px = new int[width * height];
            for (int i = 0; i < px.Length; i++) px[i] = unchecked((int)0xFFFFFFFF);
            void Copy(StitchResult c, int fromX, int toX, int count)
            {
                for (int y = 0; y < c.Height; y++) Array.Copy(c.Pixels, y * c.Width + fromX, px, y * width + toX, count);
            }
            int x = 0;
            Copy(columns[0], 0, 0, frameWidth - rightFixed);
            x = frameWidth - rightFixed;
            for (int i = 1; i < n; i++)
            {
                int s = shifts[i - 1];
                Copy(columns[i], frameWidth - rightFixed - s, x, s);
                x += s;
            }
            if (rightFixed > 0) Copy(columns[n - 1], frameWidth - rightFixed, x, rightFixed);
            var r = new StitchResult { Width = width, Height = height, Pixels = px, Frames = columns.Sum(c => c.Frames), Header = columns[0].Header, Footer = columns[0].Footer };
            r.Shifts.AddRange(shifts);
            r.NoOverlapCount = columns.Sum(c => c.NoOverlapCount);
            r.OverlayRows = columns.Max(c => c.OverlayRows);
            r.NestedRows = columns.Max(c => c.NestedRows);
            return r;
        }

        internal static StitchResult OrientResult(StitchResult result, bool horizontal, bool up)
        {
            if (result == null) return null;
            if (horizontal)
            {
                result.Pixels = ScrollStitcher.Transpose(result.Pixels, result.Width, result.Height);
                (result.Width, result.Height) = (result.Height, result.Width);
            }
            else if (up)
            {
                result.Pixels = ReverseRows(result.Pixels, result.Width, result.Height);
                (result.Header, result.Footer) = (result.Footer, result.Header);
                result.Shifts.Reverse();
            }
            return result;
        }

        internal static int[] ReverseRows(int[] pixels, int width, int height)
        {
            var reversed = new int[pixels.Length];
            for (int row = 0; row < height; row++)
                Array.Copy(pixels, row * width, reversed, (height - 1 - row) * width, width);
            return reversed;
        }

        /// <summary>
        /// Grabs the area once it has stopped changing (smooth scrolling, a page still drawing), so a frame is never
        /// taken halfway through a scroll. Gives up waiting after about 700 ms and uses the latest view.
        /// </summary>
        private static async Task<int[]> GrabSettledAsync(Rectangle area, bool horizontal, RunControl overlays = null)
        {
            int rows = horizontal ? area.Width : area.Height;
            int[] Read() => overlays == null ? Grab(area, horizontal) : overlays.ReadFrame(area, horizontal);
            var prev = Read();
            for (int i = 0; i < 10; i++)
            {
                await Task.Delay(50);
                var now = Read();
                // still, apart from something small that changes by itself (a spinner, a clock): waiting for that to
                // stop is what made every step take most of a second
                if (NearlySame(prev, now, rows)) return now;
                prev = now;
            }
            return prev;
        }

        /// <summary>True when two grabs differ in no more than a twentieth of their rows (at least 2): nothing scrolled.</summary>
        internal static bool NearlySame(int[] a, int[] b, int rows)
        {
            if (a == null || b == null || a.Length != b.Length || rows <= 0) return false;
            int w = a.Length / rows, allowed = Math.Max(2, rows / 20), differ = 0;
            for (int y = 0; y < rows; y++)
            {
                int o = y * w;
                for (int x = 0; x < w; x++)
                    if (a[o + x] != b[o + x]) { if (++differ > allowed) return false; break; }
            }
            return true;
        }

        private static int[] Grab(Rectangle area, bool horizontal)
        {
            using (var bmp = ScreenCapture.CaptureRect(area, false))
            {
                var px = CaptureGeometry.ReadPixels(bmp);
                return horizontal ? ScrollStitcher.Transpose(px, area.Width, area.Height) : px;
            }
        }

        /// <summary>The mouse pointer's row in a frame of the area (its column when scrolling sideways), or -1 when it's off the area.</summary>
        private static int PointerRow(Rectangle area, bool horizontal)
        {
            if (!Native.GetCursorPos(out var p) || !area.Contains(p.X, p.Y)) return -1;
            return horizontal ? p.X - area.X : p.Y - area.Y;
        }

        /// <summary>Moves the pointer off the area so hover effects don't change the frames. Keeps it where it was when that's already outside.</summary>
        private static void Park(Rectangle area, Native.POINT preferred)
        {
            var p = new Point(preferred.X, preferred.Y);
            var outer = Rectangle.Inflate(area, 8, 8);
            if (!outer.Contains(p)) { CaptureNative.SetCursorPos(p.X, p.Y); return; }
            var desk = ScreenCapture.VirtualScreen;
            var spots = new[] { new Point(outer.Right + 4, outer.Top + 4), new Point(outer.Left - 4, outer.Top + 4), new Point(outer.Left + 4, outer.Bottom + 4), new Point(outer.Left + 4, outer.Top - 4) };
            foreach (var s in spots)
                if (desk.Contains(s)) { CaptureNative.SetCursorPos(s.X, s.Y); return; }
        }

        /// <summary>Waits, watching for Enter, Esc and the preview's buttons. True when the person stopped or cancelled.</summary>
        private static async Task<bool> WaitOrInterrupt(RunControl c, int ms)
        {
            for (int waited = 0; waited < ms; waited += 30)
            {
                if (c.Poll()) return true;
                await Task.Delay(Math.Min(30, ms - waited));
            }
            return c.Poll();
        }

        private static void TryScrollToStart(ScrollPattern p, bool horizontal)
        {
            try
            {
                if (horizontal) p.SetScrollPercent(0, ScrollPattern.NoScroll);
                else p.SetScrollPercent(ScrollPattern.NoScroll, 0);
            }
            catch (Exception ex) { Log.Warn("Scrolling capture couldn't go to the start: " + ex.Message); }
        }

        /// <summary>Scrolls by small steps: forward when steps is positive, back when negative. False when the element went away or failed.</summary>
        private static bool TryScrollPattern(ScrollPattern p, bool horizontal, int steps)
        {
            try
            {
                var amount = steps >= 0 ? ScrollAmount.SmallIncrement : ScrollAmount.SmallDecrement;
                for (int i = 0; i < Math.Abs(steps); i++)
                {
                    if (horizontal) p.ScrollHorizontal(amount);
                    else p.ScrollVertical(amount);
                }
                return true;
            }
            catch (ElementNotAvailableException ex) { Log.Warn("Scroll pattern element went away, using the mouse wheel: " + ex.Message); return false; }
            catch (InvalidOperationException) { return true; }   // already at the end: the next frame will match and stop
            catch (Exception ex)
            {
                Log.Warn("Scroll pattern failed, using the mouse wheel: " + ex.Message);
                return false;
            }
        }
    }
}
