using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using NoCap.Editor;

namespace NoCap.Recording
{
    internal sealed partial class TrimWindow
    {
        private readonly TextBlock _gifPreviewStatus = new TextBlock { FontSize = 12 };
        private CancellationTokenSource _previewCancel;
        private Task _previewWork = Task.CompletedTask;
        private bool _previewClosed;
        private GifAnimation _encodedPreview;
        private long _previewStart, _previewEnd;
        private long[] _previewTimes;
        private int _previewFrame = -1;
        private BitmapSource _previewBitmap;

        private long GifOutputPosition(TrimPlan plan, long sourceTime)
        {
            long kept = plan.NextKept(sourceTime);
            return kept >= plan.Duration ? Math.Max(0, plan.OutputDuration - 1) : Math.Max(0, plan.Map(kept));
        }

        private void InvalidateGifPreview()
        {
            _previewCancel?.Cancel();
            _previewCancel = null;
            _encodedPreview?.Dispose();
            _encodedPreview = null;
            _previewFrame = -1;
            _previewBitmap = null;
            _shownFrame = -1;
        }

        private bool ShowEncodedGif(long sourceTime)
        {
            if (_previewClosed) return false;
            long position = GifOutputPosition(_plan, sourceTime);
            if (_encodedPreview == null || position < _previewStart || position >= _previewEnd)
            {
                if (IsLoaded && _previewCancel == null) RequestGifPreview();
                return false;
            }

            int target = Array.BinarySearch(_previewTimes, position - _previewStart);
            if (target < 0) target = Math.Max(0, ~target - 1);
            if (target != _previewFrame)
            {
                if (target < _previewFrame) _previewFrame = -1;
                while (_previewFrame < target)
                    _previewBitmap = _encodedPreview.ReadFrame(++_previewFrame);
            }
            _image.Source = _previewBitmap;
            _shownFrame = -1;
            return true;
        }

        private void RequestGifPreview()
        {
            var store = _r.Store;
            if (!IsGif || _previewClosed || store == null || store.Count == 0) return;
            _previewCancel?.Cancel();
            var cancel = new CancellationTokenSource();
            _previewCancel = cancel;
            _gifPreviewStatus.Text = "Updating GIF preview…";
            _previewWork = BuildGifPreviewAsync(_previewWork, store, _plan.Clone(), _gif.Copy(), _playhead, cancel);
        }

        private async Task BuildGifPreviewAsync(Task previous, GifFrameStore store, TrimPlan plan, GifOutput output,
            long sourceTime, CancellationTokenSource cancel)
        {
            try
            {
                await previous;
                var token = cancel.Token;
                await Task.Delay(100, token);
                long requested = GifOutputPosition(plan, sourceTime);
                var sample = await Task.Run(() =>
                {
                    var frames = RecordingExport.ResampleFrames(plan.MapFrames(store.Times, store.EndTime), output.Fps, store.Fps);
                    if (frames.Count == 0) return null;
                    long start = 0;
                    int first = 0;
                    while (first < frames.Count - 1 && start + frames[first].Value <= requested)
                        start += frames[first++].Value;

                    // Limit work for large recordings while preserving the selected output resolution.
                    RecordingExport.GifSize(store.Width, store.Height, output.MaxWidth, out int width, out int height);
                    int count = Math.Max(2, (int)Math.Min(24, 16_000_000L / ((long)width * height)));
                    if (first < count / 2) { first = 0; start = 0; }
                    var range = frames.Skip(first).Take(count).ToList();
                    using (var encoded = new MemoryStream())
                    {
                        RecordingExport.EncodeGifFrames(store, encoded, range, output, null, token);
                        return Tuple.Create(encoded.ToArray(), start, start + range.Sum(frame => frame.Value));
                    }
                }, token);
                if (sample == null || token.IsCancellationRequested || _previewClosed) return;
                var preview = GifAnimation.Open(sample.Item1, allowStill: true);
                if (preview == null) return;
                var times = new long[preview.FrameCount];
                for (int i = 1; i < times.Length; i++) times[i] = times[i - 1] + preview.Delay(i - 1).Ticks;
                _encodedPreview?.Dispose();
                _encodedPreview = preview;
                _previewTimes = times;
                _previewFrame = -1;
                _previewStart = sample.Item2;
                _previewEnd = sample.Item3;
                long sampledDuration = sample.Item3 - sample.Item2;
                bool complete = sample.Item2 == 0 && sampledDuration >= plan.OutputDuration;
                long estimatedBytes = complete ? sample.Item1.LongLength
                    : (long)Math.Ceiling(sample.Item1.LongLength * (double)plan.OutputDuration / Math.Max(1, sampledDuration));
                _gifPreviewStatus.Text = "Encoded preview · " + preview.Width + " × " + preview.Height + " px · "
                    + (complete ? "File size " : "Estimated file size ")
                    + (estimatedBytes < 1024 ? estimatedBytes + " B" : FormatSize(estimatedBytes));
                ShowEncodedGif(_playhead);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (!_previewClosed && !cancel.IsCancellationRequested)
                {
                    _gifPreviewStatus.Text = "GIF preview unavailable";
                    Log.Warn("Couldn't preview GIF quality: " + ex.Message);
                }
            }
            finally
            {
                if (ReferenceEquals(_previewCancel, cancel)) _previewCancel = null;
                cancel.Dispose();
            }
        }

        internal string GifPreviewDescription => _gifPreviewStatus.Text;
        internal Task GifPreviewWork => _previewWork;
        internal BitmapSource GifPreviewImage => _previewBitmap;
    }
}
