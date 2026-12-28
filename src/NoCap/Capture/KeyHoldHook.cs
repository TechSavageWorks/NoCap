using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace NoCap.Capture
{
    /// <summary>
    /// Tells whether the region shortcut's key (PrtScn by default) is physically held, for hold to capture.
    /// A real held PrtScn could look like a tap: GetAsyncKeyState may not see the key as down on some keyboards, and
    /// the shortcut can arrive only on release. A low-level keyboard hook sees its press and release either way. The hook runs on its own
    /// thread (so a busy UI can't make Windows drop it), looks only at the one key it was given, and keeps nothing but
    /// when that key went down and up. Every other key is passed on untouched and never read further.
    /// </summary>
    internal sealed class KeyHoldHook : IDisposable
    {
        private const int WH_KEYBOARD_LL = 13, WM_KEYDOWN = 0x0100, WM_KEYUP = 0x0101, WM_SYSKEYDOWN = 0x0104, WM_SYSKEYUP = 0x0105, WM_QUIT = 0x0012;
        private const int StuckMs = 15000; // a release the hook never saw (session switch, sleep) doesn't keep the key "held"

        [StructLayout(LayoutKind.Sequential)] private struct KBDLLHOOKSTRUCT { public uint vkCode, scanCode, flags, time; public IntPtr dwExtraInfo; }
        [StructLayout(LayoutKind.Sequential)] private struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int x, y; }
        private delegate IntPtr LowLevelKeyboardProc(int code, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int id, LowLevelKeyboardProc fn, IntPtr mod, uint thread);
        [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] private static extern int GetMessage(out MSG msg, IntPtr hwnd, uint min, uint max);
        [DllImport("user32.dll")] private static extern bool PostThreadMessage(uint thread, uint msg, IntPtr wParam, IntPtr lParam);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string name);

        private readonly LowLevelKeyboardProc _proc;
        private readonly ManualResetEventSlim _ready = new ManualResetEventSlim();
        private Thread _thread;
        private uint _threadId;
        private IntPtr _hook;
        private volatile int _vk;
        private volatile bool _down;
        private int _downTick, _upTick, _lastPressMs = -1;

        public KeyHoldHook() { _proc = OnKey; }

        /// <summary>The key watched (a virtual-key code); 0 watches nothing.</summary>
        public int Key { get => _vk; set { if (_vk != value) { _vk = value; _down = false; } } }

        /// <summary>True when the hook is in place.</summary>
        public bool Hooked => _hook != IntPtr.Zero;

        /// <summary>True while the watched key is held down.</summary>
        public bool IsDown(int vk) => vk != 0 && vk == _vk && _down && unchecked(Environment.TickCount - Volatile.Read(ref _downTick)) < StuckMs;

        /// <summary>How long the last full press of the key lasted (down to up), or -1. A keyboard that sends PrtScn only when it's let go shows about 0.</summary>
        public int LastPressMs => Volatile.Read(ref _lastPressMs);

        /// <summary>Milliseconds since the key was last let go, or int.MaxValue.</summary>
        public int SinceReleaseMs => _upTick == 0 ? int.MaxValue : unchecked(Environment.TickCount - Volatile.Read(ref _upTick));

        public void Start()
        {
            if (_thread != null) return;
            _thread = new Thread(Run) { IsBackground = true, Name = "NoCap hold key" };
            _thread.Start();
            _ready.Wait(2000);
        }

        private void Run()
        {
            _threadId = GetCurrentThreadId();
            _hook = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, GetModuleHandle(null), 0);
            if (_hook == IntPtr.Zero) Log.Warn("Hold key hook couldn't be set (" + Marshal.GetLastWin32Error() + ")");
            _ready.Set();
            if (_hook == IntPtr.Zero) return;
            while (GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0) { }
            UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
        }

        private IntPtr OnKey(int code, IntPtr wParam, IntPtr lParam)
        {
            if (code >= 0 && _vk != 0)
            {
                int vk = Marshal.ReadInt32(lParam); // vkCode is the struct's first field; nothing else is read
                if (vk == _vk)
                {
                    int msg = wParam.ToInt32(), now = Environment.TickCount;
                    if (msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN)
                    {
                        if (!_down) { Volatile.Write(ref _downTick, now); _down = true; } // auto-repeat keeps the first press time
                    }
                    else if (msg == WM_KEYUP || msg == WM_SYSKEYUP)
                    {
                        if (_down) Volatile.Write(ref _lastPressMs, unchecked(now - _downTick));
                        _down = false;
                        Volatile.Write(ref _upTick, now);
                    }
                }
            }
            return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
        }

        /// <summary>Test seam: what the hook does for a press or release of <paramref name="vk"/>.</summary>
        internal void Feed(int vk, bool down)
        {
            var k = new KBDLLHOOKSTRUCT { vkCode = (uint)vk };
            IntPtr p = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(KBDLLHOOKSTRUCT)));
            try { Marshal.StructureToPtr(k, p, false); OnKey(0, (IntPtr)(down ? WM_KEYDOWN : WM_KEYUP), p); }
            finally { Marshal.FreeHGlobal(p); }
        }

        public void Dispose()
        {
            if (_thread == null) return;
            if (_threadId != 0) PostThreadMessage(_threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
            _thread.Join(1000);
            _thread = null;
        }
    }
}
