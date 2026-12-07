using System;
using System.Text;

namespace NoCap.Output
{
    /// <summary>
    /// A small VP8L decoder for lossless WebP files written by NoCap
    /// (Windows only has a WebP codec when the optional extension is installed). It handles what the
    /// encoder writes: subtract-green, one prefix-code group, simple and normal codes, all distance codes.
    /// Other transforms, color cache and meta prefix codes are reported as unsupported.
    /// </summary>
    internal static class WebPLosslessDecoder
    {
        private static readonly int[] DistanceMap =
        {
            0x18, 0x07, 0x17, 0x19, 0x28, 0x06, 0x27, 0x29, 0x16, 0x1a, 0x26, 0x2a, 0x38, 0x05, 0x37, 0x39,
            0x15, 0x1b, 0x36, 0x3a, 0x25, 0x2b, 0x48, 0x04, 0x47, 0x49, 0x14, 0x1c, 0x35, 0x3b, 0x46, 0x4a,
            0x24, 0x2c, 0x58, 0x45, 0x4b, 0x34, 0x3c, 0x03, 0x57, 0x59, 0x13, 0x1d, 0x56, 0x5a, 0x23, 0x2d,
            0x44, 0x4c, 0x55, 0x5b, 0x33, 0x3d, 0x68, 0x02, 0x67, 0x69, 0x12, 0x1e, 0x66, 0x6a, 0x22, 0x2e,
            0x54, 0x5c, 0x43, 0x4d, 0x65, 0x6b, 0x32, 0x3e, 0x78, 0x01, 0x77, 0x79, 0x53, 0x5d, 0x11, 0x1f,
            0x64, 0x6c, 0x42, 0x4e, 0x76, 0x7a, 0x21, 0x2f, 0x75, 0x7b, 0x31, 0x3f, 0x63, 0x6d, 0x52, 0x5e,
            0x00, 0x74, 0x7c, 0x41, 0x4f, 0x10, 0x20, 0x62, 0x6e, 0x30, 0x73, 0x7d, 0x51, 0x5f, 0x40, 0x72,
            0x7e, 0x61, 0x6f, 0x50, 0x71, 0x7f, 0x60, 0x70,
        };

        public static int[] Decode(byte[] file, out int width, out int height, out bool alphaHint)
        {
            if (file == null || file.Length < 21) throw new FormatException("Too short for a WebP file.");
            if (Ascii(file, 0, 4) != "RIFF" || Ascii(file, 8, 4) != "WEBP") throw new FormatException("Not a RIFF/WEBP file.");
            uint riffSize = U32(file, 4);
            if (riffSize + 8 != file.Length) throw new FormatException("RIFF size " + riffSize + " doesn't match the file length " + file.Length + ".");
            if (Ascii(file, 12, 4) != "VP8L") throw new FormatException("Not a lossless (VP8L) WebP.");
            uint chunkSize = U32(file, 16);
            if (chunkSize < 5 || chunkSize > file.Length - 20) throw new FormatException("VP8L chunk runs past the end of the file.");
            var br = new BitReader(file, 20, (int)chunkSize);
            if (br.Read(8) != 0x2F) throw new FormatException("Bad VP8L signature.");
            width = br.Read(14) + 1;
            height = br.Read(14) + 1;
            alphaHint = br.Read(1) == 1;
            if (br.Read(3) != 0) throw new FormatException("Unknown VP8L version.");

            bool subtractGreen = false;
            while (br.Read(1) == 1)
            {
                int type = br.Read(2);
                if (type == 2 && !subtractGreen) subtractGreen = true;
                else throw new NotSupportedException("VP8L transform " + type + " isn't supported by this decoder.");
            }
            if (br.Read(1) == 1) throw new NotSupportedException("Color cache isn't supported by this decoder.");
            if (br.Read(1) == 1) throw new NotSupportedException("Meta prefix codes aren't supported by this decoder.");

            var green = ReadCode(br, 256 + 24);
            var red = ReadCode(br, 256);
            var blue = ReadCode(br, 256);
            var alpha = ReadCode(br, 256);
            var dist = ReadCode(br, 40);

            int n = width * height;
            if (n > 64_000_000) throw new NotSupportedException("This WebP exceeds the built-in decoder’s pixel limit.");
            var px = new int[n];
            int pos = 0;
            while (pos < n)
            {
                int g = green.Decode(br);
                if (g < 256)
                {
                    int r = red.Decode(br), b = blue.Decode(br), a = alpha.Decode(br);
                    px[pos++] = (a << 24) | (r << 16) | (g << 8) | b;
                }
                else
                {
                    int len = PrefixValue(br, g - 256);
                    int dcode = PrefixValue(br, dist.Decode(br));
                    int d;
                    if (dcode > 120) d = dcode - 120;
                    else
                    {
                        int m = DistanceMap[dcode - 1];
                        int yo = m >> 4, xo = 8 - (m & 0xF);
                        d = xo + yo * width;
                        if (d < 1) d = 1;
                    }
                    if (d > pos) throw new FormatException("Backward reference before the start of the image at pixel " + pos + ".");
                    if (pos + len > n) throw new FormatException("Backward reference runs past the end of the image.");
                    for (int k = 0; k < len; k++, pos++) px[pos] = px[pos - d];
                }
                if (br.Overrun) throw new FormatException("Ran out of data at pixel " + pos + ".");
            }
            if (subtractGreen)
            {
                for (int i = 0; i < n; i++)
                {
                    int p = px[i];
                    int g = (p >> 8) & 0xFF;
                    int r = (((p >> 16) & 0xFF) + g) & 0xFF;
                    int b = ((p & 0xFF) + g) & 0xFF;
                    px[i] = (int)((uint)p & 0xFF00FF00u) | (r << 16) | b;
                }
            }
            return px;
        }

        private static int PrefixValue(BitReader br, int symbol)
        {
            if (symbol < 4) return symbol + 1;
            int extra = (symbol - 2) >> 1;
            int offset = (2 + (symbol & 1)) << extra;
            return offset + br.Read(extra) + 1;
        }

        private static Code ReadCode(BitReader br, int alphabet)
        {
            var lengths = new int[alphabet];
            if (br.Read(1) == 1)
            {
                int count = br.Read(1) + 1;
                int s0 = br.Read(br.Read(1) == 0 ? 1 : 8);
                if (s0 >= alphabet) throw new FormatException("Simple code symbol out of range.");
                lengths[s0] = 1;
                if (count == 2)
                {
                    int s1 = br.Read(8);
                    if (s1 >= alphabet) throw new FormatException("Simple code symbol out of range.");
                    lengths[s1] = 1;
                }
                return new Code(lengths);
            }
            var clcLengths = new int[19];
            int num = br.Read(4) + 4;
            for (int i = 0; i < num; i++) clcLengths[WebPLossless.CodeLengthCodeOrder[i]] = br.Read(3);
            var clc = new Code(clcLengths);
            int maxSymbol = alphabet;
            if (br.Read(1) == 1)
            {
                int lengthBits = 2 + 2 * br.Read(3);
                maxSymbol = 2 + br.Read(lengthBits);
                if (maxSymbol > alphabet) throw new FormatException("max_symbol is larger than the alphabet.");
            }
            int sym = 0, prevLen = 8;
            while (sym < alphabet)
            {
                if (maxSymbol-- == 0) break;
                int c = clc.Decode(br);
                if (c < 16) { lengths[sym++] = c; if (c != 0) prevLen = c; continue; }
                int repeat, value;
                if (c == 16) { repeat = 3 + br.Read(2); value = prevLen; }
                else if (c == 17) { repeat = 3 + br.Read(3); value = 0; }
                else { repeat = 11 + br.Read(7); value = 0; }
                if (sym + repeat > alphabet) throw new FormatException("Code length repeat runs past the alphabet.");
                for (int k = 0; k < repeat; k++) lengths[sym++] = value;
            }
            return new Code(lengths);
        }

        /// <summary>Canonical prefix code decoded one bit at a time (first code bit is the first bit read).</summary>
        private sealed class Code
        {
            private readonly int[] _count = new int[16];
            private readonly int[] _symbols;
            private readonly int _single = -1;

            public Code(int[] lengths)
            {
                int used = 0;
                foreach (int l in lengths) if (l > 0) { _count[l]++; used++; }
                if (used == 0) throw new FormatException("Prefix code has no symbols.");
                _symbols = new int[used];
                if (used == 1)
                {
                    for (int s = 0; s < lengths.Length; s++) if (lengths[s] > 0) _single = s;
                    return;
                }
                // Kraft check: the code must be complete
                long kraft = 0;
                for (int l = 1; l < 16; l++) kraft += (long)_count[l] << (15 - l);
                if (kraft != 1L << 15) throw new FormatException("Prefix code is not complete.");
                var o = new int[16];
                int acc = 0;
                for (int l = 1; l < 16; l++) { o[l] = acc; acc += _count[l]; }
                for (int s = 0; s < lengths.Length; s++) if (lengths[s] > 0) _symbols[o[lengths[s]]++] = s;
            }

            public int Decode(BitReader br)
            {
                if (_single >= 0) return _single;
                int code = 0, first = 0, index = 0;
                for (int len = 1; len < 16; len++)
                {
                    code |= br.Read(1);
                    int count = _count[len];
                    if (code - first < count) return _symbols[index + code - first];
                    index += count;
                    first += count;
                    first <<= 1;
                    code <<= 1;
                }
                throw new FormatException("Invalid prefix code in the data.");
            }
        }

        private sealed class BitReader
        {
            private readonly byte[] _data;
            private readonly int _end;
            private int _pos;
            private int _bit;
            public bool Overrun { get; private set; }

            public BitReader(byte[] data, int offset, int length) { _data = data; _pos = offset; _end = offset + length; }

            public int Read(int bits)
            {
                int v = 0;
                for (int i = 0; i < bits; i++)
                {
                    int b = 0;
                    if (_pos < _end) b = (_data[_pos] >> _bit) & 1;
                    else Overrun = true;
                    v |= b << i;
                    if (++_bit == 8) { _bit = 0; _pos++; }
                }
                return v;
            }
        }

        private static string Ascii(byte[] b, int o, int n) => Encoding.ASCII.GetString(b, o, n);
        private static uint U32(byte[] b, int o) => (uint)(b[o] | b[o + 1] << 8 | b[o + 2] << 16 | b[o + 3] << 24);
    }
}
