using System;
using System.Windows.Forms;

namespace NoCap.Capture
{
    /// <summary>Owns only the three plain capture keys while a scrolling run is active. Windows queues even a
    /// quick tap without taking focus from the captured window or forwarding the action to it.</summary>
    internal sealed class ScrollRunKeys : NativeWindow, IDisposable
    {
        internal const int Escape = 0x1B, Space = 0x20, Enter = 0x0D;
        private static readonly int[] Keys = { Escape, Space, Enter };
        private readonly bool[] _attempted = new bool[Keys.Length], _registered = new bool[Keys.Length],
            _armed = new bool[Keys.Length];
        private readonly Action<int> _pressed;

        public ScrollRunKeys(Action<int> pressed)
        {
            _pressed = pressed;
            CreateHandle(new CreateParams { Caption = "NoCapScrollRunKeys", Parent = new IntPtr(-3) /* HWND_MESSAGE */ });
            Poll();
        }

        private static bool Down(int vk) => (CaptureNative.GetAsyncKeyState(vk) & 0x8000) != 0;

        public void Poll()
        {
            for (int i = 0; i < Keys.Length; i++)
            {
                if (_registered[i]) continue;
                int key = Keys[i];
                bool down = Down(key);
                if (!down)
                {
                    _armed[i] = true;
                    if (!_attempted[i])
                    {
                        _attempted[i] = true;
                        _registered[i] = Native.RegisterHotKey(Handle, i + 1, Native.MOD_NOREPEAT, (uint)key);
                    }
                }
                // If another shortcut already owns the key, keep the previous polling behavior for plain presses.
                // Starting with a held key must not instantly cancel or finish the new capture.
                else if (_armed[i])
                {
                    _armed[i] = false;
                    if (!Down(0x10) && !Down(0x11) && !Down(0x12) && !Down(0x5B) && !Down(0x5C)) _pressed(key);
                }
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Native.WM_HOTKEY)
            {
                int i = m.WParam.ToInt32() - 1;
                if (i >= 0 && i < Keys.Length && _registered[i])
                {
                    _pressed(Keys[i]);
                    return;
                }
            }
            base.WndProc(ref m);
        }

        public void Dispose()
        {
            if (Handle == IntPtr.Zero) return;
            for (int i = 0; i < Keys.Length; i++)
                if (_registered[i]) Native.UnregisterHotKey(Handle, i + 1);
            DestroyHandle();
        }
    }
}
