using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using System.Windows.Threading;

namespace NoCap.Capture
{
    /// <summary>
    /// NoCap's shortcuts while a program that runs as administrator is in front. Windows keeps every key from a normal
    /// app then: neither a registered hotkey nor a keyboard hook gets it. With <see cref="AppSettings.AdminShortcuts"/> on,
    /// a second NoCap.exe (<see cref="AdminKeysHelper"/>) runs as administrator and says which of NoCap's own shortcuts was
    /// pressed. It starts when the setting is turned on or the first such window comes to the front (Windows asks), and ends
    /// with NoCap. The captures themselves stay in the normal NoCap.
    /// </summary>
    internal sealed class AdminKeys : IDisposable
    {
        private readonly Dispatcher _ui;
        private readonly Func<bool> _enabled;
        private readonly Func<IReadOnlyList<KeyValuePair<HotkeyGesture, Action>>> _bindings;
        private readonly Action<string> _offer;
        private readonly Action<bool> _notStarted;
        private readonly object _gate = new object();
        private readonly HashSet<Keys> _held = new HashSet<Keys>();
        private IReadOnlyList<KeyValuePair<HotkeyGesture, Action>> _sent;
        private NamedPipeServerStream _pipe;
        private Process _helper;
        private bool _starting, _declined, _disposed;

        /// <param name="offer">Runs on the UI thread when an administrator program is in front and the setting is off (its process name).</param>
        /// <param name="notStarted">Runs on the UI thread when the helper didn't start; true when the person said no to Windows' question.</param>
        public AdminKeys(Func<bool> enabled, Func<IReadOnlyList<KeyValuePair<HotkeyGesture, Action>>> bindings, Action<string> offer, Action<bool> notStarted)
        {
            _ui = Dispatcher.CurrentDispatcher;
            _enabled = enabled; _bindings = bindings; _offer = offer; _notStarted = notStarted;
        }

        /// <summary>True while a shortcut key the helper took is held (hold to capture).</summary>
        public bool IsHeld(Keys key) { lock (_gate) return _held.Contains(key); }

        /// <summary>The setting was switched: start the helper now, so Windows asks while the person is looking, or stop it.</summary>
        public void SettingChanged()
        {
            lock (_gate) _declined = false;
            if (!_enabled()) { Stop(); return; }
            if (Integrity.Own < Integrity.High) StartSoon();
        }

        /// <summary>Another window came to the front (called on the shortcut hook's thread).</summary>
        public void ForegroundChanged(IntPtr hwnd, string process)
        {
            bool above = Integrity.IsAbove(Integrity.OfWindow(hwnd), Integrity.Own);
            if (above && !_enabled()) { _ui.BeginInvoke(new Action(() => _offer?.Invoke(process))); return; }
            if (above && !Connected) { StartSoon(); return; }
            Watch(above);
        }

        private bool Connected { get { lock (_gate) return _pipe != null; } }

        private void Watch(bool on)
        {
            if (!Connected) return;
            if (!on) { Send("idle"); return; }
            var list = _bindings() ?? new List<KeyValuePair<HotkeyGesture, Action>>();
            lock (_gate) _sent = list;
            Send("watch " + AdminKeysHelper.Format(list.Select(b => b.Key)));
        }

        /// <summary>Asks the helper to bring one of NoCap's windows to the front when Windows won't let NoCap do it over an administrator program.</summary>
        public void BringForward(IntPtr hwnd) => Send("front " + hwnd.ToInt64().ToString(CultureInfo.InvariantCulture));

        private void Send(string line)
        {
            NamedPipeServerStream pipe;
            lock (_gate) pipe = _pipe;
            if (pipe == null) return;
            try
            {
                var bytes = Encoding.ASCII.GetBytes(line + "\n");
                lock (pipe) pipe.Write(bytes, 0, bytes.Length);
            }
            catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException || ex is InvalidOperationException) { Drop(pipe); }
        }

        private void StartSoon()
        {
            lock (_gate)
            {
                if (_starting || _declined || _disposed || _pipe != null) return;
                _starting = true;
            }
            new Thread(Run) { IsBackground = true, Name = "NoCap administrator shortcuts" }.Start();
        }

        /// <summary>Starts the helper (Windows asks first), then reads what it reports until it ends.</summary>
        private void Run()
        {
            NamedPipeServerStream pipe = null;
            try
            {
                string name = "NoCap.AdminKeys." + Guid.NewGuid().ToString("N");
                pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                var helper = Process.Start(new ProcessStartInfo(AppPaths.ExecutablePath, AdminKeysHelper.Argument + " " + name + " " + Process.GetCurrentProcess().Id)
                { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden });
                var connected = pipe.BeginWaitForConnection(null, null);
                if (!connected.AsyncWaitHandle.WaitOne(15000)) throw new TimeoutException("the helper didn't connect");
                pipe.EndWaitForConnection(connected);
                if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle.DangerousGetHandle(), out uint client) || helper == null || client != (uint)helper.Id)
                    throw new InvalidOperationException("something other than the helper connected");
                lock (_gate)
                {
                    _starting = false;
                    if (_disposed || !_enabled()) { pipe.Dispose(); return; }
                    _pipe = pipe; _helper = helper;
                }
                Log.Info("Shortcuts over administrator programs: helper running");
                IntPtr front = GetForegroundWindow();
                Watch(Integrity.IsAbove(Integrity.OfWindow(front), Integrity.Own));
                using (var reader = new StreamReader(pipe, Encoding.ASCII, false, 256, leaveOpen: true))
                    for (string line; (line = reader.ReadLine()) != null;) OnLine(line);
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) // the person said no
            {
                Log.Info("Shortcuts over administrator programs: not allowed this time");
                NotStarted(true);
            }
            catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException) { }
            catch (Exception ex)
            {
                Log.Warn("Shortcuts over administrator programs: " + ex.Message);
                NotStarted(false);
            }
            finally
            {
                lock (_gate) _starting = false;
                Drop(pipe);
            }
        }

        private void NotStarted(bool refused)
        {
            lock (_gate) _declined = true; // asked once; again only after the setting is switched or NoCap restarts
            _ui.BeginInvoke(new Action(() => _notStarted?.Invoke(refused)));
        }

        /// <summary>"down 2" and "up 2": the shortcut with that place in the list last sent.</summary>
        internal void OnLine(string line)
        {
            var parts = line.Split(' ');
            KeyValuePair<HotkeyGesture, Action> hit;
            lock (_gate)
            {
                if (parts.Length != 2 || _sent == null || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int i) || i >= _sent.Count) return;
                hit = _sent[i];
                if (parts[0] == "up") { _held.Remove(hit.Key.Key); return; }
                if (parts[0] != "down") return;
                _held.Add(hit.Key.Key);
            }
            Log.Info("Shortcut " + hit.Key + " taken over an administrator program");
            _ui.BeginInvoke(hit.Value);
        }

        /// <summary>Self-test only: the list a helper would have been sent.</summary>
        internal void SetSentForTest(IReadOnlyList<KeyValuePair<HotkeyGesture, Action>> list) { lock (_gate) _sent = list; }

        private void Drop(NamedPipeServerStream pipe)
        {
            if (pipe == null) return;
            lock (_gate) { if (_pipe == pipe) { _pipe = null; _held.Clear(); } }
            try { pipe.Dispose(); } catch (IOException) { }
        }

        private void Stop()
        {
            NamedPipeServerStream pipe; Process helper;
            lock (_gate) { pipe = _pipe; helper = _helper; _helper = null; }
            Drop(pipe); // the helper ends when its pipe closes
            // an update replaces NoCap.exe next, which the helper still has open until it's gone
            if (helper != null) { try { helper.WaitForExit(2000); } catch (Exception ex) { Log.Warn("Shortcuts over administrator programs: " + ex.Message); } }
        }

        public void Dispose()
        {
            lock (_gate) _disposed = true;
            Stop();
        }

        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetNamedPipeClientProcessId(IntPtr pipe, out uint pid);
    }

    /// <summary>
    /// The administrator side: NoCap.exe --admin-keys &lt;pipe&gt; &lt;NoCap's process id&gt;. Its keyboard hook is set only while NoCap
    /// says an administrator window is in front. It takes only the listed shortcuts, reports them by number, keeps no other key,
    /// writes no file, and ends when NoCap does. It refuses keys that type text, so it can't be used to read typing.
    /// </summary>
    internal static class AdminKeysHelper
    {
        public const string Argument = "--admin-keys";

        private static readonly HashSet<int> Held = new HashSet<int>();
        private static List<HotkeyGesture> _keys = new List<HotkeyGesture>();
        private static NamedPipeClientStream _pipe;
        private static IntPtr _hook;
        private static readonly LowLevelKeyboardProc Proc = OnKey;

        public static int Run(string[] args)
        {
            if (args.Length < 3 || !uint.TryParse(args[2], out uint parent)) return 2;
            // Identification: the normal NoCap at the other end can't borrow this process's administrator rights
            using (_pipe = new NamedPipeClientStream(".", args[1], PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification))
            {
                _pipe.Connect(10000);
                if (!GetNamedPipeServerProcessId(_pipe.SafePipeHandle.DangerousGetHandle(), out uint server) || server != parent) return 3;
                using (var window = new Control())
                {
                    window.CreateControl();
                    var handle = window.Handle; // made here, so the reader can hand work to this thread
                    new Thread(() => Read(window, parent)) { IsBackground = true, Name = "NoCap administrator shortcuts" }.Start();
                    System.Windows.Forms.Application.Run();
                }
                Unhook();
            }
            return 0;
        }

        private static void Read(Control window, uint parent)
        {
            try
            {
                using (var reader = new StreamReader(_pipe, Encoding.ASCII, false, 256, leaveOpen: true))
                    for (string line; (line = reader.ReadLine()) != null;) { string l = line; window.BeginInvoke(new Action(() => Handle(l, parent))); }
            }
            catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException || ex is InvalidOperationException) { }
            Environment.Exit(0); // NoCap closed or let go
        }

        private static void Handle(string line, uint parent)
        {
            if (line == "idle") { Unhook(); return; }
            if (line.StartsWith("watch ", StringComparison.Ordinal))
            {
                Unhook();
                _keys = Parse(line.Substring(6));
                _hook = SetWindowsHookEx(WH_KEYBOARD_LL, Proc, GetModuleHandle(null), 0);
            }
            else if (line.StartsWith("front ", StringComparison.Ordinal) && long.TryParse(line.Substring(6), NumberStyles.None, CultureInfo.InvariantCulture, out long h))
            {
                var hwnd = new IntPtr(h);
                GetWindowThreadProcessId(hwnd, out uint pid);
                if (pid == parent) BringForward(hwnd);
            }
        }

        private static void BringForward(IntPtr hwnd)
        {
            uint front = GetWindowThreadProcessId(GetForegroundWindow(), out _), me = GetCurrentThreadId();
            bool joined = front != 0 && front != me && AttachThreadInput(me, front, true);
            try { SetForegroundWindow(hwnd); }
            finally { if (joined) AttachThreadInput(me, front, false); }
        }

        private static void Unhook()
        {
            if (_hook != IntPtr.Zero) { UnhookWindowsHookEx(_hook); _hook = IntPtr.Zero; }
            foreach (int i in Held) Report("up", i);
            Held.Clear();
        }

        private static IntPtr OnKey(int code, IntPtr wParam, IntPtr lParam)
        {
            if (code >= 0)
            {
                int vk = Marshal.ReadInt32(lParam), msg = wParam.ToInt32();
                if (Decide((Keys)vk, msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN)) return new IntPtr(1);
            }
            return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
        }

        private static bool Decide(Keys key, bool down)
        {
            int held = -1;
            foreach (int i in Held) if (_keys[i].Key == key) held = i;
            if (held >= 0) { if (!down) { Held.Remove(held); Report("up", held); } return true; }
            if (!down) return false;
            int hit = Find(_keys, key, Down(VK_CONTROL), Down(VK_SHIFT), Down(VK_MENU), Down(VK_LWIN) || Down(VK_RWIN));
            if (hit < 0) return false;
            Held.Add(hit);
            Report("down", hit);
            return true;
        }

        /// <summary>The place of the shortcut these keys make, or -1.</summary>
        internal static int Find(IReadOnlyList<HotkeyGesture> keys, Keys key, bool ctrl, bool shift, bool alt, bool win)
        {
            var pressed = new HotkeyGesture(key, ctrl, shift, alt, win);
            for (int i = 0; i < keys.Count; i++) if (!keys[i].IsEmpty && keys[i].Equals(pressed)) return i;
            return -1;
        }

        private static void Report(string what, int i)
        {
            try
            {
                var bytes = Encoding.ASCII.GetBytes(what + " " + i.ToString(CultureInfo.InvariantCulture) + "\n");
                _pipe.Write(bytes, 0, bytes.Length);
            }
            catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException || ex is InvalidOperationException) { }
        }

        /// <summary>Shortcuts as "modifiers:key" numbers, separated by ";".</summary>
        internal static string Format(IEnumerable<HotkeyGesture> keys) =>
            string.Join(";", keys.Select(g => g.Modifiers.ToString(CultureInfo.InvariantCulture) + ":" + ((int)g.Key).ToString(CultureInfo.InvariantCulture)));

        /// <summary>Reads <see cref="Format"/>. A shortcut that isn't allowed stays as an empty one, so the places still match.</summary>
        internal static List<HotkeyGesture> Parse(string text)
        {
            var list = new List<HotkeyGesture>();
            foreach (var part in text.Split(';').Take(200))
            {
                var n = part.Split(':');
                var g = default(HotkeyGesture);
                if (n.Length == 2 && uint.TryParse(n[0], out uint m) && int.TryParse(n[1], out int k))
                    g = new HotkeyGesture((Keys)k, (m & Native.MOD_CONTROL) != 0, (m & Native.MOD_SHIFT) != 0, (m & Native.MOD_ALT) != 0, (m & Native.MOD_WIN) != 0);
                list.Add(IsAllowed(g) ? g : default);
            }
            return list;
        }

        /// <summary>Keys that type or edit text count only with Ctrl, Alt or Win.</summary>
        internal static bool IsAllowed(HotkeyGesture g)
        {
            if (g.IsEmpty || HotkeyGesture.IsModifierKey(g.Key)) return false;
            if (g.Ctrl || g.Alt || g.Win) return true;
            return (g.Key >= Keys.F1 && g.Key <= Keys.F24) || g.Key == Keys.PrintScreen || g.Key == Keys.Pause || g.Key == Keys.Scroll || g.Key == Keys.Insert
                || (g.Key >= Keys.BrowserBack && g.Key <= Keys.LaunchApplication2);
        }

        private const int WH_KEYBOARD_LL = 13, WM_KEYDOWN = 0x0100, WM_SYSKEYDOWN = 0x0104;
        private const int VK_SHIFT = 0x10, VK_CONTROL = 0x11, VK_MENU = 0x12, VK_LWIN = 0x5B, VK_RWIN = 0x5C;
        private static bool Down(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;
        private delegate IntPtr LowLevelKeyboardProc(int code, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int id, LowLevelKeyboardProc fn, IntPtr mod, uint thread);
        [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vk);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint from, uint to, bool attach);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string name);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetNamedPipeServerProcessId(IntPtr pipe, out uint pid);
    }

    /// <summary>Windows' integrity levels: a program can't see keys meant for one with a higher level.</summary>
    internal static class Integrity
    {
        public const int Unknown = -1, High = 0x3000;
        private static int? _own;

        public static int Own => (_own ?? (_own = OfProcess((uint)Process.GetCurrentProcess().Id))).Value;

        public static bool IsAbove(int window, int own) => window != Unknown && own != Unknown && window > own;

        public static int OfWindow(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return Unknown;
            GetWindowThreadProcessId(hwnd, out uint pid);
            return OfProcess(pid);
        }

        public static int OfProcess(uint pid)
        {
            if (pid == 0) return Unknown;
            IntPtr process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid), token = IntPtr.Zero, buffer = IntPtr.Zero;
            if (process == IntPtr.Zero) return Unknown;
            try
            {
                if (!OpenProcessToken(process, TOKEN_QUERY, out token)) return Unknown;
                GetTokenInformation(token, TokenIntegrityLevel, IntPtr.Zero, 0, out int size);
                if (size <= 0) return Unknown;
                buffer = Marshal.AllocHGlobal(size);
                if (!GetTokenInformation(token, TokenIntegrityLevel, buffer, size, out size)) return Unknown;
                IntPtr sid = Marshal.ReadIntPtr(buffer);
                int count = Marshal.ReadByte(GetSidSubAuthorityCount(sid));
                return Marshal.ReadInt32(GetSidSubAuthority(sid, count - 1));
            }
            finally
            {
                if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer);
                if (token != IntPtr.Zero) CloseHandle(token);
                CloseHandle(process);
            }
        }

        private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000, TOKEN_QUERY = 8;
        private const int TokenIntegrityLevel = 25;
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
        [DllImport("advapi32.dll", SetLastError = true)] private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
        [DllImport("advapi32.dll", SetLastError = true)] private static extern bool GetTokenInformation(IntPtr token, int what, IntPtr buffer, int length, out int needed);
        [DllImport("advapi32.dll")] private static extern IntPtr GetSidSubAuthority(IntPtr sid, int index);
        [DllImport("advapi32.dll")] private static extern IntPtr GetSidSubAuthorityCount(IntPtr sid);
    }
}
