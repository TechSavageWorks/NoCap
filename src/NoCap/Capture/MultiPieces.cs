using System.Collections.Generic;
using System.Drawing;
using System.Windows.Media.Imaging;
using NoCap.Editor;

namespace NoCap.Capture
{
    /// <summary>
    /// A capture of several areas opens in the editor as one picture piece per area over a blank canvas (white or
    /// see-through), so each area can still be moved, resized or deleted on its own. The saved and copied picture is
    /// the same as the flat one: the pieces sit where the areas were.
    /// </summary>
    internal static class MultiPieces
    {
        /// <summary>The blank canvas and one piece per area. composed is the flat multi-area picture whose top-left is
        /// at bounds.Location on screen; regions are the picked areas in screen pixels. Null with fewer than two areas.</summary>
        public static (BitmapSource Canvas, List<Annotation> Pieces)? Split(Bitmap composed, Rectangle bounds, IList<Rectangle> regions, bool transparent)
        {
            if (composed == null || regions == null || regions.Count < 2) return null;
            var whole = new Rectangle(0, 0, composed.Width, composed.Height);
            var pieces = new List<Annotation>();
            foreach (var region in regions)
            {
                var r = Rectangle.Intersect(new Rectangle(region.X - bounds.X, region.Y - bounds.Y, region.Width, region.Height), whole);
                if (r.Width < 1 || r.Height < 1) continue;
                var px = CaptureGeometry.ReadPixels(composed, r);
                pieces.Add(EditorWindow.PieceItem(CaptureGeometry.ToBgraSource(px, r.Width, r.Height), new System.Windows.Point(r.X, r.Y)));
            }
            if (pieces.Count < 2) return null;
            var blank = new int[composed.Width * composed.Height];
            if (!transparent) for (int i = 0; i < blank.Length; i++) blank[i] = unchecked((int)0xFFFFFFFF);
            return (CaptureGeometry.ToBgraSource(blank, composed.Width, composed.Height), pieces);
        }

        /// <summary>Fills in the result's editable canvas and pieces for a capture of several areas.</summary>
        public static void Apply(CaptureResult result, Bitmap composed, Rectangle bounds, IList<Rectangle> regions, bool transparent)
        {
            var split = Split(composed, bounds, regions, transparent);
            if (split == null) return;
            result.EditableImage = split.Value.Canvas;
            result.Pieces = split.Value.Pieces;
        }
    }
}
