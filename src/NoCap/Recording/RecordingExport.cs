using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace NoCap.Recording
{
    /// <summary>
    /// Saving edited recordings: MP4 re-encoded through the source reader and sink writer with the trim plan applied,
    /// MP4 exported as GIF, and GIF encoded from the kept frames. Every method writes a temporary file next to the
    /// destination and moves it into place only when complete. Run these on a background (MTA) thread.
    /// </summary>
    internal static class RecordingExport
    {
        public static void TrimMp4(string source, string dest, TrimPlan plan, int bitrate, IProgress<double> progress, CancellationToken ct)
        {
            string temp = TempBeside(dest, ".mp4");
            try
            {
                using (var reader = new Mp4Reader(source))
                {
                    if (!reader.HasVideo) throw new InvalidDataException("The recording has no video.");
                    int w = reader.Width & ~1, h = reader.Height & ~1;
                    int fps = Math.Max(1, (int)Math.Round(reader.Fps));
                    var writer = new Mp4Writer(temp, w, h, fps, bitrate, reader.HasAudio);
                    try
                    {
                        long lastVideo = -1;
                        bool any = false;
                        long frameLength = 10_000_000L / fps;
                        DecodedSample s;
                        while ((s = reader.ReadNext()) != null)
                        {
                            ct.ThrowIfCancellationRequested();
                            if (plan.Duration > 0) progress?.Report(Math.Min(1, (double)s.Time / plan.Duration));
                            if (s.Kind == MediaSampleKind.Video)
                            {
                                long a = s.Time, b = s.Time + (s.Duration > 0 ? s.Duration : frameLength);
                                byte[] frame = reader.Width == w && reader.Height == h ? s.Bgra : Crop(s.Bgra, reader.Width, w, h);
                                foreach (var k in plan.Kept)
                                {
                                    long s0 = Math.Max(a, k.Start), e0 = Math.Min(b, k.End);
                                    if (e0 <= s0) continue;
                                    long t = plan.Map(s0);
                                    if (t <= lastVideo) continue;
                                    writer.WriteVideo(frame, t, e0 - s0);
                                    lastVideo = t;
                                    any = true;
                                }
                            }
                            else if (s.Kind == MediaSampleKind.Audio && writer.HasAudio)
                            {
                                foreach (var piece in plan.SplitAudio(s.Time, s.AudioFrames, Mp4Writer.AudioRate))
                                {
                                    var pcm = new short[piece.Item2 * 2];
                                    Array.Copy(s.Pcm, piece.Item1 * 2, pcm, 0, pcm.Length);
                                    writer.WriteAudio(pcm, piece.Item2, piece.Item3, piece.Item2 * 10_000_000L / Mp4Writer.AudioRate);
                                }
                            }
                        }
                        if (!any) throw new InvalidOperationException("Nothing is left to save: every part of the recording was cut.");
                        writer.Finish();
                    }
                    finally { writer.Dispose(); }
                }
                MoveInto(temp, dest);
                progress?.Report(1);
            }
            catch { TryDelete(temp); throw; }
        }

        public static void Mp4ToGif(string source, string dest, TrimPlan plan, GifOutput output, IProgress<double> progress, CancellationToken ct)
        {
            string temp = TempBeside(dest, ".gif");
            try
            {
                using (var reader = new Mp4Reader(source, decodeVideo: true, decodeAudio: false))
                {
                    GifSize(reader.Width, reader.Height, output.MaxWidth, out int gw, out int gh);
                    long step = 10_000_000L / Math.Max(1, output.Fps);
                    using (var fs = File.Create(temp))
                    {
                        var gif = new GifEncoder(fs, gw, gh, output.EncoderOptions());
                        long frameLength = 10_000_000L / Math.Max(1, (int)Math.Round(reader.Fps));
                        DecodedSample s;
                        while ((s = reader.ReadNext()) != null)
                        {
                            ct.ThrowIfCancellationRequested();
                            if (s.Kind != MediaSampleKind.Video) continue;
                            if (plan.Duration > 0) progress?.Report(Math.Min(1, (double)s.Time / plan.Duration));
                            long a = s.Time, b = s.Time + (s.Duration > 0 ? s.Duration : frameLength);
                            uint[] pixels = null;
                            foreach (var k in plan.Kept)
                            {
                                long s0 = Math.Max(a, k.Start), e0 = Math.Min(b, k.End);
                                if (e0 <= s0) continue;
                                long o0 = plan.Map(s0), o1 = o0 + (e0 - s0);
                                long ticks = CeilDiv(o1, step) - CeilDiv(o0, step); // output ticks inside [o0, o1)
                                if (ticks <= 0) continue;
                                if (pixels == null) pixels = GifFrameStore.ToPixels(Scale(s.Bgra, reader.Width, reader.Height, gw, gh));
                                gif.AddFrame(pixels, ticks * step / 10_000.0);
                            }
                        }
                        try { gif.Finish(); }
                        catch (InvalidOperationException) { throw new InvalidOperationException("Nothing is left to save: every part of the recording was cut."); }
                    }
                }
                MoveInto(temp, dest);
                progress?.Report(1);
            }
            catch { TryDelete(temp); throw; }
        }

        public static void StoreToGif(GifFrameStore store, string dest, TrimPlan plan, GifOutput output, IProgress<double> progress, CancellationToken ct)
        {
            string temp = TempBeside(dest, ".gif");
            try
            {
                var frames = ResampleFrames(plan.MapFrames(store.Times, store.EndTime), output.Fps, store.Fps);
                if (frames.Count == 0) throw new InvalidOperationException("Nothing is left to save: every part of the recording was cut.");
                using (var fs = File.Create(temp))
                    EncodeGifFrames(store, fs, frames, output, progress, ct);
                ct.ThrowIfCancellationRequested();
                if (File.Exists(dest)) File.Replace(temp, dest, null, true);
                else File.Move(temp, dest);
            }
            catch { TryDelete(temp); throw; }
        }

        internal static void EncodeGifFrames(GifFrameStore store, Stream stream, IList<KeyValuePair<int, long>> frames,
            GifOutput output, IProgress<double> progress, CancellationToken ct)
        {
            GifSize(store.Width, store.Height, output.MaxWidth, out int width, out int height);
            var options = output.EncoderOptions();
            options.PreserveTransparency = store.PreserveTransparency;
            var gif = new GifEncoder(stream, width, height, options);
            for (int i = 0; i < frames.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var source = store.Read(frames[i].Key);
                byte[] scaled = Scale(source, store.Width, store.Height, width, height, store.PreserveTransparency);
                gif.AddFrame(GifFrameStore.ToPixels(scaled), frames[i].Value / 10_000.0);
                progress?.Report((i + 1.0) / frames.Count);
            }
            gif.Finish();
        }

        /// <summary>
        /// Frames (index, length in ticks) at no more than <paramref name="fps"/>: the frame showing at each output tick,
        /// held until the next one. Below the recorded rate this drops frames; at or above it the frames are kept as they are.
        /// </summary>
        public static List<KeyValuePair<int, long>> ResampleFrames(IList<KeyValuePair<int, long>> frames, int fps, int recordedFps)
        {
            var result = new List<KeyValuePair<int, long>>();
            if (fps <= 0 || (recordedFps > 0 && fps >= recordedFps)) { result.AddRange(frames); return result; }
            long step = 10_000_000L / fps, t = 0;
            foreach (var f in frames)
            {
                long t0 = t, t1 = t + f.Value;
                t = t1;
                long ticks = CeilDiv(t1, step) - CeilDiv(t0, step); // output ticks inside [t0, t1)
                if (ticks <= 0) continue;
                long length = ticks * step;
                if (result.Count > 0 && result[result.Count - 1].Key == f.Key)
                    result[result.Count - 1] = new KeyValuePair<int, long>(f.Key, result[result.Count - 1].Value + length);
                else result.Add(new KeyValuePair<int, long>(f.Key, length));
            }
            return result;
        }

        private static long CeilDiv(long a, long b) => a <= 0 ? -((-a) / b) : (a + b - 1) / b;

        /// <summary>GIF size within <paramref name="maxWidth"/> (0 = no limit), keeping the aspect ratio.</summary>
        public static void GifSize(int w, int h, int maxWidth, out int gw, out int gh)
        {
            if (maxWidth > 0 && w > maxWidth)
            {
                gw = maxWidth;
                gh = Math.Max(1, (int)Math.Round(h * (double)maxWidth / w));
            }
            else { gw = w; gh = h; }
        }

        /// <summary>Area-average downscale (plain copy when the size is the same).</summary>
        public static byte[] Scale(byte[] src, int w, int h, int nw, int nh, bool alpha = false)
        {
            if (nw == w && nh == h) return src;
            var dst = new byte[nw * nh * 4];
            for (int y = 0; y < nh; y++)
            {
                int sy0 = (int)((long)y * h / nh), sy1 = Math.Max(sy0 + 1, (int)((long)(y + 1) * h / nh));
                for (int x = 0; x < nw; x++)
                {
                    int sx0 = (int)((long)x * w / nw), sx1 = Math.Max(sx0 + 1, (int)((long)(x + 1) * w / nw));
                    long b = 0, g = 0, r = 0, a = 0;
                    int n = 0;
                    for (int sy = sy0; sy < sy1 && sy < h; sy++)
                    {
                        int row = sy * w * 4;
                        for (int sx = sx0; sx < sx1 && sx < w; sx++)
                        {
                            int i = row + sx * 4;
                            int weight = alpha ? src[i + 3] : 1;
                            b += src[i] * weight; g += src[i + 1] * weight; r += src[i + 2] * weight; a += weight; n++;
                        }
                    }
                    int d = (y * nw + x) * 4;
                    long divisor = Math.Max(1, a);
                    dst[d] = (byte)(b / divisor); dst[d + 1] = (byte)(g / divisor); dst[d + 2] = (byte)(r / divisor);
                    dst[d + 3] = alpha ? (byte)(a / n) : (byte)255;
                }
            }
            return dst;
        }

        private static byte[] Crop(byte[] src, int srcWidth, int w, int h)
        {
            var dst = new byte[w * h * 4];
            for (int y = 0; y < h; y++) Buffer.BlockCopy(src, y * srcWidth * 4, dst, y * w * 4, w * 4);
            return dst;
        }

        private static string TempBeside(string dest, string ext)
        {
            string dir = Path.GetDirectoryName(Path.GetFullPath(dest));
            Directory.CreateDirectory(dir);
            // Media Foundation picks the container from the extension, so it must stay last
            return Path.Combine(dir, "." + Path.GetFileNameWithoutExtension(dest) + "." + Guid.NewGuid().ToString("N").Substring(0, 6) + ".partial" + ext);
        }

        public static void MoveInto(string temp, string dest)
        {
            if (File.Exists(dest)) File.Delete(dest);
            File.Move(temp, dest);
        }

        public static void TryDelete(string path)
        {
            try { if (path != null && File.Exists(path)) File.Delete(path); } catch { }
        }
    }
}
