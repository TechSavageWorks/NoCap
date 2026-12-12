using System;
using System.Collections.Generic;
using System.Drawing;
using System.Diagnostics;
using System.Linq;
using System.Media;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using NoCap.Capture;
using NoCap.Editor;
using NoCap.Ui;

namespace NoCap
{
    internal sealed class CaptureResult
    {
        public BitmapSource Image;
        public BitmapSource EditableImage;
        public Annotation Pointer;
        /// <summary>A capture of several areas: one picture piece per area over EditableImage (a blank canvas), so each stays editable.</summary>
        public List<Annotation> Pieces;
        public Rectangle Region;
        public string Title;
        public string SavedPath;
        public bool Copied;
        internal string SavedHash;   // the freshly written image, already verified for editor autosave
        public CaptureInfo Info;    // where the capture came from (filled for every capture)
    }

    /// <summary>What to do to one capture besides the settings (the capture widget's Effects and Share).</summary>
    internal sealed class CaptureExtras
    {
        /// <summary>Changes the picture before it's saved, copied or opened (a picture template).</summary>
        public Func<BitmapSource, (BitmapSource Image, System.Windows.Point Offset)> Effect;
        /// <summary>Runs last, with the saved capture (a Send to destination).</summary>
        public Action<CaptureResult> Share;
    }

    /// <summary>Takes a capture, then auto-saves, copies and opens the editor as the settings say.</summary>
    internal sealed class CapturePipeline
    {
        private readonly NoCapApp _app;
        private bool _busy;
        public bool IsBusy => _busy;

        public CapturePipeline(NoCapApp app) { _app = app; }

        /// <summary>Called after a capture is auto-saved (file path, what it came from). The library indexes it.</summary>
        public static Action<string, CaptureInfo> Captured { get; set; }

        /// <summary>Guides area: a guide that collects steps takes the capture (it keeps its own copy). True = nothing else happens to it.</summary>
        public static Func<CaptureResult, bool> TakeCapture { get; set; }

        public async void Run(CaptureAction action, int delaySeconds = 0, CapturePreset preset = null, CaptureExtras extras = null)
        {
            if (_busy)
            {
                // a second press while a capture is open brings it to the front (it may have opened behind another window)
                Log.Info("Capture already in progress; " + action + " press brings it forward");
                RegionSelector.BringOpenToFront();
                return;
            }
            _busy = true;
            _extras = extras;
            _effective = preset?.ApplyTo(_app.Settings);   // a preset changes these settings for this capture only
            try
            {
                int delay = CaptureModes.EffectiveDelay(action, delaySeconds, Effective);
                if (delay > 0) { if (!await DelayCountdown.WaitAsync(delay)) return; }
                else await Task.Delay(120); // let a menu or the tray balloon disappear first
                var result = CaptureModes.Handles(action) ? await CaptureModes.CaptureAsync(action, Effective) : Capture(CaptureModes.PipelineAction(action));
                if (result == null) return;
                if (result.Info == null) result.Info = CaptureInfoBuilder.ForResult(action, result);
                await DeliverAsync(result);
            }
            catch (Exception ex)
            {
                Log.Error("Capture failed", ex);
                NcDialog.Error(null, "Capture failed", "NoCap couldn't take that screenshot. The details below are also in the log.", ex);
            }
            finally
            {
                if (_effective?.LastRegion != null) _app.Settings.LastRegion = _effective.LastRegion;
                _effective = null;
                _extras = null;
                _busy = false;
            }
        }

        private AppSettings _effective;
        private CaptureExtras _extras;
        private AppSettings Effective => _effective ?? _app.Settings;

        private CaptureResult Capture(CaptureAction action)
        {
            var s = Effective;
            var pointer = CapturedPointer.Read(s.IncludeCursor);
            IList<Rectangle> selected = null;
            Bitmap bmp = null; Rectangle region = Rectangle.Empty; string title = ""; bool multiTransparent = false;
            switch (action)
            {
                case CaptureAction.Region:
                {
                    using (var frozen = ScreenCapture.CaptureVirtualScreen(out var vb))
                    using (var picker = new RegionSelector(frozen, vb, s.ShowMagnifier))
                    {
                        if (picker.ShowDialog() != System.Windows.Forms.DialogResult.OK || picker.SelectedImage == null) return null;
                        bmp = picker.SelectedImage;  // the picker transfers ownership; no second full-size copy
                        region = picker.SelectedRegion;
                        title = picker.SelectedTitle;
                        selected = picker.SelectedRegions.ToList();
                        multiTransparent = picker.MultiTransparent;
                    }
                    s.LastRegion = new[] { region.X, region.Y, region.Width, region.Height };
                    break;
                }
                case CaptureAction.LastRegion:
                {
                    var lr = s.LastRegion;
                    if (lr == null || lr.Length != 4 || lr[2] < 2 || lr[3] < 2) return Capture(CaptureAction.Region);
                    region = Rectangle.Intersect(new Rectangle(lr[0], lr[1], lr[2], lr[3]), ScreenCapture.VirtualScreen);
                    if (region.Width < 2 || region.Height < 2) return Capture(CaptureAction.Region);
                    bmp = ScreenCapture.CaptureRect(region, false);
                    break;
                }
                case CaptureAction.FullScreen:
                    region = s.FullScreenScope == "AllMonitors" ? ScreenCapture.VirtualScreen : ScreenCapture.MonitorUnderCursor();
                    bmp = ScreenCapture.CaptureRect(region, false);
                    title = "Full screen";
                    break;
                case CaptureAction.ActiveWindow:
                    region = ScreenCapture.ForegroundWindowBounds(out title);
                    if (region.Width < 2 || region.Height < 2) region = ScreenCapture.MonitorUnderCursor();
                    bmp = ScreenCapture.CaptureRect(region, false);
                    break;
            }
            if (bmp == null) return null;
            using (bmp)
            {
                if (s.PlayCaptureSound) try { SystemSounds.Asterisk.Play(); } catch { }
                var result = new CaptureResult { Image = ImageFiles.ToBitmapSource(bmp), Region = region, Title = title, Pointer = pointer?.InCapture(bmp, region, selected) };
                MultiPieces.Apply(result, bmp, region, selected, multiTransparent);
                return result;
            }
        }

        /// <summary>The items that open as markup instead of being flattened: the areas of a multi-area capture, then the pointer.</summary>
        internal static List<Annotation> EditableItems(CaptureResult r)
        {
            var items = new List<Annotation>();
            if (r.Pieces != null && r.EditableImage != null) items.AddRange(r.Pieces);
            if (r.Pointer != null) items.Add(r.Pointer);
            return items;
        }

        internal async Task DeliverAsync(CaptureResult r)
        {
            var delivery = Stopwatch.StartNew();
            var s = Effective;
            var extras = _extras;
            if (extras?.Effect != null)
            {
                r.Pieces = null; r.EditableImage = null;   // an effect changes the flat picture, so the areas go in as one
                try
                {
                    var effect = extras.Effect(r.Image);
                    if (effect.Image != null)
                    {
                        r.Image = effect.Image;
                        if (r.Pointer != null)
                        {
                            r.Pointer.A += (System.Windows.Vector)effect.Offset;
                            r.Pointer.B += (System.Windows.Vector)effect.Offset;
                        }
                    }
                }
                catch (Exception ex) { Log.Warn("Capture effect failed: " + ex.Message); }
            }
            var editable = EditableItems(r);
            if (editable.Count > 0)
            {
                if (r.EditableImage == null) r.EditableImage = r.Image;
                var document = new EditorDocument { Image = r.EditableImage };
                document.Items.AddRange(editable);
                r.Image = EditorWindow.RenderDocument(document);
            }
            else r.EditableImage = null;
            try { if (TakeCapture?.Invoke(r) == true) return; }
            catch (Exception ex) { Log.Warn("Guide capture hook failed: " + ex.Message); }
            // The PNG (and optional edit history) and the clipboard are independent. Both use frozen
            // images, and neither should block the dispatcher or sit in line behind the other.
            if (!r.Image.IsFrozen) r.Image.Freeze();
            if (r.EditableImage != null && !r.EditableImage.IsFrozen) r.EditableImage.Freeze();
            bool wantEditor = s.OpenEditor, wantSave = s.AutoSave, wantCopy = s.CopyToClipboard;
            var save = wantSave ? SaveCaptureAsync(r, s, editable) : null;
            var copy = wantCopy ? StartClipboardCopy(r.Image) : null;
            long saveMs = 0, copyMs = 0;
            if (save != null)
            {
                try
                {
                    var saved = await save;
                    r.SavedPath = saved.Path;
                    r.SavedHash = saved.Hash;
                    saveMs = saved.Elapsed;
                }
                catch (Exception ex)
                {
                    Log.Error("Auto-save failed", ex);
                    _app.Tray?.Balloon("Couldn't save the capture", "Check the capture folder in Settings. NoCap will still open or copy the picture as configured.", true);
                }
            }
            if (r.SavedPath != null)
            {
                try { Captured?.Invoke(r.SavedPath, r.Info ?? new CaptureInfo { Time = DateTime.Now, Bounds = r.Region, WindowTitle = r.Title ?? "" }); }
                catch (Exception ex) { Log.Warn("Capture hook failed: " + ex.Message); }
            }
            if (copy != null)
            {
                try { (r.Copied, copyMs) = await copy; }
                catch (Exception ex) { Log.Warn("Capture clipboard copy failed: " + ex.Message); }
            }
            _app.SaveSettingsSoon();

            var editorStart = delivery.ElapsedMilliseconds;
            if (wantEditor) _app.OpenEditor(r);
            else if (r.SavedPath != null) _app.Tray?.Balloon("Capture saved", r.SavedPath + (r.Copied ? "\nAlso copied to the clipboard." : ""), false);

            long readyMs = delivery.ElapsedMilliseconds;
            if (readyMs >= 500)
                Log.Info($"Capture delivery: {r.Image.PixelWidth}x{r.Image.PixelHeight}, {readyMs} ms from image ready (save {saveMs} ms, clipboard {copyMs} ms, show {readyMs - editorStart} ms)");
            Output.Outputs.AfterCapture(r); // output area: optional print / open with after each capture
            if (extras?.Share != null)
            {
                try { extras.Share(r); }
                catch (Exception ex) { Log.Warn("Capture share failed: " + ex.Message); }
            }
        }

        internal static Task<(string Path, string Hash, long Elapsed)> SaveCaptureAsync(CaptureResult r, AppSettings settings, IList<Annotation> editable)
        {
            // Read settings on the dispatcher; changing a preference mid-save only affects the next capture.
            string folder = settings.EffectiveCaptureFolder, format = settings.ImageFormat, pattern = settings.FileNamePattern;
            bool monthly = settings.MonthlySubfolders;
            int quality = settings.JpegQuality;
            DateTime time = DateTime.Now;
            return Task.Run(() =>
            {
                var clock = Stopwatch.StartNew();
                string path = ImageFiles.NextCapturePath(folder, monthly, format, pattern, time, r.Info);
                ImageFiles.Write(r.Image, path, quality);
                string hash = null;
                try
                {
                    // One read, reused by the editor and the editable sidecar. A history failure must not
                    // turn a successful image write into a failed capture.
                    if (CaptureEditHistory.Supports(path, stillGif: editable.Count > 0))
                    {
                        hash = CaptureEditHistory.Fingerprint(path);
                        if (editable.Count > 0)
                            ProjectFile.Save(CaptureEditHistory.PathFor(path), r.EditableImage, editable, r.Info, r.Title, imageHash: hash);
                    }
                }
                catch (Exception ex)
                {
                    if (!CaptureEditHistory.Supports(path)) hash = null;
                    Log.Warn("Could not prepare the capture's edit history: " + ex.Message);
                }
                Log.Info("Saved capture " + r.Image.PixelWidth + "x" + r.Image.PixelHeight + " to " + path);
                return (path, hash, clock.ElapsedMilliseconds);
            });
        }

        internal static Task<(bool Copied, long Elapsed)> StartClipboardCopy(BitmapSource image)
        {
            // Clipboard.SetDataObject with copy enabled flushes the WPF IDataObject before returning; it requires STA, not a pool thread.
            var done = new TaskCompletionSource<(bool Copied, long Elapsed)>(TaskCreationOptions.RunContinuationsAsynchronously);
            var worker = new System.Threading.Thread(() =>
            {
                try
                {
                    var clock = Stopwatch.StartNew();
                    bool copied = ClipboardHelper.TrySetImage(image);
                    done.SetResult((copied, clock.ElapsedMilliseconds));
                }
                catch (Exception ex) { done.SetException(ex); }
            }) { IsBackground = true, Name = "NoCap capture clipboard" };
            worker.SetApartmentState(System.Threading.ApartmentState.STA);
            worker.Start();
            return done.Task;
        }

    }
}
