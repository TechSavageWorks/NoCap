using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NoCap.Output;
using NoCap.Ui;

namespace NoCap
{
    /// <summary>Output area pages and rows of the Settings window: Send to, and the PDF page size on the Capture page.</summary>
    internal sealed partial class SettingsWindow
    {
        private const string SendToGlyph = "M1.5,7.5 L14.5,2 L10.5,14 L7.5,9 Z M7.5,9 L14.5,2";

        private FrameworkElement PdfPageRow()
        {
            var combo = new ComboBox { MinWidth = 140 };
            foreach (var p in new[] { (PdfImageWriter.PageImage, "Same size as the capture"), (PdfImageWriter.PageA4, "A4, fitted"), (PdfImageWriter.PageLetter, "Letter, fitted") })
                combo.Items.Add(new ComboBoxItem { Content = p.Item2, Tag = p.Item1 });
            string current = (S.PdfPageSize ?? PdfImageWriter.PageImage).ToLowerInvariant();
            combo.SelectedItem = combo.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == current) ?? combo.Items[0];
            AutomationProperties.SetName(combo, "PDF page size");
            combo.SelectionChanged += (s, e) => { S.PdfPageSize = (string)((ComboBoxItem)combo.SelectedItem).Tag; _app.SaveSettingsSoon(); };
            return Row("PDF page", "Used whenever you save as PDF. A4 and Letter turn sideways for wide captures.", combo);
        }

        private FrameworkElement BuildOutputs()
        {
            OpenWith.EnsureSeeded(S);
            var programs = S.OpenWithPrograms;

            var rows = new List<UIElement>();
            if (programs.Count == 0)
            {
                var none = new TextBlock { Text = "No programs yet. Choose an app, browse for a program, or let NoCap look for image editors.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 8) };
                none.SetResourceReference(TextBlock.ForegroundProperty, "Nc.TextMuted");
                rows.Add(none);
            }
            foreach (var p in programs.ToList()) rows.Add(ProgramRow(p));

            var choose = new Button { Content = "Choose an app...", Style = (Style)Application.Current.Resources["Nc.Primary"], Margin = new Thickness(0, 8, 8, 0), ToolTip = "Pick from the apps installed on this PC, Store apps included" };
            choose.Click += (s, e) => ChooseApp();
            var add = new Button { Content = Icons.WithText(Icons.Folder, "Browse..."), Margin = new Thickness(0, 8, 8, 0), ToolTip = "Pick a program file (.exe) or a shortcut" };
            add.Click += (s, e) => AddProgram();
            var find = new Button { Content = "Find installed editors", Margin = new Thickness(0, 8, 8, 0), ToolTip = "Looks for Paint, Photoshop, GIMP, Paint.NET, Krita, Affinity, Snagit Editor and more" };
            var findResult = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 8, 0, 0), FontSize = 12, TextWrapping = TextWrapping.Wrap, MaxWidth = 420 };
            findResult.SetResourceReference(TextBlock.ForegroundProperty, "Nc.TextMuted");
            AutomationProperties.SetLiveSetting(findResult, AutomationLiveSetting.Polite);
            if (_lastFindMessage != null) { findResult.Text = _lastFindMessage; _lastFindMessage = null; }
            find.Click += async (s, e) =>
            {
                find.IsEnabled = false;
                findResult.Text = "Looking...";
                List<InstalledApp> found = null;
                try { found = await System.Threading.Tasks.Task.Run(() => OpenWith.Detect()); }
                catch (Exception ex) { Log.Warn("Find installed editors failed: " + ex.Message); }
                find.IsEnabled = true;
                var r = OpenWith.AddDetected(S, found ?? new List<InstalledApp>());
                ProgramsChanged();
                _lastFindMessage = FindMessage(r);
                Navigate("output");
            };
            rows.Add(new WrapPanel { Children = { choose, add, find, findResult } });
            var hint = new TextBlock { Text = "Arguments: {file} is the capture's full path, {folder} its folder and {name} its file name. Unsaved captures are passed as a temporary PNG.", TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 10, 0, 0) };
            hint.SetResourceReference(TextBlock.ForegroundProperty, "Nc.TextMuted");
            rows.Add(hint);

            var openAfter = new ComboBox { MinWidth = 160 };
            openAfter.Items.Add(new ComboBoxItem { Content = "Nothing", Tag = "" });
            foreach (var p in programs.Where(p => !string.IsNullOrWhiteSpace(p.Name))) openAfter.Items.Add(new ComboBoxItem { Content = p.Name, Tag = p.Name });
            openAfter.SelectedItem = openAfter.Items.OfType<ComboBoxItem>().FirstOrDefault(i => string.Equals((string)i.Tag, S.AfterCaptureOpenWith ?? "", StringComparison.OrdinalIgnoreCase)) ?? openAfter.Items[0];
            AutomationProperties.SetName(openAfter, "Also open each capture with");
            openAfter.SelectionChanged += (s, e) => { S.AfterCaptureOpenWith = (string)((ComboBoxItem)openAfter.SelectedItem).Tag; _app.SaveSettingsSoon(); };

            return Page("Send to", "Programs in the editor's Send to menu, and what else happens after each capture.",
                Card("Open with", rows.ToArray()),
                Card("Word and PowerPoint",
                    Check("Add to the open document or presentation", "Otherwise each capture goes into a new Word document or a new PowerPoint presentation.", S.OfficeUseActiveDocument, v => S.OfficeUseActiveDocument = v)),
                Card("After each capture",
                    Check("Also print it", "Shows the print dialog with the capture fitted to the page.", S.AfterCapturePrint, v => S.AfterCapturePrint = v),
                    Row("Also open it with", "Runs the program on the saved file.", openAfter)),
                Card("Email",
                    PageSub("Send to > Email opens a new Outlook message with the capture attached. Without Outlook it uses your default mail app. NoCap never sends anything itself.")));
        }

        private FrameworkElement ProgramRow(OpenWithProgram p)
        {
            var grid = new Grid { Margin = new Thickness(0, 6, 0, 6) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 120 });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 120 });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var name = new TextBox { Text = p.Name ?? "", Margin = new Thickness(0, 0, 8, 0), ToolTip = "Name in the Send to menu" };
            AutomationProperties.SetName(name, "Program name");
            name.TextChanged += (s, e) =>
            {
                if (string.Equals(S.AfterCaptureOpenWith, p.Name, StringComparison.OrdinalIgnoreCase)) S.AfterCaptureOpenWith = name.Text.Trim();
                p.Name = name.Text.Trim();
                ProgramsChanged();
            };
            var args = new TextBox { Text = p.Arguments ?? OpenWith.DefaultArguments, Margin = new Thickness(0, 0, 8, 0), FontFamily = (FontFamily)Application.Current.Resources["CodeFont"], ToolTip = "Arguments, with {file} for the capture" };
            AutomationProperties.SetName(args, (p.Name ?? "Program") + " arguments");
            args.TextChanged += (s, e) => { p.Arguments = args.Text; ProgramsChanged(); };
            var remove = new Button { Content = "Remove", Style = (Style)Application.Current.Resources["Nc.Link"], ToolTip = "Remove from the Send to menu" };
            AutomationProperties.SetName(remove, "Remove " + (p.Name ?? "program"));
            remove.Click += (s, e) =>
            {
                S.OpenWithPrograms.Remove(p);
                if (string.Equals(S.AfterCaptureOpenWith, p.Name, StringComparison.OrdinalIgnoreCase)) S.AfterCaptureOpenWith = "";
                ProgramsChanged();
                Navigate("output");
            };

            bool exists = AppCatalog.Exists(p.Path);
            bool store = AppCatalog.IsStoreTarget(p.Path);
            string shown = store ? "Microsoft Store app (" + AppCatalog.StoreAumid(p.Path).Split('!')[0].Split('_')[0] + ")" : p.Path;
            var path = new TextBlock { Text = (exists ? "" : "Not found: ") + shown, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 12, Margin = new Thickness(2, 3, 0, 0), ToolTip = p.Path };
            path.SetResourceReference(TextBlock.ForegroundProperty, exists ? "Nc.TextMuted" : "Nc.Danger");
            if (store)
            {
                args.IsEnabled = false;
                args.Text = "opens the file";
                args.ToolTip = "Store apps are opened with the file the way Explorer's Open with does; they don't take arguments.";
            }

            var icon = new Image { Width = 24, Height = 24, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center, Source = AppCatalog.Icon(p.Path, 32) };
            RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);
            var iconHost = new Border { Width = 34, Child = icon };
            if (icon.Source == null) iconHost.Child = Icons.Make(Icons.Folder, 18);

            Grid.SetColumn(name, 1); Grid.SetColumn(args, 2); Grid.SetColumn(remove, 3);
            Grid.SetRow(path, 1); Grid.SetColumn(path, 1); Grid.SetColumnSpan(path, 3);
            grid.Children.Add(iconHost); grid.Children.Add(name); grid.Children.Add(args); grid.Children.Add(remove); grid.Children.Add(path);
            return grid;
        }

        private string _lastFindMessage;

        internal static string FindMessage(OpenWith.DetectResult r)
        {
            string Join(List<string> names) => names.Count <= 1 ? string.Join("", names) : string.Join(", ", names.Take(names.Count - 1)) + " and " + names.Last();
            if (r.Added.Count > 0) return "Added " + Join(r.Added) + "." + (r.AlreadyListed.Count > 0 ? " " + Join(r.AlreadyListed) + (r.AlreadyListed.Count == 1 ? " was" : " were") + " already here." : "");
            if (r.AlreadyListed.Count > 0) return "Found " + Join(r.AlreadyListed) + ", already in your list. Use Choose an app for anything else.";
            return "No image editors found. Use Choose an app or Browse to add any program.";
        }

        private void ChooseApp()
        {
            var picker = new AppPickerWindow { Owner = this };
            if (picker.ShowDialog() != true || picker.Chosen == null) return;
            AddApp(picker.Chosen);
        }

        private void AddProgram()
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Choose a program to open captures with",
                Filter = "Programs and shortcuts (*.exe;*.lnk)|*.exe;*.lnk|Programs (*.exe)|*.exe",
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                DereferenceLinks = true,
            };
            if (dlg.ShowDialog(this) != true) return;
            string file = dlg.FileName;
            if (file.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) file = AppCatalog.ShortcutTarget(file) ?? file;
            if (!file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                NcDialog.Show(this, "That isn't a program", "Pick a program file (.exe), or use Choose an app for Store apps such as Paint.", file, "OK", null, false, DialogKind.Info);
                return;
            }
            string name = Path.GetFileNameWithoutExtension(file);
            try
            {
                var info = FileVersionInfo.GetVersionInfo(file);
                if (!string.IsNullOrWhiteSpace(info.FileDescription)) name = info.FileDescription.Trim();
                else if (!string.IsNullOrWhiteSpace(info.ProductName)) name = info.ProductName.Trim();
            }
            catch (Exception ex) { Log.Warn("No version info for " + file + ": " + ex.Message); }
            AddApp(new InstalledApp { Name = name, Target = file, Source = "Browse" });
        }

        private void AddApp(InstalledApp app)
        {
            S.OpenWithPrograms = S.OpenWithPrograms ?? new List<OpenWithProgram>();
            var entry = OpenWith.FromApp(app);
            var existing = S.OpenWithPrograms.FirstOrDefault(x => OpenWith.SameTarget(x.Path, entry.Path));
            if (existing != null) _lastFindMessage = existing.Name + " is already in the list.";
            else
            {
                S.OpenWithPrograms.Add(entry);
                _lastFindMessage = "Added " + entry.Name + ".";
            }
            ProgramsChanged();
            Navigate("output");
        }

        private void ProgramsChanged()
        {
            Outputs.RefreshOpenWith();
            _app.SaveSettingsSoon();
        }
    }
}
