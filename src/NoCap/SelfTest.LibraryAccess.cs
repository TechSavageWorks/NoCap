using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using NoCap.Editor;
using NoCap.Library;
using NoCap.Ui;

namespace NoCap
{
    // v0.1.11: the library from the app itself: a Library button on the editor toolbar, Open library on the tray's
    // bottom group (checked with the tray order in SelfTest.Shortcuts), its own icon and taskbar identity, --library.
    internal static partial class SelfTest
    {
        private static void TestLibraryAccess(AppSettings settings)
        {
            // its own icon, drawn like the editor's
            var ico = BitmapDecoder.Create(new Uri(AppIcons.LibraryIconUri), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            var sizes = ico.Frames.Select(f => f.PixelWidth).Distinct().OrderBy(x => x).ToList();
            Check(new[] { 16, 24, 32, 48, 64, 128, 256 }.All(sizes.Contains), "the library icon has every size (" + string.Join(", ", sizes) + ")");
            Check(AppIcons.LibraryIcon != null && !ReferenceEquals(AppIcons.LibraryIcon, AppIcons.WindowIcon) && !ReferenceEquals(AppIcons.LibraryIcon, AppIcons.EditorIcon), "the library has its own icon, apart from NoCap's and the editor's");
            var lib = ReadPixels(Frame(AppIcons.LibraryIconUri, 32));
            var ed = ReadPixels(Frame(AppIcons.EditorIconUri, 32));
            Check(lib[1 * 32 + 16] == ed[1 * 32 + 16] && lib.Zip(ed, (a, b) => a != b).Count(x => x) > 32 * 32 / 8, "same tile as the editor icon, different picture on it");
            Check(AppIcons.LibraryTrayIcon(16) != null, "the tray's Open library item gets the library icon");
            string file = AppIcons.LibraryIconFile();
            Check(file != null && File.Exists(file) && file.EndsWith("NoCapLibrary.ico", StringComparison.OrdinalIgnoreCase), "Windows gets a library icon file to show (" + file + ")");
            Check(NoCapApp.LibraryArgument == "--library" && EditorIdentity.LibraryAppId == "TechSavage1989.NoCap.Library", "NoCap.exe --library opens the library (the installer's NoCap Library shortcut)");

            // the editor toolbar's Library button
            var info = ToolbarLayout.Find("library");
            Check(info != null && info.Icon == EditorIcons.Library && ToolbarLayout.DefaultRight.Contains("library"), "the editor toolbar has a Library button with its own icon in the built-in layout");
            var oldHook = EditorWindow.OpenLibrary;
            int opened = 0;
            EditorWindow.OpenLibrary = () => opened++;
            var editorSettings = settings.Clone();
            editorSettings.EditorShowRecent = true;
            var editor = new EditorWindow(SampleImage(300, 200), null, "Library button", editorSettings, null) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, Width = 1900, Height = 600, ShowActivated = false };
            try
            {
                editor.Show();
                for (int i = 0; i < 6; i++) Pump();
                var b = editor.ToolbarItem("library") as Button;
                Check(b != null && b.IsVisible, "the Library button shows on the toolbar");
                if (b != null) { editor.InvokeFromMore(b); Pump(); }
                Check(opened == 1, "pressing it opens the library");

                editor.Width = editor.MinWidth;
                editor.SetRecentHeight(EditorWindow.MinRecentHeight, save: false);
                Pump();
                editor.UpdateLayout();
                var recent = editor.RecentLibraryButton;
                Check(recent.Content is Viewbox icon && b?.Content is Viewbox toolbarIcon
                    && icon.Width == toolbarIcon.Width && icon.Height == toolbarIcon.Height
                    && icon.Child is System.Windows.Shapes.Path glyph && toolbarIcon.Child is System.Windows.Shapes.Path toolbarGlyph
                    && glyph.Data.ToString() == toolbarGlyph.Data.ToString(),
                    "Recent uses the same Library icon and size as the toolbar");
                Check((string)recent.ToolTip == "Open Library" && System.Windows.Automation.AutomationProperties.GetName(recent) == "Open Library",
                    "the Recent Library icon has a tooltip and an accessible name");
                var scroller = editor.RecentScroller;
                var corner = recent.TranslatePoint(new Point(recent.ActualWidth, 0), scroller);
                Check(recent.IsVisible && recent.IsEnabled && recent.Focusable && recent.ActualWidth >= recent.DesiredSize.Width - 1
                    && corner.X <= 0 && corner.Y >= -1 && corner.Y + recent.ActualHeight <= scroller.ActualHeight + 1,
                    "Open Library fits beside the recent thumbnails at minimum editor width and strip height");
                recent.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, recent));
                Check(opened == 2, "the Recent button opens the same library once");
            }
            finally { EditorWindow.OpenLibrary = oldHook; editor.DiscardAndClose(); Pump(); }

            // the Settings window's sidebar: Open Library just under Open NoCap Editor
            if (Application.Current is NoCapApp app)
            {
                var sw = new SettingsWindow(app) { Width = 960, Height = 760, WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, ShowActivated = false };
                try
                {
                    sw.Show();
                    for (int i = 0; i < 5; i++) Pump();
                    sw.UpdateLayout();
                    var lb = sw.LibraryButton as FrameworkElement; var eb = sw.EditorButton as FrameworkElement;
                    bool shown = lb != null && eb != null && lb.IsVisible;
                    double edTop = shown ? eb.TranslatePoint(new Point(0, 0), sw).Y : 0, libTop = shown ? lb.TranslatePoint(new Point(0, 0), sw).Y : 0;
                    Check(shown && libTop >= edTop + eb.ActualHeight - 1 && libTop <= edTop + eb.ActualHeight + 12 && Math.Abs(lb.TranslatePoint(new Point(0, 0), sw).X - eb.TranslatePoint(new Point(0, 0), sw).X) < 1,
                        "Settings has Open Library just under Open NoCap Editor (editor at " + Math.Round(edTop) + ", library at " + Math.Round(libTop) + ")");
                    Check(System.Windows.Automation.AutomationProperties.GetName(lb) == "Open Library" && ((lb as ContentControl)?.Content as Panel)?.Children.OfType<Image>().FirstOrDefault()?.Source == AppIcons.LibraryIcon,
                        "it has the library's own icon and says Open Library");
                    var before = LibraryWindow.Instance;
                    if (lb is System.Windows.Controls.Primitives.ButtonBase bb) bb.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, bb));
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    while (clock.ElapsedMilliseconds < 5000 && LibraryWindow.Instance == null) { Pump(); System.Threading.Thread.Sleep(20); }
                    var shownLib = LibraryWindow.Instance;
                    Check(shownLib != null && shownLib.IsVisible, "pressing it opens the library");
                    if (shownLib != null && !ReferenceEquals(shownLib, before)) { shownLib.Close(); Pump(); }
                }
                finally { sw.Close(); Pump(); }
            }
            else Skip("Settings sidebar Open Library: no app");

            // the Library window's own icon and taskbar group
            string work = WorkDir("library-access");
            var s = settings.Clone();
            s.LibraryReadText = false;
            var thumbs = new ThumbnailCache(Path.Combine(work, "thumbs"));
            var w = new LibraryWindow(s, null, new LibraryIndex(new LibraryStore(Path.Combine(work, "store"))), thumbs, () => work, false)
            {
                WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, ShowActivated = false,
            };
            try
            {
                w.Show();
                Wait(w.Ready);
                Pump();
                Check(ReferenceEquals(w.Icon, AppIcons.LibraryIcon), "the Library window shows the library icon");
                var hwnd = new WindowInteropHelper(w).Handle;
                Check(EditorIdentity.Read(hwnd) == EditorIdentity.LibraryAppId, "it has its own taskbar identity (" + EditorIdentity.Read(hwnd) + ")");
                Check((EditorIdentity.ReadRelaunchIcon(hwnd) ?? "").IndexOf("NoCapLibrary.ico", StringComparison.OrdinalIgnoreCase) >= 0, "so a pinned or grouped library shows the library icon");
                Check((EditorIdentity.Read(hwnd, 2) ?? "").EndsWith("--library", StringComparison.Ordinal), "and a pinned library starts NoCap with --library (" + EditorIdentity.Read(hwnd, 2) + ")");
            }
            finally { w.Close(); Pump(); thumbs.Dispose(); }
        }
    }
}
