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
