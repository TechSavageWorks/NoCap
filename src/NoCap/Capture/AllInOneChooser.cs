using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using NoCap.Recording;
using NoCap.Themes;
using NoCap.Ui;
using Drawing = System.Drawing;

namespace NoCap.Capture
{
    /// <summary>
    /// All-in-one's second step: the picked area stays outlined and a small card beside it asks what to do with it:
    /// a picture now, a video or a GIF. P, V, G pick; Esc cancels.
    /// </summary>
    internal sealed class AllInOneChooser : Window
    {
        private readonly TaskCompletionSource<string> _done = new TaskCompletionSource<string>();
        private readonly Drawing.Rectangle _area;

        /// <summary>The choice buttons by result ("Picture", "Video", "Gif"; test hook).</summary>
        internal readonly System.Collections.Generic.Dictionary<string, Button> Choices = new System.Collections.Generic.Dictionary<string, Button>();
        internal Task<string> Result => _done.Task;
        /// <summary>Test hook: called with each chooser once it shows, instead of waiting for a person.</summary>
        internal static Action<AllInOneChooser> Shown;

        public AllInOneChooser(Drawing.Rectangle area, bool videoAvailable)
        {
            _area = area;
            Title = "NoCap All-in-one";
            Style = (Style)Application.Current.Resources["NcWindow"];
            Icon = AppIcons.WindowIcon;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            SizeToContent = SizeToContent.WidthAndHeight;
            ShowInTaskbar = false;
            Topmost = true;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = -32000; Top = -32000;

            var heading = new TextBlock { Text = "Capture this area as", FontWeight = FontWeights.SemiBold, Margin = new Thickness(2, 0, 0, 8) };
            heading.SetResourceReference(TextBlock.ForegroundProperty, "Nc.Text");
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(Choice("Picture", Icons.Camera, "_Picture", true));
            if (videoAvailable) row.Children.Add(Choice("Video", RecIcons.Film, "_Video", false));
            row.Children.Add(Choice("Gif", RecIcons.Gif, "_GIF", false));
            var cancel = new Button { Content = "Cancel", Margin = new Thickness(8, 0, 0, 0), MinWidth = 0, ToolTip = "Esc" };
            cancel.Click += (s, e) => Finish(null);
            row.Children.Add(cancel);
            var hint = new TextBlock { Text = area.Width + " x " + area.Height + " pixels · Esc cancels", FontSize = 11, Margin = new Thickness(2, 8, 0, 0) };
            hint.SetResourceReference(TextBlock.ForegroundProperty, "Nc.TextMuted");
            var card = new Border { Child = new StackPanel { Children = { heading, row, hint } }, Padding = new Thickness(14, 12, 14, 12), BorderThickness = new Thickness(1) };
            card.SetResourceReference(Border.BackgroundProperty, "Nc.Panel");
            card.SetResourceReference(Border.BorderBrushProperty, "Nc.Accent");
            Content = card;
            AutomationProperties.SetName(this, "Capture this area as");

            PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape) { Finish(null); e.Handled = true; }
                else if (e.Key == Key.P) { Finish("Picture"); e.Handled = true; }
                else if (e.Key == Key.V && videoAvailable) { Finish("Video"); e.Handled = true; }
                else if (e.Key == Key.G) { Finish("Gif"); e.Handled = true; }
            };
            Closed += (s, e) => _done.TrySetResult(null);
            SourceInitialized += (s, e) => { ThemeManager.ApplyTitleBar(this); CaptureExclusion.TryExclude(new WindowInteropHelper(this).Handle); };
            Loaded += (s, e) => { PlaceBeside(); Activate(); Choices["Picture"].Focus(); Shown?.Invoke(this); };
        }

        private Button Choice(string result, string glyph, string label, bool primary)
        {
            var b = new Button
            {
                Content = Icons.WithText(glyph, label.Replace("_", "")), Margin = new Thickness(0, 0, 6, 0), MinWidth = 96,
                Style = (Style)Application.Current.Resources[primary ? "Nc.Primary" : "Nc.Button"],
                ToolTip = label.Replace("_", "") + " (" + label[label.IndexOf('_') + 1] + ")",
            };
            AutomationProperties.SetName(b, label.Replace("_", ""));
            b.Click += (s, e) => Finish(result);
            Choices[result] = b;
            return b;
        }

        internal void Finish(string choice)
        {
            _done.TrySetResult(choice);
            if (IsVisible) Close();
        }

        /// <summary>Below the area, else above it, else inside its bottom edge; always on the area's screen.</summary>
        private void PlaceBeside()
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out RECT r)) return;
            int w = r.Right - r.Left, h = r.Bottom - r.Top;
            var wa = System.Windows.Forms.Screen.FromRectangle(_area).WorkingArea;
            int x = _area.Left + (_area.Width - w) / 2;
            int y = _area.Bottom + 10 + h <= wa.Bottom ? _area.Bottom + 10 : _area.Top - 10 - h >= wa.Top ? _area.Top - 10 - h : _area.Bottom - h - 16;
            x = Math.Max(wa.Left, Math.Min(wa.Right - w, x));
            y = Math.Max(wa.Top, Math.Min(wa.Bottom - h, y));
            SetWindowPos(hwnd, new IntPtr(-1), x, y, 0, 0, 0x0001 /* NOSIZE */);
        }

        /// <summary>Shows the chooser beside the outlined area and waits for the choice (null = cancelled).</summary>
        public static async Task<string> AskAsync(Drawing.Rectangle area)
        {
            bool video;
            try { video = MediaFoundation.Check().CanRecordVideo; } catch { video = false; }
            using (var marker = new AreaMarker(area, false))
            {
                marker.Show();
                var w = new AllInOneChooser(area, video);
                w.Show();
                return await w.Result;
            }
        }

        [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    }
}
