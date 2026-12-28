using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using NoCap.Capture;
using NoCap.Editor;

namespace NoCap.Guides
{
    /// <summary>
    /// Steps mode: while a guide window collects, every capture the pipeline takes becomes that guide's next step
    /// (no auto-save, copy or editor; the guide keeps its own copy). Also routes editor saves of step pictures back.
    /// </summary>
    internal static class GuideSession
    {
        /// <summary>Open guide windows, most recently opened last.</summary>
        public static readonly List<GuideWindow> Windows = new List<GuideWindow>();

        /// <summary>The window that takes captures now, or null.</summary>
        public static GuideWindow Collector { get; private set; }

        public static event Action Changed;

        public static void SetCollector(GuideWindow w, bool on)
        {
            var old = Collector;
            if (on) Collector = w;
            else if (Collector == w) Collector = null;
            if (old != null && old != Collector) old.CollectingChanged();
            w?.CollectingChanged();
            Changed?.Invoke();
        }

        internal static void Opened(GuideWindow w) { Windows.Remove(w); Windows.Add(w); Changed?.Invoke(); }

        internal static void Closed(GuideWindow w)
        {
            Windows.Remove(w);
            if (Collector == w) Collector = null;
            Changed?.Invoke();
        }

        /// <summary>Capture pipeline hook: true when a collecting guide took the capture.</summary>
        public static bool TryTake(CaptureResult r, bool markPointer)
        {
            var w = Collector;
            if (w == null || !w.IsLoaded || r?.Image == null) return false;
            Point? click = null;
            if (markPointer)
            {
                var cursor = System.Windows.Forms.Cursor.Position;
                click = ClickPoint(r.Region, r.Image.PixelWidth, r.Image.PixelHeight, cursor, r.Info?.Mode);
            }
            string source = r.Info != null ? (!string.IsNullOrWhiteSpace(r.Info.Source) ? r.Info.Source : r.Info.WindowTitle) : r.Title;
            w.AddCapture(r.Image, click, source ?? "");
            return true;
        }

        /// <summary>Capture modes whose pointer position means "here is what was clicked or picked".</summary>
        private static readonly string[] PointerModes = { "Region", "LastRegion", "FullScreen", "ActiveWindow", "FixedRegion", "DelayedRegion" };

        /// <summary>
        /// Where the pointer was, in the captured picture's pixels, or null when it shouldn't be marked: outside the
        /// picture, on its edge (the end of a dragged rectangle) or a capture mode where the pointer means nothing.
        /// </summary>
        public static Point? ClickPoint(System.Drawing.Rectangle region, int pixelWidth, int pixelHeight, System.Drawing.Point cursor, string mode)
        {
            if (region.Width < 2 || region.Height < 2 || pixelWidth < 2 || pixelHeight < 2) return null;
            if (!string.IsNullOrEmpty(mode) && !PointerModes.Contains(mode)) return null;
            const int edge = 6;
            if (cursor.X < region.Left + edge || cursor.Y < region.Top + edge || cursor.X > region.Right - edge || cursor.Y > region.Bottom - edge) return null;
            double sx = (double)pixelWidth / region.Width, sy = (double)pixelHeight / region.Height;
            return new Point((cursor.X - region.Left) * sx, (cursor.Y - region.Top) * sy);
        }

        /// <summary>Editor hook: a saved file that is a step picture refreshes that step.</summary>
        public static void ImageSaved(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            foreach (var w in Windows.ToList()) w.ImageFileChanged(path);
        }

        /// <summary>The guide window an editor's "Add as a guide step" goes to: the collecting one, else the last opened.</summary>
        public static GuideWindow Target => Collector != null && Collector.IsLoaded ? Collector : Windows.LastOrDefault(w => w.IsLoaded);
    }
}
