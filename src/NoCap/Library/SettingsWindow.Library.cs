using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using NoCap.Library;
using NoCap.Text;
using NoCap.Ui;

namespace NoCap
{
    /// <summary>Settings page for the library and text recognition (library area).</summary>
    internal sealed partial class SettingsWindow
    {
        private FrameworkElement BuildLibrary()
        {
            bool ocr = TextRecognizer.IsAvailable;

            var open = new Button { Content = Icons.WithText(Icons.Folder, "Open the library"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 8) };
            open.Click += (s, e) => _app.Capture(CaptureAction.OpenLibrary);

            var sizes = new WrapPanel();
            foreach (var (label, px) in new[] { ("Small", 140), ("Medium", 180), ("Large", 240) })
                sizes.Children.Add(Radio("tiles", label, Math.Abs(S.LibraryTileSize - px) < 20, () => S.LibraryTileSize = px));

            var reset = new Button { Content = "Clear the index and thumbnails", Style = (Style)Application.Current.Resources["Nc.Link"], HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(-6, 6, 0, 0) };
            reset.Click += (s, e) =>
            {
                bool? ok = NcDialog.Ask(this, "Clear the library index?", "Your capture files stay where they are. Tags, favourites and the text read from captures are forgotten, and the library is rebuilt from the captures folder the next time you open it.", null, "Clear the index", "Cancel", true, DialogKind.Confirm);
                if (ok != true) return;
                LibraryWindow.Instance?.Close();
                LibraryService.Reset();
                reset.Content = "Cleared";
                reset.IsEnabled = false;
            };

            var libraryCard = Card("Library",
                Row("Browse, search and tag everything in your captures folder", "Tray menu > Library, or set a shortcut on the Hotkeys page.", null),
                open,
                ocr ? Check("Read the text in captures while the library is open", "So you can search for words that appear in a screenshot. One capture at a time, only while the library window is open.", S.LibraryReadText, v => S.LibraryReadText = v) : null,
                Row("Thumbnail size", null, null), sizes,
                reset);

            if (!ocr) return Page("Library and text", "Your captures, searchable by name, app, window title and tags.", libraryCard);

            var language = new ComboBox { MinWidth = 200 };
            language.Items.Add(new ComboBoxItem { Content = "Same as Windows", Tag = "" });
            foreach (var kv in TextRecognizer.Languages()) language.Items.Add(new ComboBoxItem { Content = kv.Value + " (" + kv.Key + ")", Tag = kv.Key });
            language.SelectedItem = language.Items.OfType<ComboBoxItem>().FirstOrDefault(i => string.Equals((string)i.Tag, S.OcrLanguage ?? "", StringComparison.OrdinalIgnoreCase)) ?? language.Items[0];
            AutomationProperties.SetName(language, "Text recognition language");
            language.SelectionChanged += (s, e) => { S.OcrLanguage = (string)((ComboBoxItem)language.SelectedItem).Tag; _app.SaveSettingsSoon(); };

            var textCard = Card("Grab text",
                Row("Pick a region and NoCap copies the text in it", "Tray menu > Grab text from a region, or set a shortcut on the Hotkeys page. The editor's Smart redact uses the same recognition to find emails, IP and MAC addresses, keys and card numbers.", null),
                Check("Keep line breaks", "Off joins the text into one line, handy for pasting into a single field.", S.GrabTextKeepLineBreaks, v => S.GrabTextKeepLineBreaks = v),
                Row("Language", "Add more in Windows Settings > Time & language > Language (Optical character recognition).", language));

            return Page("Library and text", "Your captures, searchable by name, app, window title, tags and the text in them.", libraryCard, textCard);
        }
    }
}
