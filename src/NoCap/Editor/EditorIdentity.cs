using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace NoCap.Editor
{
    /// <summary>
    /// Gives NoCap Editor windows their own taskbar identity (Windows 7 and newer): its own AppUserModelID, so the
    /// taskbar groups them apart from NoCap's other windows and shows the editor icon, and relaunch details so a pinned
    /// editor opens the editor. The installer's "NoCap Editor" Start menu shortcut carries the same ID and icon.
    /// </summary>
    internal static class EditorIdentity
    {
        public const string AppId = "TechSavage1989.NoCap.Editor";
        public const string DisplayName = "NoCap Editor";

        private static readonly Guid FormatId = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3");
        private const uint PidRelaunchCommand = 2, PidRelaunchIcon = 3, PidRelaunchName = 4, PidAppId = 5;
        private const int WM_DESTROY = 0x0002;

        /// <summary>The Library window's own taskbar identity (Start menu "NoCap Library", NoCap.exe --library).</summary>
        public const string LibraryAppId = "TechSavage1989.NoCap.Library";
        public const string LibraryDisplayName = "NoCap Library";

        /// <summary>Sets the identity now and clears it again as the window closes, as Windows asks.</summary>
        public static void Attach(Window w) => Attach(w, Apply);

        /// <summary>The same for the Library window: its own taskbar group, icon and relaunch command.</summary>
        public static void AttachLibrary(Window w) => Attach(w, ApplyLibrary);

        private static void Attach(Window w, Func<IntPtr, bool> apply)
        {
            var hwnd = new WindowInteropHelper(w).Handle;
            if (hwnd == IntPtr.Zero) return;
            apply(hwnd);
            HwndSource.FromHwnd(hwnd)?.AddHook((IntPtr h, int msg, IntPtr wp, IntPtr lp, ref bool handled) =>
            {
                if (msg == WM_DESTROY) Clear(h);
                return IntPtr.Zero;
            });
        }

        public static bool Apply(IntPtr hwnd) => Apply(hwnd, AppId, "--editor", Ui.AppIcons.EditorIconFile(), DisplayName);

        public static bool ApplyLibrary(IntPtr hwnd) => Apply(hwnd, LibraryAppId, NoCapApp.LibraryArgument, Ui.AppIcons.LibraryIconFile(), LibraryDisplayName);

        private static bool Apply(IntPtr hwnd, string appId, string argument, string icon, string name)
        {
            try
            {
                string exe = AppPaths.ExecutablePath;
                var store = Store(hwnd);
                if (store == null) return false;
                try
                {
                    Set(store, PidRelaunchCommand, "\"" + exe + "\" " + argument);
                    Set(store, PidRelaunchIcon, icon != null ? icon + ",0" : exe + ",0");
                    Set(store, PidRelaunchName, name);
                    Set(store, PidAppId, appId);
                    store.Commit();
                }
                finally { Marshal.ReleaseComObject(store); }
                return true;
            }
            catch (Exception ex) { Log.Warn(name + " taskbar identity not set: " + ex.Message); return false; }
        }

        public static void Clear(IntPtr hwnd)
        {
            try
            {
                var store = Store(hwnd);
                if (store == null) return;
                try
                {
                    foreach (var pid in new[] { PidAppId, PidRelaunchCommand, PidRelaunchIcon, PidRelaunchName }) Set(store, pid, null);
                    store.Commit();
                }
                finally { Marshal.ReleaseComObject(store); }
            }
            catch (Exception ex) { Log.Warn("Editor taskbar identity not cleared: " + ex.Message); }
        }

        /// <summary>The AppUserModelID a window carries now, or null (test hook).</summary>
        public static string Read(IntPtr hwnd, uint pid = PidAppId)
        {
            try
            {
                var store = Store(hwnd);
                if (store == null) return null;
                try
                {
                    var key = new PropertyKey { fmtid = FormatId, pid = pid };
                    store.GetValue(ref key, out var pv);
                    try { return pv.vt == VT_LPWSTR ? Marshal.PtrToStringUni(pv.p) : null; }
                    finally { PropVariantClear(ref pv); }
                }
                finally { Marshal.ReleaseComObject(store); }
            }
            catch (Exception) { return null; }
        }

        public static string ReadRelaunchIcon(IntPtr hwnd) => Read(hwnd, PidRelaunchIcon);

        private static IPropertyStore Store(IntPtr hwnd)
        {
            var iid = typeof(IPropertyStore).GUID;
            return SHGetPropertyStoreForWindow(hwnd, ref iid, out var store) == 0 ? store : null;
        }

        private static void Set(IPropertyStore store, uint pid, string value)
        {
            var key = new PropertyKey { fmtid = FormatId, pid = pid };
            var pv = new PropVariant();
            if (value != null) { pv.vt = VT_LPWSTR; pv.p = Marshal.StringToCoTaskMemUni(value); }
            try { store.SetValue(ref key, ref pv); }
            finally { PropVariantClear(ref pv); }
        }

        private const ushort VT_LPWSTR = 31;

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        private struct PropertyKey { public Guid fmtid; public uint pid; }

        [StructLayout(LayoutKind.Sequential)]
        private struct PropVariant
        {
            public ushort vt;
            public ushort r1, r2, r3;
            public IntPtr p;
            public IntPtr p2;
        }

        [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPropertyStore
        {
            void GetCount(out uint count);
            void GetAt(uint index, out PropertyKey key);
            void GetValue(ref PropertyKey key, out PropVariant value);
            void SetValue(ref PropertyKey key, ref PropVariant value);
            void Commit();
        }

        [DllImport("shell32.dll")]
        private static extern int SHGetPropertyStoreForWindow(IntPtr hwnd, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IPropertyStore store);

        [DllImport("ole32.dll")]
        private static extern int PropVariantClear(ref PropVariant pv);
    }
}
