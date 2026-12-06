using System;
using System.Linq;
using System.Windows;
using System.Windows.Threading;
using NoCap.Capture;
using NoCap.Recording;

namespace NoCap
{
    /// <summary>The capture widget (Capture/CaptureWidgetWindow.cs): opens at start when Settings > Capture says so, from the tray and from the editor's Capture menu.</summary>
    internal sealed partial class NoCapApp
    {
        private CaptureWidgetWindow _captureWidget;

        /// <summary>The open capture widget, or null (test hook).</summary>
        internal CaptureWidgetWindow CaptureWidgetWindow => _captureWidget;

        partial void InitCaptureWidget()
        {
            CaptureModes.RecordArea = RecordArea;
            NoCap.Editor.EditorWindow.OpenCaptureWidget = () => ShowCaptureWidget(activate: true);
            if (Tray != null)
            {
                var item = new System.Windows.Forms.ToolStripMenuItem("Open the capture widget");
                item.Click += (s, e) => ShowCaptureWidget(activate: true);
                Tray.AddSettingsItem(item);
            }
            if (!Environment.GetCommandLineArgs().Contains("--self-test") && Settings.CaptureWidget)
                Dispatcher.BeginInvoke(new Action(() => ShowCaptureWidget(activate: false)), DispatcherPriority.ApplicationIdle);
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
        public void ShowCaptureWidget(bool activate)
        {
            if (_captureWidget == null)
            {
                var w = new CaptureWidgetWindow(Settings, CaptureWidgetHost());
                w.Closed += (s, e) => { if (ReferenceEquals(_captureWidget, w)) _captureWidget = null; };
                _captureWidget = w;
                w.Show();
            }
            if (activate) _captureWidget.Bring();
        }

        /// <summary>Settings > Capture: open the widget at start (and now), or not (and close it).</summary>
        public void SetCaptureWidget(bool on)
        {
            Settings.CaptureWidget = on;
            SaveSettingsSoon();
            if (on) ShowCaptureWidget(activate: false);
            else _captureWidget?.Close();
        }
    }
}
