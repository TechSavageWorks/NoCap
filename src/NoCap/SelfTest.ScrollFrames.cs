using System;
using System.Collections.Generic;
using System.Linq;
using NoCap.Capture;

namespace NoCap
{
    /// <summary>
    /// Scrolling capture: the stitcher fed with synthetic windows (pure, no screen). Each window has a fixed header and
    /// footer, a fixed sidebar with a button at its bottom, and a page scrolling beside it whose cards repeat the same
    /// edge and blank rows, the layout that made James's capture of the Hotkeys page repeat the sidebar and rows.
    /// </summary>
    internal static partial class SelfTest
    {
        private const int SfW = 120, SfH = 100, SfHeader = 10, SfFooter = 10, SfSide = 30, SfBar = 4;
        private const int SfView = SfH - SfHeader - SfFooter;   // 80 rows of page visible
        private const int SfPage = 300;
        private const int SfWhite = unchecked((int)0xFFFFFFFF), SfEdge = unchecked((int)0xFFC8D0DC), SfPanel = unchecked((int)0xFF151D29),
            SfLine = unchecked((int)0xFF273348), SfFoot = unchecked((int)0xFF336699), SfButton = unchecked((int)0xFF1765C5);

        /// <summary>Different on every row and along it: "text" that can only be in one place.</summary>
        private static int SfUnique(int x, int y) => unchecked((int)(0xFF000000u | (((uint)(y + 7) * 2654435761u) ^ ((uint)(x + 3) * 40503u)) & 0x00FFFFFFu));

        /// <summary>
        /// A page of cards 25 rows apart: two edge rows, then blank rows with the card's side edges (identical in every
        /// card), and 8 rows of text. With <paramref name="sameText"/> every card's text is the same, so nothing in the
        /// page says where a view belongs.
        /// </summary>
        private static int SfPagePx(int x, int y, bool sameText)
        {
            int r = y % 25;
            if (r < 2) return SfEdge;
            if (x == 3 || x == 80) return SfEdge;
            if (r >= 5 && r < 13 && x >= 10 && x < 70) return SfUnique(x, sameText ? r : y);
            return SfWhite;
        }

        private static int SfSidePx(int x, int y)
        {
            if (x == SfSide - 1) return SfLine;                                         // the sidebar's edge line
            if (y >= 4 && y < 40 && (y % 12) < 8 && x >= 4 && x < 24) return SfUnique(x + 500, y % 12 + 1000 * (y / 12));   // nav labels
            if (y >= 60 && y < 70 && x >= 3 && x < 26) return (y == 60 || y == 69) ? SfLine : SfButton;   // "Open NoCap Editor"
            return SfPanel;
        }

        /// <summary>The whole window with the page scrolled down by <paramref name="offset"/> rows.</summary>
        private static int[] SfWindow(int offset, bool sameText = false, int sideHover = -1, bool caret = false)
        {
            var px = new int[SfW * SfH];
            int pageW = SfW - SfSide - SfBar;
            int thumbTop = (int)Math.Round(offset * (SfView - 20) / (double)(SfPage - SfView));
            for (int y = 0; y < SfH; y++)
                for (int x = 0; x < SfW; x++)
                {
                    int v;
                    if (y < SfHeader) v = SfUnique(x + 2000, y + 9000);
                    else if (y >= SfH - SfFooter) v = SfFoot;
                    else if (x < SfSide) v = (sideHover >= 0 && y - SfHeader >= sideHover && y - SfHeader < sideHover + 8 && x < SfSide - 1) ? SfLine : SfSidePx(x, y - SfHeader);
                    else if (x < SfSide + pageW)
                    {
                        int py = y - SfHeader + offset, pxl = x - SfSide;
                        // a text box's caret: two columns, rows 115-120 of the page, drawn only while it blinks on
                        v = caret && py >= 115 && py < 121 && (pxl == 40 || pxl == 41) ? unchecked((int)0xFF000000) : SfPagePx(pxl, py, sameText);
                    }
                    else v = (y - SfHeader >= thumbTop && y - SfHeader < thumbTop + 20) ? unchecked((int)0xFF808080) : unchecked((int)0xFFEEEEEE);
                    px[y * SfW + x] = v;
                }
            return px;
        }

        private static StitchOptions SfOptions(bool append = false) => new StitchOptions { IgnoreRight = SfBar, AppendWithoutOverlap = append };

        /// <summary>How many times rows [top, top + rows) of <paramref name="strip"/> (columns from..to) occur in the image's same columns.</summary>
        private static int SfCount(int[] image, int width, int height, int[] strip, int stripWidth, int top, int rows, int from, int to)
        {
            int found = 0;
            for (int y = 0; y + rows <= height; y++)
            {
                bool all = true;
                for (int k = 0; k < rows && all; k++)
                    for (int x = from; x < to && all; x++) all = image[(y + k) * width + x] == strip[(top + k) * stripWidth + x];
                if (all) found++;
            }
            return found;
        }

        private static void TestScrollFrames()
        {
            // ---- fixed header, footer and sidebar; the page beside the sidebar scrolls ----
            var offsets = new[] { 0, 30, 60, 90, 120, 150, 180, 210, 220, 220 };
            var frames = offsets.Select(o => SfWindow(o)).ToList();
            var s = new ScrollStitcher(SfW, SfH, SfOptions());
            StitchStep last = null;
            foreach (var f in frames) { last = s.Add(f); if (last.IsEnd) break; }
            var r = s.Finish();
            Check(r.BandLeft == SfSide && r.BandRight == SfW, "scroll frames: only the page beside the sidebar is treated as moving (columns " + r.BandLeft + " to " + r.BandRight + ")");
            Check(r.Header == SfHeader && r.Footer == SfFooter, "scroll frames: fixed header and footer found (" + r.Header + ", " + r.Footer + ")");
            Check(last.IsEnd && r.ReachedEnd && r.Frames == offsets.Length - 1 && r.NoOverlapCount == 0, "scroll frames: every step lined up and the unmoved last frame ended it (" + r.Frames + " frames, " + r.NoOverlapCount + " unmatched)");
            int expectH = SfHeader + SfPage + SfFooter;
            Check(r.Height == expectH, "scroll frames: result is exactly header + page + footer, nothing padded (" + r.Height + " rows, expected " + expectH + ")");
            bool pageOk = r.Height == expectH;
            for (int y = 0; pageOk && y < SfPage; y++)
                for (int x = SfSide; x < SfW - SfBar; x++)
                    if (r.Pixels[(SfHeader + y) * SfW + x] != SfPagePx(x - SfSide, y, false)) { pageOk = false; break; }
            Check(pageOk, "scroll frames: every page row is in place, once");
            Check(SfCount(r.Pixels, r.Width, r.Height, frames[0], SfW, 0, SfHeader, 0, SfW) == 1, "scroll frames: the header appears once, at the top");
            bool footerOk = r.Height == expectH && Enumerable.Range(r.Height - SfFooter, SfFooter).All(y => Enumerable.Range(0, SfW).All(x => r.Pixels[y * SfW + x] == SfFoot));
            Check(footerOk, "scroll frames: the footer appears once, at the bottom");
            int buttons = SfCount(r.Pixels, r.Width, r.Height, frames[0], SfW, SfHeader + 60, 10, 0, SfSide);
            int labels = SfCount(r.Pixels, r.Width, r.Height, frames[0], SfW, SfHeader + 4, 8, 0, SfSide);
            Check(buttons == 1 && labels == 1, "scroll frames: the sidebar's button and labels appear once (" + buttons + ", " + labels + ")");
            bool sideOk = SfCount(r.Pixels, r.Width, r.Height, frames[0], SfW, SfHeader, SfView, 0, SfSide) == 1;
            for (int y = SfHeader + SfView; sideOk && y < r.Height - SfFooter; y++)
                for (int x = 0; x < SfSide; x++)
                    if (r.Pixels[y * SfW + x] != (x == SfSide - 1 ? SfLine : SfPanel)) { sideOk = false; break; }
            Check(sideOk, "scroll frames: the sidebar keeps its own height; below it only its background and edge line carry on");

            // A control at the seam makes the last rows noisy. Its wider grey panel must not cover the dark strip.
            const int grey = unchecked((int)0xFF494949);
            var twoTone = offsets.Select(offset =>
            {
                var frame = SfWindow(offset);
                for (int y = SfHeader; y < SfH - SfFooter; y++)
                    for (int x = 0; x < SfSide; x++)
                        frame[y * SfW + x] = x == 8 ? SfLine : x < 8 ? SfPanel :
                            y == SfH - SfFooter - 2 && x >= 12 && x <= 20 ? SfButton : grey;
                return frame;
            }).ToList();
            var twoToneResult = ScrollStitcher.Stitch(twoTone, SfW, SfH, SfOptions());
            Check(twoToneResult.Height == expectH && twoToneResult.BandLeft == SfSide &&
                Enumerable.Range(0, SfH - SfFooter).All(y => Enumerable.Range(0, SfSide)
                    .All(x => twoToneResult.Pixels[y * SfW + x] == twoTone[0][y * SfW + x])) &&
                Enumerable.Range(SfH - SfFooter, expectH - SfH).All(y => Enumerable.Range(0, SfSide)
                    .All(x => twoToneResult.Pixels[y * SfW + x] == (x == 8 ? SfLine : x < 8 ? SfPanel : grey))),
                "scroll frames: a mixed-color sidebar extends each background and divider without repeating the control");

            // ---- each card's text rows occur once: nothing repeated to fill space ----
            var hashes = new Dictionary<string, int>();
            for (int y = SfHeader; y < r.Height - SfFooter; y++)
            {
                if (!Enumerable.Range(SfSide + 10, 60).Any(x => r.Pixels[y * SfW + x] != SfWhite && r.Pixels[y * SfW + x] != SfEdge)) continue;
                string key = string.Join(",", Enumerable.Range(SfSide, SfW - SfSide - SfBar).Select(x => r.Pixels[y * SfW + x]));
                hashes.TryGetValue(key, out int n); hashes[key] = n + 1;
            }
            Check(hashes.Count > 50 && hashes.Values.All(n => n == 1), "scroll frames: every text row of the page occurs once (" + hashes.Count + " rows)");

            // ---- a box floating over the bottom of the page (a chat's message box) joins the footer; the sidebar still shows once ----
            var boxed = offsets.Select(o =>
            {
                var f = SfWindow(o);
                for (int y = SfH - SfFooter - 12; y < SfH - SfFooter - 2; y++)
                    for (int x = SfSide + 10; x < SfSide + 60; x++) f[y * SfW + x] = (y == SfH - SfFooter - 12) ? SfLine : unchecked((int)0xFFF0F0F0);
                return f;
            }).ToList();
            var rb = ScrollStitcher.Stitch(boxed, SfW, SfH, SfOptions());
            int bButtons = SfCount(rb.Pixels, rb.Width, rb.Height, boxed[0], SfW, SfHeader + 60, 10, 0, SfSide);
            int bLabels = SfCount(rb.Pixels, rb.Width, rb.Height, boxed[0], SfW, SfHeader + 4, 8, 0, SfSide);
            int boxes = SfCount(rb.Pixels, rb.Width, rb.Height, boxed[0], SfW, SfH - SfFooter - 12, 10, SfSide + 10, SfSide + 60);
            Check(rb.NoOverlapCount == 0 && rb.Footer > SfFooter && bButtons == 1 && bLabels == 1 && boxes == 1,
                "scroll frames: a floating box joins the footer and neither it nor the sidebar's button repeats (footer " + rb.Footer + ", buttons " + bButtons + ", boxes " + boxes + ")");

            // Give each moving row a unique signature so this checks orientation independently of ambiguous overlaps.
            int[] UpView(int offset)
            {
                var view = SfWindow(offset);
                for (int y = SfHeader; y < SfH - SfFooter; y++)
                    for (int x = SfSide; x < SfW - SfBar; x++)
                        view[y * SfW + x] = SfUnique(x, y - SfHeader + offset);
                return ScrollingCapture.ReverseRows(view, SfW, SfH);
            }
            var ascending = new[] { 220, 190, 160, 130, 100, 70, 40, 10, 0 }.Select(UpView).ToList();
            var ru = ScrollingCapture.OrientResult(ScrollStitcher.Stitch(ascending, SfW, SfH, SfOptions()), false, true);
            Check(ru.Height == expectH && ru.NoOverlapCount == 0 && ru.Header == SfHeader && ru.Footer == SfFooter
                && Enumerable.Range(SfHeader, SfPage).All(y =>
                    Enumerable.Range(SfSide, SfW - SfSide - SfBar).All(x => ru.Pixels[y * SfW + x] == SfUnique(x, y - SfHeader)))
                && ru.Pixels[0] == SfWindow(0)[0] && ru.Pixels[(ru.Height - 1) * SfW] == SfFoot,
                "scroll frames: capturing up keeps page rows in reading order with the header and footer in place ("
                    + ru.Height + " rows, " + ru.NoOverlapCount + " unmatched, fixed " + ru.Header + "/" + ru.Footer + ")");

            // ---- the same pages, scrolling right (frames turned on their side) ----
            var sideways = frames.Select(f => ScrollStitcher.Transpose(f, SfW, SfH)).ToList();
            var rh = ScrollStitcher.Stitch(sideways, SfH, SfW, SfOptions(), horizontal: true);
            Check(rh.Width == r.Height && rh.Height == SfW && ScrollStitcher.Transpose(rh.Pixels, rh.Width, rh.Height).SequenceEqual(r.Pixels),
                "scroll frames: scrolling right with a fixed top bar gives the same result turned (" + rh.Width + " x " + rh.Height + ")");

            // ---- a caret blinking in the page while it scrolls: a small spot that differs doesn't stop a well-pinned match ----
            var blink = new ScrollStitcher(SfW, SfH, SfOptions());
            var blinkSteps = new List<StitchStep>();
            for (int k = 0; k < offsets.Length; k++) { var st = blink.Add(SfWindow(offsets[k], caret: k % 2 == 0)); blinkSteps.Add(st); if (st.IsEnd) break; }
            var rbk = blink.Finish();
            int caretSeen = 0;
            for (int y = 0; y < rbk.Height; y++) if (rbk.Pixels[y * SfW + SfSide + 40] == unchecked((int)0xFF000000)) caretSeen++;
            Check(rbk.Height == expectH && rbk.NoOverlapCount == 0 && blinkSteps.All(b => !b.Rejected) && (caretSeen == 0 || caretSeen == 6),
                "scroll frames: a blinking caret doesn't stop the capture or repeat anything (" + rbk.Height + " rows, " + rbk.NoOverlapCount + " unmatched, caret rows " + caretSeen + ")");

            // ---- a hover outline left on one frame near the bottom of the view: not a floating bar, not a reason to stop ----
            var hovered = new ScrollStitcher(SfW, SfH, SfOptions());
            var hoverSteps = new List<StitchStep>();
            for (int k = 0; k < offsets.Length; k++)
            {
                var f = SfWindow(offsets[k]);
                if (k == 3)
                    for (int py = 165; py < 169; py++)
                        for (int x = SfSide + 10; x < SfSide + 70; x++) f[(py - offsets[k] + SfHeader) * SfW + x] = SfButton;
                var st = hovered.Add(f); hoverSteps.Add(st); if (st.IsEnd) break;
            }
            var rhv = hovered.Finish();
            Check(rhv.Height == expectH && rhv.Footer == SfFooter && rhv.Header == SfHeader && hoverSteps.All(b => !b.Rejected),
                "scroll frames: a hover outline on one frame isn't taken for a floating bar and doesn't stop the capture (" + rhv.Height + " rows, header " + rhv.Header + ", footer " + rhv.Footer + ")");

            // ---- text a shade lighter in one frame (part way through a fade): still lined up, nothing repeated ----
            var faded = new ScrollStitcher(SfW, SfH, SfOptions());
            var fadeSteps = new List<StitchStep>();
            for (int k = 0; k < offsets.Length; k++)
            {
                var f = SfWindow(offsets[k]);
                if (k == 4)
                    for (int py = 130; py < 150; py++)
                        for (int x = SfSide; x < SfW - SfBar; x++)
                        {
                            int i = (py - offsets[k] + SfHeader) * SfW + x, v = f[i];
                            if (v != SfWhite) f[i] = unchecked((int)(((uint)v & 0xFF000000u) | (((uint)v & 0x00F0F0F0u) + 0x00060606u)));
                        }
                var st = faded.Add(f); fadeSteps.Add(st); if (st.IsEnd) break;
            }
            var rfd = faded.Finish();
            Check(rfd.Height == expectH && fadeSteps.All(b => !b.Rejected) && rfd.NoOverlapCount == 0,
                "scroll frames: rows a shade off in one frame (a fade part way) still line up (" + rfd.Height + " rows, " + fadeSteps.Count(b => b.Rejected) + " rejected" + string.Concat(fadeSteps.Where(b => b.Rejected).Select(b => "; " + b.Detail)) + ")");

            // ---- a frame with no movement ----
            var still = new ScrollStitcher(SfW, SfH, SfOptions());
            still.Add(frames[0]);
            var same = still.Add(SfWindow(0));
            var rs = still.Finish();
            Check(same.IsEnd && rs.Frames == 1 && rs.Height == SfH && rs.Pixels.SequenceEqual(frames[0]), "scroll frames: an unmoved frame ends the capture and is not appended");

            // ---- the page stopped moving but the sidebar changed (a hover): still the end, nothing appended ----
            var hover = new ScrollStitcher(SfW, SfH, SfOptions());
            hover.Add(frames[0]); hover.Add(frames[1]);
            int before = hover.Length;
            var hs = hover.Add(SfWindow(30, sideHover: 20));
            Check(hs.IsEnd && hover.Length == before && hover.Frames == 2, "scroll frames: a change only in the sidebar counts as no movement (" + hover.Length + " rows)");

            // ---- repeated-looking rows: every card identical, so no view can be placed; rejected, never guessed ----
            var rep = new ScrollStitcher(SfW, SfH, SfOptions());
            rep.Add(SfWindow(0, sameText: true));
            var rstep = rep.Add(SfWindow(30, sameText: true));
            Check(rstep.Rejected && rstep.NoOverlap && rep.Frames == 1 && rep.Length == SfH, "scroll frames: a page of identical cards can't be placed and is rejected, not matched at a wrong offset");
            var repStep2 = rep.Add(SfWindow(10, sameText: true));
            Check(repStep2.Rejected && rep.Frames == 1, "scroll frames: a smaller step of identical cards is still rejected (so the capture stops)");

            // ---- a step too far to line up is rejected; a smaller step from the last good view then fits ----
            var jump = new ScrollStitcher(SfW, SfH, SfOptions());
            jump.Add(SfWindow(0)); jump.Add(SfWindow(30));
            var far = jump.Add(SfWindow(30 + SfView + 5));
            var back = jump.Add(SfWindow(70));
            Check(far.Rejected && !back.Rejected && back.Shift == 40 && jump.Length == SfHeader + 70 + SfView + SfFooter,
                "scroll frames: a frame beyond the overlap is rejected and a smaller step joins cleanly (" + jump.Length + " rows)");

            // ---- the live preview's picture: shrunk to fit, newest rows at the bottom ----
            var tail = s.SampleTail(40, 30, out int tw, out int th);
            Check(tw == 40 && th == 30 && tail.Length == tw * th, "scroll frames: preview picture fits the box (" + tw + " x " + th + ")");
            Check(Enumerable.Range(0, tw).All(x => tail[(th - 1) * tw + x] == SfFoot), "scroll frames: the preview shows the newest part (the footer) at its bottom");
            var small = new ScrollStitcher(SfW, SfH, SfOptions());
            small.Add(frames[0]);
            var one = small.SampleTail(240, 400, out int ow, out int oh);
            Check(ow == SfW && oh == SfH && one.SequenceEqual(frames[0]), "scroll frames: a preview never enlarges; one frame shows as it is");

            TestScrollHoverUnderPointer();
            TestScrollLivePages();
            TestScrollFloatingParts();
            TestScrollScaledView();
        }

        private const int HvW = 400, HvH = 500, HvItem = 24;

        /// <summary>
        /// A list whose items are 24 rows tall, each with its own text; the item under the pointer (a screen row) gets a
        /// blue hover background, as in File Explorer, Outlook or a web page. -1 = no pointer over the list.
        /// </summary>
        private static int[] HvFrame(int offset, int pointer)
        {
            var px = new int[HvW * HvH];
            for (int y = 0; y < HvH; y++)
            {
                int py = y + offset, item = py / HvItem, r = py % HvItem;
                bool hover = pointer >= 0 && (pointer + offset) / HvItem == item;
                for (int x = 0; x < HvW; x++)
                {
                    int v = hover ? unchecked((int)0xFFCCE8FF) : SfWhite;
                    if (r == HvItem - 1) v = SfEdge;
                    else if (r >= 8 && r < 16 && x >= 20 && x < 120 + item * 37 % 200 && (x + r) % 3 != 0) v = SfUnique(x / 2, py);
                    px[y * HvW + x] = v;
                }
            }
            return px;
        }

        /// <summary>v0.1.17: scrolling yourself, the item under the still pointer is highlighted in both views; one wheel notch used to be "jumped too far".</summary>
        private static void TestScrollHoverUnderPointer()
        {
            StitchOptions O() => new StitchOptions { IgnoreRight = 24, AppendWithoutOverlap = false };
            foreach (int d in new[] { 50, 100, 150 })
            {
                var old = new ScrollStitcher(HvW, HvH, O());
                old.Add(HvFrame(0, 250));
                var without = old.Add(HvFrame(d, 250));
                var s = new ScrollStitcher(HvW, HvH, O());
                s.Add(HvFrame(0, 250), 250);
                var step = s.Add(HvFrame(d, 250), 250);
                // v0.1.17 needed the pointer for this; since v0.1.20 the rest of the view outvotes the highlight anyway
                Check(!step.Rejected && step.Shift == d && !without.Rejected && without.Shift == d,
                    "scroll hover: a " + d + "-row scroll under a hover highlight lines up, with the pointer's rows left out or not (shift " + step.Shift + "; without the pointer: " + (without.Rejected ? "rejected" : "shift " + without.Shift) + ")");
                var r = s.Finish();
                bool rowsOk = r.Height == HvH + d;
                var plain = HvFrame(0, -1);
                for (int y = 0; rowsOk && y < 200; y++)          // well above the pointer: the page as it is
                    for (int x = 0; x < HvW - 24; x++)
                        if (r.Pixels[y * HvW + x] != plain[y * HvW + x]) { rowsOk = false; break; }
                var further = HvFrame(d, -1);
                for (int y = 300; rowsOk && y < HvH; y++)        // below it: the scrolled view's rows, in place
                    for (int x = 0; x < HvW - 24; x++)
                        if (r.Pixels[(y + d) * HvW + x] != further[y * HvW + x]) { rowsOk = false; break; }
                Check(rowsOk, "scroll hover: after a " + d + "-row scroll the joined picture is the page in order (" + r.Height + " rows)");
            }
            var h = new ScrollStitcher(HvW, HvH, O());
            h.Add(HvFrame(0, 100), 100);
            Check(h.ChangedOnlyNearPointer(HvFrame(0, 250), 250) && !h.ChangedOnlyNearPointer(HvFrame(48, 250), 250),
                "scroll hover: moving the pointer to another item is a hover, not a scroll; a scroll is a scroll");
            var moved = h.Add(HvFrame(48, 250), 250);
            Check(!moved.Rejected && moved.Shift == 48, "scroll hover: a scroll after the pointer moved still lines up (shift " + moved.Shift + ")");
            var far = new ScrollStitcher(HvW, HvH, O());
            far.Add(HvFrame(0, 250), 250);
            Check(far.Add(HvFrame(1000, 250), 250).Rejected, "scroll hover: a real jump with no overlap is still refused, pointer or not");
        }

        /// <summary>
        /// The hover list with a part of the page that changes by itself: a 60-row "video" at page rows 300-360 (it
        /// scrolls with the page) whose picture is different every frame (<paramref name="tick"/>), like a spinner, an
        /// animated advert or a clock.
        /// </summary>
        private static int[] HvLive(int offset, int tick, int pointer = -1)
        {
            var px = HvFrame(offset, pointer);
            for (int y = 0; y < HvH; y++)
            {
                int py = y + offset;
                if (py < 300 || py >= 360) continue;
                for (int x = 40; x < 300; x++) px[y * HvW + x] = SfUnique(x + tick * 7919, py + tick * 104729);
            }
            return px;
        }

        /// <summary>v0.1.20: real pages with animations, views caught mid-scroll, and the time each join takes.</summary>
        private static void TestScrollLivePages()
        {
            StitchOptions O() => new StitchOptions { IgnoreRight = 24, AppendWithoutOverlap = false };
            // an animation on the page used to spoil every match ("jumped too far" on every scroll)
            var s = new ScrollStitcher(HvW, HvH, O());
            s.Add(HvLive(0, 0));
            int tick = 1, joined = 0, at = 0;
            foreach (int d in new[] { 70, 140, 210, 290, 350 })
            {
                Check(s.IsUnmoved(HvLive(at, tick++)), "scroll live: the animation changing while the page stands still is not a scroll (at " + at + ")");
                var step = s.Add(HvLive(d, tick++));
                if (!step.Rejected && step.Shift == d - at) joined++;
                else Check(false, "scroll live: scroll from " + at + " to " + d + " with the animation running: " + (step.Rejected ? "rejected, " + step.Detail : "shift " + step.Shift));
                at = d;
            }
            Check(joined == 5, "scroll live: every scroll lines up with an animation on the page (" + joined + " of 5)");
            var r = s.Finish();
            Check(r.Height == HvH + 350, "scroll live: the picture is the page's length (" + r.Height + " rows, expected " + (HvH + 350) + ")");
            bool order = true;
            var top = HvFrame(0, -1); var end = HvFrame(350, -1);
            for (int y = 0; order && y < r.Height; y++)
            {
                if (y >= 300 && y < 360) continue;   // the animation: whichever picture it showed
                int[] view = y < HvH ? top : end; int vy = y < HvH ? y : y - 350;
                for (int x = 0; x < HvW - 24; x++)
                    if (r.Pixels[y * HvW + x] != view[vy * HvW + x]) { order = false; Check(false, "scroll live: row " + y + " differs from the page at x " + x); break; }
            }
            Check(order, "scroll live: outside the animation every row is the page's own, in order");

            // a view taken while the page was still drawing: the top has moved, the bottom 200 rows still show the last view
            var t = new ScrollStitcher(HvW, HvH, O());
            t.Add(HvFrame(0, -1));
            Check(t.Add(HvFrame(50, -1), -1, false).Rejected, "scroll live: a moving view can't set the layout (the first join waits for a still one)");
            Check(!t.Add(HvFrame(50, -1), -1, true).Rejected, "scroll live: the still view sets it");
            var torn = HvFrame(150, -1);
            var stale = HvFrame(50, -1);
            Array.Copy(stale, (HvH - 200) * HvW, torn, (HvH - 200) * HvW, 200 * HvW);
            int footer = t.Footer;
            var ts = t.Add(torn, -1, false);
            Check(ts.Rejected, "scroll live: a half-drawn moving view is not joined (" + (ts.Rejected ? "rejected" : "shift " + ts.Shift + ", footer " + t.Footer) + ")");
            var good = t.Add(HvFrame(150, -1), -1, false);
            Check(!good.Rejected && good.Shift == 100 && t.Footer == footer, "scroll live: the same view, fully drawn while still moving, joins (shift " + good.Shift + ", footer " + footer + " then " + t.Footer + ")");

            // v0.1.22: before the first join the rows span the whole width; a page that scrolled beside a fixed sidebar
            // (NoCap's own Settings) was taken for "nothing moved", so the capture ended with one frame
            int[] Busy(int d)   // a sidebar with something different on every row (a list of settings pages, icons)
            {
                var f = SfWindow(d);
                for (int y = 0; y < SfH; y++) for (int x = 2; x < SfSide - 2; x++) f[y * SfW + x] = SfUnique(x + 900, y + 900);
                return f;
            }
            foreach (int d in new[] { 8, 20, 30 })
            {
                var side = new ScrollStitcher(SfW, SfH, SfOptions());
                side.Add(Busy(0));
                Check(!side.IsUnmoved(Busy(d)), "scroll live: a first scroll of " + d + " rows beside a fixed sidebar is a scroll");
                var first = side.Add(Busy(d));
                Check(!first.IsEnd && !first.Rejected && first.Shift == d, "scroll live: and it joins (" + (first.IsEnd ? "taken for the end" : first.Rejected ? "rejected" : "shift " + first.Shift) + ")");
            }
            var still = new ScrollStitcher(SfW, SfH, SfOptions());
            still.Add(Busy(0));
            var hover = Busy(0);
            for (int y = 20; y < 28; y++) for (int x = 2; x < SfSide - 2; x++) hover[y * SfW + x] = SfLine;
            Check(still.IsUnmoved(hover), "scroll live: before the first scroll, a hover in the sidebar alone is not a scroll");

            // speed: a window-sized view joins in a few milliseconds (it used to take about half a second)
            const int W = 1100, H = 760;
            int[] Big(int off)
            {
                var px = new int[W * H];
                for (int y = 0; y < H; y++)
                {
                    int py = y + off, line = py % 22;
                    for (int x = 0; x < W; x++)
                        px[y * W + x] = line >= 4 && line < 16 && x > 30 && x < 1000 && ((x / 7 + py / 22) % 9 != 0) ? SfUnique(x / 3, py) : SfWhite;
                }
                return px;
            }
            var big = new ScrollStitcher(W, H, new StitchOptions { IgnoreLeft = 24, IgnoreRight = 24, AppendWithoutOverlap = false });
            big.Add(Big(0));
            var watch = System.Diagnostics.Stopwatch.StartNew();
            int bigJoins = 0;
            for (int k = 1; k <= 10; k++) if (!big.Add(Big(k * 137)).Rejected) bigJoins++;
            watch.Stop();
            Check(bigJoins == 10 && watch.ElapsedMilliseconds < 600, "scroll live: 10 window-sized views join in " + watch.ElapsedMilliseconds + " ms (" + bigJoins + " joined)");
        }

        private const int FpFooter = 60;

        /// <summary>
        /// A chat window: the hover list scrolls under a fixed message box (the bottom 60 rows), with a round "newest"
        /// arrow with a soft shadow and a "3 PRs" chip floating just above it, fixed on screen while the page moves.
        /// </summary>
        private static int[] FpFrame(int offset, bool floating = true, double fade = 1)
        {
            var px = HvFrame(offset, -1);
            for (int y = HvH - FpFooter; y < HvH; y++)
                for (int x = 0; x < HvW; x++)
                    px[y * HvW + x] = y == HvH - FpFooter || (y > HvH - 40 && y < HvH - 30 && x > 30 && x < 160 && x % 4 != 0) ? SfEdge : unchecked((int)0xFFE8E8EE);
            if (!floating) return px;
            const int cx = 200, cy = HvH - FpFooter - 30, r = 16;
            for (int y = cy - r - 5; y <= cy + r + 5; y++)
                for (int x = cx - r - 5; x <= cx + r + 5; x++)
                {
                    int dx = x - cx, dy = y - cy, q = dx * dx + dy * dy, i = y * HvW + x;
                    if (q <= r * r) px[i] = FpMix(px[i], Math.Abs(dx) <= 2 && dy > -9 && dy < 9 || dy >= 3 && dy < 9 && Math.Abs(dx) <= 9 - dy + 3 && Math.Abs(dx) >= 9 - dy - 1 ? unchecked((int)0xFFFFFFFF) : unchecked((int)0xFF303034), fade);
                    else if (q <= (r + 5) * (r + 5)) { int p = px[i]; px[i] = FpMix(p, unchecked((int)0xFF000000) | ((p >> 1) & 0x7F7F7F), fade); }   // a shadow over whatever is under it
                }
            for (int y = cy - 12; y < cy + 12; y++)
                for (int x = 250; x < 330; x++)
                    px[y * HvW + x] = y > cy - 5 && y < cy + 5 && x > 262 && x < 318 && (x + y) % 3 != 0 ? unchecked((int)0xFFFFFFFF) : unchecked((int)0xFF404858);
            return px;
        }

        /// <summary>The colour <paramref name="over"/> drawn at <paramref name="opacity"/> on <paramref name="under"/>.</summary>
        private static int FpMix(int under, int over, double opacity)
        {
            if (opacity >= 1) return over;
            int Ch(int sh) => (int)Math.Round(((under >> sh) & 0xFF) * (1 - opacity) + ((over >> sh) & 0xFF) * opacity) << sh;
            return unchecked((int)0xFF000000) | Ch(16) | Ch(8) | Ch(0);
        }

        /// <summary>
        /// v0.1.24: parts fixed on screen over a scrolling chat (the arrow to the newest message, a "3 PRs" chip) used to
        /// come along with every step of the join. Now they show once, where the last view had them; above that the page
        /// shows as it is.
        /// </summary>
        private static void TestScrollFloatingParts()
        {
            var offsets = new[] { 0, 130, 260, 300, 340, 470 };   // big steps, and steps smaller than the arrow is tall
            StitchResult Run(bool cover, int pointer = -1, int[] steps = null)
            {
                var s = new ScrollStitcher(HvW, HvH, new StitchOptions { IgnoreRight = 24, AppendWithoutOverlap = false, CoverFloatingParts = cover });
                foreach (int off in steps ?? offsets)
                {
                    var step = s.Add(FpFrame(off), pointer);
                    if (step.Rejected) Check(false, "scroll floating: the view at " + off + " was refused: " + step.Detail);
                }
                return s.Finish();
            }
            int Copies(StitchResult res)   // rows with the arrow's colour, in runs: one run per copy
            {
                int runs = 0; bool inRun = false;
                for (int y = 0; y < res.Height; y++)
                {
                    bool has = false;
                    for (int x = 150; x < 250 && !has; x++) has = res.Pixels[y * HvW + x] == unchecked((int)0xFF303034);
                    if (has && !inRun) runs++;
                    inRun = has;
                }
                return runs;
            }
            var old = Run(false);
            Check(Copies(old) >= 3, "scroll floating: without the fix the arrow repeats down the picture (" + Copies(old) + " copies), so this test can see it");
            var r = Run(true);
            int last = offsets[offsets.Length - 1];
            Check(r.Height == HvH + last && r.Footer >= FpFooter && r.Footer < FpFooter + 8, "scroll floating: the picture is the page's length with the message box once (" + r.Height + " rows, footer " + r.Footer + ")");
            Check(Copies(r) == 1 && r.FloatingParts >= 1 && r.FloatingRowsLeft == 0,
                "scroll floating: the arrow shows once (" + Copies(r) + " copies, " + r.FloatingParts + " floating parts found, " + r.FloatingRowsLeft + " rows left covered)");
            var final = FpFrame(last);
            bool lastOk = true;
            for (int y = HvH - FpFooter - 60; lastOk && y < HvH; y++)
                for (int x = 0; x < HvW - 24; x++)
                    if (r.Pixels[(y + last) * HvW + x] != final[y * HvW + x]) { lastOk = false; break; }
            Check(lastOk, "scroll floating: the arrow and chip stay where the last view had them, just above the message box");
            int bad = -1;
            var views = new Dictionary<int, int[]>();
            for (int y = 0; bad < 0 && y < r.Height - FpFooter - 60; y++)
            {
                int vo = y / 200 * 200;
                if (!views.TryGetValue(vo, out var view)) views[vo] = view = HvFrame(vo, -1);
                for (int x = 0; x < HvW - 24; x++)
                    if (r.Pixels[y * HvW + x] != view[(y - vo) * HvW + x]) { bad = y; break; }
            }
            Check(bad < 0, "scroll floating: above that, every row is the page itself, with no arrow, chip or shadow left behind" + (bad >= 0 ? " (row " + bad + " differs)" : ""));
            // v0.1.25: scrolling yourself with the pointer resting near the arrow, the rows round the pointer were left out
            // of the search, so some joins missed the arrow (and every join missed the chip) and those copies stayed
            var wheel = Enumerable.Range(0, 9).Select(k => k * 60).ToArray();
            var rw = Run(true, HvH - FpFooter - 40, wheel);
            Check(Copies(rw) == 1 && rw.FloatingRowsLeft == 0 && rw.Height == HvH + 480,
                "scroll floating: scrolling yourself with the pointer next to the arrow, it still shows once (" + Copies(rw) + " copies, " + rw.FloatingRowsLeft + " rows left covered, " + rw.Height + " rows)");
            bool chipOnce = true; int chipRows = 0;
            for (int y = 0; y < rw.Height; y++) if (rw.Pixels[y * HvW + 252] == unchecked((int)0xFF404858)) chipRows++;
            chipOnce = chipRows == 24;
            Check(chipOnce, "scroll floating: and so does the chip (" + chipRows + " rows of it, expected 24)");
            // v0.1.66: a chat's "newest" arrow fades out as the end comes near (and fades in when you scroll away from
            // it): the half-faded views don't stay put, so they weren't found, and a faint arrow stayed in the picture
            foreach (bool fadeIn in new[] { false, true })
            {
                var fs = new ScrollStitcher(HvW, HvH, new StitchOptions { IgnoreRight = 24, AppendWithoutOverlap = false });
                var fades = fadeIn ? new[] { 0, 0.3, 0.7, 1, 1, 1, 1, 1, 1, 1 } : new[] { 1, 1, 1, 1, 1, 1, 0.75, 0.5, 0.25, 0 };
                for (int k = 0; k < fades.Length; k++)
                {
                    var step = fs.Add(FpFrame(k * 60, true, fades[k]));
                    if (step.Rejected) Check(false, "scroll floating: fading arrow, the view at " + k * 60 + " was refused: " + step.Detail);
                }
                var rf = fs.Finish();
                int lastOff = (fades.Length - 1) * 60, firstBad = -1;
                for (int y = 0; firstBad < 0 && y < rf.Height - FpFooter; y++)
                {
                    bool lastView = y >= lastOff;   // the last view keeps its own arrow (as faded as it is there)
                    int[] view = lastView ? FpFrame(lastOff, true, fades[fades.Length - 1]) : HvFrame(y / 200 * 200, -1);
                    int vy = lastView ? y - lastOff : y - y / 200 * 200;
                    for (int x = 170; x < 232; x++)
                        if (rf.Pixels[y * HvW + x] != view[vy * HvW + x]) { firstBad = y; break; }
                }
                Check(firstBad < 0, "scroll floating: an arrow fading " + (fadeIn ? "in" : "out") + " leaves no faint copies behind"
                    + (firstBad >= 0 ? " (row " + firstBad + " differs)" : "") + " (" + rf.FloatingParts + " floating parts found)");
            }
            // nothing floating: nothing is taken for a floating part
            var plain = new ScrollStitcher(HvW, HvH, new StitchOptions { IgnoreRight = 24, AppendWithoutOverlap = false });
            foreach (int off in offsets) plain.Add(FpFrame(off, false));
            var rp = plain.Finish();
            Check(rp.FloatingParts == 0, "scroll floating: a chat with no floating parts has none found (" + rp.FloatingParts + ")");
            TestSmallFixedControls();
        }

        // A chat contains a screenshot with its own arrow. Two small live controls stay over the
        // viewport, one in the right margin. The last scroll crosses only part of the controls.
        private static void TestSmallFixedControls()
        {
            const int w = 220, h = 192, ink = unchecked((int)0xFFE0F1FF);
            bool Arrow(int x, int y) => y >= 0 && y <= 8 && (x == 0 || y >= 4 && Math.Abs(x) == 8 - y);
            bool Controls(int x, int y) => Arrow(x - 104, y - 168) || Arrow(x - (w - 12), y - 168);
            int Page(int x, int y)
            {
                if (Arrow(x - 104, y - 115)) return ink; // part of an attached picture, moves with the page
                return unchecked((int)0xFF202428) | (SfUnique(x, y) & 0x001F1F1F);
            }
            int[] View(int offset)
            {
                var pixels = new int[w * h];
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                        pixels[y * w + x] = Controls(x, y) ? ink : Page(x, y + offset);
                return pixels;
            }
            foreach (bool horizontal in new[] { false, true })
            {
                var offsets = new[] { 0, 54, 106, 170, 175 };
                var frames = offsets.Select(o => horizontal ? ScrollStitcher.Transpose(View(o), w, h) : View(o)).ToList();
                var result = ScrollStitcher.Stitch(frames, horizontal ? h : w, horizontal ? w : h,
                    new StitchOptions { IgnoreRight = 24, AppendWithoutOverlap = false }, horizontal);
                int last = offsets.Last(), errors = 0;
                var actual = horizontal ? ScrollStitcher.Transpose(result.Pixels, result.Width, result.Height) : result.Pixels;
                if (actual.Length == w * (h + last))
                    for (int y = 0; y < h + last; y++)
                        for (int x = 0; x < w; x++)
                            if (actual[y * w + x] != (Controls(x, y - last) ? ink : Page(x, y))) errors++;
                Check(actual.Length == w * (h + last) && result.NoOverlapCount == 0 && errors == 0,
                    "scroll floating: thin arrows including the edge control appear whole once; the embedded arrow stays (" +
                    (horizontal ? "horizontal" : "vertical") + ", " + errors + " differing pixels, " + result.NoOverlapCount + " unmatched frames)");
            }
        }

        // ---------------- a view shown scaled (a remote desktop) ----------------

        private const int RsW = 240, RsHeader = 20, RsView = 400, RsPage = 1800;
        private const double RsScale = 0.8;   // the far screen shown at 80%: one 71-row scroll there is 56.8 rows here

        /// <summary>The far page: cards 90 rows apart with word-like runs of dark pixels, different on every line (sameText: every card alike).</summary>
        private static int RsPagePx(int x, int y, bool sameText)
        {
            int r = y % 90, card = sameText ? 0 : y / 90;
            if (r < 2 || x == 6 || x == RsW - 20) return unchecked((int)0xFFC8D0DC);
            if (r >= 10 && r < 76 && (r - 10) % 12 < 8 && x >= 14 && x < RsW - 30)
            {
                int line = card * 16 + (r - 10) / 12;
                uint word = ((uint)(x / 9 + line * 31) * 2654435761u) >> 27;   // a word or a gap every 9 pixels
                if (word < 22 && ((uint)(x * 7 + (r - 10) % 12 * 13 + line) * 40503u >> 13) % 5 == 0) return unchecked((int)0xFF404850);
            }
            return SfWhite;
        }

        /// <summary>
        /// What reaches the screen with the far page scrolled down by <paramref name="offset"/> of its rows: a fixed
        /// header and the view, scaled to 80% with each row blended from the two far rows nearest to it, so after a scroll
        /// no row looks exactly as it did before. <paramref name="tint"/> brightens every pixel a little (redrawn, not moved).
        /// </summary>
        private static int[] RsFrame(int offset, bool sameText = false, int tint = 0)
        {
            int farH = RsHeader + RsView, h = (int)(farH * RsScale);
            var px = new int[RsW * h];
            int Far(int x, int y) => y < RsHeader ? SfUnique(x + 3000, y + 7000) : RsPagePx(x, y - RsHeader + offset, sameText);
            for (int y = 0; y < h; y++)
            {
                double fy = (y + 0.5) / RsScale - 0.5;
                int y0 = Math.Max(0, (int)Math.Floor(fy)), y1 = Math.Min(farH - 1, y0 + 1);
                double w1 = Math.Max(0, Math.Min(1, fy - y0));
                for (int x = 0; x < RsW; x++)
                {
                    int a = Far(x, y0), b = Far(x, y1), v = unchecked((int)0xFF000000);
                    for (int sh = 0; sh < 24; sh += 8)
                    {
                        int c = (int)Math.Round(((a >> sh) & 0xFF) * (1 - w1) + ((b >> sh) & 0xFF) * w1);
                        v |= Math.Min(255, c + tint) << sh;
                    }
                    px[y * RsW + x] = v;
                }
            }
            return px;
        }

        private static void TestScrollScaledView()
        {
            int h = (int)((RsHeader + RsView) * RsScale);
            StitchOptions O() => new StitchOptions { IgnoreRight = 16, AppendWithoutOverlap = false };
            // James's capture through a remote desktop: one wheel turn moved the page, but no row matched exactly, so every
            // scroll said "scrolled too far" (v0.1.x)
            var s = new ScrollStitcher(RsW, h, O());
            s.Add(RsFrame(0));
            int steps = 6, total = 0, joined = 0;
            var details = new List<string>();
            for (int k = 1; k <= steps; k++)
            {
                var step = s.Add(RsFrame(k * 71));
                if (!step.Rejected && (step.Shift == 56 || step.Shift == 57)) joined++;
                total += step.Shift;
                details.Add(step.Rejected ? "rejected: " + step.Detail : step.Shift.ToString());
            }
            Check(joined == steps && Math.Abs(total - steps * 71 * RsScale) <= 2,
                "scroll scaled: every scroll of a view shown at 80% lines up by likeness, 56 or 57 rows each (" + string.Join("; ", details) + ")");
            int length = s.Length;
            var far = s.Add(RsFrame(steps * 71 + RsView + 20));
            Check(far.Rejected && s.Length == length, "scroll scaled: a scroll past the whole view is still refused (" + (far.Rejected ? "rejected" : "shift " + far.Shift) + ")");
            var redrawn = s.Add(RsFrame(steps * 71, tint: 6));
            Check((redrawn.Rejected || redrawn.IsEnd) && s.Length == length, "scroll scaled: the same view redrawn a shade lighter is not taken for a scroll (" + (redrawn.Rejected ? "rejected, " + redrawn.Detail : redrawn.IsEnd ? "end" : "shift " + redrawn.Shift) + ")");

            var same = new ScrollStitcher(RsW, h, O());
            same.Add(RsFrame(0, sameText: true));
            var alike = same.Add(RsFrame(142, sameText: true));
            Check(alike.Rejected && same.Frames == 1, "scroll scaled: a scaled page of identical cards is refused, not matched at a wrong card (" + (alike.Rejected ? "rejected" : "shift " + alike.Shift) + ")");
        }
    }
}
