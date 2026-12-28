using System;
using System.Runtime.InteropServices;

namespace NoCap.Recording
{
    internal enum MediaSampleKind { None, Video, Audio }

    /// <summary>One decoded sample: a BGRA frame (top-down, Width x Height) or 48 kHz stereo 16-bit PCM.</summary>
    internal sealed class DecodedSample
    {
        public MediaSampleKind Kind;
        public long Time, Duration;   // 100 ns units
        public byte[] Bgra;
        public short[] Pcm;
        public int AudioFrames;
    }

    /// <summary>
    /// Reads an MP4 (or any file Media Foundation can open) with the source reader: duration, frame size, streams,
    /// and decoded frames converted from NV12 to BGRA by NoCap itself, so the result doesn't depend on the optional
    /// video processor. Audio comes out as 48 kHz stereo 16-bit. Use it on one MTA thread.
    /// </summary>
    internal sealed class Mp4Reader : IDisposable
    {
        private IDisposable _mf;
        private IMFSourceReader _reader;
        private readonly int _videoIndex = -1, _audioIndex = -1;
        private bool _videoIsNv12;
        private int _decodedWidth, _decodedHeight, _rgbStride;
        private bool _bt709;
        private int _audioRate, _audioChannels;
        private PcmConverter _audioConverter;

        public int Width { get; private set; }
        public int Height { get; private set; }
        public double Fps { get; }
        public long Duration { get; }       // 100 ns
        public int StreamCount { get; }
        public bool HasVideo => _videoIndex >= 0;
        public bool HasAudio => _audioIndex >= 0;

        public Mp4Reader(string path, bool decodeVideo = true, bool decodeAudio = true)
        {
            _mf = MediaFoundation.Startup();
            IMFAttributes attrs = null;
            try
            {
                MF.Check(MF.MFCreateAttributes(out attrs, 1), "Creating reader attributes");
                attrs.SetUINT32(MF.MF_SOURCE_READER_ENABLE_VIDEO_PROCESSING, 1); // used only by the RGB fallback
                MF.Check(MF.MFCreateSourceReaderFromURL(path, attrs, out _reader), "Opening " + System.IO.Path.GetFileName(path));

                var pv = new PropVariant();
                if (_reader.GetPresentationAttribute(MF.SOURCE_READER_MEDIASOURCE, MF.MF_PD_DURATION, ref pv) >= 0) { Duration = pv.hVal; MF.PropVariantClear(ref pv); }

                // walk the streams
                for (int i = 0; i < 64; i++)
                {
                    int hr = _reader.GetNativeMediaType(i, 0, out IMFMediaType native);
                    if (hr == MF.MF_E_INVALIDSTREAMNUMBER) break;
                    if (hr < 0) { StreamCount++; continue; }
                    StreamCount++;
                    try
                    {
                        native.GetMajorType(out Guid major);
                        if (major == MF.MFMediaType_Video && _videoIndex < 0)
                        {
                            _videoIndex = i;
                            if (native.GetUINT64(MF.MF_MT_FRAME_SIZE, out long size) >= 0) { MF.Unpack(size, out int w, out int h); Width = w; Height = h; }
                            if (native.GetUINT64(MF.MF_MT_FRAME_RATE, out long rate) >= 0) { MF.Unpack(rate, out int n, out int d); if (n > 0 && d > 0) Fps = (double)n / d; }
                        }
                        else if (major == MF.MFMediaType_Audio && _audioIndex < 0) _audioIndex = i;
                    }
                    finally { MF.Release(native); }
                }

                MF.Check(_reader.SetStreamSelection(MF.SOURCE_READER_ANY_STREAM, 0), "Deselecting streams");
                if (decodeVideo && _videoIndex >= 0) { MF.Check(_reader.SetStreamSelection(_videoIndex, 1), "Selecting video"); ConfigureVideo(); }
                if (decodeAudio && _audioIndex >= 0) { MF.Check(_reader.SetStreamSelection(_audioIndex, 1), "Selecting audio"); ConfigureAudio(); }
                if (Fps <= 0) Fps = 30;
            }
            catch { Dispose(); throw; }
            finally { MF.Release(attrs); }
        }

        private void ConfigureVideo()
        {
            // NV12 straight from the decoder; RGB32 through the source reader's video processor as a fallback.
            _videoIsNv12 = TrySetOutput(_videoIndex, MF.MFMediaType_Video, MF.MFVideoFormat_NV12);
            if (!_videoIsNv12 && !TrySetOutput(_videoIndex, MF.MFMediaType_Video, MF.MFVideoFormat_RGB32))
                throw new COMException("Windows can't decode this video's format.");
            MF.Check(_reader.GetCurrentMediaType(_videoIndex, out IMFMediaType current), "Reading the decoded video format");
            try
            {
                MF.Check(current.GetUINT64(MF.MF_MT_FRAME_SIZE, out long size), "Reading the decoded frame size");
                MF.Unpack(size, out _decodedWidth, out _decodedHeight);
                _rgbStride = current.GetUINT32(MF.MF_MT_DEFAULT_STRIDE, out int stride) >= 0 ? stride : _decodedWidth * 4;
                if (current.GetUINT32(MF.MF_MT_YUV_MATRIX, out int matrix) >= 0) _bt709 = matrix == MF.MFVideoTransferMatrix_BT709;
                else _bt709 = Height >= 720;
            }
            finally { MF.Release(current); }
            if (Width <= 0 || Height <= 0) { Width = _decodedWidth; Height = _decodedHeight; } // the container reported no size
        }

        private void ConfigureAudio()
        {
            MF.Check(MF.MFCreateMediaType(out IMFMediaType t), "Creating the PCM type");
            try
            {
                t.SetGUID(MF.MF_MT_MAJOR_TYPE, MF.MFMediaType_Audio);
                t.SetGUID(MF.MF_MT_SUBTYPE, MF.MFAudioFormat_PCM);
                t.SetUINT32(MF.MF_MT_AUDIO_BITS_PER_SAMPLE, 16);
                MF.Check(_reader.SetCurrentMediaType(_audioIndex, IntPtr.Zero, t), "Decoding audio to PCM");
            }
            finally { MF.Release(t); }
            MF.Check(_reader.GetCurrentMediaType(_audioIndex, out IMFMediaType current), "Reading the decoded audio format");
            try
            {
                current.GetUINT32(MF.MF_MT_AUDIO_SAMPLES_PER_SECOND, out _audioRate);
                current.GetUINT32(MF.MF_MT_AUDIO_NUM_CHANNELS, out _audioChannels);
            }
            finally { MF.Release(current); }
            if (_audioRate <= 0 || _audioChannels <= 0) throw new COMException("The audio format couldn't be read.");
            if (_audioRate != Mp4Writer.AudioRate || _audioChannels != 2) _audioConverter = new PcmConverter(_audioRate, _audioChannels);
        }

        private bool TrySetOutput(int stream, Guid major, Guid subtype)
        {
            MF.Check(MF.MFCreateMediaType(out IMFMediaType t), "Creating an output type");
            try
            {
                t.SetGUID(MF.MF_MT_MAJOR_TYPE, major);
                t.SetGUID(MF.MF_MT_SUBTYPE, subtype);
                return _reader.SetCurrentMediaType(stream, IntPtr.Zero, t) >= 0;
            }
            finally { MF.Release(t); }
        }

        /// <summary>Moves to <paramref name="time"/> (100 ns). Decoding restarts at the key frame before it.</summary>
        public void Seek(long time)
        {
            var pv = PropVariant.FromLong(Math.Max(0, time));
            MF.Check(_reader.SetCurrentPosition(Guid.Empty, ref pv), "Seeking");
            _audioConverter?.Reset();
        }

        /// <summary>The next decoded sample from any selected stream, or null at the end.</summary>
        public DecodedSample ReadNext()
        {
            while (true)
            {
                MF.Check(_reader.ReadSample(MF.SOURCE_READER_ANY_STREAM, 0, out int index, out int flags, out long time, out IMFSample sample), "Decoding");
                try
                {
                    if ((flags & MF.SOURCE_READERF_ERROR) != 0) throw new COMException("The file couldn't be decoded.");
                    if (sample == null)
                    {
                        if ((flags & MF.SOURCE_READERF_ENDOFSTREAM) != 0 && AllEnded(index)) return null;
                        continue;
                    }
                    sample.GetSampleDuration(out long duration);
                    if (index == _videoIndex) return new DecodedSample { Kind = MediaSampleKind.Video, Time = time, Duration = duration, Bgra = ConvertVideo(sample) };
                    if (index == _audioIndex)
                    {
                        var pcm = ConvertAudio(sample, out int frames);
                        return new DecodedSample { Kind = MediaSampleKind.Audio, Time = time, Duration = duration, Pcm = pcm, AudioFrames = frames };
                    }
                }
                finally { MF.Release(sample); }
            }
        }

        private int _ended;
        private bool AllEnded(int index)
        {
            if (index == _videoIndex) _ended |= 1;
            if (index == _audioIndex) _ended |= 2;
            int want = 0;
            if (_videoIndex >= 0 && Selected(_videoIndex)) want |= 1;
            if (_audioIndex >= 0 && Selected(_audioIndex)) want |= 2;
            return (_ended & want) == want;
        }

        private bool Selected(int index) => _reader.GetStreamSelection(index, out int s) >= 0 && s != 0;

        /// <summary>Decodes the first frame that is showing at <paramref name="time"/> (100 ns). Null when there is none.</summary>
        public byte[] FrameAt(long time)
        {
            Seek(time);
            byte[] last = null;
            DecodedSample s;
            while ((s = ReadNext()) != null)
            {
                if (s.Kind != MediaSampleKind.Video) continue;
                last = s.Bgra;
                long end = s.Time + Math.Max(1, s.Duration);
                if (end > time) break;
            }
            return last;
        }

        private byte[] ConvertVideo(IMFSample sample)
        {
            MF.Check(sample.ConvertToContiguousBuffer(out IMFMediaBuffer buffer), "Reading a decoded frame");
            try
            {
                var result = new byte[Width * Height * 4];
                var twoD = buffer as IMF2DBuffer;
                if (twoD != null && twoD.Lock2D(out IntPtr scan0, out int pitch) >= 0)
                {
                    try { Convert(scan0, pitch, result); }
                    finally { twoD.Unlock2D(); }
                }
                else
                {
                    MF.Check(buffer.Lock(out IntPtr data, out _, out _), "Locking a decoded frame");
                    try
                    {
                        if (_videoIsNv12) Convert(data, _decodedWidth, result);
                        else Convert(_rgbStride < 0 ? data + (_decodedHeight - 1) * -_rgbStride : data, _rgbStride, result);
                    }
                    finally { buffer.Unlock(); }
                }
                return result;
            }
            finally { MF.Release(buffer); }
        }

        private unsafe void Convert(IntPtr scan0, int pitch, byte[] dest)
        {
            int w = Math.Min(Width, _decodedWidth), h = Math.Min(Height, _decodedHeight);
            fixed (byte* dst = dest)
            {
                if (!_videoIsNv12)
                {
                    for (int y = 0; y < h; y++)
                    {
                        uint* s = (uint*)((byte*)scan0 + (long)y * pitch);
                        uint* d = (uint*)(dst + y * Width * 4);
                        for (int x = 0; x < w; x++) d[x] = s[x] | 0xFF000000;
                    }
                    return;
                }
                byte* yPlane = (byte*)scan0;
                byte* uvPlane = yPlane + (long)pitch * _decodedHeight;
                NV12ToBgra(yPlane, uvPlane, pitch, w, h, dst, Width * 4, _bt709);
            }
        }

        /// <summary>Limited-range NV12 to opaque BGRA (BT.601 or BT.709). Public so the self-test can check the maths.</summary>
        public static unsafe void NV12ToBgra(byte* yPlane, byte* uvPlane, int pitch, int w, int h, byte* dst, int dstStride, bool bt709)
        {
            // coefficients x 1024
            int crR = bt709 ? 1836 : 1634, cbG = bt709 ? 218 : 401, crG = bt709 ? 546 : 832, cbB = bt709 ? 2163 : 2066;
            for (int y = 0; y < h; y++)
            {
                byte* yr = yPlane + (long)y * pitch;
                byte* uvr = uvPlane + (long)(y >> 1) * pitch;
                byte* d = dst + (long)y * dstStride;
                for (int x = 0; x < w; x++)
                {
                    int c = (yr[x] - 16) * 1192; // 1.164 x 1024
                    int u = uvr[x & ~1] - 128, v = uvr[(x & ~1) + 1] - 128;
                    int r = (c + crR * v + 512) >> 10;
                    int g = (c - cbG * u - crG * v + 512) >> 10;
                    int b = (c + cbB * u + 512) >> 10;
                    d[x * 4] = (byte)(b < 0 ? 0 : b > 255 ? 255 : b);
                    d[x * 4 + 1] = (byte)(g < 0 ? 0 : g > 255 ? 255 : g);
                    d[x * 4 + 2] = (byte)(r < 0 ? 0 : r > 255 ? 255 : r);
                    d[x * 4 + 3] = 255;
                }
            }
        }

        private short[] ConvertAudio(IMFSample sample, out int frames)
        {
            MF.Check(sample.ConvertToContiguousBuffer(out IMFMediaBuffer buffer), "Reading decoded audio");
            try
            {
                MF.Check(buffer.Lock(out IntPtr data, out _, out int length), "Locking decoded audio");
                try
                {
                    int values = length / 2;
                    var raw = new short[values];
                    Marshal.Copy(data, raw, 0, values);
                    if (_audioConverter == null) { frames = values / 2; return raw; }
                    var stereo = _audioConverter.ConvertPcm16(raw, values / _audioChannels);
                    frames = stereo.Length / 2;
                    return stereo;
                }
                finally { buffer.Unlock(); }
            }
            finally { MF.Release(buffer); }
        }

        public void Dispose()
        {
            MF.Release(_reader);
            _reader = null;
            _mf?.Dispose();
            _mf = null;
        }
    }
}
