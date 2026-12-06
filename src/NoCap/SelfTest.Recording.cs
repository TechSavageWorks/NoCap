using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NoCap.Recording;

namespace NoCap
{
    /// <summary>Self-test for screen recording (feat/recording).</summary>
    internal static partial class SelfTest
    {
        static partial void TestRecording(AppSettings settings)
        {
            string dir = WorkDir("recording");
            TestRecLzw();
            TestRecQuantizer();
            TestRecGif(dir);
            TestRecTrimPlan();
            TestRecAudio();
            TestRecSettings(settings);
            TestRecGifOutput(dir);
            TestRecMp4(dir);
            TestRecRecorder(dir);
            TestRecWindows(settings, dir);
        }

        // ---------------- LZW ----------------

        private static void TestRecLzw()
        {
            var rnd = new Random(7);
            bool allSmall = true;
            foreach (int min in new[] { 2, 3, 8 })
                for (int len = 1; len <= 700; len += len < 40 ? 1 : 13)
                {
                    var data = new byte[len];
                    int colours = 1 << min;
                    // mixes runs (long codes) and noise (table growth)
                    for (int i = 0; i < len; i++) data[i] = (byte)(i % 9 < 4 ? (i / 9) % colours : rnd.Next(colours));
                    var enc = GifLzw.Encode(data, len, min, out _);
                    var dec = GifLzw.Decode(enc, min, len);
                    if (!dec.SequenceEqual(data)) { allSmall = false; Fail("LZW round trip, code size " + min + ", " + len + " pixels"); break; }
                }
            Check(allSmall, "LZW round trips 1 to 700 pixels at minimum code sizes 2, 3 and 8");

            var noise = new byte[400_000];
            rnd.NextBytes(noise);
            var big = GifLzw.Encode(noise, noise.Length, 8, out int clears);
            Check(clears >= 2, "LZW table fills past 4095 codes and emits clear codes (" + clears + ")");
            Check(GifLzw.Decode(big, 8, noise.Length).SequenceEqual(noise), "LZW decodes 400,000 noisy pixels exactly across table resets");

            var four = new byte[300_000];
            for (int i = 0; i < four.Length; i++) four[i] = (byte)((i * 7 / 5 + rnd.Next(3)) & 3);
            var fourEnc = GifLzw.Encode(four, four.Length, 2, out int fourClears);
            Check(fourClears >= 1 && GifLzw.Decode(fourEnc, 2, four.Length).SequenceEqual(four), "LZW with 2-bit pixels grows to 12-bit codes and resets (" + fourClears + " clears)");
            var flat = new byte[1_000_000];
            var flatEnc = GifLzw.Encode(flat, flat.Length, 2, out _);
            Check(flatEnc.Length < 10_000 && GifLzw.Decode(flatEnc, 2, flat.Length).All(b => b == 0), "LZW compresses a flat area (" + flatEnc.Length + " bytes for 1,000,000 pixels)");
            Throws(() => GifLzw.Decode(new byte[] { 0xFF, 0xFF, 0xFF }, 2, 10), null, "strict LZW decoder rejects an invalid code");
        }

        // ---------------- quantizer ----------------

        private static void TestRecQuantizer()
        {
            var rnd = new Random(3);
            var colours = Enumerable.Range(0, 256).Select(i => 0xFF000000u | (uint)rnd.Next(0x1000000)).Distinct().ToArray();
            var pixels = new uint[50_000];
            for (int i = 0; i < pixels.Length; i++) pixels[i] = colours[rnd.Next(colours.Length)];
            var pal = GifQuantizer.BuildPalette(pixels, pixels.Length, 256);
            var mapper = new PaletteMapper(pal);
            Check(pal.Length == colours.Length && pixels.All(p => pal[mapper.Map(p)] == (p & 0xFFFFFF)), "quantizer keeps " + colours.Length + " colours exactly");

            var few = pixels.Select(p => colours[(int)(p % 5)]).ToArray();
            var fewPal = GifQuantizer.BuildPalette(few, few.Length, 255);
            var fewMap = new PaletteMapper(fewPal);
            Check(fewPal.Length <= 5 && few.All(p => fewPal[fewMap.Map(p)] == (p & 0xFFFFFF)), "quantizer keeps a 5-colour image exact");

            var photo = new uint[256 * 256];
            for (int y = 0; y < 256; y++) for (int x = 0; x < 256; x++) photo[y * 256 + x] = 0xFF000000u | (uint)(x << 16 | y << 8 | ((x + y) & 255));
            var reduced = GifQuantizer.BuildPalette(photo, photo.Length, 255);
            var rmap = new PaletteMapper(reduced);
            double err = 0;
            for (int i = 0; i < photo.Length; i += 7)
            {
                uint a = photo[i], b = reduced[rmap.Map(a)];
                err += Math.Abs((int)(a >> 16 & 255) - (int)(b >> 16 & 255)) + Math.Abs((int)(a >> 8 & 255) - (int)(b >> 8 & 255)) + Math.Abs((int)(a & 255) - (int)(b & 255));
            }
            err /= photo.Length / 7 * 3.0;
            Check(reduced.Length <= 255 && reduced.Length >= 64 && err < 14, "octree reduces 65,536 colours to " + reduced.Length + " (mean error " + err.ToString("0.0") + ")");
        }

        // ---------------- GIF round trip through WIC ----------------

        private const int GW = 64, GH = 48;

        private static uint[] RecGifFrame(int n)
        {
            uint bg = 0xFF203040, a = 0xFFE04020, b = 0xFF20C060, c = 0xFFF0F0F0;
            var p = new uint[GW * GH];
            for (int y = 0; y < GH; y++)
                for (int x = 0; x < GW; x++)
                {
                    uint v = y < 6 ? c : bg;                              // a still title bar
                    int sx = 4 + Math.Min(n, 5) * 8;                      // a square that moves, then stops
                    if (x >= sx && x < sx + 10 && y >= 14 && y < 24) v = a;
                    if (n >= 3 && x >= 40 && x < 50 && y >= 30 && y < 40) v = b; // appears on frame 3
                    p[y * GW + x] = v;
                }
            return p;
        }

        private sealed class DecodedGif
        {
            public List<uint[]> Frames = new List<uint[]>();
            public List<int> Delays = new List<int>();
            public List<bool> Transparent = new List<bool>();
            public List<System.Drawing.Rectangle> Rects = new List<System.Drawing.Rectangle>();
            public int Width, Height;
            public bool Loops;
        }

        /// <summary>Decodes with Windows' own GIF decoder and composites the frames (disposal "leave in place").</summary>
        private static DecodedGif RecDecodeGif(string path)
        {
            var r = new DecodedGif();
            using (var fs = File.OpenRead(path))
            {
                var dec = new GifBitmapDecoder(fs, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                var meta = dec.Metadata;
                r.Width = Convert.ToInt32(meta.GetQuery("/logscrdesc/Width"));
                r.Height = Convert.ToInt32(meta.GetQuery("/logscrdesc/Height"));
                try { r.Loops = meta.GetQuery("/appext/Application") is byte[] app && System.Text.Encoding.ASCII.GetString(app) == "NETSCAPE2.0"; } catch { }
                var canvas = new uint[r.Width * r.Height];
                foreach (var f in dec.Frames)
                {
                    var m = (BitmapMetadata)f.Metadata;
                    r.Delays.Add(Convert.ToInt32(m.GetQuery("/grctlext/Delay")));
                    r.Transparent.Add(Convert.ToBoolean(m.GetQuery("/grctlext/TransparencyFlag")));
                    int left = Convert.ToInt32(m.GetQuery("/imgdesc/Left")), top = Convert.ToInt32(m.GetQuery("/imgdesc/Top"));
                    var bgra = new FormatConvertedBitmap(f, PixelFormats.Bgra32, null, 0);
                    int w = bgra.PixelWidth, h = bgra.PixelHeight;
                    r.Rects.Add(new System.Drawing.Rectangle(left, top, w, h));
                    var px = new uint[w * h];
                    bgra.CopyPixels(px, w * 4, 0);
                    for (int y = 0; y < h; y++)
                        for (int x = 0; x < w; x++)
                        {
                            uint v = px[y * w + x];
                            if ((v >> 24) != 0 && top + y < r.Height && left + x < r.Width) canvas[(top + y) * r.Width + left + x] = v | 0xFF000000;
                        }
                    r.Frames.Add((uint[])canvas.Clone());
                }
            }
            return r;
        }

        private static string RecWriteGif(string path, IList<uint[]> frames, IList<double> durations, GifEncoderOptions options, int w = GW, int h = GH)
        {
            using (var fs = File.Create(path))
            {
                var enc = new GifEncoder(fs, w, h, options);
                for (int i = 0; i < frames.Count; i++) enc.AddFrame(frames[i], durations[i]);
                enc.Finish();
            }
            return path;
        }

        private static void TestRecGif(string dir)
        {
            // 8 source frames: 0-5 move the square, 6 repeats 5 (merged into a longer frame), 7 changes nothing but the green square stays
            var src = Enumerable.Range(0, 8).Select(i => RecGifFrame(Math.Min(i, 5))).ToList();
            src[7] = RecGifFrame(5); src[7][45 * GW + 2] = 0xFFF0F0F0; // one pixel changes on the last frame
            var durations = new double[] { 100, 100, 100, 100, 100, 100, 100, 150 };
            foreach (bool global in new[] { false, true })
            {
                string mode = global ? "global palette" : "palette per frame";
                var opt = new GifEncoderOptions { Dither = true, LoopCount = 0, GlobalPalette = global ? GifQuantizer.BuildGlobalPalette(src) : null };
                string path = RecWriteGif(Path.Combine(dir, global ? "anim-global.gif" : "anim-local.gif"), src, durations, opt);
                var g = RecDecodeGif(path);
                // frames 5, 6 merge (identical), 7 is separate
                Check(g.Frames.Count == 7, mode + ": WIC reads 7 frames (8 written, 2 identical merged) -> " + g.Frames.Count);
                Check(g.Width == GW && g.Height == GH, mode + ": logical screen " + g.Width + " x " + g.Height);
                Check(g.Delays.Take(5).All(d => d == 10) && g.Delays.Count == 7 && g.Delays[5] == 20 && g.Delays[6] == 15,
                    mode + ": delays from metadata " + string.Join(",", g.Delays));
                Check(g.Loops, mode + ": NETSCAPE2.0 loop extension present");
                var expect = new[] { 0, 1, 2, 3, 4, 5, 7 };
                bool exact = g.Frames.Count == 7 && Enumerable.Range(0, 7).All(i => g.Frames[i].SequenceEqual(src[expect[i]]));
                Check(exact, mode + ": composited frames match the source pixels exactly");
                // differencing: later frames cover only what changed and use transparency for unchanged pixels
                bool small = g.Rects.Count == 7 && g.Rects[0].Width == GW && g.Rects.Skip(1).All(rc => rc.Width * rc.Height < GW * GH / 2);
                Check(small, mode + ": later frames store only the changed rectangle (" + string.Join(" ", g.Rects.Select(rc => rc.Width + "x" + rc.Height)) + ")");
                Check(g.Rects.Count == 7 && g.Rects[6].Width == 1 && g.Rects[6].Height == 1 && g.Rects[6].X == 2 && g.Rects[6].Y == 45, mode + ": a one-pixel change is a 1x1 frame");
                Check(g.Transparent.Count == 7 && g.Transparent.Skip(1).Take(4).Any(t => t), mode + ": unchanged pixels inside a changed rectangle are transparent");
            }

            // 255 noisy colours across a large frame: exercises LZW resets through a real decoder
            var rnd = new Random(11);
            var cols = Enumerable.Range(0, 255).Select(i => 0xFF000000u | (uint)(i * 0x010305 & 0xFFFFFF)).Distinct().ToArray();
            var noisy = new uint[300 * 200];
            for (int i = 0; i < noisy.Length; i++) noisy[i] = cols[rnd.Next(cols.Length)];
            string np = RecWriteGif(Path.Combine(dir, "noise.gif"), new[] { noisy }, new double[] { 500 }, new GifEncoderOptions { Dither = true }, 300, 200);
            var ng = RecDecodeGif(np);
            Check(ng.Frames.Count == 1 && ng.Frames[0].SequenceEqual(noisy), "a 300 x 200 frame of " + cols.Length + " noisy colours decodes exactly");

            // many colours: dithered, but still a valid, roughly right image
            var grad = new uint[GW * GH];
            for (int y = 0; y < GH; y++) for (int x = 0; x < GW; x++) grad[y * GW + x] = 0xFF000000u | (uint)((x * 4) << 16 | (y * 5) << 8 | ((x * y) & 255));
            var gg = RecDecodeGif(RecWriteGif(Path.Combine(dir, "gradient.gif"), new[] { grad }, new double[] { 100 }, new GifEncoderOptions { Dither = true }));
            double diff = 0;
            for (int i = 0; i < grad.Length; i++) diff += Math.Abs((int)(grad[i] >> 8 & 255) - (int)(gg.Frames[0][i] >> 8 & 255));
            Check(gg.Frames.Count == 1 && diff / grad.Length < 12, "a 3,072-colour frame is dithered close to the source (mean green error " + (diff / grad.Length).ToString("0.0") + ")");

            using (var ms = new MemoryStream())
            {
                var e = new GifEncoder(ms, 4, 4);
                Throws(() => e.Finish(), null, "a GIF with no frames is refused");
            }
        }

        // ---------------- trim plan ----------------

        private static void TestRecTrimPlan()
        {
            const long S = 10_000_000;
            var p = new TrimPlan(10 * S);
            p.Remove(3 * S, 5 * S);
            Check(p.OutputDuration == 8 * S && p.Kept.Count == 2, "cutting 3-5 s from 10 s leaves 8 s in two parts");
            Check(p.Map(2 * S) == 2 * S && p.Map(4 * S) == -1 && p.Map(6 * S) == 4 * S, "times map around a cut (2->2, 4->cut, 6->4)");
            Check(p.Unmap(4 * S) == 6 * S && p.Unmap(2 * S) == 2 * S, "output times map back to source times");
            Check(p.NextKept(4 * S) == 5 * S && p.NextKept(1 * S) == 1 * S, "playback skips the cut part");
            p.Remove(4 * S, 6 * S); // overlaps: merged into 3-6
            Check(p.Removed.Count == 1 && p.OutputDuration == 7 * S, "overlapping cuts merge (3-6 s)");
            p.KeepOnly(1 * S, 9 * S);
            Check(p.OutputDuration == 5 * S && p.Kept.First().Start == 1 * S && p.Kept.Last().End == 9 * S, "keep 1-9 s around a 3-6 s cut leaves 5 s");
            var q = p.Clone(); q.Reset();
            Check(!q.IsEdited && p.IsEdited && q.OutputDuration == 10 * S, "reset undoes every edit (the clone is separate)");

            var plan = new TrimPlan(10 * S);
            plan.Remove(2 * S + S / 2, 4 * S);           // 2.5-4 s
            var starts = Enumerable.Range(0, 10).Select(i => i * S).ToList();
            var frames = plan.MapFrames(starts, 10 * S);
            Check(frames.Count == 9 && frames[2].Key == 2 && frames[2].Value == S / 2 && frames.All(f => f.Key != 3), "frames: a frame split by a cut keeps its visible half, a cut frame is dropped");
            Check(frames.Sum(f => f.Value) == plan.OutputDuration, "kept frame durations add up to the output length");
            var pieces = plan.SplitAudio(2 * S, 48000 * 3, 48000); // 2-5 s
            Check(pieces.Count == 2 && pieces[0].Item1 == 0 && pieces[0].Item2 == 24000 && pieces[1].Item1 == 96000 && pieces[1].Item2 == 48000 && pieces[1].Item3 == 2 * S + S / 2,
                "audio around a cut splits into 0.5 s and 1 s pieces at the right output times");
            Check(new TrimPlan(5 * S).MapFrames(new long[0], 5 * S).Count == 0, "no frames map to nothing");
        }

        // ---------------- audio ----------------

        private static void TestRecAudio()
        {
            var conv = new PcmConverter(44100, 1);
            int produced = 0;
            for (int chunk = 0; chunk < 10; chunk++)
            {
                var mono = new float[4410];
                for (int i = 0; i < mono.Length; i++) mono[i] = (float)Math.Sin(2 * Math.PI * 440 * (chunk * 4410 + i) / 44100.0) * 0.5f;
                produced += conv.Convert(mono, mono.Length).Length / 2;
            }
            Check(Math.Abs(produced - 48000) <= 2, "1 s of 44.1 kHz mono becomes 48,000 stereo frames (" + produced + ")");
            var conv2 = new PcmConverter(96000, 6);
            var six = new float[960 * 6];
            Check(conv2.Convert(six, 960).Length / 2 == 480, "10 ms of 96 kHz 5.1 becomes 480 stereo frames");
            var pcm = PcmConverter.ToPcm16(new[] { 2f, -2f, 0.5f, 0f });
            Check(pcm[0] == 32767 && pcm[1] == -32768 && Math.Abs(pcm[2] - 16383) <= 1 && pcm[3] == 0, "float to 16-bit clips and scales");

            var clock = new RecordingClock();
            clock.Start();
            long written = 0, lastEnd = 0; bool contiguous = true; int peak = 0;
            var src = new AudioCaptureSource(false, () => true);
            var mixer = new AudioMixer(clock, new[] { src }, (data, frames, time, dur) =>
            {
                if (time != lastEnd && Math.Abs(time - lastEnd) > 1) contiguous = false;
                lastEnd = time + dur;
                written += frames;
                for (int i = 0; i < frames * 2; i++) peak = Math.Max(peak, Math.Abs((int)data[i]));
            });
            mixer.Produce(0, final: false); // takes the clock's generation
            var tone = new float[24000 * 2];
            for (int i = 0; i < tone.Length; i++) tone[i] = 0.5f;
            src.Fifo.Write(tone, 24000);
            mixer.Produce(10_000_000, final: true);
            Check(written == 48000 && contiguous, "the mixer writes exactly 1 s of audio for 1 s of clock, filling gaps with silence (" + written + ")");
            Check(Math.Abs(peak - 16383) <= 2, "the mixer passes the source level through (" + peak + ")");
            src.Dispose();
            clock.Stop();
        }

        // ---------------- settings and names ----------------

        private static void TestRecSettings(AppSettings settings)
        {
            Check(settings.GetHotkey(CaptureAction.RecordVideo) == "" && settings.GetHotkey(CaptureAction.RecordGif) == "", "recording has no default hotkeys");
            Check(!string.IsNullOrEmpty(HotkeyManager.Describe(CaptureAction.RecordVideo)) && !string.IsNullOrEmpty(HotkeyManager.Describe(CaptureAction.RecordGif)), "recording hotkeys have descriptions");
            var s = settings.Clone();
            s.MonthlySubfolders = true;
            string p = RecordingSettings.NextPath(s, "mp4", new DateTime(2026, 12, 5, 13, 45, 10));
            Check(p.EndsWith(Path.Combine("2026-12", "NoCap 2026-12-05 13.45.10.mp4")), "recording file name: " + Path.GetFileName(p));
            Check(RecordingSettings.Bitrate(1920, 1080, 30, "High") > RecordingSettings.Bitrate(1920, 1080, 30, "Low"), "higher quality uses a higher bitrate");
            var fit = RecordingSettings.FitEven(new System.Drawing.Size(3841, 2161), 1920, 1088);
            Check(fit.Width <= 1920 && fit.Height <= 1088 && fit.Width % 2 == 0 && fit.Height % 2 == 0, "large areas fit the encoder's limit at even sizes (" + fit.Width + " x " + fit.Height + ")");
            s.RecordFps = 1000; s.GifFps = -3; s.RecordQuality = "Ultra";
            Check(RecordingSettings.Fps(s) <= 60 && RecordingSettings.GifFps(s) >= 2 && RecordingSettings.Quality(s) == "Medium", "out-of-range recording settings are clamped");
        }

        // ---------------- MP4 through Media Foundation ----------------

        private static byte[] RecSynthFrame(int w, int h, int n)
        {
            var f = new byte[w * h * 4];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int i = (y * w + x) * 4;
                    bool top = y < h / 2;
                    bool bar = x >= (n * 4) % w && x < (n * 4) % w + 16 && y >= h / 2 - 8 && y < h / 2 + 8;
                    f[i] = (byte)(bar ? 255 : top ? 30 : 220);       // B
                    f[i + 1] = (byte)(bar ? 255 : 30);               // G
                    f[i + 2] = (byte)(bar ? 255 : top ? 220 : 30);   // R
                    f[i + 3] = 255;
                }
            return f;
        }

        private static void RecWriteMp4(string path, bool audio)
        {
            const int w = 320, h = 240, fps = 30, frames = 45; // 1.5 s
            using (var writer = new Mp4Writer(path, w, h, fps, RecordingSettings.Bitrate(w, h, fps, "Medium"), audio))
            {
                long audioAt = 0;
                for (int i = 0; i < frames; i++)
                {
                    long t = Mp4Writer.FrameTime(i, fps), next = Mp4Writer.FrameTime(i + 1, fps);
                    writer.WriteVideo(RecSynthFrame(w, h, i), t, next - t);
                    if (audio)
                    {
                        long until = next * Mp4Writer.AudioRate / 10_000_000L;
                        int n = (int)(until - audioAt);
                        var pcm = new short[n * 2];
                        for (int k = 0; k < n; k++)
                        {
                            short v = (short)(Math.Sin(2 * Math.PI * 440 * (audioAt + k) / Mp4Writer.AudioRate) * 12000);
                            pcm[2 * k] = v; pcm[2 * k + 1] = v;
                        }
                        writer.WriteAudio(pcm, n, Mp4Writer.AudioTime(audioAt), Mp4Writer.AudioTime(audioAt + n) - Mp4Writer.AudioTime(audioAt));
                        audioAt += n;
                    }
                }
                writer.Finish();
            }
        }

        private sealed class Mp4Facts
        {
            public long Duration; public int Width, Height, Streams; public bool Audio;
            public byte[] Frame; public long AudioFrames; public int Peak;
        }

        private static Mp4Facts RecReadMp4(string path)
        {
            var f = new Mp4Facts();
            using (var r = new Mp4Reader(path))
            {
                f.Duration = r.Duration; f.Width = r.Width; f.Height = r.Height; f.Streams = r.StreamCount; f.Audio = r.HasAudio;
                DecodedSample s;
                while ((s = r.ReadNext()) != null)
                {
                    if (s.Pcm != null)
                    {
                        f.AudioFrames += s.AudioFrames;
                        for (int i = 0; i < s.AudioFrames * 2; i++) f.Peak = Math.Max(f.Peak, Math.Abs((int)s.Pcm[i]));
                    }
                }
                f.Frame = r.FrameAt(5_000_000);
            }
            return f;
        }

        private static void TestRecMp4(string dir)
        {
            var mf = MediaFoundation.Check(refresh: true);
            Line("  info Media Foundation: platform " + mf.Platform + ", H.264 encoder " + mf.H264 + ", AAC encoder " + mf.Aac + (mf.Reason.Length > 0 ? " (" + mf.Reason + ")" : ""));
            if (!mf.CanRecordVideo) { Skip("MP4 recording: " + mf.Reason); return; }
            foreach (bool audio in new[] { false, true })
            {
                if (audio && !mf.Aac) { Skip("MP4 with sound: no AAC encoder on this PC"); continue; }
                string label = audio ? "MP4 with a 440 Hz tone" : "MP4 without sound";
                string path = Path.Combine(dir, audio ? "tone.mp4" : "silent.mp4");
                Mp4Facts f = null;
                Exception error = null;
                Wait(Task.Run(() => { try { RecWriteMp4(path, audio); f = RecReadMp4(path); } catch (Exception ex) { error = ex; } }), 120000);
                if (error != null) { Fail(label + ": " + error); continue; }
                var head = new byte[8];
                using (var fs = File.OpenRead(path)) fs.Read(head, 0, 8);
                Check(System.Text.Encoding.ASCII.GetString(head, 4, 4) == "ftyp", label + ": file starts with an ftyp box");
                Check(Math.Abs(f.Duration - 15_000_000) <= 1_500_000, label + ": duration " + (f.Duration / 1e7).ToString("0.000") + " s (1.5 s written)");
                Check(f.Width == 320 && f.Height == 240, label + ": frame size " + f.Width + " x " + f.Height);
                Check(f.Streams == (audio ? 2 : 1) && f.Audio == audio, label + ": " + f.Streams + " stream(s)");
                bool orientation = f.Frame != null && RecPixel(f.Frame, 320, 160, 30, out int r1, out int b1) && RecPixel(f.Frame, 320, 160, 210, out int r2, out int b2) && r1 > b1 + 80 && b2 > r2 + 80;
                Check(orientation, label + ": decoded frame is upright (red top, blue bottom)");
                if (audio)
                {
                    Check(Math.Abs(f.AudioFrames - 72000) < 7200, label + ": " + f.AudioFrames + " audio frames decoded at 48 kHz (72,000 written)");
                    Check(f.Peak > 6000 && f.Peak < 20000, label + ": the tone survives AAC (peak " + f.Peak + ")");
                }
                else Check(f.AudioFrames == 0, label + ": no audio decoded");
            }

            // trimming re-encodes through the source reader and the sink writer
            string tone = Path.Combine(dir, mf.Aac ? "tone.mp4" : "silent.mp4");
            if (!File.Exists(tone)) return;
            string trimmed = Path.Combine(dir, "trimmed.mp4"), gif = Path.Combine(dir, "from-mp4.gif");
            Mp4Facts t = null; Exception terr = null;
            Wait(Task.Run(() =>
            {
                try
                {
                    var plan = new TrimPlan(15_000_000);
                    plan.Remove(5_000_000, 10_000_000);
                    RecordingExport.TrimMp4(tone, trimmed, plan, RecordingSettings.Bitrate(320, 240, 30, "Medium"), null, CancellationToken.None);
                    t = RecReadMp4(trimmed);
                    var keep = new TrimPlan(15_000_000);
                    keep.KeepOnly(0, 10_000_000);
                    RecordingExport.Mp4ToGif(tone, gif, keep, new GifOutput { Fps = 10, MaxWidth = 160, Dither = true }, null, CancellationToken.None);
                }
                catch (Exception ex) { terr = ex; }
            }), 120000);
            if (terr != null) { Fail("MP4 trim and GIF export: " + terr); return; }
            Check(Math.Abs(t.Duration - 10_000_000) <= 1_500_000, "cutting 0.5 s from the middle leaves " + (t.Duration / 1e7).ToString("0.000") + " s");
            Check(t.Width == 320 && t.Height == 240 && t.Streams == (mf.Aac ? 2 : 1), "the trimmed file keeps its size and streams");
            if (mf.Aac) Check(Math.Abs(t.AudioFrames - 48000) < 7200, "the trimmed sound is 1 s long (" + t.AudioFrames + " frames)");
            var g = RecDecodeGif(gif);
            int cs = g.Delays.Sum();
            Check(g.Width == 160 && g.Height == 120 && Math.Abs(cs - 100) <= 12, "MP4 exported as GIF: " + g.Width + " x " + g.Height + ", " + g.Frames.Count + " frames, " + cs + " cs");
        }

        private static bool RecPixel(byte[] bgra, int w, int x, int y, out int r, out int b)
        {
            int i = (y * w + x) * 4;
            b = bgra[i]; r = bgra[i + 2];
            return true;
        }

        // ---------------- recorder ----------------

        private static void TestRecRecorder(string dir)
        {
            var grabber = new FrameGrabber(new System.Drawing.Rectangle(0, 0, 64, 48), 32, 24, true);
            var buf = new byte[32 * 24 * 4];
            grabber.Grab(buf);
            bool opaque = true;
            for (int i = 3; i < buf.Length; i += 4) if (buf[i] != 255) { opaque = false; break; }
            Check(opaque, "screen frames are grabbed (scaled 64x48 to 32x24) fully opaque");
            grabber.Dispose();

            var store = new GifFrameStore(64, 48, Path.Combine(dir, "frames-recorder"));
            var rec = new ScreenRecorder(new RecorderOptions { Area = new System.Drawing.Rectangle(0, 0, 64, 48), OutWidth = 64, OutHeight = 48, Fps = 10, Cursor = true }, () => new GifSink(store));
            rec.Start();
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 1000) { Pump(); Thread.Sleep(20); }
            rec.Pause();
            Thread.Sleep(300);
            long pausedFrames = rec.FramesCaptured;
            Thread.Sleep(300);
            Check(rec.FramesCaptured == pausedFrames, "no frames are captured while paused");
            rec.Resume();
            Thread.Sleep(300);
            rec.Stop(cancel: false);
            long end = rec.EndTime;
            Check(store.Count >= 8 && store.Count <= 17, "a 1.3 s recording at 10 fps keeps " + store.Count + " frames (" + rec.FramesDropped + " dropped)");
            Check(end >= 11_000_000 && end <= 17_000_000 && store.EndTime == end, "recording length excludes the pause (" + (end / 1e7).ToString("0.00") + " s)");
            var times = store.Times;
            Check(times.Count > 1 && times.Zip(times.Skip(1), (a, b) => b - a).All(d => d > 0), "frame times increase");
            string gif = Path.Combine(dir, "recorded.gif");
            RecordingExport.StoreToGif(store, gif, new TrimPlan(end), new GifOutput { Fps = 0, MaxWidth = 0, Dither = true }, null, CancellationToken.None);
            var g = RecDecodeGif(gif);
            Check(g.Frames.Count >= 1 && g.Width == 64 && Math.Abs(g.Delays.Sum() * 100_000L - end) <= 200_000, "recorded frames encode to a GIF of the same length (" + g.Delays.Sum() + " cs)");
            store.Delete();
            Check(!Directory.Exists(store.Folder), "the frame folder is removed afterwards");
            rec.Dispose();
        }

        // ---------------- windows ----------------

        private static void TestRecWindows(AppSettings settings, string dir)
        {
            var app = (NoCapApp)Application.Current;
            var bar = new RecorderControlBar(RecordingKind.Video, false, true, true) { Left = -20000, Top = 0 };
            bar.Show();
            bar.ShowCountdown(3); Pump();
            bar.ShowRecording(true);
            bar.SetElapsed(TimeSpan.FromSeconds(83), false); Pump();
            bar.Left = -20000; Pump();
            var shot = Render(bar);
            Check(bar.IsVisible && shot.PixelWidth > 150 && bar.SystemAudioOn && !bar.MicrophoneOn, "recorder control bar opens off-screen (" + shot.PixelWidth + " x " + shot.PixelHeight + ")");
            // Esc on the bar throws the take away and picks the area again (v0.1.44); Cancel still cancels outright
            int again = 0, cancels = 0;
            bar.PickAgainRequested += () => again++;
            bar.CancelRequested += () => cancels++;
            bar.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, PresentationSource.FromVisual(bar), 0, System.Windows.Input.Key.Escape) { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent });
            Check(again == 1 && cancels == 0, "Esc on the recorder bar asks to pick the area again, not to cancel (" + again + ", " + cancels + ")");
            bar.Close(); Pump();
            Check(!bar.IsVisible, "recorder control bar closes");

            var gifBar = new RecorderControlBar(RecordingKind.Gif, false, false, false) { Left = -20000, Top = 0 };
            gifBar.Show(); gifBar.ShowRecording(false); Pump();
            Check(gifBar.IsVisible, "GIF control bar (no sound toggles) opens");
            gifBar.Close();

            // review window for a GIF: encodes into the captures folder on opening
            var store = new GifFrameStore(GW, GH, Path.Combine(dir, "frames-review"));
            for (int i = 0; i < 10; i++)
            {
                var px = RecGifFrame(Math.Min(i, 5));
                var bytes = new byte[px.Length * 4];
                Buffer.BlockCopy(px, 0, bytes, 0, bytes.Length);
                store.Add(bytes, i * 1_000_000L);
            }
            store.EndTime = 10_000_000;
            string path = RecordingSettings.NextPath(settings, "gif", new DateTime(2026, 12, 5, 13, 45, 11));
            var result = new RecordingResult { Kind = RecordingKind.Gif, Path = path, Store = store, Duration = 10_000_000, Width = GW, Height = GH, Fps = 10, Frames = 10 };
            var tw = new TrimWindow(app, result) { WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false };
            tw.Show(); tw.Left = -20000; tw.Top = 0; Pump();
            Wait(tw.CurrentWork, 30000); Pump();
            Check(File.Exists(path) && RecDecodeGif(path).Frames.Count == 6, "review window saves the GIF into the captures folder (" + Path.GetFileName(path) + ")");
            var review = Render(tw);
            Check(review.PixelWidth > 500, "review window renders");
            Save(review, Path.Combine(dir, "review-gif.png"));
            TestRecReviewLoopAndQuality(tw, settings, path);
            tw.Close(); Pump();
            var sw = Stopwatch.StartNew();
            while (Directory.Exists(store.Folder) && sw.ElapsedMilliseconds < 5000) { Pump(); Thread.Sleep(20); }
            Check(!tw.IsVisible && !Directory.Exists(store.Folder), "closing the review window removes the kept frames");

            var mp4 = Path.Combine(dir, "silent.mp4");
            if (File.Exists(mp4))
            {
                var vr = new RecordingResult { Kind = RecordingKind.Video, Path = mp4, Duration = 15_000_000, Width = 320, Height = 240, Fps = 30, Frames = 45 };
                var vw = new TrimWindow(app, vr) { WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false };
                vw.Show(); vw.Left = -20000; vw.Top = 0; Pump();
                Check(Render(vw).PixelWidth > 500, "review window opens an MP4");
                vw.Close(); Pump();
            }

            var settingsWindow = new SettingsWindow(app) { Width = 960, Height = 700, WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, ShowActivated = false };
            settingsWindow.Show();
            settingsWindow.Navigate("recording"); Pump();
            var page = Render(settingsWindow);
            Check(page.PixelWidth > 400, "settings page 'recording' renders");
            Save(page, Path.Combine(dir, "settings-recording.png"));
            settingsWindow.Close();
        }
    }
}
