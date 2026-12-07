using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NoCap.Capture;
using NoCap.Ui;

namespace NoCap.Editor
{
    /// <summary>
    /// The editor as its own app: opens without a capture (a blank "New image" that gives way to the first real image),
    /// takes images dropped on it or pasted, and can start a capture that comes back here as a tab.
    /// </summary>
    internal sealed partial class EditorWindow
    {
        /// <summary>Starts a capture (set by NoCapApp). Null in the self-test, where the Capture button stays hidden.</summary>
        public static Action<CaptureAction> StartCapture { get; set; }
        /// <summary>Opens (or brings forward) the Library window (set by NoCapApp; the toolbar's Library button).</summary>
        public static Action OpenLibrary { get; set; }
        /// <summary>Opens the capture widget (set by NoCapApp; the Capture menu's last item).</summary>
        public static Action OpenCaptureWidget { get; set; }
        /// <summary>True while a capture is being taken (set by NoCapApp).</summary>
        public static Func<bool> CaptureBusy { get; set; }

        internal static readonly string[] OpenableExtensions = { ".nocap", ".png", ".jpg", ".jpeg", ".jpe", ".bmp", ".dib", ".gif", ".tif", ".tiff", ".ico", ".wdp", ".jxr" };

        private DispatcherTimer _restoreAfterCapture;
        private System.Windows.Controls.Button _captureButton;
        public bool CaptureButtonShown => _captureButton != null && _captureButton.Visibility == Visibility.Visible;
        internal int LastCaptureRequest = -1;   // self-test: the CaptureAction the Capture menu asked for

        /// <summary>A white picture to start from when the editor opens on its own.</summary>
        internal static BitmapSource BlankImage(int width = 800, int height = 500)
        {
            var wb = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgra32, null);
            var px = new byte[width * height * 4];
            for (int i = 0; i < px.Length; i++) px[i] = 255;
            wb.WritePixels(new Int32Rect(0, 0, width, height), px, width * 4, 0);
            wb.Freeze();
            return wb;
        }

        /// <summary>Opens the editor without capturing: brings an open editor forward, otherwise a new window with a blank image.</summary>
        public static EditorWindow OpenStandalone(AppSettings settings, Action saveSettings)
        {
            var open = FindOpenEditor(null);
            if (open != null) { open.BringWindowToFront(); return open; }
            var w = new EditorWindow(BlankImage(), null, "New image", settings, saveSettings);
            w._doc.Blank = true;
            w.Show();
            w.BringWindowToFront();
            return w;
        }

        /// <summary>A new blank image in its own tab (Ctrl+N).</summary>
        public EditorDocument NewImage()
        {
            var d = AddTab(BlankImage(), null, "New image", null);
            d.Blank = true;
            return d;
        }

        /// <summary>Removes the untouched blank tab once something real is open, so opening a file doesn't leave an empty tab behind.</summary>
        private void DropUntouchedBlank(EditorDocument keep)
        {
            foreach (var d in _docs.Where(d => d != keep && d.Blank && !d.Dirty && d.Items.Count == 0 && d.UndoStack.Count == 0).ToList())
                _docs.Remove(d);
        }

        public int TabCount => _docs.Count;
        public bool CurrentIsBlank => _doc.Blank;

        // ---------- drop and paste ----------

        private void InitDropAndPaste()
        {
            AllowDrop = true;
            PreviewDragOver += (s, e) =>
            {
                bool image = DroppedFiles(e.Data).Count > 0 || e.Data.GetDataPresent("PNG") || e.Data.GetDataPresent(DataFormats.Bitmap);
                e.Effects = image && (e.AllowedEffects & DragDropEffects.Copy) != 0 ? DragDropEffects.Copy : DragDropEffects.None;
                e.Handled = true;
            };
            PreviewDrop += (s, e) =>
            {
                e.Handled = true;
                e.Effects = ImportDrop(e.Data) ? DragDropEffects.Copy : DragDropEffects.None;
            };
        }

        internal bool ImportDrop(IDataObject data)
        {
            var files = DroppedFiles(data);
            if (files.Count > 0)
            {
                foreach (var file in files) OpenFileWithErrors(file);
                BringWindowToFront();
                return true;
            }

            try
            {
                BitmapSource image = null;
                if (data.GetDataPresent("PNG") && data.GetData("PNG") is Stream png)
                {
                    if (png.CanSeek) png.Position = 0;
                    image = BitmapDecoder.Create(png, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames.FirstOrDefault();
                }
                if (image == null) image = data.GetData(DataFormats.Bitmap) as BitmapSource;
                if (image == null) return false;
                AddImported(image, "Dropped image", "Drop");
                BringWindowToFront();
                return true;
            }
            catch (Exception ex)
            {
                Log.Warn("Couldn't import a dropped image: " + ex.Message);
                Flash("Couldn't open the dropped image");
                return false;
            }
        }

        internal static List<string> DroppedFiles(IDataObject data)
        {
            var list = new List<string>();
            try
            {
                if (data?.GetData(DataFormats.FileDrop) is string[] files)
                    list.AddRange(files.Where(f => OpenableExtensions.Contains(Path.GetExtension(f).ToLowerInvariant()) && File.Exists(f)));
            }
            catch (Exception ex) { Log.Warn("Reading dropped files failed: " + ex.Message); }
            return list;
        }

        /// <summary>Ctrl+V: the clipboard picture (or copied image file) opens as a new tab.</summary>
        internal bool PasteAsTab()
        {
            var image = CaptureModes.ReadClipboardImage(out string source);
            if (image == null) { Flash("No picture on the clipboard"); return false; }
            AddImported(image, source == "Clipboard" ? "From the clipboard" : source, CaptureAction.OpenClipboard.ToString(), source);
            return true;
        }

        private void AddImported(BitmapSource image, string title, string mode, string source = null)
        {
            var info = CaptureInfoBuilder.ForImport(mode, source ?? title, DateTime.Now);
            AddTab(image, null, title, info);
        }

        // ---------- capture from the editor ----------

        private void ShowCaptureMenu(UIElement anchor)
        {
            var m = new PopupMenu(anchor);
            m.Item("Region", () => CaptureFromHere(CaptureAction.Region), Icons.Camera, null);
            m.Item("Last region", () => CaptureFromHere(CaptureAction.LastRegion));
            m.Item("Full screen", () => CaptureFromHere(CaptureAction.FullScreen));
            m.Item("Region after a delay", () => CaptureFromHere(CaptureAction.DelayedRegion));
            m.Item("Scrolling capture", () => CaptureFromHere(CaptureAction.Scrolling));
            var other = NoCap.Capture.CaptureModesTray.OtherScrollAction(_settings);
            m.Item(HotkeyManager.Describe(other), () => CaptureFromHere(other));
            if (OpenCaptureWidget != null) { m.Separator(); m.Item("Capture widget...", () => OpenCaptureWidget(), CaptureBarWindow.RegionGlyph, null); }
            m.Show();
        }

        /// <summary>Steps the editor out of the way, takes the capture, and comes back (the capture joins as a tab when tabs are on).</summary>
        internal void CaptureFromHere(CaptureAction action)
        {
            LastCaptureRequest = (int)action;
            var start = StartCapture;
            if (start == null) return;
            CommitText();
            WindowState = WindowState.Minimized;
            var started = DateTime.UtcNow;
            bool sawBusy = false;
            _restoreAfterCapture?.Stop();
            _restoreAfterCapture = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            _restoreAfterCapture.Tick += (s, e) =>
            {
                bool busy = CaptureBusy?.Invoke() == true;
                sawBusy |= busy;
                if (busy || (!sawBusy && (DateTime.UtcNow - started).TotalSeconds < 2)) return;
                _restoreAfterCapture.Stop();
                if (!_closing && WindowState == WindowState.Minimized) BringWindowToFront();   // cancelled, or opened in its own window
            };
            // let the minimise animation finish so the editor isn't in the picture
            var go = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            go.Tick += (s, e) => { go.Stop(); start(action); _restoreAfterCapture.Start(); };
            go.Start();
        }
    }
}
