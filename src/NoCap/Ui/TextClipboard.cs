using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace NoCap.Ui
{
    // Publish the bytes immediately. OLE can fail its separate flush even when the
    // clipboard already contains the text, particularly with clipboard listeners.
    internal static class TextClipboard
    {
        [DllImport("user32.dll", SetLastError = true)] private static extern bool OpenClipboard(IntPtr owner);
        [DllImport("user32.dll")] private static extern bool CloseClipboard();
        [DllImport("user32.dll", SetLastError = true)] private static extern bool EmptyClipboard();
        [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetClipboardData(uint format, IntPtr data);
        [DllImport("kernel32.dll")] private static extern IntPtr GlobalAlloc(uint flags, UIntPtr size);
        [DllImport("kernel32.dll")] private static extern IntPtr GlobalLock(IntPtr handle);
        [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(IntPtr handle);
        [DllImport("kernel32.dll")] private static extern IntPtr GlobalFree(IntPtr handle);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterClipboardFormat(string format);

        // Publish a 32-bit top-down Windows DIB directly. CopyPixels writes into the
        // allocation Windows takes ownership of, with no intermediate encoder or OLE flush.
        internal static bool WriteImage(System.Windows.Media.Imaging.BitmapSource image)
        {
            const uint moveable = 2, dib = 8;
            const int header = 40;
            var owner = new NativeWindow();
            IntPtr memory = IntPtr.Zero;
            try
            {
                int width = image.PixelWidth, height = image.PixelHeight;
                int stride = checked(width * 4), size = checked(height * stride);
                memory = GlobalAlloc(moveable, (UIntPtr)checked((uint)(size + header)));
                if (memory == IntPtr.Zero) return false;
                var address = GlobalLock(memory);
                if (address == IntPtr.Zero) return false;
                try
                {
                    // BITMAPINFOHEADER: one plane, 32 bits per pixel, BI_RGB.
                    Marshal.Copy(new[] { header, width, -height, (32 << 16) | 1, 0, size, 0, 0, 0, 0 }, 0, address, 10);
                    image.CopyPixels(System.Windows.Int32Rect.Empty, IntPtr.Add(address, header), size, stride);
                }
                finally { GlobalUnlock(memory); }

                owner.CreateHandle(new CreateParams { Parent = new IntPtr(-3) });
                for (int attempt = 0; attempt < 5; attempt++)
                {
                    if (attempt > 0) Thread.Sleep(5 * attempt);
                    if (!OpenClipboard(owner.Handle)) continue;
                    try
                    {
                        if (!EmptyClipboard() || SetClipboardData(dib, memory) == IntPtr.Zero) return false;
                        memory = IntPtr.Zero;
                        return true;
                    }
                    finally { CloseClipboard(); }
                }
                return false;
            }
            catch (Exception ex) { Log.Warn("Image clipboard: " + ex.Message); return false; }
            finally
            {
                if (memory != IntPtr.Zero) GlobalFree(memory);
                if (owner.Handle != IntPtr.Zero) owner.DestroyHandle();
            }
        }

        internal static bool Write(string text, byte[] richText = null)
        {
            const uint movableZeroed = 0x42, unicodeText = 13;
            var owner = new NativeWindow();
            IntPtr memory = IntPtr.Zero, rich = IntPtr.Zero;
            try
            {
                owner.CreateHandle(new CreateParams { Parent = new IntPtr(-3) }); // HWND_MESSAGE
                memory = GlobalAlloc(movableZeroed, (UIntPtr)checked((uint)(text.Length + 1) * 2));
                if (memory == IntPtr.Zero) return false;
                var address = GlobalLock(memory);
                if (address == IntPtr.Zero) return false;
                try { Marshal.Copy(text.ToCharArray(), 0, address, text.Length); }
                finally { GlobalUnlock(memory); }

                uint format = 0;
                if (richText != null)
                {
                    format = RegisterClipboardFormat("Rich Text Format");
                    if (format == 0) return false;
                    rich = GlobalAlloc(movableZeroed, (UIntPtr)checked((uint)richText.Length + 1));
                    if (rich == IntPtr.Zero) return false;
                    var data = GlobalLock(rich);
                    if (data == IntPtr.Zero) return false;
                    try { Marshal.Copy(richText, 0, data, richText.Length); }
                    finally { GlobalUnlock(rich); }
                }
                for (int attempt = 0; attempt < 41; attempt++)
                {
                    if (attempt != 0) Thread.Sleep(50);
                    if (!OpenClipboard(owner.Handle)) continue;
                    try
                    {
                        if (!EmptyClipboard()) continue;
                        if (rich != IntPtr.Zero)
                        {
                            if (SetClipboardData(format, rich) == IntPtr.Zero) break;
                            rich = IntPtr.Zero;
                        }
                        if (SetClipboardData(unicodeText, memory) == IntPtr.Zero) break;
                        memory = IntPtr.Zero; // Windows now owns the allocation.
                        return true;
                    }
                    finally { CloseClipboard(); }
                }
                Log.Warn("Could not publish clipboard text");
                return false;
            }
            catch (Exception ex) { Log.Warn("Text clipboard: " + ex.GetType().Name); return false; }
            finally
            {
                if (memory != IntPtr.Zero) GlobalFree(memory);
                if (rich != IntPtr.Zero) GlobalFree(rich);
                if (owner.Handle != IntPtr.Zero) owner.DestroyHandle();
            }
        }
    }
}
