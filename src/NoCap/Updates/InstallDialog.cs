using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using NoCap.Themes;
using NoCap.Ui;

namespace NoCap.Updates
{
    /// <summary>"Install NoCap x.y.z?" review before any restart. Errors show inline and the dialog stays open to retry.</summary>
    internal sealed class InstallDialog : Window
    {
        private readonly NoCapApp _app;
        private readonly TextBlock _error;
        private readonly Button _install;

        public InstallDialog(NoCapApp app)
        {
            _app = app;
            var s = app.Updates.State;
            Title = "Install NoCap " + s.Latest + "?";
            Style = (Style)Application.Current.Resources["NcWindow"];
            Icon = AppIcons.WindowIcon;
            Width = 520; SizeToContent = SizeToContent.Height; MaxHeight = 720;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ShowInTaskbar = true;

            var root = new DockPanel { Margin = new Thickness(22, 20, 22, 18) };

            // footer
            var footer = new DockPanel { Margin = new Thickness(0, 16, 0, 0) };
            DockPanel.SetDock(footer, Dock.Bottom);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            DockPanel.SetDock(buttons, Dock.Right);
            var cancel = new Button { Content = "Cancel", Margin = new Thickness(0, 0, 8, 0), IsCancel = true };
            cancel.Click += (o, e) => Close();
            _install = new Button { Content = Icons.WithText(Icons.Refresh, "Install and restart"), Style = (Style)Application.Current.Resources["Nc.Primary"], IsDefault = true };
            _install.Click += (o, e) => Install();
            buttons.Children.Add(cancel); buttons.Children.Add(_install);
            footer.Children.Add(buttons);
            root.Children.Add(footer);

            // header
            var head = new StackPanel { Margin = new Thickness(0, 0, 0, 14) };
            DockPanel.SetDock(head, Dock.Top);
            var h = new TextBlock { Text = "Install NoCap " + s.Latest + "?", Style = (Style)Application.Current.Resources["Nc.Heading"] };
            head.Children.Add(h);
            var sub = new TextBlock { Text = "Review the update before restarting", Margin = new Thickness(0, 2, 0, 0), Style = (Style)Application.Current.Resources["Nc.Muted"] };
            head.Children.Add(sub);
            var tags = UpdateDesign.VersionTags(s);
            tags.Margin = new Thickness(0, 10, 0, 0);
            head.Children.Add(tags);
            root.Children.Add(head);

            var middle = new StackPanel();
            var notes = UpdateDesign.WhatsNew(s, 0, null, fill: true);
            notes.MaxHeight = 280;
            middle.Children.Add(notes);

            var assurances = new StackPanel { Margin = new Thickness(0, 14, 0, 0) };
            assurances.Children.Add(UpdateDesign.Assurance("NoCap closes, installs the verified update and reopens by itself."));
            assurances.Children.Add(UpdateDesign.Assurance("Open editor windows ask you to save your markup first."));
            assurances.Children.Add(UpdateDesign.Assurance(AppPaths.IsInstalledEdition
                ? "Your settings, hotkeys and captures folder are kept."
                : "Your settings, hotkeys and captures folder are kept, and the previous version is kept as a backup."));
            middle.Children.Add(assurances);

            var hint = new TextBlock { Text = "Finish any capture in progress and close other copies of NoCap first.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0), Style = (Style)Application.Current.Resources["Nc.Muted"] };
            middle.Children.Add(hint);

            _error = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0), Visibility = Visibility.Collapsed };
            _error.SetResourceReference(TextBlock.ForegroundProperty, "Nc.Danger");
            AutomationProperties.SetLiveSetting(_error, AutomationLiveSetting.Assertive);
            middle.Children.Add(_error);
            root.Children.Add(middle);

            Content = root;
            ThemeManager.ApplyTitleBar(this);
            Loaded += (o, e) => _install.Focus();
            PreviewKeyDown += (o, e) => { if (e.Key == Key.Escape) Close(); };
        }

        private void ShowError(string message)
        {
            _error.Text = message;
            _error.Visibility = Visibility.Visible;
            _install.IsEnabled = true;
        }

        private void Install()
        {
            _error.Visibility = Visibility.Collapsed;
            if (_app.IsCapturing) { ShowError("Finish the capture in progress, then try again."); return; }
            if (_app.Updates.State.Kind != UpdateKind.Ready) { ShowError("The update isn't ready any more. Download it again from Settings > App updates."); return; }
            _install.IsEnabled = false;
            if (!_app.CloseWindowsForUpdate()) { ShowError("An editor window is still open. Save or close it, then try again."); return; }
            string error = _app.Updates.Install(AppPaths.CurrentVersionText);
            if (error != null) { ShowError(error); return; }
            _app.ShutdownForUpdate();
        }
    }
}
