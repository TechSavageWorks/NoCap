using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NoCap.Editor;
using NoCap.Library;
using NoCap.Themes;
using NoCap.Ui;

namespace NoCap
{
    // v0.1.10: right-click menus in the editor, the recent strip and the library; dragging captures out; sideways wheel on the recent strip.
    internal static partial class SelfTest
    {
        [DllImport("user32.dll", EntryPoint = "SendMessageW")] private static extern IntPtr MenusSendMessage(IntPtr hWnd, int msg, IntPtr wp, IntPtr lp);

        private static void TestContextMenus(AppSettings settings)
        {
            string work = WorkDir("menus");
            string oldFolder = settings.CaptureFolder;
            bool oldRecent = settings.EditorShowRecent;
            double oldHeight = settings.EditorRecentHeight;
            string captures = Path.Combine(work, "captures");
            Directory.CreateDirectory(captures);
            settings.CaptureFolder = captures; // the recent strip and drags use these files, not the README sample folder
            settings.EditorShowRecent = true;
            settings.EditorRecentHeight = 70;
            EditorWindow editor = null;
            try
            {
                var files = MenusSampleFiles(captures, 24);
                editor = new EditorWindow(SampleImage(480, 320), null, "Menus", settings, null)
                {
                    WindowStartupLocation = WindowStartupLocation.Manual, Left = 20, Top = 20, Width = 900, Height = 640, ShowActivated = false,
                };
                editor.Show();
                Pump(); editor.UpdateLayout();
                MenusCanvas(editor);
                MenusCommands(editor);
                MenusDragData(editor, files, work);
                MenusRecent(editor, files);
                MenusRecentResize(editor);
                MenusLibrary(settings, files, work);
                MenusOpenClipboard(editor, files);
            }
            finally
            {
                editor?.DiscardAndClose();
                Pump();
                settings.CaptureFolder = oldFolder;
                settings.EditorShowRecent = oldRecent;
                settings.EditorRecentHeight = oldHeight;
                ThemeManager.Apply(ThemeManager.Dark);
            }
        }

        /// <summary>Resizing the strip resizes the thumbnails in it, bigger and smaller, with none of them cut off.</summary>
        private static void MenusRecentResize(EditorWindow editor)
        {
            double before = editor.RecentHeight;
            try
            {
                foreach (double height in new[] { 200.0, 110.0, EditorWindow.MinRecentHeight, 150.0 })
                {
                    editor.SetRecentHeight(height, save: false); // as during a drag: no reload that would rebuild the strip
                    Pump(); editor.UpdateLayout();
                    var pictures = editor.RecentPictures;
                    double want = height - 18, room = editor.RecentScroller.ViewportHeight;
                    // a capture wider than 2.3 times its height stops at that width, so its picture is less tall
                    var off = pictures.Select(i => new { Got = i.ActualHeight, Want = want * Math.Min(1, 2.3 * i.Source.Height / i.Source.Width) }).Where(i => Math.Abs(i.Got - i.Want) >= 1).ToList();
                    Check(pictures.Count > 0 && off.Count == 0, "at a strip height of " + height + " px the recent thumbnails fill " + want + " px"
                        + (off.Count > 0 ? " (" + off.Count + " don't, the first is " + off[0].Got + " px instead of " + off[0].Want + ")" : " (" + pictures.Count + ")"));
                    double tallest = editor.RecentButtons.Select(b => b.DesiredSize.Height).DefaultIfEmpty(double.MaxValue).Max();
                    Check(tallest <= room + 0.5, "and none is cut off (" + tallest + " px in " + room + " px)");
                }
            }
            finally { editor.SetRecentHeight(before); Pump(); editor.UpdateLayout(); }
        }

        private static List<string> MenusSampleFiles(string folder, int count)
        {
            var list = new List<string>();
            for (int i = 0; i < count; i++)
            {
                string p = Path.Combine(folder, "Sample " + (i + 1).ToString("00") + ".png");
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(SampleImage(i % 3 == 0 ? 300 : 200, 120)));
                using (var fs = File.Create(p)) enc.Save(fs);
                File.SetLastWriteTimeUtc(p, DateTime.UtcNow.AddMinutes(-count + i)); // the last one is the newest
                list.Add(p);
            }
            return list;
        }

        /// <summary>Open image from clipboard, on the picture and shape menus: greyed without a picture, a new tab with one.</summary>
        private static void MenusOpenClipboard(EditorWindow editor, List<string> files)
        {
            editor.SetSelection(new Annotation[0]);
            ClipboardHelper.TrySetText("no picture here");
            Pump();
            var pic = editor.BuildCanvasMenu(new Point(10, 10), null);
            var item = NcMenu.Find(pic, "openclipboard");
            Check(item != null && !item.IsEnabled && ((string)item.Header).Replace("_", "") == "Open image from clipboard", "the picture menu has Open image from clipboard, greyed with only text on the clipboard");
            var small = SampleImage(130, 80);
            if (HoldClipboard(IntPtr.Zero))
            {
                System.Threading.Tasks.Task<(bool Copied, long Elapsed)> blocked;
                try
                {
                    blocked = CapturePipeline.StartClipboardCopy(small);
                    Thread.Sleep(250);
                }
                finally { ReleaseClipboard(); }
                Wait(blocked);
                Check(blocked.Result.Copied && ExternalImagePaste(130, 80),
                    "another app can paste after a temporary clipboard lock clears");
            }
            else Skip("clipboard contention test could not acquire its test lock");
            var source = SampleImage(3840, 2160);
            var clock = Stopwatch.StartNew();
            var transfer = CapturePipeline.StartClipboardCopy(source);
            Wait(transfer);
            bool published = transfer.Result.Copied;
            clock.Stop();
            var readBack = Clipboard.GetImage();
            Check(published && readBack?.PixelWidth == 3840 && readBack.PixelHeight == 2160 &&
                MatchPixel(source, readBack, 3, 3) && MatchPixel(source, readBack, 3, 2150),
                "persistent 4K clipboard transfer preserves dimensions, colors and orientation (" + clock.ElapsedMilliseconds + " ms)");
            if (!ClipboardHelper.TrySetImage(SampleImage(90, 70))) { Skip("Open image from clipboard: the clipboard is busy here"); return; }
            Pump();
            pic = editor.BuildCanvasMenu(new Point(10, 10), null);
            Check(MenusEnabled(pic, "openclipboard"), "it's on once a picture is copied");
            int tabs = editor.TabCount;
            MenusClick(pic, "openclipboard");
            for (int i = 0; i < 5; i++) Pump();
            Check(editor.TabCount == tabs + 1, "choosing it opens the clipboard picture as a new tab");
            try
            {
                Clipboard.SetFileDropList(new System.Collections.Specialized.StringCollection { files[0] });
                Pump();
                pic = editor.BuildCanvasMenu(new Point(10, 10), null);
                tabs = editor.TabCount;
                bool on = MenusEnabled(pic, "openclipboard");
                MenusClick(pic, "openclipboard");
                for (int i = 0; i < 5; i++) Pump();
                Check(on && editor.TabCount == tabs + 1, "a copied picture file (from Explorer) opens the same way");
            }
            catch (ExternalException ex) { Skip("copied picture file: the clipboard is busy here (" + ex.Message + ")"); }
        }

        private static string MenusIds(ItemsControl m) => string.Join(",", NcMenu.Ids(m));

        private static bool MenusEnabled(ContextMenu m, string id) => NcMenu.Find(m, id)?.IsEnabled == true;

        private static void MenusClick(ContextMenu m, string id)
        {
            var mi = NcMenu.Find(m, id);
            if (mi == null) throw new InvalidOperationException("no menu item " + id);
            mi.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, mi));
            Pump();
        }

        private static void MenusCanvas(EditorWindow editor)
        {
            var rect = new Annotation { Kind = Tool.Rectangle, A = new Point(20, 20), B = new Point(120, 90), Colour = Colors.Red, Stroke = 3 };
            var ellipse = new Annotation { Kind = Tool.Ellipse, A = new Point(150, 20), B = new Point(230, 90), Colour = Colors.Blue, Stroke = 3 };
            var arrow = new Annotation { Kind = Tool.Arrow, A = new Point(260, 40), B = new Point(380, 120), Colour = Colors.Green, Stroke = 4 };
            editor.AddAnnotation(rect); editor.AddAnnotation(ellipse); editor.AddAnnotation(arrow);

            // on a shape
            editor.SetSelection(new[] { rect });
            var shape = editor.BuildCanvasMenu(new Point(60, 50), rect);
            Check(MenusIds(shape) == "copy,cut,duplicate,delete,-,front,back,merge,flatten,-,rotateright,rotateleft,upright,-,style,preset,-,openclipboard,editpoints,addpoint", "the shape menu has Copy, Cut, Duplicate, Delete, Bring to front, Send to back, Merge selected, Flatten image, Rotate right, Rotate left, Set upright, Edit style, Save as preset, Open image from clipboard (" + MenusIds(shape) + ")");
            Check(NcMenu.Find(shape, "copy").InputGestureText == "Ctrl+C" && NcMenu.Find(shape, "cut").InputGestureText == "Ctrl+X" && NcMenu.Find(shape, "duplicate").InputGestureText == "Ctrl+D" && NcMenu.Find(shape, "delete").InputGestureText == "Del",
                "the shape menu shows the shortcuts (Ctrl+C, Ctrl+X, Ctrl+D, Del)");
            Check(MenusEnabled(shape, "front") && !MenusEnabled(shape, "back") && MenusEnabled(shape, "style") && MenusEnabled(shape, "preset"), "for the bottom shape, Bring to front is on and Send to back is greyed");
            editor.SetSelection(new[] { arrow });
            shape = editor.BuildCanvasMenu(new Point(300, 60), arrow);
            Check(!MenusEnabled(shape, "front") && MenusEnabled(shape, "back"), "for the top shape, Bring to front is greyed and Send to back is on");

            // on the picture
            editor.SetSelection(new Annotation[0]);
            var pic = editor.BuildCanvasMenu(new Point(420, 280), null);
            var ids = NcMenu.Ids(pic).ToList();
            bool ocr = EditorExtensions.GrabText != null;
            Check(new[] { "paste", "copyimage", "crop", "selectall", "undo", "redo", "step", "redact" }.All(ids.Contains) && ids.Contains("grabtext") == ocr && ids.Contains("guide"),
                "the picture menu has Paste, Copy image, Crop to selection, Select all, Undo, Redo, Add step marker, Blur / redact selection, Add to guide" + (ocr ? ", Grab text" : " (Grab text hidden: no text recognition here)") + " (" + string.Join(",", ids) + ")");
            Check(!MenusEnabled(pic, "crop") && !MenusEnabled(pic, "redact") && MenusEnabled(pic, "selectall") && MenusEnabled(pic, "undo") && !MenusEnabled(pic, "redo") && MenusEnabled(pic, "copyimage"),
                "with nothing selected, Crop to selection and Blur / redact are greyed; Undo is on and Redo greyed");
            Check(NcMenu.Find(pic, "paste").InputGestureText == "Ctrl+V" && NcMenu.Find(pic, "selectall").InputGestureText == "Ctrl+A" && NcMenu.Find(pic, "undo").InputGestureText == "Ctrl+Z" && NcMenu.Find(pic, "redo").InputGestureText == "Ctrl+Y",
                "the picture menu shows Ctrl+V, Ctrl+A, Ctrl+Z and Ctrl+Y");
            editor.SetSelection(new[] { rect, ellipse });
            pic = editor.BuildCanvasMenu(new Point(420, 280), null);
            Check(MenusEnabled(pic, "crop") && MenusEnabled(pic, "redact") && (!ocr || ((string)NcMenu.Find(pic, "grabtext").Header).Contains("selection")), "with a selection, Crop to selection and Blur / redact selection are on");
            editor.Undo(); editor.Redo();
            pic = editor.BuildCanvasMenu(new Point(420, 280), null);
            Check(MenusEnabled(pic, "undo") && !MenusEnabled(pic, "redo"), "Redo is greyed again after redoing");
            editor.Undo();
            pic = editor.BuildCanvasMenu(new Point(420, 280), null);
            Check(MenusEnabled(pic, "redo"), "after an undo, Redo is on");
            editor.Redo();
            rect = editor.Items.First(a => a.Kind == Tool.Rectangle); // undo and redo bring back copies of the items

            // drawn with the theme, in dark and light
            foreach (var theme in new[] { ThemeManager.Dark, ThemeManager.Light })
            {
                ThemeManager.Apply(theme);
                editor.SetSelection(new[] { rect });
                var m = editor.BuildCanvasMenu(new Point(60, 50), rect);
                m.PlacementTarget = editor;
                m.Placement = System.Windows.Controls.Primitives.PlacementMode.Relative;
                m.IsOpen = true;
                Pump(); Pump();
                var copy = NcMenu.Find(m, "copy");
                var back = NcMenu.Find(m, "back");
                copy.ApplyTemplate(); back.ApplyTemplate();
                var gesture = copy.Template?.FindName("Gesture", copy) as TextBlock;
                var bd = back.Template?.FindName("Bd", back) as Border;
                var fg = copy.Foreground as SolidColorBrush;
                var want = ThemeManager.Brush("Nc.Text") as SolidColorBrush;
                Check(m.IsOpen && gesture != null && gesture.Text == "Ctrl+C" && gesture.IsVisible, theme + " shape menu opens with its themed items and the shortcut on the right");
                Check(fg != null && want != null && fg.Color == want.Color, theme + " menu text uses the theme's text colour");
                Check(bd != null && bd.Opacity < 0.6 && !back.IsEnabled, theme + " a greyed item is drawn faded");
                if (theme == ThemeManager.Dark)
                {
                    try { Save(MenusRender(m), Path.Combine(WorkDir("menus"), "shape-menu.png")); } catch (Exception ex) { Skip("menu picture: " + ex.Message); }
                }
                m.IsOpen = false;
                Pump();
            }
            ThemeManager.Apply(ThemeManager.Dark);
        }

        private static BitmapSource MenusRender(ContextMenu m)
        {
            var root = (Visual)VisualTreeHelper.GetChild(m, 0);
            var fe = (FrameworkElement)root;
            var rtb = new RenderTargetBitmap(Math.Max(1, (int)fe.ActualWidth), Math.Max(1, (int)fe.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            rtb.Render(root);
            return rtb;
        }

        private static void MenusCommands(EditorWindow editor)
        {
            // undo brings back copies of the items, so each step looks its shapes up again
            Annotation R() => editor.Items.First(a => a.Kind == Tool.Rectangle);
            Annotation E() => editor.Items.First(a => a.Kind == Tool.Ellipse);
            var rect = R();

            // Duplicate
            editor.SetSelection(new[] { rect });
            int before = editor.Items.Count;
            MenusClick(editor.BuildCanvasMenu(new Point(60, 50), rect), "duplicate");
            var copy = editor.Items.Last();
            Check(editor.Items.Count == before + 1 && copy != rect && copy.Kind == Tool.Rectangle && Math.Abs(copy.A.X - rect.A.X - 12) < 0.01, "Duplicate adds a copy of the shape, a little below and right");

            // Bring to front and Send to back
            editor.SetSelection(new[] { rect });
            MenusClick(editor.BuildCanvasMenu(new Point(60, 50), rect), "front");
            Check(editor.Items.Last() == rect, "Bring to front puts the shape on top");
            MenusClick(editor.BuildCanvasMenu(new Point(60, 50), rect), "back");
            Check(editor.Items.First() == rect, "Send to back puts it under everything");

            // Delete
            editor.SetSelection(new[] { copy });
            before = editor.Items.Count;
            MenusClick(editor.BuildCanvasMenu(new Point(70, 60), copy), "delete");
            Check(editor.Items.Count == before - 1 && !editor.Items.Contains(copy), "Delete removes the shape");
            editor.Undo();
            Check(editor.Items.Count == before, "and Undo brings it back");
            editor.SetSelection(new[] { editor.Items.Last() });
            MenusClick(editor.BuildCanvasMenu(new Point(70, 60), editor.Items.Last()), "delete");

            // Copy and paste shapes
            rect = R();
            editor.SetSelection(new[] { rect });
            MenusClick(editor.BuildCanvasMenu(new Point(60, 50), rect), "copy");
            Check(EditorWindow.HasCopiedShapes, "Copy keeps the shape ready to paste");
            before = editor.Items.Count;
            editor.SetSelection(new Annotation[0]);
            var pic = editor.BuildCanvasMenu(new Point(300, 200), null);
            Check(MenusEnabled(pic, "paste"), "Paste is on after copying a shape");
            var pasted = editor.PasteShapes(new Point(300, 200));
            Check(editor.Items.Count == before + 1 && pasted.Count == 1 && Math.Abs(pasted[0].Bounds.X - 300) < 1.5 && Math.Abs(pasted[0].Bounds.Y - 200) < 1.5, "Paste puts the copied shape where the menu was opened");
            editor.Undo();

            // Cut
            rect = R();
            editor.SetSelection(new[] { rect });
            before = editor.Items.Count;
            MenusClick(editor.BuildCanvasMenu(new Point(60, 50), rect), "cut");
            Check(editor.Items.Count == before - 1 && EditorWindow.HasCopiedShapes, "Cut removes the shape and keeps it to paste");
            editor.Undo();

            // Add step marker
            editor.SetSelection(new Annotation[0]);
            before = editor.Items.Count;
            MenusClick(editor.BuildCanvasMenu(new Point(200, 150), null), "step");
            var step = editor.Items.Last();
            Check(editor.Items.Count == before + 1 && step.Kind == Tool.Step && step.Number >= 1 && (step.A - new Point(200, 150)).Length < 0.5, "Add step marker puts a numbered step where the menu was opened (" + step.Number + ")");
            editor.Undo();

            // Blur / redact selection
            var ellipse = E();
            editor.SetSelection(new[] { ellipse });
            var area = editor.SelectionArea;
            before = editor.Items.Count;
            MenusClick(editor.BuildCanvasMenu(new Point(420, 280), null), "redact");
            var hidden = editor.Items.Last();
            Check(editor.Items.Count == before + 1 && (hidden.Kind == Tool.Blur || hidden.Kind == Tool.Pixelate) && hidden.Box.Contains(new Point(area.X + 1, area.Y + 1)) && hidden.Box.Contains(new Point(area.Right - 1, area.Bottom - 1)),
                "Blur / redact selection hides the selected area (" + hidden.Kind + ")");
            editor.Undo();

            // Crop to selection
            int w = editor.CurrentImage.PixelWidth;
            ellipse = E();
            editor.SetSelection(new[] { ellipse });
            area = editor.SelectionArea;
            MenusClick(editor.BuildCanvasMenu(new Point(420, 280), null), "crop");
            Check(editor.CurrentImage.PixelWidth < w && Math.Abs(editor.CurrentImage.PixelWidth - area.Width) <= 1.5, "Crop to selection crops to the selected area (" + editor.CurrentImage.PixelWidth + " px wide)");
            editor.Undo();
            Check(editor.CurrentImage.PixelWidth == w, "and Undo restores the picture");

            // Select all
            MenusClick(editor.BuildCanvasMenu(new Point(420, 280), null), "selectall");
            Check(editor.Selection.Count == editor.Items.Count && editor.Items.Count > 0, "Select all selects every item");
            editor.SetSelection(new Annotation[0]);
        }

        /// <summary>v0.1.14: the drag card itself, without a mouse (the real-mouse section checks it follows the pointer).</summary>
        private static void MenusDragCard(List<string> files)
        {
            var wide = DragPreview.FitThumb(SampleImage(1600, 200));
            var tall = DragPreview.FitThumb(SampleImage(200, 1600));
            Check(wide.Width == DragPreview.MaxThumbWidth && wide.Height == DragPreview.MinThumbHeight && tall.Height == DragPreview.MaxThumbHeight && tall.Width == DragPreview.MinThumbWidth,
                "the drag card's thumbnail keeps a sensible size for very wide and very tall captures (" + wide + ", " + tall + ")");
            using (var one = new DragPreview(SampleImage(480, 320), Path.GetFileName(files[0]), 1))
            {
                Check(one.WaitReady(5000) && one.Error == null, "the drag card comes up on its own thread (" + (one.Error ?? "ok") + ")");
                Check(one.Title == Path.GetFileName(files[0]) && one.CardSize.Width >= DragPreview.MinThumbWidth && one.CardSize.Height > DragPreview.MinThumbHeight, "the drag card shows the capture's name under its thumbnail (" + one.CardSize + ")");
                Check(one.PillText.EndsWith(DragPreview.NotHereText), "until the pointer is over a place that takes the drop, the card says \"" + DragPreview.NotHereText + "\"");
                Check(DragPreview.IsWindow(one.Handle) && !one.Shown, "the card's window waits off screen until the drag starts");
            }
            var face = SampleImage(150, 100);
            using (var held = new DragPreview(null, Path.GetFileName(files[0]), 2, new DragItem { Picture = face, Size = new Size(150, 100), Grab = new Point(40, 30) }))
            {
                Check(held.WaitReady(5000) && held.Error == null && held.IsItem && Math.Abs(held.CardSize.Width - 150) < 1 && Math.Abs(held.CardSize.Height - 100) < 1,
                    "the dragged thumbnail itself is what moves, at its own size (" + held.CardSize + (held.Error != null ? ", " + held.Error : "") + ")");
            }
            using (var three = new DragPreview(null, "Clip.mp4", 3)) { three.WaitReady(5000); Check(three.Title == "3 captures" && three.Count == 3, "several captures drag as one stacked card with a count"); }
            foreach (var palette in new[] { ThemeManager.DarkColors, ThemeManager.LightColors })
            {
                string which = ReferenceEquals(palette, ThemeManager.DarkColors) ? "dark" : "light";
                Check(Contrast(palette["Nc.OnAccent"], palette["Nc.Accent"]) >= 4.5 && Contrast(palette["Nc.TextMuted"], palette["Nc.Raised"]) >= 4.5 && Contrast(palette["Nc.Text"], palette["Nc.Panel"]) >= 4.5,
                    "the drag card's text is readable in " + which + " (Copy pill, hint, name)");
            }
        }

        private static void MenusDragData(EditorWindow editor, List<string> files, string work)
        {
            Check(CaptureFiles.DragEffects == DragDropEffects.Copy, "dragging a capture out copies it (the original stays)");
            MenusDragCard(files);

            // a saved capture, untouched: the file itself plus the picture
            string saved = files[0];
            var data = CaptureFiles.BuildData(new[] { saved });
            var drop = data.GetData(DataFormats.FileDrop) as string[];
            Check(drop != null && drop.Length == 1 && string.Equals(drop[0], saved, StringComparison.OrdinalIgnoreCase), "a saved capture drags as its own file");
            Check(data.GetDataPresent(DataFormats.Bitmap) && data.GetDataPresent(DataFormats.Dib) && data.GetDataPresent("PNG"), "and as a picture too (Bitmap, DeviceIndependentBitmap and PNG)");
            var png = MenusDecode(data.GetData("PNG") as Stream);
            var original = LibraryService.LoadForEditor(saved);
            Check(png != null && png.PixelWidth == original.PixelWidth && png.PixelHeight == original.PixelHeight, "the PNG is the capture (" + png?.PixelWidth + " x " + png?.PixelHeight + ")");
            var dib = data.GetData(DataFormats.Dib) as Stream;
            if (dib != null) { dib.Position = 0; var head = new byte[12]; dib.Read(head, 0, 12); Check(BitConverter.ToInt32(head, 0) == 40 && BitConverter.ToInt32(head, 4) == original.PixelWidth && BitConverter.ToInt32(head, 8) == original.PixelHeight, "the DIB has a BITMAPINFOHEADER of the right size"); }
            else Fail("the DIB is a stream");

            // the same capture open in the editor with a change that isn't saved: the edited picture goes, as a PNG named after it
            string edited = files[1];
            var doc = editor.OpenFile(edited);
            editor.AddAnnotation(new Annotation { Kind = Tool.Rectangle, A = new Point(10, 10), B = new Point(80, 70), Colour = Colors.Red, Fill = Colors.Red, Stroke = 2 });
            Check(doc.Dirty && CaptureFiles.IsEdited(edited), "the capture now has unsaved changes in the editor");
            data = CaptureFiles.BuildData(new[] { edited });
            drop = data.GetData(DataFormats.FileDrop) as string[];
            string temp = drop?.FirstOrDefault();
            Check(temp != null && File.Exists(temp) && temp.StartsWith(CaptureFiles.DragFolder, StringComparison.OrdinalIgnoreCase) && Path.GetFileName(temp) == Path.GetFileNameWithoutExtension(edited) + ".png",
                "an edited capture drags as a PNG named after it in %TEMP%\\NoCap\\drag (" + (temp == null ? "none" : Path.GetFileName(temp)) + ")");
            if (temp != null && File.Exists(temp))
            {
                var px = ReadPixels(LibraryService.LoadForEditor(temp));
                var orig = ReadPixels(LibraryService.LoadForEditor(edited));
                int width = LibraryService.LoadForEditor(edited).PixelWidth;
                Check(MenusIsRed(px[40 * width + 40]) && px[40 * width + 40] != orig[40 * width + 40], "the dropped file has the edit; the saved capture is unchanged");
            }
            var editedPng = MenusDecode(data.GetData("PNG") as Stream);
            Check(editedPng != null && MenusIsRed(ReadPixels(editedPng)[40 * editedPng.PixelWidth + 40]) && data.GetDataPresent(DataFormats.Bitmap) && data.GetDataPresent(DataFormats.Dib), "the picture formats carry the edited version too");

            // a NoCap project drags as a picture other apps can read
            string project = Path.Combine(work, "Menus project.nocap");
            editor.SaveProject(project);
            data = CaptureFiles.BuildData(new[] { project });
            drop = data.GetData(DataFormats.FileDrop) as string[];
            Check(drop != null && drop.Length == 1 && drop[0].EndsWith(".png", StringComparison.OrdinalIgnoreCase) && File.Exists(drop[0]) && data.GetDataPresent("PNG"), "a .nocap project drags as a PNG of its picture");

            // several captures: every file, no single picture
            data = CaptureFiles.BuildData(new[] { files[2], files[3] });
            drop = data.GetData(DataFormats.FileDrop) as string[];
            Check(drop != null && drop.Length == 2 && !data.GetDataPresent("PNG"), "several captures drag as their files");

            // drop the edit so the editor closes cleanly
            editor.Undo();
            var tabs = editor.Tabs.Count;
            editor.CloseTab(editor.ActiveTab, ask: false);
            Check(editor.Tabs.Count == tabs - 1, "the test tab closes");
        }

        private static BitmapSource MenusDecode(Stream s)
        {
            if (s == null) return null;
            s.Position = 0;
            var f = BitmapDecoder.Create(s, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
            f.Freeze();
            return f;
        }

        private static bool MenusIsRed(int bgra) => ((bgra >> 16) & 0xFF) > 200 && ((bgra >> 8) & 0xFF) < 90 && (bgra & 0xFF) < 90;

        private static void MenusRecent(EditorWindow editor, List<string> files)
        {
            editor.ReloadRecent();
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 10000 && editor.RecentButtons.Count < 20) { Pump(); Thread.Sleep(20); }
            Pump(); editor.UpdateLayout();
            var scroller = editor.RecentScroller;
            Check(editor.RecentButtons.Count >= 20 && scroller.ScrollableWidth > editor.RecentStep * 2, "the recent strip lists the captures and is wider than the window (" + editor.RecentButtons.Count + " thumbnails)");
            if (scroller.ScrollableWidth <= 0) return;

            // right-click menu on a recent capture
            string newest = files.Last();
            var m = editor.BuildRecentMenu(newest);
            Check(MenusIds(m) == "open,copy,sendto,folder,-,rename,favourite,guide,-,delete", "the recent capture menu has Open in editor, Copy, Send to, Show in folder, Rename, Add to favourites, Add to guide, Delete (" + MenusIds(m) + ")");
            var send = NcMenu.Find(m, "sendto");
            Check(send.IsEnabled && send.Items.OfType<MenuItem>().Any(i => (string)i.Tag == "send:" + NoCapApp.GuideSendToLabel), "its Send to submenu lists the editor's Send to destinations");
            Check(new[] { "open", "copy", "folder", "rename", "delete" }.All(id => MenusEnabled(m, id)) && NcMenu.Find(m, "delete").InputGestureText == "Del" && NcMenu.Find(m, "rename").InputGestureText == "F2", "every item is on, with Del and F2 shown");
            MenusRecentFavourites(editor, files);

            // mouse wheel: down scrolls right (toward older), up scrolls left, about one thumbnail a notch, never zooms
            double zoom = editor.Zoom, step = editor.RecentStep;
            scroller.ScrollToHorizontalOffset(0); Pump(); editor.UpdateLayout();
            var target = editor.RecentButtons[3];
            MenusWheel(target, -120);
            MenusSettle(editor);
            double right = scroller.HorizontalOffset;
            Check(right > step * 0.6 && right < step * 1.5, "wheel down over the strip scrolls right by about one thumbnail (" + Math.Round(right) + " px, a thumbnail is " + Math.Round(step) + ")");
            MenusWheel(target, -120); MenusWheel(target, -120);
            MenusSettle(editor);
            Check(scroller.HorizontalOffset > right + step * 1.2, "quick notches add up (" + Math.Round(scroller.HorizontalOffset) + " px)");
            double far = scroller.HorizontalOffset;
            MenusWheel(target, 120);
            MenusSettle(editor);
            Check(scroller.HorizontalOffset < far - step * 0.6, "wheel up scrolls back left");
            Check(Math.Abs(editor.Zoom - zoom) < 1e-9, "the wheel over the strip never zooms the picture (" + Math.Round(editor.Zoom * 100) + "%)");

            // tilt wheel and touchpad sideways swipe: WM_MOUSEHWHEEL
            scroller.ScrollToHorizontalOffset(0); Pump(); editor.UpdateLayout();
            var hwnd = new WindowInteropHelper(editor).Handle;
            var centre = scroller.PointToScreen(new Point(scroller.ActualWidth / 2, scroller.ActualHeight / 2));
            MenusSendMessage(hwnd, 0x020E, (IntPtr)(120 << 16), MenusLParam(centre));
            MenusSettle(editor);
            double tilt = scroller.HorizontalOffset;
            Check(tilt > step * 0.6 && tilt < step * 1.5, "a tilt right (WM_MOUSEHWHEEL) over the strip scrolls it right by about one thumbnail (" + Math.Round(tilt) + " px)");
            MenusSendMessage(hwnd, 0x020E, (IntPtr)((-120) << 16), MenusLParam(centre));
            MenusSettle(editor);
            Check(scroller.HorizontalOffset < tilt - step * 0.6, "a tilt left scrolls it back");
            double now = scroller.HorizontalOffset;
            var elsewhere = editor.PointToScreen(new Point(20, 140)); // over the toolbar and picture, not the strip
            MenusSendMessage(hwnd, 0x020E, (IntPtr)(120 << 16), MenusLParam(elsewhere));
            MenusSettle(editor);
            Check(Math.Abs(scroller.HorizontalOffset - now) < 0.5 && Math.Abs(editor.Zoom - zoom) < 1e-9, "a tilt elsewhere in the editor leaves the strip and the zoom alone");
        }

        [DllImport("user32.dll", EntryPoint = "OpenClipboard")]
        private static extern bool HoldClipboard(IntPtr owner);
        [DllImport("user32.dll", EntryPoint = "CloseClipboard")]
        private static extern bool ReleaseClipboard();

        private static bool ExternalImagePaste(int width, int height)
        {
            // A different process must be able to decode the persisted data without
            // access to NoCap's in-memory DataObject or the original STA thread.
            string script = "$ErrorActionPreference='Stop'; Add-Type -AssemblyName System.Windows.Forms; " +
                "$clip=[System.Windows.Forms.Clipboard]; $bmp=$clip::GetImage(); " +
                "$png=$clip::GetData('PNG'); $decoded=[System.Drawing.Image]::FromStream($png); " +
                "if ($bmp.Width -eq " + width + " -and $bmp.Height -eq " + height +
                " -and $decoded.Size -eq $bmp.Size) {exit 0} else {exit 1}";
            var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
                "-NoProfile -NonInteractive -STA -Command \"" + script + "\"")
                { UseShellExecute = false, CreateNoWindow = true };
            using (var reader = Process.Start(start))
                return reader != null && reader.WaitForExit(15000) && reader.ExitCode == 0;
        }

        /// <summary>Favourites from the recent strip: the menu item and the star in each thumbnail's corner (v0.1.45).</summary>
        private static void MenusRecentFavourites(EditorWindow editor, List<string> files)
        {
            string newest = files.Last(), older = files[files.Count - 2];
            Border StarOf(string p) => editor.RecentStars.FirstOrDefault(x => string.Equals(x.Tag as string, p, StringComparison.OrdinalIgnoreCase));
            bool Fav(string p) => LibraryService.Index.Find(p)?.Favourite == true;
            LibraryService.SetFavourite(new[] { newest, older }, false, Path.GetDirectoryName(newest));
            editor.ReloadRecent();
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 5000 && (editor.IsRecentFavourite(newest) || StarOf(newest) == null)) { Pump(); Thread.Sleep(20); }
            Pump();

            var m = editor.BuildRecentMenu(newest);
            var item = NcMenu.Find(m, "favourite");
            Check(item != null && item.IsEnabled && (string)item.Header == "Add to fa_vourites" && StarOf(newest) != null && !EditorWindow.RecentStarShown(StarOf(newest)),
                "a recent capture that isn't a favourite offers Add to favourites, and its star stays out of sight until the pointer is over it");
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, item));
            Pump();
            Check(Fav(newest) && editor.IsRecentFavourite(newest) && EditorWindow.RecentStarShown(StarOf(newest)) && ((TextBlock)StarOf(newest).Child).Text == "★",
                "Add to favourites marks it in the library and shows a filled star on its thumbnail");
            m = editor.BuildRecentMenu(newest);
            Check((string)NcMenu.Find(m, "favourite").Header == "Remove from fa_vourites", "the menu then offers Remove from favourites");

            // the star itself: one click marks, another unmarks, and it never opens, picks or drags the capture
            int tabs = editor.TabCount;
            var star = StarOf(older);
            MenusClick(star);
            Check(Fav(older) && editor.IsRecentFavourite(older) && EditorWindow.RecentStarShown(StarOf(older)) && editor.TabCount == tabs && editor.RecentSelection.Count == 0 && !editor.RecentHeld,
                "a click on a thumbnail's star marks it as a favourite without opening or picking it");
            MenusClick(StarOf(older));
            Check(!Fav(older) && !editor.IsRecentFavourite(older) && editor.TabCount == tabs, "a second click on the star takes it off again");

            bool MarkShown(string path) =>
                editor.RecentButtons.FirstOrDefault(b => EditorWindow.RecentPathOf(b) == path)?.Content is Border ring
                && ring.BorderThickness.Left == 3;
            editor.ClearRecentSelection();
            Check(!MarkShown(older) && !MarkShown(newest), "unselected recent thumbnails have no selection outline");
            editor.SelectRecent(older, true, false);
            Check(MarkShown(older) && !MarkShown(newest), "only the selected recent thumbnail has a selection outline");
            editor.SelectRecent(older, true, false);
            Check(!MarkShown(older), "Ctrl toggling a recent thumbnail off removes its selection outline");
            editor.SelectRecent(older, true, false);
            editor.SelectRecent(newest, false, true);
            Check(MarkShown(older) && MarkShown(newest), "Shift range selection marks both recent thumbnails");

            // two picked thumbnails: the menu covers both
            editor.ClearRecentSelection();
            editor.SelectRecent(older, true, false);
            editor.SelectRecent(newest, true, false);
            m = editor.BuildRecentMenu(newest);
            Check((string)NcMenu.Find(m, "favourite").Header == "Add to fa_vourites", "with a favourite and another picked, the menu offers to add both");
            NcMenu.Find(m, "favourite").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, NcMenu.Find(m, "favourite")));
            Pump();
            Check(Fav(older) && Fav(newest), "Add to favourites on two picked recent captures marks both");
            editor.ClearRecentSelection();
            LibraryService.SetFavourite(new[] { newest, older }, false, Path.GetDirectoryName(newest));
            Pump();
            Check(!editor.IsRecentFavourite(newest) && !EditorWindow.RecentStarShown(StarOf(newest)), "a favourite taken off in the library (or anywhere else) clears the strip's star too");
            var olderTile = editor.RecentButtons.First(b => EditorWindow.RecentPathOf(b) == older);
            Clipboard.SetText("before recent click");
            var firstTile = editor.RecentButtons.First(b => EditorWindow.RecentPathOf(b) == newest);
            firstTile.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, firstTile));
            olderTile.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, olderTile));
            Check(MarkShown(older) && !MarkShown(newest), "the newest click is highlighted before loading finishes");
            Check(Clipboard.ContainsText(), "the Recent click returns before the clipboard write");
            var copyWait = Stopwatch.StartNew();
            while (!Clipboard.ContainsImage() && copyWait.ElapsedMilliseconds < 5000) { Pump(); Thread.Sleep(10); }
            Check(Clipboard.ContainsImage() && editor.Tabs[editor.ActiveTab].IsAt(older),
                "rapid Recent clicks open and copy the last image asynchronously in " + copyWait.ElapsedMilliseconds + " ms");
            Check(ExternalImagePaste(editor.CurrentImage.PixelWidth, editor.CurrentImage.PixelHeight),
                "a separate Windows Forms process reads the Recent image and PNG after the writer exits");
            Clipboard.SetText("before explicit copy");
            MenusClick(editor.BuildCanvasMenu(new Point(10, 10), null), "copyimage");
            copyWait.Restart();
            while (!Clipboard.ContainsImage() && copyWait.ElapsedMilliseconds < 5000) { Pump(); Thread.Sleep(10); }
            Check(Clipboard.ContainsImage() && ExternalImagePaste(editor.CurrentImage.PixelWidth, editor.CurrentImage.PixelHeight),
                "explicit editor Copy image can be pasted by another process");
            Check(MarkShown(older) && !MarkShown(newest) && editor.RecentSelection.Count == 0,
                "a plain click marks the current capture in Recents without adding it to the batch selection");
            int opened = editor.TabCount;
            editor.SelectRecent(newest, true, false);
            Check(editor.RecentSelection.Count == 2 && editor.RecentSelection.Contains(older) && editor.RecentSelection.Contains(newest)
                && MarkShown(older) && MarkShown(newest) && editor.TabCount == opened,
                "a plain click then Ctrl+click keeps the original Recents tile in the actual batch without opening the added file");
            MenusSelectionScreenshots(editor, "recent-selection");

            editor.SelectRecent(older, true, false);
            Check(editor.RecentSelection.SequenceEqual(new[] { newest }) && !MarkShown(older), "Ctrl+click explicitly removes the first tile from the batch");
            editor.SelectRecent(newest, true, false);
            Check(editor.RecentSelection.Count == 0 && !MarkShown(older) && !MarkShown(newest),
                "emptying the explicit batch does not visually reselect the active tab");
            editor.SelectRecent(newest, true, false);
            Check(editor.RecentSelection.SequenceEqual(new[] { newest }), "a later Ctrl+click does not resurrect an expressly deselected tile");
            editor.ClearRecentSelection();

            olderTile = editor.RecentButtons.First(b => EditorWindow.RecentPathOf(b) == older);
            olderTile.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, olderTile));
            editor.SelectRecent(older, true, false);
            Check(editor.RecentSelection.Count == 0 && !MarkShown(older), "Ctrl-click on the original plain pick toggles it off");
            olderTile.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, olderTile));
            editor.SelectRecent(newest, false, true);
            Check(MarkShown(older) && MarkShown(newest) && editor.RecentSelection.Contains(older),
                "the plain pick is also the anchor for a later Shift range");

            editor.ClearRecentSelection();
            editor.OpenFile(newest);
            Check(!MarkShown(older) && MarkShown(newest), "the Recents highlight follows the active editor tab");
            editor.SelectRecent(older, true, false);
            Check(editor.RecentSelection.SequenceEqual(new[] { older }),
                "an active tab opened outside the Recents strip is not silently included in the batch");
            editor.ClearRecentSelection();
        }

        /// <summary>A left click raised on an element (the press and release, preview first, like the real thing).</summary>
        private static void MenusClick(UIElement target)
        {
            void Press(RoutedEvent preview, RoutedEvent bubble)
            {
                var e = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = preview };
                target.RaiseEvent(e);
                if (!e.Handled) target.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = bubble }); // WPF skips the bubble after a handled preview
            }
            Press(UIElement.PreviewMouseLeftButtonDownEvent, UIElement.MouseLeftButtonDownEvent);
            Press(UIElement.PreviewMouseLeftButtonUpEvent, UIElement.MouseLeftButtonUpEvent);
            Pump();
        }

        /// <summary>Favourites in the library: the menu item and the star on each tile (v0.1.45).</summary>
        private static void MenusLibraryFavourites(LibraryWindow w, LibraryIndex index)
        {
            var first = w.Results[0];
            index.SetFavourite(first, false);
            w.Select(first, false, false);
            var m = w.BuildItemMenu();
            var item = NcMenu.Find(m, "favourite");
            Check((string)item.Header == "Add to fa_vourites", "a capture that isn't a favourite offers Add to favourites");
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, item));
            Pump(); w.UpdateLayout();
            var tile = w.TileFor(first);
            Check(first.Favourite && tile != null && tile.StarShown, "Add to favourites marks it, and its tile shows the star");
            m = w.BuildItemMenu();
            Check((string)NcMenu.Find(m, "favourite").Header == "Remove from fa_vourites", "the menu then offers Remove from favourites");

            // the tile's own star: a click toggles just that capture, without changing the selection or starting a drag
            var other = w.Results[1];
            index.SetFavourite(other, false);
            Pump(); w.UpdateLayout();
            var otherTile = w.TileFor(other);
            Check(otherTile != null && !otherTile.StarShown, "a tile that isn't a favourite, selected or under the pointer shows no star");
            Check(tile?.BorderThickness.Left == 5 && otherTile?.BorderThickness.Left == 2,
                "only the selected Library tile has a selection outline");
            w.Select(other, true, false);
            Check(w.TileFor(first)?.BorderThickness.Left == 5 && w.TileFor(other)?.BorderThickness.Left == 5,
                "Ctrl adds a Library selection outline without clearing the first");
            w.Select(other, true, false);
            Check(w.TileFor(other)?.BorderThickness.Left == 2, "Ctrl toggling a Library tile off removes its selection outline");
            w.Select(first, false, false);
            MenusClick(otherTile.StarButton);
            w.UpdateLayout();
            Check(other.Favourite && w.Selection.Count == 1 && ReferenceEquals(w.Selection.First(), first) && !CaptureFiles.IsDragging, "a click on a tile's star marks it without selecting it (" + w.Selection.Count + " selected)");
            MenusClick(w.TileFor(other).StarButton);
            Check(!other.Favourite, "a second click on the star takes it off again");
            index.SetFavourite(first, false);
            Pump();
        }

        private static void MenusSelectionScreenshots(Window window, string name)
        {
            try
            {
                foreach (var (theme, suffix) in new[] { (ThemeManager.Dark, "dark"), (ThemeManager.Light, "light") })
                {
                    ThemeManager.Apply(theme);
                    Pump();
                    window.UpdateLayout();
                    Save(Render(window), Path.Combine(WorkDir("menus"), name + "-" + suffix + ".png"));
                }
            }
            finally { ThemeManager.Apply(ThemeManager.Dark); Pump(); }
        }

        private static IntPtr MenusLParam(Point screen) => (IntPtr)((((int)Math.Round(screen.Y) & 0xFFFF) << 16) | ((int)Math.Round(screen.X) & 0xFFFF));

        private static void MenusWheel(UIElement over, int delta)
        {
            var e = new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, delta) { RoutedEvent = UIElement.PreviewMouseWheelEvent };
            over.RaiseEvent(e);
            if (!e.Handled) over.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, delta) { RoutedEvent = UIElement.MouseWheelEvent });
        }

        private static void MenusSettle(EditorWindow editor)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 3000 && editor.RecentScrolling) { Pump(); Thread.Sleep(10); }
            Pump(); editor.UpdateLayout();
        }

        private static void MenusLibrary(AppSettings settings, List<string> files, string work)
        {
            var s = settings.Clone();
            s.LibraryReadText = false;
            string root = Path.GetDirectoryName(files[0]);
            var index = new LibraryIndex(new LibraryStore(Path.Combine(work, "library-store")));
            var thumbs = new ThumbnailCache(Path.Combine(work, "library-thumbs"));
            var w = new LibraryWindow(s, null, index, thumbs, () => root, false)
            {
                WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, Width = 1200, Height = 760, ShowActivated = false,
            };
            try
            {
                w.Show(); w.Left = -20000;
                Wait(w.Ready);
                Pump();
                Check(w.Results.Count >= files.Count, "the library lists the test captures (" + w.Results.Count + ")");
                var picked = w.Results.First(i => CaptureFiles.IsPicture(i.Path) && w.TileFor(i) != null);
                Clipboard.SetText("before library click");
                MenusClick(w.TileFor(picked));
                var libraryWait = Stopwatch.StartNew();
                while (!Clipboard.ContainsImage() && libraryWait.ElapsedMilliseconds < 5000) { Pump(); Thread.Sleep(10); }
                var expected = CaptureFiles.CurrentImage(picked.Path, out _);
                Check(Clipboard.ContainsImage() && ExternalImagePaste(expected.PixelWidth, expected.PixelHeight),
                    "a plain Library click copies a pasteable image to a second process");
                w.Select(w.Results[0], false, false);
                var m = w.BuildItemMenu();
                Check(MenusIds(m) == "open,copy,sendto,folder,-,rename,favourite,guide,-,delete", "the library's capture menu has Open in editor, Copy, Send to, Show in folder, Rename, Add to favourites, Add to guide, Delete (" + MenusIds(m) + ")");
                Check(new[] { "open", "copy", "sendto", "folder", "rename", "favourite", "guide", "delete" }.All(id => MenusEnabled(m, id)), "with one capture selected every item is on");
                MenusLibraryFavourites(w, index);
                Check((string)NcMenu.Find(m, "open").Header == "Open in editor" && NcMenu.Find(m, "open").InputGestureText == "Enter" && NcMenu.Find(m, "copy").InputGestureText == "Ctrl+C", "it says Open in editor (Enter) and Copy (Ctrl+C)");
                w.Select(w.Results[2], false, true);
                Check(w.Results.Take(3).All(i => w.TileFor(i)?.BorderThickness.Left == 5),
                    "Shift range selection marks all three Library tiles");
                w.Select(w.Results[0], false, false);
                w.Select(w.Results[1], true, false);
                w.Select(w.Results[2], true, false);
                Check(w.Results.Take(3).All(i => w.IsSelected(i) && w.TileFor(i)?.BorderThickness.Left == 5),
                    "a plain click followed by two Ctrl-clicks keeps the initial Library tile selected");
                Check(LibraryTile.OpensOnPress(2, ModifierKeys.None) &&
                    !LibraryTile.OpensOnPress(2, ModifierKeys.Control) &&
                    !LibraryTile.OpensOnPress(2, ModifierKeys.Shift),
                    "a fast Ctrl or Shift click never follows the plain double-click open path");
                MenusSelectionScreenshots(w, "library-selection");
                m = w.BuildItemMenu();
                Check(w.Selection.Count == 3 && !MenusEnabled(m, "rename") && !MenusEnabled(m, "sendto") && !MenusEnabled(m, "folder") && MenusEnabled(m, "copy") && MenusEnabled(m, "delete") && MenusEnabled(m, "guide") && MenusEnabled(m, "favourite"),
                    "with three selected, Rename, Send to and Show in folder are greyed; Copy, Add to favourites, Add to guide and Delete stay on");
                NcMenu.Find(m, "favourite").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, NcMenu.Find(m, "favourite")));
                Pump();
                Check(w.Selection.All(i => i.Favourite) && w.Selection.Count == 3, "Add to favourites on three selected captures marks all three");
                m = w.BuildItemMenu();
                NcMenu.Find(m, "favourite").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, NcMenu.Find(m, "favourite")));
                Pump();
                Check(w.Selection.All(i => !i.Favourite), "and Remove from favourites takes all three off");
            }
            finally { w.Close(); Pump(); thumbs.Dispose(); }
        }
    }
}
