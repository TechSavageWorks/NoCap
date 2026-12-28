using System;
using System.Linq;
using System.Windows.Threading;
using NoCap.Capture;

namespace NoCap
{
    /// <summary>The capture bar (Capture/CaptureBarWindow.cs): on by default, switched in Settings > Capture, the tray or the bar's own menu.</summary>
    internal sealed partial class NoCapApp
    {
        private CaptureBarWindow _captureBar;
        private System.Windows.Forms.ToolStripMenuItem _captureBarItem;

        /// <summary>The open capture bar, or null (test hook).</summary>
        internal CaptureBarWindow CaptureBarWindow => _captureBar;

        partial void InitCaptureBar()
        {
            if (Tray != null)
            {
                _captureBarItem = new System.Windows.Forms.ToolStripMenuItem("Show the capture bar");
                _captureBarItem.Click += (s, e) => SetCaptureBar(!Settings.CaptureBar);
                Tray.TrayMenu.Opening += (s, e) => _captureBarItem.Checked = Settings.CaptureBar;
                Tray.AddSettingsItem(_captureBarItem);
            }
            if (!Environment.GetCommandLineArgs().Contains("--self-test"))
                Dispatcher.BeginInvoke(new Action(ApplyCaptureBar), DispatcherPriority.ApplicationIdle);
        }

        /// <summary>Turns the capture bar on or off and saves the choice.</summary>
        public void SetCaptureBar(bool on)
        {
            Settings.CaptureBar = on;
            SaveSettingsSoon();
            ApplyCaptureBar();
        }

        /// <summary>Shows, updates or closes the capture bar to match the settings.</summary>
        public void ApplyCaptureBar()
        {
            if (!Settings.CaptureBar)
            {
                _captureBar?.Close();
                _captureBar = null;
                return;
            }
            if (_captureBar != null) { _captureBar.Refresh(); return; }
            var bar = new CaptureBarWindow(Settings, new CaptureBarHost
            {
                Capture = (a, delay) => Capture(a, delay),
                CanRun = a => a != CaptureAction.RecordVideo && a != CaptureAction.RecordGif && a != CaptureAction.GrabText || ActionHandlers.ContainsKey(a),
                Busy = () => IsCapturing || IsRecording,
                OpenEditor = OpenEditorWindow,
                OpenLibrary = () => Capture(CaptureAction.OpenLibrary),
                OpenSettings = () => ShowSettings("capture"),
                OpenFolder = OpenCaptureFolder,
                OpenFile = path => NoCap.Editor.EditorWindow.OpenPath(path, Settings, SaveSettingsSoon),
                Save = SaveSettingsSoon,
                TurnOff = () =>
                {
                    SetCaptureBar(false);
                    Tray?.Balloon("Capture bar hidden", "Bring it back from the tray menu (Show the capture bar) or Settings > Capture.", false);
                },
            });
            bar.Closed += (s, e) => { if (ReferenceEquals(_captureBar, bar)) _captureBar = null; };
            _captureBar = bar;
            bar.Show();
        }
    }
}
