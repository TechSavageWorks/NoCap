using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using NoCap.Output;
using NoCap.Themes;
using NoCap.Ui;

namespace NoCap
{
    /// <summary>Lists the apps installed on this PC (Store apps included) with their icons and a search box; picking one adds it to Send to.</summary>
    internal sealed class AppPickerWindow : Window
    {
        private readonly TextBox _search;
        private readonly ListBox _list;
        private readonly TextBlock _status;
        private readonly Button _ok;
        private List<InstalledApp> _apps = new List<InstalledApp>();

        public InstalledApp Chosen { get; private set; }

        /// <summary>For the self-test: the app list once loading has finished.</summary>
        public Task AppsLoaded { get; private set; }
        public IReadOnlyList<InstalledApp> Apps => _apps;
        public int Shown => _list.Items.Count;

        public AppPickerWindow()
        {
            Title = "Choose an app";
            Style = (Style)Application.Current.Resources["NcWindow"];
            Icon = AppIcons.WindowIcon;
            Width = 460; Height = 560; MinWidth = 360; MinHeight = 360;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;

            var root = new DockPanel { Margin = new Thickness(16) };

            var heading = new TextBlock { Text = "Choose an app to open captures with", Style = (Style)Application.Current.Resources["Nc.Heading"], Margin = new Thickness(0, 0, 0, 8) };
            DockPanel.SetDock(heading, Dock.Top);
            root.Children.Add(heading);

            _search = new TextBox { Margin = new Thickness(0, 0, 0, 8) };
            AutomationProperties.SetName(_search, "Search apps");
            _search.TextChanged += (s, e) => Filter();
            _search.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Down && _list.Items.Count > 0) { _list.SelectedIndex = Math.Max(0, _list.SelectedIndex); (_list.ItemContainerGenerator.ContainerFromIndex(_list.SelectedIndex) as ListBoxItem)?.Focus(); e.Handled = true; }
                else if (e.Key == Key.Enter && _list.Items.Count > 0) { if (_list.SelectedIndex < 0) _list.SelectedIndex = 0; Accept(); e.Handled = true; }
            };
            DockPanel.SetDock(_search, Dock.Top);
            root.Children.Add(_search);

            _status = new TextBlock { Text = "Loading the apps on this PC...", Margin = new Thickness(0, 0, 0, 8), FontSize = 12, TextWrapping = TextWrapping.Wrap };
            _status.SetResourceReference(TextBlock.ForegroundProperty, "Nc.TextMuted");
            AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
            DockPanel.SetDock(_status, Dock.Top);
            root.Children.Add(_status);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            _ok = new Button { Content = "Add", Style = (Style)Application.Current.Resources["Nc.Primary"], IsEnabled = false, IsDefault = true, MinWidth = 90 };
            _ok.Click += (s, e) => Accept();
            var cancel = new Button { Content = "Cancel", IsCancel = true, Margin = new Thickness(8, 0, 0, 0), MinWidth = 90 };
            buttons.Children.Add(_ok);
            buttons.Children.Add(cancel);
            DockPanel.SetDock(buttons, Dock.Bottom);
            root.Children.Add(buttons);

            _list = new ListBox { BorderThickness = new Thickness(1), Padding = new Thickness(2) };
            _list.SetResourceReference(Control.BackgroundProperty, "Nc.Panel");
            _list.SetResourceReference(Control.BorderBrushProperty, "Nc.Line");
            ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
            VirtualizingPanel.SetIsVirtualizing(_list, true);
            AutomationProperties.SetName(_list, "Installed apps");
            _list.SelectionChanged += (s, e) => _ok.IsEnabled = _list.SelectedItem != null;
            _list.MouseDoubleClick += (s, e) => { if (_list.SelectedItem != null) Accept(); };
            root.Children.Add(_list);

            Content = root;
            AppsLoaded = LoadAsync();
            ContentRendered += (s, e) => _search.Focus();
        }

        private async Task LoadAsync()
        {
            try { _apps = await Task.Run(() => AppCatalog.ListAll()); }
            catch (Exception ex) { Log.Warn("App list failed: " + ex.Message); _apps = new List<InstalledApp>(); }
            Filter();
        }

        private void Filter()
        {
            string q = (_search.Text ?? "").Trim();
            var matches = _apps.Where(a => q.Length == 0 || a.Name.IndexOf(q, StringComparison.CurrentCultureIgnoreCase) >= 0).ToList();
            _list.Items.Clear();
            foreach (var a in matches) _list.Items.Add(Row(a));
            if (_apps.Count == 0) _status.Text = "NoCap couldn't list the apps on this PC. Use Browse in Settings to pick a program file instead.";
            else _status.Text = matches.Count == _apps.Count ? _apps.Count + " apps. Type to search." : matches.Count + " of " + _apps.Count + " apps.";
            if (_list.Items.Count > 0 && q.Length > 0) _list.SelectedIndex = 0;
        }

        private ListBoxItem Row(InstalledApp app)
        {
            var panel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(4, 3, 4, 3) };
            var img = new Image { Width = 24, Height = 24, Margin = new Thickness(0, 0, 10, 0), Source = AppCatalog.Icon(app.Target, 32) };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            panel.Children.Add(img);
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = app.Name, TextTrimming = TextTrimming.CharacterEllipsis });
            if (app.IsStoreApp)
            {
                var sub = new TextBlock { Text = "Microsoft Store app", FontSize = 11 };
                sub.SetResourceReference(TextBlock.ForegroundProperty, "Nc.TextMuted");
                text.Children.Add(sub);
            }
            panel.Children.Add(text);
            var item = new ListBoxItem { Content = panel, Tag = app, ToolTip = app.Target };
            AutomationProperties.SetName(item, app.Name);
            return item;
        }

        private void Accept()
        {
            if (!((_list.SelectedItem as ListBoxItem)?.Tag is InstalledApp app)) return;
            Chosen = app;
            DialogResult = true;
        }

        /// <summary>Self-test hook: types a search.</summary>
        internal void SetSearch(string text) => _search.Text = text;
    }
}
