using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;

namespace NoCap.Guides
{
    /// <summary>
    /// Records a guide while you work: every click (with a picture of the window taken the moment the button goes
    /// down, before anything changes), typing in bursts, shortcuts, scrolling, apps that open, close or come to the
    /// front. <see cref="GuideStepWriter"/> turns the result into numbered steps.
    ///
    /// Privacy: the mouse and keyboard hooks exist only between <see cref="Start"/> and <see cref="StopAsync"/>, while
    /// the recorder bar is on screen. Typed text is kept in memory for the guide being recorded and is never logged;
    /// text typed into a password box (UI Automation IsPassword, or an Edit with ES_PASSWORD) is never kept; typing
    /// can be switched off (<see cref="RecordTyping"/>); NoCap's own windows are left out.
    /// </summary>
    internal sealed class GuideRecorder : IDisposable
    {
        /// <summary>At most this many pictures per recording (each is a window-sized PNG).</summary>
        public const int MaxPictures = 400;
        /// <summary>A typing burst ends after this long without a key.</summary>
        public const int TypingIdleMs = 1500;
        private const int TickMs = 250, AppEveryTicks = 3;

        private readonly List<RecordedAction> _actions = new List<RecordedAction>();
        private readonly object _gate = new object();
        private readonly BlockingCollection<Action> _jobs = new BlockingCollection<Action>();
        private readonly LowLevelProc _mouseProc, _keyProc;
        private readonly WinEventProc _winProc;
        private readonly int _ownPid = Process.GetCurrentProcess().Id;
        private readonly Dictionary<int, (string Process, string App)> _names = new Dictionary<int, (string, string)>();
        private Thread _thread, _worker;
        private volatile uint _threadId;
        private IntPtr _mouseHook, _keyHook, _eventHook;
        private int _pictures, _ticks;
        private volatile bool _paused, _stopping;

        // hook-thread state
        private RecordedAction _down, _typing;
        private StringBuilder _typed;
        private IntPtr _typingFocus;
        private DateTime _lastKey, _lastDown;
        private int _lastForegroundPid;
        private HashSet<int> _apps = new HashSet<int>();
        private readonly Dictionary<int, (DateTime First, IntPtr Window)> _appearing = new Dictionary<int, (DateTime, IntPtr)>();
        private readonly Dictionary<int, int> _missing = new Dictionary<int, int>();

        /// <summary>Folder for this recording's pictures (deleted by the caller once the guide has its copies).</summary>
        public string Folder { get; }
        /// <summary>Keep what is typed (never in password boxes). Off: steps say "Type your text".</summary>
        public bool RecordTyping { get; set; } = true;
        public bool Paused { get => _paused; set { _paused = value; } }
        /// <summary>The recorder bar: clicks on it are never recorded.</summary>
        public IntPtr IgnoreWindow { get; set; }
        /// <summary>Self-test only: record NoCap's own windows too (apart from <see cref="IgnoreWindow"/>).</summary>
        internal bool IncludeOwnWindows { get; set; }
        public bool Hooked => _mouseHook != IntPtr.Zero && _keyHook != IntPtr.Zero;
        public bool Running => _thread != null;

        /// <summary>Steps so far (raised on the recorder's own thread).</summary>
        public event Action<int> Changed;

        public int Count { get { lock (_gate) return _actions.Count; } }

        public GuideRecorder(string folder)
        {
            Folder = folder;
            _mouseProc = OnMouse;
            _keyProc = OnKey;
            _winProc = OnWinEvent;
        }

        public void Start()
        {
            if (_thread != null) return;
            Directory.CreateDirectory(Folder);
            _worker = new Thread(Work) { IsBackground = true, Name = "NoCap guide recorder pictures" };
            _worker.Start();
            using (var ready = new ManualResetEventSlim())
            {
                _thread = new Thread(() => Loop(ready)) { IsBackground = true, Name = "NoCap guide recorder", Priority = ThreadPriority.Highest };
                _thread.SetApartmentState(ApartmentState.STA);
                _thread.Start();
                ready.Wait(3000);
            }
            Log.Info("Guide recorder started" + (Hooked ? "" : " without its mouse and keyboard hooks"));
        }

        /// <summary>Stops the hooks, finishes the pictures still being written, and returns what was recorded.</summary>
        public Task<List<RecordedAction>> StopAsync()
        {
            return Task.Run(() =>
            {
                StopHooks();
                _jobs.CompleteAdding();
                _worker?.Join(15000);
                List<RecordedAction> list;
                lock (_gate) list = _actions.OrderBy(a => a.At).ToList();
                Log.Info("Guide recorder stopped: " + list.Count + " actions, " + _pictures + " pictures"); // counts only, never what was typed
                return list;
            });
        }

        private void StopHooks()
        {
            _stopping = true;
            var t = _thread;
            if (t == null) return;
            if (_threadId != 0) PostThreadMessage(_threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
            t.Join(5000);
            _thread = null;
        }

        public void Dispose()
        {
            StopHooks();
            if (!_jobs.IsAddingCompleted) _jobs.CompleteAdding();
        }

        /// <summary>Throws the recording away: stops and deletes its pictures.</summary>
        public void Discard()
        {
            Dispose();
            _worker?.Join(5000);
            lock (_gate) _actions.Clear();
            try { if (Directory.Exists(Folder)) Directory.Delete(Folder, true); } catch (Exception ex) { Log.Warn("Guide recording folder not deleted: " + ex.Message); }
        }

        // ---------------- hook thread ----------------

        private void Loop(ManualResetEventSlim ready)
        {
            _threadId = GetCurrentThreadId();
            PeekMessage(out MSG msg, IntPtr.Zero, 0, 0, PM_NOREMOVE);
            IntPtr module = GetModuleHandle(null);
            _mouseHook = SetWindowsHookEx(WH_MOUSE_LL, _mouseProc, module, 0);
            if (_mouseHook == IntPtr.Zero) Log.Warn("Guide recorder: mouse hook not set, error " + Marshal.GetLastWin32Error());
            _keyHook = SetWindowsHookEx(WH_KEYBOARD_LL, _keyProc, module, 0);
            if (_keyHook == IntPtr.Zero) Log.Warn("Guide recorder: keyboard hook not set, error " + Marshal.GetLastWin32Error());
            _eventHook = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, _winProc, 0, 0, WINEVENT_OUTOFCONTEXT);
            SetTimer(IntPtr.Zero, IntPtr.Zero, TickMs, IntPtr.Zero);
            try
            {
                _apps = new HashSet<int>(AppWindows().Keys);
                _lastForegroundPid = PidOf(GetForegroundWindow());
            }
            catch (Exception ex) { Log.Warn("Guide recorder: " + ex.Message); }
            try { ready.Set(); } catch (ObjectDisposedException) { }
            while (GetMessage(out msg, IntPtr.Zero, 0, 0) > 0)
            {
                if (msg.message == WM_TIMER && msg.hwnd == IntPtr.Zero)
                {
                    try { Tick(); } catch (Exception ex) { Log.Warn("Guide recorder: " + ex.Message); }
                    continue;
                }
                TranslateMessage(ref msg);
                DispatchMessage(ref msg);
            }
            try { if (!_paused) FinishTyping(""); } catch (Exception ex) { Log.Warn("Guide recorder: " + ex.Message); }
            if (_mouseHook != IntPtr.Zero) { UnhookWindowsHookEx(_mouseHook); _mouseHook = IntPtr.Zero; }
            if (_keyHook != IntPtr.Zero) { UnhookWindowsHookEx(_keyHook); _keyHook = IntPtr.Zero; }
            if (_eventHook != IntPtr.Zero) { UnhookWinEvent(_eventHook); _eventHook = IntPtr.Zero; }
        }

        private void Tick()
        {
            if (_typing != null && (DateTime.UtcNow - _lastKey).TotalMilliseconds >= TypingIdleMs) FinishTyping("");
            if (++_ticks % AppEveryTicks == 0 && !_paused) TrackApps();
        }

        private IntPtr OnMouse(int code, IntPtr wParam, IntPtr lParam)
        {
            if (code >= 0 && !_paused && !_stopping)
            {
                try
                {
                    var m = (MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(MSLLHOOKSTRUCT));
                    Mouse(wParam.ToInt32(), new Point(m.x, m.y), m.mouseData);
                }
                catch (Exception ex) { Log.Warn("Guide recorder: " + ex.Message); }
            }
            return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
        }

        private void Mouse(int msg, Point p, uint data)
        {
            if (msg == WM_MOUSEMOVE) return;
            if (msg == WM_LBUTTONUP)
            {
                var d = _down;
                _down = null;
                if (d != null)
                {
                    int drag = Math.Max(8, GetSystemMetrics(SM_CXDRAG) * 2);
                    if (Math.Abs(p.X - d.Point.X) > drag || Math.Abs(p.Y - d.Point.Y) > drag) { d.Kind = RecordedKind.Drag; d.End = p; }
                }
                return;
            }
            if (msg != WM_LBUTTONDOWN && msg != WM_RBUTTONDOWN && msg != WM_MBUTTONDOWN && msg != WM_MOUSEWHEEL) return;

            IntPtr hwnd = WindowFromPoint(new POINT { X = p.X, Y = p.Y });
            IntPtr root = GetAncestor(hwnd, GA_ROOT), owner = GetAncestor(hwnd, GA_ROOTOWNER);
            if (Ignored(root) || Ignored(owner)) return;

            FinishTyping("");
            if (msg == WM_MOUSEWHEEL)
            {
                int notches = Math.Sign((short)(data >> 16));
                if (notches == 0) return;
                lock (_gate)
                {
                    var last = _actions.LastOrDefault();
                    if (last != null && last.Kind == RecordedKind.Scroll && last.ProcessId == PidOf(owner) && Math.Sign(last.Count) == notches && (DateTime.UtcNow - last.At).TotalSeconds < 3)
                    { last.Count += notches; return; }
                }
                var s = NewAction(RecordedKind.Scroll, owner, p);
                s.Count = notches;
                Add(s);
                return;
            }

            _lastDown = DateTime.UtcNow;
            var kind = msg == WM_RBUTTONDOWN ? RecordedKind.RightClick : msg == WM_MBUTTONDOWN ? RecordedKind.MiddleClick : RecordedKind.Click;
            var a = NewAction(kind, owner, p);
            Shoot(a, ShotBounds(owner, root, p));
            var at = p;
            Queue(() => DescribeAt(a, at));
            if (kind == RecordedKind.Click) _down = a;
            Add(a);
        }

        private IntPtr OnKey(int code, IntPtr wParam, IntPtr lParam)
        {
            if (code >= 0 && !_paused && !_stopping)
            {
                int msg = wParam.ToInt32();
                if (msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN)
                {
                    try
                    {
                        var k = (KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(KBDLLHOOKSTRUCT));
                        Key((int)k.vkCode, (int)k.scanCode);
                    }
                    catch (Exception ex) { Log.Warn("Guide recorder: keyboard " + ex.GetType().Name); } // never the key
                }
            }
            return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
        }

        private static readonly int[] ModifierKeys = { 0x10, 0x11, 0x12, 0xA0, 0xA1, 0xA2, 0xA3, 0xA4, 0xA5, 0x5B, 0x5C, 0x14, 0x90, 0x91 };

        private void Key(int vk, int scan)
        {
            if (ModifierKeys.Contains(vk)) return;
            IntPtr fg = GetForegroundWindow();
            if (Ignored(fg)) return;
            bool ctrl = Down(0x11), alt = Down(0x12), shift = Down(0x10), win = Down(0x5B) || Down(0x5C);
            _lastKey = DateTime.UtcNow;
            string ch = Translate(fg, vk, scan, shift, ctrl && alt);
            bool printable = ch.Length > 0 && !char.IsControl(ch[0]);
            if (!printable && GuideStepWriter.Unnamed(vk)) return; // vendor and media keys (often 0xFF) say nothing to a reader

            if ((ctrl || alt || win) && !(ctrl && alt && printable))
            {
                FinishTyping("");
                string combo = (ctrl ? "Ctrl+" : "") + (alt ? "Alt+" : "") + (shift ? "Shift+" : "") + (win ? "Windows+" : "") + GuideStepWriter.KeyName(vk);
                AddKeys(fg, combo);
                return;
            }
            if (_typing != null && (vk == 0x0D || vk == 0x09)) { FinishTyping(GuideStepWriter.KeyName(vk)); return; }
            if (_typing != null && vk == 0x08) { if (_typed.Length > 0) _typed.Length--; return; }
            if (printable)
            {
                IntPtr focus = FocusOf(fg);
                if (_typing != null && (focus != _typingFocus || PidOf(fg) != _typing.ProcessId)) FinishTyping("");
                if (_typing == null) BeginTyping(fg, focus);
                if (!_typing.Secret && RecordTyping) _typed.Append(ch);
                return;
            }
            FinishTyping("");
            AddKeys(fg, (shift ? "Shift+" : "") + GuideStepWriter.KeyName(vk));
        }

        private void AddKeys(IntPtr fg, string combo)
        {
            lock (_gate)
            {
                var last = _actions.LastOrDefault();
                if (last != null && last.Kind == RecordedKind.Keys && last.Text == combo && (DateTime.UtcNow - last.At).TotalSeconds < 3) { last.Count++; last.At = DateTime.UtcNow; return; }
            }
            var a = NewAction(RecordedKind.Keys, GetAncestor(fg, GA_ROOTOWNER), Point.Empty);
            a.Text = combo;
            Add(a);
        }

        private void BeginTyping(IntPtr fg, IntPtr focus)
        {
            var owner = GetAncestor(fg, GA_ROOTOWNER);
            var a = NewAction(RecordedKind.Type, owner == IntPtr.Zero ? fg : owner, Point.Empty);
            _typing = a;
            _typed = new StringBuilder();
            _typingFocus = focus;
            a.Secret = IsPasswordEdit(focus);
            var caret = CaretOf(fg);
            if (caret.HasValue) a.Point = caret.Value;
            Queue(() => DescribeFocus(a));
            Add(a);
        }

        /// <summary>Ends a typing burst: keeps the text (never for a password box) and takes its picture, text and all.</summary>
        private void FinishTyping(string endKey)
        {
            var a = _typing;
            if (a == null) return;
            _typing = null;
            lock (_gate)
            {
                a.EndKey = endKey ?? "";
                a.Text = a.Secret || !RecordTyping ? "" : _typed.ToString();
            }
            _typed = null;
            IntPtr fg = GetForegroundWindow();
            IntPtr owner = GetAncestor(fg, GA_ROOTOWNER);
            var p = a.Point != Point.Empty ? a.Point : Center(Native.VisibleBounds(owner));
            Shoot(a, ShotBounds(owner, fg, p));
        }

        private void OnWinEvent(IntPtr hook, uint ev, IntPtr hwnd, int obj, int child, uint thread, uint time)
        {
            if (_paused || _stopping || hwnd == IntPtr.Zero) return;
            try
            {
                var owner = GetAncestor(hwnd, GA_ROOTOWNER);
                if (Ignored(owner)) return;
                int pid = PidOf(owner);
                if (pid == 0 || pid == _lastForegroundPid) return;
                _lastForegroundPid = pid;
                if ((DateTime.UtcNow - _lastDown).TotalMilliseconds < 800) return; // the click already says where
                if (!IsAppWindow(owner)) return;
                FinishTyping("");
                Add(NewAction(RecordedKind.Switched, owner, Point.Empty));
            }
            catch (Exception ex) { Log.Warn("Guide recorder: " + ex.Message); }
        }

        /// <summary>Apps that opened (once their window has had a moment to draw) or closed (gone for two looks).</summary>
        private void TrackApps()
        {
            var now = AppWindows();
            var stamp = DateTime.UtcNow;
            foreach (var kv in now)
            {
                if (_apps.Contains(kv.Key)) { _missing.Remove(kv.Key); continue; }
                if (!_appearing.TryGetValue(kv.Key, out var seen)) { _appearing[kv.Key] = (stamp, kv.Value); continue; }
                _appearing.Remove(kv.Key);
                _apps.Add(kv.Key);
                var a = NewAction(RecordedKind.AppOpened, kv.Value, Point.Empty);
                a.At = seen.First;
                Shoot(a, ShotBounds(kv.Value, kv.Value, Center(Native.VisibleBounds(kv.Value))));
                Add(a);
            }
            foreach (int pid in _apps.ToList())
            {
                if (now.ContainsKey(pid)) continue;
                _missing.TryGetValue(pid, out int n);
                if (++n < 2) { _missing[pid] = n; continue; }
                _missing.Remove(pid);
                _apps.Remove(pid);
                var a = new RecordedAction { Kind = RecordedKind.AppClosed, At = stamp, ProcessId = pid };
                lock (_gate) if (_names.TryGetValue(pid, out var known)) { a.Process = known.Process; a.App = known.App; }
                if (a.App.Length == 0 && a.Process.Length == 0) continue; // never seen it do anything: nothing to name
                Add(a);
            }
            foreach (int pid in _appearing.Keys.ToList()) if (!now.ContainsKey(pid)) _appearing.Remove(pid);
        }

        /// <summary>Process id → its main app window, for every visible app window (not NoCap's, not the shell's).</summary>
        private Dictionary<int, IntPtr> AppWindows()
        {
            var map = new Dictionary<int, IntPtr>();
            Native.EnumWindows((h, l) =>
            {
                if (!IsAppWindow(h)) return true;
                int pid = PidOf(h);
                if (pid != 0 && !map.ContainsKey(pid) && !Ignored(h)) map[pid] = h;
                return true;
            }, IntPtr.Zero);
            return map;
        }

        private static readonly string[] ShellClasses = { "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "Windows.UI.Core.CoreWindow", "ApplicationFrameWindow" };

        private static bool IsAppWindow(IntPtr h)
        {
            if (h == IntPtr.Zero || !Native.IsWindowVisible(h) || Native.IsCloaked(h)) return false;
            if (GetWindow(h, Native.GW_OWNER) != IntPtr.Zero) return false;
            if ((GetWindowLong(h, Native.GWL_EXSTYLE) & Native.WS_EX_TOOLWINDOW) != 0) return false;
            if (Native.WindowText(h).Length == 0) return false;
            return !ShellClasses.Contains(Native.ClassName(h));
        }

        private bool Ignored(IntPtr h)
        {
            if (h == IntPtr.Zero) return false;
            if (IgnoreWindow != IntPtr.Zero && (h == IgnoreWindow || GetAncestor(h, GA_ROOTOWNER) == IgnoreWindow)) return true;
            return !IncludeOwnWindows && PidOf(h) == _ownPid;
        }

        private RecordedAction NewAction(RecordedKind kind, IntPtr window, Point p)
        {
            int pid = PidOf(window);
            var names = NameOf(pid);
            return new RecordedAction
            {
                Kind = kind, At = DateTime.UtcNow, Point = p, ProcessId = pid,
                Process = names.Process, App = names.App, Window = window == IntPtr.Zero ? "" : Native.WindowText(window),
            };
        }

        private void Add(RecordedAction a)
        {
            int n;
            lock (_gate) { _actions.Add(a); n = _actions.Count; }
            try { Changed?.Invoke(n); } catch (Exception ex) { Log.Warn("Guide recorder: " + ex.Message); }
        }

        /// <summary>Takes the picture now (on the hook thread, before the click reaches the app) and writes it on the worker.</summary>
        private void Shoot(RecordedAction a, Rectangle bounds)
        {
            if (bounds.Width < 8 || bounds.Height < 8 || Interlocked.Increment(ref _pictures) > MaxPictures) return;
            Bitmap bmp;
            try { bmp = ScreenCapture.CaptureRect(bounds, includeCursor: false); }
            catch (Exception ex) { Log.Warn("Guide recorder: picture failed: " + ex.Message); return; }
            string path = Path.Combine(Folder, _pictures.ToString("0000") + ".png");
            lock (_gate) { a.ImageBounds = bounds; a.Image = path; }
            Queue(() =>
            {
                try { bmp.Save(path, ImageFormat.Png); }
                catch (Exception ex) { Log.Warn("Guide recorder: picture not saved: " + ex.Message); lock (_gate) a.Image = null; }
                finally { bmp.Dispose(); }
            });
        }

        /// <summary>The window and anything it has open (a menu, a drop-down) on the screen where it happened.</summary>
        internal static Rectangle ShotBounds(IntPtr owner, IntPtr root, Point p)
        {
            var monitor = System.Windows.Forms.Screen.FromPoint(p).Bounds;
            var r = Rectangle.Empty;
            foreach (var h in new[] { owner, root })
            {
                if (h == IntPtr.Zero || Native.IsIconic(h) || ShellClasses.Take(4).Contains(Native.ClassName(h))) continue;
                var b = Native.VisibleBounds(h);
                if (b.Width <= 0 || b.Height <= 0) continue;
                r = r.IsEmpty ? b : Rectangle.Union(r, b);
            }
            if (r.Width < 40 || r.Height < 40) r = monitor;
            r = Rectangle.Intersect(r, monitor);
            if (p != Point.Empty && !r.Contains(p)) r = monitor;
            return r;
        }

        private static Point Center(Rectangle r) => r.IsEmpty ? Point.Empty : new Point(r.X + r.Width / 2, r.Y + r.Height / 2);

        private (string Process, string App) NameOf(int pid)
        {
            if (pid == 0) return ("", "");
            lock (_gate) if (_names.TryGetValue(pid, out var known)) return known;
            string process = "", app = "";
            try
            {
                string path = ImagePath(pid);
                if (!string.IsNullOrEmpty(path))
                {
                    process = Path.GetFileNameWithoutExtension(path);
                    try { app = FileVersionInfo.GetVersionInfo(path).FileDescription ?? ""; } catch { }
                }
                if (process.Length == 0) using (var p = Process.GetProcessById(pid)) process = p.ProcessName;
            }
            catch { }
            app = FriendlyApp(process, app);
            lock (_gate) _names[pid] = (process, app);
            return (process, app);
        }

        /// <summary>The name people use: "File Explorer" for explorer.exe, the file description elsewhere ("Notepad"), else the program name.</summary>
        internal static string FriendlyApp(string process, string description)
        {
            if (string.Equals(process, "explorer", StringComparison.OrdinalIgnoreCase)) return "File Explorer";
            description = (description ?? "").Trim();
            if (description.Length > 0 && description.Length <= 48 && !description.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return description;
            return process ?? "";
        }

        private static string ImagePath(int pid)
        {
            IntPtr h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (h == IntPtr.Zero) return null;
            try
            {
                var sb = new StringBuilder(1024);
                int size = sb.Capacity;
                return QueryFullProcessImageName(h, 0, sb, ref size) ? sb.ToString() : null;
            }
            finally { CloseHandle(h); }
        }

        private static int PidOf(IntPtr h)
        {
            if (h == IntPtr.Zero) return 0;
            Native.GetWindowThreadProcessId(h, out uint pid);
            return (int)pid;
        }

        private static bool Down(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

        /// <summary>The character a key types in the foreground window's keyboard layout, or "" (dead keys are left alone so accents still work).</summary>
        private static string Translate(IntPtr fg, int vk, int scan, bool shift, bool altGr)
        {
            uint thread = GetWindowThreadProcessId(fg, IntPtr.Zero);
            IntPtr layout = GetKeyboardLayout(thread);
            if ((MapVirtualKeyEx((uint)vk, MAPVK_VK_TO_CHAR, layout) & 0x80000000) != 0) return ""; // dead key
            var state = new byte[256];
            if (shift) state[0x10] = 0x80;
            if (altGr) { state[0x11] = 0x80; state[0x12] = 0x80; }
            if ((GetKeyState(0x14) & 1) != 0) state[0x14] = 0x01;
            var sb = new StringBuilder(8);
            int n = ToUnicodeEx((uint)vk, (uint)scan, state, sb, sb.Capacity, 4 /* don't change the keyboard state (Windows 10 1607+) */, layout);
            return n > 0 ? sb.ToString(0, n) : "";
        }

        private static IntPtr FocusOf(IntPtr fg)
        {
            var info = new GUITHREADINFO { cbSize = Marshal.SizeOf(typeof(GUITHREADINFO)) };
            uint thread = GetWindowThreadProcessId(fg, IntPtr.Zero);
            return GetGUIThreadInfo(thread, ref info) && info.hwndFocus != IntPtr.Zero ? info.hwndFocus : fg;
        }

        private static Point? CaretOf(IntPtr fg)
        {
            var info = new GUITHREADINFO { cbSize = Marshal.SizeOf(typeof(GUITHREADINFO)) };
            uint thread = GetWindowThreadProcessId(fg, IntPtr.Zero);
            if (!GetGUIThreadInfo(thread, ref info) || info.hwndCaret == IntPtr.Zero) return null;
            var r = info.rcCaret;
            if (r.Right - r.Left <= 0 && r.Bottom - r.Top <= 0) return null;
            var pt = new POINT { X = r.Left, Y = (r.Top + r.Bottom) / 2 };
            ClientToScreen(info.hwndCaret, ref pt);
            return new Point(pt.X, pt.Y);
        }

        private static bool IsPasswordEdit(IntPtr focus) =>
            focus != IntPtr.Zero && Native.ClassName(focus).IndexOf("Edit", StringComparison.OrdinalIgnoreCase) >= 0 && (GetWindowLong(focus, GWL_STYLE) & ES_PASSWORD) != 0;

        // ---------------- worker: pictures and UI Automation ----------------

        private void Queue(Action job)
        {
            try { if (!_jobs.IsAddingCompleted) _jobs.Add(job); }
            catch (InvalidOperationException) { }
        }

        private void Work()
        {
            foreach (var job in _jobs.GetConsumingEnumerable())
            {
                try { job(); } catch (Exception ex) { Log.Warn("Guide recorder: " + ex.Message); }
            }
        }

        /// <summary>UI Automation can hang on a busy app, so each question waits at most this long.</summary>
        private const int AskMs = 2000;

        private void DescribeAt(RecordedAction a, Point p)
        {
            var found = Ask(() => Describe(AutomationElement.FromPoint(new System.Windows.Point(p.X, p.Y))));
            if (found.Name == null) return;
            lock (_gate)
            {
                if (string.Equals(found.Name, a.Window, StringComparison.OrdinalIgnoreCase)) return; // the window itself says nothing new
                a.Element = found.Name;
                a.ElementType = found.Type;
            }
        }

        private void DescribeFocus(RecordedAction a)
        {
            var found = Ask(() =>
            {
                var el = AutomationElement.FocusedElement;
                if (el == null) return (null, null, false, Rectangle.Empty);
                bool secret = false;
                try { secret = el.Current.IsPassword; } catch { }
                var d = Describe(el);
                var b = el.Current.BoundingRectangle;
                var rect = b.IsEmpty || double.IsInfinity(b.Width) ? Rectangle.Empty : new Rectangle((int)b.X, (int)b.Y, (int)b.Width, (int)b.Height);
                return (d.Name, d.Type, secret, rect);
            });
            lock (_gate)
            {
                if (found.Item3) { a.Secret = true; a.Text = ""; }
                if (found.Item1 != null && !string.Equals(found.Item1, a.Window, StringComparison.OrdinalIgnoreCase)) { a.Element = found.Item1; a.ElementType = found.Item2 ?? ""; }
                else if (found.Item2 == "box") a.ElementType = "box";
                if (a.Point == Point.Empty && !found.Item4.IsEmpty) a.Point = new Point(found.Item4.X + Math.Min(12, found.Item4.Width / 2), found.Item4.Y + found.Item4.Height / 2);
            }
        }

        private static T Ask<T>(Func<T> question)
        {
            var t = Task.Run(question);
            try { return t.Wait(AskMs) ? t.Result : default(T); }
            catch { return default(T); }
        }

        /// <summary>The control a person would name: the element, or the button or item it sits in (a label inside a button).</summary>
        internal static (string Name, string Type) Describe(AutomationElement el)
        {
            if (el == null) return (null, null);
            string name = null;
            var walker = TreeWalker.ControlViewWalker;
            var cur = el;
            for (int i = 0; i < 4 && cur != null; i++)
            {
                ControlType ct; string n;
                try { ct = cur.Current.ControlType; n = cur.Current.Name; }
                catch { break; }
                if (string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(n)) name = n.Trim();
                string type = TypeWord(ct);
                if (type != null)
                {
                    if (!string.IsNullOrWhiteSpace(n)) name = n.Trim();
                    else if (ct == ControlType.Edit || ct == ControlType.ComboBox)
                    {
                        try { var label = cur.Current.LabeledBy; if (label != null && !string.IsNullOrWhiteSpace(label.Current.Name)) name = label.Current.Name.Trim(); } catch { }
                    }
                    return (name ?? "", type);
                }
                if (ct == ControlType.Window || ct == ControlType.Pane && i > 0) break;
                try { cur = walker.GetParent(cur); } catch { break; }
            }
            return (name, "");
        }

        private static string TypeWord(ControlType ct)
        {
            if (ct == ControlType.Button || ct == ControlType.SplitButton) return "button";
            if (ct == ControlType.MenuItem) return "menu item";
            if (ct == ControlType.TabItem) return "tab";
            if (ct == ControlType.Hyperlink) return "link";
            if (ct == ControlType.CheckBox) return "check box";
            if (ct == ControlType.RadioButton) return "option";
            if (ct == ControlType.ListItem) return "list item";
            if (ct == ControlType.TreeItem) return "tree item";
            if (ct == ControlType.DataItem) return "row";
            if (ct == ControlType.Edit) return "box";
            if (ct == ControlType.ComboBox) return "list";
            if (ct == ControlType.Slider) return "slider";
            return null;
        }

        // ---------------- native ----------------
        private const int WH_MOUSE_LL = 14, WH_KEYBOARD_LL = 13;
        private const int WM_MOUSEMOVE = 0x0200, WM_LBUTTONDOWN = 0x0201, WM_LBUTTONUP = 0x0202, WM_RBUTTONDOWN = 0x0204, WM_MBUTTONDOWN = 0x0207, WM_MOUSEWHEEL = 0x020A;
        private const int WM_KEYDOWN = 0x0100, WM_SYSKEYDOWN = 0x0104;
        private const uint WM_TIMER = 0x0113, WM_QUIT = 0x0012, PM_NOREMOVE = 0, EVENT_SYSTEM_FOREGROUND = 0x0003, WINEVENT_OUTOFCONTEXT = 0;
        private const uint GA_ROOT = 2, GA_ROOTOWNER = 3, MAPVK_VK_TO_CHAR = 2, PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        private const int SM_CXDRAG = 68, GWL_STYLE = -16, ES_PASSWORD = 0x20;

        [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] private struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int x, y; }
        [StructLayout(LayoutKind.Sequential)] private struct MSLLHOOKSTRUCT { public int x, y; public uint mouseData, flags, time; public IntPtr dwExtraInfo; }
        [StructLayout(LayoutKind.Sequential)] private struct KBDLLHOOKSTRUCT { public uint vkCode, scanCode, flags, time; public IntPtr dwExtraInfo; }
        [StructLayout(LayoutKind.Sequential)]
        private struct GUITHREADINFO { public int cbSize, flags; public IntPtr hwndActive, hwndFocus, hwndCapture, hwndMenuOwner, hwndMoveSize, hwndCaret; public RECT rcCaret; }

        private delegate IntPtr LowLevelProc(int code, IntPtr wParam, IntPtr lParam);
        private delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int obj, int child, uint thread, uint time);

        [DllImport("user32.dll")] private static extern int GetMessage(out MSG msg, IntPtr hwnd, uint min, uint max);
        [DllImport("user32.dll")] private static extern bool PeekMessage(out MSG msg, IntPtr hwnd, uint min, uint max, uint remove);
        [DllImport("user32.dll")] private static extern bool TranslateMessage(ref MSG msg);
        [DllImport("user32.dll")] private static extern IntPtr DispatchMessage(ref MSG msg);
        [DllImport("user32.dll")] private static extern bool PostThreadMessage(uint thread, uint msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] private static extern UIntPtr SetTimer(IntPtr hwnd, IntPtr id, uint ms, IntPtr fn);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string name);
        [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int id, LowLevelProc fn, IntPtr mod, uint thread);
        [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] private static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc fn, uint pid, uint thread, uint flags);
        [DllImport("user32.dll")] private static extern bool UnhookWinEvent(IntPtr hook);
        [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(POINT p);
        [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, int cmd);
        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vk);
        [DllImport("user32.dll")] private static extern short GetKeyState(int vk);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, IntPtr pid);
        [DllImport("user32.dll")] private static extern IntPtr GetKeyboardLayout(uint thread);
        [DllImport("user32.dll")] private static extern uint MapVirtualKeyEx(uint code, uint type, IntPtr layout);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int ToUnicodeEx(uint vk, uint scan, byte[] state, StringBuilder buf, int size, uint flags, IntPtr layout);
        [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint thread, ref GUITHREADINFO info);
        [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr hwnd, ref POINT p);
        [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder name, ref int size);
    }
}
