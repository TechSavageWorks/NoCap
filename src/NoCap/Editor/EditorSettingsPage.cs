using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using NoCap.Ui;

namespace NoCap.Editor
{
    /// <summary>The Editor page of Settings (built here so SettingsWindow only needs a two-line hook).</summary>
    internal static class EditorSettingsPage
    {
        /// <summary>The File Explorer switch: the classic entry, and on Windows 11 the short-menu package that follows it (registered off the UI thread).</summary>
        internal static void SetExplorerEntry(bool on, string exe)
        {
            if (on) ExplorerVerb.Add(exe); else ExplorerVerb.Remove();
            ExplorerPackage.SetTurnedOn(on, exe);
        }

        public static FrameworkElement Build(AppSettings s, Action save)
        {
            var page = new StackPanel();
            var title = new TextBlock { Text = "Editor", FontSize = 22, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 2) };
            title.SetResourceReference(TextBlock.ForegroundProperty, "Nc.Text");
            page.Children.Add(title);
            page.Children.Add(Muted("Tabs, outlines, smart redact, presets, quick styles and stamps.", new Thickness(0, 0, 0, 16)));

            page.Children.Add(Card("Windows and tabs",
                Check("Open new captures as tabs in an open editor", "Otherwise every capture gets its own editor window.", s.EditorOpenInTabs, v => { s.EditorOpenInTabs = v; save?.Invoke(); }),
                Check("Show recent captures under the image", "Thumbnails of the newest files in your captures folder. Click one to open it in a tab.", s.EditorShowRecent, v => { s.EditorShowRecent = v; save?.Invoke(); }),
                Check("Show a dashed guide round blur, pixelate, spotlight and highlight areas", "A dashed line in the editor only, so you can see where they are. It's never saved or copied with the picture. Off by default; also in each of those tools' settings. For a line that is part of the picture, use the tool's Border.", s.EditorEffectOutlines, v => { s.EditorEffectOutlines = v; save?.Invoke(); }),
                Check("Select each item right after you draw it", "A box, arrow, text or any other item you just drew stays selected, so you can drag it, resize it from its handles, change its colour or press Delete without switching to Select. Click anywhere else to draw the next one.", s.EditorSelectNewItems, v => { s.EditorSelectNewItems = v; save?.Invoke(); }),
                Check("Copy the picture after every change", "The finished image goes to the clipboard a moment after each edit, so pasting always gives the latest version without pressing Copy.", s.EditorAutoCopy, v => { s.EditorAutoCopy = v; save?.Invoke(); }),
                Check("Show \"Open in NoCap Editor\" when you right-click a picture in File Explorer", "For your account only, and on Windows 11 on the short menu too, not only under Show more options. It opens this copy of NoCap, so turn it off and on again if you move NoCap.exe.",
                    ExplorerVerb.IsAdded(), v => SetExplorerEntry(v, AppPaths.ExecutablePath))));

            var customize = new Button { Content = Icons.WithText(Icons.Gear, "Customize toolbar"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 8, 0) };
            customize.Click += (o, e) =>
            {
                var open = Application.Current.Windows.OfType<ToolbarCustomizer>().FirstOrDefault();
                if (open != null) { open.Activate(); return; }
                new ToolbarCustomizer(s, save, Window.GetWindow(customize)).Show();
            };
            var openEditor = new Button { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 8, 0), ToolTip = "Open the NoCap Editor" };
            var openContent = new StackPanel { Orientation = Orientation.Horizontal };
            openContent.Children.Add(new Image { Source = AppIcons.EditorIcon, Width = 16, Height = 16, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center });
            openContent.Children.Add(new TextBlock { Text = "Open NoCap Editor", VerticalAlignment = VerticalAlignment.Center });
            openEditor.Content = openContent;
            AutomationProperties.SetName(openEditor, "Open NoCap Editor");
            openEditor.Click += (o, e) => (Application.Current as NoCapApp)?.OpenEditorWindow();
            var toolbarButtons = new StackPanel { Orientation = Orientation.Horizontal };
            toolbarButtons.Children.Add(openEditor);
            toolbarButtons.Children.Add(customize);
            page.Children.Add(Card("NoCap Editor and its toolbar", Muted("Open the editor on its own, or choose which buttons its toolbar shows and in what order by dragging them. You can also right-click the toolbar.", new Thickness(0, 0, 0, 8)), toolbarButtons));

            var redact = new WrapPanel();
            foreach (var (value, text) in new[] { ("Pixelate", "Pixelate"), ("Blur", "Blur") })
            {
                var r = new RadioButton { GroupName = "redact" + redact.GetHashCode(), Content = text, IsChecked = string.Equals(s.EditorRedactStyle, value, StringComparison.OrdinalIgnoreCase), Margin = new Thickness(0, 4, 18, 4) };
                string v = value;
                r.Checked += (o, e) => { s.EditorRedactStyle = v; save?.Invoke(); };
                redact.Children.Add(r);
            }
            page.Children.Add(Card("Smart redact", Muted("How found emails, addresses and serial numbers are hidden.", new Thickness(0, 0, 0, 4)), redact));

            int count = s.EditorStyles?.Count ?? 0;
            var stylesText = Muted(count == 0 ? "No saved styles yet. Use \"Save current style\" in the editor's panel." : count == 1 ? "1 saved style." : count + " saved styles.", new Thickness(0, 0, 0, 8));
            var clear = new Button { Content = "Remove saved styles", Style = (Style)Application.Current.Resources["Nc.DangerButton"], HorizontalAlignment = HorizontalAlignment.Left, IsEnabled = count > 0 };
            clear.Click += (o, e) =>
            {
                if (NcDialog.Ask(Window.GetWindow(clear), "Remove your saved styles?", "The built-in styles stay.", null, "Remove", "Keep", true, DialogKind.Confirm) != true) return;
                s.EditorStyles = null; save?.Invoke();
                stylesText.Text = "No saved styles yet. Use \"Save current style\" in the editor's panel.";
                clear.IsEnabled = false;
            };
            page.Children.Add(Card("Quick styles", Muted("Quick styles restyle a mix of selected items at once. Each tool also has its own presets in the editor's panel.", new Thickness(0, 0, 0, 6)), stylesText, clear));

            int customised = s.EditorPresets?.Select(p => p.Tool).Distinct().Count() ?? 0;
            var presetsText = Muted(customised == 0 ? "Every tool uses the presets NoCap ships with." : customised == 1 ? "You've changed the presets of 1 tool." : "You've changed the presets of " + customised + " tools.", new Thickness(0, 0, 0, 8));
            var reset = new Button { Content = "Restore all shipped presets", Style = (Style)Application.Current.Resources["Nc.DangerButton"], HorizontalAlignment = HorizontalAlignment.Left, IsEnabled = customised > 0 };
            reset.Click += (o, e) =>
            {
                if (NcDialog.Ask(Window.GetWindow(reset), "Restore the shipped presets?", "Presets you saved, renamed or moved are removed for every tool.", null, "Restore", "Keep", true, DialogKind.Confirm) != true) return;
                s.EditorPresets = null; save?.Invoke();
                presetsText.Text = "Every tool uses the presets NoCap ships with.";
                reset.IsEnabled = false;
            };
            page.Children.Add(Card("Tool presets", presetsText, reset));

            var folder = new Button { Content = Icons.WithText(Icons.Folder, "Open stamps folder"), HorizontalAlignment = HorizontalAlignment.Left };
            folder.Click += (o, e) =>
            {
                try { Directory.CreateDirectory(Stamps.Folder); Process.Start(new ProcessStartInfo("explorer.exe", "\"" + Stamps.Folder + "\"") { UseShellExecute = true }); }
                catch (Exception ex) { NcDialog.Error(Window.GetWindow(folder), "Couldn't open the stamps folder", Stamps.Folder, ex); }
            };
            page.Children.Add(Card("Your stamps", Muted("PNG files in " + Stamps.Folder + " appear with the built-in stamps.", new Thickness(0, 0, 0, 8)), folder));

            page.Children.Add(Card("Projects", Muted("Save as a NoCap project (.nocap) to keep text, arrows and other markup editable. Open one from the editor or with NoCap.exe <file>.", new Thickness(0))));
            return page;
        }

        private static TextBlock Muted(string text, Thickness margin)
        {
            var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = margin };
            t.SetResourceReference(TextBlock.ForegroundProperty, "Nc.TextMuted");
            return t;
        }

        private static Border Card(string heading, params UIElement[] rows)
        {
            var sp = new StackPanel();
            var h = new TextBlock { Text = heading, FontWeight = FontWeights.SemiBold, FontSize = 14, Margin = new Thickness(0, 0, 0, 8) };
            h.SetResourceReference(TextBlock.ForegroundProperty, "Nc.Text");
            sp.Children.Add(h);
            foreach (var r in rows) sp.Children.Add(r);
            return new Border { Style = (Style)Application.Current.Resources["Nc.Card"], Child = sp, Margin = new Thickness(0, 0, 0, 14) };
        }

        private static CheckBox Check(string text, string help, bool value, Action<bool> set)
        {
            var c = new CheckBox { IsChecked = value, Margin = new Thickness(0, 6, 0, 6), VerticalContentAlignment = VerticalAlignment.Top };
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap });
            if (help != null)
            {
                var h = new TextBlock { Text = help, TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 2, 0, 0) };
                h.SetResourceReference(TextBlock.ForegroundProperty, "Nc.TextMuted");
                sp.Children.Add(h);
            }
            c.Content = sp;
            AutomationProperties.SetName(c, text);
            c.Checked += (o, e) => set(true);
            c.Unchecked += (o, e) => set(false);
            return c;
        }
    }
}
