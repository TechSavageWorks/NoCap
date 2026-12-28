using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;

namespace NoCap.Capture
{
    /// <summary>One child window of a top-level window: its class, title and visible box on screen.</summary>
    internal struct ChildInfo
    {
        public string Class;
        public string Title;
        public Rectangle Bounds;
    }

    /// <summary>
    /// The content area of a window that draws its own title bar (Chrome, Edge, Electron, store apps, Office,
    /// Explorer). For those apps the Win32 client area is the whole window, so the content can't be told from the
    /// window that way. Known child windows mark where the content starts, without waiting for UI Automation.
    /// </summary>
    internal static class ContentAreas
    {
        private const int MaxChildren = 400;
        private static readonly Dictionary<IntPtr, KeyValuePair<Rectangle, Rectangle>> Cache = new Dictionary<IntPtr, KeyValuePair<Rectangle, Rectangle>>();

        /// <summary>Forgets what was found; the picker calls this when it opens, since windows change between captures.</summary>
        public static void ClearCache() { lock (Cache) Cache.Clear(); }

        /// <summary>The content area of a top-level window on screen, or empty when there's no known sign of it.</summary>
        public static Rectangle Find(IntPtr top, Rectangle window)
        {
            if (top == IntPtr.Zero || window.Width < 32 || window.Height < 32) return Rectangle.Empty;
            lock (Cache)
                if (Cache.TryGetValue(top, out var hit) && hit.Key == window) return hit.Value;
            var found = Rectangle.Empty;
            try
            {
                var children = new List<ChildInfo>();
                Native.EnumChildWindows(top, (c, _) =>
                {
                    if (children.Count >= MaxChildren) return false;
                    if (!Native.IsWindowVisible(c)) return true;
                    Native.GetWindowRect(c, out var cr);
                    var r = Rectangle.Intersect(cr.ToRectangle(), window);
                    if (r.Width >= 16 && r.Height >= 8) children.Add(new ChildInfo { Class = Native.ClassName(c), Title = Native.WindowText(c), Bounds = r });
                    return true;
                }, IntPtr.Zero);
                found = Find(Native.ClassName(top), window, children);
            }
            catch (Exception ex) { Log.Warn("Content area: " + ex.Message); }
            lock (Cache) Cache[top] = new KeyValuePair<Rectangle, Rectangle>(window, found);
            return found;
        }

        /// <summary>
        /// The content area from a window's class and its child windows (testable without a desktop). Empty when no
        /// rule fits, or when what a rule finds is the whole window (the app draws its title bar inside it too).
        /// </summary>
        public static Rectangle Find(string topClass, Rectangle window, IList<ChildInfo> children)
        {
            if (children == null || children.Count == 0) return Rectangle.Empty;
            topClass = topClass ?? "";
            Rectangle content = Rectangle.Empty;

            // Chrome, Edge, Electron and other Chromium apps: the page is its own child window
            var page = Largest(children, c => c.Class == "Chrome_RenderWidgetHostHWND");
            if (!page.IsEmpty) content = page;

            // store apps (Calculator, Settings, Photos...): everything under the frame's own title bar window
            if (content.IsEmpty && topClass == "ApplicationFrameWindow")
            {
                var bar = Largest(children, c => c.Class == "ApplicationFrameTitleBarWindow");
                if (!bar.IsEmpty && bar.Top <= window.Top + 4 && bar.Bottom < window.Bottom - 32)
                    content = Rectangle.FromLTRB(window.Left, bar.Bottom, window.Right, window.Bottom);
            }

            // Office (Word, Excel, PowerPoint, Outlook): from the top of the ribbon down
            if (content.IsEmpty)
            {
                var ribbon = Largest(children, c => c.Class == "MsoCommandBarDock" && string.Equals(c.Title, "MsoDockTop", StringComparison.Ordinal));
                if (!ribbon.IsEmpty && ribbon.Width >= window.Width / 2)
                    content = Rectangle.FromLTRB(window.Left, ribbon.Top, window.Right, window.Bottom);
            }

            // File Explorer: the folder pane and file list of the current tab
            if (content.IsEmpty && (topClass == "CabinetWClass" || topClass == "ExploreWClass"))
                content = Largest(children, c => c.Class == "ShellTabWindowClass");

            if (content.IsEmpty) return Rectangle.Empty;
            content = Rectangle.Intersect(content, window);
            // it has to leave a real title bar above it, and be most of the window
            if (content.Top < window.Top + 12) return Rectangle.Empty;
            if ((long)content.Width * content.Height < (long)window.Width * window.Height / 4) return Rectangle.Empty;
            return content;
        }

        private static Rectangle Largest(IList<ChildInfo> children, Func<ChildInfo, bool> match)
        {
            var best = Rectangle.Empty;
            long area = 0;
            foreach (var c in children.Where(match))
            {
                long a = (long)c.Bounds.Width * c.Bounds.Height;
                if (a > area) { area = a; best = c.Bounds; }
            }
            return best;
        }
    }
}
