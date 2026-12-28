using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
using NoCap.Capture;

namespace NoCap.Editor
{
    /// <summary>The finished image and where it came from, handed to a "Send to" destination.</summary>
    internal sealed class EditorContext
    {
        public BitmapSource Image { get; set; }        // rendered with all markup
        public string SavedPath { get; set; }          // last saved file, or null
        public string Title { get; set; }
        public CaptureInfo Info { get; set; }          // may be null (opened from a file)
        public Window Owner { get; set; }
    }

    /// <summary>A destination in the editor's Send to menu (print, email, Word, open with ...).</summary>
    internal sealed class SendToAction
    {
        public string Label { get; set; }
        public string Group { get; set; } = "";          // menu section, e.g. "Office", "Open with"
        public string Glyph { get; set; }               // optional Ui/Icons key
        public Func<System.Windows.Media.ImageSource> Image { get; set; } // optional real icon (e.g. the app's own), used before Glyph
        public Func<bool> IsAvailable { get; set; } = () => true;
        public Action<EditorContext> Run { get; set; }
    }

    /// <summary>Hooks other areas register at startup so the editor doesn't depend on them directly.</summary>
    internal static class EditorExtensions
    {
        /// <summary>Destinations for the Send to menu. Output registers these.</summary>
        public static readonly List<SendToAction> SendTo = new List<SendToAction>();

        /// <summary>Finds emails, IP and MAC addresses, serials and similar in an image; returns pixel rectangles. Null when text recognition isn't available (Windows 7/8.1).</summary>
        public static Func<BitmapSource, Task<IList<Rect>>> SmartRedact { get; set; }

        /// <summary>Recognises the text in an image. Null when not available.</summary>
        public static Func<BitmapSource, Task<NoCap.Text.OcrResult>> GrabText { get; set; }

        public static Func<string, Window, Task<bool>> EditGif { get; set; }

        /// <summary>Called after the editor saves a file (path, info) so the library can index it.</summary>
        public static Action<string, CaptureInfo> Saved { get; set; }

        /// <summary>The guide builder, for the toolbar's Guide button (set by NoCapApp). Null hides the button.</summary>
        public static EditorGuides Guides { get; set; }
    }

    /// <summary>The guide the editor's picture would go to: the collecting guide, else the last one opened.</summary>
    internal sealed class EditorGuideTarget
    {
        public string Title { get; set; }
        public int Steps { get; set; }
        public bool Collecting { get; set; }
    }

    /// <summary>What the editor's Guide button can do with the guide builder (Guides/GuideHost fills these in).</summary>
    internal sealed class EditorGuides
    {
        /// <summary>The open guide a picture would be added to, or null when no guide is open.</summary>
        public Func<EditorGuideTarget> Target { get; set; }
        /// <summary>Adds the picture as the next step of the open guide; returns the new step's number (0 = nothing added).</summary>
        public Func<EditorContext, int> AddStep { get; set; }
        /// <summary>Starts a new guide whose first step is the picture, and shows it.</summary>
        public Action<EditorContext> NewGuideWith { get; set; }
        /// <summary>Brings the open guide's window forward.</summary>
        public Action ShowTarget { get; set; }
        /// <summary>Turns "new captures become steps of the open guide" on or off.</summary>
        public Action<bool> SetCollecting { get; set; }
        /// <summary>Opens the list of every guide and template.</summary>
        public Action ShowAll { get; set; }
        /// <summary>Templates a guide can start from: NoCap's own, then the user's.</summary>
        public Func<List<EditorGuideTemplate>> Templates { get; set; }
        /// <summary>Starts a guide from the template with this id, with the picture as its first filled step.</summary>
        public Action<string, EditorContext> FromTemplate { get; set; }
        /// <summary>Starts recording a guide from what you do (true: into the open guide); the window passed is minimised meanwhile.</summary>
        public Action<bool, System.Windows.Window> Record { get; set; }
        /// <summary>True while a guide is being recorded.</summary>
        public Func<bool> Recording { get; set; }
        /// <summary>Finishes the recording and opens the guide.</summary>
        public Action FinishRecording { get; set; }
    }

    /// <summary>A guide template as the editor's Guide menu lists it.</summary>
    internal sealed class EditorGuideTemplate
    {
        public string Id { get; set; }
        public string Title { get; set; }
        public bool BuiltIn { get; set; }
    }
}
