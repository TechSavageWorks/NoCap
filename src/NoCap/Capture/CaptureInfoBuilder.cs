using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;

namespace NoCap.Capture
{
    /// <summary>Fills <see cref="CaptureInfo"/>: which app and window a capture came from, where it was, and how it was taken.</summary>
    internal static class CaptureInfoBuilder
    {
        /// <summary>Info for a capture taken by the pipeline. The picker is closed by now, so the window under the area is the real one.</summary>
        public static CaptureInfo ForResult(CaptureAction action, CaptureResult r)
        {
            IntPtr hwnd = IntPtr.Zero;
            var center = new Point(r.Region.X + r.Region.Width / 2, r.Region.Y + r.Region.Height / 2);
            switch (action)
            {
                case CaptureAction.FullScreen: break;
                case CaptureAction.ActiveWindow: hwnd = Native.GetForegroundWindow(); break;
                default: if (!r.Region.IsEmpty) hwnd = TopWindowAt(center); break;
            }
            return ForWindow(hwnd, r.Region, action.ToString(), r.Title);
        }

        public static CaptureInfo ForWindow(IntPtr hwnd, Rectangle bounds, string mode, string fallbackTitle = null)
        {
            var info = new CaptureInfo { Time = DateTime.Now, Bounds = bounds, Mode = mode ?? "", Monitor = MonitorName(bounds) };
            try
            {
                if (hwnd != IntPtr.Zero)
                {
                    IntPtr root = CaptureNative.GetAncestor(hwnd, CaptureNative.GA_ROOT);
                    if (root != IntPtr.Zero) hwnd = root;
                    info.WindowTitle = Native.WindowText(hwnd);
                    Native.GetWindowThreadProcessId(hwnd, out uint pid);
                    if (pid != 0)
                    {
                        info.ProcessPath = CaptureNative.ProcessImagePath(pid);
                        info.AppName = AppName(info.ProcessPath, pid);
                        info.Host = RemoteHost(Path.GetFileNameWithoutExtension(info.ProcessPath ?? ""), info.WindowTitle) ?? "";
                    }
                }
            }
            catch (Exception ex) { Log.Warn("Capture info incomplete: " + ex.Message); }
            if (string.IsNullOrEmpty(info.WindowTitle) && !string.IsNullOrEmpty(fallbackTitle)) info.WindowTitle = fallbackTitle;
            return info;
        }

        /// <summary>Info for an image opened from a file or the clipboard (no window or screen position).</summary>
        public static CaptureInfo ForImport(string mode, string title, DateTime time) =>
            new CaptureInfo { Time = time, Mode = mode, WindowTitle = title ?? "", Monitor = "" };

        /// <summary>The top-level window visible at a screen point (NoCap's own editor and settings count; its toasts and bars don't).</summary>
        public static IntPtr TopWindowAt(Point p)
        {
            uint own = (uint)Process.GetCurrentProcess().Id;
            IntPtr found = IntPtr.Zero;
            Native.EnumWindows((h, l) =>
            {
                if (!Native.IsWindowVisible(h) || Native.IsIconic(h) || Native.IsCloaked(h)) return true;
                Native.GetWindowThreadProcessId(h, out uint pid);
                if (!Native.VisibleBounds(h).Contains(p)) return true;
                if (pid == own && !ScreenCapture.IsCapturableOwnWindow(h, Native.WindowText(h))) return true;
                int ex = Native.GetWindowLong(h, Native.GWL_EXSTYLE);
                if ((ex & CaptureNative.WS_EX_TRANSPARENT) != 0 && (ex & CaptureNative.WS_EX_LAYERED) != 0) return true; // click-through overlays
                found = h;
                return false;
            }, IntPtr.Zero);
            return found;
        }

        /// <summary>
        /// The remote computer or session a remote-access window shows, from its title: "OFFICE-DC1 - ScreenConnect", "srv01 - Remote Desktop Connection",
        /// "DC01 on HV01 - Virtual Machine Connection", "web01 - VMware Workstation". Null for other apps or a title with no name in it.
        /// </summary>
        public static string RemoteHost(string process, string title)
        {
            if (string.IsNullOrWhiteSpace(title) || !RemoteKeyHook.IsRemoteApp(process, RemoteKeyHook.DefaultApps)) return null;
            string t = title.Trim();
            int dash = t.IndexOf(" - ", StringComparison.Ordinal);
            if (dash <= 0) return null;   // just the app's own name: nothing connected
            string host = t.Substring(0, dash).Trim();
            if (string.Equals(process, "vmconnect", StringComparison.OrdinalIgnoreCase))
            {
                int on = host.IndexOf(" on ", StringComparison.OrdinalIgnoreCase);
                if (on > 0) host = host.Substring(0, on).Trim();
            }
            host = host.TrimStart('*', ' ');
            if (host.Length == 0 || host.Length > 80) return null;
            return host;
        }

        public static string MonitorName(Rectangle bounds)
        {
            try
            {
                var screen = bounds.Width > 0 && bounds.Height > 0 ? System.Windows.Forms.Screen.FromRectangle(bounds) : System.Windows.Forms.Screen.PrimaryScreen;
                return screen?.DeviceName ?? "";
            }
            catch { return ""; }
        }

        private static string AppName(string path, uint pid)
        {
            if (!string.IsNullOrEmpty(path) && File.Exists(path))
            {
                try
                {
                    var v = FileVersionInfo.GetVersionInfo(path);
                    if (!string.IsNullOrWhiteSpace(v.FileDescription)) return v.FileDescription.Trim();
                    if (!string.IsNullOrWhiteSpace(v.ProductName)) return v.ProductName.Trim();
                }
                catch { }
                return Path.GetFileNameWithoutExtension(path);
            }
            try { using (var p = Process.GetProcessById((int)pid)) return p.ProcessName; }
            catch { return ""; }
        }
    }
}
