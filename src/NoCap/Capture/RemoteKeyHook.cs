using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using System.Windows.Threading;

namespace NoCap.Capture
{
    /// <summary>
    /// Keeps NoCap's shortcuts working whatever window has focus: Remote Desktop, ScreenConnect and other remote-access
    /// clients (which hook the keyboard and send PrtScn to the remote machine), apps that hook PrtScn for themselves, and
    /// Windows' own "Print screen opens screen capture" setting. NoCap puts its own low-level keyboard hook ahead of the
    /// others (the newest hook is asked first, so it's put back each time a window comes to the front and every couple of
    /// seconds), takes its own shortcuts and lets every other key through. The hook runs on a thread of its own, so a busy
    /// UI never makes Windows drop it; if Windows drops it anyway, the registered hotkeys still work as before.
    /// </summary>
    internal sealed class RemoteKeyHook : IDisposable
    {
        /// <summary>Remote-access clients by process name (without .exe), compared ignoring case.</summary>
        public static readonly string[] DefaultApps =
        {
            "mstsc", "msrdc", "Windows365", "RDCMan", "mRemoteNG", "RemoteDesktopManager", "RemoteDesktopManager64", "royalts",
            "ScreenConnect.WindowsClient", "ConnectWiseControl.Client", "ConnectWiseControl.WindowsClient", "ScreenConnect.ClientService",
            "AnyDesk", "TeamViewer", "rustdesk", "parsecd",
            "strwinclt", "SRDesktop", "vmconnect", "vmware", "vmplayer", "VirtualBoxVM", "wfica32", "CDViewer", "vncviewer", "tvnviewer",
            "g2ax_session_expert", "g2ax_uiexpert", "g2ax_combinedexpert", "LMIRTechConsole", "DWRCC",
        };

        /// <summary>The defaults up to v0.1.102, for settings saved before NoCap remembered which defaults it had offered.</summary>
        internal static readonly string[] DefaultsBefore0103 =
        {
            "mstsc", "msrdc", "Windows365", "RDCMan", "mRemoteNG", "RemoteDesktopManager", "RemoteDesktopManager64", "royalts",
            "ScreenConnect.WindowsClient", "ConnectWiseControl.Client", "ConnectWiseControl.WindowsClient", "ScreenConnect.ClientService",
            "AnyDesk", "TeamViewer", "rustdesk", "parsecd",
            "strwinclt", "SRDesktop", "vmconnect", "vmware", "vmplayer", "VirtualBoxVM", "wfica32", "CDViewer", "vncviewer", "tvnviewer",
        };

        private const int RehookMs = 2000;
        private readonly Dispatcher _ui;
        private readonly Func<bool> _enabled;
        private readonly Func<bool> _everywhere;
        private readonly Func<IEnumerable<string>> _apps;
        private readonly Func<IReadOnlyList<KeyValuePair<HotkeyGesture, Action>>> _bindings;
        private readonly WinEventDelegate _winEvent;
        private readonly LowLevelKeyboardProc _keyProc;
        private readonly HashSet<Keys> _held = new HashSet<Keys>();
        private readonly object _gate = new object();
        private Thread _thread;
        private volatile uint _threadId;
        private IntPtr _eventHook, _keyHook;
        private volatile string _activeApp;

        /// <summary>Process name of the remote window that's in front, or null.</summary>
        public string ActiveRemoteApp => _activeApp;
        /// <summary>Process name of the window in front when it last changed.</summary>
        public string ForegroundApp { get; private set; }
        /// <summary>Runs on the hook's thread with each window that comes to the front and its process name.</summary>
        public Action<IntPtr, string> ForegroundChanged { get; set; }
        public bool Hooked => _keyHook != IntPtr.Zero;
        /// <summary>Shortcuts taken from another window since start (for the log and the self-test).</summary>
        public int Taken { get; private set; }
        /// <summary>Self-test only: also take keys that were sent by a program, not typed.</summary>
        internal bool TakeInjected { get; set; }

        public RemoteKeyHook(Func<bool> enabled, Func<IEnumerable<string>> apps, Func<IReadOnlyList<KeyValuePair<HotkeyGesture, Action>>> bindings, Func<bool> everywhere = null)
        {
            _ui = Dispatcher.CurrentDispatcher;
            _enabled = enabled; _apps = apps; _bindings = bindings;
            _everywhere = everywhere ?? (() => false);
            _winEvent = OnWinEvent;
            _keyProc = OnKey;
        }

        public void Start()
        {
            if (_thread != null) return;
            using (var ready = new ManualResetEventSlim())
            {
                _thread = new Thread(() => Loop(ready)) { IsBackground = true, Name = "NoCap shortcut keys", Priority = ThreadPriority.Highest };
                _thread.Start();
                ready.Wait(3000);
            }
        }

        private void Loop(ManualResetEventSlim ready)
        {
            _threadId = GetCurrentThreadId();
            PeekMessage(out MSG msg, IntPtr.Zero, 0, 0, PM_NOREMOVE); // makes this thread's message queue
            _eventHook = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, _winEvent, 0, 0, WINEVENT_OUTOFCONTEXT);
            SetTimer(IntPtr.Zero, IntPtr.Zero, RehookMs, IntPtr.Zero);
            try { Refresh(GetForegroundWindow()); } catch (Exception ex) { Log.Warn("Shortcut keys: " + ex.Message); }
            try { ready.Set(); } catch (ObjectDisposedException) { }
            while (GetMessage(out msg, IntPtr.Zero, 0, 0) > 0)
            {
                try
                {
                    if (msg.message == WM_TIMER && msg.hwnd == IntPtr.Zero) { if (_keyHook != IntPtr.Zero) Hook(); continue; } // stay first in line
                    if (msg.message == WM_REFRESH) { Refresh(GetForegroundWindow()); continue; }
                }
                catch (Exception ex) { Log.Warn("Shortcut keys: " + ex.Message); }
                TranslateMessage(ref msg);
                DispatchMessage(ref msg);
            }
            Unhook();
            if (_eventHook != IntPtr.Zero) { UnhookWinEvent(_eventHook); _eventHook = IntPtr.Zero; }
        }

        /// <summary>Checks the window in front again (after the settings change).</summary>
        public void Refresh()
        {
            if (_threadId != 0) PostThreadMessage(_threadId, WM_REFRESH, IntPtr.Zero, IntPtr.Zero);
        }

        /// <summary>True while one of NoCap's shortcut keys, taken from a remote window, is held (hold to capture).</summary>
        public bool IsHeld(Keys key) { lock (_gate) return _held.Contains(key); }

        public static bool IsRemoteApp(string process, IEnumerable<string> apps) =>
            !string.IsNullOrEmpty(process) && apps != null && apps.Any(a => string.Equals(a?.Trim(), process, StringComparison.OrdinalIgnoreCase));

        private void OnWinEvent(IntPtr hook, uint ev, IntPtr hwnd, int obj, int child, uint thread, uint time)
        {
            try { Refresh(hwnd); } catch (Exception ex) { Log.Warn("Shortcut keys: " + ex.Message); }
        }

        /// <summary>Whether NoCap's hook should be first in line with this process's window in front.</summary>
        internal bool ShouldHook(string process) => _enabled() && (_everywhere() || IsRemoteApp(process, _apps()));

        internal void Refresh(IntPtr hwnd)
        {
            string process = ProcessOf(hwnd);
            ForegroundApp = process;
            _activeApp = IsRemoteApp(process, _apps()) ? process : null;
            if (ShouldHook(process)) Hook(); else Unhook();
            ForegroundChanged?.Invoke(hwnd, process);
        }

        private void Hook()
        {
            // the new hook goes in before the old one comes out, so no key slips past in between
            var fresh = SetWindowsHookEx(WH_KEYBOARD_LL, _keyProc, GetModuleHandle(null), 0);
            if (fresh == IntPtr.Zero) { Log.Warn("Keyboard hook for shortcuts not set: error " + Marshal.GetLastWin32Error()); return; }
            var old = _keyHook;
            _keyHook = fresh;
            if (old != IntPtr.Zero) UnhookWindowsHookEx(old);
        }

        private void Unhook()
        {
            if (_keyHook != IntPtr.Zero) { UnhookWindowsHookEx(_keyHook); _keyHook = IntPtr.Zero; }
            lock (_gate) _held.Clear();
        }

        private IntPtr OnKey(int code, IntPtr wParam, IntPtr lParam)
        {
            try
            {
                if (code >= 0)
                {
                    var k = (KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(KBDLLHOOKSTRUCT));
                    bool injected = (k.flags & LLKHF_INJECTED) != 0;
                    int msg = wParam.ToInt32();
                    bool down = msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN;
                    if ((!injected || TakeInjected) && Decide((Keys)k.vkCode, down, ModifiersDown())) return new IntPtr(1);
                }
            }
            catch (Exception ex) { Log.Warn("Shortcut keys: " + ex.Message); }
            return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
        }

        /// <summary>
        /// Whether to keep a key from the remote window, and fire the shortcut on the first press.
        /// A key whose press was taken has its release taken too, so the remote side never sees half a press.
        /// </summary>
        internal bool Decide(Keys key, bool down, (bool Ctrl, bool Shift, bool Alt, bool Win) mods)
        {
            lock (_gate)
            {
                if (!down) return _held.Remove(key);
                if (_held.Contains(key)) return true; // auto-repeat of a key we took
            }
            foreach (var b in _bindings() ?? new List<KeyValuePair<HotkeyGesture, Action>>())
            {
                var g = b.Key;
                if (g.IsEmpty || g.Key != key || g.Ctrl != mods.Ctrl || g.Shift != mods.Shift || g.Alt != mods.Alt || g.Win != mods.Win) continue;
                lock (_gate) _held.Add(key);
                Taken++;
                var fire = b.Value;
                Log.Info("Shortcut " + g + " taken ahead of " + (ForegroundApp ?? "the window in front"));
                _ui.BeginInvoke(fire);
                return true;
            }
            return false;
        }

        private static (bool, bool, bool, bool) ModifiersDown() =>
            (Down(VK_CONTROL), Down(VK_SHIFT), Down(VK_MENU), Down(VK_LWIN) || Down(VK_RWIN));

        private static bool Down(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

        internal static string ProcessOf(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return null;
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0) return null;
            try { using (var p = Process.GetProcessById((int)pid)) return p.ProcessName; }
            catch { return null; }
        }

        public void Dispose()
        {
            var t = _thread;
            if (t == null) return;
            if (_threadId != 0) PostThreadMessage(_threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
            t.Join(2000);
            _thread = null; _threadId = 0;
        }

        // ---- native ----
        private const int WH_KEYBOARD_LL = 13, WM_KEYDOWN = 0x0100, WM_SYSKEYDOWN = 0x0104;
        private const uint WM_TIMER = 0x0113, WM_QUIT = 0x0012, WM_REFRESH = 0x8000 + 41, PM_NOREMOVE = 0;

        [StructLayout(LayoutKind.Sequential)]
        private struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int x, y; }

        [DllImport("user32.dll")] private static extern int GetMessage(out MSG msg, IntPtr hwnd, uint min, uint max);
        [DllImport("user32.dll")] private static extern bool PeekMessage(out MSG msg, IntPtr hwnd, uint min, uint max, uint remove);
        [DllImport("user32.dll")] private static extern bool TranslateMessage(ref MSG msg);
        [DllImport("user32.dll")] private static extern IntPtr DispatchMessage(ref MSG msg);
        [DllImport("user32.dll")] private static extern bool PostThreadMessage(uint thread, uint msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] private static extern UIntPtr SetTimer(IntPtr hwnd, IntPtr id, uint ms, IntPtr fn);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
        private const uint LLKHF_INJECTED = 0x10, EVENT_SYSTEM_FOREGROUND = 0x0003, WINEVENT_OUTOFCONTEXT = 0;
        private const int VK_SHIFT = 0x10, VK_CONTROL = 0x11, VK_MENU = 0x12, VK_LWIN = 0x5B, VK_RWIN = 0x5C;

        [StructLayout(LayoutKind.Sequential)]
        private struct KBDLLHOOKSTRUCT { public uint vkCode, scanCode, flags, time; public IntPtr dwExtraInfo; }

        private delegate IntPtr LowLevelKeyboardProc(int code, IntPtr wParam, IntPtr lParam);
        private delegate void WinEventDelegate(IntPtr hook, uint ev, IntPtr hwnd, int obj, int child, uint thread, uint time);

        [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int id, LowLevelKeyboardProc fn, IntPtr mod, uint thread);
        [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vk);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
        [DllImport("user32.dll")] private static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventDelegate fn, uint pid, uint thread, uint flags);
        [DllImport("user32.dll")] private static extern bool UnhookWinEvent(IntPtr hook);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string name);
    }
}
