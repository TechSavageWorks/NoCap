using System;
using System.Drawing;
using System.Drawing.Imaging;

namespace NoCap.Capture
{
    /// <summary>
    /// Finds a single item by looking at the picture, for apps that draw their own controls and tell UI Automation
    /// nothing useful: the tight box around the distinct shape under the pointer (an icon with its label, a drawn
    /// button) on a flat background. Works on the picker's frozen picture, which is what the user sees.
    /// </summary>
    internal static class VisualBlob
    {
        /// <summary>How far from the pointer to look (pixels each way): an item must fit in this square, with a margin.</summary>
        public const int Reach = 120;
        /// <summary>Gaps up to this wide still join two parts (an icon and the label under it).</summary>
        public const int Gap = 4;
        /// <summary>How different from the background a pixel must be to count (sum of the red, green and blue differences).</summary>
        public const int Tolerance = 48;
        /// <summary>The pointer may be this far from the shape (a thin line, a gap inside a letter).</summary>
        public const int SeedRadius = 2;

        /// <summary>The detected item's box in the surface's coordinates, or empty. The search stays inside <paramref name="clip"/>.</summary>
        public static unsafe Rectangle Find(DibSurface surface, Point p, Rectangle clip)
        {
            if (surface == null) return Rectangle.Empty;
            var area = SearchArea(p, clip, surface.Width, surface.Height);
            if (area.IsEmpty) return Rectangle.Empty;
            var px = new int[area.Width * area.Height];
            for (int y = 0; y < area.Height; y++)
            {
                int* row = (int*)((byte*)surface.Bits + (long)(area.Y + y) * surface.Stride) + area.X;
                for (int x = 0; x < area.Width; x++) px[y * area.Width + x] = row[x];
            }
            return Offset(FindIn(px, area.Width, area.Height, new Point(p.X - area.X, p.Y - area.Y)), area.Location);
        }

        /// <summary>The same for a bitmap (the self-test draws its cases into one).</summary>
        public static Rectangle Find(Bitmap image, Point p, Rectangle clip)
        {
            if (image == null) return Rectangle.Empty;
            var area = SearchArea(p, clip, image.Width, image.Height);
            if (area.IsEmpty) return Rectangle.Empty;
            var px = new int[area.Width * area.Height];
            var data = image.LockBits(area, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                for (int y = 0; y < area.Height; y++)
                    System.Runtime.InteropServices.Marshal.Copy(data.Scan0 + y * data.Stride, px, y * area.Width, area.Width);
            }
            finally { image.UnlockBits(data); }
            return Offset(FindIn(px, area.Width, area.Height, new Point(p.X - area.X, p.Y - area.Y)), area.Location);
        }

        private static Rectangle SearchArea(Point p, Rectangle clip, int width, int height)
        {
            var area = new Rectangle(p.X - Reach, p.Y - Reach, Reach * 2 + 1, Reach * 2 + 1);
            area.Intersect(clip);
            area.Intersect(new Rectangle(0, 0, width, height));
            return area.Width < 8 || area.Height < 8 || !area.Contains(p) ? Rectangle.Empty : area;
        }

        private static Rectangle Offset(Rectangle r, Point by) => r.IsEmpty ? r : new Rectangle(r.X + by.X, r.Y + by.Y, r.Width, r.Height);

        /// <summary>
        /// The core, on a block of BGRA pixels: the background is the colour most of the block's edge shares; the shape
        /// is the connected run of other pixels holding the point, with gaps up to <see cref="Gap"/> bridged. Empty when
        /// the point is on the background, the background isn't flat, or the shape runs out of the block (too big to be
        /// one item).
        /// </summary>
        internal static Rectangle FindIn(int[] px, int w, int h, Point p)
        {
            if (px == null || w < 8 || h < 8 || p.X < 0 || p.Y < 0 || p.X >= w || p.Y >= h) return Rectangle.Empty;

            // background: the most common colour along the edge (4 bits a channel), averaged exactly
            var counts = new int[4096];
            int edge = 0;
            void Count(int c) { counts[((c >> 12) & 0xF00) | ((c >> 8) & 0xF0) | ((c >> 4) & 0xF)]++; edge++; }
            for (int x = 0; x < w; x++) { Count(px[x]); Count(px[(h - 1) * w + x]); }
            for (int y = 1; y < h - 1; y++) { Count(px[y * w]); Count(px[y * w + w - 1]); }
            int mode = 0;
            for (int i = 1; i < counts.Length; i++) if (counts[i] > counts[mode]) mode = i;
            if (counts[mode] * 10 < edge * 4) return Rectangle.Empty;   // no colour holds 40% of the edge: not a flat background
            long sr = 0, sg = 0, sb = 0; int n = 0;
            void Add(int c)
            {
                if ((((c >> 12) & 0xF00) | ((c >> 8) & 0xF0) | ((c >> 4) & 0xF)) != mode) return;
                sr += (c >> 16) & 0xFF; sg += (c >> 8) & 0xFF; sb += c & 0xFF; n++;
            }
            for (int x = 0; x < w; x++) { Add(px[x]); Add(px[(h - 1) * w + x]); }
            for (int y = 1; y < h - 1; y++) { Add(px[y * w]); Add(px[y * w + w - 1]); }
            int br = (int)(sr / n), bgc = (int)(sg / n), bb = (int)(sb / n);

            // the shape's pixels
            var fg = new bool[w * h];
            int fgCount = 0;
            for (int i = 0; i < fg.Length; i++)
            {
                int c = px[i];
                int d = Math.Abs(((c >> 16) & 0xFF) - br) + Math.Abs(((c >> 8) & 0xFF) - bgc) + Math.Abs((c & 0xFF) - bb);
                if (d > Tolerance) { fg[i] = true; fgCount++; }
            }
            if (fgCount * 10 > fg.Length * 6) return Rectangle.Empty;   // mostly not background: a picture, not items on a plain ground

            // start on the shape at (or right next to) the point
            int seed = -1;
            for (int r = 0; r <= SeedRadius && seed < 0; r++)
                for (int dy = -r; dy <= r && seed < 0; dy++)
                    for (int dx = -r; dx <= r; dx++)
                    {
                        int x = p.X + dx, y = p.Y + dy;
                        if (x < 0 || y < 0 || x >= w || y >= h || !fg[y * w + x]) continue;
                        seed = y * w + x; break;
                    }
            if (seed < 0) return Rectangle.Empty;   // the point is on the background

            // grow every shape pixel by Gap (a box, done in two passes), so nearby parts touch
            var rows = new bool[w * h];
            for (int y = 0; y < h; y++)
            {
                int start = y * w;
                // a shape pixel within Gap to the left, or one within Gap to the right
                int last = int.MinValue / 2;
                for (int x = 0; x < w; x++) { if (fg[start + x]) last = x; if (x - last <= Gap) rows[start + x] = true; }
                last = int.MaxValue / 2;
                for (int x = w - 1; x >= 0; x--) { if (fg[start + x]) last = x; if (last - x <= Gap) rows[start + x] = true; }
            }
            var grown = new bool[w * h];
            for (int x = 0; x < w; x++)
            {
                int last = int.MinValue / 2;
                for (int y = 0; y < h; y++) { if (rows[y * w + x]) last = y; if (y - last <= Gap) grown[y * w + x] = true; }
                last = int.MaxValue / 2;
                for (int y = h - 1; y >= 0; y--) { if (rows[y * w + x]) last = y; if (last - y <= Gap) grown[y * w + x] = true; }
            }

            // the connected part holding the seed; it must not reach the block's edge
            var seen = new bool[w * h];
            var queue = new int[w * h];
            int head = 0, tail = 0;
            queue[tail++] = seed; seen[seed] = true;
            int minX = w, minY = h, maxX = -1, maxY = -1;
            while (head < tail)
            {
                int i = queue[head++];
                int x = i % w, y = i / w;
                if (x == 0 || y == 0 || x == w - 1 || y == h - 1) return Rectangle.Empty;   // runs out of the block: too big for one item
                if (fg[i])
                {
                    if (x < minX) minX = x; if (x > maxX) maxX = x;
                    if (y < minY) minY = y; if (y > maxY) maxY = y;
                }
                int a;
                a = i - 1; if (grown[a] && !seen[a]) { seen[a] = true; queue[tail++] = a; }
                a = i + 1; if (grown[a] && !seen[a]) { seen[a] = true; queue[tail++] = a; }
                a = i - w; if (grown[a] && !seen[a]) { seen[a] = true; queue[tail++] = a; }
                a = i + w; if (grown[a] && !seen[a]) { seen[a] = true; queue[tail++] = a; }
            }
            if (maxX < 0) return Rectangle.Empty;
            var box = Rectangle.FromLTRB(minX, minY, maxX + 1, maxY + 1);
            if (box.Width < 4 || box.Height < 4) return Rectangle.Empty;   // a speck
            return box;
        }
    }
}
