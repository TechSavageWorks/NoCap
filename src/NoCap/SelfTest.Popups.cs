using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using NoCap.Capture;

namespace NoCap
{
    // v0.1.8: open menus, submenus, drop-down lists and tooltips are capture targets, with their items.
    internal static partial class SelfTest
    {
        [DllImport("user32.dll")] private static extern IntPtr CreatePopupMenu();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool AppendMenu(IntPtr menu, uint flags, UIntPtr id, string text);
        [DllImport("user32.dll")] private static extern bool DestroyMenu(IntPtr menu);
        [DllImport("user32.dll")] private static extern int TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr hwnd, IntPtr tpm);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string cls, string title);
        [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hWnd, int msg, IntPtr wp, IntPtr lp);

        private static void TestPopups()
        {
            PopupKinds();
            Win32MenuTargets();
            OwnMenuTargets();
        }

        private static void PopupKinds()
        {
            var mon = new Rectangle(0, 0, 1920, 1080);
            var menu = new Rectangle(300, 300, 220, 160);
            const int popup = unchecked((int)0x80000000), caption = 0x00C00000, tool = Native.WS_EX_TOOLWINDOW, top = CaptureNative.WS_EX_TOPMOST;
            Check(PopupTargets.Kind("#32768", popup, tool | top, menu, mon) == PopupTargets.Menu, "a Windows menu is a Menu");
            Check(PopupTargets.Kind("tooltips_class32", popup, tool | top, new Rectangle(10, 10, 120, 24), mon) == PopupTargets.Tooltip, "a tooltip is a Tooltip");
            Check(PopupTargets.Kind("ComboLBox", popup, tool | top, menu, mon) == PopupTargets.List, "a combo box's open list is a List");
            Check(PopupTargets.Kind("Xaml_WindowedPopupClass", popup, tool, menu, mon) == PopupTargets.Menu, "a Windows 11 context menu is a Menu");
            Check(PopupTargets.Kind("Net UI Tool Window", popup, tool, menu, mon) == PopupTargets.Menu, "an Office menu is a Menu");
            Check(PopupTargets.Kind("Chrome_WidgetWin_1", popup, tool, menu, mon) == PopupTargets.Popup, "a browser's menu is a pop-up");
            Check(PopupTargets.Kind("SysShadow", popup, tool, menu, mon) == null, "a menu's shadow isn't offered");
            Check(PopupTargets.Kind("VisualStudioGlowWindow", popup, tool, menu, mon) == null, "a window's glow edge isn't offered");
            Check(PopupTargets.Kind("Chrome_WidgetWin_1", popup, tool | CaptureNative.WS_EX_LAYERED | CaptureNative.WS_EX_TRANSPARENT, menu, mon) == null, "a click-through overlay isn't offered");
            Check(PopupTargets.Kind("SomeOverlay", popup, tool | top, new Rectangle(0, 0, 1920, 1080), mon) == null, "a pop-up covering the whole monitor isn't offered");
            Check(PopupTargets.Kind("Dialog", popup | caption, tool, menu, mon) == null, "a captioned tool window stays an ordinary window");
            Check(PopupTargets.Kind("SomeWindow", 0, tool, menu, mon) == null, "a tool window that isn't a pop-up isn't one");
            Check(PopupTargets.Kind("#32768", popup, tool, new Rectangle(0, 0, 10, 6), mon) == null, "a sliver isn't offered");

            // the default level inside a menu is the whole menu; Smallest first goes straight to the item
            var screen = new SnapTarget { Bounds = mon, IsScreen = true, Label = "Screen" };
            var m = new SnapTarget { Bounds = menu, IsTopLevel = true, IsPopup = true, Label = "Menu" };
            var item = new SnapTarget { Bounds = new Rectangle(303, 340, 214, 22), Label = "Menu item: Copy" };
            var chain = RegionSelector.BuildChain(new Point(320, 350), screen, m, null, new[] { item }, null, false);
            Check(chain.Count == 3 && chain[2] == item, "pointing at a menu item gives screen, menu, item");
            Check(RegionSelector.DefaultIndex(chain, false) == 1, "the whole menu is highlighted first");
            Check(RegionSelector.DefaultIndex(chain, true) == 2, "Smallest first highlights the item");
        }

        private static void Win32MenuTargets()
        {
            IntPtr owner = IntPtr.Zero, menuWnd = IntPtr.Zero;
            var shown = new ManualResetEventSlim();
            var thread = new Thread(() =>
            {
                using (var f = new System.Windows.Forms.Form { ShowInTaskbar = false, StartPosition = System.Windows.Forms.FormStartPosition.Manual, Location = new Point(-20000, 0), Size = new Size(200, 100), Text = "NoCap menu test" })
                {
                    f.Show();
                    owner = f.Handle;
                    IntPtr m = CreatePopupMenu();
                    AppendMenu(m, 0, (UIntPtr)1, "&Alpha\tCtrl+A");
                    AppendMenu(m, 0x800, UIntPtr.Zero, null);
                    AppendMenu(m, 0, (UIntPtr)2, "Beta");
                    AppendMenu(m, 0, (UIntPtr)3, "Gamma && more");
                    SetForegroundWindow(owner);
                    shown.Set();
                    TrackPopupMenuEx(m, 0x0100 /* TPM_RETURNCMD */, 300, 300, owner, IntPtr.Zero);
                    DestroyMenu(m);
                }
            }) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            try
            {
                shown.Wait(3000);
                for (int i = 0; i < 60 && menuWnd == IntPtr.Zero; i++)
                {
                    var w = FindWindow("#32768", null);
                    if (w != IntPtr.Zero && Native.IsWindowVisible(w)) menuWnd = w;
                    else { Thread.Sleep(50); Pump(); }
                }
                if (menuWnd == IntPtr.Zero) { Skip("Windows menu: no menu appeared on this desktop"); return; }

                var targets = ScreenCapture.SnapTargets();
                var top = targets.FirstOrDefault(t => t.Handle == menuWnd && t.IsTopLevel);
                Check(top != null && top.IsPopup && top.Label == PopupTargets.Menu, "an open Windows menu is a capture target (" + (top?.Label ?? "missing") + ")");
                var items = targets.Where(t => t.Handle == menuWnd && !t.IsTopLevel).ToList();
                var labels = items.Select(t => t.Label).ToList();
                Check(labels.Contains("Menu item: Alpha") && labels.Contains("Menu item: Beta") && labels.Contains("Menu item: Gamma & more"),
                    "and each of its items, named without shortcuts or & marks (" + string.Join(", ", labels) + ")");
                Check(items.Count == 3, "the separator isn't one");
                Check(top != null && items.All(t => top.Bounds.Contains(t.Bounds)), "every item sits inside the menu");
                Check(top != null && targets.IndexOf(top) > targets.IndexOf(items.LastOrDefault()), "items come before their menu, so the picker can reach them");
                var beta = items.FirstOrDefault(t => t.Label == "Menu item: Beta");
                if (top != null && beta != null)
                {
                    var p = new Point(beta.Bounds.Left + beta.Bounds.Width / 2, beta.Bounds.Top + beta.Bounds.Height / 2);
                    var screen = new SnapTarget { Bounds = ScreenCapture.VirtualScreen, IsScreen = true, Label = "Screen" };
                    var chain = RegionSelector.BuildChain(p, screen, top, null, items, null, false);
                    Check(chain.LastOrDefault()?.Label == "Menu item: Beta", "pointing at Beta in the picker reaches the Beta item");
                }
            }
            finally
            {
                if (menuWnd != IntPtr.Zero) PostMessage(menuWnd, 0x0100 /* WM_KEYDOWN */, (IntPtr)0x1B, IntPtr.Zero);
                if (owner != IntPtr.Zero) PostMessage(owner, 0x001F /* WM_CANCELMODE */, IntPtr.Zero, IntPtr.Zero);
                if (!thread.Join(3000)) Log.Warn("Menu test thread didn't finish");
            }
        }

        private static void OwnMenuTargets()
        {
            using (var cms = new System.Windows.Forms.ContextMenuStrip())
            {
                cms.Items.Add("One");
                cms.Items.Add(new System.Windows.Forms.ToolStripSeparator());
                cms.Items.Add("Two");
                cms.Show(new Point(420, 220));
                for (int i = 0; i < 5; i++) Pump();
                try
                {
                    if (!cms.Visible) { Skip("tray-style menu: didn't open on this desktop"); return; }
                    var targets = ScreenCapture.SnapTargets();
                    var top = targets.FirstOrDefault(t => t.Handle == cms.Handle && t.IsTopLevel);
                    Check(top != null && top.IsPopup && top.IsOwn, "NoCap's own tray menu is a capture target while it's open");
                    var labels = targets.Where(t => t.Handle == cms.Handle && !t.IsTopLevel).Select(t => t.Label).ToList();
                    Check(labels.SequenceEqual(new[] { "Menu item: One", "Menu item: Two" }) || (labels.Count == 2 && labels.Contains("Menu item: One") && labels.Contains("Menu item: Two")),
                        "with its items (" + string.Join(", ", labels) + ")");
                }
                finally { cms.Close(); }
            }
        }
    }
}
