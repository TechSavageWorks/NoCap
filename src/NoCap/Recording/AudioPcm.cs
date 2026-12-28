using System;

namespace NoCap.Recording
{
    /// <summary>Thread-safe FIFO of interleaved stereo float samples at 48 kHz.</summary>
    internal sealed class AudioFifo
    {
        private float[] _data = new float[48000 * 2];
        private int _start, _count; // in values (2 per frame)
        private readonly object _gate = new object();

        public int Frames { get { lock (_gate) return _count / 2; } }

        public void Write(float[] stereo, int frames)
        {
            int values = frames * 2;
            lock (_gate)
            {
                if (_count + values > _data.Length)
                {
                    int size = _data.Length;
                    while (size < _count + values) size *= 2;
                    var grown = new float[size];
                    CopyOut(grown, 0, _count);
                    _data = grown; _start = 0;
                }
                int end = (_start + _count) % _data.Length;
                int first = Math.Min(values, _data.Length - end);
                Array.Copy(stereo, 0, _data, end, first);
                if (first < values) Array.Copy(stereo, first, _data, 0, values - first);
                _count += values;
            }
        }

        /// <summary>Removes up to <paramref name="frames"/> frames into <paramref name="dest"/>; returns how many.</summary>
        public int Read(float[] dest, int frames)
        {
            lock (_gate)
            {
                int values = Math.Min(frames * 2, _count);
                CopyOut(dest, 0, values);
                _start = (_start + values) % _data.Length;
                _count -= values;
                return values / 2;
            }
        }

        public void Discard(int frames)
        {
            lock (_gate)
            {
                int values = Math.Min(frames * 2, _count);
                _start = (_start + values) % _data.Length;
                _count -= values;
            }
        }

        public void Clear() { lock (_gate) { _start = 0; _count = 0; } }

        private void CopyOut(float[] dest, int offset, int values)
        {
            int first = Math.Min(values, _data.Length - _start);
            Array.Copy(_data, _start, dest, offset, first);
            if (first < values) Array.Copy(_data, 0, dest, offset + first, values - first);
        }
    }

    /// <summary>
    /// Turns audio of any rate and channel count into 48 kHz stereo: downmix (centre and surround folded in at -3 dB),
    /// then a streaming linear-interpolation resampler that carries its position across calls.
    /// </summary>
    internal sealed class PcmConverter
    {
        private readonly int _channels;
        private readonly double _step;
        private double _pos;
        private float _prevL, _prevR;
        private bool _havePrev;

        public int InputRate { get; }

        public PcmConverter(int inputRate, int inputChannels)
        {
            if (inputRate <= 0 || inputChannels <= 0) throw new ArgumentException("Invalid audio format.");
            InputRate = inputRate;
            _channels = inputChannels;
            _step = (double)inputRate / Mp4Writer.AudioRate;
        }

        public void Reset() { _pos = 0; _havePrev = false; }

        /// <summary>Interleaved float input (frames x channels) to interleaved stereo float at 48 kHz.</summary>
        public float[] Convert(float[] input, int frames)
        {
            var stereo = new float[frames * 2];
            const float k = 0.7071f;
            for (int i = 0; i < frames; i++)
            {
                int b = i * _channels;
                float l, r;
                if (_channels == 1) l = r = input[b];
                else
                {
                    l = input[b]; r = input[b + 1];
                    if (_channels >= 3) { l += k * input[b + 2]; r += k * input[b + 2]; }
                    if (_channels >= 6) { l += k * input[b + 4]; r += k * input[b + 5]; }
                }
                stereo[i * 2] = l; stereo[i * 2 + 1] = r;
            }
            if (InputRate == Mp4Writer.AudioRate) return stereo;
            return Resample(stereo, frames);
        }

        public short[] ConvertPcm16(short[] input, int frames)
        {
            var f = new float[frames * _channels];
            for (int i = 0; i < f.Length; i++) f[i] = input[i] / 32768f;
            return ToPcm16(Convert(f, frames));
        }

        private float[] Resample(float[] stereo, int frames)
        {
            if (frames == 0) return new float[0];
            if (!_havePrev) { _prevL = stereo[0]; _prevR = stereo[1]; _havePrev = true; _pos = 1; }
            // virtual input: index 0 = previous chunk's last frame, 1..frames = this chunk
            var output = new System.Collections.Generic.List<float>((int)(frames / _step) * 2 + 8);
            double p = _pos;
            while (p < frames)
            {
                int i = (int)p;
                float f = (float)(p - i);
                float l0 = i == 0 ? _prevL : stereo[(i - 1) * 2], r0 = i == 0 ? _prevR : stereo[(i - 1) * 2 + 1];
                float l1 = stereo[i * 2], r1 = stereo[i * 2 + 1];
                output.Add(l0 + (l1 - l0) * f);
                output.Add(r0 + (r1 - r0) * f);
                p += _step;
            }
            _pos = p - frames;
            _prevL = stereo[(frames - 1) * 2]; _prevR = stereo[(frames - 1) * 2 + 1];
            return output.ToArray();
        }

        public static short[] ToPcm16(float[] samples)
        {
            var s = new short[samples.Length];
            for (int i = 0; i < samples.Length; i++)
            {
                float v = samples[i] * 32767f;
                s[i] = (short)(v > 32767f ? 32767 : v < -32768f ? -32768 : (int)Math.Round(v));
            }
            return s;
        }
    }
}
