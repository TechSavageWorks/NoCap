using System;
using System.Linq;
using NoCap.Capture;

namespace NoCap
{
    internal static partial class SelfTest
    {
        // A conversation with an independently scrolling table, its own thumb and a fixed heading.
        // Each line of content identifies its original row. Compare every pixel, including both seams.
        private static void TestNestedScroll()
        {
            const int w = 366, h = 1010, header = 79, footer = 176, start = 461, end = 861;
            int Content(int x, int y, int inner)
            {
                if (y < start || y >= end) return x < 4 || x >= 354 ? SfPanel : SfUnique(x, y);
                if (x < 20 || x >= 326) return SfPanel;
                if (x == 20 || x == 111 || x == 210 || x == 325) return SfLine;
                int row = y - start + inner;
                return row % 19 < 4 || x % 41 < 5 ? SfPanel : SfUnique(x, row + 5000);
            }
            int[] Frame(int outer, int inner)
            {
                var px = new int[w * h];
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                    {
                        int row = y + outer;
                        int c = y < header ? SfButton : y >= h - footer ? SfFoot : Content(x, row, inner);
                        if (y >= header && y < h - footer)
                        {
                            if (x >= 328 && x < 334 && row >= start + inner / 2 && row < start + 150 + inner / 2) c = SfEdge;
                            if (x >= 354 && x < 360 && y >= header + outer / 3 && y < header + 200 + outer / 3) c = SfLine;
                        }
                        px[y * w + x] = c;
                    }
                return px;
            }
            ScrollStitcher New(int limit = 3000) => new ScrollStitcher(w, h, new StitchOptions
                { IgnoreLeft = 24, IgnoreRight = 24, AppendWithoutOverlap = false, MaxLength = limit });
            bool Exact(int[] image, int outer, int inner)
            {
                if (image.Length != w * (h + outer + inner)) return false;
                for (int y = 0; y < h + outer + inner; y++)
                    for (int x = 4; x < 328; x++)
                    {
                        int expected = y < header ? SfButton : y >= h + outer + inner - footer ? SfFoot
                            : y < end ? Content(x, y, 0) : Content(x, y - inner, inner);
                        if (image[y * w + x] != expected) return false;
                    }
                return true;
            }

            var s = New();
            s.Add(Frame(0, 0));
            s.Add(Frame(140, 0));
            var f = Frame(140, 76);
            var innerStep = s.Add(f, 470);
            Check(innerStep.Shift == 76 && s.BodyHeight == h - header - footer && s.Length == h + 216,
                "nested scroll: only the table grows and the outer viewport keeps its size (" + innerStep.Detail + ")");
            s.Add(Frame(140, 158), 470);
            var preview = s.SampleTail(w, 2000, out int pw, out int ph);
            Check(pw == w && ph == h + 298 && Exact(preview, 140, 158), "nested scroll: preview keeps both sides of the table intact");
            s.Add(Frame(214, 158));
            s.Add(Frame(214, 203));
            s.Add(Frame(401, 203));
            var result = s.Finish();
            Check(result.Frames == 7 && result.NoOverlapCount == 0 && result.Header == header && result.Footer == footer
                && result.OverlayRows == 0 && Exact(result.Pixels, 401, 203),
                "nested scroll: parent, table, parent, table and parent all join once (" + result.Height + " rows)");

            var first = New();
            first.Add(Frame(0, 0));
            first.Add(Frame(0, 80));
            first.Add(Frame(0, 136));
            first.Add(Frame(116, 136));
            first.Add(Frame(225, 136));
            var expanded = first.Finish();
            Check(expanded.Frames == 5 && expanded.Header == header && expanded.Footer == footer && Exact(expanded.Pixels, 225, 136),
                "nested scroll: starting inside a partially visible table still allows the page to scroll (" + expanded.Height + " rows)");

            var jump = New();
            jump.Add(Frame(0, 0));
            jump.Add(Frame(140, 0));
            var far = jump.Add(Frame(140, 465));
            Check(far.Rejected && jump.Length == h + 140 && jump.Add(f).Shift == 76 && Exact(jump.Finish().Pixels, 140, 76),
                "nested scroll: a table jump with no overlap is rejected and a shorter step recovers");

            var chained = New();
            chained.Add(Frame(0, 0));
            chained.Add(Frame(140, 0));
            var pass = chained.Add(Frame(180, 60));
            chained.Add(Frame(320, 60));
            var combined = chained.Finish();
            Check(!pass.Rejected && combined.Frames == 4 && Exact(combined.Pixels, 320, 60),
                "nested scroll: one wheel gesture can move the table and page between frames (" + pass.Detail + ")");

            // True columns have gaps wider than a space between words. Matching just the
            // most active column must not discard the other two when the table moves first.
            int[] Columns(int outer, int inner)
            {
                var pixels = Frame(outer, inner);
                for (int y = Math.Max(header, start - outer); y < Math.Min(h - footer, end - outer); y++)
                    for (int x = 20; x < 326; x++)
                        if (Math.Abs(x - 111) <= 14 || Math.Abs(x - 210) <= 14)
                            pixels[y * w + x] = x == 111 || x == 210 ? SfLine : SfPanel;
                return pixels;
            }
            var columns = New();
            columns.Add(Columns(0, 0));
            columns.Add(Columns(0, 74));
            columns.Add(Columns(137, 74));
            var table = columns.Finish();
            Check(table.Height == h + 211 && Enumerable.Range(start, end - start + 74).All(y =>
                new[] { 60, 155, 280 }.All(x => table.Pixels[y * w + x] == (y < end ? Content(x, y, 0) : Content(x, y - 74, 74)))),
                "nested scroll: wide gutters between columns retain the whole table");

            int[] Compact(int outer, int inner)
            {
                var pixels = Frame(outer, 0);
                for (int y = 300; y < 380; y++)
                    for (int x = 80; x < 220; x++)
                        pixels[(y - outer) * w + x] = SfUnique(x, y + 9000 + inner);
                return pixels;
            }
            var small = New();
            small.Add(Compact(0, 0));
            small.Add(Compact(90, 0), 250);
            var list = Compact(90, 25);
            bool obscured = small.IsUnmoved(list) || small.ChangedOnlyNearPointer(list, 250);
            var compact = small.Add(list, 250);
            Check(!obscured && compact.Shift == 25 && small.Length == h + 115,
                "nested scroll: a short list beside static text still moves under the pointer");

            var shortFirst = New();
            shortFirst.Add(Compact(0, 0), 340);
            var moved = Compact(0, 25);
            var didMove = !shortFirst.IsUnmoved(moved) && !shortFirst.ChangedOnlyNearPointer(moved, 340);
            var tiny = shortFirst.Add(moved, 340);
            var more = Compact(0, 40);
            bool second = !shortFirst.ChangedOnlyNearPointer(more, 340) && shortFirst.Add(more, 340).Shift == 15;
            shortFirst.Add(Compact(90, 40));
            var tinyPage = shortFirst.Finish();
            Check(didMove && tiny.Shift == 25 && second && tinyPage.Height == h + 130 && tinyPage.Header == header
                && Enumerable.Range(300, 120).All(y => tinyPage.Pixels[y * w + 120] == SfUnique(120, y + 9000)),
                "nested scroll: a compact list can move first, then yield to the page");

            var up = New();
            int[] Reverse(int outer, int inner) => ScrollingCapture.ReverseRows(Frame(outer, inner), w, h);
            up.Add(Reverse(401, 130));
            up.Add(Reverse(214, 130));
            up.Add(Reverse(214, 71));
            up.Add(Reverse(214, 0));
            up.Add(Reverse(0, 0));
            var reverse = ScrollingCapture.OrientResult(up.Finish(), false, true);
            Check(reverse.NestedRows == 130 && Exact(reverse.Pixels, 401, 130),
                "nested scroll: upward capture restores table rows in reading order");

            var independent = New();
            int[] Pair(int outer, int tableOffset, int boxOffset)
            {
                var pixels = Frame(outer, tableOffset);
                for (int y = 300; y < 380; y++)
                    for (int x = 80; x < 220; x++)
                        pixels[(y - outer) * w + x] = SfUnique(x, y + 9000 + boxOffset);
                return pixels;
            }
            independent.Add(Pair(0, 0, 0));
            independent.Add(Pair(140, 0, 0));
            independent.Add(Pair(140, 78, 0));
            independent.Add(Pair(140, 78, 25));
            independent.Add(Pair(140, 132, 25));
            var pair = independent.Finish();
            Check(pair.Height == h + 297 && pair.NestedRows == 157
                && Enumerable.Range(300, 105).All(y => pair.Pixels[y * w + 120] == SfUnique(120, y + 9000))
                && Enumerable.Range(start, end - start + 132).All(y =>
                    pair.Pixels[(y + 25) * w + 155] == (y < end ? Content(155, y, 0) : Content(155, y - 132, 132))),
                "nested scroll: two lists retain page order even when the lower one is scrolled first");

            // A whole-row step leaves repeated labels and the grid in exactly the same
            // place, even though the values beside them change.
            int[] Repeated(int outer, int inner)
            {
                var pixels = Frame(outer, inner);
                for (int y = Math.Max(header, start - outer); y < Math.Min(h - footer, end - outer); y++)
                    for (int x = 21; x < 80; x++)
                        pixels[y * w + x] = SfUnique(x, (y + outer - start + inner) % 65);
                return pixels;
            }
            var labels = New();
            labels.Add(Repeated(0, 0));
            labels.Add(Repeated(140, 0));
            labels.Add(Repeated(140, 65));
            var grid = labels.Finish();
            Check(grid.Height == h + 205 && Enumerable.Range(end, 65).All(y => grid.Pixels[y * w + 20] == SfLine
                && grid.Pixels[y * w + 48] == SfUnique(48, (y - start) % 65)),
                "nested scroll: stepping exactly one row keeps the repeated label and border");

            var capped = New(h + 160);
            capped.Add(Frame(0, 0));
            capped.Add(Frame(140, 0));
            var last = capped.Add(f);
            var cut = capped.Finish();
            Check(last.Truncated && cut.Height == h + 160 && Exact(cut.Pixels, 140, 20),
                "nested scroll: the pixel limit still keeps the conversation below the table and its footer");
        }
    }
}
