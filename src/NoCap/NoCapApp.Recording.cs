using NoCap.Recording;

namespace NoCap
{
    /// <summary>Screen recording (feat/recording): MP4 video and animated GIF, started from the tray or a hotkey.</summary>
    internal sealed partial class NoCapApp
    {
        private RecordingController _recording;

        /// <summary>True from picking the area until the review window opens.</summary>
        public bool IsRecording => _recording?.IsActive == true;

        public void StopRecording() => _recording?.Stop();

        /// <summary>Records a video or GIF of an area already chosen (capture widget, All-in-one).</summary>
        public void RecordArea(RecordingKind kind, System.Drawing.Rectangle area) => _recording?.Start(kind, area);

        partial void InitRecording()
        {
            _recording = new RecordingController(this);
            ActionHandlers[CaptureAction.RecordVideo] = () => _recording.Toggle(RecordingKind.Video);
            ActionHandlers[CaptureAction.RecordGif] = () => _recording.Toggle(RecordingKind.Gif);
            Exit += (s, e) => { try { _recording.StopNow(); } catch (System.Exception ex) { Log.Error("Finishing the recording at exit failed", ex); } };
            System.Threading.Tasks.Task.Run(() => GifFrameStore.CleanupStale());
        }
    }
}
