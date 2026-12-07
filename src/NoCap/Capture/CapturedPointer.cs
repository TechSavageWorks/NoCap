using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;
using NoCap.Editor;

namespace NoCap.Capture
{
    /// <summary>The cursor at capture time, independent of the screen pixels.</summary>
    internal sealed class CapturedPointer
    {
        public const string StampId = "capture-pointer";
        private readonly Rectangle _bounds;
        private readonly int[] _pixels;
        private readonly bool[] _inverted;

        private CapturedPointer(Rectangle bounds, int[] pixels, bool[] inverted)
        {
            _bounds = bounds;
            _pixels = pixels;
            _inverted = inverted;
        }

        public static CapturedPointer Read(bool enabled)
        {
            if (!enabled) return null;
            try { return ReadCursor(); }
            catch (Exception ex) { Log.Warn("Could not read the mouse pointer: " + ex.Message); return null; }
        }

        private static CapturedPointer ReadCursor()
        {
            var cursor = new Native.CURSORINFO { cbSize = Marshal.SizeOf(typeof(Native.CURSORINFO)) };
            if (!Native.GetCursorInfo(ref cursor) || (cursor.flags & Native.CURSOR_SHOWING) == 0) return null;
            return ReadShape(cursor.hCursor, new Point(cursor.ptScreenPos.X, cursor.ptScreenPos.Y));
        }

        internal static CapturedPointer ReadShape(IntPtr handle, Point position)
        {
            IntPtr icon = Native.CopyIcon(handle);
            if (icon == IntPtr.Zero) return null;
            try
            {
                if (!Native.GetIconInfo(icon, out var info)) return null;
                try
                {
                    bool monochrome = info.hbmColor == IntPtr.Zero;
                    IntPtr bitmap = monochrome ? info.hbmMask : info.hbmColor;
                    if (bitmap == IntPtr.Zero) return null;
                    using (var shape = Bitmap.FromHbitmap(bitmap))
                    {
                        int w = shape.Width, h = monochrome ? shape.Height / 2 : shape.Height;
                        var black = Draw(icon, w, h, Color.Black);
                        var white = Draw(icon, w, h, Color.White);
                        if (black == null || white == null) return null;
                        var pixels = new int[w * h];
                        var inverted = new bool[pixels.Length];
                        for (int i = 0; i < pixels.Length; i++)
                        {
                            int dark = black[i] & 0xFFFFFF, light = white[i] & 0xFFFFFF;
                            if (monochrome && dark == 0xFFFFFF && light == 0) { inverted[i] = true; continue; }
                            int alpha = 255 - Math.Max(0, (light & 255) - (dark & 255));
                            if (alpha == 0) continue;
                            int Straight(int shift) => Math.Min(255, (((dark >> shift) & 255) * 255 + alpha / 2) / alpha);
                            pixels[i] = (alpha << 24) | (Straight(16) << 16) | (Straight(8) << 8) | Straight(0);
                        }
                        return new CapturedPointer(new Rectangle(position.X - info.xHotspot, position.Y - info.yHotspot, w, h), pixels, inverted);
                    }
                }
                finally
                {
                    if (info.hbmColor != IntPtr.Zero) Native.DeleteObject(info.hbmColor);
                    if (info.hbmMask != IntPtr.Zero) Native.DeleteObject(info.hbmMask);
                }
            }
            finally { Native.DestroyIcon(icon); }
        }

        private static int[] Draw(IntPtr icon, int width, int height, Color background)
        {
            using (var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb))
            {
                bool drawn;
                using (var graphics = Graphics.FromImage(bitmap))
                {
                    graphics.Clear(background);
                    IntPtr dc = graphics.GetHdc();
                    try { drawn = Native.DrawIconEx(dc, 0, 0, icon, width, height, 0, IntPtr.Zero, 3); }
                    finally { graphics.ReleaseHdc(dc); }
                }
                return drawn ? CaptureGeometry.ReadPixels(bitmap) : null;
            }
        }

        public Annotation InCapture(Bitmap image, Rectangle region, IList<Rectangle> selected = null)
        {
            var clip = Rectangle.Intersect(region, _bounds);
            if (clip.IsEmpty || clip.Width == 0 || clip.Height == 0) return null;
            var local = new Rectangle(clip.X - region.X, clip.Y - region.Y, clip.Width, clip.Height);
            var background = CaptureGeometry.ReadPixels(image, local);
            var pixels = new int[clip.Width * clip.Height];
            for (int y = 0; y < clip.Height; y++)
                for (int x = 0; x < clip.Width; x++)
                {
                    var screen = new Point(clip.X + x, clip.Y + y);
                    if (selected != null && !selected.Any(r => r.Contains(screen))) continue;
                    int source = (screen.Y - _bounds.Y) * _bounds.Width + screen.X - _bounds.X;
                    int dest = y * clip.Width + x;
                    pixels[dest] = _inverted[source] ? unchecked((int)0xFF000000) | (~background[dest] & 0xFFFFFF) : _pixels[source];
                }
            if (!pixels.Any(p => p != 0)) return null;
            return new Annotation
            {
                Kind = Tool.Stamp,
                StampId = StampId,
                StampData = PixelArea.Png(CaptureGeometry.ToBgraSource(pixels, clip.Width, clip.Height)),
                A = new System.Windows.Point(local.Left, local.Top),
                B = new System.Windows.Point(local.Right, local.Bottom),
            };
        }
    }
}
