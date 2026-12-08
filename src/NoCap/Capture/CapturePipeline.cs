using System;
using System.Collections.Generic;
using System.Drawing;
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
                Deliver(result);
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
                        bmp = (Bitmap)picker.SelectedImage.Clone();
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

        private void Deliver(CaptureResult r)
        {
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
            if (s.AutoSave)
            {
                try
                {
                    r.SavedPath = ImageFiles.NextCapturePath(s, DateTime.Now, r.Info);
                    ImageFiles.Write(r.Image, r.SavedPath, s.JpegQuality);
                    if (editable.Count > 0 && CaptureEditHistory.Supports(r.SavedPath, stillGif: true))
                    {
                        try
                        {
                            ProjectFile.Save(CaptureEditHistory.PathFor(r.SavedPath), r.EditableImage,
                                editable, r.Info, r.Title,
                                imageHash: CaptureEditHistory.Fingerprint(r.SavedPath));
                        }
                        catch (Exception ex) { Log.Warn("Could not save the editable pointer and areas: " + ex.Message); }
                    }
                    Log.Info("Saved capture " + r.Image.PixelWidth + "x" + r.Image.PixelHeight + " to " + r.SavedPath);
                }
                catch (Exception ex)
                {
                    Log.Error("Auto-save failed", ex);
                    r.SavedPath = null;
                    _app.Tray?.Balloon("Couldn't save the capture", "Check the capture folder in Settings. The image is still in the editor and clipboard.", true);
                }
            }
            if (r.SavedPath != null)
            {
                try { Captured?.Invoke(r.SavedPath, r.Info ?? new CaptureInfo { Time = DateTime.Now, Bounds = r.Region, WindowTitle = r.Title ?? "" }); }
                catch (Exception ex) { Log.Warn("Capture hook failed: " + ex.Message); }
            }
            if (s.CopyToClipboard) r.Copied = ClipboardHelper.TrySetImage(r.Image);
            _app.SaveSettingsSoon();

            if (s.OpenEditor) _app.OpenEditor(r);
            else if (r.SavedPath != null) _app.Tray?.Balloon("Capture saved", r.SavedPath + (r.Copied ? "\nAlso copied to the clipboard." : ""), false);

            Output.Outputs.AfterCapture(r); // output area: optional print / open with after each capture
            if (extras?.Share != null)
            {
                try { extras.Share(r); }
                catch (Exception ex) { Log.Warn("Capture share failed: " + ex.Message); }
            }
        }
    }
}
