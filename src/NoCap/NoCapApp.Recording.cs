using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using NoCap.Editor;
using NoCap.Recording;
using NoCap.Ui;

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
            EditorExtensions.EditGif = EditGifFromEditor;
            ActionHandlers[CaptureAction.RecordVideo] = () => _recording.Toggle(RecordingKind.Video);
            ActionHandlers[CaptureAction.RecordGif] = () => _recording.Toggle(RecordingKind.Gif);
            Exit += (s, e) => { try { _recording.StopNow(); } catch (System.Exception ex) { Log.Error("Finishing the recording at exit failed", ex); } };
            System.Threading.Tasks.Task.Run(() => GifFrameStore.CleanupStale());
        }
        internal async Task<bool> EditGifFromEditor(string path, Window owner)
        {
            RecordingResult result = null;
            try
            {
                owner.IsEnabled = false;
                result = await Task.Run(() => ImportGif(path));
                if (!owner.IsLoaded) { result.Store.Dispose(); return false; }
                var window = new TrimWindow(this, result) { Owner = owner, WindowStartupLocation = WindowStartupLocation.CenterOwner };
                owner.IsEnabled = true;
                window.ShowDialog();
                return window.SavedGifInPlace;
            }
            catch (Exception ex)
            {
                result?.Store.Dispose();
                NcDialog.Error(owner, "Couldn't edit the GIF", path, ex);
                return false;
            }
            finally { owner.IsEnabled = true; }
        }

        internal static RecordingResult ImportGif(string path)
        {
            using (var gif = GifAnimation.Open(path))
            {
                if (gif == null) throw new InvalidDataException("The file has no GIF animation.");
                var store = new GifFrameStore(gif.Width, gif.Height);
                try
                {
                    long time = 0;
                    var bytes = new byte[checked(gif.Width * gif.Height * 4)];
                    for (int i = 0; i < gif.FrameCount; i++)
                    {
                        gif.ReadFrame(i).CopyPixels(bytes, gif.Width * 4, 0);
                        if (!store.PreserveTransparency)
                            for (int a = 3; a < bytes.Length; a += 4)
                                if (bytes[a] == 0) { store.PreserveTransparency = true; break; }
                        store.Add(bytes, time);
                        time += gif.Delay(i).Ticks;
                    }
                    store.EndTime = time;
                    return new RecordingResult
                    {
                        Kind = RecordingKind.Gif, ImportedGif = true, GifTotalPlays = gif.TotalPlays, Path = path,
                        Store = store, Duration = time, Width = gif.Width, Height = gif.Height,
                        Frames = store.Count, Started = File.GetLastWriteTime(path)
                    };
                }
                catch { store.Dispose(); throw; }
            }
        }
    }
}
