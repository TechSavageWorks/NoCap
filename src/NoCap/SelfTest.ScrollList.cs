using System;
using System.Linq;
using NoCap.Capture;

namespace NoCap
{
    internal static partial class SelfTest
    {
        // A settings window with two-line entries, a fixed sidebar, a scrollbar inside
        // another scrollbar and a gradient over the first/last lines of the inner list.
        private static void TestScrollList()
        {
            const int w = 520, h = 806, top = 49, foot = 3, first = 1186, end = first + 400, travel = 244;
            const int left = 125, right = 477, bg = unchecked((int)0xFF1F1F1F);
            int Entry(int x, int n)
            {
                int line = n % 46;
                if (line >= 9 && line < 20 && (x < left + 110 || x >= right - 32)) return SfUnique(x, n + 5000);
                if (line >= 25 && line < 35 && x >= left + 8 && x < left + 220 + n / 46 * 5) return SfUnique(x, n + 6000);
                return bg;
            }
            int[] Frame(int outer, int inner, int mouse = -1)
            {
                var px = new int[w * h];
                for (int y = 0; y < h; y++)
                {
                    int row = y + outer, n = row - first + inner;
                    for (int x = 0; x < w; x++)
                    {
                        int c = bg;
                        if (y < top || y >= h - foot || x < 100) c = SfUnique(x, y + 8000);
                        else if (x >= w - 8) c = y >= 60 + outer / 6 && y < 186 + outer / 6 ? SfEdge : bg;
                        else if (row < first || row >= end)
                        {
                            if (x >= 110 && x < 490 && (row == top || row % 52 < 14 || row % 52 == 48)) c = SfUnique(x, row);
                        }
                        else if (x >= left && x < right)
                        {
                            c = Entry(x, n);
                            int edge = Math.Min(inner == 0 ? 32 : row - first, inner == travel ? 32 : end - row - 1);
                            if (edge < 32 && c != bg) c = unchecked((int)0xFF000000) | ((c & 255) * edge / 32) * 65793;
                            if (mouse >= 0 && (mouse + outer - first + inner) / 46 == n / 46 && c == bg) c = SfLine;
                        }
                        else if (x >= 482 && x < 488 && row >= first + 12 + inner / 2 && row < first + 260 + inner / 2) c = SfEdge;
                        px[y * w + x] = c;
                    }
                }
                return px;
            }
            ScrollStitcher New() => new ScrollStitcher(w, h, new StitchOptions
                { IgnoreLeft = 24, IgnoreRight = 24, AppendWithoutOverlap = false });
            bool Complete(int[] pixels)
            {
                if (pixels.Length != (h + 1500 + travel) * w) return false;
                for (int n = 0; n < end - first + travel; n++)
                    for (int x = left; x < right; x++)
                    {
                        int expected = Entry(x, n), actual = pixels[(first + n) * w + x];
                        if (actual != expected && !(expected == bg && actual == SfLine)) return false;
                    }
                return pixels[(end + travel + 31) * w + 150] == SfUnique(150, end + 31);
            }
            // Follow the live manual path, including both hover checks and unsettled frames.
            foreach (int stop in new[] { 970, 1135, 755 })
            {
                var s = New();
                s.Add(Frame(0, 0));
                for (int p = 140; p < stop; p += 140) s.Add(Frame(p, 0));
                s.Add(Frame(stop, 0));
                int mouse = first - stop + 160;
                bool joined = true;
                int last = 0;
                foreach (int distance in new[] { 9, 55, 101, 147, 193, travel })
                {
                    var frame = Frame(stop, distance, mouse);
                    if (s.IsUnmoved(frame) || s.ChangedOnlyNearPointer(frame, mouse)) { joined = false; break; }
                    var step = s.Add(frame, mouse, false);
                    if (step.Rejected) step = s.Add(frame, mouse);
                    if (!step.Nested || step.Shift != distance - last) { joined = false; break; }
                    last = distance;
                }
                for (int p = stop + 85; p < 1500; p += 85) s.Add(Frame(p, travel));
                s.Add(Frame(1500, travel));
                var preview = s.SampleTail(w, 3000, out _, out _);
                var result = s.Finish();
                Check(joined && result.NestedRows == travel && result.OverlayRows == 0 && result.Header == top
                    && Complete(preview) && Complete(result.Pixels),
                    "nested list: all labels survive both fades, hover and return to the page at " + stop
                    + " (last offset " + last + ", extra " + result.NestedRows + ", header " + result.Header + ", height " + result.Height + ", overlay " + result.OverlayRows + ")");
            }

            // No pause before the last wheel turn. The pointer is near the bottom,
            // and only one side of the list is visible when the page takes over.
            foreach (int stop in new[] { 740, 1140, 1200 })
            {
                var s = New();
                s.Add(Frame(0, 0));
                for (int p = 140; p < stop; p += 140) s.Add(Frame(p, 0));
                s.Add(Frame(stop, 0));
                int mouse = first - stop + 294;
                var initial = s.Add(Frame(stop, 9, mouse), mouse, false);
                var next = s.Add(Frame(stop, 129, mouse), mouse, false);
                var turn = s.Add(Frame(stop + 37, travel, mouse), mouse, false);
                for (int p = stop + 122; p < 1500; p += 85) s.Add(Frame(p, travel));
                s.Add(Frame(1500, travel));
                var result = s.Finish();
                Check(initial.Rejected && next.Nested && turn.Nested && turn.Shift == 152 && result.NestedRows == travel
                    && result.OverlayRows == 0 && Complete(result.Pixels),
                    "nested list: a continuous scroll past the clipped edge at " + stop + " joins the list and page once ("
                    + next.Detail + ", " + turn.Detail + ", extra " + result.NestedRows + ")");
            }
        }
    }
}
