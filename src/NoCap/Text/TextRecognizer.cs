using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NoCap.Text
{
    /// <summary>
    /// Text recognition with the OCR engine built into Windows 10 and 11 (Windows.Media.Ocr). Nothing here names
    /// a Windows Runtime type: those live in <see cref="WinRtOcr"/>, reached only through NoInlining methods after
    /// the version check, so Windows 7 and 8.1 never load them and every OCR feature simply stays hidden there.
    /// </summary>
    internal static class TextRecognizer
    {
        private static readonly object Gate = new object();
        private static readonly SemaphoreSlim OneAtATime = new SemaphoreSlim(1, 1);
        private static bool? _available;
        private static string _reason = "";

        /// <summary>Preferred OCR language tag ("" = the Windows display languages). Set from the settings.</summary>
        public static Func<string> PreferredLanguage { get; set; } = () => "";

        /// <summary>Windows 10 (build 10240) or later. NoCap's manifest declares Windows 10, so the version is real.</summary>
        public static bool OsSupported
        {
            get
            {
                var os = Environment.OSVersion;
                return os.Platform == PlatformID.Win32NT && os.Version >= new Version(10, 0, 10240);
            }
        }

        /// <summary>Windows 10+ with at least one OCR language installed. Checked once, then cached.</summary>
        public static bool IsAvailable
        {
            get
            {
                lock (Gate)
                {
                    if (_available == null) _available = Probe();
                    return _available.Value;
                }
            }
        }

        /// <summary>Why <see cref="IsAvailable"/> is false (for logs and the self-test).</summary>
        public static string UnavailableReason { get { _ = IsAvailable; return _reason; } }

        private static bool Probe()
        {
            if (!OsSupported) { _reason = "text recognition needs Windows 10 or later (this is " + Environment.OSVersion.VersionString + ")"; return false; }
            try
            {
                int count = LanguageCountWinRt();
                if (count == 0) _reason = "no OCR language is installed in Windows (Settings > Time & language > Language, add a language with Optical character recognition)";
                return count > 0;
            }
            catch (Exception ex)
            {
                _reason = "Windows.Media.Ocr isn't usable here: " + ex.GetType().Name + ": " + ex.Message;
                Log.Warn("Text recognition unavailable: " + ex.Message);
                return false;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int LanguageCountWinRt() => WinRtOcr.Languages().Count;

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static List<KeyValuePair<string, string>> LanguagesWinRt() => WinRtOcr.Languages();

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static uint MaxDimensionWinRt() => WinRtOcr.MaxImageDimension;

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static Task<OcrResult> RecognizeWinRt(byte[] bgra, int w, int h, double scale, string tag) => WinRtOcr.RecognizeAsync(bgra, w, h, scale, tag);

        /// <summary>Installed OCR languages as (tag, display name). Empty when not available.</summary>
        public static List<KeyValuePair<string, string>> Languages()
        {
            if (!IsAvailable) return new List<KeyValuePair<string, string>>();
            try { return LanguagesWinRt(); }
            catch (Exception ex) { Log.Warn("OCR languages: " + ex.Message); return new List<KeyValuePair<string, string>>(); }
        }

        /// <summary>
        /// Scale that gives the recognizer the best chance: small selections are enlarged up to 3x (OCR is tuned for
        /// text a little bigger than typical UI fonts), and anything over the engine's limit is shrunk to fit.
        /// </summary>
        internal static double ChooseScale(int width, int height, uint maxDimension)
        {
            int longSide = Math.Max(width, height);
            if (longSide <= 0) return 1;
            if (maxDimension > 0 && longSide > maxDimension) return (double)maxDimension / longSide;
            if (longSide <= 400 && (maxDimension == 0 || longSide * 3 <= maxDimension)) return 3;
            if (longSide <= 1600 && (maxDimension == 0 || longSide * 2 <= maxDimension)) return 2;
            return 1;
        }

        /// <summary>Recognises the text in an image. Word rectangles are in the image's pixels. Throws when not available.</summary>
        public static Task<OcrResult> RecognizeAsync(BitmapSource image)
        {
            if (image == null) throw new ArgumentNullException(nameof(image));
            if (!IsAvailable) throw new InvalidOperationException("Text recognition isn't available: " + _reason);
            double scale = ChooseScale(image.PixelWidth, image.PixelHeight, MaxDimensionWinRt());
            BitmapSource src = image;
            if (Math.Abs(scale - 1) > 0.001)
            {
                src = new TransformedBitmap(image, new ScaleTransform(scale, scale));
            }
            var bgra = new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
            int w = bgra.PixelWidth, h = bgra.PixelHeight;
            var pixels = new byte[w * h * 4];
            bgra.CopyPixels(pixels, w * 4, 0);
            // exact factor actually applied (rounding of the scaled size)
            double applied = image.PixelWidth > 0 ? (double)w / image.PixelWidth : scale;
            string tag = "";
            try { tag = PreferredLanguage?.Invoke() ?? ""; } catch { }
            var recognition = RunSerialised(pixels, w, h, applied, tag);
            if (image.PixelWidth < 68 || image.PixelWidth > 1000 || image.PixelHeight > 800) return recognition;
            var original = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
            var raw = new byte[original.PixelWidth * original.PixelHeight * 4];
            original.CopyPixels(raw, original.PixelWidth * 4, 0);
            return RecoverDeviceAddress(recognition, raw, original.PixelWidth, original.PixelHeight);
        }

        private static async Task<OcrResult> RecoverDeviceAddress(Task<OcrResult> recognition, byte[] raw, int w, int h)
        {
            var result = await recognition.ConfigureAwait(false);
            try { DeviceAddressReader.Recover(result, raw, w, h); }
            catch (Exception ex) { Log.Warn("Device address recognition unavailable: " + ex.GetType().Name); }
            return result;
        }

        private static async Task<OcrResult> RunSerialised(byte[] pixels, int w, int h, double scale, string tag)
        {
            await OneAtATime.WaitAsync().ConfigureAwait(false);
            try { return await RecognizeWinRt(pixels, w, h, scale, tag).ConfigureAwait(false); }
            finally { OneAtATime.Release(); }
        }

        /// <summary>Recognised text, one line per line or all on one line.</summary>
        public static async Task<string> GrabTextAsync(BitmapSource image, bool keepLineBreaks)
        {
            var r = await RecognizeAsync(image);
            return r.ToText(keepLineBreaks);
        }
    }
}
