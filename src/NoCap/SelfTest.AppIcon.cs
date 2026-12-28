using System;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Windows;
using System.Windows.Media.Imaging;
using NoCap.Ui;

namespace NoCap
{
    // v0.1.9: three app icons to choose from in Settings > General; A (the viewfinder) is the default and the EXE's icon.
    internal static partial class SelfTest
    {
        private static void TestAppIcons()
        {
            Check(new AppSettings().AppIcon == "A" && AppIcons.Normalize(null) == "A" && AppIcons.Normalize("x") == "A" && AppIcons.Normalize("C") == "C", "the viewfinder (A) is the default app icon, and an unknown choice falls back to it");

            // the choice survives a save and load
            var ser = new DataContractSerializer(typeof(AppSettings));
            var saved = new AppSettings { AppIcon = "C" };
            AppSettings loaded;
            using (var ms = new MemoryStream()) { ser.WriteObject(ms, saved); ms.Position = 0; loaded = (AppSettings)ser.ReadObject(ms); }
            Check(loaded.AppIcon == "C", "the chosen icon is kept in settings (" + loaded.AppIcon + ")");

            var pixels = AppIcons.Styles.ToDictionary(s => s, s => ReadPixels(Frame(AppIcons.UriFor(s), 32)));
            foreach (var s in AppIcons.Styles)
            {
                var ico = BitmapDecoder.Create(new Uri(AppIcons.UriFor(s)), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                var sizes = ico.Frames.Select(f => f.PixelWidth).Distinct().ToList();
                Check(new[] { 16, 20, 24, 32, 48, 256 }.All(sizes.Contains), "icon " + s + " has the tray, taskbar and large sizes (" + string.Join(", ", sizes.OrderBy(x => x)) + ")");
                Check(AppIcons.Picture(s) != null, "icon " + s + " has a large picture for Settings");
            }
            int Differ(int[] a, int[] b) { int n = 0; for (int i = 0; i < a.Length; i++) { int d = 0; for (int sh = 0; sh < 24; sh += 8) d += Math.Abs(((a[i] >> sh) & 255) - ((b[i] >> sh) & 255)); if (d > 60) n++; } return n; }
            Check(Differ(pixels["A"], pixels["B"]) > 100 && Differ(pixels["A"], pixels["C"]) > 100 && Differ(pixels["B"], pixels["C"]) > 100, "the three icons look different at 32 px");

            // switching changes open windows and tells the tray, at once
            string before = AppIcons.Style;
            AppIcons.SetStyle("A");
            var win = new Window { Width = 200, Height = 120, ShowInTaskbar = false, Icon = AppIcons.WindowIcon, WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0 };
            int told = 0;
            Action listen = () => told++;
            AppIcons.Changed += listen;
            try
            {
                win.Show(); Pump();
                var oldIcon = win.Icon;
                AppIcons.SetStyle("B");
                Pump();
                Check(AppIcons.Style == "B" && win.Icon != null && !ReferenceEquals(win.Icon, oldIcon) && ReferenceEquals(win.Icon, AppIcons.WindowIcon), "choosing B changes an open window's icon at once");
                Check(told == 1, "and tells the notification area to change its icon (" + told + ")");
                using (var tray = AppIcons.TrayIcon(16)) Check(tray != null && tray.Width == 16, "the notification area gets icon B at 16 px");
                AppIcons.SetStyle("B");
                Check(told == 1, "choosing the same icon again changes nothing");
                AppIcons.SetStyle("C");
                Check(ReferenceEquals(win.Icon, AppIcons.WindowIcon) && told == 2, "choosing C changes it again");
                var editorish = new Window { Icon = AppIcons.EditorIcon, ShowInTaskbar = false, Left = -20000, Width = 100, Height = 100 };
                editorish.Show(); Pump();
                AppIcons.SetStyle("A");
                Check(ReferenceEquals(editorish.Icon, AppIcons.EditorIcon), "the editor keeps its own icon whichever app icon is chosen");
                editorish.Close();
            }
            finally
            {
                AppIcons.Changed -= listen;
                win.Close();
                AppIcons.SetStyle(before);
            }
        }
    }
}
