using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace NoCap.Library
{
    /// <summary>
    /// Thumbnails on disk (%LOCALAPPDATA%\NoCap\library\thumbs, PNG, longest side <see cref="MaxSize"/>) keyed by
    /// path, size and write time, plus a small in-memory cache for scrolling. Requests are served newest-first by one
    /// STA worker thread (shell thumbnail providers expect STA), and a request the grid no longer needs is skipped.
    /// </summary>
    internal sealed class ThumbnailCache : IDisposable
    {
        public const int MaxSize = 320;
        private const int MemoryLimit = 600;
        private const long PixelBudget = 24L * 1024 * 1024;

        private readonly string _dir;
        private readonly object _gate = new object();
        private readonly List<PendingThumb> _queue = new List<PendingThumb>();
        private readonly Dictionary<string, BitmapSource> _memory = new Dictionary<string, BitmapSource>();
        private readonly LinkedList<string> _lru = new LinkedList<string>();
        private Thread _worker;
        private bool _disposed;
        private long _memoryBytes;
        private int _memoryGeneration;

        private sealed class PendingThumb
        {
            public LibraryItem Item;
            public Func<bool> StillWanted;
            public Action<BitmapSource> Done;
            public Dispatcher Dispatcher;
        }

        /// <summary>Called on the worker when a thumbnail reveals an image's pixel size (the index stores it).</summary>
        public Action<LibraryItem, int, int> SizeFound { get; set; }

        public ThumbnailCache(string directory) { _dir = directory; }

        public string Directory => _dir;

        public static string KeyFor(LibraryItem item)
        {
            string raw = (item.Path ?? "").ToLowerInvariant() + "|" + item.Size + "|" + item.ModifiedUtcTicks + "|" + MaxSize;
            using (var sha = SHA1.Create())
                return string.Concat(sha.ComputeHash(Encoding.UTF8.GetBytes(raw)).Select(b => b.ToString("x2")));
        }

        public string PathFor(LibraryItem item)
        {
            string key = KeyFor(item);
            return Path.Combine(_dir, key.Substring(0, 2), key + ".png");
        }

        public BitmapSource FromMemory(LibraryItem item)
        {
            string key = KeyFor(item);
            lock (_gate)
            {
                if (!_memory.TryGetValue(key, out var b)) return null;
                _lru.Remove(key); _lru.AddFirst(key);
                return b;
            }
        }

        private static long PixelBytes(BitmapSource bitmap) => (long)bitmap.PixelWidth * bitmap.PixelHeight * 4;

        private void Remember(string key, BitmapSource bitmap, int generation)
        {
            lock (_gate)
            {
                if (_disposed || generation != _memoryGeneration) return;
                if (_memory.TryGetValue(key, out var existing))
                {
                    _lru.Remove(key);
                    _memoryBytes -= PixelBytes(existing);
                }
                _memory[key] = bitmap;
                _memoryBytes += PixelBytes(bitmap);
                _lru.AddFirst(key);
                while (_memoryBytes > PixelBudget || _lru.Count > MemoryLimit)
                {
                    string oldest = _lru.Last.Value;
                    _memoryBytes -= PixelBytes(_memory[oldest]);
                    _memory.Remove(oldest);
                    _lru.RemoveLast();
                }
            }
        }

        public void ClearMemory()
        {
            lock (_gate)
            {
                _memoryGeneration++;
                _memory.Clear();
                _lru.Clear();
                _memoryBytes = 0;
            }
        }

        /// <summary>Queues a thumbnail; <paramref name="done"/> runs on the caller's dispatcher with the image (or null).</summary>
        public void Request(LibraryItem item, Func<bool> stillWanted, Action<BitmapSource> done)
        {
            var r = new PendingThumb { Item = item, StillWanted = stillWanted, Done = done, Dispatcher = Dispatcher.CurrentDispatcher };
            lock (_gate)
            {
                if (_disposed) return;
                _queue.Add(r);
                if (_worker == null)
                {
                    _worker = new Thread(Work) { IsBackground = true, Name = "NoCap thumbnails", Priority = ThreadPriority.BelowNormal };
                    _worker.SetApartmentState(ApartmentState.STA);
                    _worker.Start();
                }
                Monitor.PulseAll(_gate);
            }
        }

        private void Work()
        {
            while (true)
            {
                PendingThumb r;
                lock (_gate)
                {
                    while (_queue.Count == 0 && !_disposed) Monitor.Wait(_gate);
                    if (_disposed) return;
                    r = _queue[_queue.Count - 1]; // newest first: what's on screen now
                    _queue.RemoveAt(_queue.Count - 1);
                }
                bool wanted;
                try { wanted = r.StillWanted == null || r.StillWanted(); } catch { wanted = false; }
                if (!wanted) continue;
                BitmapSource result = null;
                try { result = FromMemory(r.Item) ?? GetOrCreate(r.Item); }
                catch (Exception ex) { Log.Warn("Thumbnail failed for " + r.Item.Name + ": " + ex.Message); }
                try { r.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => r.Done(result))); } catch { }
            }
        }

        /// <summary>The cached thumbnail, made now if needed. Null when the file can't be previewed (a placeholder is shown instead).</summary>
        public BitmapSource GetOrCreate(LibraryItem item)
        {
            int generation;
            lock (_gate) generation = _memoryGeneration;
            string key = KeyFor(item);
            string path = PathFor(item);
            if (File.Exists(path))
            {
                try
                {
                    var cached = LoadPng(path);
                    Remember(key, cached, generation);
                    return cached;
                }
                catch (Exception ex) { Log.Warn("Cached thumbnail unreadable, making it again: " + ex.Message); }
            }
            var made = Generate(item, out int w, out int h);
            if (made == null) return null;
            if (w > 0 && h > 0) SizeFound?.Invoke(item, w, h);
            try
            {
                System.IO.Directory.CreateDirectory(Path.GetDirectoryName(path));
                string temp = path + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp";
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(made));
                using (var fs = File.Create(temp)) enc.Save(fs);
                if (File.Exists(path)) File.Delete(path);
                File.Move(temp, path);
            }
            catch (Exception ex) { Log.Warn("Thumbnail not cached: " + ex.Message); }
            Remember(key, made, generation);
            return made;
        }

        private static BitmapSource LoadPng(string path)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var b = new BitmapImage();
                b.BeginInit();
                b.CacheOption = BitmapCacheOption.OnLoad;
                b.StreamSource = fs;
                b.EndInit();
                b.Freeze();
                return b;
            }
        }

        /// <summary>Makes a thumbnail no larger than <see cref="MaxSize"/> on its longest side; reports the source's pixel size.</summary>
        public static BitmapSource Generate(LibraryItem item, out int width, out int height)
        {
            width = height = 0;
            switch (item.Kind)
            {
                case LibraryKind.Image:
                case LibraryKind.Gif:
                    using (var fs = new FileStream(item.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                        return FromStream(fs, out width, out height);
                case LibraryKind.Project:
                    var preview = ProjectPreview(item.Path, out width, out height);
                    return preview ?? Fit(LibraryNative.ShellThumbnail(item.Path, MaxSize));
                default:
                    return Fit(LibraryNative.ShellThumbnail(item.Path, MaxSize));
            }
        }

        /// <summary>Decodes only the first frame, straight at thumbnail size.</summary>
        public static BitmapSource FromStream(Stream stream, out int width, out int height)
        {
            var mem = new MemoryStream();
            stream.CopyTo(mem);
            mem.Position = 0;
            var decoder = BitmapDecoder.Create(mem, BitmapCreateOptions.IgnoreColorProfile | BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
            var frame = decoder.Frames[0];
            width = frame.PixelWidth; height = frame.PixelHeight;
            int longSide = Math.Max(width, height);
            mem.Position = 0;
            var b = new BitmapImage();
            b.BeginInit();
            b.CacheOption = BitmapCacheOption.OnLoad;
            b.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            b.StreamSource = mem;
            if (longSide > MaxSize)
            {
                if (width >= height) b.DecodePixelWidth = MaxSize;
                else b.DecodePixelHeight = MaxSize;
            }
            b.EndInit();
            b.Freeze();
            return Normalise(b);
        }

        /// <summary>96 DPI, 32-bit copy, so it draws at its pixel size and encodes the same everywhere.</summary>
        private static BitmapSource Normalise(BitmapSource src)
        {
            var conv = new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
            int w = conv.PixelWidth, h = conv.PixelHeight, stride = w * 4;
            var px = new byte[stride * h];
            conv.CopyPixels(px, stride, 0);
            var wb = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, px, stride);
            wb.Freeze();
            return wb;
        }

        private static BitmapSource Fit(BitmapSource src)
        {
            if (src == null) return null;
            int longSide = Math.Max(src.PixelWidth, src.PixelHeight);
            if (longSide <= MaxSize) return Normalise(src);
            double s = (double)MaxSize / longSide;
            var t = new TransformedBitmap(src, new ScaleTransform(s, s));
            return Normalise(t);
        }

        /// <summary>A NoCap project is a ZIP; use its flattened preview picture when it has one.</summary>
        private static BitmapSource ProjectPreview(string path, out int width, out int height)
        {
            width = height = 0;
            try
            {
                using (var zip = ZipFile.OpenRead(path))
                {
                    var pngs = zip.Entries.Where(e => e.FullName.EndsWith(".png", StringComparison.OrdinalIgnoreCase) || e.FullName.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)).ToList();
                    var best = pngs.FirstOrDefault(e => Prefer(e.Name, "preview", "thumb", "flat", "render", "composite"))
                               ?? pngs.FirstOrDefault(e => Prefer(e.Name, "image", "base", "capture", "background"))
                               ?? pngs.OrderByDescending(e => e.Length).FirstOrDefault();
                    if (best == null) return null;
                    using (var s = best.Open()) return FromStream(s, out width, out height);
                }
            }
            catch (InvalidDataException) { return null; }   // not a ZIP: let the shell try
            catch (Exception ex) { Log.Warn("Project preview unavailable: " + ex.Message); return null; }
        }

        private static bool Prefer(string name, params string[] words) => words.Any(w => name.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0);

        /// <summary>Deletes cached thumbnails that belong to no current item. Returns how many went.</summary>
        public int Prune(IEnumerable<LibraryItem> items)
        {
            if (!System.IO.Directory.Exists(_dir)) return 0;
            var keep = new HashSet<string>(items.Select(KeyFor), StringComparer.OrdinalIgnoreCase);
            int removed = 0;
            foreach (var f in System.IO.Directory.EnumerateFiles(_dir, "*.*", SearchOption.AllDirectories))
            {
                string name = Path.GetFileNameWithoutExtension(f);
                if (f.EndsWith(".png", StringComparison.OrdinalIgnoreCase) && keep.Contains(name)) continue;
                try { File.Delete(f); removed++; } catch { }
            }
            return removed;
        }

        /// <summary>The tile shown while a thumbnail loads or when there is none: a document shape with the type.</summary>
        public static BitmapSource Placeholder(LibraryKind kind, bool dark)
        {
            const int w = 160, h = 100;
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                var back = new SolidColorBrush(dark ? Color.FromRgb(0x19, 0x23, 0x34) : Color.FromRgb(0xF5, 0xF7, 0xFB));
                var line = new SolidColorBrush(dark ? Color.FromRgb(0x27, 0x33, 0x48) : Color.FromRgb(0xD4, 0xDC, 0xE8));
                var text = new SolidColorBrush(dark ? Color.FromRgb(0x99, 0xA9, 0xBF) : Color.FromRgb(0x52, 0x65, 0x7D));
                dc.DrawRectangle(back, null, new Rect(0, 0, w, h));
                dc.DrawRoundedRectangle(null, new Pen(line, 2), new Rect(w / 2 - 18, 18, 36, 44), 4, 4);
                string label = kind == LibraryKind.Project ? "NOCAP" : kind == LibraryKind.Video ? "MP4" : kind == LibraryKind.Gif ? "GIF" : "IMG";
                var ft = new FormattedText(label, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    new Typeface("Segoe UI Semibold"), 11, text, 1.0);
                dc.DrawText(ft, new Point((w - ft.Width) / 2, 70));
            }
            var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            rtb.Freeze();
            return rtb;
        }

        public void Dispose()
        {
            lock (_gate) { _disposed = true; _queue.Clear(); Monitor.PulseAll(_gate); }
            ClearMemory();
        }
    }
}
