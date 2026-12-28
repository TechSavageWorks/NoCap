using System;
using System.Collections.Generic;
using System.IO;

namespace NoCap.Output
{
    /// <summary>
    /// Lossless WebP (VP8L) encoder written from the format specification: subtract-green transform,
    /// LZ77 backward references found with a hash chain, and one group of five length-limited canonical
    /// prefix codes, wrapped in a RIFF/WEBP container. Pixels are 0xAARRGGBB (BGRA bytes in memory).
    /// </summary>
    internal static class WebPLossless
    {
        public const int MaxDimension = 16384;
        private const int NumLengthCodes = 24;
        private const int NumDistanceCodes = 40;
        private const int GreenAlphabet = 256 + NumLengthCodes;
        private const int MaxLength = 4096;
        private const int MinMatch = 3;
        private const int MaxCodeLength = 15;
        private const int MaxCodeLengthCodeLength = 7;
        // distance codes 1..120 are short 2D offsets; any distance d can also be sent as d + 120 (largest code value 2^20)
        private const int MaxDistance = (1 << 20) - 120;
        private const int HashBits = 18;
        private const int MaxChain = 32;

        internal static readonly int[] CodeLengthCodeOrder = { 17, 18, 0, 1, 2, 3, 4, 5, 16, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15 };

        public static byte[] Encode(int width, int height, int[] argb)
        {
            if (width < 1 || height < 1) throw new ArgumentException("The image is empty.");
            if (width > MaxDimension || height > MaxDimension)
                throw new NotSupportedException("WebP images can be at most " + MaxDimension + " pixels wide and high. This one is " + width + " x " + height + ".");
            if (argb == null || argb.Length < width * height) throw new ArgumentException("Pixel buffer is too small.");
            int n = width * height;

            bool hasAlpha = false;
            var px = new int[n];
            for (int i = 0; i < n; i++)
            {
                int p = argb[i];
                if ((uint)p >> 24 != 0xFF) hasAlpha = true;
                // subtract-green: red -= green, blue -= green (mod 256)
                int g = (p >> 8) & 0xFF;
                int r = (((p >> 16) & 0xFF) - g) & 0xFF;
                int b = ((p & 0xFF) - g) & 0xFF;
                px[i] = (int)((uint)p & 0xFF00FF00u) | (r << 16) | b;
            }

            var tokens = FindReferences(px, width);

            // histograms
            var hGreen = new int[GreenAlphabet];
            var hRed = new int[256];
            var hBlue = new int[256];
            var hAlpha = new int[256];
            var hDist = new int[NumDistanceCodes];
            foreach (long t in tokens)
            {
                if (t >= 0)
                {
                    int p = (int)t;
                    hGreen[(p >> 8) & 0xFF]++; hRed[(p >> 16) & 0xFF]++; hBlue[p & 0xFF]++; hAlpha[(p >> 24) & 0xFF]++;
                }
                else
                {
                    DecodeCopy(t, out int len, out int dcode);
                    PrefixEncode(len, out int lsym, out _, out _);
                    hGreen[256 + lsym]++;
                    PrefixEncode(dcode, out int dsym, out _, out _);
                    hDist[dsym]++;
                }
            }

            var codes = new[]
            {
                new PrefixCode(hGreen, MaxCodeLength),
                new PrefixCode(hRed, MaxCodeLength),
                new PrefixCode(hBlue, MaxCodeLength),
                new PrefixCode(hAlpha, MaxCodeLength),
                new PrefixCode(hDist, MaxCodeLength),
            };

            var bw = new BitWriter(n / 2 + 1024);
            bw.Put(0x2F, 8);                       // VP8L signature
            bw.Put((uint)(width - 1), 14);
            bw.Put((uint)(height - 1), 14);
            bw.Put(hasAlpha ? 1u : 0u, 1);         // alpha_is_used hint
            bw.Put(0, 3);                          // version 0
            bw.Put(1, 1); bw.Put(2, 2);            // transform present: SUBTRACT_GREEN
            bw.Put(0, 1);                          // no more transforms
            bw.Put(0, 1);                          // no color cache
            bw.Put(0, 1);                          // no meta prefix codes: one group for the whole image
            foreach (var c in codes) WriteCode(bw, c);

            foreach (long t in tokens)
            {
                if (t >= 0)
                {
                    int p = (int)t;
                    codes[0].Write(bw, (p >> 8) & 0xFF);
                    codes[1].Write(bw, (p >> 16) & 0xFF);
                    codes[2].Write(bw, p & 0xFF);
                    codes[3].Write(bw, (p >> 24) & 0xFF);
                }
                else
                {
                    DecodeCopy(t, out int len, out int dcode);
                    PrefixEncode(len, out int lsym, out int lbits, out int lextra);
                    codes[0].Write(bw, 256 + lsym);
                    if (lbits > 0) bw.Put((uint)lextra, lbits);
                    PrefixEncode(dcode, out int dsym, out int dbits, out int dextra);
                    codes[4].Write(bw, dsym);
                    if (dbits > 0) bw.Put((uint)dextra, dbits);
                }
            }
            byte[] data = bw.ToArray();

            using (var ms = new MemoryStream(data.Length + 32))
            {
                int pad = data.Length & 1;
                WriteAscii(ms, "RIFF");
                WriteU32(ms, (uint)(4 + 8 + data.Length + pad));
                WriteAscii(ms, "WEBP");
                WriteAscii(ms, "VP8L");
                WriteU32(ms, (uint)data.Length);
                ms.Write(data, 0, data.Length);
                if (pad != 0) ms.WriteByte(0);
                return ms.ToArray();
            }
        }

        // ---------------- LZ77 ----------------

        // A token is a literal pixel (0..0xFFFFFFFF, stored non-negative) or a copy (negative: length and distance code).
        private static long MakeCopy(int len, int dcode) => long.MinValue | ((long)len << 32) | (uint)dcode;
        private static void DecodeCopy(long t, out int len, out int dcode) { len = (int)((t >> 32) & 0x7FFFFFFF); dcode = (int)(t & 0xFFFFFFFF); }

        private static List<long> FindReferences(int[] px, int width)
        {
            int n = px.Length;
            var tokens = new List<long>(Math.Max(16, n / 4));
            var head = new int[1 << HashBits];
            for (int i = 0; i < head.Length; i++) head[i] = -1;
            var prev = new int[n];

            int i0 = 0;
            while (i0 < n)
            {
                int maxLen = Math.Min(MaxLength, n - i0);
                int bestLen = 0, bestDist = 0;
                if (maxLen >= MinMatch)
                {
                    // the two most useful neighbours first: the pixel to the left and the one above
                    if (i0 >= 1) Try(px, i0, 1, maxLen, ref bestLen, ref bestDist);
                    if (width > 1 && i0 >= width && bestLen < maxLen) Try(px, i0, width, maxLen, ref bestLen, ref bestDist);
                    int h = Hash(px, i0);
                    int cand = head[h];
                    for (int chain = 0; cand >= 0 && chain < MaxChain && bestLen < maxLen; chain++)
                    {
                        int dist = i0 - cand;
                        if (dist > MaxDistance) break;
                        if (dist != 1 && dist != width) Try(px, i0, dist, maxLen, ref bestLen, ref bestDist);
                        cand = prev[cand];
                    }
                }

                int advance;
                if (bestLen >= MinMatch)
                {
                    tokens.Add(MakeCopy(bestLen, DistanceToCode(bestDist, width)));
                    advance = bestLen;
                }
                else
                {
                    tokens.Add((uint)px[i0]);
                    advance = 1;
                }
                for (int k = 0; k < advance; k++, i0++)
                {
                    if (i0 + 2 < n)
                    {
                        int h = Hash(px, i0);
                        prev[i0] = head[h];
                        head[h] = i0;
                    }
                }
            }
            return tokens;
        }

        private static void Try(int[] px, int pos, int dist, int maxLen, ref int bestLen, ref int bestDist)
        {
            int src = pos - dist;
            if (px[src + bestLen] != px[pos + bestLen] && bestLen > 0) return; // can't beat the current best
            int len = 0;
            while (len < maxLen && px[src + len] == px[pos + len]) len++;
            if (len > bestLen) { bestLen = len; bestDist = dist; }
        }

        private static int Hash(int[] px, int i)
        {
            uint h = (uint)px[i] * 0x9E3779B1u ^ (uint)px[i + 1] * 0x85EBCA77u ^ (uint)px[i + 2] * 0xC2B2AE3Du;
            return (int)(h >> (32 - HashBits));
        }

        /// <summary>Distance code for a pixel distance: 1 is the pixel above, 2 the pixel to the left, others d + 120.</summary>
        internal static int DistanceToCode(int dist, int width)
        {
            if (dist == width) return 1;   // (0, 1)
            if (dist == 1) return 2;       // (1, 0)
            return dist + 120;
        }

        /// <summary>LZ77 prefix coding of a value >= 1 (lengths and distance codes).</summary>
        internal static void PrefixEncode(int value, out int symbol, out int extraBits, out int extraValue)
        {
            int d = value - 1;
            if (d < 4) { symbol = d; extraBits = 0; extraValue = 0; return; }
            int hb = 31;
            while ((d >> hb) == 0) hb--;
            int second = (d >> (hb - 1)) & 1;
            symbol = 2 * hb + second;
            extraBits = hb - 1;
            extraValue = d & ((1 << extraBits) - 1);
        }

        // ---------------- prefix codes ----------------

        private static void WriteCode(BitWriter bw, PrefixCode code)
        {
            var used = new List<int>();
            for (int s = 0; s < code.Lengths.Length; s++) if (code.Lengths[s] > 0) used.Add(s);

            if (used.Count == 0 || (used.Count <= 2 && used[used.Count - 1] < 256))
            {
                // simple code: one or two symbols below 256
                int s0 = used.Count == 0 ? 0 : used[0];
                bw.Put(1, 1);
                bw.Put((uint)(Math.Max(1, used.Count) - 1), 1);
                if (s0 <= 1) { bw.Put(0, 1); bw.Put((uint)s0, 1); }
                else { bw.Put(1, 1); bw.Put((uint)s0, 8); }
                if (used.Count == 2) bw.Put((uint)used[1], 8);
                return;
            }

            bw.Put(0, 1); // normal code
            // run-length tokens over the code lengths: 0..15 literal, 16 repeat previous non-zero 3..6, 17 zeros 3..10, 18 zeros 11..138
            var syms = new List<int>();
            var extras = new List<int>();
            int[] lengths = code.Lengths;
            int i = 0;
            while (i < lengths.Length)
            {
                int v = lengths[i];
                int run = 1;
                while (i + run < lengths.Length && lengths[i + run] == v) run++;
                if (v == 0)
                {
                    int left = run;
                    while (left >= 11) { int c = Math.Min(138, left); syms.Add(18); extras.Add(c - 11); left -= c; }
                    if (left >= 3) { syms.Add(17); extras.Add(left - 3); left = 0; }
                    while (left-- > 0) { syms.Add(0); extras.Add(0); }
                }
                else
                {
                    syms.Add(v); extras.Add(0);
                    int left = run - 1;
                    while (left >= 3) { int c = Math.Min(6, left); syms.Add(16); extras.Add(c - 3); left -= c; }
                    while (left-- > 0) { syms.Add(v); extras.Add(0); }
                }
                i += run;
            }

            var hist = new int[19];
            foreach (int s in syms) hist[s]++;
            var clc = new PrefixCode(hist, MaxCodeLengthCodeLength);
            int count = 19;
            while (count > 4 && clc.Lengths[CodeLengthCodeOrder[count - 1]] == 0) count--;
            bw.Put((uint)(count - 4), 4);
            for (int k = 0; k < count; k++) bw.Put((uint)clc.Lengths[CodeLengthCodeOrder[k]], 3);
            bw.Put(0, 1); // max_symbol = alphabet size
            for (int k = 0; k < syms.Count; k++)
            {
                int s = syms[k];
                clc.Write(bw, s);
                if (s == 16) bw.Put((uint)extras[k], 2);
                else if (s == 17) bw.Put((uint)extras[k], 3);
                else if (s == 18) bw.Put((uint)extras[k], 7);
            }
        }

        /// <summary>A canonical prefix code built from symbol counts with a maximum code length.</summary>
        internal sealed class PrefixCode
        {
            public readonly int[] Lengths;
            private readonly int[] _bits;    // code bits, already reversed for LSB-first writing
            private readonly int[] _nbits;   // bits actually written (0 when the alphabet has a single symbol)

            public PrefixCode(int[] counts, int maxLength)
            {
                Lengths = BuildLengths(counts, maxLength);
                _bits = new int[counts.Length];
                _nbits = new int[counts.Length];
                int used = 0;
                foreach (int l in Lengths) if (l > 0) used++;
                if (used <= 1) return; // a lone symbol takes no bits in VP8L
                var codes = CanonicalCodes(Lengths);
                for (int s = 0; s < Lengths.Length; s++)
                {
                    if (Lengths[s] == 0) continue;
                    _bits[s] = Reverse(codes[s], Lengths[s]);
                    _nbits[s] = Lengths[s];
                }
            }

            public void Write(BitWriter bw, int symbol)
            {
                if (_nbits[symbol] > 0) bw.Put((uint)_bits[symbol], _nbits[symbol]);
            }
        }

        internal static int[] CanonicalCodes(int[] lengths)
        {
            var blCount = new int[MaxCodeLength + 1];
            foreach (int l in lengths) if (l > 0) blCount[l]++;
            var next = new int[MaxCodeLength + 1];
            int code = 0;
            for (int bits = 1; bits <= MaxCodeLength; bits++)
            {
                code = (code + blCount[bits - 1]) << 1;
                next[bits] = code;
            }
            var codes = new int[lengths.Length];
            for (int s = 0; s < lengths.Length; s++) if (lengths[s] > 0) codes[s] = next[lengths[s]]++;
            return codes;
        }

        private static int Reverse(int code, int len)
        {
            int r = 0;
            for (int i = 0; i < len; i++) { r = (r << 1) | (code & 1); code >>= 1; }
            return r;
        }

        /// <summary>Huffman code lengths limited to maxLength (counts are flattened and rebuilt until they fit).</summary>
        internal static int[] BuildLengths(int[] counts, int maxLength)
        {
            int n = counts.Length;
            var lengths = new int[n];
            int used = 0;
            foreach (int c in counts) if (c > 0) used++;
            if (used == 0) return lengths;
            if (used == 1) { for (int s = 0; s < n; s++) if (counts[s] > 0) lengths[s] = 1; return lengths; }

            var work = (int[])counts.Clone();
            while (true)
            {
                Huffman(work, lengths);
                int max = 0;
                foreach (int l in lengths) if (l > max) max = l;
                if (max <= maxLength) return lengths;
                for (int s = 0; s < n; s++) if (work[s] > 0) work[s] = Math.Max(1, work[s] >> 1);
            }
        }

        private static void Huffman(int[] counts, int[] lengths)
        {
            int n = counts.Length;
            // nodes: leaves 0..m-1 then internal nodes; two-queue construction over leaves sorted by weight
            var leaves = new List<int>();
            for (int s = 0; s < n; s++) if (counts[s] > 0) leaves.Add(s);
            leaves.Sort((a, b) => counts[a] != counts[b] ? counts[a].CompareTo(counts[b]) : a.CompareTo(b));
            int m = leaves.Count;
            var weight = new long[2 * m];
            var parent = new int[2 * m];
            for (int k = 0; k < m; k++) weight[k] = counts[leaves[k]];
            int li = 0, ii = m, next = m;
            int Pick()
            {
                if (li < m && (ii >= next || weight[li] <= weight[ii])) return li++;
                return ii++;
            }
            while (next < 2 * m - 1)
            {
                int a = Pick(), b = Pick();
                weight[next] = weight[a] + weight[b];
                parent[a] = next; parent[b] = next;
                next++;
            }
            int root = 2 * m - 2;
            var depth = new int[2 * m];
            depth[root] = 0;
            for (int k = root - 1; k >= 0; k--) depth[k] = depth[parent[k]] + 1;
            Array.Clear(lengths, 0, n);
            for (int k = 0; k < m; k++) lengths[leaves[k]] = depth[k];
        }

        // ---------------- bits and bytes ----------------

        internal sealed class BitWriter
        {
            private byte[] _buf;
            private int _pos;
            private ulong _acc;
            private int _n;

            public BitWriter(int capacity) { _buf = new byte[Math.Max(64, capacity)]; }

            public void Put(uint value, int bits)
            {
                if (bits == 0) return;
                _acc |= (ulong)(value & (bits == 32 ? 0xFFFFFFFFu : ((1u << bits) - 1))) << _n;
                _n += bits;
                while (_n >= 8)
                {
                    if (_pos == _buf.Length) Array.Resize(ref _buf, _buf.Length * 2);
                    _buf[_pos++] = (byte)_acc;
                    _acc >>= 8;
                    _n -= 8;
                }
            }

            public byte[] ToArray()
            {
                if (_n > 0) Put(0, 8 - _n);
                var r = new byte[_pos];
                Buffer.BlockCopy(_buf, 0, r, 0, _pos);
                return r;
            }
        }

        private static void WriteAscii(Stream s, string text) { foreach (char c in text) s.WriteByte((byte)c); }
        private static void WriteU32(Stream s, uint v) { s.WriteByte((byte)v); s.WriteByte((byte)(v >> 8)); s.WriteByte((byte)(v >> 16)); s.WriteByte((byte)(v >> 24)); }
    }
}
