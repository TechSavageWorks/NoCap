using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace NoCap.Recording
{
    // ---- WASAPI COM interop (mmdeviceapi.h, audioclient.h); all present on Windows 7 ----

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int dwStateMask, out IntPtr ppDevices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppEndpoint);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string pwstrId, out IMMDevice ppDevice);
        [PreserveSig] int RegisterEndpointNotificationCallback(IntPtr pClient);
        [PreserveSig] int UnregisterEndpointNotificationCallback(IntPtr pClient);
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    internal class MMDeviceEnumeratorComObject { }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDevice
    {
        [PreserveSig] int Activate([MarshalAs(UnmanagedType.LPStruct)] Guid iid, int dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
        [PreserveSig] int OpenPropertyStore(int stgmAccess, out IntPtr ppProperties);
        [PreserveSig] int GetId(out IntPtr ppstrId);
        [PreserveSig] int GetState(out int pdwState);
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioClient
    {
        [PreserveSig] int Initialize(int shareMode, int streamFlags, long hnsBufferDuration, long hnsPeriodicity, IntPtr pFormat, IntPtr audioSessionGuid);
        [PreserveSig] int GetBufferSize(out int pNumBufferFrames);
        [PreserveSig] int GetStreamLatency(out long phnsLatency);
        [PreserveSig] int GetCurrentPadding(out int pNumPaddingFrames);
        [PreserveSig] int IsFormatSupported(int shareMode, IntPtr pFormat, out IntPtr ppClosestMatch);
        [PreserveSig] int GetMixFormat(out IntPtr ppDeviceFormat);
        [PreserveSig] int GetDevicePeriod(out long phnsDefaultDevicePeriod, out long phnsMinimumDevicePeriod);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(IntPtr eventHandle);
        [PreserveSig] int GetService([MarshalAs(UnmanagedType.LPStruct)] Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppv);
    }

    [ComImport, Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioCaptureClient
    {
        [PreserveSig] int GetBuffer(out IntPtr ppData, out int pNumFramesToRead, out int pdwFlags, out long pu64DevicePosition, out long pu64QPCPosition);
        [PreserveSig] int ReleaseBuffer(int numFramesRead);
        [PreserveSig] int GetNextPacketSize(out int pNumFramesInNextPacket);
    }

    /// <summary>
    /// Captures the default microphone, or what the speakers play (loopback of the default output), on its own MTA
    /// thread, converts it to 48 kHz stereo float and queues it for <see cref="AudioMixer"/>. A missing device or one
    /// that disappears mid-recording just leaves the queue empty; the mixer fills silence.
    /// </summary>
    internal sealed class AudioCaptureSource : IDisposable
    {
        private const int eRender = 0, eCapture = 1, eConsole = 0;
        private const int AUDCLNT_SHAREMODE_SHARED = 0, AUDCLNT_STREAMFLAGS_LOOPBACK = 0x00020000, AUDCLNT_BUFFERFLAGS_SILENT = 0x2;
        private const int CLSCTX_ALL = 0x17;
        private const ushort WAVE_FORMAT_PCM = 1, WAVE_FORMAT_IEEE_FLOAT = 3, WAVE_FORMAT_EXTENSIBLE = 0xFFFE;
        private static readonly Guid SubtypeFloat = new Guid("00000003-0000-0010-8000-00aa00389b71");
        private static readonly Guid IID_IAudioClient = new Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2");
        private static readonly Guid IID_IAudioCaptureClient = new Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317");

        private readonly bool _loopback;
        private readonly Func<bool> _accepting;
        private Thread _thread;
        private volatile bool _stop;
        private readonly ManualResetEventSlim _opened = new ManualResetEventSlim(false);

        public AudioFifo Fifo { get; } = new AudioFifo();
        public string Name => _loopback ? "System audio" : "Microphone";
        public bool IsOpen { get; private set; }
        public string Problem { get; private set; }
        public volatile bool Muted;

        /// <param name="accepting">False while the recording clock isn't running; audio arriving then is dropped.</param>
        public AudioCaptureSource(bool loopback, Func<bool> accepting)
        {
            _loopback = loopback;
            _accepting = accepting ?? (() => true);
        }

        public bool Started => _thread != null;

        /// <summary>Opens the device on a capture thread and waits briefly for it, so the caller knows if it worked.</summary>
        public void Start()
        {
            if (_thread != null) return;
            _thread = new Thread(Run) { IsBackground = true, Name = "NoCap " + Name.ToLowerInvariant() + " capture" };
            _thread.SetApartmentState(ApartmentState.MTA);
            _thread.Start();
            _opened.Wait(3000);
        }

        private void Run()
        {
            IMMDeviceEnumerator enumerator = null; IMMDevice device = null; IAudioClient client = null; IAudioCaptureClient capture = null;
            IntPtr format = IntPtr.Zero;
            try
            {
                enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
                int hr = enumerator.GetDefaultAudioEndpoint(_loopback ? eRender : eCapture, eConsole, out device);
                if (hr < 0 || device == null) { Problem = "No " + (_loopback ? "speakers or headphones" : "microphone") + " found"; return; }
                MF.Check(device.Activate(IID_IAudioClient, CLSCTX_ALL, IntPtr.Zero, out object clientObj), "Opening the " + Name.ToLowerInvariant());
                client = (IAudioClient)clientObj;
                MF.Check(client.GetMixFormat(out format), "Reading the audio format");
                var fmt = ParseFormat(format);
                MF.Check(client.Initialize(AUDCLNT_SHAREMODE_SHARED, _loopback ? AUDCLNT_STREAMFLAGS_LOOPBACK : 0, 1_000_000, 0, format, IntPtr.Zero), "Starting " + Name.ToLowerInvariant());
                MF.Check(client.GetService(IID_IAudioCaptureClient, out object captureObj), "Opening the capture buffer");
                capture = (IAudioCaptureClient)captureObj;
                var converter = new PcmConverter(fmt.Rate, fmt.Channels);
                MF.Check(client.Start(), "Starting audio capture");
                IsOpen = true;
                _opened.Set();
                Log.Info("Recording " + Name + ": " + fmt.Rate + " Hz, " + fmt.Channels + " ch, " + (fmt.IsFloat ? "float" : fmt.Bits + "-bit"));

                float[] scratch = new float[0];
                while (!_stop)
                {
                    Thread.Sleep(10);
                    while (!_stop)
                    {
                        hr = capture.GetNextPacketSize(out int packet);
                        if (hr < 0) throw new COMException("The " + Name.ToLowerInvariant() + " stopped", hr);
                        if (packet == 0) break;
                        MF.Check(capture.GetBuffer(out IntPtr data, out int frames, out int flags, out _, out _), "Reading audio");
                        try
                        {
                            if (frames > 0 && _accepting())
                            {
                                int values = frames * fmt.Channels;
                                if (scratch.Length < values) scratch = new float[values];
                                if ((flags & AUDCLNT_BUFFERFLAGS_SILENT) != 0) Array.Clear(scratch, 0, values);
                                else ToFloat(data, fmt, scratch, values);
                                var stereo = converter.Convert(scratch, frames);
                                Fifo.Write(stereo, stereo.Length / 2);
                            }
                        }
                        finally { capture.ReleaseBuffer(frames); }
                    }
                }
                client.Stop();
            }
            catch (Exception ex)
            {
                Problem = Name + " stopped: " + ex.Message;
                Log.Warn("Recording " + Name + ": " + ex.Message);
            }
            finally
            {
                IsOpen = false;
                _opened.Set();
                if (format != IntPtr.Zero) Marshal.FreeCoTaskMem(format);
                MF.Release(capture); MF.Release(client); MF.Release(device); MF.Release(enumerator);
            }
        }

        internal struct WaveFormat
        {
            public int Rate, Channels, Bits, BlockAlign;
            public bool IsFloat;
        }

        internal static WaveFormat ParseFormat(IntPtr p)
        {
            ushort tag = (ushort)Marshal.ReadInt16(p, 0);
            var f = new WaveFormat
            {
                Channels = (ushort)Marshal.ReadInt16(p, 2),
                Rate = Marshal.ReadInt32(p, 4),
                BlockAlign = (ushort)Marshal.ReadInt16(p, 12),
                Bits = (ushort)Marshal.ReadInt16(p, 14),
            };
            if (tag == WAVE_FORMAT_IEEE_FLOAT) f.IsFloat = true;
            else if (tag == WAVE_FORMAT_EXTENSIBLE && (ushort)Marshal.ReadInt16(p, 16) >= 22)
            {
                var guid = new byte[16];
                Marshal.Copy(p + 24, guid, 0, 16);
                f.IsFloat = new Guid(guid) == SubtypeFloat;
            }
            else if (tag != WAVE_FORMAT_PCM && tag != WAVE_FORMAT_EXTENSIBLE) throw new NotSupportedException("Audio format " + tag + " isn't supported.");
            if (f.IsFloat && f.Bits != 32) throw new NotSupportedException("Only 32-bit float audio is supported.");
            if (!f.IsFloat && f.Bits != 16 && f.Bits != 24 && f.Bits != 32) throw new NotSupportedException(f.Bits + "-bit audio isn't supported.");
            if (f.Channels < 1 || f.Rate < 8000) throw new NotSupportedException("Unusual audio format.");
            return f;
        }

        internal static unsafe void ToFloat(IntPtr data, WaveFormat f, float[] dest, int values)
        {
            byte* b = (byte*)data;
            int bytesPer = f.Bits / 8;
            int slot = f.BlockAlign / f.Channels; // container size per sample
            if (slot < bytesPer) slot = bytesPer;
            for (int i = 0; i < values; i++)
            {
                byte* s = b + (long)i * slot;
                if (f.IsFloat) dest[i] = *(float*)s;
                else if (f.Bits == 16) dest[i] = *(short*)s / 32768f;
                else if (f.Bits == 24) dest[i] = ((s[0] << 8) | (s[1] << 16) | (s[2] << 24)) / 2147483648f;
                else dest[i] = *(int*)s / 2147483648f;
            }
        }

        public void Stop()
        {
            if (_thread == null) return;
            _stop = true;
            if (_thread != null && !_thread.Join(2000)) Log.Warn("Recording " + Name + ": capture thread didn't stop in time");
        }

        public void Dispose() { Stop(); _opened.Dispose(); }
    }

    /// <summary>
    /// Mixes the audio sources into 48 kHz stereo 16-bit chunks timed by the recording clock: the amount written always
    /// matches the clock (silence fills gaps, a backlog beyond 100 ms is trimmed), so audio can't drift from video.
    /// </summary>
    internal sealed class AudioMixer
    {
        private const int ChunkFrames = 480;            // 10 ms
        private const int BacklogFrames = 4800;         // 100 ms
        private const int KeepFrames = 960;             // 20 ms of headroom after trimming a backlog

        private readonly RecordingClock _clock;
        private readonly AudioCaptureSource[] _sources;
        private readonly Action<short[], int, long, long> _output;
        private Thread _thread;
        private volatile bool _stop;
        private long _written;
        private int _generation = -1;
        private float[] _mix = new float[0], _read = new float[0];

        public long FramesWritten => Interlocked.Read(ref _written);

        public AudioMixer(RecordingClock clock, AudioCaptureSource[] sources, Action<short[], int, long, long> output)
        {
            _clock = clock;
            _sources = sources ?? new AudioCaptureSource[0];
            _output = output;
        }

        public void Start()
        {
            _thread = new Thread(() =>
            {
                while (!_stop)
                {
                    Thread.Sleep(20);
                    if (!_stop) Produce(_clock.Now, final: false);
                }
            }) { IsBackground = true, Name = "NoCap audio mixer" };
            _thread.Start();
        }

        /// <summary>Stops the thread and writes audio up to <paramref name="endTime"/>.</summary>
        public void Stop(long endTime)
        {
            _stop = true;
            _thread?.Join(3000);
            Produce(endTime, final: true);
        }

        /// <summary>Writes audio from the last point up to <paramref name="time"/>. Also used directly by the self-test.</summary>
        internal void Produce(long time, bool final)
        {
            if (_clock.Generation != _generation)
            {
                // just started or resumed: what queued up meanwhile belongs to the pause
                _generation = _clock.Generation;
                foreach (var s in _sources) s.Fifo.Clear();
            }
            long target = time * Mp4Writer.AudioRate / 10_000_000L;
            while (true)
            {
                long need = target - _written;
                if (need <= 0 || (need < ChunkFrames && !final)) return;
                int frames = (int)Math.Min(need, Mp4Writer.AudioRate); // at most a second per chunk
                if (_mix.Length < frames * 2) { _mix = new float[frames * 2]; _read = new float[frames * 2]; }
                Array.Clear(_mix, 0, frames * 2);
                foreach (var s in _sources)
                {
                    int available = s.Fifo.Frames;
                    if (available > frames + BacklogFrames) s.Fifo.Discard(available - (frames + KeepFrames));
                    int got = s.Fifo.Read(_read, frames);
                    if (s.Muted) continue;
                    for (int i = 0; i < got * 2; i++) _mix[i] += _read[i];
                }
                var pcm = new short[frames * 2];
                for (int i = 0; i < frames * 2; i++)
                {
                    float v = _mix[i] * 32767f;
                    pcm[i] = (short)(v > 32767f ? 32767 : v < -32768f ? -32768 : (int)v);
                }
                long t0 = Mp4Writer.AudioTime(_written), t1 = Mp4Writer.AudioTime(_written + frames);
                _output(pcm, frames, t0, t1 - t0);
                Interlocked.Add(ref _written, frames);
            }
        }
    }
}
