using System;
using System.Collections.Generic;
using System.Drawing;

namespace NoCap.Capture
{
    /// <summary>
    /// Finds the parts of a picture that UI Automation can't see: inside a remote-access window (Remote Desktop,
    /// ScreenConnect, GoToAssist and the like) the whole remote screen is one picture, so its windows, dialogs, panels,
    /// list boxes, buttons and taskbar are found from the picture itself. A part is a box with a straight edge along
    /// most of each of its four sides (a border, or a fill against what is around it). The view is often scaled and
    /// compressed, so edges are allowed to blur over two pixels and to break here and there.
    /// Built once for a block of pixels (the frozen picture of the remote view); <see cref="At"/> is then quick enough
    /// for every pointer move.
    /// </summary>
    internal sealed class PictureParts
    {
        /// <summary>How different two neighbouring pixels must be to make an edge (sum of the red, green and blue differences).</summary>
        public const int Tolerance = 30;
        /// <summary>How much of each side must be edge (after the corners, which may be rounded) for a box to count.</summary>
        public const double SideCover = 0.88;
        /// <summary>The smallest part offered (each way).</summary>
        public const int MinSide = 10;
        /// <summary>Lines looked at in each direction from the pointer.</summary>
        public const int Candidates = 48;
        /// <summary>Two boxes whose sides are all this close are one part (a border's inner and outer edge, a shadow).</summary>
        public const int Merge = 4;
        /// <summary>A line must run at least this far each way across the pointer's row or column to be looked at.</summary>
        private const int Probe = 9;
        /// <summary>Of a line two or three pixels thick, the one most complete this far each way is checked.</summary>
        private const int Wide = 400;

        private readonly int _w, _h;
        // _hp[y * (w + 1) + x]: how many of the first x pixels of boundary row y (between pixel rows y-1 and y) are edge.
        // _vp[x * (h + 1) + y]: the same down boundary column x. Rows 0 and h, columns 0 and w (the block's own edges) count fully.
        private readonly ushort[] _hp, _vp;

        public int Width => _w;
        public int Height => _h;

        private PictureParts(int w, int h, ushort[] hp, ushort[] vp) { _w = w; _h = h; _hp = hp; _vp = vp; }

        /// <summary>The edge maps of a block of BGRA pixels (row after row, <paramref name="stride"/> ints apart).</summary>
        public static PictureParts From(int[] px, int w, int h, int stride = -1)
        {
            if (stride < 0) stride = w;
            if (px == null || w < MinSide || h < MinSide || w > 65000 || h > 65000) return null;
            var hp = new ushort[(h + 1) * (w + 1)];
            var vp = new ushort[(w + 1) * (h + 1)];
            // boundary rows: edge where the pixel above and the one below differ, or where the pixels one further apart
            // do (an edge blurred over two pixels by scaling halves each step)
            for (int x = 0; x < w; x++) { hp[x + 1] = (ushort)(x + 1); hp[h * (w + 1) + x + 1] = (ushort)(x + 1); }
            for (int y = 1; y < h; y++)
            {
                int row = y * (w + 1), a = (y - 1) * stride, b = y * stride, c = y + 1 < h ? (y + 1) * stride : -1;
                int count = 0;
                for (int x = 0; x < w; x++)
                {
                    if (Diff(px[a + x], px[b + x]) > Tolerance || (c >= 0 && Diff(px[a + x], px[c + x]) > Tolerance)) count++;
                    hp[row + x + 1] = (ushort)count;
                }
            }
            for (int y = 0; y < h; y++) { vp[y + 1] = (ushort)(y + 1); vp[w * (h + 1) + y + 1] = (ushort)(y + 1); }
            var counts = new int[w + 1];
            for (int y = 0; y < h; y++)
            {
                int r = y * stride;
                for (int x = 1; x < w; x++)
                {
                    int left = px[r + x - 1];
                    if (Diff(left, px[r + x]) > Tolerance || (x + 1 < w && Diff(left, px[r + x + 1]) > Tolerance)) counts[x]++;
                    vp[x * (h + 1) + y + 1] = (ushort)counts[x];
                }
            }
            return new PictureParts(w, h, hp, vp);
        }

        /// <summary>The edge maps of part of the picker's frozen picture.</summary>
        public static unsafe PictureParts From(DibSurface surface, Rectangle area)
        {
            if (surface == null) return null;
            area.Intersect(new Rectangle(0, 0, surface.Width, surface.Height));
            if (area.Width < MinSide || area.Height < MinSide) return null;
            var px = new int[area.Width * area.Height];
            for (int y = 0; y < area.Height; y++)
            {
                int* row = (int*)((byte*)surface.Bits + (long)(area.Y + y) * surface.Stride) + area.X;
                System.Runtime.InteropServices.Marshal.Copy((IntPtr)row, px, y * area.Width, area.Width);
            }
            return From(px, area.Width, area.Height);
        }

        /// <summary>The same for a bitmap (the self-test draws its remote desktop into one).</summary>
        public static PictureParts From(Bitmap image)
        {
            if (image == null) return null;
            var px = new int[image.Width * image.Height];
            var data = image.LockBits(new Rectangle(0, 0, image.Width, image.Height), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            try
            {
                for (int y = 0; y < image.Height; y++)
                    System.Runtime.InteropServices.Marshal.Copy(data.Scan0 + y * data.Stride, px, y * image.Width, image.Width);
            }
            finally { image.UnlockBits(data); }
            return From(px, image.Width, image.Height);
        }

        private static int Diff(int p, int q) =>
            Math.Abs(((p >> 16) & 0xFF) - ((q >> 16) & 0xFF)) + Math.Abs(((p >> 8) & 0xFF) - ((q >> 8) & 0xFF)) + Math.Abs((p & 0xFF) - (q & 0xFF));

        /// <summary>Edge pixels on boundary row y from x0 up to (not including) x1.</summary>
        private int RowCover(int y, int x0, int x1)
        {
            x0 = Math.Max(0, x0); x1 = Math.Min(_w, x1);
            if (x1 <= x0) return 0;
            int row = y * (_w + 1);
            return _hp[row + x1] - _hp[row + x0];
        }

        private int ColCover(int x, int y0, int y1)
        {
            y0 = Math.Max(0, y0); y1 = Math.Min(_h, y1);
            if (y1 <= y0) return 0;
            int col = x * (_h + 1);
            return _vp[col + y1] - _vp[col + y0];
        }

        /// <summary>
        /// Each end of a side must be edge too, so a box can't run past a real corner into the next part (a window's side
        /// carried on by a line in the taskbar below it).
        /// </summary>
        private const double EndCover = 0.75;
        private static int EndPart(int len) => Math.Max(1, Math.Min(40, len / 4));

        /// <summary>Whether boundary row y is edge along most of x0..x1, leaving out the corners.</summary>
        private bool RowLine(int y, int x0, int x1)
        {
            int len = x1 - x0, cut = Math.Min(8, len / 6);
            int a = x0 + cut, b = x1 - cut, end = EndPart(b - a);
            return b > a && RowCover(y, a, b) >= SideCover * (b - a)
                && RowCover(y, a, a + end) >= EndCover * end && RowCover(y, b - end, b) >= EndCover * end;
        }

        private bool ColLine(int x, int y0, int y1)
        {
            int len = y1 - y0, cut = Math.Min(8, len / 6);
            int a = y0 + cut, b = y1 - cut, end = EndPart(b - a);
            return b > a && ColCover(x, a, b) >= SideCover * (b - a)
                && ColCover(x, a, a + end) >= EndCover * end && ColCover(x, b - end, b) >= EndCover * end;
        }

        /// <summary>
        /// The parts holding the point, outermost first, each inside the one before. The block itself is left out.
        /// Empty when the point is outside the block or nothing is outlined there.
        /// </summary>
        public List<Rectangle> At(Point p)
        {
            var found = new List<Rectangle>();
            if (p.X < 0 || p.Y < 0 || p.X >= _w || p.Y >= _h) return found;
            // lines crossing the pointer's column above and below it, and its row left and right of it
            var tops = new List<int>(); var bottoms = new List<int>(); var lefts = new List<int>(); var rights = new List<int>();
            int need = Probe * 2 - 1;
            var topOut = new List<int>(); var bottomOut = new List<int>(); var leftOut = new List<int>(); var rightOut = new List<int>();
            Func<int, int> across = y => RowCover(y, p.X - Probe, p.X + Probe), down = x => ColCover(x, p.Y - Probe, p.Y + Probe);
            Func<int, int> acrossWide = y => RowCover(y, p.X - Wide, p.X + Wide), downWide = x => ColCover(x, p.Y - Wide, p.Y + Wide);
            Lines(tops, topOut, p.Y, -1, 0, across, acrossWide, need);
            Lines(bottoms, bottomOut, p.Y + 1, 1, _h, across, acrossWide, need);
            Lines(lefts, leftOut, p.X, -1, 0, down, downWide, need);
            Lines(rights, rightOut, p.X + 1, 1, _w, down, downWide, need);
            // the block's own edges are always lines (a maximized window, the remote taskbar)
            if (!topOut.Contains(0)) { tops.Add(0); topOut.Add(0); }
            if (!bottomOut.Contains(_h)) { bottoms.Add(_h); bottomOut.Add(_h); }
            if (!leftOut.Contains(0)) { lefts.Add(0); leftOut.Add(0); }
            if (!rightOut.Contains(_w)) { rights.Add(_w); rightOut.Add(_w); }
            if (tops.Count == 0 || bottoms.Count == 0 || lefts.Count == 0 || rights.Count == 0) return found;

            var boxes = new List<(Rectangle Box, double Score)>();
            int nt = tops.Count, nb = bottoms.Count;
            // a side's check depends only on its line and the two lines it runs between: remember each answer (0: not asked)
            var leftOk = new sbyte[lefts.Count * nt * nb];
            var rightOk = new sbyte[rights.Count * nt * nb];
            bool Side(sbyte[] memo, int xi, int x, int ti, int bi)
            {
                int k = (xi * nt + ti) * nb + bi;
                if (memo[k] == 0) memo[k] = (sbyte)(ColLine(x, tops[ti], bottoms[bi]) ? 1 : -1);
                return memo[k] > 0;
            }
            // how far each line runs, unbroken, from the pointer's row or column: a side can't be longer than its line
            var topRun = Runs(tops, true, p.X); var bottomRun = Runs(bottoms, true, p.X);
            var leftRun = Runs(lefts, false, p.Y); var rightRun = Runs(rights, false, p.Y);
            var okTops = new List<int>(); var okBottoms = new List<int>();
            for (int li = 0; li < lefts.Count; li++)
                for (int ri = 0; ri < rights.Count; ri++)
                {
                    int l = lefts[li], r = rights[ri];
                    if (r - l < MinSide) continue;
                    okTops.Clear(); okBottoms.Clear();
                    int cut = Math.Min(8, (r - l) / 6), from = l + cut, to = r - cut;
                    for (int ti = 0; ti < nt; ti++) if (topRun[ti].X <= from && topRun[ti].Y >= to && RowLine(tops[ti], l, r)) okTops.Add(ti);
                    if (okTops.Count == 0) continue;
                    for (int bi = 0; bi < nb; bi++) if (bottomRun[bi].X <= from && bottomRun[bi].Y >= to && RowLine(bottoms[bi], l, r)) okBottoms.Add(bi);
                    foreach (int ti in okTops)
                        foreach (int bi in okBottoms)
                        {
                            int t = tops[ti], b = bottoms[bi];
                            if (b - t < MinSide) continue;
                            int vcut = Math.Min(8, (b - t) / 6);
                            if (leftRun[li].X > t + vcut || leftRun[li].Y < b - vcut || rightRun[ri].X > t + vcut || rightRun[ri].Y < b - vcut) continue;
                            if (!Side(leftOk, li, l, ti, bi) || !Side(rightOk, ri, r, ti, bi)) continue;
                            if (!Unbroken(Rectangle.FromLTRB(l, t, r, b))) continue;
                            // how complete its four sides are, to choose between near-equal boxes (a border or its shadow)
                            double score = (RowCover(t, l, r) + RowCover(b, l, r) + ColCover(l, t, b) + ColCover(r, t, b)) / (2.0 * (r - l + b - t));
                            boxes.Add((Rectangle.FromLTRB(leftOut[li], topOut[ti], rightOut[ri], bottomOut[bi]), score));
                        }
                }
            if (boxes.Count == 0) return found;

            // nest them: biggest first, each one inside the last one kept. Near-equal boxes (a border and its shadow, a
            // second edge) are one part.
            boxes.Sort((a, b) => ((long)b.Box.Width * b.Box.Height).CompareTo((long)a.Box.Width * a.Box.Height));
            var whole = new Rectangle(0, 0, _w, _h);
            var scores = new List<double>();
            foreach (var (box, score) in boxes)
            {
                var outer = found.Count > 0 ? found[found.Count - 1] : whole;
                if (!Inside(box, outer)) continue;
                if (Near(box, outer, Merge) || MinorSlice(box, outer))
                {
                    if (found.Count == 0) continue;
                    // the inner of two boxes a few pixels apart, unless the outer is clearly better drawn: a shadow or a
                    // second edge lies outside a border, never inside it
                    double outerScore = scores[scores.Count - 1];
                    bool shadow = MaxGap(box, outer) <= ShadowReach && score >= outerScore - 0.02;
                    if (!shadow && score <= outerScore + 0.02) continue;
                    var parent = found.Count > 1 ? found[found.Count - 2] : whole;
                    if (Near(box, parent, Merge) || MinorSlice(box, parent)) continue;
                    found[found.Count - 1] = box; scores[scores.Count - 1] = score;
                    continue;
                }
                found.Add(box); scores.Add(score);
            }
            return found;
        }

        /// <summary>
        /// No side has a gap of <see cref="GapRun"/> pixels or more: a row of buttons has one line along its top and
        /// bottom, broken only between the buttons, and must not count as one part.
        /// </summary>
        private bool Unbroken(Rectangle box)
        {
            return RowUnbroken(box.Top, box.Left, box.Right) && RowUnbroken(box.Bottom, box.Left, box.Right)
                && ColUnbroken(box.Left, box.Top, box.Bottom) && ColUnbroken(box.Right, box.Top, box.Bottom);
        }

        /// <summary>
        /// For each line (a boundary row when <paramref name="rows"/>, else a column): where it starts and ends (X, Y),
        /// walking out from <paramref name="at"/> until a gap of <see cref="GapRun"/> pixels. The block's edges run fully.
        /// </summary>
        private Point[] Runs(List<int> lines, bool rows, int at)
        {
            var runs = new Point[lines.Count];
            int len = rows ? _w : _h;
            for (int i = 0; i < lines.Count; i++)
            {
                int line = lines[i];
                Func<int, int, int> cover = rows ? (Func<int, int, int>)((a, b) => RowCover(line, a, b)) : (a, b) => ColCover(line, a, b);
                int lo = at, hi = at;
                while (lo > 0 && cover(Math.Max(0, lo - GapRun), lo) > 0) lo -= GapRun - 1;
                while (hi < len && cover(hi, Math.Min(len, hi + GapRun)) > 0) hi += GapRun - 1;
                runs[i] = new Point(Math.Max(0, lo - GapRun), Math.Min(len, hi + GapRun));
            }
            return runs;
        }

        /// <summary>A side's gaps: any run this long without an edge pixel breaks it.</summary>
        public const int GapRun = 5;

        private bool RowUnbroken(int y, int x0, int x1)
        {
            int cut = Math.Min(8, (x1 - x0) / 6);
            for (int x = x0 + cut; x + GapRun <= x1 - cut; x += GapRun - 1) if (RowCover(y, x, x + GapRun) == 0) return false;
            return true;
        }

        private bool ColUnbroken(int x, int y0, int y1)
        {
            int cut = Math.Min(8, (y1 - y0) / 6);
            for (int y = y0 + cut; y + GapRun <= y1 - cut; y += GapRun - 1) if (ColCover(x, y, y + GapRun) == 0) return false;
            return true;
        }

        /// <summary>
        /// Lines from <paramref name="from"/> towards <paramref name="end"/> (inclusive), nearest first, up to
        /// <see cref="Candidates"/>. Neighbouring lines (a blurred edge, a border's two sides) are one: it is checked along
        /// the line that is most complete around the pointer, and the part reaches out to the far one (<paramref name="outer"/>).
        /// </summary>
        private static void Lines(List<int> list, List<int> outer, int from, int step, int end, Func<int, int> cover, Func<int, int> wide, int need)
        {
            int first = -1, best = -1, bestCover = -1, far = -1, last = int.MinValue / 2;
            for (int i = from; step < 0 ? i >= end : i <= end; i += step)
            {
                int c = cover(i);
                if (c < need) continue;
                if (Math.Abs(i - last) > 1)
                {
                    if (first >= 0) { list.Add(best); outer.Add(far); }
                    if (list.Count == Candidates) return;
                    first = best = far = i; bestCover = wide(i);
                }
                else
                {
                    int cw = wide(i);
                    if (cw > bestCover) { best = i; bestCover = cw; }
                    // a border is a pixel or two (three when scaled); a longer run is a shadow or a gradient: the part stops at the border
                    if (Math.Abs(i - first) <= 2) far = i;
                }
                last = i;
            }
            if (first >= 0) { list.Add(best); outer.Add(far); }
        }

        /// <summary>
        /// A box that shares three sides with the part around it is a slice of it (a title bar, a window's content under
        /// it): worth a level only when the fourth side is well away, not a second edge, a shadow or a status line.
        /// </summary>
        internal static bool MinorSlice(Rectangle box, Rectangle outer)
        {
            bool l = Math.Abs(box.Left - outer.Left) <= Merge, t = Math.Abs(box.Top - outer.Top) <= Merge;
            bool r = Math.Abs(box.Right - outer.Right) <= Merge, b = Math.Abs(box.Bottom - outer.Bottom) <= Merge;
            int shared = (l ? 1 : 0) + (t ? 1 : 0) + (r ? 1 : 0) + (b ? 1 : 0);
            if (shared < 3) return false;
            int moved, size;
            if (!l || !r) { moved = !l ? box.Left - outer.Left : outer.Right - box.Right; size = outer.Width; }
            else { moved = !t ? box.Top - outer.Top : outer.Bottom - box.Bottom; size = outer.Height; }
            return moved < Math.Max(24, size * 0.12);
        }

        /// <summary>How far a shadow or a second edge may lie outside a part's border.</summary>
        public const int ShadowReach = 8;

        private static int MaxGap(Rectangle a, Rectangle b) =>
            Math.Max(Math.Max(Math.Abs(a.Left - b.Left), Math.Abs(a.Top - b.Top)), Math.Max(Math.Abs(a.Right - b.Right), Math.Abs(a.Bottom - b.Bottom)));

        internal static bool Near(Rectangle a, Rectangle b, int slack) =>
            Math.Abs(a.Left - b.Left) <= slack && Math.Abs(a.Top - b.Top) <= slack && Math.Abs(a.Right - b.Right) <= slack && Math.Abs(a.Bottom - b.Bottom) <= slack;

        private static bool Inside(Rectangle inner, Rectangle outer, int slack = 1) =>
            inner.Left >= outer.Left - slack && inner.Top >= outer.Top - slack && inner.Right <= outer.Right + slack && inner.Bottom <= outer.Bottom + slack;
    }
}
