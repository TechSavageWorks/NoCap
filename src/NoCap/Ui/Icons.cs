using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace NoCap.Ui
{
    /// <summary>Line icons drawn from geometry so they render the same on Windows 7 (no Segoe MDL2) and 11.</summary>
    internal static class Icons
    {
        public const string Select = "M3.5,2 L3.5,13.5 L6.6,10.6 L8.9,15 L10.8,14 L8.5,9.7 L12.8,9.7 Z";
        public const string Arrow = "M3,13 L12.5,3.5 M7.5,3.5 L12.5,3.5 L12.5,8.5";
        public const string Line = "M3,13 L13,3";
        public const string Rectangle = "M2.5,4.5 H13.5 V11.5 H2.5 Z";
        public const string Ellipse = "M2.5,8 A5.5,4 0 1 0 13.5,8 A5.5,4 0 1 0 2.5,8 Z";
        public const string Highlight = "M2.5,13.5 H13.5 M4.5,10.5 L9.5,2.5 L12.5,4.5 L7.5,12.5 Z";
        public const string Text = "M3,3.5 H13 M8,3.5 V13.5 M6,13.5 H10";
        public const string Step = "M2.5,8 A5.5,5.5 0 1 0 13.5,8 A5.5,5.5 0 1 0 2.5,8 Z M6.8,6.2 L8.3,5 V11";
        public const string Pixelate = "M2.5,2.5 H6 V6 H2.5 Z M10,2.5 H13.5 V6 H10 Z M6,6 H10 V10 H6 Z M2.5,10 H6 V13.5 H2.5 Z M10,10 H13.5 V13.5 H10 Z";
        public const string Crop = "M4.5,1.5 V11.5 H14.5 M1.5,4.5 H11.5 V14.5";
        public const string Undo = "M5,4 L2,7 L5,10 M2,7 H10 A3.5,3.5 0 0 1 10,14 H7";
        public const string Redo = "M11,4 L14,7 L11,10 M14,7 H6 A3.5,3.5 0 0 0 6,14 H9";
        public const string Copy = "M5.5,5.5 H13.5 V14.5 H5.5 Z M3,11.5 V2.5 H10.5";
        public const string Save = "M2.5,2.5 H11.5 L13.5,4.5 V13.5 H2.5 Z M5,2.5 V6 H10 V2.5 M5,13.5 V9.5 H11 V13.5";
        public const string Folder = "M1.5,4 V13 H14.5 V5.5 H7.5 L6,3.5 H1.5 Z";
        public const string Sun = "M8,4.8 A3.2,3.2 0 1 0 8,11.2 A3.2,3.2 0 1 0 8,4.8 Z M8,0.8 V2.6 M8,13.4 V15.2 M0.8,8 H2.6 M13.4,8 H15.2 M2.9,2.9 L4.2,4.2 M11.8,11.8 L13.1,13.1 M2.9,13.1 L4.2,11.8 M11.8,4.2 L13.1,2.9";
        public const string Moon = "M10.5,1.8 A6.3,6.3 0 1 0 14.2,11 A5.2,5.2 0 0 1 10.5,1.8 Z";
        public const string Fit = "M2,6 V2 H6 M10,2 H14 V6 M14,10 V14 H10 M6,14 H2 V10";
        public const string Camera = "M1.5,5 H4.5 L6,3 H10 L11.5,5 H14.5 V13 H1.5 Z M8,6.5 A2.5,2.5 0 1 0 8,11.5 A2.5,2.5 0 1 0 8,6.5 Z";
        public const string Gear = "M8,5.5 A2.5,2.5 0 1 0 8,10.5 A2.5,2.5 0 1 0 8,5.5 Z M8,1 V3 M8,13 V15 M1,8 H3 M13,8 H15 M3,3 L4.4,4.4 M11.6,11.6 L13,13 M3,13 L4.4,11.6 M11.6,4.4 L13,3";
        public const string Refresh = "M13,3 V6.5 H9.5 M13,6.5 A5.5,5.5 0 1 0 13.5,9";
        public const string Check = "M3,8.5 L6.5,12 L13,4.5";
        public const string Star = "M8,2 L9.6,6.4 L14.3,6.6 L10.6,9.4 L11.9,13.9 L8,11.3 L4.1,13.9 L5.4,9.4 L1.7,6.6 L6.4,6.4 Z";
        public const string Download = "M8,2 V11 M4.5,7.5 L8,11 L11.5,7.5 M2.5,14 H13.5";

        public const string Printer = "M4.5,6 V2.5 H11.5 V6 M4.5,11.5 H2.5 V6 H13.5 V11.5 H11.5 M4.5,9.5 H11.5 V14 H4.5 Z";
        public const string Mail = "M1.5,3.5 H14.5 V12.5 H1.5 Z M1.5,3.5 L8,9 L14.5,3.5";
        public const string Link = "M7,9 A2.5,2.5 0 0 0 10.5,9 L13,6.5 A2.5,2.5 0 0 0 9.5,3 L8.5,4 M9,7 A2.5,2.5 0 0 0 5.5,7 L3,9.5 A2.5,2.5 0 0 0 6.5,13 L7.5,12";
        public const string Document = "M3.5,1.5 H9.5 L12.5,4.5 V14.5 H3.5 Z M9.5,1.5 V4.5 H12.5 M5.5,8 H10.5 M5.5,11 H10.5";

        private static readonly string[] Filled = { Select, Pixelate };

        /// <summary>
        /// The "selected" mark on a thumbnail: an accent disc with a check and contrasting white and black edges, so it
        /// stands out on any picture in both themes. Never takes the mouse.
        /// </summary>
        public static FrameworkElement SelectedBadge(double size = 28)
        {
            var g = new Grid { Width = size, Height = size, IsHitTestVisible = false, Tag = "selected-badge" };
            g.Children.Add(new Ellipse { Fill = Brushes.White, Stroke = Brushes.Black, StrokeThickness = 2 });
            var disc = new Ellipse { Margin = new Thickness(3) };
            disc.SetResourceReference(Shape.FillProperty, "Nc.Accent");
            g.Children.Add(disc);
            var tick = new Path
            {
                Data = Geometry.Parse(Check), Stretch = Stretch.Uniform, Margin = new Thickness(size * 0.27), StrokeThickness = 3,
                StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            };
            tick.SetResourceReference(Shape.StrokeProperty, "Nc.OnAccent");
            g.Children.Add(tick);
            System.Windows.Automation.AutomationProperties.SetName(g, "Selected");
            return g;
        }

        public static FrameworkElement Make(string data, double size = 16)
        {
            var geometry = Geometry.Parse(data);
            var path = new Path
            {
                Data = geometry, Width = 16, Height = 16, Stretch = Stretch.None, StrokeThickness = 1.5,
                StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
                SnapsToDevicePixels = false,
            };
            bool filled = System.Array.IndexOf(Filled, data) >= 0;
            path.SetBinding(Shape.StrokeProperty, new System.Windows.Data.Binding("Foreground") { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(Control), 1) });
            if (filled) path.SetBinding(Shape.FillProperty, new System.Windows.Data.Binding("Foreground") { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(Control), 1) });
            if (filled) path.StrokeThickness = 0.6;
            return new Viewbox { Width = size, Height = size, Child = path };
        }

        public static StackPanel WithText(string data, string text)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            sp.Children.Add(Make(data));
            sp.Children.Add(new TextBlock { Text = text, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
            return sp;
        }
    }
}
