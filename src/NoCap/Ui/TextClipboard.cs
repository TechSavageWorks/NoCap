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

        internal static bool Write(string text)
        {
            const uint movableZeroed = 0x42, unicodeText = 13;
            var owner = new NativeWindow();
            IntPtr memory = IntPtr.Zero;
            try
            {
                owner.CreateHandle(new CreateParams { Parent = new IntPtr(-3) }); // HWND_MESSAGE
                memory = GlobalAlloc(movableZeroed, (UIntPtr)checked((uint)(text.Length + 1) * 2));
                if (memory == IntPtr.Zero) return false;
                var address = GlobalLock(memory);
                if (address == IntPtr.Zero) return false;
                try { Marshal.Copy(text.ToCharArray(), 0, address, text.Length); }
                finally { GlobalUnlock(memory); }

                for (int attempt = 0; attempt < 41; attempt++)
                {
                    if (attempt != 0) Thread.Sleep(50);
                    if (!OpenClipboard(owner.Handle)) continue;
                    try
                    {
                        if (!EmptyClipboard()) continue;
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
                if (owner.Handle != IntPtr.Zero) owner.DestroyHandle();
            }
        }
    }
}
