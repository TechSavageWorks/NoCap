using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace NoCap.Recording
{
    internal enum RecordingKind { Video, Gif }

    /// <summary>Where recorded frames and audio go. Created, used and finished on the recorder's writer thread (MTA).</summary>
    internal interface IRecordingSink
    {
        bool HasAudio { get; }
        void WriteVideo(byte[] bgra, long time, long duration);
        void WriteAudio(short[] pcm, int frames, long time, long duration);
        void Finish(long endTime);
        void Abort();
    }

    internal sealed class Mp4Sink : IRecordingSink
    {
        private readonly Mp4Writer _writer;
        private readonly string _path;
        public Mp4Sink(string path, int width, int height, int fps, int bitrate, bool audio)
        {
            _path = path;
            _writer = new Mp4Writer(path, width, height, fps, bitrate, audio);
        }
        public bool HasAudio => _writer.HasAudio;
        public void WriteVideo(byte[] bgra, long time, long duration) => _writer.WriteVideo(bgra, time, duration);
        public void WriteAudio(short[] pcm, int frames, long time, long duration) => _writer.WriteAudio(pcm, frames, time, duration);
        public void Finish(long endTime) => _writer.Finish();
        public void Abort()
        {
            _writer.Dispose();
            try { File.Delete(_path); } catch { }
        }
    }

    internal sealed class GifSink : IRecordingSink
    {
        public GifFrameStore Store { get; }
        public GifSink(GifFrameStore store) { Store = store; }
        public bool HasAudio => false;
        public void WriteVideo(byte[] bgra, long time, long duration) => Store.Add(bgra, time);
        public void WriteAudio(short[] pcm, int frames, long time, long duration) { }
        public void Finish(long endTime) => Store.EndTime = endTime;
        public void Abort() => Store.Delete();
    }

    internal sealed class RecorderOptions
    {
        public Rectangle Area;              // physical screen pixels, even size
        public int OutWidth, OutHeight;     // even; smaller than Area when scaled down
        public int Fps = 30;
        public bool Cursor = true;
        public bool Microphone, SystemAudio;
    }

    /// <summary>
    /// Records the screen on three threads around one <see cref="RecordingClock"/>: capture (grabs a frame in each
    /// clock slot, skipping slots it missed instead of drifting), audio mixing, and a single writer thread that owns the
    /// sink. When encoding falls behind, the capture thread finds no free frame buffer and drops that frame.
    /// </summary>
    internal sealed class ScreenRecorder : IDisposable
    {
        private const int PoolSize = 6;

        private readonly RecorderOptions _o;
        private readonly Func<IRecordingSink> _createSink;
        private readonly BlockingCollection<object> _queue = new BlockingCollection<object>();
        private readonly ConcurrentBag<byte[]> _pool = new ConcurrentBag<byte[]>();
        private readonly List<AudioCaptureSource> _sources = new List<AudioCaptureSource>();
        private IRecordingSink _sink;
        private AudioMixer _mixer;
        private Thread _captureThread, _writerThread;
        private volatile bool _stopping, _cancel;
        private long _captured, _dropped;
        private Exception _error;
        private long _endTime;

        public RecordingClock Clock { get; } = new RecordingClock();
        public long FramesCaptured => Interlocked.Read(ref _captured);
        public long FramesDropped => Interlocked.Read(ref _dropped);
        public bool HasAudio => _sink?.HasAudio == true;
        public AudioCaptureSource Microphone { get; private set; }
        public AudioCaptureSource SystemAudio { get; private set; }
        public Exception Error => _error;
        public long EndTime => _endTime;

        /// <summary>Raised once, on a worker thread, when capture or writing fails.</summary>
        public event Action<Exception> Failed;

        public ScreenRecorder(RecorderOptions options, Func<IRecordingSink> createSink)
        {
            _o = options;
            _createSink = createSink;
        }

        /// <summary>Creates the sink on the writer thread, opens audio devices and starts the clock. Throws when the sink can't be created.</summary>
        public void Start()
        {
            var ready = new ManualResetEventSlim(false);
            Exception startError = null;
            _writerThread = new Thread(() =>
            {
                try { _sink = _createSink(); }
                catch (Exception ex) { startError = ex; }
                finally { ready.Set(); }
                if (startError == null) WriterLoop();
            }) { IsBackground = true, Name = "NoCap recording writer" };
            _writerThread.SetApartmentState(ApartmentState.MTA);
            _writerThread.Start();
            ready.Wait();
            ready.Dispose();
            if (startError != null) throw startError;

            for (int i = 0; i < PoolSize; i++) _pool.Add(new byte[_o.OutWidth * _o.OutHeight * 4]);

            if (_sink.HasAudio)
            {
                // A device is opened only when it's switched on, so Windows doesn't show the microphone as in use for nothing.
                Microphone = new AudioCaptureSource(false, () => Clock.IsRunning) { Muted = !_o.Microphone };
                SystemAudio = new AudioCaptureSource(true, () => Clock.IsRunning) { Muted = !_o.SystemAudio };
                _sources.Add(Microphone); _sources.Add(SystemAudio);
                foreach (var s in _sources) if (!s.Muted) s.Start();
                _mixer = new AudioMixer(Clock, _sources.ToArray(), (pcm, frames, t, d) => { if (!_queue.IsAddingCompleted) _queue.Add(new AudioItem { Pcm = pcm, Frames = frames, Time = t, Duration = d }); });
            }

            timeBeginPeriod(1);
            Clock.Start();
            _mixer?.Start();
            _captureThread = new Thread(CaptureLoop) { IsBackground = true, Name = "NoCap screen capture", Priority = ThreadPriority.AboveNormal };
            _captureThread.Start();
        }

        /// <summary>Switches the microphone or system audio on or off mid-recording (opening the device the first time). Blocks briefly; call it off the UI thread.</summary>
        public void SetAudio(bool microphone, bool on)
        {
            var s = microphone ? Microphone : SystemAudio;
            if (s == null || _stopping) return;
            s.Muted = !on;
            if (on) s.Start();
        }

        public void Pause() => Clock.Pause();
        public void Resume() => Clock.Resume();

        private sealed class VideoItem { public byte[] Buffer; public long Time, Duration; }
        private sealed class AudioItem { public short[] Pcm; public int Frames; public long Time, Duration; }

        private void CaptureLoop()
        {
            FrameGrabber grabber = null;
            try
            {
                grabber = new FrameGrabber(_o.Area, _o.OutWidth, _o.OutHeight, _o.Cursor);
                long nextSlot = 0;
                while (!_stopping || FramesCaptured == 0)
                {
                    long now = Clock.Now;
                    long slot = now * _o.Fps / 10_000_000L;
                    if (slot < nextSlot && !(_stopping && FramesCaptured == 0))
                    {
                        long wait = Mp4Writer.FrameTime(nextSlot, _o.Fps) - now; // 100 ns
                        int ms = (int)Math.Min(20, wait / 10_000);
                        if (ms >= 2) Thread.Sleep(ms - 1);
                        else if (ms == 1) Thread.Sleep(1);
                        else Thread.Sleep(0);
                        continue;
                    }
                    if (slot > nextSlot) Interlocked.Add(ref _dropped, slot - nextSlot); // missed slots stay missed
                    if (!_pool.TryTake(out byte[] buffer))
                    {
                        Interlocked.Increment(ref _dropped); // encoder is behind
                        nextSlot = slot + 1;
                        continue;
                    }
                    grabber.Grab(buffer);
                    _queue.Add(new VideoItem { Buffer = buffer, Time = Mp4Writer.FrameTime(slot, _o.Fps), Duration = Mp4Writer.FrameTime(slot + 1, _o.Fps) - Mp4Writer.FrameTime(slot, _o.Fps) });
                    Interlocked.Increment(ref _captured);
                    nextSlot = slot + 1;
                }
            }
            catch (Exception ex) { Fail(ex); }
            finally { grabber?.Dispose(); }
        }

        private void WriterLoop()
        {
            foreach (var item in _queue.GetConsumingEnumerable())
            {
                try
                {
                    if (_error == null && !_cancel)
                    {
                        if (item is VideoItem v) _sink.WriteVideo(v.Buffer, v.Time, v.Duration);
                        else if (item is AudioItem a) _sink.WriteAudio(a.Pcm, a.Frames, a.Time, a.Duration);
                    }
                }
                catch (Exception ex) { Fail(ex); }
                finally { if (item is VideoItem v2) _pool.Add(v2.Buffer); }
            }
            try
            {
                if (_cancel || _error != null) _sink.Abort();
                else _sink.Finish(_endTime);
            }
            catch (Exception ex)
            {
                Fail(ex);
                try { _sink.Abort(); } catch { }
            }
        }

        private void Fail(Exception ex)
        {
            if (Interlocked.CompareExchange(ref _error, ex, null) != null) return;
            Log.Error("Recording failed", ex);
            _stopping = true;
            try { Failed?.Invoke(ex); } catch { }
        }

        /// <summary>Stops everything and finishes (or, with <paramref name="cancel"/>, discards) the output. Blocks; call it off the UI thread.</summary>
        public void Stop(bool cancel)
        {
            if (_captureThread == null && _writerThread == null) return;
            _cancel = cancel;
            _stopping = true;
            _endTime = Clock.Stop();
            _captureThread?.Join();
            try { _mixer?.Stop(_endTime); } catch (Exception ex) { Fail(ex); }
            foreach (var s in _sources) s.Dispose();
            _queue.CompleteAdding();
            _writerThread?.Join();
            _captureThread = null; _writerThread = null;
            timeEndPeriod(1);
            if (_error != null && !cancel) throw new IOException("The recording couldn't be finished: " + _error.Message, _error);
        }

        public void Dispose()
        {
            try { Stop(true); } catch { }
            _queue.Dispose();
        }

        [DllImport("winmm.dll")] private static extern int timeBeginPeriod(int period);
        [DllImport("winmm.dll")] private static extern int timeEndPeriod(int period);
    }
}
