using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;

namespace NoCap.Recording
{
    /// <summary>
    /// The frames of a GIF recording, kept as deflated BGRA files in a temporary folder under %LOCALAPPDATA%\NoCap\recording
    /// so a long recording doesn't fill memory. The review window replays and re-encodes from here; the folder is deleted
    /// when the window closes (leftovers older than a day are cleaned up at the next GIF recording).
    /// </summary>
    internal sealed class GifFrameStore : IDisposable
    {
        private readonly List<long> _times = new List<long>();
        private readonly object _gate = new object();

        public string Folder { get; }
        public int Width { get; }
        public int Height { get; }
        public long EndTime { get; set; }
        /// <summary>The rate the frames were recorded at (0 when unknown).</summary>
        public int Fps { get; set; }
        public bool PreserveTransparency { get; set; }
        public long BytesOnDisk { get; private set; }
        public int Count { get { lock (_gate) return _times.Count; } }
        public IList<long> Times { get { lock (_gate) return _times.ToArray(); } }

        public static string Root => Path.Combine(AppPaths.LocalDirectory, "recording");

        public GifFrameStore(int width, int height, string folder = null)
        {
            Width = width; Height = height;
            Folder = folder ?? Path.Combine(Root, DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(Folder);
        }

        /// <summary>Removes frame folders left behind by a crash.</summary>
        public static void CleanupStale()
        {
            try
            {
                if (!Directory.Exists(Root)) return;
                foreach (var d in Directory.GetDirectories(Root))
                    if (Directory.GetLastWriteTimeUtc(d) < DateTime.UtcNow.AddDays(-1)) try { Directory.Delete(d, true); } catch { }
            }
            catch (Exception ex) { Log.Warn("Recording cleanup: " + ex.Message); }
        }

        private string FramePath(int i) => Path.Combine(Folder, i.ToString("D6") + ".bgra");

        public void Add(byte[] bgra, long time)
        {
            int index;
            lock (_gate) index = _times.Count;
            string path = FramePath(index);
            using (var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
            using (var z = new DeflateStream(fs, CompressionLevel.Fastest))
                z.Write(bgra, 0, Width * Height * 4);
            BytesOnDisk += new FileInfo(path).Length;
            lock (_gate) _times.Add(time);
        }

        public byte[] Read(int index)
        {
            var data = new byte[Width * Height * 4];
            using (var fs = new FileStream(FramePath(index), FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16))
            using (var z = new DeflateStream(fs, CompressionMode.Decompress))
            {
                int read = 0;
                while (read < data.Length)
                {
                    int n = z.Read(data, read, data.Length - read);
                    if (n <= 0) throw new InvalidDataException("A recorded frame is incomplete.");
                    read += n;
                }
            }
            return data;
        }

        public uint[] ReadPixels(int index) => ToPixels(Read(index));

        public static uint[] ToPixels(byte[] bgra)
        {
            var p = new uint[bgra.Length / 4];
            Buffer.BlockCopy(bgra, 0, p, 0, p.Length * 4);
            return p;
        }

        /// <summary>Index of the frame showing at <paramref name="time"/>.</summary>
        public int IndexAt(long time)
        {
            lock (_gate)
            {
                if (_times.Count == 0) return -1;
                int i = _times.BinarySearch(time);
                if (i < 0) i = ~i - 1;
                return Math.Max(0, Math.Min(_times.Count - 1, i));
            }
        }

        public void Delete()
        {
            try { if (Directory.Exists(Folder)) Directory.Delete(Folder, true); }
            catch (Exception ex) { Log.Warn("Couldn't remove recording frames: " + ex.Message); }
        }

        public void Dispose() => Delete();
    }
}
