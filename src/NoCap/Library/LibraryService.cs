using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NoCap.Capture;

namespace NoCap.Library
{
    /// <summary>
    /// The app's one library: the index and thumbnail cache in %LOCALAPPDATA%\NoCap\library, loaded on first use.
    /// The capture pipeline and the editor report saved files here; nothing runs in the background unless the
    /// library window is open.
    /// </summary>
    internal static class LibraryService
    {
        private static readonly object Gate = new object();
        private static LibraryIndex _index;
        private static ThumbnailCache _thumbs;

        public static string Folder => Path.Combine(AppPaths.LocalDirectory, "library");

        /// <summary>Opens a .nocap project for editing. The editor area sets this; without it the file opens with its default app.</summary>
        public static Func<string, bool> OpenProject { get; set; }

        public static LibraryIndex Index
        {
            get
            {
                lock (Gate)
                {
                    if (_index == null)
                    {
                        _index = new LibraryIndex(new LibraryStore(Folder));
                        if (_index.Store.LastRecovery.Length > 0) Log.Warn("Library index recovered from: " + _index.Store.LastRecovery);
                    }
                    return _index;
                }
            }
        }

        public static ThumbnailCache Thumbnails
        {
            get
            {
                lock (Gate)
                {
                    if (_thumbs == null)
                    {
                        _thumbs = new ThumbnailCache(Path.Combine(Folder, "thumbs"));
                        _thumbs.SizeFound = (item, w, h) => Index.SetSize(item, w, h);
                    }
                    return _thumbs;
                }
            }
        }

        /// <summary>
        /// A capture or editor save landed on disk. The app and window are filled in from the window under the
        /// capture (looked up now, while it's still there) when the caller didn't know them; the index is updated
        /// off the UI thread.
        /// </summary>
        public static void Record(string path, CaptureInfo info, string root, bool lookUpWindow)
        {
            if (string.IsNullOrEmpty(path) || LibraryItem.KindOf(path) == null) return;
            info = info ?? new CaptureInfo();
            try
            {
                if (lookUpWindow && string.IsNullOrWhiteSpace(info.AppName) && info.Bounds.Width > 0 && info.Bounds.Height > 0)
                {
                    int cx = info.Bounds.X + info.Bounds.Width / 2, cy = info.Bounds.Y + info.Bounds.Height / 2;
                    if (LibraryNative.WindowAt(cx, cy, out var title, out var process, out var app))
                    {
                        info.AppName = app;
                        if (string.IsNullOrWhiteSpace(info.ProcessPath)) info.ProcessPath = process;
                        if (string.IsNullOrWhiteSpace(info.WindowTitle)) info.WindowTitle = title;
                    }
                }
            }
            catch (Exception ex) { Log.Warn("Capture app lookup: " + ex.Message); }
            Task.Run(() =>
            {
                try { Index.Record(path, info, root); }
                catch (Exception ex) { Log.Warn("Library couldn't record " + path + ": " + ex.Message); }
            });
        }

        /// <summary>
        /// Marks or unmarks captures as favourites from outside the library window (the editor's recent strip). A file the
        /// index hasn't seen yet is added first, so the star sticks even before the library has ever been opened.
        /// </summary>
        public static void SetFavourite(IEnumerable<string> paths, bool favourite, string root)
        {
            var index = Index;
            foreach (var p in paths ?? new string[0])
            {
                if (string.IsNullOrEmpty(p) || !File.Exists(p)) continue;
                var item = index.Find(p) ?? index.Record(p, null, root);
                index.SetFavourite(item, favourite);
            }
        }

        /// <summary>The favourite captures among <paramref name="paths"/> (loads the index on first use, so call it off the UI thread).</summary>
        public static HashSet<string> Favourites(IEnumerable<string> paths)
        {
            var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var index = Index;
            foreach (var p in paths ?? new string[0])
                if (index.Find(p)?.Favourite == true) result.Add(p);
            return result;
        }

        public static void Flush()
        {
            LibraryIndex index;
            lock (Gate) index = _index;
            try { index?.Flush(); } catch (Exception ex) { Log.Error("Library index save failed", ex); }
        }

        /// <summary>Forgets the index and thumbnails (tags and favourites go too). The next open rebuilds it from the folder.</summary>
        public static void Reset()
        {
            lock (Gate)
            {
                _thumbs?.Dispose();
                _thumbs = null;
                _index = null;
                try { if (Directory.Exists(Folder)) Directory.Delete(Folder, true); }
                catch (Exception ex) { Log.Warn("Library reset incomplete: " + ex.Message); }
            }
        }

        /// <summary>Loads an image for the editor: one pixel per DIP (96 DPI) and 32-bit, like a fresh capture.</summary>
        public static BitmapSource LoadForEditor(string path)
        {
            BitmapFrame frame;
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                frame = BitmapFrame.Create(fs, BitmapCreateOptions.IgnoreColorProfile | BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            var conv = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
            int w = conv.PixelWidth, h = conv.PixelHeight, stride = w * 4;
            var px = new byte[stride * h];
            conv.CopyPixels(px, stride, 0);
            var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, px, stride);
            bmp.Freeze();
            return bmp;
        }
    }
}
