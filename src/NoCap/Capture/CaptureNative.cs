using System;
using System.Runtime.InteropServices;
using System.Text;

namespace NoCap.Capture
{
    /// <summary>Win32 calls used only by the capture modes. Everything here exists on Windows 7; newer calls are guarded.</summary>
    internal static class CaptureNative
    {
        public const uint GA_ROOT = 2;
        public const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        public const int VK_ESCAPE = 0x1B;
        public const uint INPUT_MOUSE = 0;
        public const uint MOUSEEVENTF_WHEEL = 0x0800, MOUSEEVENTF_HWHEEL = 0x01000;
        public const int WHEEL_DELTA = 120;
        public const uint WDA_EXCLUDEFROMCAPTURE = 0x11;
        public const int WS_EX_TOPMOST = 0x8, WS_EX_TRANSPARENT = 0x20, WS_EX_LAYERED = 0x80000;

        [StructLayout(LayoutKind.Sequential)]
        public struct MOUSEINPUT
        {
            public int dx, dy;
            public uint mouseData, dwFlags, time;
            public IntPtr dwExtraInfo;
        }

        // MOUSEINPUT is the largest member of the INPUT union, so this layout has the right size on x86 and x64.
        [StructLayout(LayoutKind.Sequential)]
        public struct INPUT
        {
            public uint type;
            public MOUSEINPUT mi;
        }

        [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr hWnd, uint flags);
        [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr hWnd, out Native.RECT rect);
        [DllImport("user32.dll")] public static extern bool ClientToScreen(IntPtr hWnd, ref Native.POINT pt);
        [DllImport("user32.dll")] public static extern int GetUpdateRgn(IntPtr hWnd, IntPtr hRgn, bool erase);
        [DllImport("gdi32.dll")] public static extern IntPtr CreateRectRgn(int left, int top, int right, int bottom);

        [StructLayout(LayoutKind.Sequential)]
        private struct TITLEBARINFO
        {
            public int cbSize;
            public Native.RECT rcTitleBar;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 6)] public int[] rgstate;
        }

        [DllImport("user32.dll")] private static extern bool GetTitleBarInfo(IntPtr hwnd, ref TITLEBARINFO info);

        /// <summary>The window's caption (title bar) in screen pixels, or empty when it has none.</summary>
        public static System.Drawing.Rectangle TitleBarBounds(IntPtr hWnd)
        {
            if (hWnd == IntPtr.Zero) return System.Drawing.Rectangle.Empty;
            var info = new TITLEBARINFO { cbSize = Marshal.SizeOf(typeof(TITLEBARINFO)), rgstate = new int[6] };
            try
            {
                if (!GetTitleBarInfo(hWnd, ref info)) return System.Drawing.Rectangle.Empty;
                const int STATE_SYSTEM_INVISIBLE = 0x8000, STATE_SYSTEM_OFFSCREEN = 0x10000;
                if ((info.rgstate[0] & (STATE_SYSTEM_INVISIBLE | STATE_SYSTEM_OFFSCREEN)) != 0) return System.Drawing.Rectangle.Empty;
                return info.rcTitleBar.ToRectangle();
            }
            catch (Exception) { return System.Drawing.Rectangle.Empty; }
        }

        /// <summary>A window's client area in screen pixels, or empty.</summary>
        public static System.Drawing.Rectangle ClientBounds(IntPtr hWnd)
        {
            if (hWnd == IntPtr.Zero || !GetClientRect(hWnd, out var r)) return System.Drawing.Rectangle.Empty;
            var p = new Native.POINT { X = 0, Y = 0 };
            if (!ClientToScreen(hWnd, ref p)) return System.Drawing.Rectangle.Empty;
            return new System.Drawing.Rectangle(p.X, p.Y, r.Right - r.Left, r.Bottom - r.Top);
        }
        [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(Native.POINT pt);
        [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
        [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int vKey);
        [DllImport("user32.dll", SetLastError = true)] public static extern uint SendInput(uint count, INPUT[] inputs, int size);
        [DllImport("user32.dll")] public static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint affinity);
        [DllImport("kernel32.dll", SetLastError = true)] public static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll")] public static extern bool CloseHandle(IntPtr handle);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder name, ref int size);
        [DllImport("dwmapi.dll")] private static extern int DwmFlush();

        public static bool EscapePressed() => (GetAsyncKeyState(VK_ESCAPE) & 0x8000) != 0;
        public static bool EnterPressed() => (GetAsyncKeyState(0x0D) & 0x8000) != 0;

        /// <summary>Waits for the compositor to show the current frame (Vista+; harmless no-op when composition is off).</summary>
        public static void FlushComposition()
        {
            try { DwmFlush(); } catch (DllNotFoundException) { } catch (EntryPointNotFoundException) { }
        }

        /// <summary>Windows 10 2004+ can leave a window out of screen captures. Older Windows: do nothing (the caller hides the window instead).</summary>
        public static void ExcludeFromCapture(IntPtr hwnd)
        {
            var v = Environment.OSVersion.Version;
            if (v.Major < 10 || v.Build < 19041) return;
            ExcludeFromCaptureWin10(hwnd);
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static void ExcludeFromCaptureWin10(IntPtr hwnd)
        {
            try { SetWindowDisplayAffinity(hwnd, WDA_EXCLUDEFROMCAPTURE); } catch { }
        }

        /// <summary>Sends mouse-wheel notches at the current pointer position. Negative = down (or left when horizontal).</summary>
        public static bool Wheel(int notches, bool horizontal)
        {
            var input = new INPUT
            {
                type = INPUT_MOUSE,
                mi = new MOUSEINPUT { mouseData = unchecked((uint)(notches * WHEEL_DELTA)), dwFlags = horizontal ? MOUSEEVENTF_HWHEEL : MOUSEEVENTF_WHEEL },
            };
            return SendInput(1, new[] { input }, Marshal.SizeOf(typeof(INPUT))) == 1;
        }

        public static string ProcessImagePath(uint pid)
        {
            IntPtr h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (h == IntPtr.Zero) return "";
            try
            {
                var sb = new StringBuilder(1024);
                int size = sb.Capacity;
                return QueryFullProcessImageName(h, 0, sb, ref size) ? sb.ToString(0, size) : "";
            }
            finally { CloseHandle(h); }
        }
    }

    /// <summary>
    /// Esc as the keyboard has it, whichever window is in front: a capture's own window often isn't (Windows may refuse
    /// it the foreground), so its key events alone missed presses. One press counts once; a key already down when the
    /// watch starts counts only after it has been let go. Poll every 30 ms or so, so a quick tap is still seen.
    /// </summary>
    internal sealed class EscapeWatch
    {
        private bool _armed = !CaptureNative.EscapePressed();

        /// <summary>True once for each new press of Esc.</summary>
        public bool Pressed()
        {
            bool down;
            try { down = CaptureNative.EscapePressed(); } catch (Exception) { return false; }
            if (!down) { _armed = true; return false; }
            if (!_armed) return false;
            _armed = false;
            return true;
        }
    }
}
