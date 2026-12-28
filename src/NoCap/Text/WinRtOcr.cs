using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using System.Windows;
using WinGlobal = Windows.Globalization;
using WinImaging = Windows.Graphics.Imaging;
using WinOcr = Windows.Media.Ocr;

namespace NoCap.Text
{
    /// <summary>
    /// The only class that touches Windows Runtime types (Windows.Media.Ocr). It is compiled against the
    /// Windows SDK contract metadata (Microsoft.Windows.SDK.Contracts, compile-time only) and the types resolve
    /// from Windows itself at run time, so NoCap stays one EXE. Never call it directly: go through
    /// <see cref="TextRecognizer"/>, which checks the Windows version first so the JIT never compiles a method
    /// that names a WinRT type on Windows 7 or 8.1.
    /// </summary>
    internal static class WinRtOcr
    {
        private static readonly object Gate = new object();
        private static WinOcr.OcrEngine _engine;
        private static string _engineTag;

        public static uint MaxImageDimension => WinOcr.OcrEngine.MaxImageDimension;

        /// <summary>BCP-47 tag and display name of every installed OCR language.</summary>
        public static List<KeyValuePair<string, string>> Languages() =>
            WinOcr.OcrEngine.AvailableRecognizerLanguages
                .Select(l => new KeyValuePair<string, string>(l.LanguageTag, string.IsNullOrWhiteSpace(l.DisplayName) ? l.LanguageTag : l.DisplayName))
                .ToList();

        private static WinOcr.OcrEngine Engine(string tag)
        {
            lock (Gate)
            {
                tag = tag ?? "";
                if (_engine != null && _engineTag == tag) return _engine;
                WinOcr.OcrEngine engine = null;
                if (tag.Length > 0)
                {
                    try
                    {
                        var lang = new WinGlobal.Language(tag);
                        if (WinOcr.OcrEngine.IsLanguageSupported(lang)) engine = WinOcr.OcrEngine.TryCreateFromLanguage(lang);
                    }
                    catch (Exception ex) { Log.Warn("OCR language " + tag + " unavailable: " + ex.Message); }
                }
                if (engine == null) engine = WinOcr.OcrEngine.TryCreateFromUserProfileLanguages();
                if (engine == null)
                {
                    var first = WinOcr.OcrEngine.AvailableRecognizerLanguages.FirstOrDefault();
                    if (first != null) engine = WinOcr.OcrEngine.TryCreateFromLanguage(first);
                }
                _engine = engine;
                _engineTag = tag;
                return engine;
            }
        }

        /// <summary>Recognises 32-bit BGRA pixels. Rectangles are divided by <paramref name="scale"/> to map back to the caller's image.</summary>
        public static async Task<OcrResult> RecognizeAsync(byte[] bgra, int width, int height, double scale, string tag)
        {
            var engine = Engine(tag) ?? throw new InvalidOperationException("No text recognition language is installed in Windows.");
            WinOcr.OcrResult found;
            using (var bitmap = WinImaging.SoftwareBitmap.CreateCopyFromBuffer(bgra.AsBuffer(), WinImaging.BitmapPixelFormat.Bgra8, width, height, WinImaging.BitmapAlphaMode.Premultiplied))
            {
                found = await engine.RecognizeAsync(bitmap).AsTask().ConfigureAwait(false);
            }
            var result = new OcrResult { Language = engine.RecognizerLanguage?.LanguageTag ?? "" };
            if (found == null) return result;
            foreach (var line in found.Lines)
            {
                var l = new OcrLine { Text = line.Text ?? "" };
                foreach (var word in line.Words)
                {
                    var b = word.BoundingRect;
                    l.Words.Add(new OcrWord(word.Text, new Rect(b.X / scale, b.Y / scale, b.Width / scale, b.Height / scale)));
                }
                result.Lines.Add(l);
            }
            return result;
        }
    }
}
