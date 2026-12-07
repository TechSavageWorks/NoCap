using System;
using System.Drawing;
using System.IO;
using System.Linq;

namespace NoCap.Recording
{
    /// <summary>Recording settings with their limits applied, and the sizes and bitrates derived from them.</summary>
    internal static class RecordingSettings
    {
        public static readonly int[] FpsChoices = { 10, 15, 20, 24, 30, 60 };
        public static readonly int[] GifFpsChoices = { 5, 8, 10, 12, 15, 20, 25 };
        public static readonly int[] GifWidthChoices = { 480, 640, 800, 1024, 1280, 0 };
        public static readonly int[] GifSecondsChoices = { 10, 20, 30, 60, 120 };
        public static readonly string[] Qualities = { "Low", "Medium", "High" };
        public static readonly int[] GifColourChoices = { 32, 64, 128, 256 };

        /// <summary>Stored GIF frames stop the recording beyond this (deflated bytes on disk).</summary>
        public const long GifStoreLimitBytes = 1L << 30;

        public static int Fps(AppSettings s) => Clamp(s.RecordFps, 5, 60, 30);
        public static int GifFps(AppSettings s) => Clamp(s.GifFps, 2, 30, 10);
        public static int GifMaxWidth(AppSettings s) => s.GifMaxWidth <= 0 ? 0 : Math.Max(120, Math.Min(3840, s.GifMaxWidth));
        public static int GifMaxSeconds(AppSettings s) => Clamp(s.GifMaxSeconds, 5, 600, 30);
        public static int GifColours(AppSettings s) => Array.IndexOf(GifColourChoices, s.GifColors) >= 0 ? s.GifColors : 256;

        /// <summary>The GIF output the settings ask for (frame rate, size, colours, dithering and looping).</summary>
        public static GifOutput GifOutputOf(AppSettings s) => new GifOutput
        {
            Fps = GifFps(s), MaxWidth = GifMaxWidth(s), Colours = GifColours(s), Dither = s.GifDither, Loop = s.GifLoop,
        };

        public static void Store(AppSettings s, GifOutput o)
        {
            s.GifFps = o.Fps; s.GifMaxWidth = o.MaxWidth; s.GifColors = o.Colours; s.GifDither = o.Dither; s.GifLoop = o.Loop;
        }

        public static string Quality(AppSettings s) => Array.IndexOf(Qualities, s.RecordQuality) >= 0 ? s.RecordQuality : "Medium";

        private static int Clamp(int v, int min, int max, int fallback) => v <= 0 ? fallback : Math.Max(min, Math.Min(max, v));

        /// <summary>H.264 bitrate for a frame size, rate and quality: screen content needs few bits per pixel.</summary>
        public static int Bitrate(int width, int height, int fps, string quality)
        {
            double bpp = quality == "High" ? 0.16 : quality == "Low" ? 0.04 : 0.08;
            double rate = width * (double)height * fps * bpp;
            return (int)Math.Max(400_000, Math.Min(60_000_000, rate));
        }

        /// <summary>Makes a recording area even-sized (H.264 4:2:0 needs it) and at least 16 x 16, inside the screen.</summary>
        public static Rectangle NormalizeArea(Rectangle area, Rectangle screen)
        {
            area.Intersect(screen);
            int w = area.Width & ~1, h = area.Height & ~1;
            if (w < 16 || h < 16) return Rectangle.Empty;
            return new Rectangle(area.X, area.Y, w, h);
        }

        /// <summary>Output size: the area itself, scaled down (even sizes, same aspect) when larger than <paramref name="maxW"/> x <paramref name="maxH"/>.</summary>
        public static Size FitEven(Size area, int maxW, int maxH)
        {
            double scale = 1;
            if (maxW > 0 && area.Width > maxW) scale = Math.Min(scale, (double)maxW / area.Width);
            if (maxH > 0 && area.Height > maxH) scale = Math.Min(scale, (double)maxH / area.Height);
            int w = (int)Math.Floor(area.Width * scale) & ~1, h = (int)Math.Floor(area.Height * scale) & ~1;
            return new Size(Math.Max(2, w), Math.Max(2, h));
        }

        /// <summary>Pictures\NoCap\yyyy-MM\NoCap 2026-12-05 13.45.10.mp4, never overwriting a file.</summary>
        public static string NextPath(AppSettings s, string ext, DateTime when)
        {
            string folder = s.EffectiveCaptureFolder;
            if (s.MonthlySubfolders) folder = Path.Combine(folder, when.ToString("yyyy-MM"));
            Directory.CreateDirectory(folder);
            string stem = "NoCap " + when.ToString("yyyy-MM-dd HH.mm.ss");
            string path = Path.Combine(folder, stem + "." + ext);
            for (int i = 2; File.Exists(path); i++) path = Path.Combine(folder, stem + " (" + i + ")." + ext);
            return path;
        }
    }

    /// <summary>How a GIF is written: frame rate, largest width, palette size, dithering and looping.</summary>
    internal sealed class GifOutput
    {
        public int Fps = 10;          // frames per second (a GIF recording can't go above the rate it was recorded at)
        public int MaxWidth = 800;    // 0: the recorded size
        public int Colours = 256;     // palette entries per frame
        public bool Dither = true;
        public int? SourceLoopCount;
        public bool Loop = true;      // false: play once

        public GifOutput Copy() => (GifOutput)MemberwiseClone();
        public string Key => Fps + "/" + MaxWidth + "/" + Colours + "/" + Dither + "/" + Loop + "/" + SourceLoopCount;
        /// <summary>Same look, ignoring looping (the presets don't set it).</summary>
        public bool SameQuality(GifOutput o) => o != null && o.Fps == Fps && o.MaxWidth == MaxWidth && o.Colours == Colours && o.Dither == Dither;

        public GifEncoderOptions EncoderOptions() => new GifEncoderOptions { Dither = Dither, MaxColours = Colours, LoopCount = SourceLoopCount ?? (Loop ? 0 : -1) };
    }

    /// <summary>A named GIF quality: the review window shows these as tiles with a preview of what each does.</summary>
    internal sealed class GifPreset
    {
        public string Name, Summary;
        public GifOutput Output;

        public static readonly GifPreset[] All =
        {
            new GifPreset { Name = "Small", Summary = "For chat and email", Output = new GifOutput { Fps = 8, MaxWidth = 480, Colours = 64, Dither = false } },
            new GifPreset { Name = "Balanced", Summary = "Good for most things", Output = new GifOutput { Fps = 10, MaxWidth = 800, Colours = 256, Dither = true } },
            new GifPreset { Name = "Smooth", Summary = "Smoother motion", Output = new GifOutput { Fps = 20, MaxWidth = 800, Colours = 256, Dither = true } },
            new GifPreset { Name = "Best", Summary = "Full size and rate", Output = new GifOutput { Fps = 30, MaxWidth = 0, Colours = 256, Dither = true } },
        };

        /// <summary>The preset whose quality matches, or null (Custom).</summary>
        public static GifPreset Matching(GifOutput o) => All.FirstOrDefault(p => p.Output.SameQuality(o));

        public string Describe() => Output.Fps + " fps · " + (Output.MaxWidth > 0 ? "up to " + Output.MaxWidth + " px" : "full size") + " · " + Output.Colours + " colours";
    }
}
