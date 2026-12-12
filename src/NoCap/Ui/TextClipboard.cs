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

        [DllImport("user32.dll")] private static extern IntPtr GetOpenClipboardWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
        [DllImport("user32.dll")] private static extern IntPtr GetClipboardData(uint format);

        private static string Holder()
        {
            try
            {
                GetWindowThreadProcessId(GetOpenClipboardWindow(), out uint pid);
                if (pid != 0)
                {
                    using (var process = System.Diagnostics.Process.GetProcessById((int)pid))
                        return process.ProcessName + " (" + pid + ")";
                }
            }
            catch (Exception) { }
            return "unknown";
        }

        private static IntPtr Allocate(System.IO.MemoryStream stream)
        {
            int length = checked((int)stream.Length);
            var memory = GlobalAlloc(0x42, (UIntPtr)(uint)length);
            if (memory == IntPtr.Zero) throw new OutOfMemoryException();
            try
            {
                var address = GlobalLock(memory);
                if (address == IntPtr.Zero) throw new OutOfMemoryException();
                try
                {
                    if (stream.TryGetBuffer(out var buffer)) Marshal.Copy(buffer.Array, buffer.Offset, address, length);
                    else Marshal.Copy(stream.ToArray(), 0, address, length);
                }
                finally { GlobalUnlock(memory); }
                return memory;
            }
            catch { GlobalFree(memory); throw; }
        }

        // Prepare complete payloads before locking the clipboard. Publish durable global memory,
        // never a thread-owned bitmap or a delayed OLE object requiring a second clipboard open.
        internal static bool PublishPicture(System.Windows.DataObject data, string[] files = null)
        {
            const uint dib = 8, drop = 15;
            uint png = RegisterClipboardFormat("PNG");
            var owner = new NativeWindow();
            IntPtr pixels = IntPtr.Zero, encoded = IntPtr.Zero, paths = IntPtr.Zero;
            try
            {
                pixels = Allocate((System.IO.MemoryStream)data.GetData(System.Windows.DataFormats.Dib, false));
                encoded = Allocate((System.IO.MemoryStream)data.GetData("PNG", false));
                if (files != null && files.Length > 0)
                {
                    using (var stream = new System.IO.MemoryStream())
                    using (var writer = new System.IO.BinaryWriter(stream))
                    {
                        writer.Write(20); writer.Write(0); writer.Write(0); writer.Write(0); writer.Write(1);
                        writer.Write(System.Text.Encoding.Unicode.GetBytes(string.Join("\0", files) + "\0\0"));
                        writer.Flush();
                        paths = Allocate(stream);
                    }
                }
                owner.CreateHandle(new CreateParams { Parent = new IntPtr(-3) });
                var timer = System.Diagnostics.Stopwatch.StartNew();
                string holder = null;
                int error;
                while (!OpenClipboard(owner.Handle))
                {
                    error = Marshal.GetLastWin32Error();
                    if (holder == null || holder == "unknown") holder = Holder();
                    if (timer.ElapsedMilliseconds >= 1500)
                    {
                        Log.Warn("Image clipboard could not open, Win32 " + error + ", held by " + holder);
                        return false;
                    }
                    Thread.Sleep(timer.ElapsedMilliseconds < 100 ? 8 : 30);
                }
                bool closed;
                bool ok;
                try
                {
                    if (!EmptyClipboard()) { Log.Warn("Image clipboard clear failed: " + Marshal.GetLastWin32Error()); return false; }
                    if (png != 0 && SetClipboardData(png, encoded) != IntPtr.Zero) encoded = IntPtr.Zero;
                    if (SetClipboardData(dib, pixels) != IntPtr.Zero) pixels = IntPtr.Zero;
                    if (paths != IntPtr.Zero && SetClipboardData(drop, paths) != IntPtr.Zero) paths = IntPtr.Zero;
                    ok = pixels == IntPtr.Zero && encoded == IntPtr.Zero && paths == IntPtr.Zero &&
                        GetClipboardData(dib) != IntPtr.Zero && GetClipboardData(png) != IntPtr.Zero;
                }
                finally { closed = CloseClipboard(); }
                if (!ok || !closed) Log.Warn("Image clipboard format verification or close failed");
                else if (holder != null) Log.Info("Image clipboard recovered after " + timer.ElapsedMilliseconds + " ms, held by " + holder);
                return ok && closed;
            }
            catch (Exception ex) { Log.Warn("Image clipboard: " + ex.Message); return false; }
            finally
            {
                if (pixels != IntPtr.Zero) GlobalFree(pixels);
                if (encoded != IntPtr.Zero) GlobalFree(encoded);
                if (paths != IntPtr.Zero) GlobalFree(paths);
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
