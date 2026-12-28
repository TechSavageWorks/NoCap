using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using NoCap.Editor;
using NoCap.Library;
using NoCap.Text;

namespace NoCap
{
    /// <summary>Library and text recognition: grab text, smart redact, the library window and its capture hooks.</summary>
    internal sealed partial class NoCapApp
    {
        /// <summary>Opens the library (Start menu "NoCap Library"); a second launch hands it to the running NoCap.</summary>
        internal const string LibraryArgument = "--library";
        internal const string OpenLibraryRequest = "::open-library";

        partial void InitLibrary()
        {
            TextRecognizer.PreferredLanguage = () => Settings?.OcrLanguage ?? "";
            ActionHandlers[CaptureAction.OpenLibrary] = () => LibraryWindow.ShowFor(this);
            Editor.EditorWindow.OpenLibrary = () => LibraryWindow.ShowFor(this); // the editor toolbar's Library button
            var args = Environment.GetCommandLineArgs();
            if (args.Contains(LibraryArgument) && !args.Contains("--self-test"))
                Dispatcher.BeginInvoke(new Action(() => LibraryWindow.ShowFor(this)), System.Windows.Threading.DispatcherPriority.ApplicationIdle);

            // Windows 10+ with an OCR language only; on Windows 7/8.1 these stay unset and every text feature is hidden.
            if (TextRecognizer.IsAvailable)
            {
                ActionHandlers[CaptureAction.GrabText] = () => GrabTextAction.Run(this);
                EditorExtensions.GrabText = TextRecognizer.RecognizeAsync;
                EditorExtensions.SmartRedact = async image =>
                {
                    var result = await TextRecognizer.RecognizeAsync(image);
                    return (IList<Rect>)SmartRedactor.FindRects(result, 3, image.PixelWidth, image.PixelHeight);
                };
            }
            else Log.Info("Text recognition off: " + TextRecognizer.UnavailableReason);

            CapturePipeline.Captured += (path, info) => LibraryService.Record(path, info, Settings.EffectiveCaptureFolder, lookUpWindow: true);
            EditorExtensions.Saved += (path, info) => LibraryService.Record(path, info, Settings.EffectiveCaptureFolder, lookUpWindow: false);
            LibraryService.OpenProject = path =>
            {
                if (!Editor.ProjectFile.IsProject(path)) return false;
                Editor.EditorWindow.OpenPath(path, Settings, SaveSettingsSoon);
                return true;
            };
            Exit += (s, e) => LibraryService.Flush();
        }
    }
}
