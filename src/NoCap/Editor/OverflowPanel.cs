using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace NoCap.Editor
{
    /// <summary>
    /// A one-row toolbar: when the row is too narrow, the groups with the lowest priority move behind the More button
    /// instead of wrapping onto more rows. Groups marked AlignRight sit at the right end (Send to, Copy, Save).
    /// </summary>
    internal sealed class OverflowPanel : Panel
    {
        public static readonly DependencyProperty PriorityProperty = DependencyProperty.RegisterAttached(
            "Priority", typeof(int), typeof(OverflowPanel), new FrameworkPropertyMetadata(50, FrameworkPropertyMetadataOptions.AffectsParentMeasure));
        public static readonly DependencyProperty AlignRightProperty = DependencyProperty.RegisterAttached(
            "AlignRight", typeof(bool), typeof(OverflowPanel), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsParentArrange));

        /// <summary>Higher stays visible longer. int.MaxValue never moves to More.</summary>
        public static void SetPriority(UIElement e, int v) => e.SetValue(PriorityProperty, v);
        public static int GetPriority(UIElement e) => (int)e.GetValue(PriorityProperty);
        public static void SetAlignRight(UIElement e, bool v) => e.SetValue(AlignRightProperty, v);
        public static bool GetAlignRight(UIElement e) => (bool)e.GetValue(AlignRightProperty);

        private readonly HashSet<UIElement> _hidden = new HashSet<UIElement>();

        public OverflowPanel(FrameworkElement more)
        {
            More = more;
            ClipToBounds = true;
            Children.Add(more);
        }

        /// <summary>The button that opens the hidden groups; shown only when something is hidden.</summary>
        public FrameworkElement More { get; }

        /// <summary>The groups now behind More, in toolbar order.</summary>
        public IReadOnlyList<UIElement> Hidden => Children.Cast<UIElement>().Where(c => _hidden.Contains(c)).ToList();

        public event Action OverflowChanged;

        private IEnumerable<UIElement> Items => Children.Cast<UIElement>().Where(c => c != More && c.Visibility != Visibility.Collapsed);

        protected override Size MeasureOverride(Size available)
        {
            var inf = new Size(double.PositiveInfinity, double.PositiveInfinity);
            foreach (UIElement c in Children) c.Measure(inf);
            var items = Items.ToList();
            double total = items.Sum(c => c.DesiredSize.Width);
            var before = new HashSet<UIElement>(_hidden);
            _hidden.Clear();
            if (!double.IsInfinity(available.Width) && total > available.Width)
            {
                double room = available.Width - More.DesiredSize.Width;
                // lowest priority first; among equals, the later group goes first
                foreach (var c in items.Select((c, i) => (c, i)).OrderBy(t => GetPriority(t.c)).ThenByDescending(t => t.i).Select(t => t.c))
                {
                    if (total <= room) break;
                    if (GetPriority(c) == int.MaxValue) continue;
                    _hidden.Add(c);
                    total -= c.DesiredSize.Width;
                }
            }
            if (!before.SetEquals(_hidden)) Dispatcher.BeginInvoke(new Action(() => OverflowChanged?.Invoke()));
            double h = items.Where(c => !_hidden.Contains(c)).Select(c => c.DesiredSize.Height).DefaultIfEmpty(0).Max();
            if (_hidden.Count > 0) h = Math.Max(h, More.DesiredSize.Height);
            double w = double.IsInfinity(available.Width) ? total : Math.Min(available.Width, total + (_hidden.Count > 0 ? More.DesiredSize.Width : 0));
            return new Size(w, h);
        }

        protected override Size ArrangeOverride(Size final)
        {
            var off = new Rect(-20000, 0, 0, 0);
            double x = 0;
            var shown = Items.Where(c => !_hidden.Contains(c)).ToList();
            foreach (var c in shown.Where(c => !GetAlignRight(c)))
            {
                c.Arrange(new Rect(x, (final.Height - c.DesiredSize.Height) / 2, c.DesiredSize.Width, c.DesiredSize.Height));
                x += c.DesiredSize.Width;
            }
            if (_hidden.Count > 0)
            {
                More.Arrange(new Rect(x, (final.Height - More.DesiredSize.Height) / 2, More.DesiredSize.Width, More.DesiredSize.Height));
            }
            else More.Arrange(off);
            double r = final.Width;
            foreach (var c in shown.Where(GetAlignRight).Reverse())
            {
                r -= c.DesiredSize.Width;
                c.Arrange(new Rect(r, (final.Height - c.DesiredSize.Height) / 2, c.DesiredSize.Width, c.DesiredSize.Height));
            }
            foreach (var c in _hidden) c.Arrange(off);
            return final;
        }
    }
}
