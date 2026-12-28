using System.Collections.Generic;
using System.Linq;
using System.Windows;

namespace NoCap.Text
{
    /// <summary>One recognised word with its bounding box in image pixels.</summary>
    public sealed class OcrWord
    {
        public string Text { get; set; } = "";
        public Rect Bounds { get; set; }

        public OcrWord() { }
        public OcrWord(string text, Rect bounds) { Text = text ?? ""; Bounds = bounds; }
        public override string ToString() => Text;
    }

    /// <summary>A line of words, left to right (or in reading order for the language).</summary>
    public sealed class OcrLine
    {
        public List<OcrWord> Words { get; } = new List<OcrWord>();
        /// <summary>The line as the recognizer returned it (no spaces between words for CJK languages).</summary>
        public string Text { get; set; } = "";

        public Rect Bounds
        {
            get
            {
                var r = Rect.Empty;
                foreach (var w in Words) r.Union(w.Bounds);
                return r;
            }
        }

        public override string ToString() => Text;
    }

    /// <summary>What text recognition found in an image. Rectangles are in the source image's pixels.</summary>
    public sealed class OcrResult
    {
        public List<OcrLine> Lines { get; } = new List<OcrLine>();
        public string Language { get; set; } = "";

        public IEnumerable<OcrWord> Words => Lines.SelectMany(l => l.Words);

        /// <summary>The text with one line per recognised line, or all on one line.</summary>
        public string ToText(bool keepLineBreaks) =>
            string.Join(keepLineBreaks ? "\r\n" : " ", Lines.Select(l => l.Text).Where(t => !string.IsNullOrWhiteSpace(t)));

        public override string ToString() => ToText(true);
    }
}
