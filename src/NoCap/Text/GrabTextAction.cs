using System;
using System.Drawing;
using System.Threading.Tasks;
using NoCap.Ui;

namespace NoCap.Text
{
    /// <summary>Grab text: pick a region the same way a region capture does, recognise it, copy the text and show it.</summary>
    internal static class GrabTextAction
    {
        private static bool _busy;

        public static async void Run(NoCapApp app)
        {
            if (_busy || app.IsCapturing) return;
            _busy = true;
            try
            {
                await Task.Delay(120); // let a menu or the tray balloon disappear first
                var s = app.Settings;
                Bitmap picked = null;
                Rectangle region;
                using (var frozen = ScreenCapture.CaptureVirtualScreen(out var vb, false))
                using (var picker = new RegionSelector(frozen, vb, s.ShowMagnifier))
                {
                    picker.Text = "NoCap grab text";
                    if (picker.ShowDialog() != System.Windows.Forms.DialogResult.OK || picker.SelectedImage == null) return;
                    picked = (Bitmap)picker.SelectedImage.Clone();
                    region = picker.SelectedRegion;
                }
                System.Windows.Media.Imaging.BitmapSource image;
                using (picked) image = ImageFiles.ToBitmapSource(picked);

                var result = await TextRecognizer.RecognizeAsync(image);
                string text = result.ToText(s.GrabTextKeepLineBreaks);
                var estimate = FontMatch.EstimateAsync(image, result);
                var match = s.GrabTextMatchFont ? await estimate : null;
                bool copied = text.Length > 0 && await GrabTextWindow.CopyAsync(text, s.GrabTextMatchFont ? match : null);
                Log.Info("Grab text: " + result.Lines.Count + " lines from " + region.Width + "x" + region.Height);
                var w = new GrabTextWindow(result, s, app.SaveSettingsSoon, region, copied, match, estimate);
                w.Show();
                w.Activate();
            }
            catch (Exception ex)
            {
                Log.Error("Grab text failed", ex);
                NcDialog.Error(null, "Couldn't read the text", "NoCap couldn't recognise text in that area. The details below are also in the log.", ex);
            }
            finally { _busy = false; }
        }
    }
}
