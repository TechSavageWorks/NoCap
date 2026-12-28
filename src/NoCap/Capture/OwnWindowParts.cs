using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using Rectangle = System.Drawing.Rectangle;

namespace NoCap.Capture
{
    /// <summary>
    /// The parts of NoCap's own WPF windows for the picker: bars, panels, buttons, boxes and the picture, read from
    /// the visual tree on the UI thread. This stands in for UI Automation, which can't safely be asked about windows
    /// of the process that is asking.
    /// </summary>
    internal static class OwnWindowParts
    {
        private const int MaxParts = 400, MaxVisited = 6000;

        public static void Install() => ScreenCapture.OwnWindowParts = Find;

        public static List<SnapTarget> Find(IntPtr hwnd, Rectangle windowBounds, string title)
        {
            var result = new List<SnapTarget>();
            var source = HwndSource.FromHwnd(hwnd);
            if (source == null || !source.Dispatcher.CheckAccess() || !(source.RootVisual is FrameworkElement root)) return result;
            int visited = 0;
            Walk(root, windowBounds, hwnd, title, result, ref visited);
            return result;
        }

        private static void Walk(DependencyObject node, Rectangle clip, IntPtr hwnd, string title, List<SnapTarget> result, ref int visited)
        {
            int n = VisualTreeHelper.GetChildrenCount(node);
            for (int i = 0; i < n && result.Count < MaxParts && visited < MaxVisited; i++)
            {
                var child = VisualTreeHelper.GetChild(node, i);
                visited++;
                var childClip = clip;
                if (child is FrameworkElement fe)
                {
                    if (!fe.IsVisible) continue;
                    var r = ScreenRect(fe);
                    if (r.IsEmpty) continue;
                    var shown = Rectangle.Intersect(r, clip);
                    if (fe is ScrollViewer || fe is ScrollContentPresenter || fe.ClipToBounds) childClip = shown; // scrolled-away parts aren't on screen
                    if (shown.Width >= 12 && shown.Height >= 10 && Worth(fe, out string label))
                        result.Add(new SnapTarget { Handle = hwnd, Bounds = shown, Title = title, Label = label, IsOwn = true });
                    if (childClip.Width <= 0 || childClip.Height <= 0) continue;
                    // a button's caption and icon aren't worth picking on their own
                    if (fe is ButtonBase || fe is TextBoxBase || fe is ComboBox) continue;
                }
                Walk(child, childClip, hwnd, title, result, ref visited);
            }
        }

        /// <summary>Physical screen pixels of an element (PointToScreen already applies the DPI scale).</summary>
        private static Rectangle ScreenRect(FrameworkElement fe)
        {
            if (fe.ActualWidth < 1 || fe.ActualHeight < 1 || PresentationSource.FromVisual(fe) == null) return Rectangle.Empty;
            try
            {
                var a = fe.PointToScreen(new Point(0, 0));
                var b = fe.PointToScreen(new Point(fe.ActualWidth, fe.ActualHeight));
                int l = (int)Math.Floor(Math.Min(a.X, b.X)), t = (int)Math.Floor(Math.Min(a.Y, b.Y));
                int r = (int)Math.Ceiling(Math.Max(a.X, b.X)), btm = (int)Math.Ceiling(Math.Max(a.Y, b.Y));
                return Rectangle.FromLTRB(l, t, r, btm);
            }
            catch (InvalidOperationException) { return Rectangle.Empty; } // not connected to the window any more
        }

        /// <summary>Controls, the picture, and panels that look like panels (a border or their own background).</summary>
        private static bool Worth(FrameworkElement fe, out string label)
        {
            label = null;
            AutomationPeer peer = null;
            if (fe is Control || fe is Image || fe is TextBlock) peer = UIElementAutomationPeer.CreatePeerForElement(fe);
            if (peer != null)
            {
                string kind, name;
                try { kind = peer.GetLocalizedControlType(); name = peer.GetName(); }
                catch (Exception) { kind = fe.GetType().Name; name = ""; }
                if (fe is TextBlock && string.IsNullOrWhiteSpace(name)) return false;
                if (fe is ScrollViewer || fe is UserControl || fe is ContentControl && !(fe is ButtonBase) && string.IsNullOrWhiteSpace(name) && !(fe is Window)) return false;
                label = new ElementHit { Kind = kind ?? "", Name = name ?? "" }.Label;
                return true;
            }
            if (fe is Border b && (Visible(b.Background) || b.BorderThickness.Left + b.BorderThickness.Top + b.BorderThickness.Right + b.BorderThickness.Bottom > 0) && !(b.TemplatedParent is Control))
            {
                string name = System.Windows.Automation.AutomationProperties.GetName(b);
                label = string.IsNullOrWhiteSpace(name) ? "Pane" : "Pane: " + name;
                return true;
            }
            if (fe is Panel p && Visible(p.Background) && !(p.TemplatedParent is Control))
            {
                label = "Pane";
                return true;
            }
            return false;
        }

        private static bool Visible(Brush b) => b != null && !(b is SolidColorBrush s && s.Color.A == 0);
    }
}
