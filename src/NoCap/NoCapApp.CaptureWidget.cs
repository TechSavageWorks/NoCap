using NoCap.Capture;
using NoCap.Recording;

namespace NoCap
{
    /// <summary>The capture widget (Capture/CaptureWidgetWindow.cs): opens on demand from the tray, Settings, or the editor.</summary>
    internal sealed partial class NoCapApp
    {
        private CaptureWidgetWindow _captureWidget;

        /// <summary>The open capture widget, or null (test hook).</summary>
        internal CaptureWidgetWindow CaptureWidgetWindow => _captureWidget;

        partial void InitCaptureWidget()
        {
            CaptureModes.RecordArea = RecordArea;
            NoCap.Editor.EditorWindow.OpenCaptureWidget = ShowCaptureWidget;
        }

        /// <summary>The widget's link to the app.</summary>
        internal CaptureWidgetHost CaptureWidgetHost() => new CaptureWidgetHost
        {
            Capture = (a, delay, extras) => Capture(a, delay, extras),
            Record = (kind, area) =>
            {
                if (area.HasValue) RecordArea(kind, area.Value);
                else Capture(kind == RecordingKind.Gif ? CaptureAction.RecordGif : CaptureAction.RecordVideo);
            },
            VideoAvailable = () => { try { return MediaFoundation.Check().CanRecordVideo; } catch { return false; } },
            Busy = () => IsCapturing || IsRecording,
            RunPreset = RunPreset,
            OpenEditor = OpenEditorWindow,
            OpenLibrary = () => Capture(CaptureAction.OpenLibrary),
            OpenSettings = page => ShowSettings(page),
            Save = SaveSettingsSoon,
        };

        /// <summary>Opens the capture widget, or brings it forward.</summary>
        public void ShowCaptureWidget()
        {
            if (_captureWidget == null)
            {
                var w = new CaptureWidgetWindow(Settings, CaptureWidgetHost());
                w.Closed += (s, e) => { if (ReferenceEquals(_captureWidget, w)) _captureWidget = null; };
                _captureWidget = w;
                w.Show();
            }
            _captureWidget.Bring();
        }

    }
}
