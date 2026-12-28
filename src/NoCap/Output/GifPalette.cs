using System;
using System.Collections.Generic;
using System.Linq;

namespace NoCap.Output
{
    /// <summary>
    /// Builds a 256-colour palette for a GIF. Images with 256 colours or fewer (most UI screenshots after
    /// markup are close) keep their exact colours; others use median cut over a 15-bit histogram with each
    /// palette entry the average of the real colours in its box. Pixels with alpha below 128 use one
    /// transparent entry.
    /// </summary>
    internal static class GifPalette
    {
        public static void Quantize(int[] argb, out int[] palette, out byte[] indices)
        {
            int n = argb.Length;
            bool anyTransparent = false;
            for (int i = 0; i < n; i++) if (((uint)argb[i] >> 24) < 128) { anyTransparent = true; break; }
            int limit = anyTransparent ? 255 : 256;

            var exact = new Dictionary<int, int>();
            bool fits = true;
            for (int i = 0; i < n && fits; i++)
            {
                if (((uint)argb[i] >> 24) < 128) continue;
                int c = argb[i] & 0xFFFFFF;
                if (exact.TryGetValue(c, out int k)) exact[c] = k + 1;
                else if (exact.Count < limit) exact[c] = 1;
                else fits = false;
            }

            var colours = new List<int>();
            if (fits) colours.AddRange(exact.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key).Select(kv => kv.Key));
            else colours.AddRange(MedianCut(argb, limit));
            if (colours.Count == 0) colours.Add(0);

            palette = new int[colours.Count + (anyTransparent ? 1 : 0)];
            for (int i = 0; i < colours.Count; i++) palette[i] = unchecked((int)0xFF000000) | colours[i];
            int transparentIndex = anyTransparent ? colours.Count : -1;

            var cache = new Dictionary<int, byte>();
            if (fits) for (int i = 0; i < colours.Count; i++) cache[colours[i]] = (byte)i;
            indices = new byte[n];
            for (int i = 0; i < n; i++)
            {
                if (((uint)argb[i] >> 24) < 128) { indices[i] = (byte)transparentIndex; continue; }
                int c = argb[i] & 0xFFFFFF;
                if (!cache.TryGetValue(c, out byte idx))
                {
                    idx = (byte)Nearest(colours, c);
                    cache[c] = idx;
                }
                indices[i] = idx;
            }
        }

        private static int Nearest(List<int> colours, int c)
        {
            int r = (c >> 16) & 0xFF, g = (c >> 8) & 0xFF, b = c & 0xFF;
            int best = 0, bestD = int.MaxValue;
            for (int i = 0; i < colours.Count; i++)
            {
                int p = colours[i];
                int dr = ((p >> 16) & 0xFF) - r, dg = ((p >> 8) & 0xFF) - g, db = (p & 0xFF) - b;
                int d = dr * dr * 3 + dg * dg * 4 + db * db * 2; // rough perceptual weights
                if (d < bestD) { bestD = d; best = i; if (d == 0) break; }
            }
            return best;
        }

        private sealed class Box
        {
            public List<int> Buckets;
            public long Count;
            public int Axis;
            public int Range;
        }

        private static List<int> MedianCut(int[] argb, int target)
        {
            var count = new long[32768];
            var sr = new long[32768]; var sg = new long[32768]; var sb = new long[32768];
            foreach (int p in argb)
            {
                if (((uint)p >> 24) < 128) continue;
                int r = (p >> 16) & 0xFF, g = (p >> 8) & 0xFF, b = p & 0xFF;
                int k = (r >> 3) << 10 | (g >> 3) << 5 | (b >> 3);
                count[k]++; sr[k] += r; sg[k] += g; sb[k] += b;
            }
            var all = new List<int>();
            for (int k = 0; k < 32768; k++) if (count[k] > 0) all.Add(k);
            var boxes = new List<Box> { MakeBox(all, count) };
            while (boxes.Count < target)
            {
                Box pick = null;
                double bestScore = 0;
                foreach (var bx in boxes)
                {
                    if (bx.Buckets.Count < 2) continue;
                    double score = (double)bx.Range * Math.Sqrt(bx.Count);
                    if (score > bestScore) { bestScore = score; pick = bx; }
                }
                if (pick == null) break;
                int axis = pick.Axis;
                pick.Buckets.Sort((a, b) => Channel(a, axis).CompareTo(Channel(b, axis)));
                long half = pick.Count / 2, acc = 0;
                int split = 1;
                for (int i = 0; i < pick.Buckets.Count - 1; i++)
                {
                    acc += count[pick.Buckets[i]];
                    split = i + 1;
                    if (acc >= half) break;
                }
                var left = pick.Buckets.GetRange(0, split);
                var right = pick.Buckets.GetRange(split, pick.Buckets.Count - split);
                boxes.Remove(pick);
                boxes.Add(MakeBox(left, count));
                boxes.Add(MakeBox(right, count));
            }
            var result = new List<int>();
            foreach (var bx in boxes.OrderByDescending(b => b.Count))
            {
                long c = 0, r = 0, g = 0, b = 0;
                foreach (int k in bx.Buckets) { c += count[k]; r += sr[k]; g += sg[k]; b += sb[k]; }
                if (c == 0) continue;
                result.Add((int)((r + c / 2) / c) << 16 | (int)((g + c / 2) / c) << 8 | (int)((b + c / 2) / c));
            }
            return result;
        }

        private static int Channel(int k, int axis) => axis == 0 ? (k >> 10) & 31 : axis == 1 ? (k >> 5) & 31 : k & 31;

        private static Box MakeBox(List<int> buckets, long[] count)
        {
            int[] lo = { 31, 31, 31 }, hi = { 0, 0, 0 };
            long total = 0;
            foreach (int k in buckets)
            {
                total += count[k];
                for (int a = 0; a < 3; a++) { int v = Channel(k, a); if (v < lo[a]) lo[a] = v; if (v > hi[a]) hi[a] = v; }
            }
            int axis = 0, range = -1;
            for (int a = 0; a < 3; a++) { int rg = (hi[a] - lo[a]) * (a == 1 ? 4 : a == 0 ? 3 : 2); if (rg > range) { range = rg; axis = a; } }
            return new Box { Buckets = buckets, Count = total, Axis = axis, Range = Math.Max(0, range) };
        }
    }
}
