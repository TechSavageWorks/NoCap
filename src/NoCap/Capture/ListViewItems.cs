using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Automation;

namespace NoCap.Capture
{
    /// <summary>
    /// The items of a classic list view (SysListView32) in another process, each with its icon and label box, and
    /// the desktop's icons (the desktop is one: Progman or WorkerW &gt; SHELLDLL_DefView &gt; SysListView32 "FolderView").
    /// Read with the list view's own messages through memory lent in its process (fast, no UI Automation needed),
    /// or from UI Automation's list items when that isn't allowed.
    /// </summary>
    internal static class ListViewItems
    {
        internal sealed class Item
        {
            public Rectangle Bounds;   // physical screen pixels
            public string Name = "";
        }

        public const int MaxItems = 600;
        private const int LVM_FIRST = 0x1000, LVM_GETITEMCOUNT = LVM_FIRST + 4, LVM_GETITEMRECT = LVM_FIRST + 14, LVM_GETITEMTEXTW = LVM_FIRST + 115;
        private const int LVIR_BOUNDS = 0;
        private const uint SMTO_ABORTIFHUNG = 0x2;
        private const uint PROCESS_VM_OPERATION = 0x0008, PROCESS_VM_READ = 0x0010, PROCESS_VM_WRITE = 0x0020, PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        private const uint MEM_COMMIT = 0x1000, MEM_RESERVE = 0x2000, MEM_RELEASE = 0x8000, PAGE_READWRITE = 0x04;
        private const int RemoteSize = 4096, ItemAt = 64, TextAt = 512, TextChars = 260;

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);
        [DllImport("user32.dll")] private static extern IntPtr SendMessageTimeout(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);
        [DllImport("user32.dll")] private static extern int MapWindowPoints(IntPtr from, IntPtr to, ref Native.RECT rect, int count);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr VirtualAllocEx(IntPtr process, IntPtr address, UIntPtr size, uint type, uint protect);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool VirtualFreeEx(IntPtr process, IntPtr address, UIntPtr size, uint type);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool WriteProcessMemory(IntPtr process, IntPtr address, byte[] buffer, IntPtr size, out IntPtr written);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool ReadProcessMemory(IntPtr process, IntPtr address, byte[] buffer, IntPtr size, out IntPtr read);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool IsWow64Process(IntPtr process, out bool wow64);

        /// <summary>What the last read did, for the self-test log.</summary>
        public static string LastReport { get; private set; } = "";

        /// <summary>The desktop's icon view, or zero when there's none (no Explorer shell, or desktop icons hidden).</summary>
        public static IntPtr DesktopListView()
        {
            IntPtr defView = IntPtr.Zero;
            IntPtr progman = FindWindowEx(IntPtr.Zero, IntPtr.Zero, "Progman", null);
            if (progman != IntPtr.Zero) defView = FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (defView == IntPtr.Zero)
            {
                // with a wallpaper slideshow (and on some Windows 10/11 builds) the view lives in a WorkerW
                Native.EnumWindows((h, l) =>
                {
                    if (Native.ClassName(h) != "WorkerW") return true;
                    var d = FindWindowEx(h, IntPtr.Zero, "SHELLDLL_DefView", null);
                    if (d == IntPtr.Zero) return true;
                    defView = d;
                    return false;
                }, IntPtr.Zero);
            }
            if (defView == IntPtr.Zero && progman != IntPtr.Zero)
            {
                // Windows 11 24H2 and later may put the WorkerW inside Progman
                var w = FindWindowEx(progman, IntPtr.Zero, "WorkerW", null);
                if (w != IntPtr.Zero) defView = FindWindowEx(w, IntPtr.Zero, "SHELLDLL_DefView", null);
            }
            if (defView == IntPtr.Zero) return IntPtr.Zero;
            var lv = FindWindowEx(defView, IntPtr.Zero, "SysListView32", null);
            return lv != IntPtr.Zero && Native.IsWindowVisible(lv) ? lv : IntPtr.Zero;
        }

        /// <summary>The desktop icons on screen, as picker levels (empty when there are none or they're hidden).</summary>
        public static List<SnapTarget> DesktopIcons()
        {
            var list = new List<SnapTarget>();
            try
            {
                var lv = DesktopListView();
                if (lv == IntPtr.Zero) { LastReport = "no desktop icon view"; return list; }
                foreach (var it in Read(lv))
                    list.Add(new SnapTarget { Handle = lv, Bounds = it.Bounds, Title = it.Name.Length > 0 ? it.Name : "Desktop", Label = it.Name.Length > 0 ? "Desktop icon: " + Short(it.Name) : "Desktop icon", IsItem = true });
            }
            catch (Exception ex) { Log.Warn("Desktop icons unreadable: " + ex.Message); }
            return list;
        }

        private static string Short(string s) => s.Length > 40 ? s.Substring(0, 39) + "…" : s;

        /// <summary>The list view's items that show on screen, with their icon and label box. Messages first, UI Automation if that fails.</summary>
        public static List<Item> Read(IntPtr listView, int timeoutMs = 400)
        {
            var sw = Stopwatch.StartNew();
            List<Item> items = null;
            string how;
            try { items = ReadWithMessages(listView, timeoutMs, out how); }
            catch (Exception ex) { how = "messages failed: " + ex.Message; }
            if (items == null || items.Count == 0)
            {
                var viaUia = ReadWithAutomation(listView, Math.Max(150, timeoutMs - (int)sw.ElapsedMilliseconds));
                if (viaUia.Count > 0) { items = viaUia; how += "; UI Automation gave " + viaUia.Count; }
            }
            items = items ?? new List<Item>();
            LastReport = how + " (" + items.Count + " items in " + sw.ElapsedMilliseconds + " ms)";
            return items;
        }

        private static List<Item> ReadWithMessages(IntPtr lv, int timeoutMs, out string how)
        {
            var list = new List<Item>();
            how = "";
            if (lv == IntPtr.Zero || !Native.IsWindowVisible(lv)) { how = "not visible"; return list; }
            if (SendMessageTimeout(lv, LVM_GETITEMCOUNT, IntPtr.Zero, IntPtr.Zero, SMTO_ABORTIFHUNG, 150, out IntPtr countPtr) == IntPtr.Zero) { how = "count timed out"; return list; }
            int count = Math.Min((int)countPtr.ToInt64(), MaxItems);
            how = count + " items";
            if (count <= 0) return list;
            var visible = ClientOnScreen(lv);
            Native.GetWindowThreadProcessId(lv, out uint pid);
            IntPtr proc = CaptureNative.OpenProcess(PROCESS_VM_OPERATION | PROCESS_VM_READ | PROCESS_VM_WRITE | PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (proc == IntPtr.Zero) { how += ", process memory not allowed (" + Marshal.GetLastWin32Error() + ")"; return list; }
            IntPtr remote = IntPtr.Zero;
            try
            {
                remote = VirtualAllocEx(proc, IntPtr.Zero, (UIntPtr)RemoteSize, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
                if (remote == IntPtr.Zero) { how += ", no memory lent (" + Marshal.GetLastWin32Error() + ")"; return list; }
                bool names = SamePointerSize(proc, out bool target64);
                var sw = Stopwatch.StartNew();
                var rectBytes = new byte[16];
                var back = new byte[16];
                for (int i = 0; i < count && sw.ElapsedMilliseconds < timeoutMs; i++)
                {
                    Array.Clear(rectBytes, 0, 16);   // left = LVIR_BOUNDS: the icon and its label
                    BitConverter.GetBytes(LVIR_BOUNDS).CopyTo(rectBytes, 0);
                    if (!WriteProcessMemory(proc, remote, rectBytes, (IntPtr)16, out _)) { how += ", write refused"; break; }
                    if (SendMessageTimeout(lv, LVM_GETITEMRECT, (IntPtr)i, remote, SMTO_ABORTIFHUNG, 100, out IntPtr ok) == IntPtr.Zero || ok == IntPtr.Zero) continue;
                    if (!ReadProcessMemory(proc, remote, back, (IntPtr)16, out _)) continue;
                    var rc = new Native.RECT { Left = BitConverter.ToInt32(back, 0), Top = BitConverter.ToInt32(back, 4), Right = BitConverter.ToInt32(back, 8), Bottom = BitConverter.ToInt32(back, 12) };
                    MapWindowPoints(lv, IntPtr.Zero, ref rc, 2);
                    var r = Rectangle.Intersect(rc.ToRectangle(), visible);
                    if (r.Width < 4 || r.Height < 4) continue;
                    list.Add(new Item { Bounds = r, Name = names ? ItemText(proc, remote, lv, i, target64) : "" });
                }
                if (!names) how += ", names left out (32/64-bit mismatch)";
            }
            finally
            {
                if (remote != IntPtr.Zero) VirtualFreeEx(proc, remote, UIntPtr.Zero, MEM_RELEASE);
                CaptureNative.CloseHandle(proc);
            }
            return list;
        }

        /// <summary>An item's label, through an LVITEM laid out for the list view's process.</summary>
        private static string ItemText(IntPtr proc, IntPtr remote, IntPtr lv, int index, bool target64)
        {
            long textAddr = remote.ToInt64() + TextAt;
            var item = new byte[target64 ? 88 : 60];
            // mask, iItem, iSubItem (0), state, stateMask, then pszText and cchTextMax
            if (target64) { BitConverter.GetBytes(textAddr).CopyTo(item, 24); BitConverter.GetBytes(TextChars).CopyTo(item, 32); }
            else { BitConverter.GetBytes((int)textAddr).CopyTo(item, 20); BitConverter.GetBytes(TextChars).CopyTo(item, 24); }
            var itemAddr = new IntPtr(remote.ToInt64() + ItemAt);
            if (!WriteProcessMemory(proc, itemAddr, item, (IntPtr)item.Length, out _)) return "";
            if (!WriteProcessMemory(proc, new IntPtr(textAddr), new byte[2], (IntPtr)2, out _)) return "";
            if (SendMessageTimeout(lv, LVM_GETITEMTEXTW, (IntPtr)index, itemAddr, SMTO_ABORTIFHUNG, 100, out IntPtr len) == IntPtr.Zero) return "";
            int chars = Math.Max(0, Math.Min(TextChars - 1, (int)len.ToInt64()));
            if (chars == 0) return "";
            var text = new byte[chars * 2];
            if (!ReadProcessMemory(proc, new IntPtr(textAddr), text, (IntPtr)text.Length, out _)) return "";
            return Encoding.Unicode.GetString(text).Split('\0')[0].Trim();
        }

        /// <summary>True when this process and the target use pointers of the same size (only then is an LVITEM's text pointer usable).</summary>
        private static bool SamePointerSize(IntPtr proc, out bool target64)
        {
            target64 = false;
            if (Environment.Is64BitOperatingSystem)
            {
                try { target64 = IsWow64Process(proc, out bool wow) && !wow; }
                catch (EntryPointNotFoundException) { target64 = false; }
            }
            return target64 == Environment.Is64BitProcess;
        }

        private static Rectangle ClientOnScreen(IntPtr h)
        {
            if (!CaptureNative.GetClientRect(h, out var rc)) return Rectangle.Empty;
            MapWindowPoints(h, IntPtr.Zero, ref rc, 2);
            return rc.ToRectangle();
        }

        /// <summary>The list view's items from UI Automation (list and data items), with a short time limit.</summary>
        private static List<Item> ReadWithAutomation(IntPtr lv, int timeoutMs)
        {
            var visible = ClientOnScreen(lv);
            var task = Task.Run(() =>
            {
                var found = new List<Item>();
                var cond = new OrCondition(
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.DataItem));
                var cr = new CacheRequest();
                cr.Add(AutomationElement.BoundingRectangleProperty);
                cr.Add(AutomationElement.NameProperty);
                using (cr.Activate())
                {
                    foreach (AutomationElement e in AutomationElement.FromHandle(lv).FindAll(TreeScope.Children, cond))
                    {
                        if (found.Count >= MaxItems) break;
                        System.Windows.Rect rr;
                        try { rr = e.Cached.BoundingRectangle; } catch { continue; }
                        if (rr.IsEmpty || double.IsInfinity(rr.Width)) continue;
                        var r = Rectangle.Intersect(Rectangle.FromLTRB((int)Math.Floor(rr.Left), (int)Math.Floor(rr.Top), (int)Math.Ceiling(rr.Right), (int)Math.Ceiling(rr.Bottom)), visible);
                        if (r.Width < 4 || r.Height < 4) continue;
                        string name = "";
                        try { name = e.Cached.Name ?? ""; } catch { }
                        found.Add(new Item { Bounds = r, Name = name.Trim() });
                    }
                }
                return found;
            });
            try { return task.Wait(timeoutMs) ? task.Result : new List<Item>(); }
            catch (AggregateException) { return new List<Item>(); }
        }
    }
}
