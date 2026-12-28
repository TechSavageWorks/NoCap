using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using NoCap.Themes;

namespace NoCap.Ui
{
    internal enum DialogKind { Info, Warning, Error, Confirm }

    /// <summary>Themed replacement for MessageBox: title, summary, optional scrollable copyable details, named buttons.</summary>
    internal sealed class NcDialog : Window
    {
        public bool? Result { get; private set; }

        private NcDialog(string title, string summary, string details, string primary, string secondary, bool danger, DialogKind kind)
        {
            Title = title;
            Style = (Style)Application.Current.Resources["NcWindow"];
            Width = 460; SizeToContent = SizeToContent.Height; MaxHeight = 640;
            ResizeMode = ResizeMode.NoResize; ShowInTaskbar = Owner == null;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Icon = AppIcons.WindowIcon;

            var root = new Grid { Margin = new Thickness(20) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            var tile = new Border
            {
                Width = 32, Height = 32, CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 0, 12, 0),
                Background = ThemeManager.Brush(kind == DialogKind.Error ? "Nc.DangerSoft" : kind == DialogKind.Warning ? "Nc.WarningSoft" : "Nc.AccentSoft"),
                Child = new TextBlock
                {
                    Text = kind == DialogKind.Error ? "!" : kind == DialogKind.Warning ? "!" : kind == DialogKind.Confirm ? "?" : "i",
                    FontWeight = FontWeights.Bold, FontSize = 16, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                    Foreground = ThemeManager.Brush(kind == DialogKind.Error ? "Nc.Danger" : kind == DialogKind.Warning ? "Nc.Warning" : "Nc.AccentText"),
                },
            };
            head.Children.Add(tile);
            head.Children.Add(new TextBlock { Text = title, Style = (Style)Application.Current.Resources["Nc.Heading"], VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap });
            Grid.SetRow(head, 0); root.Children.Add(head);

            var body = new TextBlock { Text = summary ?? "", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(44, 0, 0, 12), Foreground = ThemeManager.Brush("Nc.Text") };
            Grid.SetRow(body, 1); root.Children.Add(body);

            if (!string.IsNullOrWhiteSpace(details))
            {
                var box = new TextBox
                {
                    Text = details, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 260, MinHeight = 60,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontFamily = (FontFamily)Application.Current.Resources["CodeFont"],
                    FontSize = 12, Margin = new Thickness(44, 0, 0, 12),
                };
                Grid.SetRow(box, 2); root.Children.Add(box);
            }

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
            if (!string.IsNullOrWhiteSpace(details))
            {
                var copy = new Button { Content = "Copy details", Margin = new Thickness(0, 0, 8, 0), Style = (Style)Application.Current.Resources["Nc.Link"] };
                copy.Click += async (s, e) =>
                {
                    copy.IsEnabled = false;
                    copy.Content = "Copying...";
                    bool copied = await ClipboardHelper.TrySetTextAsync(details);
                    copy.Content = copied ? "Copied" : "Retry copy";
                    copy.IsEnabled = true;
                };
                buttons.Children.Add(copy);
            }
            if (!string.IsNullOrEmpty(secondary))
            {
                var cancel = new Button { Content = secondary, Margin = new Thickness(0, 0, 8, 0) };
                cancel.Click += (s, e) => { Result = false; Close(); };
                buttons.Children.Add(cancel);
            }
            var ok = new Button
            {
                Content = primary ?? "OK", IsDefault = true,
                Style = (Style)Application.Current.Resources[danger ? "Nc.DangerButton" : "Nc.Primary"],
            };
            ok.Click += (s, e) => { Result = true; Close(); };
            buttons.Children.Add(ok);
            Grid.SetRow(buttons, 3); root.Children.Add(buttons);

            Content = root;
            Loaded += (s, e) => ok.Focus();
            PreviewKeyDown += (s, e) => { if (e.Key == Key.Escape) { Result = null; Close(); } };
            ThemeManager.ApplyTitleBar(this);
        }

        private static Window ResolveOwner(Window owner)
        {
            if (owner != null && owner.IsVisible) return owner;
            foreach (Window w in Application.Current.Windows) if (w.IsActive && w.IsVisible) return w;
            return null;
        }

        public static bool Show(Window owner, string title, string summary, string details = null,
            string primary = "OK", string secondary = null, bool danger = false, DialogKind kind = DialogKind.Info) =>
            Ask(owner, title, summary, details, primary, secondary, danger, kind) == true;

        /// <summary>true = primary, false = secondary, null = dismissed (Esc or close box).</summary>
        public static bool? Ask(Window owner, string title, string summary, string details = null,
            string primary = "OK", string secondary = null, bool danger = false, DialogKind kind = DialogKind.Info)
        {
            var d = new NcDialog(title, summary, details, primary, secondary, danger, kind);
            var o = ResolveOwner(owner);
            if (o != null) { d.Owner = o; d.WindowStartupLocation = WindowStartupLocation.CenterOwner; d.ShowInTaskbar = false; }
            d.Topmost = o == null;
            d.ShowDialog();
            return d.Result;
        }

        public static void Error(Window owner, string title, string summary, Exception ex) =>
            Show(owner, title, summary, ex?.ToString(), "Close", null, false, DialogKind.Error);
    }
}
