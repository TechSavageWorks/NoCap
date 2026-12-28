using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using System.Windows.Forms;

namespace NoCap
{
    /// <summary>A window or control rectangle the region selector can snap to, in physical screen pixels.</summary>
    internal sealed class SnapTarget
    {
        public IntPtr Handle;
        public Rectangle Bounds;
        public string Title;
        public bool IsTopLevel;
        public string Label;   // capture modes: UI Automation element description, e.g. "Button: OK"
        public bool IsScreen;  // a whole monitor (the outermost level of the picker's chain)
        public bool IsDesktop; // the desktop window: the picker offers the monitor instead
        public bool IsOwn;     // one of NoCap's own windows (its parts come from WPF, not UI Automation)
        public bool IsPopup;   // an open menu, drop-down list or tooltip (read before the picker covers the screen)
        public bool IsItem;    // one small item (a desktop icon, list item, taskbar or tray button): highlighted first
        public bool IsFound;   // a part of a remote view found in its picture (PictureParts): the outermost is highlighted first
    }

    /// <summary>GDI screen capture. Works from Windows 7 onwards on every monitor.</summary>
    internal static class ScreenCapture
    {
        public static Rectangle VirtualScreen => new Rectangle(
            Native.GetSystemMetrics(Native.SM_XVIRTUALSCREEN), Native.GetSystemMetrics(Native.SM_YVIRTUALSCREEN),
            Native.GetSystemMetrics(Native.SM_CXVIRTUALSCREEN), Native.GetSystemMetrics(Native.SM_CYVIRTUALSCREEN));

        /// <summary>Copies a rectangle of the screen (physical pixels) into a new 32-bit bitmap.</summary>
        public static Bitmap CaptureRect(Rectangle rect, bool includeCursor)
        {
            if (rect.Width <= 0 || rect.Height <= 0) throw new ArgumentException("The capture area is empty.");
            var bmp = new Bitmap(rect.Width, rect.Height, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                IntPtr dest = g.GetHdc();
                IntPtr desktop = Native.GetDesktopWindow();
                IntPtr src = Native.GetWindowDC(desktop);
                try
                {
                    Native.BitBlt(dest, 0, 0, rect.Width, rect.Height, src, rect.X, rect.Y, Native.SRCCOPY | Native.CAPTUREBLT);
                }
                finally
                {
                    Native.ReleaseDC(desktop, src);
                    g.ReleaseHdc(dest);
                }
                if (includeCursor) DrawCursor(g, rect.Location);
            }
            // BitBlt leaves alpha at 0 on some drivers; force opaque so PNGs aren't transparent.
            ForceOpaque(bmp);
            return bmp;
        }

        public static Bitmap CaptureVirtualScreen(out Rectangle bounds, bool includeCursor = false)
        {
            bounds = VirtualScreen;
            return CaptureRect(bounds, includeCursor);
        }

        public static Rectangle MonitorUnderCursor()
        {
            Native.GetCursorPos(out var p);
            return Screen.FromPoint(new Point(p.X, p.Y)).Bounds;
        }

        public static Rectangle ForegroundWindowBounds(out string title)
        {
            IntPtr h = Native.GetForegroundWindow();
            title = h == IntPtr.Zero ? "" : Native.WindowText(h);
            if (h == IntPtr.Zero) return Rectangle.Empty;
            var r = Native.VisibleBounds(h);
            return Rectangle.Intersect(r, VirtualScreen);
        }

        private static void DrawCursor(Graphics g, Point origin)
        {
            var info = new Native.CURSORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf(typeof(Native.CURSORINFO)) };
            if (!Native.GetCursorInfo(ref info) || (info.flags & Native.CURSOR_SHOWING) == 0) return;
            IntPtr icon = Native.CopyIcon(info.hCursor);
            if (icon == IntPtr.Zero) return;
            try
            {
                if (Native.GetIconInfo(icon, out var ii))
                {
                    if (ii.hbmMask != IntPtr.Zero) Native.DeleteObject(ii.hbmMask);
                    if (ii.hbmColor != IntPtr.Zero) Native.DeleteObject(ii.hbmColor);
                    IntPtr hdc = g.GetHdc();
                    try { Native.DrawIconEx(hdc, info.ptScreenPos.X - origin.X - ii.xHotspot, info.ptScreenPos.Y - origin.Y - ii.yHotspot, icon, 0, 0, 0, IntPtr.Zero, 3); }
                    finally { g.ReleaseHdc(hdc); }
                }
            }
            finally { Native.DestroyIcon(icon); }
        }

        private static unsafe void ForceOpaque(Bitmap bmp)
        {
            var data = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
            try
            {
                for (int y = 0; y < data.Height; y++)
                {
                    uint* row = (uint*)((byte*)data.Scan0 + y * data.Stride);
                    for (int x = 0; x < data.Width; x++) row[x] |= 0xFF000000;
                }
            }
            finally { bmp.UnlockBits(data); }
        }

        /// <summary>
        /// The parts of one of NoCap's own windows (toolbar, panels, buttons, the picture), filled in by the app so the
        /// picker can offer them like another app's controls. Asking UI Automation about our own windows from inside
        /// the process could wait on the very thread that runs the picker.
        /// </summary>
        public static Func<IntPtr, Rectangle, string, List<SnapTarget>> OwnWindowParts;

        /// <summary>
        /// NoCap's own windows that can be captured: the editor, settings, library and review windows. Toasts, the
        /// recording bar and other tool windows stay out, like the picker itself.
        /// </summary>
        internal static bool IsCapturableOwnWindow(IntPtr h, string title)
        {
            int ex = Native.GetWindowLong(h, Native.GWL_EXSTYLE);
            if ((ex & Native.WS_EX_TOOLWINDOW) != 0 || (ex & Native.WS_EX_NOACTIVATE) != 0) return false;
            if ((ex & NoCap.Capture.CaptureNative.WS_EX_TRANSPARENT) != 0 && (ex & NoCap.Capture.CaptureNative.WS_EX_LAYERED) != 0) return false;
            return !string.IsNullOrWhiteSpace(title) && RegionSelector.OpenHandle != h;
        }

        /// <summary>Visible windows and their larger child controls, top of the z-order first.</summary>
        public static List<SnapTarget> SnapTargets(IntPtr ignoreOwnWindowsOf = default)
        {
            var result = new List<SnapTarget>();
            uint ownPid = (uint)Process.GetCurrentProcess().Id;
            var screen = VirtualScreen;
            var popupBudget = Stopwatch.StartNew();
            Native.EnumWindows((h, l) =>
            {
                if (!Native.IsWindowVisible(h) || Native.IsIconic(h) || Native.IsCloaked(h)) return true;
                Native.GetWindowThreadProcessId(h, out uint pid);
                int ex = Native.GetWindowLong(h, Native.GWL_EXSTYLE);
                var r = Rectangle.Intersect(Native.VisibleBounds(h), screen);
                if (r.Width < 8 || r.Height < 8) return true;
                string title = Native.WindowText(h);
                if (pid == ownPid && Control.FromHandle(h) is ToolStripDropDown dd && dd.Visible)
                {
                    result.AddRange(NoCap.Capture.PopupTargets.OwnMenu(dd, h, r)); // NoCap's own tray menu
                    return true;
                }
                if (pid == ownPid && Native.ClassName(h) == "#32768")
                {
                    // a Windows menu NoCap itself opened (a window's system menu, or a menu in the self-test)
                    string ownKind = NoCap.Capture.PopupTargets.Kind("#32768", NoCap.Capture.PopupTargets.Style(h), ex, r, Screen.FromRectangle(r).Bounds);
                    if (ownKind != null) result.AddRange(NoCap.Capture.PopupTargets.Read(h, "#32768", title, r, ownKind));
                    return true;
                }
                if (pid == ownPid)
                {
                    if (!IsCapturableOwnWindow(h, title)) return true;
                    List<SnapTarget> parts = null;
                    try { parts = OwnWindowParts?.Invoke(h, r, title); }
                    catch (Exception ex2) { Log.Warn("Own window parts: " + ex2.Message); }
                    if (parts != null) result.AddRange(parts.OrderBy(c => (long)c.Bounds.Width * c.Bounds.Height));
                    result.Add(new SnapTarget { Handle = h, Bounds = r, Title = title, IsTopLevel = true, IsOwn = true });
                    return true;
                }
                string cls = Native.ClassName(h);
                if (cls == "Progman" || cls == "WorkerW") { result.Add(new SnapTarget { Handle = h, Bounds = r, Title = "Desktop", IsTopLevel = true, IsDesktop = true }); return true; }
                bool untitledTool = (ex & Native.WS_EX_TOOLWINDOW) != 0 && string.IsNullOrEmpty(title) && cls != "Shell_TrayWnd" && cls != "Shell_SecondaryTrayWnd";
                if (untitledTool || cls == "#32768" || cls == "tooltips_class32" || cls == "ComboLBox")
                {
                    // open menus, submenus, drop-down lists and tooltips: offered with their items
                    string kind = NoCap.Capture.PopupTargets.Kind(cls, NoCap.Capture.PopupTargets.Style(h), ex, r, Screen.FromRectangle(r).Bounds);
                    if (kind != null && !NoCap.Capture.PopupTargets.IsInvisibleLayered(h, ex))
                    {
                        result.AddRange(NoCap.Capture.PopupTargets.Read(h, cls, title, r, kind, popupBudget.ElapsedMilliseconds < 700));
                        return true;
                    }
                }
                if (untitledTool) return true;
                var top = new SnapTarget { Handle = h, Bounds = r, Title = title, IsTopLevel = true };
                var children = new List<SnapTarget>();
                Native.EnumChildWindows(h, (c, _) =>
                {
                    if (children.Count > 300 || !Native.IsWindowVisible(c)) return true;
                    Native.GetWindowRect(c, out var cr);
                    var crect = Rectangle.Intersect(cr.ToRectangle(), r);
                    if (crect.Width >= 16 && crect.Height >= 12 && crect != r)
                        children.Add(new SnapTarget { Handle = c, Bounds = crect, Title = title, IsTopLevel = false });
                    return true;
                }, IntPtr.Zero);
                // Smallest children first so the most specific control wins when several contain the cursor.
                result.AddRange(children.OrderBy(c => c.Bounds.Width * c.Bounds.Height));
                result.Add(top);
                return true;
            }, IntPtr.Zero);
            return result;
        }
    }
}
