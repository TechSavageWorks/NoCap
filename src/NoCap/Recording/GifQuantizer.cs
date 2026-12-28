using System;
using System.Collections.Generic;
using System.Linq;

namespace NoCap.Recording
{
    /// <summary>
    /// Palette building for GIF: the exact colours when there are few enough, otherwise an octree reduced from the
    /// deepest level up, merging the least-used branches first. Colours are 0xRRGGBB (alpha ignored).
    /// </summary>
    internal static class GifQuantizer
    {
        /// <summary>The distinct colours of <paramref name="pixels"/> (where <paramref name="use"/> allows), or null when there are more than <paramref name="max"/>.</summary>
        public static uint[] ExactColors(uint[] pixels, int count, int max, Func<int, bool> use = null)
        {
            var set = new HashSet<uint>();
            for (int i = 0; i < count; i++)
            {
                if (use != null && !use(i)) continue;
                if (set.Add(pixels[i] & 0xFFFFFF) && set.Count > max) return null;
            }
            var list = set.ToArray();
            Array.Sort(list);
            return list;
        }

        /// <summary>A palette of at most <paramref name="max"/> colours: exact when possible, otherwise an octree.</summary>
        public static uint[] BuildPalette(uint[] pixels, int count, int max, Func<int, bool> use = null)
        {
            var exact = ExactColors(pixels, count, max, use);
            if (exact != null) return exact;
            var tree = new Octree();
            // subsample very large areas; the palette only needs representative colours
            int step = Math.Max(1, count / 250_000);
            for (int i = 0; i < count; i += step)
                if (use == null || use(i)) tree.Add(pixels[i] & 0xFFFFFF);
            return tree.Palette(max);
        }

        /// <summary>One palette for a whole animation from a sample of every frame (for the global-palette option).</summary>
        public static uint[] BuildGlobalPalette(IEnumerable<uint[]> frames, int max = 255)
        {
            var exact = new HashSet<uint>();
            bool overflow = false;
            var tree = new Octree();
            foreach (var f in frames)
            {
                int step = Math.Max(1, f.Length / 60_000);
                for (int i = 0; i < f.Length; i += step)
                {
                    uint c = f[i] & 0xFFFFFF;
                    tree.Add(c);
                    if (!overflow && exact.Add(c) && exact.Count > max) overflow = true;
                }
                if (!overflow && step > 1)
                {
                    // the sample may have missed colours: check the whole frame
                    foreach (uint p in f) if (exact.Add(p & 0xFFFFFF) && exact.Count > max) { overflow = true; break; }
                }
            }
            if (!overflow) { var list = exact.ToArray(); Array.Sort(list); return list; }
            return tree.Palette(max);
        }

        private sealed class Node
        {
            public long R, G, B;
            public int Count;
            public Node[] Children;
            public bool IsLeaf;
            public int ChildSum;
        }

        private sealed class Octree
        {
            private readonly Node _root = new Node();
            private readonly List<Node>[] _levels = Enumerable.Range(0, 8).Select(_ => new List<Node>()).ToArray();
            private int _leaves;

            public Octree() { _levels[0].Add(_root); }

            public void Add(uint c)
            {
                int r = (int)(c >> 16) & 255, g = (int)(c >> 8) & 255, b = (int)c & 255;
                var node = _root;
                for (int level = 0; level < 8 && !node.IsLeaf; level++)
                {
                    int shift = 7 - level;
                    int i = (((r >> shift) & 1) << 2) | (((g >> shift) & 1) << 1) | ((b >> shift) & 1);
                    if (node.Children == null) node.Children = new Node[8];
                    var child = node.Children[i];
                    if (child == null)
                    {
                        child = node.Children[i] = new Node();
                        if (level + 1 == 8) { child.IsLeaf = true; _leaves++; }
                        else _levels[level + 1].Add(child);
                    }
                    node = child;
                }
                node.R += r; node.G += g; node.B += b; node.Count++;
            }

            public uint[] Palette(int max)
            {
                for (int level = 7; level >= 0 && _leaves > max; level--)
                {
                    var list = _levels[level];
                    foreach (var n in list) n.ChildSum = n.Children?.Where(c => c != null).Sum(c => c.Count) ?? 0;
                    foreach (var n in list.OrderBy(n => n.ChildSum))
                    {
                        if (_leaves <= max) break;
                        if (n.IsLeaf || n.Children == null) continue;
                        int merged = 0;
                        foreach (var c in n.Children)
                        {
                            if (c == null) continue;
                            n.R += c.R; n.G += c.G; n.B += c.B; n.Count += c.Count;
                            merged++;
                        }
                        n.Children = null;
                        n.IsLeaf = true;
                        _leaves -= merged - 1;
                    }
                }
                var colours = new List<uint>();
                Collect(_root, colours);
                return colours.Distinct().Take(max).ToArray();
            }

            private static void Collect(Node n, List<uint> into)
            {
                if (n.IsLeaf)
                {
                    if (n.Count > 0) into.Add((uint)((n.R / n.Count) << 16 | (n.G / n.Count) << 8 | (n.B / n.Count)));
                    return;
                }
                if (n.Children == null) return;
                foreach (var c in n.Children) if (c != null) Collect(c, into);
            }
        }
    }

    /// <summary>Maps colours to the nearest palette entry (weighted RGB distance) with a cache.</summary>
    internal sealed class PaletteMapper
    {
        private readonly int[] _r, _g, _b;
        private readonly Dictionary<uint, byte> _cache = new Dictionary<uint, byte>();
        public uint[] Palette { get; }

        public PaletteMapper(uint[] palette)
        {
            if (palette == null || palette.Length == 0 || palette.Length > 256) throw new ArgumentException("A palette needs 1 to 256 colours.");
            Palette = palette;
            _r = palette.Select(c => (int)(c >> 16) & 255).ToArray();
            _g = palette.Select(c => (int)(c >> 8) & 255).ToArray();
            _b = palette.Select(c => (int)c & 255).ToArray();
            for (int i = palette.Length - 1; i >= 0; i--) _cache[palette[i] & 0xFFFFFF] = (byte)i; // exact colours map to themselves
        }

        public byte Map(int r, int g, int b)
        {
            uint key = (uint)(r << 16 | g << 8 | b);
            if (_cache.TryGetValue(key, out byte hit)) return hit;
            int best = 0, bestD = int.MaxValue;
            for (int i = 0; i < _r.Length; i++)
            {
                int dr = r - _r[i], dg = g - _g[i], db = b - _b[i];
                int d = 2 * dr * dr + 4 * dg * dg + 3 * db * db;
                if (d < bestD) { bestD = d; best = i; if (d == 0) break; }
            }
            if (_cache.Count > 1 << 18) _cache.Clear();
            _cache[key] = (byte)best;
            return (byte)best;
        }

        public byte Map(uint c) => Map((int)(c >> 16) & 255, (int)(c >> 8) & 255, (int)c & 255);
    }
}
