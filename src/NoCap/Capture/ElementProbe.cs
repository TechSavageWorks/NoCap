using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Threading;
using System.Windows.Automation;

namespace NoCap.Capture
{
    /// <summary>One element in the chain under the pointer, outermost (the window) first.</summary>
    internal sealed class ElementHit
    {
        public Rectangle Bounds;     // physical screen pixels
        public string Name = "";
        public string Kind = "";     // localized control type: "button", "pane", "document" ...
        public int TypeId;           // UI Automation control type id (0: unknown), to tell items from panes in any language
        internal AutomationElement Element;

        public string Label
        {
            get
            {
                string kind = string.IsNullOrEmpty(Kind) ? "" : char.ToUpperInvariant(Kind[0]) + Kind.Substring(1);
                string name = (Name ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim();
                if (name.Length > 40) name = name.Substring(0, 39) + "…";
                return kind.Length == 0 ? name : name.Length == 0 ? kind : kind + ": " + name;
            }
        }
    }

    /// <summary>
    /// UI Automation hit testing that works while NoCap's own full-screen picker covers everything: it walks down
    /// from a known window instead of asking "what is at this point" (which would answer "the picker").
    /// Must run off the UI thread: a provider in this process answers through the UI thread's message loop.
    /// </summary>
    internal static class ElementProbe
    {
        private const int MaxDepth = 40;

        /// <summary>Elements containing the point from the window down to the deepest one. Empty when UI Automation can't help.</summary>
        public static List<ElementHit> Chain(IntPtr window, Point screenPoint, int timeBudgetMs = 800)
        {
            var chain = new List<ElementHit>();
            if (window == IntPtr.Zero) return chain;
            var sw = Stopwatch.StartNew();
            try
            {
                var cr = new CacheRequest { TreeScope = TreeScope.Element | TreeScope.Children };
                cr.Add(AutomationElement.BoundingRectangleProperty);
                cr.Add(AutomationElement.NameProperty);
                cr.Add(AutomationElement.ControlTypeProperty);
                using (cr.Activate())
                {
                    var el = AutomationElement.FromHandle(window).GetUpdatedCache(cr);
                    chain.Add(Hit(el));
                    var pt = new System.Windows.Point(screenPoint.X + 0.5, screenPoint.Y + 0.5);
                    for (int depth = 0; depth < MaxDepth && sw.ElapsedMilliseconds < timeBudgetMs; depth++)
                    {
                        AutomationElementCollection kids;
                        try { kids = el.CachedChildren; } catch (InvalidOperationException) { break; }
                        if (kids == null || kids.Count == 0) break;
                        AutomationElement best = null;
                        double bestArea = double.MaxValue;
                        foreach (AutomationElement k in kids)
                        {
                            System.Windows.Rect r;
                            try { r = k.Cached.BoundingRectangle; } catch { continue; }
                            if (r.IsEmpty || r.Width < 1 || r.Height < 1 || !r.Contains(pt)) continue;
                            double area = r.Width * r.Height;
                            if (area < bestArea) { bestArea = area; best = k; }
                        }
                        if (best == null) break;
                        // a button's caption or icon isn't worth highlighting on its own: stop at the button
                        if (IsLeafish(el) && IsDecoration(best)) break;
                        el = best.GetUpdatedCache(cr);
                        chain.Add(Hit(el));
                    }
                }
            }
            catch (ElementNotAvailableException) { }   // the element went away: keep what was found
            catch (Exception ex)
            {
                // an elevated window refuses access, a hung one times out: keep the part of the chain found so far
                Log.Warn("Element lookup stopped: " + ex.GetType().Name + ": " + ex.Message);
            }
            return chain;
        }

        private static readonly HashSet<ControlType> Leafish = new HashSet<ControlType>
        {
            ControlType.Button, ControlType.SplitButton, ControlType.MenuItem, ControlType.ListItem, ControlType.TreeItem,
            ControlType.TabItem, ControlType.Hyperlink, ControlType.CheckBox, ControlType.RadioButton, ControlType.ComboBox,
            ControlType.Edit, ControlType.DataItem, ControlType.HeaderItem, ControlType.Text, ControlType.Image,
            ControlType.ProgressBar, ControlType.Slider, ControlType.Spinner, ControlType.Thumb,
        };

        private static bool IsLeafish(AutomationElement el)
        {
            try { var t = el.Cached.ControlType; return t != null && Leafish.Contains(t); } catch { return false; }
        }

        private static bool IsDecoration(AutomationElement el)
        {
            try { var t = el.Cached.ControlType; return t == ControlType.Text || t == ControlType.Image; } catch { return false; }
        }

        private static ElementHit Hit(AutomationElement el)
        {
            var hit = new ElementHit { Element = el };
            try
            {
                var r = el.Cached.BoundingRectangle;
                if (!r.IsEmpty)
                    hit.Bounds = Rectangle.FromLTRB((int)Math.Floor(r.Left), (int)Math.Floor(r.Top), (int)Math.Ceiling(r.Right), (int)Math.Ceiling(r.Bottom));
                hit.Name = el.Cached.Name ?? "";
                hit.Kind = el.Cached.ControlType?.LocalizedControlType ?? "";
                hit.TypeId = el.Cached.ControlType?.Id ?? 0;
            }
            catch { }
            return hit;
        }

        /// <summary>The innermost element of the chain (or its nearest ancestor) that can scroll in the given direction.</summary>
        public static ScrollPattern FindScrollable(List<ElementHit> chain, bool horizontal, out ElementHit owner)
        {
            owner = null;
            for (int i = chain.Count - 1; i >= 0; i--)
            {
                var el = chain[i].Element;
                if (el == null) continue;
                try
                {
                    if (!el.TryGetCurrentPattern(ScrollPattern.Pattern, out object o)) continue;
                    var sp = (ScrollPattern)o;
                    if (horizontal ? sp.Current.HorizontallyScrollable : sp.Current.VerticallyScrollable) { owner = chain[i]; return sp; }
                }
                catch (Exception ex) { Log.Warn("Scroll pattern unavailable: " + ex.GetType().Name); }
            }
            return null;
        }
    }

    /// <summary>
    /// The picker's element tree, loaded lazily from UI Automation and kept for the whole pick (the screen is frozen,
    /// so it can't change underneath). The worker thread fills it; the UI thread hit-tests the loaded part instantly.
    /// Nodes hold plain data only, so the UI thread never calls into UI Automation.
    /// </summary>
    internal sealed class ElementTree
    {
        internal sealed class Node
        {
            public Rectangle Bounds;
            public string Name = "", Kind = "";
            public bool Leafish, Decoration;
            public int TypeId;
            public AutomationElement Element;      // worker thread only
            public bool ChildrenCached;            // worker thread only
            public List<Node> Children;            // null until loaded
            public long EmptySince = -1, LastTry;  // worker thread only: when the children first came back empty, and the last try
        }

        /// <summary>
        /// How long an empty element is asked again for its children. Chromium (Edge, Chrome, Electron apps) builds its
        /// page's accessibility tree only after the first UI Automation client asks, so the first answer is an empty page.
        /// </summary>
        internal const int EmptyRetryMs = 4000, EmptyRetryEveryMs = 250;
        private readonly Stopwatch _clock = Stopwatch.StartNew();

        /// <summary>Set by the last Walk when it stopped at an element that may still fill in: worth walking again shortly.</summary>
        public bool WalkAgain { get; private set; }

        private readonly object _gate = new object();
        private readonly Dictionary<IntPtr, Node> _roots = new Dictionary<IntPtr, Node>();
        private CacheRequest _request;

        public int LoadedNodes { get; private set; }
        /// <summary>Chromium windows asked to turn on their page tree during this pick.</summary>
        public int WokeChromium { get; private set; }

        /// <summary>The chain from the window down to the deepest element under the point, loading what's missing. Worker thread.</summary>
        public List<ElementHit> Walk(IntPtr window, Point p, int timeBudgetMs = 800)
        {
            var hits = new List<ElementHit>();
            WalkAgain = false;
            if (window == IntPtr.Zero) return hits;
            var sw = Stopwatch.StartNew();
            try
            {
                if (_request == null)
                {
                    _request = new CacheRequest { TreeScope = TreeScope.Element | TreeScope.Children };
                    _request.Add(AutomationElement.BoundingRectangleProperty);
                    _request.Add(AutomationElement.NameProperty);
                    _request.Add(AutomationElement.ControlTypeProperty);
                }
                Node node;
                lock (_gate) _roots.TryGetValue(window, out node);
                if (node == null)
                {
                    if (ChromiumAccess.Wake(window) > 0) WokeChromium++;
                    using (_request.Activate())
                    {
                        node = Make(AutomationElement.FromHandle(window).GetUpdatedCache(_request));
                        node.ChildrenCached = true;
                    }
                    lock (_gate) { _roots[window] = node; LoadedNodes++; }
                }
                hits.Add(Hit(node));
                for (int depth = 0; depth < 40 && sw.ElapsedMilliseconds < timeBudgetMs; depth++)
                {
                    List<Node> kids;
                    lock (_gate) kids = node.Children;
                    long now = _clock.ElapsedMilliseconds;
                    if (kids != null && kids.Count == 0 && !node.Leafish && node.EmptySince >= 0 && now - node.EmptySince < EmptyRetryMs)
                    {
                        if (now - node.LastTry < EmptyRetryEveryMs) { WalkAgain = true; break; }
                        node.ChildrenCached = false;   // ask again: the app may have filled it in by now
                        kids = null;
                    }
                    if (kids == null)
                    {
                        node.LastTry = now;
                        kids = Load(node);
                        if (kids.Count == 0) { if (node.EmptySince < 0) node.EmptySince = now; }
                        else if (node.EmptySince >= 0) Log.Info("Element lookup: " + (node.Kind.Length > 0 ? node.Kind : "element") + " filled in after " + (now - node.EmptySince) + " ms (" + kids.Count + " parts)");
                        lock (_gate) { node.Children = kids; LoadedNodes += kids.Count; }
                        if (kids.Count == 0 && !node.Leafish && now - node.EmptySince < EmptyRetryMs) WalkAgain = true;
                    }
                    var best = Best(node, kids, p);
                    if (best == null) break;
                    node = best;
                    hits.Add(Hit(node));
                }
            }
            catch (ElementNotAvailableException) { }
            catch (Exception ex) { Log.Warn("Element lookup stopped: " + ex.GetType().Name + ": " + ex.Message); }
            AddPageParts(window, p, hits, Math.Max(200, timeBudgetMs - (int)sw.ElapsedMilliseconds));
            return hits;
        }

        /// <summary>
        /// Chromium pages whose UI Automation tree is still empty: find the parts under the point by hit testing the
        /// page itself, and add those deeper than what UI Automation gave.
        /// </summary>
        private static void AddPageParts(IntPtr window, Point p, List<ElementHit> hits, int budgetMs)
        {
            if (hits.Count == 0 || !ChromiumAccess.IsChromium(window)) return;
            foreach (var page in ChromiumAccess.Pages(window))
            {
                if (!Native.GetWindowRect(page, out var wr)) continue;
                var pr = wr.ToRectangle();
                if (!pr.Contains(p)) continue;
                var last = hits[hits.Count - 1].Bounds;
                long lastArea = (long)last.Width * last.Height;
                foreach (var h in ChromiumAccess.HitChain(page, p, budgetMs))
                {
                    var r = Rectangle.Intersect(h.Bounds, pr);
                    if (r.Width < 4 || r.Height < 4 || !r.Contains(p)) continue;
                    long area = (long)r.Width * r.Height;
                    if (area > lastArea) continue;
                    if (r == last) continue;
                    h.Bounds = r;
                    hits.Add(h);
                    last = r; lastArea = area;
                }
                break;
            }
        }

        /// <summary>The same walk over what is already loaded, without touching UI Automation. Any thread; instant.</summary>
        public List<ElementHit> Cached(IntPtr window, Point p)
        {
            var hits = new List<ElementHit>();
            lock (_gate)
            {
                if (!_roots.TryGetValue(window, out var node)) return hits;
                hits.Add(Hit(node));
                for (int depth = 0; depth < 40 && node.Children != null; depth++)
                {
                    var best = Best(node, node.Children, p);
                    if (best == null) break;
                    node = best;
                    hits.Add(Hit(node));
                }
            }
            return hits;
        }

        /// <summary>The smallest child holding the point; a button's own caption or icon isn't worth stopping at.</summary>
        internal static Node Best(Node parent, List<Node> kids, Point p)
        {
            Node best = null;
            long bestArea = long.MaxValue;
            foreach (var k in kids)
            {
                var r = k.Bounds;
                if (r.Width < 1 || r.Height < 1 || !r.Contains(p)) continue;
                long area = (long)r.Width * r.Height;
                if (area < bestArea) { bestArea = area; best = k; }
            }
            if (best != null && parent.Leafish && best.Decoration) return null;
            return best;
        }

        private List<Node> Load(Node node)
        {
            var list = new List<Node>();
            if (node.Element == null) return list;
            AutomationElementCollection kids;
            try
            {
                // the root came with its children cached; any other node fetches them (and their properties) in one call
                if (!node.ChildrenCached) using (_request.Activate()) node.Element = node.Element.GetUpdatedCache(_request);
                node.ChildrenCached = true;
                kids = node.Element.CachedChildren;
            }
            catch (InvalidOperationException) { return list; }
            catch (ElementNotAvailableException) { return list; }
            if (kids == null) return list;
            foreach (AutomationElement k in kids) list.Add(Make(k));
            return list;
        }

        private static readonly HashSet<ControlType> LeafishTypes = new HashSet<ControlType>
        {
            ControlType.Button, ControlType.SplitButton, ControlType.MenuItem, ControlType.ListItem, ControlType.TreeItem,
            ControlType.TabItem, ControlType.Hyperlink, ControlType.CheckBox, ControlType.RadioButton, ControlType.ComboBox,
            ControlType.Edit, ControlType.DataItem, ControlType.HeaderItem, ControlType.Text, ControlType.Image,
            ControlType.ProgressBar, ControlType.Slider, ControlType.Spinner, ControlType.Thumb,
        };

        private static Node Make(AutomationElement el)
        {
            var n = new Node { Element = el };
            try
            {
                var r = el.Cached.BoundingRectangle;
                if (!r.IsEmpty && !double.IsInfinity(r.Width))
                    n.Bounds = Rectangle.FromLTRB((int)Math.Floor(r.Left), (int)Math.Floor(r.Top), (int)Math.Ceiling(r.Right), (int)Math.Ceiling(r.Bottom));
                n.Name = el.Cached.Name ?? "";
                var t = el.Cached.ControlType;
                n.Kind = t?.LocalizedControlType ?? "";
                n.TypeId = t?.Id ?? 0;
                n.Leafish = t != null && LeafishTypes.Contains(t);
                n.Decoration = t == ControlType.Text || t == ControlType.Image;
            }
            catch { }
            return n;
        }

        private static ElementHit Hit(Node n) => new ElementHit { Bounds = n.Bounds, Name = n.Name, Kind = n.Kind, TypeId = n.TypeId };

        /// <summary>For the self-test: a tree built from plain nodes.</summary>
        internal void Seed(IntPtr window, Node root) { lock (_gate) _roots[window] = root; }
    }

    /// <summary>Runs element lookups on a background thread; only the newest request is answered.</summary>
    internal sealed class ElementProbeWorker : IDisposable
    {
        private readonly object _gate = new object();
        private readonly AutoResetEvent _wake = new AutoResetEvent(false);
        private readonly Thread _thread;
        private readonly Action<IntPtr, Point, List<ElementHit>> _done;
        /// <summary>Every element looked up during this pick; hit-tests what is loaded so far without waiting.</summary>
        public ElementTree Tree { get; } = new ElementTree();
        private IntPtr _window;
        private Point _point;
        private bool _pending, _stopped;

        public ElementProbeWorker(Action<IntPtr, Point, List<ElementHit>> done)
        {
            _done = done;
            _thread = new Thread(Loop) { IsBackground = true, Name = "NoCap element probe" };
            _thread.SetApartmentState(ApartmentState.MTA);
            _thread.Start();
        }

        public void Request(IntPtr window, Point screenPoint)
        {
            lock (_gate) { _window = window; _point = screenPoint; _pending = true; }
            _wake.Set();
        }

        private void Loop()
        {
            while (true)
            {
                _wake.WaitOne();
                IntPtr w; Point p;
                lock (_gate)
                {
                    if (_stopped) return;
                    if (!_pending) continue;
                    w = _window; p = _point; _pending = false;
                }
                List<ElementHit> chain;
                try { chain = Tree.Walk(w, p); }
                catch (Exception ex) { Log.Warn("Element lookup failed: " + ex.Message); chain = new List<ElementHit>(); }
                lock (_gate) { if (_stopped) return; }
                try { _done(w, p, chain); } catch (Exception ex) { Log.Warn("Element lookup result dropped: " + ex.Message); }
                // a page that's still being built (Chromium): look again in a moment even if the pointer stays put
                if (Tree.WalkAgain && !_wake.WaitOne(ElementTree.EmptyRetryEveryMs))
                    lock (_gate) { if (!_pending && !_stopped) { _window = w; _point = p; _pending = true; _wake.Set(); } }
                else if (Tree.WalkAgain) _wake.Set();   // woken by a newer request: handle it next
            }
        }

        public void Dispose()
        {
            lock (_gate) _stopped = true;
            _wake.Set();
        }
    }
}
