using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;

namespace NoCap.Capture
{
    internal enum FrameAnchor { Start, Center, End }

    // Arrangement changes positions only. It does not reorder picks, change their sizes or take a capture.
    internal static class MultiSelectionArrange
    {
        internal const int StandardGap = 12;

        internal static Rectangle[] Align(IReadOnlyList<Rectangle> frames, int active, bool horizontal, FrameAnchor edge, Size desktop)
        {
            if (frames.Count < 2 || active < 0 || active >= frames.Count) return frames.ToArray();
            int limit = horizontal ? desktop.Width : desktop.Height;
            int Offset(Rectangle r)
            {
                int length = Length(r, horizontal);
                return edge == FrameAnchor.Start ? 0 : edge == FrameAnchor.Center ? length / 2 : length;
            }

            // Clamp the common alignment line, not each box in isolation: a wide box at the screen edge
            // would otherwise break the alignment. Ordinarily the active frame stays exactly where it is.
            int low = frames.Max(Offset);
            int high = limit - frames.Max(r => Length(r, horizontal) - Offset(r));
            if (low > high) return frames.ToArray();
            int requested = Start(frames[active], horizontal) + Offset(frames[active]);
            int line = Math.Max(low, Math.Min(high, requested));
            return frames.Select(r => At(r, horizontal, line - Offset(r))).ToArray();
        }

        // Null gap means distribute the available space evenly; a number requests an exact gap.
        internal static bool CanSpace(IReadOnlyList<Rectangle> frames, bool horizontal, int? gap, Size desktop)
        {
            if (frames.Count < (gap.HasValue ? 2 : 3) || gap.GetValueOrDefault() < 0) return false;
            long pixels = frames.Sum(r => (long)Length(r, horizontal)) + (long)gap.GetValueOrDefault() * (frames.Count - 1);
            return pixels <= (horizontal ? desktop.Width : desktop.Height);
        }

        internal static Rectangle[] Space(IReadOnlyList<Rectangle> frames, bool horizontal, int? gap, Size desktop)
        {
            var result = frames.ToArray();
            if (!CanSpace(frames, horizontal, gap, desktop)) return result;

            int limit = horizontal ? desktop.Width : desktop.Height;
            int length = frames.Sum(r => Length(r, horizontal));
            var order = Enumerable.Range(0, frames.Count).OrderBy(i => Start(frames[i], horizontal)).ToArray();
            int first = Start(frames[order[0]], horizontal);
            int last = frames.Max(r => Start(r, horizontal) + Length(r, horizontal));
            int free = gap.HasValue ? gap.Value * (frames.Count - 1) : Math.Max(0, last - first - length);
            // If the old row overlaps, use the smallest non-overlapping row that fits instead of a negative gap.
            int at = Math.Max(0, Math.Min(limit - length - free, first));
            for (int i = 0; i < order.Length; i++)
            {
                int index = order[i];
                // Accumulated fraction ensures every gap is equal to within one pixel and the last edge fits.
                result[index] = At(frames[index], horizontal, at + (int)((long)free * i / (order.Length - 1)));
                at += Length(frames[index], horizontal);
            }
            return result;
        }

        private static int Length(Rectangle r, bool horizontal) => horizontal ? r.Width : r.Height;
        private static int Start(Rectangle r, bool horizontal) => horizontal ? r.X : r.Y;
        private static Rectangle At(Rectangle r, bool horizontal, int position) =>
            horizontal ? new Rectangle(position, r.Y, r.Width, r.Height) : new Rectangle(r.X, position, r.Width, r.Height);
    }
}
