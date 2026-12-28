using System;
using System.Printing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NoCap.Output
{
    /// <summary>Where a picture goes on a page or slide.</summary>
    internal static class PrintLayout
    {
        /// <summary>
        /// Fits w x h inside an area of areaW x areaH scaled by fill (1 = the whole area), keeping the aspect ratio, centred.
        /// With allowEnlarge false a picture smaller than the area keeps its size.
        /// </summary>
        public static Rect FitInside(double w, double h, double areaW, double areaH, double fill, bool allowEnlarge)
        {
            if (w <= 0 || h <= 0 || areaW <= 0 || areaH <= 0) return new Rect(0, 0, Math.Max(0, areaW), Math.Max(0, areaH));
            double scale = Math.Min(areaW * fill / w, areaH * fill / h);
            if (!allowEnlarge) scale = Math.Min(1, scale);
            double sw = w * scale, sh = h * scale;
            return new Rect((areaW - sw) / 2, (areaH - sh) / 2, sw, sh);
        }

        /// <summary>Fits a picture to a printable area (offset inside the page), enlarging small pictures to fill it.</summary>
        public static Rect FitToArea(double w, double h, Rect area)
        {
            var r = FitInside(w, h, area.Width, area.Height, 1, true);
            r.Offset(area.X, area.Y);
            return r;
        }

        public static bool WantsLandscape(int width, int height) => width > height;
    }

    internal static class Printing
    {
        /// <summary>Shows the print dialog (landscape preselected for wide pictures) and prints the picture fitted and centred.</summary>
        public static bool Print(BitmapSource image, string title)
        {
            var dlg = new PrintDialog { UserPageRangeEnabled = false };
            try
            {
                if (dlg.PrintTicket != null)
                    dlg.PrintTicket.PageOrientation = PrintLayout.WantsLandscape(image.PixelWidth, image.PixelHeight) ? PageOrientation.Landscape : PageOrientation.Portrait;
            }
            catch (Exception ex) { Log.Warn("Print orientation not set: " + ex.Message); }
            if (dlg.ShowDialog() != true) return false;

            double pageW = dlg.PrintableAreaWidth, pageH = dlg.PrintableAreaHeight;
            var area = new Rect(0, 0, pageW, pageH);
            try
            {
                var caps = dlg.PrintQueue.GetPrintCapabilities(dlg.PrintTicket);
                var ia = caps?.PageImageableArea;
                if (ia != null && ia.ExtentWidth > 0 && ia.ExtentHeight > 0)
                {
                    double ox = ia.OriginWidth, oy = ia.OriginHeight, ew = ia.ExtentWidth, eh = ia.ExtentHeight;
                    // capabilities can describe the portrait sheet while the ticket is landscape
                    if ((ew > eh) != (pageW > pageH)) { var t = ox; ox = oy; oy = t; t = ew; ew = eh; eh = t; }
                    area = Rect.Intersect(new Rect(ox, oy, ew, eh), new Rect(0, 0, pageW, pageH));
                    if (area.IsEmpty) area = new Rect(0, 0, pageW, pageH);
                }
            }
            catch (Exception ex) { Log.Warn("Printable area unknown, using the whole page: " + ex.Message); }

            var rect = PrintLayout.FitToArea(image.PixelWidth, image.PixelHeight, area);
            var visual = new DrawingVisual();
            RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
            using (var dc = visual.RenderOpen()) dc.DrawImage(image, rect);
            dlg.PrintVisual(visual, string.IsNullOrWhiteSpace(title) ? "NoCap capture" : title);
            Log.Info("Printed " + image.PixelWidth + "x" + image.PixelHeight + " on " + dlg.PrintQueue?.FullName);
            return true;
        }
    }
}
