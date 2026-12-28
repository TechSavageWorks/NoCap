using System;
using System.Runtime.InteropServices;

namespace NoCap.Recording
{
    /// <summary>
    /// Writes H.264 video (from top-down 32-bit BGRA frames) and optional AAC audio (from 48 kHz stereo 16-bit PCM)
    /// into an MP4 file with the Media Foundation sink writer. Create and use it on one MTA thread: the sink writer is
    /// fed by a single thread so its throttling can never wait on the other stream.
    /// </summary>
    internal sealed class Mp4Writer : IDisposable
    {
        public const int AudioRate = 48000, AudioChannels = 2;

        private IDisposable _mf;
        private IMFSinkWriter _writer;
        private readonly int _videoStream = -1, _audioStream = -1;
        private bool _finished;

        public int Width { get; }
        public int Height { get; }
        public int Fps { get; }
        public bool HasAudio => _audioStream >= 0;
        public long VideoSamples { get; private set; }
        public long AudioFrames { get; private set; }

        /// <param name="width">Even, at most the encoder limit.</param>
        /// <param name="bitrate">Video bits per second.</param>
        public Mp4Writer(string path, int width, int height, int fps, int bitrate, bool withAudio)
        {
            if (width < 2 || height < 2 || (width & 1) != 0 || (height & 1) != 0) throw new ArgumentException("Video size must be even and at least 2 x 2 (got " + width + " x " + height + ").");
            if (fps < 1 || fps > 120) throw new ArgumentOutOfRangeException(nameof(fps));
            Width = width; Height = height; Fps = fps;
            _mf = MediaFoundation.Startup();
            IMFAttributes attrs = null;
            try
            {
                MF.Check(MF.MFCreateAttributes(out attrs, 2), "Creating writer attributes");
                // The single feeding thread provides back pressure itself (it drops frames when encoding lags).
                MF.Check(attrs.SetUINT32(MF.MF_SINK_WRITER_DISABLE_THROTTLING, 1), "Setting writer attributes");
                MF.Check(MF.MFCreateSinkWriterFromURL(path, IntPtr.Zero, attrs, out _writer), "Creating the MP4 writer");

                _videoStream = AddVideoStream(bitrate);
                if (withAudio) _audioStream = AddAudioStream();
                MF.Check(_writer.BeginWriting(), "Starting the MP4 writer");
            }
            catch
            {
                Dispose();
                try { System.IO.File.Delete(path); } catch { }
                throw;
            }
            finally { MF.Release(attrs); }
        }

        private int AddVideoStream(int bitrate)
        {
            int index;
            IMFMediaType output = VideoType(MF.MFVideoFormat_H264, bitrate, profile: true);
            try
            {
                int hr = _writer.AddStream(output, out index);
                if (hr < 0)
                {
                    // Some encoders refuse an explicit profile; let them pick.
                    MF.Release(output);
                    output = VideoType(MF.MFVideoFormat_H264, bitrate, profile: false);
                    MF.Check(_writer.AddStream(output, out index), "Adding the H.264 stream");
                }
            }
            finally { MF.Release(output); }

            // Input is top-down RGB32: a positive default stride says so explicitly (it is also Media Foundation's
            // default for RGB, unlike GDI's bottom-up DIBs). Retried without the attribute for encoders that object.
            IMFMediaType input = VideoType(MF.MFVideoFormat_RGB32, 0, profile: false);
            try
            {
                MF.Check(input.SetUINT32(MF.MF_MT_DEFAULT_STRIDE, Width * 4), "Setting the frame stride");
                int hr = _writer.SetInputMediaType(index, input, null);
                if (hr < 0)
                {
                    input.DeleteItem(MF.MF_MT_DEFAULT_STRIDE);
                    MF.Check(_writer.SetInputMediaType(index, input, null), "Connecting RGB frames to the H.264 encoder");
                }
            }
            finally { MF.Release(input); }
            return index;
        }

        private IMFMediaType VideoType(Guid subtype, int bitrate, bool profile)
        {
            MF.Check(MF.MFCreateMediaType(out IMFMediaType t), "Creating a video type");
            try
            {
                MF.Check(t.SetGUID(MF.MF_MT_MAJOR_TYPE, MF.MFMediaType_Video), "Setting the video type");
                MF.Check(t.SetGUID(MF.MF_MT_SUBTYPE, subtype), "Setting the video format");
                if (bitrate > 0) MF.Check(t.SetUINT32(MF.MF_MT_AVG_BITRATE, bitrate), "Setting the bitrate");
                MF.Check(t.SetUINT32(MF.MF_MT_INTERLACE_MODE, MF.MFVideoInterlace_Progressive), "Setting progressive video");
                MF.Check(t.SetUINT64(MF.MF_MT_FRAME_SIZE, MF.Pack(Width, Height)), "Setting the frame size");
                MF.Check(t.SetUINT64(MF.MF_MT_FRAME_RATE, MF.Pack(Fps, 1)), "Setting the frame rate");
                MF.Check(t.SetUINT64(MF.MF_MT_PIXEL_ASPECT_RATIO, MF.Pack(1, 1)), "Setting square pixels");
                if (profile) MF.Check(t.SetUINT32(MF.MF_MT_MPEG2_PROFILE, MF.eAVEncH264VProfile_Main), "Setting the H.264 profile");
                return t;
            }
            catch { MF.Release(t); throw; }
        }

        private int AddAudioStream()
        {
            int index;
            IMFMediaType output = AudioType(MF.MFAudioFormat_AAC);
            try
            {
                MF.Check(output.SetUINT32(MF.MF_MT_AUDIO_AVG_BYTES_PER_SECOND, 24000), "Setting the AAC bitrate"); // 192 kbit/s
                MF.Check(_writer.AddStream(output, out index), "Adding the AAC stream");
            }
            finally { MF.Release(output); }

            IMFMediaType input = AudioType(MF.MFAudioFormat_PCM);
            try
            {
                MF.Check(input.SetUINT32(MF.MF_MT_AUDIO_BLOCK_ALIGNMENT, AudioChannels * 2), "Setting the PCM block size");
                MF.Check(input.SetUINT32(MF.MF_MT_AUDIO_AVG_BYTES_PER_SECOND, AudioRate * AudioChannels * 2), "Setting the PCM rate");
                MF.Check(input.SetUINT32(MF.MF_MT_ALL_SAMPLES_INDEPENDENT, 1), "Setting independent PCM samples");
                MF.Check(_writer.SetInputMediaType(index, input, null), "Connecting PCM audio to the AAC encoder");
            }
            finally { MF.Release(input); }
            return index;
        }

        private static IMFMediaType AudioType(Guid subtype)
        {
            MF.Check(MF.MFCreateMediaType(out IMFMediaType t), "Creating an audio type");
            try
            {
                MF.Check(t.SetGUID(MF.MF_MT_MAJOR_TYPE, MF.MFMediaType_Audio), "Setting the audio type");
                MF.Check(t.SetGUID(MF.MF_MT_SUBTYPE, subtype), "Setting the audio format");
                MF.Check(t.SetUINT32(MF.MF_MT_AUDIO_BITS_PER_SAMPLE, 16), "Setting 16-bit audio");
                MF.Check(t.SetUINT32(MF.MF_MT_AUDIO_SAMPLES_PER_SECOND, AudioRate), "Setting the sample rate");
                MF.Check(t.SetUINT32(MF.MF_MT_AUDIO_NUM_CHANNELS, AudioChannels), "Setting stereo");
                return t;
            }
            catch { MF.Release(t); throw; }
        }

        /// <summary>Time of frame <paramref name="index"/> at <paramref name="fps"/>, in 100 ns units, without rounding drift.</summary>
        public static long FrameTime(long index, int fps) => index * 10_000_000L / fps;

        /// <summary>Time of audio frame <paramref name="index"/> at 48 kHz, in 100 ns units.</summary>
        public static long AudioTime(long index) => index * 10_000_000L / AudioRate;

        /// <summary>Writes one frame. <paramref name="bgra"/> holds Width x Height pixels, top row first, 4 bytes each.</summary>
        public void WriteVideo(byte[] bgra, long time, long duration)
        {
            int length = Width * Height * 4;
            if (bgra == null || bgra.Length < length) throw new ArgumentException("The frame is smaller than the video.");
            WriteSample(_videoStream, length, p => Marshal.Copy(bgra, 0, p, length), time, duration, "Writing a video frame");
            VideoSamples++;
        }

        /// <summary>Writes interleaved 48 kHz stereo 16-bit samples (frames x 2 values).</summary>
        public void WriteAudio(short[] pcm, int frames, long time, long duration)
        {
            if (_audioStream < 0 || frames <= 0) return;
            if (pcm.Length < frames * AudioChannels) throw new ArgumentException("Not enough audio samples.");
            WriteSample(_audioStream, frames * AudioChannels * 2, p => Marshal.Copy(pcm, 0, p, frames * AudioChannels), time, duration, "Writing audio");
            AudioFrames += frames;
        }

        private void WriteSample(int stream, int length, Action<IntPtr> fill, long time, long duration, string what)
        {
            if (_finished || _writer == null) throw new InvalidOperationException("The MP4 writer is closed.");
            IMFMediaBuffer buffer = null; IMFSample sample = null;
            try
            {
                MF.Check(MF.MFCreateMemoryBuffer(length, out buffer), what + " (buffer)");
                MF.Check(buffer.Lock(out IntPtr data, out _, out _), what + " (lock)");
                try { fill(data); }
                finally { buffer.Unlock(); }
                MF.Check(buffer.SetCurrentLength(length), what + " (length)");
                MF.Check(MF.MFCreateSample(out sample), what + " (sample)");
                MF.Check(sample.AddBuffer(buffer), what + " (add buffer)");
                MF.Check(sample.SetSampleTime(time), what + " (time)");
                MF.Check(sample.SetSampleDuration(Math.Max(1, duration)), what + " (duration)");
                MF.Check(_writer.WriteSample(stream, sample), what);
            }
            finally
            {
                MF.Release(sample);
                MF.Release(buffer);
            }
        }

        /// <summary>Flushes the encoders and writes the MP4 index. The file is complete only after this.</summary>
        public void Finish()
        {
            if (_finished) return;
            _finished = true;
            try { MF.Check(_writer.DoFinalize(), "Finishing the MP4 file"); }
            finally { Dispose(); }
        }

        public void Dispose()
        {
            _finished = true;
            MF.Release(_writer);
            _writer = null;
            _mf?.Dispose();
            _mf = null;
        }
    }
}
