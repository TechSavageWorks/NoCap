using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Media.Imaging;
using NoCap.Capture;

namespace NoCap.Editor
{
    /// <summary>One image in the editor (a tab): its pixels, markup, own undo history and where it is saved.</summary>
    internal sealed class EditorDocument
    {
        internal sealed class State
        {
            public BitmapSource Image;
            public List<Annotation> Items;
        }

        public BitmapSource Image;
        public List<Annotation> Items = new List<Annotation>();
        public readonly Stack<State> UndoStack = new Stack<State>();
        public readonly Stack<State> RedoStack = new Stack<State>();
        public string SavedHash;
        public string AnimatedGifPath;
        public string SavedPath;      // the image file (png/jpg/bmp), or null
        public string ProjectPath;    // the .nocap project, or null
        public string Title;
        public CaptureInfo Info;
        public bool Dirty;
        public bool Blank;            // the white "New image" the standalone editor starts with
        public double Zoom = -1;      // remembered per tab; -1 = not shown yet
        public bool FitMode = true;   // follows the window size (never above 100%) until the user zooms by hand

        public void RestoreHistory(ProjectFile.Data data)
        {
            Image = data.Image;
            Items = data.Items;
            Info = data.Info ?? Info;
            UndoStack.Clear();
            RedoStack.Clear();
            foreach (var state in data.Undo.Reverse()) UndoStack.Push(state);
            foreach (var state in data.Redo.Reverse()) RedoStack.Push(state);
        }

        public State Snapshot() => new State { Image = Image, Items = Items.Select(i => i.Clone()).ToList() };

        public string DisplayName
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(Title)) return Title;
                var p = SavedPath ?? ProjectPath;
                return p != null ? Path.GetFileNameWithoutExtension(p) : "Capture";
            }
        }

        public bool IsAt(string path) =>
            path != null && (string.Equals(SavedPath, path, System.StringComparison.OrdinalIgnoreCase) || string.Equals(ProjectPath, path, System.StringComparison.OrdinalIgnoreCase));
    }
}
