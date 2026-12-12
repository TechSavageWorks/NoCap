using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NoCap.Ui
{
    internal static class AppIcons
    {
        /// <summary>Icon A, the viewfinder on a navy tile: the EXE's, installer's and shortcuts' icon, and the default.</summary>
        public const string AppIconUri = "pack://application:,,,/NoCap;component/Assets/NoCap.ico";
        /// <summary>The app icons to choose from in Settings > General (A is the default).</summary>
        public static readonly string[] Styles = { "A", "B", "C" };
        public const string EditorIconUri = "pack://application:,,,/NoCap;component/Assets/NoCapEditor.ico";
        public const string EditorIconFileName = "NoCapEditor.ico";
        public const string LibraryIconUri = "pack://application:,,,/NoCap;component/Assets/NoCapLibrary.ico";
        public const string LibraryIconFileName = "NoCapLibrary.ico";

        private const string CaptureWidgetIconUri = "pack://application:,,,/NoCap;component/Assets/NoCapCaptureWidget.ico";
        private static ImageSource _icon, _editorIcon, _libraryIcon, _captureWidgetIcon;

        public static ImageSource CaptureWidgetIcon => _captureWidgetIcon ?? (_captureWidgetIcon = Load(CaptureWidgetIconUri));

        public static System.Drawing.Icon CaptureWidgetTrayIcon(int size) => SmallIcon(CaptureWidgetIconUri, size);
        private static string _style = "A";

        public static string Normalize(string style) => style == "B" || style == "C" ? style : "A";
        public static string UriFor(string style) => Normalize(style) == "A" ? AppIconUri : "pack://application:,,,/NoCap;component/Assets/NoCap-" + Normalize(style) + ".ico";
        public static string PngUriFor(string style) => "pack://application:,,,/NoCap;component/Assets/NoCap" + (Normalize(style) == "A" ? "" : "-" + Normalize(style)) + ".png";

        /// <summary>The chosen app icon (A, B or C).</summary>
        public static string Style => _style;

        /// <summary>Raised on the UI thread after the app icon changes, so the tray and other places can follow.</summary>
        public static event Action Changed;

        /// <summary>NoCap's own icon, as chosen in Settings: the capture viewfinder (A), its blue tile version (B) or the window (C).</summary>
        public static ImageSource WindowIcon => _icon ?? (_icon = Load(UriFor(_style)));

        /// <summary>The large picture of an app icon, for Settings and the About page.</summary>
        public static ImageSource Picture(string style) => Load(PngUriFor(style)) ?? WindowIcon;

        /// <summary>Switches the app icon; open NoCap windows showing the old one change at once.</summary>
        public static void SetStyle(string style)
        {
            style = Normalize(style);
            if (style == _style && _icon != null) return;
            var old = _icon;
            _style = style;
            _icon = null;
            var now = WindowIcon;
            try
            {
                if (Application.Current != null && old != null)
                    foreach (Window w in Application.Current.Windows)
                        if (ReferenceEquals(w.Icon, old)) w.Icon = now;
            }
            catch (Exception ex) { Log.Warn("Couldn't update a window's icon: " + ex.Message); }
            try { Changed?.Invoke(); } catch (Exception ex) { Log.Warn("Icon change listener failed: " + ex.Message); }
        }

        /// <summary>The chosen app icon as a WinForms icon of the given size (notification area), or null.</summary>
        public static System.Drawing.Icon TrayIcon(int size)
        {
            try
            {
                var stream = Application.GetResourceStream(new Uri(UriFor(_style)))?.Stream;
                if (stream != null) using (stream) return new System.Drawing.Icon(stream, size, size);
            }
            catch (Exception ex) { Log.Warn("Tray icon unavailable: " + ex.Message); }
            return null;
        }

        /// <summary>The NoCap Editor's icon: the same tile with a picture and a pencil.</summary>
        public static ImageSource EditorIcon => _editorIcon ?? (_editorIcon = Load(EditorIconUri));

        private static ImageSource Load(string uri)
        {
            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.UriSource = new Uri(uri);
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.EndInit();
                bmp.Freeze();
                return bmp;
            }
            catch (Exception ex) { Log.Warn("Icon unavailable (" + uri + "): " + ex.Message); return null; }
        }

        /// <summary>The NoCap Library's icon: the same tile with a grid of four thumbnails.</summary>
        public static ImageSource LibraryIcon => _libraryIcon ?? (_libraryIcon = Load(LibraryIconUri));

        /// <summary>The editor icon as a WinForms icon of the given size (tray menu), or null.</summary>
        public static System.Drawing.Icon EditorTrayIcon(int size) => SmallIcon(EditorIconUri, size);

        /// <summary>The library icon as a WinForms icon of the given size (tray menu), or null.</summary>
        public static System.Drawing.Icon LibraryTrayIcon(int size) => SmallIcon(LibraryIconUri, size);

        private static System.Drawing.Icon SmallIcon(string uri, int size)
        {
            try
            {
                var stream = Application.GetResourceStream(new Uri(uri))?.Stream;
                if (stream != null) using (stream) return new System.Drawing.Icon(stream, size, size);
            }
            catch (Exception ex) { Log.Warn("Tray menu icon unavailable (" + uri + "): " + ex.Message); }
            return null;
        }

        /// <summary>A NoCapLibrary.ico file Windows can read for the taskbar (beside NoCap.exe, or written per user).</summary>
        public static string LibraryIconFile() => IconFile(LibraryIconUri, LibraryIconFileName);

        /// <summary>
        /// A NoCapEditor.ico file Windows can read for the Explorer menu entry and the taskbar: the installer puts one
        /// next to NoCap.exe; a portable copy writes its own into the per-user folder. Null when neither works.
        /// </summary>
        public static string EditorIconFile() => IconFile(EditorIconUri, EditorIconFileName);

        private static string IconFile(string uri, string fileName)
        {
            try
            {
                string beside = System.IO.Path.Combine(AppPaths.ExecutableDirectory, fileName);
                if (System.IO.File.Exists(beside)) return beside;
                byte[] bytes;
                var stream = Application.GetResourceStream(new Uri(uri))?.Stream;
                if (stream == null) return null;
                using (stream) using (var ms = new System.IO.MemoryStream()) { stream.CopyTo(ms); bytes = ms.ToArray(); }
                string local = System.IO.Path.Combine(AppPaths.LocalDirectory, fileName);
                bool same = System.IO.File.Exists(local) && new System.IO.FileInfo(local).Length == bytes.Length;
                if (!same)
                {
                    System.IO.Directory.CreateDirectory(AppPaths.LocalDirectory);
                    string tmp = local + ".tmp";
                    System.IO.File.WriteAllBytes(tmp, bytes);
                    if (System.IO.File.Exists(local)) System.IO.File.Delete(local);
                    System.IO.File.Move(tmp, local);
                }
                return local;
            }
            catch (Exception ex) { Log.Warn(fileName + " unavailable: " + ex.Message); return null; }
        }
    }

    /// <summary>Clipboard writes retry because another app may briefly hold the clipboard open.</summary>
    internal static class ClipboardHelper
    {
        public static bool TrySetText(string text) => TextClipboard.Write(text ?? "");
        public static Task<bool> TrySetTextAsync(string text, byte[] richText = null)
        {
            var result = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var worker = new Thread(() =>
            {
                try { result.SetResult(TextClipboard.Write(text ?? "", richText)); }
                catch (Exception ex) { Log.Warn("Clipboard text copy failed: " + ex.Message); result.SetResult(false); }
            }) { IsBackground = true, Name = "NoCap text clipboard" };
            worker.SetApartmentState(ApartmentState.STA);
            worker.Start();
            return result.Task;
        }

        public static bool TrySetImage(BitmapSource image)
        {
            // Flush the formats to Windows before the STA worker exits. Never report
            // success just because a temporary owner accepted a bitmap handle.
            try
            {
                var data = new DataObject();
                Library.CaptureFiles.AddPicture(data, image);
                if (Retry(() => Clipboard.SetDataObject(data, true)) && Clipboard.ContainsImage() &&
                    Clipboard.ContainsData("PNG")) return true;
            }
            catch (Exception ex)
            {
                Log.Warn("Preparing the clipboard image failed: " + ex.Message);
            }
            return Retry(() => Clipboard.SetImage(image)) && Clipboard.ContainsImage();
        }

        private static bool Retry(Action action)
        {
            // WPF already retries the clipboard for about a second inside each call, so two tries is the most the
            // UI thread can wait. Eight tries froze the editor for ten seconds when another app held the clipboard.
            for (int i = 0; i < 2; i++)
            {
                try { action(); return true; }
                catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException || ex is System.Runtime.InteropServices.ExternalException)
                {
                    if (i == 0) Thread.Sleep(100);
                }
            }
            Log.Warn("Clipboard stayed busy after retries");
            return false;
        }
    }

    internal static class WindowPlacementHelper
    {
        /// <summary>Restores a saved size and position, clamped so the window is always on a visible monitor.</summary>
        public static bool Restore(Window w, AppSettings settings, string name)
        {
            var p = settings.GetWindow(name);
            if (p == null || p.Width < 200 || p.Height < 150) return false;
            var work = SystemParameters.VirtualScreenWidth > 0
                ? new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight)
                : SystemParameters.WorkArea;
            var bounds = new Rect(p.Left, p.Top, p.Width, p.Height);
            bool visible = false;
            foreach (var screen in System.Windows.Forms.Screen.AllScreens)
            {
                var wa = screen.WorkingArea;
                var r = new Rect(wa.X, wa.Y, wa.Width, wa.Height);
                r.Intersect(new Rect(bounds.Left * Dpi.Scale, bounds.Top * Dpi.Scale, 200, 60));
                if (!r.IsEmpty && r.Width > 60) { visible = true; break; }
            }
            w.Width = Math.Min(p.Width, work.Width);
            w.Height = Math.Min(p.Height, work.Height);
            if (visible)
            {
                w.WindowStartupLocation = WindowStartupLocation.Manual;
                w.Left = p.Left; w.Top = p.Top;
            }
            if (p.Maximized) w.WindowState = WindowState.Maximized;
            return true;
        }

        public static void Save(Window w, AppSettings settings, string name)
        {
            var r = w.WindowState == WindowState.Normal ? new Rect(w.Left, w.Top, w.ActualWidth, w.ActualHeight) : w.RestoreBounds;
            if (r.IsEmpty || double.IsNaN(r.Left)) return;
            settings.SetWindow(new WindowPlacement { Name = name, Left = r.Left, Top = r.Top, Width = r.Width, Height = r.Height, Maximized = w.WindowState == WindowState.Maximized });
        }
    }

    internal static class Dpi
    {
        /// <summary>Primary-monitor scale (device pixels per DIP). Used where no visual is available yet.</summary>
        public static double Scale
        {
            get
            {
                using (var g = System.Drawing.Graphics.FromHwnd(IntPtr.Zero)) return g.DpiX / 96.0;
            }
        }

        public static double For(Visual v)
        {
            try { return VisualTreeHelper.GetDpi(v).DpiScaleX; } catch { return Scale; }
        }
    }
}
