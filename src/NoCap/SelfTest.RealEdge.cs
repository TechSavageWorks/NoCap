using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using NoCap.Capture;

namespace NoCap
{
    // v0.1.8: window vs content checked against a real Microsoft Edge window with two tabs, through the real picker.
    internal static partial class SelfTest
    {

        private static IntPtr Pages0(IntPtr win) { var p = ChromiumAccess.Pages(win); return p.Count > 0 ? p[0] : IntPtr.Zero; }

        private static void TestRealEdge()
        {
            string edge = new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) + @"\Microsoft\Edge\Application\msedge.exe",
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) + @"\Microsoft\Edge\Application\msedge.exe",
            }.FirstOrDefault(File.Exists);
            if (edge == null) { Skip("real Edge window: Microsoft Edge isn't installed here"); return; }

            string dir = Path.Combine(Path.GetTempPath(), "nocap-edge-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            string page = Path.Combine(dir, "page.html");
            File.WriteAllText(page, "<!doctype html><html><head><title>NoCap Edge test</title></head><body style='margin:0;font:16px Segoe UI'>" +
                "<header style='height:60px;background:#1765c5;color:white;padding:16px'>Header</header>" +
                "<main style='padding:40px'><section style='width:420px;height:260px;border:2px solid #333;padding:20px'><h2>Card</h2><button style='width:160px;height:40px'>A button</button></section></main></body></html>");
            Process proc = null;
            try
            {
                var uri = new Uri(page).AbsoluteUri;
                proc = Process.Start(new ProcessStartInfo(edge, "--no-first-run --no-default-browser-check --disable-sync --user-data-dir=\"" + Path.Combine(dir, "profile") + "\" --new-window \"" + uri + "\" \"" + uri + "#second\"") { UseShellExecute = false });
                IntPtr win = IntPtr.Zero;
                var sw = Stopwatch.StartNew();
                while (win == IntPtr.Zero && sw.ElapsedMilliseconds < 30000)
                {
                    Native.EnumWindows((h, l) =>
                    {
                        if (Native.IsWindowVisible(h) && Native.ClassName(h) == "Chrome_WidgetWin_1" && Native.WindowText(h).Contains("NoCap Edge test")) { win = h; return false; }
                        return true;
                    }, IntPtr.Zero);
                    if (win == IntPtr.Zero) { Thread.Sleep(250); Pump(); }
                }
                if (win == IntPtr.Zero) { Skip("real Edge window: Edge didn't open a window in 30 s"); return; }
                MoveWindow(win, 40, 20, 960, 700, true);
                Native.SetForegroundWindow(win);
                Thread.Sleep(2500); Pump(); // let the page and its accessibility tree settle

                var bounds = Native.VisibleBounds(win);
                var kids = new List<string>();
                Native.EnumChildWindows(win, (c, _) =>
                {
                    Native.GetWindowRect(c, out var r);
                    kids.Add(Native.ClassName(c) + (Native.IsWindowVisible(c) ? "" : " (hidden)") + " " + r.ToRectangle());
                    return true;
                }, IntPtr.Zero);
                Line("  info Edge window " + bounds + ", client " + CaptureNative.ClientBounds(win) + ", children: " + string.Join("; ", kids));
                var content = ContentAreas.Find(win, bounds);
                Line("  info content area found from child windows: " + content);
                Check(!content.IsEmpty && content.Top > bounds.Top + 40 && content.Height > bounds.Height / 2, "Edge's page is found below its tabs and address bar (" + content + ")");

                // Whether this machine's Edge gives its page parts to anyone at all (GitHub's test machines don't: no screen
                // reader is running, so Chromium keeps its page tree off). Asked directly, before any pick.
                ChromiumAccess.Wake(win);
                Thread.Sleep(1500); Pump();
                var probeAt = new Point(bounds.Left + bounds.Width / 2, bounds.Top + (int)(bounds.Height * 0.7));
                int uiaDepth = ElementProbe.Chain(win, probeAt, 2000).Count;
                int pageParts = ChromiumAccess.HitChain(Pages0(win), probeAt).Count;
                bool edgeShowsParts = uiaDepth > 2 || pageParts > 0;
                Line("  info Edge gives " + (edgeShowsParts ? "" : "no ") + "page parts here (UI Automation depth " + uiaDepth + ", page hit test " + pageParts + ")");

                var vs = ScreenCapture.VirtualScreen;
                var inPage = new Point(bounds.Left + bounds.Width / 2, bounds.Top + (int)(bounds.Height * 0.7));
                var onTabs = new Point(bounds.Left + bounds.Width / 2, bounds.Top + 12);
                foreach (bool smallest in new[] { false, true })
                {
                    using (var frozen = new Bitmap(vs.Width, vs.Height))
                    using (var picker = new RegionSelector(frozen, vs, showMagnifier: false))
                    {
                        picker.SmallestFirst = smallest;
                        picker.Show();
                        Pump();
                        picker.TestMove(new Point(inPage.X - vs.X, inPage.Y - vs.Y));
                        var waited = Stopwatch.StartNew();
                        while (waited.ElapsedMilliseconds < 3000) { Thread.Sleep(50); Pump(); picker.TestMove(new Point(inPage.X - vs.X, inPage.Y - vs.Y)); }
                        var chain = picker.Chain.ToList();
                        Line("  info elements loaded during this pick: " + (picker.ProbeTree?.LoadedNodes ?? -1) + ", Chromium windows asked for their parts: " + (picker.ProbeTree?.WokeChromium ?? -1));
                        Line("  info " + (smallest ? "smallest first" : "default") + " chain in the page: " + string.Join(" > ", chain.Select(c => (c.Label ?? (c.IsTopLevel ? "Window" : "?")) + " " + c.Bounds)) + "; highlighted #" + picker.ChainIndex);
                        var h = picker.Highlighted;
                        Check(h != null && !h.IsTopLevel && !h.IsScreen && bounds.Contains(h.Bounds) && h.Bounds != bounds,
                            (smallest ? "Smallest first" : "By default") + ", pointing into Edge's page highlights a part of the window, not the whole window (" + (h?.Label ?? "nothing") + " " + h?.Bounds + ")");
                        if (!smallest) Check(h != null && h.Bounds.Top >= content.Top - 2 && h.Bounds.Height >= content.Height / 2, "by default it's the page (" + h?.Bounds + ")");
                        else if (edgeShowsParts) Check(h != null && (long)h.Bounds.Width * h.Bounds.Height < (long)content.Width * content.Height, "Smallest first goes deeper than the page (" + h?.Label + ")");
                        else Skip("Smallest first inside Edge's page: Edge on this machine gives no page parts to UI Automation or hit testing (no screen reader running), so it can't be checked here");
                        picker.TestMove(new Point(onTabs.X - vs.X, onTabs.Y - vs.Y));
                        Thread.Sleep(300); Pump();
                        if (!smallest) Check(picker.Highlighted != null && picker.Highlighted.IsTopLevel, "pointing at Edge's tabs highlights the whole window (" + picker.Highlighted?.Label + ")");
                        picker.TestMove(new Point(inPage.X - vs.X, inPage.Y - vs.Y));
                        Pump();
                        picker.TestClick(new Point(inPage.X - vs.X, inPage.Y - vs.Y));
                        Check(picker.SelectedRegion.Width > 0 && picker.SelectedRegion != bounds && bounds.Contains(picker.SelectedRegion),
                            "a click in the page captures " + (smallest ? "the part" : "the page") + ", not the whole window (" + picker.SelectedRegion + ")");
                    }
                }
                // what UI Automation itself reports at the same point, for the log
                var direct = ElementProbe.Chain(win, inPage, 3000);
                Line("  info UI Automation chain at the point: " + string.Join(" > ", direct.Select(e => e.Label + " " + e.Bounds)));
                IntPtr render = IntPtr.Zero;
                Native.EnumChildWindows(win, (c, _) => { if (Native.IsWindowVisible(c) && Native.ClassName(c) == "Chrome_RenderWidgetHostHWND") { render = c; return false; } return true; }, IntPtr.Zero);
                Line("  info Chromium page: " + ChromiumAccess.LastReport);
                if (render != IntPtr.Zero)
                    Line("  info page hit test at the point: " + string.Join(" > ", ChromiumAccess.HitChain(render, inPage, 2000).Select(e => e.Label + " " + e.Bounds)) + " (" + ChromiumAccess.LastReport + ")");
                if (render != IntPtr.Zero)
                    Line("  info UI Automation chain from the page's own window: " + string.Join(" > ", ElementProbe.Chain(render, inPage, 3000).Select(e => e.Label + " " + e.Bounds)));
            }
            catch (Exception ex) { Check(false, "real Edge window test ran (" + ex.GetType().Name + ": " + ex.Message + ")"); }
            finally
            {
                try { if (proc != null) Process.Start(new ProcessStartInfo("taskkill", "/T /F /PID " + proc.Id) { CreateNoWindow = true, UseShellExecute = false })?.WaitForExit(5000); } catch { }
                try { Thread.Sleep(500); Directory.Delete(dir, true); } catch { }
            }
        }
    }
}
