using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using NoCap.Recording;

namespace NoCap
{
    // GIF quality presets, frame-rate resampling, colour limits, play-once GIFs and loop playback in the review window.
    internal static partial class SelfTest
    {
        private static void TestRecGifOutput(string dir)
        {
            const long S = 1_000_000; // 0.1 s
            var tenFps = Enumerable.Range(0, 10).Select(i => new KeyValuePair<int, long>(i, S)).ToList();
            var five = RecordingExport.ResampleFrames(tenFps, 5, 10);
            Check(five.Count == 5 && five.All(f => f.Value == 2 * S) && five.Select(f => f.Key).SequenceEqual(new[] { 0, 2, 4, 6, 8 }),
                "10 fps frames resampled to 5 fps keep every other frame, each 0.2 s (" + string.Join(",", five.Select(f => f.Key)) + ")");
            Check(RecordingExport.ResampleFrames(tenFps, 20, 10).Count == 10 && RecordingExport.ResampleFrames(tenFps, 0, 10).Count == 10, "asking for more frames than were recorded keeps them as they are");
            Check(five.Sum(f => f.Value) == tenFps.Sum(f => f.Value), "resampling keeps the total length");
            var held = RecordingExport.ResampleFrames(new List<KeyValuePair<int, long>> { new KeyValuePair<int, long>(3, 5 * S), new KeyValuePair<int, long>(3, 5 * S) }, 5, 10);
            Check(held.Count == 1 && held[0].Value == 10 * S, "one frame shown twice in a row becomes one longer frame");

            Check(GifPreset.All.Select(p => p.Name).SequenceEqual(new[] { "Small", "Balanced", "Smooth", "Best" }), "GIF presets: Small, Balanced, Smooth, Best");
            Check(GifPreset.Matching(new GifOutput()).Name == "Balanced" && GifPreset.Matching(new GifOutput { Fps = 12 }) == null, "default GIF settings are Balanced; a changed frame rate is Custom");
            Check(GifPreset.All.Select(p => p.Output.Fps).Distinct().Count() == 4, "each GIF preset has its own frame rate");

            // colour limit and play-once on a real file
            int w = 96, h = 64;
            var store = new GifFrameStore(w, h, Path.Combine(dir, "frames-quality")) { Fps = 10 };
            try
            {
                for (int i = 0; i < 6; i++)
                {
                    var bytes = new byte[w * h * 4];
                    for (int y = 0; y < h; y++)
                        for (int x = 0; x < w; x++)
                        {
                            int o = (y * w + x) * 4;
                            bytes[o] = (byte)(x * 255 / w); bytes[o + 1] = (byte)(y * 255 / h); bytes[o + 2] = (byte)((x + y + i * 20) & 255); bytes[o + 3] = 255;
                        }
                    store.Add(bytes, i * S);
                }
                store.EndTime = 6 * S;
                string small = Path.Combine(dir, "quality-small.gif"), full = Path.Combine(dir, "quality-full.gif");
                RecordingExport.StoreToGif(store, small, new TrimPlan(6 * S), new GifOutput { Fps = 5, MaxWidth = 48, Colours = 32, Dither = false, Loop = false }, null, CancellationToken.None);
                RecordingExport.StoreToGif(store, full, new TrimPlan(6 * S), new GifOutput { Fps = 10, MaxWidth = 0, Colours = 256, Dither = true, Loop = true }, null, CancellationToken.None);
                var gs = RecDecodeGif(small); var gf = RecDecodeGif(full);
                int maxColours = gs.Frames.Max(f => f.Distinct().Count());
                Check(gs.Width == 48 && gs.Height == 32, "a smaller size scales the GIF down, keeping its shape (" + gs.Width + " x " + gs.Height + ")");
                Check(maxColours <= 33, "a 32-colour GIF uses at most 32 colours a frame (" + maxColours + ")");
                Check(gs.Frames.Count == 3 && gf.Frames.Count == 6, "5 fps keeps 3 of 6 frames recorded at 10 fps (" + gs.Frames.Count + " vs " + gf.Frames.Count + ")");
                Check(!gs.Loops && gf.Loops, "Repeat forever off writes a GIF that plays once; on, it loops");
                Check(new FileInfo(small).Length < new FileInfo(full).Length, "the Small settings make a smaller file (" + new FileInfo(small).Length + " vs " + new FileInfo(full).Length + " bytes)");
            }
            finally { store.Delete(); }

            string alphaPath = Path.Combine(dir, "quality-alpha.gif");
            using (var stream = File.Create(alphaPath))
            using (var encoder = new GifEncoder(stream, 2, 1, new GifEncoderOptions { PreserveTransparency = true }))
            {
                encoder.AddFrame(new[] { 0xFFFF0000u, 0u }, 100);
                encoder.AddFrame(new[] { 0u, 0xFF00FF00u }, 200);
                encoder.Finish();
            }
            var imported = NoCapApp.ImportGif(alphaPath);
            using (imported.Store)
            {
                Check(imported.Store.Count == 2 && imported.Duration == 3 * S && imported.Store.PreserveTransparency
                    && imported.Store.ReadPixels(0).SequenceEqual(new[] { 0xFFFF0000u, 0u })
                    && imported.Store.ReadPixels(1).SequenceEqual(new[] { 0u, 0xFF00FF00u }),
                    "importing an existing GIF for timeline edits keeps timing and transparency");
            }
        }

        private static void TestRecReviewLoopAndQuality(TrimWindow tw, AppSettings settings, string path)
        {
            Check(tw.IsLoopButtonShown && tw.LoopOn, "the review window has a Loop button, on by default");
            // loop the selection: playback goes round instead of stopping
            tw.SetSelection(2_000_000, 4_000_000);
            tw.StartPlayback();
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 3500 && tw.LoopCount < 2) { Pump(); Thread.Sleep(15); }
            long head = tw.Playhead;
            Check(tw.LoopCount >= 1 && tw.Playing, "Loop plays the selection over and over (" + tw.LoopCount + " times round)");
            Check(head >= 2_000_000 - 500_000 && head <= 4_000_000 + 500_000, "looping stays inside the selection (playhead " + head / 10_000 + " ms)");
            tw.StopPlayback();
            tw.SetSelection(0, 10_000_000);

            Check(tw.GifPresetInUse == "Balanced", "the review window shows the Balanced GIF preset in use");
            tw.ChooseGifPreset("Small"); Pump();
            Check(tw.GifPresetInUse == "Small" && settings.GifFps == 8 && settings.GifColors == 64 && settings.GifMaxWidth == 480, "picking Small sets 8 fps, 480 px and 64 colours, and remembers them");
            Check(tw.SaveEnabled, "a new GIF quality can be saved");
            tw.SetGifLoop(false); Pump();
            Wait(tw.SaveForTest(), 30000); Pump();
            var g = RecDecodeGif(path);
            Wait(tw.GifPreviewWork, 30000); Pump();
            Check(tw.GifPreviewImage != null && tw.GifPreviewImage.PixelWidth == g.Width
                && g.Frames.Any(frame => frame.SequenceEqual(ReadPixels(tw.GifPreviewImage).Select(pixel => (uint)pixel))),
                "quality preview shows real encoded pixels matching the saved GIF");
            Check(tw.GifPreviewDescription.Contains("File size"), "GIF review shows the file size before export");
            Check(!g.Loops && g.Frames.Count <= 6, "saving writes the GIF again: plays once, " + g.Frames.Count + " frames");
            Check(!tw.SaveEnabled, "after saving there's nothing left to save");
            // back to the defaults for the tests that follow (the window itself stays saved, so closing it doesn't ask)
            RecordingSettings.Store(settings, new GifOutput());
        }
    }
}
