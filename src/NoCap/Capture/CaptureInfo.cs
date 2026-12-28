using System;
using System.Drawing;

namespace NoCap.Capture
{
    /// <summary>What a capture came from. Filled by the capture pipeline, shown by the editor's capture-info stamp and stored by the library.</summary>
    public sealed class CaptureInfo
    {
        public DateTime Time = DateTime.Now;
        public string AppName = "";       // e.g. "Microsoft Edge"
        public string ProcessPath = "";
        public string WindowTitle = "";
        public string Url = "";           // when known (browser address bar), otherwise empty
        public Rectangle Bounds;          // screen coordinates of the captured area
        public string Monitor = "";       // device name of the monitor that holds most of Bounds
        public string Mode = "";          // CaptureAction name or "Scrolling", "Recording", ...
        public string Host = "";          // remote computer or session for Remote Desktop, ScreenConnect and the like (from the window title)

        /// <summary>What the capture is of, for file names: the remote host, else the app, else empty.</summary>
        public string Source => !string.IsNullOrWhiteSpace(Host) ? Host : AppName ?? "";
    }
}
