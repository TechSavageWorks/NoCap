using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace NoCap.Library
{
    /// <summary>Shell calls the library needs: Recycle Bin, Explorer, default apps, shell thumbnails and the window under a point.</summary>
    internal static class LibraryNative
    {
        // ---------------- Recycle Bin (SHFileOperation, FOF_ALLOWUNDO) ----------------

        private const uint FO_DELETE = 3;
        private const ushort FOF_SILENT = 0x4, FOF_NOCONFIRMATION = 0x10, FOF_ALLOWUNDO = 0x40, FOF_NOERRORUI = 0x400, FOF_WANTNUKEWARNING = 0x4000;

        // shellapi.h packs SHFILEOPSTRUCT to 1 byte on 32-bit Windows and uses natural alignment on 64-bit.
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 1)]
        private struct SHFILEOPSTRUCT32
        {
            public IntPtr hwnd; public uint wFunc; public string pFrom; public string pTo; public ushort fFlags;
            public int fAnyOperationsAborted; public IntPtr hNameMappings; public string lpszProgressTitle;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct SHFILEOPSTRUCT64
        {
            public IntPtr hwnd; public uint wFunc; public string pFrom; public string pTo; public ushort fFlags;
            public int fAnyOperationsAborted; public IntPtr hNameMappings; public string lpszProgressTitle;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHFileOperationW")] private static extern int SHFileOperation32(ref SHFILEOPSTRUCT32 op);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHFileOperationW")] private static extern int SHFileOperation64(ref SHFILEOPSTRUCT64 op);

        /// <summary>
        /// Moves files to the Recycle Bin. With <paramref name="interactive"/> Windows warns before deleting a file
        /// that can't be recycled (a network drive); otherwise no UI at all. True when every file is gone.
        /// </summary>
        public static bool DeleteToRecycleBin(IEnumerable<string> paths, IntPtr owner, bool interactive, out string error)
        {
            error = null;
            var list = paths.Where(p => !string.IsNullOrEmpty(p) && File.Exists(p)).Select(Path.GetFullPath).ToList();
            if (list.Count == 0) return true;
            string from = string.Join("\0", list) + "\0\0"; // double-null terminated list
            ushort flags = (ushort)(FOF_ALLOWUNDO | FOF_NOCONFIRMATION | (interactive ? FOF_WANTNUKEWARNING : FOF_SILENT | FOF_NOERRORUI));
            int rc; bool aborted;
            if (IntPtr.Size == 8)
            {
                var op = new SHFILEOPSTRUCT64 { hwnd = owner, wFunc = FO_DELETE, pFrom = from, fFlags = flags };
                rc = SHFileOperation64(ref op); aborted = op.fAnyOperationsAborted != 0;
            }
            else
            {
                var op = new SHFILEOPSTRUCT32 { hwnd = owner, wFunc = FO_DELETE, pFrom = from, fFlags = flags };
                rc = SHFileOperation32(ref op); aborted = op.fAnyOperationsAborted != 0;
            }
            var left = list.Where(File.Exists).ToList();
            if (rc != 0) error = "Windows reported error 0x" + rc.ToString("X") + ".";
            else if (aborted) error = "The delete was cancelled.";
            else if (left.Count > 0) error = left.Count + " file(s) are still there (they may be open in another app).";
            return left.Count == 0;
        }

        // ---------------- Explorer and default apps ----------------

        public static void ShowInFolder(string path)
        {
            if (File.Exists(path)) Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + path + "\"") { UseShellExecute = true });
            else Process.Start(new ProcessStartInfo("explorer.exe", "\"" + Path.GetDirectoryName(path) + "\"") { UseShellExecute = true });
        }

        public static void OpenWithDefaultApp(string path) => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });

        // ---------------- shell thumbnails (videos, projects) ----------------

        [StructLayout(LayoutKind.Sequential)]
        private struct SIZE { public int cx, cy; }

        [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItemImageFactory
        {
            [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr phbm);
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
        private static extern void SHCreateItemFromParsingName(string path, IntPtr pbc, [In] ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory item);

        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);

        private const int SIIGBF_BIGGERSIZEOK = 0x1, SIIGBF_THUMBNAILONLY = 0x8;

        /// <summary>The thumbnail Windows Explorer would show (videos need a codec Windows knows). Null when there is none.</summary>
        public static System.Windows.Media.Imaging.BitmapSource ShellThumbnail(string path, int size)
        {
            IShellItemImageFactory factory = null;
            IntPtr hbm = IntPtr.Zero;
            try
            {
                var iid = typeof(IShellItemImageFactory).GUID;
                SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out factory);
                if (factory.GetImage(new SIZE { cx = size, cy = size }, SIIGBF_THUMBNAILONLY | SIIGBF_BIGGERSIZEOK, out hbm) != 0 || hbm == IntPtr.Zero) return null;
                var src = System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(hbm, IntPtr.Zero, System.Windows.Int32Rect.Empty, System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
                var copy = new System.Windows.Media.Imaging.FormatConvertedBitmap(src, System.Windows.Media.PixelFormats.Bgr32, null, 0);
                var wb = new System.Windows.Media.Imaging.WriteableBitmap(copy);
                wb.Freeze();
                return wb;
            }
            catch (Exception ex) { Log.Warn("No shell thumbnail for " + Path.GetFileName(path) + ": " + ex.Message); return null; }
            finally
            {
                if (hbm != IntPtr.Zero) DeleteObject(hbm);
                if (factory != null) Marshal.ReleaseComObject(factory);
            }
        }

        // ---------------- what app a capture came from ----------------

        [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
        [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(POINT pt);
        [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int count);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder name, ref int size);

        private const uint GA_ROOT = 2, PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

        /// <summary>The top-level window at a screen point (physical pixels): its title, program path and friendly app name.</summary>
        public static bool WindowAt(int x, int y, out string title, out string processPath, out string appName)
        {
            title = processPath = appName = "";
            try
            {
                IntPtr hwnd = WindowFromPoint(new POINT { X = x, Y = y });
                if (hwnd == IntPtr.Zero) return false;
                IntPtr root = GetAncestor(hwnd, GA_ROOT);
                if (root != IntPtr.Zero) hwnd = root;
                var sb = new StringBuilder(512);
                GetWindowText(hwnd, sb, sb.Capacity);
                title = sb.ToString();
                GetWindowThreadProcessId(hwnd, out uint pid);
                if (pid == 0 || pid == (uint)Process.GetCurrentProcess().Id) return false;
                IntPtr h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
                if (h != IntPtr.Zero)
                {
                    try
                    {
                        var name = new StringBuilder(1024); int size = name.Capacity;
                        if (QueryFullProcessImageName(h, 0, name, ref size)) processPath = name.ToString();
                    }
                    finally { CloseHandle(h); }
                }
                appName = FriendlyName(processPath);
                return true;
            }
            catch (Exception ex) { Log.Warn("Window lookup failed: " + ex.Message); return false; }
        }

        public static string FriendlyName(string processPath)
        {
            if (string.IsNullOrEmpty(processPath)) return "";
            try
            {
                var v = FileVersionInfo.GetVersionInfo(processPath);
                string d = !string.IsNullOrWhiteSpace(v.FileDescription) ? v.FileDescription : v.ProductName;
                if (!string.IsNullOrWhiteSpace(d)) return d.Trim();
            }
            catch { }
            return Path.GetFileNameWithoutExtension(processPath);
        }
    }
}
