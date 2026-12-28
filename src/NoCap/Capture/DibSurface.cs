using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace NoCap.Capture
{
    /// <summary>
    /// A 32-bit top-down GDI bitmap selected into its own memory DC. The capture overlay keeps the frozen screen,
    /// its dimmed copy and a back buffer as these so a frame is a few BitBlts of only the parts that changed.
    /// </summary>
    internal sealed class DibSurface : IDisposable
    {
        public IntPtr Dc { get; private set; }
        public IntPtr Bits { get; private set; }
        public int Width { get; }
        public int Height { get; }
        public int Stride => Width * 4;
        private IntPtr _bitmap, _old;

        public DibSurface(int width, int height)
        {
            if (width <= 0 || height <= 0) throw new ArgumentException("The surface is empty.");
            Width = width; Height = height;
            var bi = new BITMAPINFOHEADER
            {
                biSize = Marshal.SizeOf(typeof(BITMAPINFOHEADER)), biWidth = width, biHeight = -height, // negative: top-down
                biPlanes = 1, biBitCount = 32, biCompression = 0,
            };
            Dc = CreateCompatibleDC(IntPtr.Zero);
            if (Dc == IntPtr.Zero) throw new InvalidOperationException("Windows couldn't create a drawing surface.");
            _bitmap = CreateDIBSection(Dc, ref bi, 0, out IntPtr bits, IntPtr.Zero, 0);
            if (_bitmap == IntPtr.Zero) { DeleteDC(Dc); Dc = IntPtr.Zero; throw new OutOfMemoryException("Windows couldn't create a " + width + " × " + height + " drawing surface."); }
            Bits = bits;
            _old = SelectObject(Dc, _bitmap);
        }

        /// <summary>A surface holding a copy of the bitmap's pixels.</summary>
        public static unsafe DibSurface From(Bitmap src)
        {
            var s = new DibSurface(src.Width, src.Height);
            var data = src.LockBits(new Rectangle(0, 0, src.Width, src.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                for (int y = 0; y < s.Height; y++)
                    Buffer.MemoryCopy((byte*)data.Scan0 + (long)y * data.Stride, (byte*)s.Bits + (long)y * s.Stride, s.Stride, s.Stride);
            }
            finally { src.UnlockBits(data); }
            return s;
        }

        /// <summary>A copy blended toward a colour (the overlay's veil): out = src × (255 − alpha) / 255 + veil × alpha / 255.</summary>
        public unsafe DibSurface Veiled(Color veil, int alpha)
        {
            var d = new DibSurface(Width, Height);
            int keep = 255 - alpha;
            int vb = veil.B * alpha, vg = veil.G * alpha, vr = veil.R * alpha;
            // per-channel lookup tables: one add per byte instead of a multiply and divide
            var lb = new byte[256]; var lg = new byte[256]; var lr = new byte[256];
            for (int i = 0; i < 256; i++)
            {
                lb[i] = (byte)((i * keep + vb + 127) / 255);
                lg[i] = (byte)((i * keep + vg + 127) / 255);
                lr[i] = (byte)((i * keep + vr + 127) / 255);
            }
            long n = (long)Width * Height;
            byte* s = (byte*)Bits, o = (byte*)d.Bits;
            fixed (byte* pb = lb) fixed (byte* pg = lg) fixed (byte* pr = lr)
            {
                for (long i = 0; i < n; i++, s += 4, o += 4)
                {
                    o[0] = pb[s[0]]; o[1] = pg[s[1]]; o[2] = pr[s[2]]; o[3] = 255;
                }
            }
            return d;
        }

        /// <summary>The pixel at (x, y) as an opaque colour.</summary>
        public unsafe Color Pixel(int x, int y)
        {
            if (x < 0 || y < 0 || x >= Width || y >= Height) return Color.Black;
            byte* p = (byte*)Bits + (long)y * Stride + x * 4;
            return Color.FromArgb(255, p[2], p[1], p[0]);
        }

        /// <summary>Copies a rectangle from another surface (same coordinates on both).</summary>
        public void CopyFrom(DibSurface src, Rectangle r)
        {
            r.Intersect(new Rectangle(0, 0, Math.Min(Width, src.Width), Math.Min(Height, src.Height)));
            if (r.Width <= 0 || r.Height <= 0) return;
            BitBlt(Dc, r.X, r.Y, r.Width, r.Height, src.Dc, r.X, r.Y, SRCCOPY);
        }

        /// <summary>Copies a rectangle of this surface onto a device context (same coordinates).</summary>
        public void PaintTo(IntPtr hdc, Rectangle r)
        {
            r.Intersect(new Rectangle(0, 0, Width, Height));
            if (r.Width <= 0 || r.Height <= 0) return;
            BitBlt(hdc, r.X, r.Y, r.Width, r.Height, Dc, r.X, r.Y, SRCCOPY);
        }

        public void Dispose()
        {
            if (Dc == IntPtr.Zero) return;
            SelectObject(Dc, _old);
            DeleteObject(_bitmap);
            DeleteDC(Dc);
            Dc = IntPtr.Zero; Bits = IntPtr.Zero; _bitmap = IntPtr.Zero;
        }

        private const int SRCCOPY = 0x00CC0020;

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFOHEADER
        {
            public int biSize, biWidth, biHeight;
            public short biPlanes, biBitCount;
            public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
        }

        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
        [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
        [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFOHEADER bmi, uint usage, out IntPtr bits, IntPtr section, uint offset);
        [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr hdcDest, int x, int y, int w, int h, IntPtr hdcSrc, int sx, int sy, int rop);
    }
}
