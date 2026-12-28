using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Threading;
using NoCap.Capture;
using NoCap.Ui;

namespace NoCap.Recording
{
    /// <summary>What a finished recording produced, handed to the review window.</summary>
    internal sealed class RecordingResult
    {
        public RecordingKind Kind;
        public string Path;                 // the MP4, or where the GIF goes
        public bool ImportedGif;
        public int GifTotalPlays;
        public GifFrameStore Store;         // GIF frames (GIF only)
        public long Duration;               // 100 ns
        public int Width, Height, Fps;
        public bool HasAudio;
        public long Frames, Dropped;
        public string LimitWarning;         // set when a GIF stopped at its length or size limit
        public List<string> Notes = new List<string>();
        public DateTime Started = DateTime.Now;
    }

    /// <summary>Starts and stops recordings: one at a time, the same hotkey or tray item stops it.</summary>
    internal sealed class RecordingController
    {
        private readonly NoCapApp _app;
        private RecordingSession _session;

        public RecordingController(NoCapApp app) { _app = app; }

        public bool IsActive => _session != null;
        public event Action StateChanged;

        public void Toggle(RecordingKind kind) => Start(kind, null);

        /// <summary>
        /// Starts a recording (or stops the one running). With an area (the capture widget's full screen, or an area
        /// picked by All-in-one) the picker is skipped.
        /// </summary>
        public void Start(RecordingKind kind, System.Drawing.Rectangle? area)
        {
            if (_session != null) { _session.RequestStop(); return; }
            if (_app.IsCapturing) return;
            if (kind == RecordingKind.Video)
            {
                var a = MediaFoundation.Check();
                if (!a.CanRecordVideo)
                {
                    if (ShowVideoUnavailable(a)) Start(RecordingKind.Gif, area);
                    return;
                }
            }
            var session = new RecordingSession(_app, kind) { PresetArea = area };
            _session = session;
            _session.Ended += () =>
            {
                _session = null;
                StateChanged?.Invoke();
                // Esc before or during the recording drops the area and opens the picker again; Esc there cancels
                if (session.PickAgain) _app.Dispatcher.BeginInvoke(new Action(() => { if (_session == null) Toggle(kind); }));
            };
            StateChanged?.Invoke();
            _session.Run();
        }

        public void Stop() => _session?.RequestStop();

        /// <summary>At app exit: finish the file before the process ends.</summary>
        public void StopNow() => _session?.StopNow();

        /// <summary>True when the user chose to record a GIF instead.</summary>
        internal static bool ShowVideoUnavailable(MediaFoundation.Availability a) =>
            NcDialog.Ask(null, "Video recording isn't available on this PC",
                a.Reason + " NoCap records MP4 with the H.264 and AAC encoders that come with Windows, so it can't make videos here. GIF recording still works.",
                "Windows N and KN editions: install Microsoft's free Media Feature Pack (Settings > Apps > Optional features on Windows 10 and 11), then restart NoCap.\n"
                + "Windows Server: add the \"Media Foundation\" feature in Server Manager, then restart.\n"
                + "Windows 7 Starter and Home Basic don't include the H.264 encoder.",
                "Record a GIF instead", "Close", false, DialogKind.Warning) == true;
    }

    /// <summary>
    /// One recording from start to review: pick the area, show the frame and control bar, count down, record, then
    /// open the review window. Lives on the UI thread; the recorder's work runs on its own threads.
    /// </summary>
    internal sealed class RecordingSession
    {
        private readonly NoCapApp _app;
        private readonly RecordingKind _kind;
        private readonly TaskCompletionSource<bool> _stop = new TaskCompletionSource<bool>(); // result: cancel?
        private ScreenRecorder _recorder;
        private RecorderControlBar _bar;
        private NoCap.Capture.AreaMarker _border;
        private GifFrameStore _store;
        private DispatcherTimer _timer;
        private Exception _failure;
        private string _limitWarning;
        private bool _started, _finished;
        private string _finalPath, _tempPath;  // MP4: written to a hidden temporary name, renamed when complete
        private DateTime _startedAt = DateTime.Now;

        public event Action Ended;

        public RecordingSession(NoCapApp app, RecordingKind kind) { _app = app; _kind = kind; }

        /// <summary>The area to record, already chosen; null shows the area picker.</summary>
        public System.Drawing.Rectangle? PresetArea { get; set; }

        public void RequestStop() => _stop.TrySetResult(!_started); // before recording starts, stopping means cancelling
        public void RequestCancel() => _stop.TrySetResult(true);

        /// <summary>Ended with Esc: nothing is kept and the area picker opens again (a second Esc there cancels).</summary>
        public bool PickAgain { get; private set; }

        private void RequestPickAgain()
        {
            if (_finished || _stop.Task.IsCompleted) return;
            Log.Info("Recording: Esc " + (_started ? "threw the take away" : "stopped the countdown") + "; picking the area again");
            PickAgain = true;
            RequestCancel();
        }

        public async void Run()
        {
            var s = _app.Settings;
            bool cancelled = true;
            try
            {
                await Task.Delay(150); // let the tray menu disappear
                var area = PresetArea.HasValue ? RecordingSettings.NormalizeArea(PresetArea.Value, ScreenCapture.VirtualScreen) : PickArea(s);
                if (area.IsEmpty) return;

                bool gif = _kind == RecordingKind.Gif;
                int fps = gif ? RecordingSettings.GifFps(s) : RecordingSettings.Fps(s);
                Size output;
                if (gif)
                {
                    RecordingExport.GifSize(area.Width, area.Height, RecordingSettings.GifMaxWidth(s), out int gw, out int gh);
                    output = new Size(gw, gh);
                }
                else
                {
                    MediaFoundation.MaxVideoSize(out int mw, out int mh);
                    output = RecordingSettings.FitEven(area.Size, mw, mh);
                }
                var mf = gif ? null : MediaFoundation.Check();
                bool audioPossible = !gif && mf.Aac;

                _border = new NoCap.Capture.AreaMarker(area, s.DimOutsideCaptureArea);
                _border.Show();
                _bar = new RecorderControlBar(_kind, s.RecordMicrophone, s.RecordSystemAudio, audioPossible);
                _bar.StopRequested += RequestStop;
                _bar.CancelRequested += RequestCancel;
                _bar.PickAgainRequested += RequestPickAgain;
                _bar.PauseToggled += p => { if (p) _recorder?.Pause(); else _recorder?.Resume(); _border?.SetPaused(p); };
                _bar.AudioToggled += (mic, on) => { var r = _recorder; if (r != null) Task.Run(() => r.SetAudio(mic, on)); };
                _bar.Closed += (o, e) => RequestStop();
                _bar.Show();
                _bar.PlaceNear(area);

                if (s.RecordCountdown)
                {
                    // Esc counts wherever the keyboard is (the bar doesn't take the focus): nothing is recorded yet, so it
                    // can't spoil a take. Once recording, only the bar's own Esc counts: Esc in the app being recorded is
                    // part of the recording.
                    var esc = new EscapeWatch();
                    for (int i = 3; i >= 1 && !_stop.Task.IsCompleted; i--)
                    {
                        _bar.ShowCountdown(i);
                        for (int t = 0; t < 20 && !_stop.Task.IsCompleted; t++)
                        {
                            await Task.WhenAny(Task.Delay(50), _stop.Task);
                            if (esc.Pressed()) RequestPickAgain();
                        }
                    }
                }
                if (_stop.Task.IsCompleted) return; // cancelled during the countdown

                _startedAt = DateTime.Now;
                var options = new RecorderOptions
                {
                    Area = area, OutWidth = output.Width, OutHeight = output.Height, Fps = fps, Cursor = s.RecordShowCursor,
                    Microphone = _bar.MicrophoneOn, SystemAudio = _bar.SystemAudioOn,
                };
                bool withAudio = audioPossible && (options.Microphone || options.SystemAudio);
                Func<IRecordingSink> sink;
                if (gif)
                {
                    GifFrameStore.CleanupStale();
                    _store = new GifFrameStore(output.Width, output.Height) { Fps = fps };
                    sink = () => new GifSink(_store);
                }
                else
                {
                    _finalPath = RecordingSettings.NextPath(s, "mp4", _startedAt);
                    _tempPath = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(_finalPath), "." + System.IO.Path.GetFileNameWithoutExtension(_finalPath) + ".recording.mp4");
                    int bitrate = RecordingSettings.Bitrate(output.Width, output.Height, fps, RecordingSettings.Quality(s));
                    string target = _tempPath;
                    sink = () => new Mp4Sink(target, output.Width, output.Height, fps, bitrate, withAudio);
                }

                _recorder = new ScreenRecorder(options, sink);
                _recorder.Failed += ex => _app.Dispatcher.BeginInvoke(new Action(() => { _failure = _failure ?? ex; RequestStop(); }));
                await Task.Run(() => _recorder.Start());
                _started = true;
                Log.Info("Recording " + _kind + " " + area.Width + "x" + area.Height + " -> " + output.Width + "x" + output.Height + " at " + fps + " fps" + (withAudio ? " with audio" : ""));
                _bar.ShowRecording(_recorder.HasAudio);
                int maxSeconds = RecordingSettings.GifMaxSeconds(s);
                _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
                _timer.Tick += (o, e) =>
                {
                    var r = _recorder;
                    if (r == null) return;
                    _bar?.SetElapsed(r.Clock.Elapsed, r.Clock.IsPaused);
                    if (gif && _limitWarning == null)
                    {
                        if (r.Clock.Elapsed.TotalSeconds >= maxSeconds)
                            _limitWarning = "The GIF stopped at its " + maxSeconds + " second limit. You can change the limit in Settings > Recording, or record an MP4 for longer clips.";
                        else if (_store != null && _store.BytesOnDisk > RecordingSettings.GifStoreLimitBytes)
                            _limitWarning = "The GIF stopped because its frames reached 1 GB. Record a smaller area or an MP4 for long clips.";
                        if (_limitWarning != null) RequestStop();
                    }
                };
                _timer.Start();

                bool cancel = await _stop.Task;
                _timer.Stop();
                _bar.ShowStopping();
                var rec = _recorder;
                await Task.Run(() => rec.Stop(cancel));
                if (_failure != null) throw new IOException("Recording stopped because of an error: " + _failure.Message, _failure);
                if (cancel) return;

                var result = new RecordingResult
                {
                    Kind = _kind, Duration = rec.EndTime, Width = output.Width, Height = output.Height, Fps = fps,
                    HasAudio = rec.HasAudio, Frames = rec.FramesCaptured, Dropped = rec.FramesDropped, LimitWarning = _limitWarning, Started = _startedAt,
                };
                if (rec.Microphone?.Problem != null && !rec.Microphone.Muted) result.Notes.Add(rec.Microphone.Problem + ". That part is silent.");
                if (rec.SystemAudio?.Problem != null && !rec.SystemAudio.Muted) result.Notes.Add(rec.SystemAudio.Problem + ". That part is silent.");
                if (!gif && !mf.Aac) result.Notes.Add("Recorded without sound: " + mf.Reason);
                if (gif)
                {
                    result.Store = _store;
                    result.Path = RecordingSettings.NextPath(s, "gif", _startedAt);
                    _store = null; // the review window owns it now
                }
                else
                {
                    if (_tempPath != null) RecordingExport.MoveInto(_tempPath, _finalPath);
                    _tempPath = null;
                    result.Path = _finalPath;
                    CapturePipeline.Captured?.Invoke(_finalPath, new CaptureInfo { Time = _startedAt, Mode = "Video" });
                }
                Log.Info("Recorded " + result.Frames + " frames (" + result.Dropped + " dropped) in " + TimeSpan.FromTicks(result.Duration));
                cancelled = false;
                CloseChrome();
                var review = new TrimWindow(_app, result);
                review.Show();
                review.Activate();
            }
            catch (Exception ex)
            {
                Log.Error("Recording failed", ex);
                CloseChrome();
                NcDialog.Error(null, "Recording failed", "NoCap couldn't finish this recording. The details below are also in the log.", ex);
            }
            finally
            {
                _finished = true;
                _timer?.Stop();
                CloseChrome();
                if (cancelled)
                {
                    if (_recorder != null) { var r = _recorder; await Task.Run(() => r.Dispose()); }
                    _store?.Delete();
                    RecordingExport.TryDelete(_tempPath);
                }
                _recorder = null;
                Ended?.Invoke();
            }
        }

        private void CloseChrome()
        {
            var bar = _bar; _bar = null;
            if (bar != null) { try { bar.Close(); } catch { } }
            var border = _border; _border = null;
            border?.Dispose();
        }

        /// <summary>Region or window picker over a frozen screen; a click on the desktop records that whole monitor.</summary>
        private static Rectangle PickArea(AppSettings s)
        {
            Rectangle region; string title;
            using (var frozen = ScreenCapture.CaptureVirtualScreen(out var vb, false))
            using (var picker = new RegionSelector(frozen, vb, s.ShowMagnifier) { AllowMulti = false })   // one area to record
            {
                if (picker.ShowDialog() != System.Windows.Forms.DialogResult.OK) return Rectangle.Empty;
                region = picker.SelectedRegion;
                title = picker.SelectedTitle;
            }
            if (title == "Desktop") region = ScreenCapture.MonitorUnderCursor();
            var area = RecordingSettings.NormalizeArea(region, ScreenCapture.VirtualScreen);
            if (area.IsEmpty) NcDialog.Show(null, "That area is too small", "Pick an area at least 16 x 16 pixels to record.", null, "OK", null, false, DialogKind.Info);
            return area;
        }

        /// <summary>Synchronous stop for app exit: keeps what was recorded.</summary>
        public void StopNow()
        {
            if (_finished) return;
            RequestStop();
            var r = _recorder;
            if (r == null || !_started) return;
            try
            {
                r.Stop(false);
                if (_tempPath != null) { RecordingExport.MoveInto(_tempPath, _finalPath); _tempPath = null; }
                if (_store != null)
                {
                    // NoCap is closing: make the GIF now, untrimmed, so the recording isn't lost
                    RecordingExport.StoreToGif(_store, RecordingSettings.NextPath(_app.Settings, "gif", _startedAt), new TrimPlan(_store.EndTime), WholeStore(RecordingSettings.GifOutputOf(_app.Settings)), null, System.Threading.CancellationToken.None);
                    _store.Delete();
                    _store = null;
                }
            }
            catch (Exception ex) { Log.Error("Recording stop at exit failed", ex); }
        }

        /// <summary>The settings' colours, dithering and looping at the size and rate the frames were recorded.</summary>
        private static GifOutput WholeStore(GifOutput o) { o.Fps = 0; o.MaxWidth = 0; return o; }
    }
}
