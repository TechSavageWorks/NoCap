using System;
using System.Drawing;
using System.Runtime.InteropServices;

namespace NoCap.Recording
{
    /// <summary>
    /// Copies a screen rectangle into a top-down 32-bit DIB with GDI BitBlt (CAPTUREBLT so layered windows show),
    /// draws the mouse pointer, optionally scales (HALFTONE) to the output size, and hands out opaque BGRA bytes.
    /// One instance per recording, used from the capture thread only.
    /// </summary>
    internal sealed class FrameGrabber : IDisposable
    {
        private readonly Rectangle _area;
        private readonly bool _cursor;
        private readonly IntPtr _screenDc;
        private readonly IntPtr _fullDc, _fullBmp, _fullOld, _fullBits;
        private readonly IntPtr _outDc, _outBmp, _outOld, _outBits;
        private readonly bool _scaled;
        private IntPtr _lastCursor;
        private int _hotX, _hotY;

        public int Width { get; }
        public int Height { get; }
        public int FrameBytes => Width * Height * 4;

        public FrameGrabber(Rectangle area, int outWidth, int outHeight, bool drawCursor)
        {
            _area = area; _cursor = drawCursor;
            Width = outWidth; Height = outHeight;
            _scaled = outWidth != area.Width || outHeight != area.Height;
            _screenDc = GetDC(IntPtr.Zero);
            if (_screenDc == IntPtr.Zero) throw new InvalidOperationException("The screen couldn't be opened for recording.");
            try
            {
                CreateSurface(area.Width, area.Height, out _fullDc, out _fullBmp, out _fullOld, out _fullBits);
                if (_scaled)
                {
                    CreateSurface(outWidth, outHeight, out _outDc, out _outBmp, out _outOld, out _outBits);
                    SetStretchBltMode(_outDc, HALFTONE);
                    SetBrushOrgEx(_outDc, 0, 0, IntPtr.Zero);
                }
                else { _outDc = _fullDc; _outBits = _fullBits; }
            }
            catch { Dispose(); throw; }
        }

        private void CreateSurface(int w, int h, out IntPtr dc, out IntPtr bmp, out IntPtr old, out IntPtr bits)
        {
            var bi = new BITMAPINFOHEADER
            {
                biSize = Marshal.SizeOf(typeof(BITMAPINFOHEADER)), biWidth = w, biHeight = -h, // negative: top-down
                biPlanes = 1, biBitCount = 32, biCompression = 0,
            };
            dc = CreateCompatibleDC(_screenDc);
            bmp = CreateDIBSection(_screenDc, ref bi, 0, out bits, IntPtr.Zero, 0);
            if (dc == IntPtr.Zero || bmp == IntPtr.Zero || bits == IntPtr.Zero) throw new OutOfMemoryException("Not enough memory for a " + w + " x " + h + " recording.");
            old = SelectObject(dc, bmp);
        }

        /// <summary>Captures the area now into <paramref name="dest"/> (at least FrameBytes long).</summary>
        public unsafe void Grab(byte[] dest)
        {
            if (!BitBlt(_fullDc, 0, 0, _area.Width, _area.Height, _screenDc, _area.X, _area.Y, Native.SRCCOPY | Native.CAPTUREBLT))
            {
                // the secure desktop (UAC, lock screen) can't be read: record black rather than stop
                PatBlt(_fullDc, 0, 0, _area.Width, _area.Height, BLACKNESS);
            }
            if (_cursor) DrawCursor();
            if (_scaled) StretchBlt(_outDc, 0, 0, Width, Height, _fullDc, 0, 0, _area.Width, _area.Height, Native.SRCCOPY);
            GdiFlush();
            int count = Width * Height;
            fixed (byte* d = dest)
            {
                uint* s = (uint*)_outBits;
                uint* o = (uint*)d;
                for (int i = 0; i < count; i++) o[i] = s[i] | 0xFF000000;
            }
        }

        private void DrawCursor()
        {
            var info = new Native.CURSORINFO { cbSize = Marshal.SizeOf(typeof(Native.CURSORINFO)) };
            if (!Native.GetCursorInfo(ref info) || (info.flags & Native.CURSOR_SHOWING) == 0 || info.hCursor == IntPtr.Zero) return;
            if (info.hCursor != _lastCursor)
            {
                // hotspot per cursor shape; GetIconInfo creates bitmaps that must be freed
                if (!Native.GetIconInfo(info.hCursor, out var ii)) return;
                if (ii.hbmMask != IntPtr.Zero) Native.DeleteObject(ii.hbmMask);
                if (ii.hbmColor != IntPtr.Zero) Native.DeleteObject(ii.hbmColor);
                _hotX = ii.xHotspot; _hotY = ii.yHotspot;
                _lastCursor = info.hCursor;
            }
            int x = info.ptScreenPos.X - _area.X - _hotX, y = info.ptScreenPos.Y - _area.Y - _hotY;
            if (x > _area.Width || y > _area.Height || x < -128 || y < -128) return;
            Native.DrawIconEx(_fullDc, x, y, info.hCursor, 0, 0, 0, IntPtr.Zero, 3 /* DI_NORMAL */);
        }

        public void Dispose()
        {
            if (_scaled && _outDc != IntPtr.Zero) { SelectObject(_outDc, _outOld); DeleteDC(_outDc); }
            if (_scaled && _outBmp != IntPtr.Zero) Native.DeleteObject(_outBmp);
            if (_fullDc != IntPtr.Zero) { SelectObject(_fullDc, _fullOld); DeleteDC(_fullDc); }
            if (_fullBmp != IntPtr.Zero) Native.DeleteObject(_fullBmp);
            if (_screenDc != IntPtr.Zero) ReleaseDC(IntPtr.Zero, _screenDc);
        }

        // ---- GDI ----
        private const int HALFTONE = 4, BLACKNESS = 0x00000042;

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFOHEADER
        {
            public int biSize, biWidth, biHeight;
            public short biPlanes, biBitCount;
            public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
        }

        [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
        [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
        [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFOHEADER bmi, int usage, out IntPtr bits, IntPtr section, int offset);
        [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr hdcDest, int x, int y, int w, int h, IntPtr hdcSrc, int sx, int sy, int rop);
        [DllImport("gdi32.dll")] private static extern bool StretchBlt(IntPtr hdcDest, int x, int y, int w, int h, IntPtr hdcSrc, int sx, int sy, int sw, int sh, int rop);
        [DllImport("gdi32.dll")] private static extern bool PatBlt(IntPtr hdc, int x, int y, int w, int h, int rop);
        [DllImport("gdi32.dll")] private static extern int SetStretchBltMode(IntPtr hdc, int mode);
        [DllImport("gdi32.dll")] private static extern bool SetBrushOrgEx(IntPtr hdc, int x, int y, IntPtr old);
        [DllImport("gdi32.dll")] private static extern bool GdiFlush();
    }
}
