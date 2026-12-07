using System;
using System.IO;
using System.Text;

namespace NoCap.Recording
{
    internal sealed class GifEncoderOptions
    {
        /// <summary>Floyd-Steinberg error diffusion when a frame has more colours than its palette.</summary>
        public bool Dither = true;
        /// <summary>One palette for every frame (at most 255 colours; the last slot is the transparent one). Null: a palette per frame.</summary>
        public uint[] GlobalPalette;
        /// <summary>0 loops forever; a negative count writes no looping block, so the GIF plays once.</summary>
        public int LoopCount;
        /// <summary>Most colours in a frame's palette (2 to 256). Fewer colours make a smaller file.</summary>
        public int MaxColours = 256;
        public bool PreserveTransparency;
    }

    /// <summary>
    /// Animated GIF89a encoder. Each frame stores only the rectangle that changed since the previous one, with pixels
    /// that didn't change inside it made transparent (disposal "leave in place"), so mostly-still screen recordings
    /// stay small. A frame identical to the previous one only lengthens that frame's delay. Delays are rounded on the
    /// running total, so long animations don't drift.
    /// </summary>
    internal sealed class GifEncoder : IDisposable
    {
        private readonly Stream _out;
        private readonly GifEncoderOptions _options;
        private readonly PaletteMapper _globalMapper;
        private readonly int _globalTransparent = -1, _globalBits;
        private uint[] _previous;
        private Pending _pending;
        private double _elapsedMs, _pendingStartMs;
        private bool _finished;

        public int Width { get; }
        public int Height { get; }
        public int FramesWritten { get; private set; }
        public int ClearCodes { get; private set; }

        private sealed class Pending
        {
            public int X, Y, W, H, Bits, Transparent = -1;
            public uint[] Palette;
            public byte[] Lzw;
            public int MinCodeSize;
            public double DurationMs;
        }

        public GifEncoder(Stream output, int width, int height, GifEncoderOptions options = null)
        {
            if (width < 1 || height < 1 || width > 65535 || height > 65535) throw new ArgumentException("GIF size must be 1 to 65535 pixels.");
            _out = output;
            _options = options ?? new GifEncoderOptions();
            Width = width; Height = height;
            if (_options.GlobalPalette != null)
            {
                var pal = _options.GlobalPalette;
                if (pal.Length < 1 || pal.Length > 255) throw new ArgumentException("A global palette has 1 to 255 colours.");
                _globalMapper = new PaletteMapper(pal);
                _globalTransparent = pal.Length;
                _globalBits = BitsFor(pal.Length + 1);
            }
            WriteHeader();
        }

        public static int BitsFor(int entries)
        {
            int bits = 1;
            while ((1 << bits) < entries) bits++;
            return bits;
        }

        private void WriteHeader()
        {
            Write(Encoding.ASCII.GetBytes("GIF89a"));
            WriteShort(Width); WriteShort(Height);
            if (_globalMapper != null)
            {
                _out.WriteByte((byte)(0x80 | 0x70 | (_globalBits - 1))); // global table, 8-bit colour resolution
                _out.WriteByte(0); _out.WriteByte(0);
                WritePalette(_globalMapper.Palette, _globalBits);
            }
            else
            {
                _out.WriteByte(0x70);
                _out.WriteByte(0); _out.WriteByte(0);
            }
            // NETSCAPE2.0 looping extension (left out to play once: a count of 1 would play twice in most viewers)
            if (_options.LoopCount >= 0)
            {
                _out.WriteByte(0x21); _out.WriteByte(0xFF); _out.WriteByte(11);
                Write(Encoding.ASCII.GetBytes("NETSCAPE2.0"));
                _out.WriteByte(3); _out.WriteByte(1); WriteShort(Math.Min(65535, _options.LoopCount)); _out.WriteByte(0);
            }
        }

        /// <summary>Adds a frame shown for <paramref name="durationMs"/>. Pixels are Width x Height, 0xAARRGGBB. Alpha is used when transparency is enabled.</summary>
        public void AddFrame(uint[] pixels, double durationMs)
        {
            if (_finished) throw new InvalidOperationException("The GIF is finished.");
            if (pixels == null || pixels.Length < Width * Height) throw new ArgumentException("The frame is smaller than the GIF.");
            if (durationMs < 0) durationMs = 0;

            int x0 = 0, y0 = 0, x1 = Width - 1, y1 = Height - 1;
            bool first = _previous == null;
            if (!first && !_options.PreserveTransparency && !ChangedRect(pixels, out x0, out y0, out x1, out y1))
            {
                _pending.DurationMs += durationMs; // nothing changed: keep showing the last frame longer
                return;
            }

            int w = x1 - x0 + 1, h = y1 - y0 + 1, n = w * h;
            var rect = new uint[n];
            var changed = new bool[n];
            bool anyUnchanged = _options.PreserveTransparency;
            for (int y = 0; y < h; y++)
            {
                int src = (y0 + y) * Width + x0;
                for (int x = 0; x < w; x++)
                {
                    uint c = pixels[src + x] & 0xFFFFFF;
                    rect[y * w + x] = c;
                    bool ch = _options.PreserveTransparency ? (pixels[src + x] >> 24) >= 128
                        : first || c != (_previous[src + x] & 0xFFFFFF);
                    changed[y * w + x] = ch;
                    if (!ch) anyUnchanged = true;
                }
            }

            var frame = new Pending { X = x0, Y = y0, W = w, H = h, DurationMs = durationMs };
            var indices = new byte[n];
            PaletteMapper mapper;
            bool exact;
            if (_globalMapper != null)
            {
                mapper = _globalMapper;
                frame.Transparent = anyUnchanged ? _globalTransparent : -1;
                exact = GifQuantizer.ExactColors(rect, n, 255, i => changed[i]) is uint[] used && Array.TrueForAll(used, c => Array.IndexOf(mapper.Palette, c) >= 0);
            }
            else
            {
                int max = Math.Max(2, Math.Min(256, _options.MaxColours));
                if (_options.PreserveTransparency) max--;
                else if (anyUnchanged) max = Math.Min(255, max);
                var exactColours = GifQuantizer.ExactColors(rect, n, max, i => changed[i]);
                exact = exactColours != null;
                var palette = exactColours ?? GifQuantizer.BuildPalette(rect, n, max, i => changed[i]);
                if (palette.Length == 0) palette = new uint[] { 0 };
                mapper = new PaletteMapper(palette);
                frame.Palette = palette;
                frame.Transparent = anyUnchanged ? palette.Length : -1;
                frame.Bits = BitsFor(palette.Length + (anyUnchanged ? 1 : 0));
            }

            if (exact || !_options.Dither) MapPlain(rect, changed, indices, mapper, frame.Transparent);
            else MapDithered(rect, changed, w, h, indices, mapper, frame.Transparent);

            int bits = _globalMapper != null ? _globalBits : frame.Bits;
            frame.MinCodeSize = Math.Max(2, bits);
            frame.Lzw = GifLzw.Encode(indices, n, frame.MinCodeSize, out int clears);
            ClearCodes += clears;

            if (first) _previous = new uint[Width * Height];
            Array.Copy(pixels, _previous, Width * Height);
            Flush();
            _pending = frame;
        }

        private bool ChangedRect(uint[] p, out int x0, out int y0, out int x1, out int y1)
        {
            x0 = Width; y0 = Height; x1 = -1; y1 = -1;
            for (int y = 0; y < Height; y++)
            {
                int row = y * Width;
                int first = -1, last = -1;
                for (int x = 0; x < Width; x++)
                    if (((p[row + x] ^ _previous[row + x]) & 0xFFFFFF) != 0) { first = x; break; }
                if (first < 0) continue;
                for (int x = Width - 1; x >= first; x--)
                    if (((p[row + x] ^ _previous[row + x]) & 0xFFFFFF) != 0) { last = x; break; }
                if (y < y0) y0 = y;
                y1 = y;
                if (first < x0) x0 = first;
                if (last > x1) x1 = last;
            }
            return x1 >= 0;
        }

        private static void MapPlain(uint[] rect, bool[] changed, byte[] indices, PaletteMapper mapper, int transparent)
        {
            for (int i = 0; i < rect.Length; i++)
                indices[i] = !changed[i] && transparent >= 0 ? (byte)transparent : mapper.Map(rect[i]);
        }

        private static void MapDithered(uint[] rect, bool[] changed, int w, int h, byte[] indices, PaletteMapper mapper, int transparent)
        {
            // Floyd-Steinberg: 7/16 right, 3/16 down-left, 5/16 down, 1/16 down-right (errors x16)
            var cur = new int[(w + 2) * 3];
            var next = new int[(w + 2) * 3];
            var pal = mapper.Palette;
            for (int y = 0; y < h; y++)
            {
                Array.Clear(next, 0, next.Length);
                for (int x = 0; x < w; x++)
                {
                    int i = y * w + x;
                    if (!changed[i] && transparent >= 0) { indices[i] = (byte)transparent; continue; }
                    uint c = rect[i];
                    int e = (x + 1) * 3;
                    int r = Clamp((int)(c >> 16 & 255) + (cur[e] >> 4));
                    int g = Clamp((int)(c >> 8 & 255) + (cur[e + 1] >> 4));
                    int b = Clamp((int)(c & 255) + (cur[e + 2] >> 4));
                    byte idx = mapper.Map(r, g, b);
                    indices[i] = idx;
                    uint q = pal[idx];
                    int er = r - (int)(q >> 16 & 255), eg = g - (int)(q >> 8 & 255), eb = b - (int)(q & 255);
                    cur[e + 3] += er * 7; cur[e + 4] += eg * 7; cur[e + 5] += eb * 7;
                    next[e - 3] += er * 3; next[e - 2] += eg * 3; next[e - 1] += eb * 3;
                    next[e] += er * 5; next[e + 1] += eg * 5; next[e + 2] += eb * 5;
                    next[e + 3] += er; next[e + 4] += eg; next[e + 5] += eb;
                }
                var t = cur; cur = next; next = t;
            }
        }

        private static int Clamp(int v) => v < 0 ? 0 : v > 255 ? 255 : v;

        private void Flush()
        {
            var f = _pending;
            if (f == null) return;
            _pending = null;
            double start = _pendingStartMs, end = start + f.DurationMs;
            int delay = (int)Math.Round(end / 10.0, MidpointRounding.AwayFromZero) - (int)Math.Round(start / 10.0, MidpointRounding.AwayFromZero);
            if (delay < 2) delay = 2; // browsers show 0-1 as 10 centiseconds
            if (delay > 65535) delay = 65535;
            _pendingStartMs = end;
            _elapsedMs = end;

            // graphic control extension: disposal 1 (leave in place), transparency flag
            _out.WriteByte(0x21); _out.WriteByte(0xF9); _out.WriteByte(4);
            int disposal = _options.PreserveTransparency ? 2 : 1;
            _out.WriteByte((byte)((disposal << 2) | (f.Transparent >= 0 ? 1 : 0)));
            WriteShort(delay);
            _out.WriteByte((byte)Math.Max(0, f.Transparent));
            _out.WriteByte(0);

            // image descriptor (+ local colour table)
            _out.WriteByte(0x2C);
            WriteShort(f.X); WriteShort(f.Y); WriteShort(f.W); WriteShort(f.H);
            if (f.Palette != null)
            {
                _out.WriteByte((byte)(0x80 | (f.Bits - 1)));
                WritePalette(f.Palette, f.Bits);
            }
            else _out.WriteByte(0);

            _out.WriteByte((byte)f.MinCodeSize);
            for (int i = 0; i < f.Lzw.Length; i += 255)
            {
                int len = Math.Min(255, f.Lzw.Length - i);
                _out.WriteByte((byte)len);
                _out.Write(f.Lzw, i, len);
            }
            _out.WriteByte(0);
            FramesWritten++;
        }

        private void WritePalette(uint[] palette, int bits)
        {
            int size = 1 << bits;
            var table = new byte[size * 3];
            for (int i = 0; i < palette.Length && i < size; i++)
            {
                table[i * 3] = (byte)(palette[i] >> 16);
                table[i * 3 + 1] = (byte)(palette[i] >> 8);
                table[i * 3 + 2] = (byte)palette[i];
            }
            _out.Write(table, 0, table.Length);
        }

        private void Write(byte[] b) => _out.Write(b, 0, b.Length);
        private void WriteShort(int v) { _out.WriteByte((byte)(v & 255)); _out.WriteByte((byte)((v >> 8) & 255)); }

        /// <summary>Writes the last frame and the trailer. The stream stays open.</summary>
        public void Finish()
        {
            if (_finished) return;
            if (_pending == null && FramesWritten == 0) throw new InvalidOperationException("A GIF needs at least one frame.");
            Flush();
            _out.WriteByte(0x3B);
            _out.Flush();
            _finished = true;
        }

        /// <summary>Total animation length in milliseconds written so far (after <see cref="Finish"/>, the whole GIF).</summary>
        public double DurationMs => _elapsedMs;

        public void Dispose() { }
    }
}
