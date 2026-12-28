using System;
using System.Collections.Generic;
using System.IO;

namespace NoCap.Recording
{
    /// <summary>
    /// GIF's variable-length LZW (LSB-first codes, 3 to 12 bits). The encoder emits a clear code first and whenever the
    /// 4096-entry table fills, widens codes exactly when a standard decoder does (including before the end code), and
    /// the decoder is strict so the self-test catches any width mismatch.
    /// </summary>
    internal static class GifLzw
    {
        private const int MaxCodes = 4096;
        [ThreadStatic] private static short[] _table;
        [ThreadStatic] private static int[] _stamp;
        [ThreadStatic] private static int _generation;

        /// <summary>Codes for <paramref name="length"/> palette indices (each below 2^minCodeSize).</summary>
        public static byte[] Encode(byte[] indices, int length, int minCodeSize, out int clearCodes)
        {
            if (minCodeSize < 2 || minCodeSize > 8) throw new ArgumentOutOfRangeException(nameof(minCodeSize));
            var w = new BitWriter(length / 2 + 16);
            int clear = 1 << minCodeSize, eoi = clear + 1;
            int codeSize = minCodeSize + 1, next = eoi + 1;
            // (prefix code << 8 | index) -> code; a generation stamp empties the table without clearing the arrays,
            // which are kept per thread because every GIF frame needs them
            var table = _table ?? (_table = new short[MaxCodes << 8]);
            var stamp = _stamp ?? (_stamp = new int[MaxCodes << 8]);
            int generation = ++_generation;

            w.Write(clear, codeSize);
            clearCodes = 1;
            if (length <= 0) { w.Write(eoi, codeSize); return w.ToArray(); }

            int prefix = indices[0];
            if (prefix >= clear) throw new ArgumentException("Palette index " + prefix + " doesn't fit the code size.");
            for (int i = 1; i < length; i++)
            {
                int k = indices[i];
                if (k >= clear) throw new ArgumentException("Palette index " + k + " doesn't fit the code size.");
                int key = (prefix << 8) | k;
                if (stamp[key] == generation) { prefix = table[key]; continue; }
                w.Write(prefix, codeSize);
                if (next < MaxCodes)
                {
                    table[key] = (short)next; stamp[key] = generation; next++;
                    if (next > (1 << codeSize) && codeSize < 12) codeSize++;
                }
                else
                {
                    w.Write(clear, codeSize);
                    clearCodes++;
                    generation = ++_generation;
                    codeSize = minCodeSize + 1;
                    next = eoi + 1;
                }
                prefix = k;
            }
            w.Write(prefix, codeSize);
            // the decoder adds one more entry on reading that last code, which can widen the end code
            if (next >= (1 << codeSize) && codeSize < 12) codeSize++;
            w.Write(eoi, codeSize);
            return w.ToArray();
        }

        /// <summary>Strict decoder (used by the self-test and as a reference): throws on any invalid code.</summary>
        public static byte[] Decode(byte[] data, int minCodeSize, int expectedLength)
        {
            int clear = 1 << minCodeSize, eoi = clear + 1;
            int codeSize = minCodeSize + 1, next = eoi + 1;
            var prefixOf = new int[MaxCodes];
            var suffixOf = new byte[MaxCodes];
            var lengthOf = new int[MaxCodes];
            for (int i = 0; i < clear; i++) { prefixOf[i] = -1; suffixOf[i] = (byte)i; lengthOf[i] = 1; }
            var output = new List<byte>(expectedLength);
            var r = new BitReader(data);
            int prev = -1;
            var stack = new byte[MaxCodes];
            while (true)
            {
                int code = r.Read(codeSize);
                if (code < 0) throw new InvalidDataException("The LZW data ended without an end code.");
                if (code == clear) { codeSize = minCodeSize + 1; next = eoi + 1; prev = -1; continue; }
                if (code == eoi) break;
                int entry;
                if (prev < 0)
                {
                    if (code >= clear) throw new InvalidDataException("First code after a clear isn't a palette index.");
                    entry = code;
                }
                else
                {
                    if (code < next) entry = code;
                    else if (code == next) entry = -1; // KwKwK
                    else throw new InvalidDataException("Code " + code + " is beyond the table (" + next + ").");
                    if (next < MaxCodes)
                    {
                        prefixOf[next] = prev;
                        suffixOf[next] = FirstByte(code == next ? prev : code, prefixOf, suffixOf);
                        lengthOf[next] = lengthOf[prev] + 1;
                        if (entry < 0) entry = next;
                        next++;
                        if (next == (1 << codeSize) && codeSize < 12) codeSize++;
                    }
                    else if (entry < 0) throw new InvalidDataException("Table full.");
                }
                int n = 0;
                for (int c = entry; c >= 0; c = prefixOf[c]) stack[n++] = suffixOf[c];
                for (int j = n - 1; j >= 0; j--) output.Add(stack[j]);
                prev = code;
            }
            if (output.Count != expectedLength) throw new InvalidDataException("Decoded " + output.Count + " pixels, expected " + expectedLength + ".");
            return output.ToArray();
        }

        private static byte FirstByte(int code, int[] prefixOf, byte[] suffixOf)
        {
            while (prefixOf[code] >= 0) code = prefixOf[code];
            return suffixOf[code];
        }

        private sealed class BitWriter
        {
            private readonly MemoryStream _out;
            private uint _acc;
            private int _bits;
            public BitWriter(int capacity) { _out = new MemoryStream(capacity); }
            public void Write(int code, int size)
            {
                _acc |= (uint)code << _bits;
                _bits += size;
                while (_bits >= 8) { _out.WriteByte((byte)_acc); _acc >>= 8; _bits -= 8; }
            }
            public byte[] ToArray()
            {
                if (_bits > 0) { _out.WriteByte((byte)_acc); _acc = 0; _bits = 0; }
                return _out.ToArray();
            }
        }

        private sealed class BitReader
        {
            private readonly byte[] _data;
            private int _pos, _bits;
            private uint _acc;
            public BitReader(byte[] data) { _data = data; }
            public int Read(int size)
            {
                while (_bits < size)
                {
                    if (_pos >= _data.Length) return -1;
                    _acc |= (uint)_data[_pos++] << _bits;
                    _bits += 8;
                }
                int code = (int)(_acc & ((1u << size) - 1));
                _acc >>= size;
                _bits -= size;
                return code;
            }
        }
    }
}
