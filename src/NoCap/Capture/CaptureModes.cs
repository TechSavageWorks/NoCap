using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Media;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using NoCap.Ui;

namespace NoCap.Capture
{
    /// <summary>Fixed-size, multi-area and scrolling capture, delays, and opening images from a file or the clipboard.</summary>
    internal static class CaptureModes
    {
        public const string ImageFilter = "Images|*.png;*.jpg;*.jpeg;*.jpe;*.bmp;*.dib;*.gif;*.tif;*.tiff;*.ico;*.jxr;*.wdp;*.webp;*.heic|All files|*.*";

        /// <summary>Actions this area captures itself (the pipeline still delays, delivers and saves them).</summary>
        public static bool Handles(CaptureAction a) => a == CaptureAction.FixedRegion || a == CaptureAction.MultiRegion || a == CaptureAction.Scrolling || a == CaptureAction.ScrollingManual || a == CaptureAction.ScrollingAuto || a == CaptureAction.AllInOne;

        /// <summary>The action the pipeline's own switch runs for an action of this area (a delayed region is a region).</summary>
        public static CaptureAction PipelineAction(CaptureAction a) => a == CaptureAction.DelayedRegion ? CaptureAction.Region : a;

        public static int DelaySeconds(AppSettings s) => Math.Max(1, Math.Min(10, s.CaptureDelaySeconds <= 0 ? 3 : s.CaptureDelaySeconds));

        /// <summary>Seconds to count down before a capture: an explicit delay wins, a delayed region uses the setting.</summary>
        public static int EffectiveDelay(CaptureAction a, int requested, AppSettings s) =>
            requested > 0 ? Math.Min(requested, 60) : a == CaptureAction.DelayedRegion ? DelaySeconds(s) : 0;

        public static Size FixedSize(AppSettings s) => new Size(
            Math.Max(16, Math.Min(10000, s.FixedRegionWidth <= 0 ? 1280 : s.FixedRegionWidth)),
            Math.Max(16, Math.Min(10000, s.FixedRegionHeight <= 0 ? 720 : s.FixedRegionHeight)));

        public static async Task<CaptureResult> CaptureAsync(CaptureAction action, AppSettings s)
        {
            switch (action)
            {
                case CaptureAction.FixedRegion: return Pick(action, s, p => { p.Mode = PickerMode.Fixed; p.FixedSize = FixedSize(s); });
                case CaptureAction.MultiRegion:
                {
                    bool transparent = s.MultiRegionTransparent && ImageFiles.Extension(s.ImageFormat) == "png";
                    return Pick(action, s, p => { p.Mode = PickerMode.Multi; p.MultiTransparent = transparent; });
                }
                case CaptureAction.Scrolling:   // the mode chosen in Settings: you scroll (the default) or NoCap scrolls
                case CaptureAction.ScrollingManual:
                case CaptureAction.ScrollingAuto: return await ScrollAsync(s, s.IsManualScroll(action), s.OffersScrollArrows(action));
                case CaptureAction.AllInOne: return await AllInOneAsync(s);
                default: return null;
            }
        }

        /// <summary>All-in-one: shows the choice after the area is picked ("Picture", "Video", "Gif", or null to cancel). Set by the capture widget.</summary>
        public static Func<Rectangle, Task<string>> ChooseAllInOne { get; set; } = area => AllInOneChooser.AskAsync(area);
        /// <summary>All-in-one: records the picked area (set by NoCapApp; runs once this capture has finished).</summary>
        public static Action<NoCap.Recording.RecordingKind, Rectangle> RecordArea { get; set; }

        /// <summary>Pick an area once, then take it as a picture or record it as a video or GIF.</summary>
        private static async Task<CaptureResult> AllInOneAsync(AppSettings s)
        {
            CaptureResult result;
            Rectangle region;
            var pointer = CapturedPointer.Read(s.IncludeCursor);
            using (var frozen = ScreenCapture.CaptureVirtualScreen(out var vb))
            using (var picker = new RegionSelector(frozen, vb, s.ShowMagnifier))
            {
                picker.AllowMulti = false;
                picker.Prompt = "All-in-one: pick an area or window, then choose a picture, video or GIF · Esc cancels";
                if (picker.ShowDialog() != System.Windows.Forms.DialogResult.OK || picker.SelectedImage == null) return null;
                region = picker.SelectedTitle == "Desktop" ? ScreenCapture.MonitorUnderCursor() : picker.SelectedRegion;
                using (var img = picker.SelectedImage)
                    result = new CaptureResult { Image = ImageFiles.ToBitmapSource(img), Region = picker.SelectedRegion, Title = picker.SelectedTitle,
                        Pointer = pointer?.InCapture(img, picker.SelectedRegion, picker.SelectedRegions) };
                result.Info = CaptureInfoBuilder.ForWindow(picker.SelectedWindow, picker.SelectedRegion, CaptureAction.Region.ToString(), picker.SelectedTitle);
            }
            string choice = ChooseAllInOne == null ? "Picture" : await ChooseAllInOne(region);
            if (choice == "Picture") { Sound(s); return result; }
            if (choice == "Video" || choice == "Gif")
            {
                var kind = choice == "Gif" ? NoCap.Recording.RecordingKind.Gif : NoCap.Recording.RecordingKind.Video;
                var record = RecordArea;
                // after this capture ends (a recording can't start while the pipeline is busy)
                var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
                timer.Tick += (o, e) => { timer.Stop(); record?.Invoke(kind, region); };
                timer.Start();
            }
            return null;
        }

        private static CaptureResult Pick(CaptureAction action, AppSettings s, Action<RegionSelector> setup)
        {
            var pointer = CapturedPointer.Read(s.IncludeCursor);
            using (var frozen = ScreenCapture.CaptureVirtualScreen(out var vb))
            using (var picker = new RegionSelector(frozen, vb, s.ShowMagnifier))
            {
                setup(picker);
                if (picker.ShowDialog() != System.Windows.Forms.DialogResult.OK || picker.SelectedImage == null) return null;
                Sound(s);
                using (var img = picker.SelectedImage)
                {
                    bool keepAlpha = picker.Mode == PickerMode.Multi && picker.MultiTransparent;
                    var result = new CaptureResult
                    {
                        Image = keepAlpha ? CaptureGeometry.ToBgraSource(img) : ImageFiles.ToBitmapSource(img),
                        Region = picker.SelectedRegion,
                        Title = picker.SelectedTitle,
                        Pointer = pointer?.InCapture(img, picker.SelectedRegion, picker.SelectedRegions),
                    };
                    result.Info = CaptureInfoBuilder.ForWindow(picker.SelectedWindow, picker.SelectedRegion, action.ToString(), picker.SelectedTitle);
                    MultiPieces.Apply(result, img, picker.SelectedRegion, picker.SelectedRegions, picker.MultiTransparent);
                    if (action == CaptureAction.FixedRegion) // "Capture last region" repeats the frame
                        s.LastRegion = new[] { result.Region.X, result.Region.Y, result.Region.Width, result.Region.Height };
                    return result;
                }
            }
        }

        private static async Task<CaptureResult> ScrollAsync(AppSettings s, bool manual, bool arrows = false)
        {
            Rectangle area; IntPtr window; string title;
            ScrollingCapture.Outcome outcome;
            for (;;)   // Esc during the capture comes back here to pick the area again; Esc in the picker cancels
            {
                using (var frozen = ScreenCapture.CaptureVirtualScreen(out var vb, false))
                using (var picker = new RegionSelector(frozen, vb, s.ShowMagnifier))
                {
                    picker.AllowMulti = false;
                    picker.Prompt = arrows ? "Scrolling capture: click what should scroll, or drag around it; then pick a direction or just scroll · Esc cancels"
                        : manual ? "Scrolling capture: click what you'll scroll, or drag around it · Esc cancels"
                        : "Scrolling capture: click what should scroll, or drag around it · Esc cancels";
                    if (picker.ShowDialog() != System.Windows.Forms.DialogResult.OK) return null;
                    area = picker.SelectedRegion; window = picker.SelectedWindow; title = picker.SelectedTitle;
                }
                if (area.Width < 16 || area.Height < 16) return null;
                CaptureNative.FlushComposition();
                await Task.Delay(200); // the picker must be gone from the screen before the first frame
                outcome = await ScrollingCapture.RunAsync(area, window, s, manual && !arrows, arrows);
                if (outcome.PickAgain) { await Task.Delay(150); continue; }   // Esc: pick again (the preview is off the screen first)
                if (outcome.Cancelled) return null;   // the preview's Cancel
                break;
            }
            Sound(s);
            var info = CaptureInfoBuilder.ForWindow(window, area, (outcome.Manual ? CaptureAction.ScrollingManual : CaptureAction.Scrolling).ToString(), title);
            return new CaptureResult
            {
                Image = outcome.Image,
                Region = new Rectangle(area.X, area.Y, outcome.Stitch.Width, outcome.Stitch.Height),
                Title = string.IsNullOrEmpty(title) ? "Scrolling capture" : title,
                Info = info,
            };
        }

        private static void Sound(AppSettings s)
        {
            if (s.PlayCaptureSound) try { SystemSounds.Asterisk.Play(); } catch { }
        }

        // ---------------- open from file or clipboard ----------------

        /// <summary>Reads an image file at its real pixel size (96 DPI BGRA, first frame) without keeping the file open.</summary>
        public static BitmapSource LoadImageFile(string path)
        {
            var bytes = File.ReadAllBytes(path);
            using (var ms = new MemoryStream(bytes))
            {
                var decoder = BitmapDecoder.Create(ms, BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
                if (decoder.Frames.Count == 0) throw new InvalidDataException("The file has no picture in it.");
                return CaptureGeometry.Normalize(decoder.Frames[0]);
            }
        }

        /// <summary>The picture on the clipboard: PNG data (keeps transparency), a copied image file, or a plain bitmap. Null when there is none.</summary>
        /// <summary>
        /// True when the clipboard holds a picture (or a copied picture file), without decoding it, so the editor's
        /// "Open from clipboard" button can be greyed out. A busy clipboard counts as yes: the click says if not.
        /// </summary>
        public static bool ClipboardHasImage()
        {
            // Check advertised formats without opening OLE while another app is publishing pixels.
            if (IsClipboardFormatAvailable(2) || IsClipboardFormatAvailable(8) ||
                IsClipboardFormatAvailable(17) || IsClipboardFormatAvailable(PngFormat)) return true;
            if (!IsClipboardFormatAvailable(15)) return false; // CF_HDROP needs its file extensions checked.
            try
            {
                var data = System.Windows.Clipboard.GetDataObject();
                if (data == null) return false;
                if (data.GetDataPresent("PNG") || data.GetDataPresent(System.Windows.DataFormats.Bitmap) || data.GetDataPresent(System.Windows.DataFormats.Dib)) return true;
                if (data.GetDataPresent(System.Windows.DataFormats.FileDrop) && data.GetData(System.Windows.DataFormats.FileDrop) is string[] files)
                    return files.Any(f => NoCap.Editor.EditorWindow.OpenableExtensions.Contains(Path.GetExtension(f).ToLowerInvariant()) && !f.EndsWith(".nocap", StringComparison.OrdinalIgnoreCase));
                return false;
            }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException || ex is OutOfMemoryException) { return true; }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool IsClipboardFormatAvailable(uint format);

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern uint RegisterClipboardFormat(string name);

        private static readonly uint PngFormat = RegisterClipboardFormat("PNG");

        public static BitmapSource ReadClipboardImage(out string source)
        {
            source = "Clipboard";
            try
            {
                var data = System.Windows.Clipboard.GetDataObject();
                if (data != null && data.GetDataPresent("PNG") && data.GetData("PNG") is Stream png)
                {
                    using (png)
                    {
                        var frame = BitmapDecoder.Create(png, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames.FirstOrDefault();
                        if (frame != null) return CaptureGeometry.Normalize(frame);
                    }
                }
                if (System.Windows.Clipboard.ContainsFileDropList())
                {
                    StringCollection files = System.Windows.Clipboard.GetFileDropList();
                    foreach (string f in files)
                    {
                        if (!File.Exists(f)) continue;
                        try { var img = LoadImageFile(f); source = Path.GetFileName(f); return img; }
                        catch (Exception ex) { Log.Warn("Clipboard file isn't an image: " + ex.Message); }
                    }
                }
                using (var bmp = System.Windows.Forms.Clipboard.GetImage() as Bitmap)
                    if (bmp != null) return ImageFiles.ToBitmapSource(bmp);
                var wpf = System.Windows.Clipboard.ContainsImage() ? System.Windows.Clipboard.GetImage() : null;
                if (wpf != null) return CaptureGeometry.Normalize(wpf);
            }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException || ex is NotSupportedException || ex is IOException || ex is ArgumentException || ex is FileFormatException)
            {
                Log.Warn("Clipboard image unreadable: " + ex.Message);
            }
            return null;
        }

        public static void OpenFiles(NoCapApp app)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Open an image in the NoCap editor",
                Filter = ImageFilter,
                Multiselect = true,
                CheckFileExists = true,
                InitialDirectory = Directory.Exists(app.Settings.EffectiveCaptureFolder) ? app.Settings.EffectiveCaptureFolder : Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
            };
            if (dlg.ShowDialog() != true) return;
            foreach (var path in dlg.FileNames.Take(20))
            {
                try
                {
                    var image = LoadImageFile(path);
                    app.OpenEditor(new CaptureResult
                    {
                        Image = image, Title = Path.GetFileName(path),
                        Region = new Rectangle(0, 0, image.PixelWidth, image.PixelHeight),
                        Info = CaptureInfoBuilder.ForImport(CaptureAction.OpenFile.ToString(), Path.GetFileName(path), File.GetLastWriteTime(path)),
                    });
                }
                catch (Exception ex)
                {
                    Log.Error("Couldn't open " + path, ex);
                    NcDialog.Error(null, "Couldn't open that image", Path.GetFileName(path) + " isn't a picture NoCap can read, or it couldn't be opened.", ex);
                }
            }
        }

        public static void OpenClipboard(NoCapApp app)
        {
            var image = ReadClipboardImage(out string source);
            if (image == null)
            {
                NcDialog.Show(null, "No picture on the clipboard", "Copy an image or an image file first, then try again.", null, "OK", null, false, DialogKind.Info);
                return;
            }
            app.OpenEditor(new CaptureResult
            {
                Image = image, Title = source == "Clipboard" ? "From the clipboard" : source,
                Region = new Rectangle(0, 0, image.PixelWidth, image.PixelHeight),
                Info = CaptureInfoBuilder.ForImport(CaptureAction.OpenClipboard.ToString(), source, DateTime.Now),
            });
        }
    }
}
