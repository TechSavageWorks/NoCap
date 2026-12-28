using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;

namespace NoCap.Capture
{
    /// <summary>
    /// Chromium apps (Edge, Chrome, Electron apps like Teams or VS Code) keep the parts of their page out of the
    /// accessibility tree until an assistive tool asks for them, so UI Automation first sees an empty "Chrome Legacy
    /// Window" pane. Asking the page's own window for its accessible object (as Inspect or a screen reader does)
    /// turns the tree on for that window; the parts appear a moment later. Nothing is changed and nothing is read beyond
    /// the role and child count of the page itself. Called on the element probe's thread, once per window per pick.
    /// </summary>
    internal static class ChromiumAccess
    {
        private const uint OBJID_CLIENT = 0xFFFFFFFC;
        private static readonly Guid IID_IAccessible = new Guid("618736E0-3C3D-11CF-810C-00AA00389B71");

        [DllImport("oleacc.dll")]
        private static extern int AccessibleObjectFromWindow(IntPtr hwnd, uint id, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out object obj);

        [DllImport("oleacc.dll", CharSet = CharSet.Unicode)]
        private static extern uint GetRoleText(uint role, StringBuilder text, uint max);

        /// <summary>What the last Wake or HitChain saw, for the self-test log.</summary>
        internal static string LastReport { get; private set; } = "";

        /// <summary>
        /// The parts of a Chromium page under the point, outermost first, read through the page's accessible object
        /// (hit testing, the same way a screen reader finds what's under the mouse). Empty when the page has none to give.
        /// </summary>
        internal static List<ElementHit> HitChain(IntPtr page, Point p, int budgetMs = 600)
        {
            var hits = new List<ElementHit>();
            var sw = System.Diagnostics.Stopwatch.StartNew();
            object root = null;
            var held = new List<object>();
            try
            {
                var iid = IID_IAccessible;
                if (AccessibleObjectFromWindow(page, OBJID_CLIENT, ref iid, out root) != 0 || !(root is Accessibility.IAccessible cur)) { LastReport = "page gave no accessible object"; return hits; }
                for (int depth = 0; depth < 40 && sw.ElapsedMilliseconds < budgetMs; depth++)
                {
                    object child = cur.accHitTest(p.X, p.Y);
                    if (child == null) break;
                    if (child is int id)
                    {
                        if (id != 0) { var h = Read(cur, id); if (h != null) hits.Add(h); }   // a simple part with no object of its own
                        break;
                    }
                    if (!(child is Accessibility.IAccessible next)) break;
                    held.Add(next);
                    var hit = Read(next, 0);
                    if (hit == null || (hits.Count > 0 && hits[hits.Count - 1].Bounds == hit.Bounds && hits[hits.Count - 1].Label == hit.Label)) { if (hit == null) break; }
                    else hits.Add(hit);
                    cur = next;
                }
                LastReport = "page hit test found " + hits.Count + " parts";
            }
            catch (Exception ex) { LastReport = "page hit test stopped: " + ex.GetType().Name; Log.Warn("Chromium page hit test stopped: " + ex.GetType().Name); }
            finally
            {
                foreach (var o in held) if (o != null && Marshal.IsComObject(o)) Marshal.ReleaseComObject(o);
                if (root != null && Marshal.IsComObject(root)) Marshal.ReleaseComObject(root);
            }
            return hits;
        }

        private static ElementHit Read(Accessibility.IAccessible acc, int id)
        {
            try
            {
                acc.accLocation(out int l, out int t, out int w, out int h, id);
                if (w < 1 || h < 1) return null;
                string kind = "";
                if (acc.get_accRole(id) is int role)
                {
                    var sb = new StringBuilder(64);
                    if (GetRoleText((uint)role, sb, 64) > 0) kind = sb.ToString();
                }
                string name = "";
                try { name = acc.get_accName(id) ?? ""; } catch { }
                return new ElementHit { Bounds = new Rectangle(l, t, w, h), Name = name, Kind = kind };
            }
            catch { return null; }
        }

        internal static bool IsChromium(IntPtr top)
        {
            string c = Native.ClassName(top) ?? "";
            return c.StartsWith("Chrome_WidgetWin_", StringComparison.Ordinal);
        }

        /// <summary>The visible page windows inside a Chromium top-level window.</summary>
        internal static List<IntPtr> Pages(IntPtr top)
        {
            var list = new List<IntPtr>();
            Native.EnumChildWindows(top, (c, _) =>
            {
                if (Native.IsWindowVisible(c) && Native.ClassName(c) == "Chrome_RenderWidgetHostHWND") list.Add(c);
                return list.Count < 8;
            }, IntPtr.Zero);
            return list;
        }

        /// <summary>Asks each page window of a Chromium window for its accessible object. Returns how many answered.</summary>
        internal static int Wake(IntPtr top)
        {
            int woke = 0;
            if (top == IntPtr.Zero || !IsChromium(top)) return 0;
            foreach (var page in Pages(top))
            {
                object o = null;
                try
                {
                    var iid = IID_IAccessible;
                    if (AccessibleObjectFromWindow(page, OBJID_CLIENT, ref iid, out o) != 0 || o == null) continue;
                    var acc = o as Accessibility.IAccessible;
                    if (acc == null) continue;
                    // the questions a screen reader asks first; Chromium turns its page tree on when it sees them
                    var role = acc.get_accRole(0);
                    int count = acc.accChildCount;
                    if (count > 0) { var first = acc.get_accChild(1); if (first != null && Marshal.IsComObject(first)) Marshal.ReleaseComObject(first); }
                    woke++;
                    LastReport = "page answered (role " + role + ", " + count + " children)";
                    Log.Info("Asked a Chromium page for its parts (role " + role + ", " + count + " children)");
                }
                catch (Exception ex) { Log.Warn("Chromium page didn't answer: " + ex.GetType().Name); }
                finally { if (o != null && Marshal.IsComObject(o)) Marshal.ReleaseComObject(o); }
            }
            return woke;
        }
    }
}
