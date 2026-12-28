using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NoCap.Editor;
using NoCap.Ui;

namespace NoCap.Library
{
    /// <summary>
    /// What the library grid and the editor's recent strip do with a capture file: the picture as it looks now (an
    /// open editor tab's unsaved edits included), one DataObject for copy and for drag (a real file plus the picture),
    /// the shared right-click menu, Send to, Add to guide, rename and delete.
    /// </summary>
    internal static class CaptureFiles
    {
        // ---------------- the picture as it looks now ----------------

        /// <summary>True for a picture NoCap edits (an image file or a .nocap project), not a video or GIF.</summary>
        public static bool IsPicture(string path)
        {
            var k = LibraryItem.KindOf(path);
            return k == LibraryKind.Image || k == LibraryKind.Project;
        }

        /// <summary>True when the file is open in an editor tab with changes that aren't saved yet.</summary>
        public static bool IsEdited(string path) => EditorWindow.FindOpenDocument(path)?.Dirty == true;

        /// <summary>
        /// The picture as the user sees it: an open tab with unsaved changes renders those, a project renders its
        /// markup, otherwise the file itself. <paramref name="edited"/> is true when it differs from the file on disk
        /// (always for a project, which isn't a picture other apps can read).
        /// </summary>
        public static BitmapSource CurrentImage(string path, out bool edited)
        {
            var doc = EditorWindow.FindOpenDocument(path);
            if (doc != null && doc.Dirty) { edited = true; return EditorWindow.RenderDocument(doc); }
            if (ProjectFile.IsProject(path))
            {
                edited = true;
                var data = ProjectFile.Load(path);
                return EditorWindow.RenderDocument(new EditorDocument { Image = data.Image, Items = data.Items });
            }
            edited = false;
            return LibraryService.LoadForEditor(path);
        }

        // ---------------- copy and drag ----------------

        /// <summary>Copy, never move: dragging out leaves the capture where it is.</summary>
        public static DragDropEffects DragEffects => DragDropEffects.Copy;

        /// <summary>Where an edited or unsaved picture is written so it can be dropped as a file.</summary>
        public static string DragFolder => Path.Combine(Path.GetTempPath(), "NoCap", "drag");

        /// <summary>
        /// Both operations offer FileDrop with real files (the saved capture, or the edited version
        /// written as a PNG named after it under %TEMP%\NoCap\drag), and on the clipboard for a single picture also Bitmap,
        /// DeviceIndependentBitmap and "PNG". Chats, mail, Word, Paint and browsers take the picture; Explorer and the
        /// desktop take the file.
        /// </summary>
        public static DataObject BuildData(IList<string> paths, bool forDrag = false)
        {
            var data = new DataObject();
            var files = new List<string>();
            BitmapSource single = null;
            var existing = (paths ?? new string[0]).Where(p => !string.IsNullOrEmpty(p) && File.Exists(p)).ToList();
            CleanDragFolder();
            foreach (var p in existing)
            {
                if (!IsPicture(p)) { files.Add(p); continue; }
                try
                {
                    var image = CurrentImage(p, out bool edited);
                    files.Add(edited ? ExportForDrag(image, Path.GetFileNameWithoutExtension(p)) : p);
                    // WebView drop targets can interpret a mixed file/image drag as pasted pixels.
                    if (!forDrag && existing.Count == 1) single = image;
                }
                catch (Exception ex)
                {
                    Log.Warn("Drag/copy picture for " + p + ": " + ex.Message);
                    if (!ProjectFile.IsProject(p)) files.Add(p);
                }
            }
            if (files.Count > 0)
            {
                data.SetData(DataFormats.FileDrop, files.ToArray());
                // the shell's single-file formats (older drop targets read these instead of CF_HDROP) and the
                // "copy, don't move" hint Explorer and the desktop read before they pick an effect
                data.SetData("FileNameW", ZeroEnded(Encoding.Unicode.GetBytes(files[0]), 2), false);
                data.SetData("FileName", ZeroEnded(Encoding.Default.GetBytes(files[0]), 1), false);
                data.SetData(PreferredDropEffect, new MemoryStream(BitConverter.GetBytes((int)DragDropEffects.Copy)), false);
            }
            if (single != null) AddPicture(data, single);
            return data;
        }

        /// <summary>CFSTR_PREFERREDDROPEFFECT: tells Explorer, the desktop and Outlook a drop copies.</summary>
        public const string PreferredDropEffect = "Preferred DropEffect";

        private static MemoryStream ZeroEnded(byte[] text, int zeros)
        {
            var ms = new MemoryStream(text.Length + zeros);
            ms.Write(text, 0, text.Length);
            for (int i = 0; i < zeros; i++) ms.WriteByte(0);
            ms.Position = 0;
            return ms;
        }

        /// <summary>Adds a picture as "PNG" (keeps transparency), Bitmap and DeviceIndependentBitmap (flattened on white).</summary>
        public static void AddPicture(DataObject data, BitmapSource image)
        {
            var png = new MemoryStream();
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(image));
            enc.Save(png);
            png.Position = 0;
            data.SetData("PNG", png, false);
            // Opaque screen captures can go directly into the DIB without drawing them again.
            var flat = image.Format == PixelFormats.Bgr32 || image.Format == PixelFormats.Bgr24
                ? image : Flatten(image);
            data.SetData(DataFormats.Bitmap, flat, false); // no .NET-only extras (System.Drawing.Bitmap) that other apps can't read
            data.SetData(DataFormats.Dib, Dib(flat), false);
        }

        /// <summary>The edited version as a PNG named after the capture (a number is added when that name is taken by another drag).</summary>
        public static string ExportForDrag(BitmapSource image, string name)
        {
            Directory.CreateDirectory(DragFolder);
            string stem = SafeName(name);
            string path = Path.Combine(DragFolder, stem + ".png");
            for (int i = 2; File.Exists(path) && !TryDelete(path); i++) path = Path.Combine(DragFolder, stem + " (" + i + ").png");
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(image));
            using (var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read)) enc.Save(fs);
            return path;
        }

        private static string SafeName(string name)
        {
            name = string.IsNullOrWhiteSpace(name) ? "Capture" : name.Trim();
            foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
            return name.Length > 120 ? name.Substring(0, 120) : name;
        }

        private static bool TryDelete(string path)
        {
            try { File.Delete(path); return true; } catch (Exception) { return false; }
        }

        /// <summary>Drag copies older than a day are removed (a drop target may still be reading a recent one).</summary>
        private static void CleanDragFolder()
        {
            try
            {
                if (!Directory.Exists(DragFolder)) return;
                foreach (var f in Directory.GetFiles(DragFolder))
                    if ((DateTime.UtcNow - File.GetLastWriteTimeUtc(f)).TotalHours > 24) TryDelete(f);
            }
            catch (Exception ex) { Log.Warn("Drag folder clean-up: " + ex.Message); }
        }

        private static BitmapSource Flatten(BitmapSource image)
        {
            int w = image.PixelWidth, h = image.PixelHeight;
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, w, h));
                dc.DrawImage(image, new Rect(0, 0, w, h));
            }
            var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            var conv = new FormatConvertedBitmap(rtb, PixelFormats.Bgra32, null, 0);
            conv.Freeze();
            return conv;
        }

        /// <summary>A packed DIB (BITMAPINFOHEADER and bottom-up 32-bit rows), the format Paint and Office read.</summary>
        private static MemoryStream Dib(BitmapSource image)
        {
            int w = image.PixelWidth, h = image.PixelHeight, stride = w * 4;
            var px = new byte[stride * h];
            new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0).CopyPixels(px, stride, 0);
            var ms = new MemoryStream(40 + px.Length);
            var bw = new BinaryWriter(ms);
            bw.Write(40); bw.Write(w); bw.Write(h); bw.Write((short)1); bw.Write((short)32);
            bw.Write(0); bw.Write(px.Length); bw.Write(2835); bw.Write(2835); bw.Write(0); bw.Write(0);
            for (int y = h - 1; y >= 0; y--) bw.Write(px, y * stride, stride);
            bw.Flush();
            ms.Position = 0;
            return ms;
        }

        /// <summary>Copies files and, for one picture, image formats. False when it stayed busy.</summary>
        public static bool Copy(IList<string> paths)
        {
            var data = BuildData(paths);
            if (data.GetDataPresent("PNG", false))
                return NoCap.Ui.TextClipboard.PublishPicture(data, data.GetData(DataFormats.FileDrop) as string[]);
            for (int i = 0; i < 8; i++)
            {
                try { Clipboard.SetDataObject(data, true); return true; }
                catch (System.Runtime.InteropServices.ExternalException) { Thread.Sleep(60 + i * 40); }
            }
            return false;
        }

        /// <summary>True while a capture is being dragged out (the recent strip and the library hold their refreshes until it ends).</summary>
        public static bool IsDragging { get; private set; }

        /// <summary>Raised on the UI thread when a drag out ends, whatever the drop did.</summary>
        public static event Action DragEnded;

        /// <summary>What the last drag out did (self-test and log): the formats offered, the files and the effect the drop target reported.</summary>
        internal sealed class DragReport
        {
            public string[] Formats = new string[0];
            public string[] Files = new string[0];
            public DragDropEffects Result;
            public string Error;
            public DateTime Ended;
            // the card that follows the pointer (v0.1.14)
            public bool PreviewShown, PreviewAccepted, PreviewOffPointer, PreviewClosed, SourceDimmed, PreviewIsItem;
            public int PreviewMoves, PreviewCount;
            public double PreviewDistance;
            public string PreviewTitle, PreviewError;
        }

        /// <summary>How see-through the dragged thumbnails get while they're being dragged out (they're "lifted" onto the card).</summary>
        public const double DraggedOpacity = 0.5;

        internal static DragReport LastDrag { get; private set; }

        /// <summary>
        /// Drags the files out (copy, never move). Call once the mouse has moved past the system drag distance, from a
        /// mouse handler on the UI thread while the left button is still down. The OLE drag loop runs here until the
        /// drop; the source keeps no mouse capture (OLE takes it). Returns the effect the drop target reported.
        /// A card with the thumbnail (<paramref name="thumb"/>, else the first picture inside <paramref name="source"/>)
        /// follows the pointer, and the <paramref name="dim"/> elements (else the source) fade while they're dragged.
        /// </summary>
        public static DragDropEffects StartDrag(DependencyObject source, IList<string> paths, IEnumerable<UIElement> dim = null, ImageSource thumb = null)
        {
            if (IsDragging) return DragDropEffects.None;
            var report = new DragReport();
            DataObject data;
            try { data = BuildData(paths, forDrag: true); }
            catch (Exception ex) { Log.Warn("Drag out failed: " + ex.Message); report.Error = ex.Message; LastDrag = report; return DragDropEffects.None; }
            report.Formats = data.GetFormats(false);
            report.Files = data.GetData(DataFormats.FileDrop) as string[] ?? new string[0];
            if (report.Formats.Length == 0) { LastDrag = report; return DragDropEffects.None; }
            IsDragging = true;
            // The card lives on its own UI thread and follows the pointer by itself (DragPreview); the drag's feedback
            // only tells it whether the drop is taken. Making it doesn't wait, and an error in it never touches the drag.
            DragPreview preview = DragPreview.TryCreate(thumb ?? FindThumb(source), report.Files.Length > 0 ? report.Files : paths.ToArray(), Snapshot(source as FrameworkElement));
            preview?.Show();
            void Card(bool? accepting)
            {
                try { if (accepting.HasValue) preview?.SetAccepting(accepting.Value); }
                catch (Exception ex) { report.PreviewError = ex.Message; }
            }
            var faded = new List<(UIElement Element, object Local)>();
            GiveFeedbackEventHandler feedback = (s, e) => Card(e.Effects != DragDropEffects.None);
            QueryContinueDragEventHandler follow = (s, e) => Card(null);
            try
            {
                if (Mouse.Captured != null) Mouse.Capture(null); // a pressed button or a captured tile lets go; OLE tracks the mouse from here
                foreach (var el in (dim ?? new[] { source as UIElement }).Where(x => x != null).Distinct())
                {
                    faded.Add((el, el.ReadLocalValue(UIElement.OpacityProperty)));
                    el.Opacity = DraggedOpacity;
                }
                report.SourceDimmed = faded.Count > 0;
                if (source is UIElement || source is ContentElement)
                {
                    DragDrop.AddGiveFeedbackHandler(source, feedback);
                    DragDrop.AddQueryContinueDragHandler(source, follow);
                }
                report.Result = DragDrop.DoDragDrop(source, data, DragEffects);
                Log.Info("Drag out: " + report.Files.Length + " file(s), offered " + string.Join(", ", report.Formats) + "; drop target answered " + report.Result + (preview == null ? "; no card" + (report.PreviewError != null ? " (" + report.PreviewError + ")" : "") : "; card shown"));
            }
            catch (Exception ex) { report.Error = ex.Message; Log.Warn("Drag out failed: " + ex); }
            finally
            {
                try
                {
                    if (source is UIElement || source is ContentElement)
                    {
                        DragDrop.RemoveGiveFeedbackHandler(source, feedback);
                        DragDrop.RemoveQueryContinueDragHandler(source, follow);
                    }
                    foreach (var f in faded)
                    {
                        if (f.Local == DependencyProperty.UnsetValue) f.Element.ClearValue(UIElement.OpacityProperty);
                        else f.Element.SetValue(UIElement.OpacityProperty, f.Local);
                    }
                    if (preview != null)
                    {
                        preview.Dispose(); // joins the card's thread, so what it recorded is final
                        var handle0 = preview.Handle;
                        report.PreviewShown = preview.Shown;
                        report.PreviewIsItem = preview.IsItem;
                        report.PreviewMoves = preview.Moves;
                        report.PreviewAccepted = preview.EverAccepted;
                        report.PreviewOffPointer = preview.StayedOffPointer;
                        report.PreviewDistance = preview.LastDistance;
                        report.PreviewCount = preview.Count;
                        report.PreviewTitle = preview.Title;
                        report.PreviewError = report.PreviewError ?? preview.Error;
                        report.PreviewClosed = handle0 != IntPtr.Zero && !DragPreview.IsWindow(handle0);
                    }
                }
                catch (Exception ex) { Log.Warn("Drag clean-up: " + ex.Message); }
                IsDragging = false;
                report.Ended = DateTime.Now;
                LastDrag = report;
                try { DragEnded?.Invoke(); } catch (Exception ex) { Log.Warn("Drag end listener failed: " + ex.Message); }
            }
            return report.Result;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vk);

        /// <summary>
        /// Ctrl and Shift as they are on the keyboard right now. WPF's Keyboard.Modifiers only follows keys its own
        /// focused window saw, so a Ctrl+click on a window that isn't active yet (the library or the editor, from
        /// Explorer) read as a plain click.
        /// </summary>
        internal static ModifierKeys HeldModifiers()
        {
            var m = Keyboard.Modifiers;
            try
            {
                if ((GetAsyncKeyState(0x11) & 0x8000) != 0) m |= ModifierKeys.Control;
                if ((GetAsyncKeyState(0x10) & 0x8000) != 0) m |= ModifierKeys.Shift;
            }
            catch (Exception) { }
            return m;
        }

        /// <summary>
        /// The dragged thumbnail as it looks on screen right now (taken before it fades), its size and where the
        /// pointer holds it, so the drag can show the thumbnail itself moving. Null when it can't be pictured.
        /// </summary>
        internal static DragItem Snapshot(FrameworkElement e)
        {
            try
            {
                if (e == null || !e.IsVisible || e.ActualWidth < 8 || e.ActualHeight < 8 || PresentationSource.FromVisual(e) == null) return null;
                double w = e.ActualWidth, h = e.ActualHeight;
                var dpi = VisualTreeHelper.GetDpi(e);
                int pw = (int)Math.Ceiling(w * dpi.DpiScaleX), ph = (int)Math.Ceiling(h * dpi.DpiScaleY);
                if (pw * (long)ph > 4000L * 4000L) return null;
                var dv = new DrawingVisual();
                using (var dc = dv.RenderOpen()) dc.DrawRectangle(new VisualBrush(e) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top }, null, new Rect(0, 0, w, h));
                var rtb = new RenderTargetBitmap(pw, ph, 96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32);
                rtb.Render(dv);
                rtb.Freeze();
                return new DragItem { Picture = rtb, Size = new Size(w, h), Grab = Mouse.GetPosition(e) };
            }
            catch (Exception ex) { Log.Warn("Drag picture: " + ex.Message); return null; }
        }

        /// <summary>The first picture shown inside the dragged element (a library tile's or a recent capture's thumbnail).</summary>
        internal static ImageSource FindThumb(DependencyObject root)
        {
            if (root == null) return null;
            if (root is Image img && img.Source != null) return img.Source;
            if (!(root is Visual) && !(root is System.Windows.Media.Media3D.Visual3D)) return null;
            int n = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < n; i++)
            {
                var found = FindThumb(VisualTreeHelper.GetChild(root, i));
                if (found != null) return found;
            }
            return null;
        }

        // ---------------- send to and guides ----------------

        /// <summary>What Send to destinations get for a file: its picture as it looks now.</summary>
        public static EditorContext ContextFor(string path, Window owner)
        {
            var image = CurrentImage(path, out bool edited);
            return new EditorContext { Image = image, SavedPath = edited ? null : path, Title = Path.GetFileNameWithoutExtension(path), Owner = owner };
        }

        /// <summary>The Send to destinations available now (the editor's list, so both menus always match).</summary>
        public static List<SendToAction> SendToActions() => EditorExtensions.SendTo.Where(a =>
        {
            try { return a.Run != null && (a.IsAvailable == null || a.IsAvailable()); }
            catch (Exception ex) { Log.Warn("Send to '" + a.Label + "' check failed: " + ex.Message); return false; }
        }).ToList();

        /// <summary>The guide builder's "Add as a guide step" (null when guides aren't set up).</summary>
        public static SendToAction GuideAction => EditorExtensions.SendTo.FirstOrDefault(a => a.Label == NoCapApp.GuideSendToLabel && a.Run != null);

        public static void SendTo(SendToAction a, string path, Window owner)
        {
            try { a.Run(ContextFor(path, owner)); }
            catch (Exception ex) { Log.Error("Send to " + a.Label + " failed", ex); NcDialog.Error(owner, "Couldn't send to " + a.Label, path, ex); }
        }

        /// <summary>Adds each picture as the next step of the open (or a new) guide.</summary>
        public static void AddToGuide(IEnumerable<string> paths, Window owner)
        {
            var a = GuideAction;
            if (a == null) return;
            foreach (var p in paths.Where(IsPicture).Where(File.Exists)) SendTo(a, p, owner);
        }

        // ---------------- rename and delete ----------------

        /// <summary>Quiet, keyboard-accessible action on an individual capture thumbnail.</summary>
        internal static Button MakeDeleteButton(Action delete)
        {
            var button = new Button
            {
                Content = Icons.Make(EditorIcons.Delete, 13),
                Style = (Style)Application.Current.Resources["Nc.Button"],
                Width = 24, Height = 24, MinWidth = 0, MinHeight = 0, Padding = new Thickness(0),
                Margin = new Thickness(0, 0, 3, 3), HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom,
            };
            button.Click += (s, e) => { e.Handled = true; delete(); };
            return button;
        }

        internal static void NameDeleteButton(Button button, string name)
        {
            System.Windows.Automation.AutomationProperties.SetName(button, "Delete " + name);
            button.ToolTip = "Move " + name + " to the Recycle Bin";
        }

        /// <summary>Asks before moving captures to the Recycle Bin (the library's own wording).</summary>
        public static bool ConfirmDelete(Window owner, IList<string> paths)
        {
            if (paths == null || paths.Count == 0) return false;
            var names = paths.Select(Path.GetFileName).ToList();
            string what = names.Count == 1 ? names[0] : names.Count + " captures";
            string list = names.Count == 1 ? null : string.Join("\n", names.Take(12)) + (names.Count > 12 ? "\n… and " + (names.Count - 12) + " more" : "");
            return NcDialog.Ask(owner, "Move " + what + " to the Recycle Bin?", "You can restore " + (names.Count == 1 ? "it" : "them") + " from the Recycle Bin. Tags and favourites for " + (names.Count == 1 ? "it" : "them") + " are removed from the library.", list, "Move to Recycle Bin", "Cancel", true, DialogKind.Confirm) == true;
        }

        /// <summary>Moves the files to the Recycle Bin and forgets them in the library. False (with the reason) when some are still there.</summary>
        public static bool Delete(Window owner, IList<string> paths, LibraryIndex index, out string error)
        {
            var handle = owner != null ? new WindowInteropHelper(owner).Handle : IntPtr.Zero;
            bool ok = LibraryNative.DeleteToRecycleBin(paths, handle, true, out error);
            (index ?? LibraryService.Index).Remove(paths.Where(p => !File.Exists(p)));
            return ok;
        }

        /// <summary>Renames a capture (same rules as the library's name box) and moves open editor tabs with it. Null when it worked, otherwise why not.</summary>
        public static string Rename(string path, string newName, string root, LibraryIndex index, out string newPath)
        {
            newPath = path;
            index = index ?? LibraryService.Index;
            var item = index.Find(path) ?? index.Record(path, null, root);
            if (item == null) return "That file isn't there any more.";
            string err = index.Rename(item, newName);
            if (err != null) return err;
            newPath = item.Path;
            EditorWindow.FileMoved(path, newPath);
            return null;
        }

        // ---------------- the shared right-click menu ----------------

        /// <summary>What the menu acts on, and how this place opens, copies, renames and deletes.</summary>
        internal sealed class MenuTarget
        {
            public IList<string> Paths;
            public Window Owner;
            public Action Open;
            public string OpenLabel = "Open in editor";
            public Action Copy;
            public Action ShowInFolder;
            public Action Rename;      // null: greyed (several selected)
            public Action Delete;
            public bool Favourite;                // every capture in Paths is a favourite: the item offers to take them off
            public Action<bool> SetFavourite;      // null: no favourite item
        }

        /// <summary>Open in editor, Copy, Send to, Show in folder, Rename, Add to / Remove from favourites, Add to guide, Delete.</summary>
        public static ContextMenu BuildMenu(MenuTarget t)
        {
            var m = NcMenu.Create("Capture menu");
            var paths = t.Paths ?? new string[0];
            bool any = paths.Count > 0, one = paths.Count == 1;
            bool pictures = any && paths.All(IsPicture);
            NcMenu.Item(m, "open", t.OpenLabel, t.Open, "Enter", null, any && t.Open != null);
            NcMenu.Item(m, "copy", "_Copy", t.Copy, "Ctrl+C", Icons.Copy, any && t.Copy != null);
            var send = NcMenu.Sub(m, "sendto", "Send _to", EditorIcons.Send);
            var actions = one && pictures ? SendToActions() : new List<SendToAction>();
            send.IsEnabled = actions.Count > 0;
            string group = null;
            foreach (var a in actions)
            {
                if (group != null && (a.Group ?? "") != group) NcMenu.Separator(send);
                group = a.Group ?? "";
                var action = a;
                var mi = NcMenu.Item(send, "send:" + a.Label, a.Label, () => SendTo(action, paths[0], t.Owner), null, GlyphData(a.Glyph));
                try
                {
                    var img = a.Image?.Invoke();
                    if (img != null) mi.Icon = new Image { Source = img, Width = 16, Height = 16 };
                }
                catch (Exception ex) { Log.Warn("Send to icon for '" + a.Label + "' failed: " + ex.Message); }
            }
            NcMenu.Item(m, "folder", "Show in _folder", t.ShowInFolder, null, Icons.Folder, one && t.ShowInFolder != null);
            NcMenu.Separator(m);
            NcMenu.Item(m, "rename", "_Rename…", t.Rename, "F2", null, one && t.Rename != null);
            if (t.SetFavourite != null)
            {
                bool fav = t.Favourite;
                NcMenu.Item(m, "favourite", fav ? "Remove from fa_vourites" : "Add to fa_vourites", () => t.SetFavourite(!fav), null, Icons.Star, any);
            }
            var guide = NcMenu.Item(m, "guide", "Add to _guide", () => AddToGuide(paths, t.Owner), null, Icons.Step, pictures);
            if (GuideAction == null) guide.Visibility = Visibility.Collapsed;
            NcMenu.Separator(m);
            NcMenu.Item(m, "delete", "_Delete", t.Delete, "Del", EditorIcons.Delete, any && t.Delete != null);
            if (any && t.Delete != null)
            {
                // The popup owns key events while open; the gesture text does not bind a shortcut.
                m.PreviewKeyDown += (s, e) =>
                {
                    if (e.Key != Key.Delete || Keyboard.Modifiers != ModifierKeys.None) return;
                    e.Handled = true;
                    if (e.IsRepeat) return;
                    m.IsOpen = false;
                    m.Dispatcher.BeginInvoke(t.Delete, System.Windows.Threading.DispatcherPriority.Input);
                };
            }
            return m;
        }

        internal static string GlyphData(string glyph)
        {
            if (string.IsNullOrEmpty(glyph)) return null;
            var f = typeof(Icons).GetField(glyph) ?? typeof(EditorIcons).GetField(glyph);
            return f?.GetValue(null) as string;
        }
    }
}
