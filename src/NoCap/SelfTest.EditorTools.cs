using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NoCap.Capture;
using NoCap.Editor;

namespace NoCap
{
    internal static partial class SelfTest
    {
        static partial void TestEditorTools(AppSettings settings)
        {
            string dir = WorkDir("editor");
            TestEditorMerge(settings, dir);
            TestEditorRotate(settings, dir);
            var baseImage = SampleImage(900, 560);
            var basePx = ReadPixels(baseImage);
            var info = new CaptureInfo { AppName = "Example Notes", WindowTitle = "Quarterly plan", Time = new DateTime(2026, 12, 5, 13, 45, 10), Mode = "Region" };
            var editor = new EditorWindow(baseImage, null, "Editor tools", settings, null, info) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, ShowActivated = false };
            try
            {
                Check(editor.Info == info && editor.Tabs.Count == 1, "editor keeps the capture info it was opened with");
                EditorPatches(editor, basePx);
                EditorGeometry(editor, basePx);
                EditorEffects(editor, basePx);
                EditorItems(editor);
                EditorSelection(editor);
                EditorSelectNew(editor, settings);
                EditorStylesAndInfo(editor, settings, info);
                EditorProject(editor, settings, dir, info);
                EditorHooks(editor, dir);
                EditorTabs(editor, settings);
                EditorUi(editor, settings);
                EditorPresets(editor, settings);
                EditorOutlines(editor, settings);
                EditorBorders(editor, settings);
                EditorFeather(editor, settings);
                EditorFit(editor);
                EditorAutoCopy(editor, settings);
                EditorResize(editor, settings);
                EditorMagnifierStays(editor);
                EditorCutOutSeams(editor, settings);
                EditorSelectArea(editor, settings);
                EditorEffectOptions(editor, settings);
                EditorTemplates(editor, settings);
            }
            finally { editor.DiscardAndClose(); }
            EditorGifPlayback(settings, dir);
            EditorImageDrop(settings, dir);
            EditorPathAnchors(settings, dir);
            EditorNeonOverlap(dir);
            EditorPointer(settings, dir);
            EditorStampEffects(settings, dir);
            EditorArgs(dir);
        }

        private static void EditorImageDrop(AppSettings settings, string dir)
        {
            var image = SampleImage(30, 20);
            string path = Path.Combine(dir, "dropped-image.png");
            ImageFiles.Write(image, path, settings.JpegQuality);
            var editor = new EditorWindow(image, null, "Before drop", settings, null) { ShowActivated = false, Left = -20000 };
            try
            {
                Check(editor.ImportDrop(new DataObject(DataFormats.FileDrop, new[] { path }))
                    && editor.Tabs.Any(tab => tab.SavedPath == path), "editor drop opens an image file in its own tab");
                string webp = Path.Combine(dir, "dropped-image.webp");
                ImageFiles.Write(image, webp, settings.JpegQuality);
                Check(editor.ImportDrop(new DataObject(DataFormats.FileDrop, new[] { webp }))
                    && editor.CurrentImage.PixelWidth == 30, "editor drop opens a NoCap WebP without requiring an optional codec");
                byte[] descriptor = new byte[596];
                descriptor[0] = 1;
                System.Text.Encoding.Unicode.GetBytes("virtual-image.png").CopyTo(descriptor, 76);
                var virtualFile = new DataObject();
                virtualFile.SetData("FileGroupDescriptorW", new MemoryStream(descriptor));
                virtualFile.SetData("FileContents", File.OpenRead(path));
                try
                {
                    Check(editor.ImportDrop(virtualFile) && editor.Tabs.Last().Title == "virtual-image",
                        "editor drop opens file contents offered without a local file path");
                }
                finally { ((Stream)virtualFile.GetData("FileContents")).Dispose(); }
                using (var png = File.OpenRead(path))
                    Check(editor.ImportDrop(new DataObject("PNG", png)) && editor.CurrentImage.PixelWidth == 30
                        && editor.Info?.Mode == "Drop", "editor drop accepts PNG data as an editable image");
            }
            finally { editor.DiscardAndClose(); }
        }

        private static void EditorGifPlayback(AppSettings settings, string dir)
        {
            string path = Path.Combine(dir, "editor-animation.gif");
            const int width = 16, height = 12;
            var pixels = Enumerable.Repeat(0xFFFF0000u, width * height).ToArray();
            using (var stream = File.Create(path))
            using (var gif = new Recording.GifEncoder(stream, width, height, new Recording.GifEncoderOptions()))
            {
                gif.AddFrame(pixels, 300);
                pixels[width + 1] = 0xFF0000FFu;
                gif.AddFrame(pixels, 300);
                gif.Finish();
            }

            var original = File.ReadAllBytes(path);
            var editor = new EditorWindow(SampleImage(width, height), null, "Still", settings, null);
            try
            {
                editor.OpenFile(path);
                var play = editor.GifPlaybackButton;
                Check(play.Visibility == Visibility.Visible && play.IsEnabled, "GIF: animated file shows playback controls");
                var first = editor.CurrentImage;
                Click(play);
                Check(System.Windows.Automation.AutomationProperties.GetName(play) == "Pause GIF", "GIF: play starts the animation");
                bool advanced = ScPumpUntil(() => (uint)ReadPixels(editor.DisplayedImage)[width + 1] == 0xFF0000FFu, 2500);
                Click(play);
                var paused = editor.DisplayedImage;
                ScPumpFor(340);
                Check(advanced && ReferenceEquals(paused, editor.DisplayedImage)
                    && (uint)ReadPixels(paused)[0] == 0xFFFF0000u, "GIF: partial frames keep unchanged pixels and pause freezes playback");
                Check(ReferenceEquals(first, editor.CurrentImage), "GIF: preview keeps the still editing image");
                editor.SelectTab(0);
                Check(play.Visibility == Visibility.Collapsed && ReferenceEquals(editor.CurrentImage, editor.DisplayedImage),
                    "GIF: switching to a still tab restores its image and hides playback");
                editor.SelectTab(1);
                Click(play);
                editor.AddAnnotation(new Annotation { Kind = Tool.Line, A = new Point(1, 1), B = new Point(8, 8), Stroke = 2 });
                Check(!play.IsEnabled && ReferenceEquals(editor.CurrentImage, editor.DisplayedImage), "GIF: edits return to the still image");
                Throws(() => editor.SaveImage(path), "original GIF", "GIF: saving a still over its animation is blocked");
                editor.SaveImage(Path.Combine(dir, "editor-animation-edited.png"));
                Check(original.SequenceEqual(File.ReadAllBytes(path)), "GIF: saving still edits preserves the source animation");
            }
            finally { editor.DiscardAndClose(); }
        }

        private static void EditorNeonOverlap(string dir)
        {
            var doc = new EditorDocument { Image = Solid(240, 220, Colors.Black) };
            Annotation Line(Point start, Point end) => new Annotation
            {
                Kind = Tool.Line, A = start, B = end, Colour = Colors.Red, Stroke = 10, Glow = 12,
            };
            var first = Line(new Point(30, 105), new Point(210, 105));
            var second = Line(new Point(125, 25), new Point(125, 195));
            doc.Items.Add(first);
            doc.Items.Add(second);
            var layered = ReadPixels(EditorWindow.RenderDocument(doc));
            first.CombineNeonCores = second.CombineNeonCores = true;
            var combined = ReadPixels(EditorWindow.RenderDocument(doc));
            int oldCross = Px(layered, 240, 124, 104), newCross = Px(combined, 240, 124, 104);
            Check(G(newCross) > G(oldCross) + 25 && Px(layered, 240, 60, 104) == Px(combined, 240, 60, 104),
                "combined Neon brightens the crossing while the isolated core stays the same (green "
                + G(oldCross) + " to " + G(newCross) + ")");
            string project = Path.Combine(dir, "neon-overlap.nocap");
            ProjectFile.Save(project, doc.Image, doc.Items, null, "Neon overlap");
            Check(ProjectFile.Load(project).Items.All(a => a.CombineNeonCores), "project files retain the Neon overlap mode");
        }

        private static void EditorPathAnchors(AppSettings settings, string dir)
        {
            var arrow = new Annotation { Kind = Tool.Arrow, A = new Point(20, 100), B = new Point(140, 100), Colour = Colors.Black, Stroke = 4 };
            arrow.Anchors = PathAnchor.From(arrow);
            arrow.Anchors[0].Out = new Point(45, 20);
            arrow.Anchors[1].In = new Point(115, 20);
            var start = PathAnchor.GeometryOf(arrow.Anchors, false).Bounds;
            int added = PathAnchor.Insert(arrow.Anchors, false, new Point(80, 40));
            var after = PathAnchor.GeometryOf(arrow.Anchors, false).Bounds;
            Check(added == 1 && arrow.Anchors.Count == 3 && Math.Abs(start.Top - after.Top) < 0.01
                && arrow.Hit(new Point(80, 40)), "inserting a point on a curved arrow preserves the curve and hit testing");
            var copy = arrow.Clone();
            copy.Anchors[1].Move(new Point(80, 20));
            Check(copy.Anchors[1].In.Y < arrow.Anchors[1].In.Y && arrow.Anchors[1].At.Y == 40, "moving an anchor moves its handles and keeps undo snapshots separate");
            var ellipse = new Annotation { Kind = Tool.Ellipse, A = new Point(25, 25), B = new Point(125, 85), Stroke = 3, Colour = Colors.Red, Fill = Colors.Blue };
            ellipse.Anchors = PathAnchor.From(ellipse);
            ellipse.ClosedPath = true;
            Check(ellipse.Anchors.Count == 4 && ellipse.Hit(new Point(75, 55)), "ellipses become closed curves with editable handles and a selectable fill");
            string path = Path.Combine(dir, "edited-paths.nocap");
            var image = Solid(180, 140, Colors.White);
            ProjectFile.Save(path, image, new[] { arrow, ellipse }, null, "Paths");
            var opened = ProjectFile.Load(path);
            Check(opened.Items[0].Anchors[1].At == arrow.Anchors[1].At && opened.Items[0].Anchors[1].In == arrow.Anchors[1].In
                && opened.Items[1].ClosedPath, "project files retain editable path anchors and handles");
            var editor = new EditorWindow(image, null, "Path menu", settings, null);
            try
            {
                editor.AddAnnotation(arrow);
                editor.SetSelection(new[] { arrow });
                var menu = editor.BuildCanvasMenu(new Point(80, 40), arrow);
                Check(menu.Items.OfType<MenuItem>().Any(m => Equals(m.Tag, "addpoint")), "the arrow right-click menu allows adding an anchor");
                var split = menu.Items.OfType<MenuItem>().First(m => Equals(m.Tag, "splitpoint"));
                split.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Check(editor.Items.Count == 2 && editor.Items[0].Kind == Tool.Line && editor.Items[1].Kind == Tool.Arrow
                    && editor.Items[0].Anchors.Last().At == editor.Items[1].Anchors[0].At,
                    "splitting an arrow creates two paths and leaves the arrowhead on the last part");
                var left = editor.Items[0];
                bool indicator = editor.TestDragPathEnd(left, left.Anchors.Count - 1, new Point(84, 40));
                Check(indicator && editor.Items.Count == 1 && editor.Items[0].Kind == Tool.Arrow && editor.Items[0].Anchors.Count == 3,
                    "a nearby endpoint displays a snap ring and joins the two paths without a duplicate anchor");
                editor.Undo();
                Check(editor.Items.Count == 2, "undo restores both separate paths after joining");
                editor.SelectTool(Tool.PathPen);
                editor.SetSelection(editor.Items);
                editor.TestDrawPenCurve(new Point(10, 20), new Point(20, 5), new Point(50, 20));
                editor.TestDrawPenCurve(new Point(90, 90), new Point(100, 75), new Point(120, 90));
                Check(editor.Items.Count == 4 && editor.CurrentTool == Tool.PathPen && editor.Selection.Count == 0
                    && editor.Items[2].Anchors.Count == 2 && editor.Items[2].Anchors[0].Out == new Point(20, 5)
                    && editor.Items[3].Anchors.Count == 2 && editor.Items[3].Anchors[0].At == new Point(90, 90),
                    "Path Pen starts with selected items and finishes consecutive curves as separate paths");
                var curve = editor.Items[2];
                var anchor = curve.Anchors[0];
                editor.TestConvertPathPoint(curve, 0, anchor.At + new Vector(1, 0));
                Check(anchor.At == new Point(10, 20) && anchor.In == anchor.At && anchor.Out == anchor.At,
                    "Alt-click removes both handles without deleting or moving the point, even with minor mouse jitter");
                editor.TestConvertPathPoint(curve, 0, new Point(30, 10));
                Check(anchor.At == new Point(10, 20) && anchor.In == new Point(-10, 30) && anchor.Out == new Point(30, 10),
                    "Alt-drag creates two handles while leaving the anchor in place");
            }
            finally { editor.DiscardAndClose(); }
        }

        private static void EditorPointer(AppSettings settings, string dir)
        {
            var baseImage = Solid(160, 120, Colors.CornflowerBlue);
            var basePixels = ReadPixels(baseImage);
            var pointer = new Annotation
            {
                Kind = Tool.Stamp, StampId = CapturedPointer.StampId,
                StampData = PixelArea.Png(Solid(18, 24, Colors.Black)),
                A = new Point(5, 6), B = new Point(23, 30),
            };
            string path = Path.Combine(dir, "editable-pointer.png");
            var localSettings = settings.Clone();
            localSettings.CaptureFolder = dir;
            var editor = new EditorWindow(baseImage, null, "Pointer test", localSettings, null, pointer: pointer);
            try
            {
                Check(editor.Items.Count == 1 && editor.Items[0].IsCapturedPointer
                    && !ReadPixels(editor.RenderFinal()).SequenceEqual(basePixels), "screenshot draws the pointer as its own item");
                editor.SetSelection(editor.Items);
                editor.MoveSelection(new Vector(48, 32));
                Check(editor.Items[0].A == new Point(53, 38) && editor.Items[0].B == new Point(71, 62), "the screenshot pointer moves independently");
                editor.SaveImage(path);
                var saved = CaptureEditHistory.Load(path, CaptureEditHistory.Fingerprint(path));
                Check(saved?.Items.Count == 1 && saved.Items[0].IsCapturedPointer
                    && ReadPixels(saved.Image).SequenceEqual(basePixels), "the saved capture preserves the pointer and the original screenshot pixels");
                editor.TrackPointerPress(new Point(56, 42));
                Check(!editor.TryRemoveHeldPointer(leftPressed: false), "right-click alone keeps the captured pointer");
                editor.TrackPointerPress(new Point(120, 100));
                Check(!editor.TryRemoveHeldPointer(leftPressed: true), "the chord leaves the pointer alone when left-click started elsewhere");
                editor.TrackPointerPress(new Point(56, 42));
                Check(editor.TryRemoveHeldPointer(leftPressed: true) && editor.Items.Count == 0
                    && ReadPixels(editor.RenderFinal()).SequenceEqual(basePixels), "holding left-click on the pointer and pressing right-click removes just the pointer");
                editor.Undo();
                Check(editor.Items.Count == 1 && editor.Items[0].IsCapturedPointer, "undo restores the deleted pointer");
                var reopened = new EditorWindow(EditorWindow.LoadImageFile(path), path, "Reopened pointer", localSettings, null);
                try
                {
                    Check(reopened.Items.Count == 1 && reopened.Items[0].IsCapturedPointer
                        && reopened.Items[0].A == new Point(53, 38), "reopening the screenshot restores the pointer at its saved position");
                }
                finally { reopened.DiscardAndClose(); }
            }
            finally { editor.DiscardAndClose(); }

            var area = new System.Drawing.Rectangle(0, 0, 128, 128);
            using (var image = new System.Drawing.Bitmap(area.Width, area.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            {
                var arrow = System.Windows.Forms.Cursors.Arrow;
                var position = new System.Drawing.Point(64, 64);
                var cursor = CapturedPointer.ReadShape(arrow.Handle, position);
                var shape = cursor?.InCapture(image, area);
                var pixels = shape == null ? Array.Empty<int>() : ReadPixels((BitmapSource)Stamps.Get(shape.StampId, shape.StampData));
                Check(shape?.IsCapturedPointer == true && pixels.Any(p => A(p) == 0) && pixels.Any(p => A(p) > 0),
                    "Windows arrow cursor retains both visible pixels and transparency");
                var elsewhere = new System.Drawing.Rectangle(500, 500, area.Width, area.Height);
                Check(cursor != null && cursor.InCapture(image, elsewhere) == null && CapturedPointer.Read(false) == null,
                    "screenshots exclude the cursor when it is outside the area or disabled");
            }
        }

        private static void EditorStampEffects(AppSettings settings, string dir)
        {
            var ground = Solid(192, 160, Colors.White);
            var stamp = Solid(80, 80, Colors.Transparent, new Int32Rect(20, 20, 35, 42), Colors.Black);
            var item = new Annotation
            {
                Kind = Tool.Stamp, StampId = CapturedPointer.StampId, StampData = PixelArea.Png(stamp),
                A = new Point(48, 32), B = new Point(128, 112), Colour = Colors.Blue,
            };
            var border = StampContour.For((BitmapSource)Stamps.Get(item.StampId, item.StampData));
            Check(!border.FillContains(new Point(0.02, 0.02)) && border.FillContains(new Point(0.4, 0.4)),
                "stamp contours exclude transparent pixels");

            var editor = new EditorWindow(ground, null, "Stamp effects", settings, null, pointer: item);
            try
            {
                editor.SetSelection(editor.Items);
                editor.SetBorder(Colors.Red);
                editor.SetBorderWidth(4);
                var outlined = ReadPixels(editor.RenderFinal());
                Check(Near(Px(outlined, 192, 66, 65), Colors.Red, 14) && Near(Px(outlined, 192, 48, 65), Colors.White, 0)
                    && Near(Px(outlined, 192, 80, 65), Colors.Black, 0), "stamp borders follow the visible edge and preserve the original fill");
                editor.SetBorder(Colors.Transparent);
                editor.SetColour(Colors.Blue);
                editor.SetGlow(16);
                var glowing = ReadPixels(editor.RenderFinal());
                var halo = Px(glowing, 192, 66, 65);
                Check(Bl(halo) > R(halo) && Near(Px(glowing, 192, 48, 65), Colors.White, 0)
                    && Near(Px(glowing, 192, 80, 65), Colors.Black, 0), "stamp glow lights the visible edge, leaving transparent padding clear");
                editor.SetStampNeonGlow(true);
                var neon = ReadPixels(editor.RenderFinal());
                var dark = new EditorDocument { Image = Solid(192, 160, Colors.Black) };
                dark.Items.Add(editor.Items.Single());
                var neonOnDark = ReadPixels(EditorWindow.RenderDocument(dark));
                int innerGlow = Px(neonOnDark, 192, 67, 65), midGlow = Px(neonOnDark, 192, 64, 65), outerGlow = Px(neonOnDark, 192, 60, 65);
                Check(!neon.SequenceEqual(glowing) && R(innerGlow) > 120 && R(innerGlow) > R(midGlow)
                    && R(midGlow) > R(outerGlow) && Bl(outerGlow) > R(outerGlow)
                    && Near(Px(neon, 192, 80, 65), Colors.Black, 0),
                    "neon stamp glow has a bright core that fades progressively into the coloured halo (red "
                    + R(innerGlow) + ", " + R(midGlow) + ", " + R(outerGlow) + ")");
                editor.SetBorder(Colors.Red);
                editor.SetFeather(4);
                string path = Path.Combine(dir, "stamp-effects.nocap");
                editor.SaveProject(path);
                var saved = ProjectFile.Load(path).Items.Single();
                Check(saved.Glow == 16 && saved.Feather == 4 && saved.BorderColour == Colors.Red
                    && saved.StampGlowColour == Colors.Blue && saved.StampNeonGlow, "stamp effects and colours survive reopening a project");
            }
            finally { editor.DiscardAndClose(); }

            var builtIn = StampContour.For(Stamps.Get("check", null));
            bool centre = builtIn.FillContains(new Point(0.5, 0.5), 0.0001, ToleranceType.Absolute);
            bool corner = builtIn.FillContains(new Point(0.02, 0.02), 0.0001, ToleranceType.Absolute);
            Check(centre && !corner, "built-in stamps trace their shape instead of the transparent frame (centre "
                + centre + ", corner " + corner + ", bounds " + builtIn.Bounds + ")");
            var ring = Solid(40, 40, Colors.Black, new Int32Rect(10, 10, 20, 20), Colors.Transparent);
            var ringContour = StampContour.For(ring);
            Check(ringContour.FillContains(new Point(0.1, 0.1), 0.0001, ToleranceType.Absolute)
                && !ringContour.FillContains(new Point(0.5, 0.5), 0.0001, ToleranceType.Absolute),
                "stamp contours retain transparent holes inside opaque pixels");
        }

        private static int Px(int[] px, int width, int x, int y) => px[y * width + x];
        private static byte A(int p) => (byte)((p >> 24) & 0xFF);
        private static byte R(int p) => (byte)((p >> 16) & 0xFF);
        private static byte G(int p) => (byte)((p >> 8) & 0xFF);
        private static byte Bl(int p) => (byte)(p & 0xFF);
        private static bool Near(int p, Color c, int tol) => Math.Abs(R(p) - c.R) <= tol && Math.Abs(G(p) - c.G) <= tol && Math.Abs(Bl(p) - c.B) <= tol;
        private static Color Hex(string h) => (Color)ColorConverter.ConvertFromString(h);

        private static BitmapSource Solid(int w, int h, Color c, Int32Rect? box = null, Color? boxColour = null)
        {
            var px = new int[w * h];
            int v(Color k) => (k.A << 24) | (k.R << 16) | (k.G << 8) | k.B;
            for (int i = 0; i < px.Length; i++) px[i] = v(c);
            if (box != null)
                for (int y = box.Value.Y; y < box.Value.Y + box.Value.Height; y++)
                    for (int x = box.Value.X; x < box.Value.X + box.Value.Width; x++) px[y * w + x] = v(boxColour.Value);
            var b = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, px, w * 4);
            b.Freeze();
            return b;
        }

        /// <summary>Every pixel outside the box (grown by one pixel) is unchanged; returns how many inside changed.</summary>
        private static int CompareOutside(int[] before, int[] after, int w, int h, Int32Rect box, out bool outsideSame)
        {
            outsideSame = true; int changed = 0;
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    bool inside = x >= box.X && x < box.X + box.Width && y >= box.Y && y < box.Y + box.Height;
                    bool near = x >= box.X - 1 && x <= box.X + box.Width && y >= box.Y - 1 && y <= box.Y + box.Height;
                    int i = y * w + x;
                    if (inside) { if (before[i] != after[i]) changed++; }
                    else if (!near && before[i] != after[i]) outsideSame = false;
                }
            return changed;
        }

        private static void EditorPatches(EditorWindow editor, int[] basePx)
        {
            var box = new Int32Rect(240, 240, 180, 90);
            foreach (var kind in new[] { Tool.Blur, Tool.Pixelate })
            {
                editor.AddAnnotation(new Annotation { Kind = kind, A = new Point(box.X, box.Y), B = new Point(box.X + box.Width, box.Y + box.Height), Colour = Colors.Red, Stroke = 4 });
                var px = ReadPixels(editor.RenderFinal());
                int changed = CompareOutside(basePx, px, 900, 560, box, out bool outsideSame);
                Check(changed > box.Width * box.Height / 10, kind + " changes the area (" + changed + " of " + box.Width * box.Height + " pixels)");
                Check(outsideSame, kind + " leaves every pixel outside the area unchanged");
                if (kind == Tool.Pixelate)
                {
                    bool solid = true;
                    for (int y = 240; y < 250; y++) for (int x = 240; x < 250; x++) if (Px(px, 900, x, y) != Px(px, 900, 240, 240)) solid = false;
                    Check(solid, "pixelate fills each 10 x 10 block with one colour");
                }
                else
                {
                    // a blurred text row has no hard edges left: neighbouring pixels differ by less than the original's sharpest step
                    int maxStepBefore = 0, maxStepAfter = 0;
                    for (int x = 241; x < 419; x++)
                    {
                        maxStepBefore = Math.Max(maxStepBefore, Math.Abs(G(Px(basePx, 900, x, 252)) - G(Px(basePx, 900, x - 1, 252))));
                        maxStepAfter = Math.Max(maxStepAfter, Math.Abs(G(Px(px, 900, x, 252)) - G(Px(px, 900, x - 1, 252))));
                    }
                    Check(maxStepAfter < maxStepBefore / 2, "blur softens edges (sharpest step " + maxStepBefore + " -> " + maxStepAfter + ")");
                }
                editor.Undo();
            }

            editor.AddAnnotation(new Annotation { Kind = Tool.Spotlight, A = new Point(300, 200), B = new Point(500, 350), Shape = ShapeKind.Rectangle, Colour = Colors.Red, Stroke = 4 });
            var sp = ReadPixels(editor.RenderFinal());
            bool insideSame = true;
            for (int y = 204; y < 346; y += 7) for (int x = 304; x < 496; x += 7) if (Px(sp, 900, x, y) != Px(basePx, 900, x, y)) insideSame = false;
            Check(insideSame, "spotlight leaves the inside untouched");
            int o = Px(sp, 900, 50, 300), ob = Px(basePx, 900, 50, 300);
            Check(R(o) < R(ob) * 0.6 && G(o) < G(ob) * 0.6 && Bl(o) < Bl(ob) * 0.6, "spotlight dims outside (" + R(ob) + " -> " + R(o) + ")");
            editor.Undo();
            Check(editor.Items.Count == 0, "undo removes the test items");
        }

        private static void EditorGeometry(EditorWindow editor, int[] basePx)
        {
            int corner = Px(basePx, 900, 0, 0);
            editor.AddAnnotation(new Annotation { Kind = Tool.Arrow, A = new Point(100, 50), B = new Point(300, 300), Colour = Colors.Red, Stroke = 4 });

            editor.Rotate(true);
            var img = editor.CurrentImage;
            Check(img.PixelWidth == 560 && img.PixelHeight == 900, "rotate right swaps width and height");
            Check(Px(ReadPixels(img), 560, 559, 0) == corner, "rotate right moves the top-left pixel to the top-right");
            var a = editor.Items[0].A;
            Check(Math.Abs(a.X - 510) < 0.01 && Math.Abs(a.Y - 100) < 0.01, "markup turns with the image: " + a);
            editor.Undo();
            editor.Rotate(false);
            Check(editor.CurrentImage.PixelWidth == 560 && Px(ReadPixels(editor.CurrentImage), 560, 0, 899) == corner, "rotate left moves the top-left pixel to the bottom-left");
            editor.Undo();

            editor.Flip(true);
            Check(Px(ReadPixels(editor.CurrentImage), 900, 899, 0) == corner && Math.Abs(editor.Items[0].A.X - 800) < 0.01, "flip horizontal mirrors pixels and markup");
            editor.Undo();
            editor.Flip(false);
            Check(Px(ReadPixels(editor.CurrentImage), 900, 0, 559) == corner, "flip vertical mirrors pixels");
            editor.Undo();

            editor.ResizeImage(450, 280);
            img = editor.CurrentImage;
            Check(img.PixelWidth == 450 && img.PixelHeight == 280, "resize gives exactly 450 x 280");
            Check(Near(Px(ReadPixels(img), 450, 0, 0), Hex("#1F2A3C"), 1), "resize keeps a flat area's colour");
            Check(Math.Abs(editor.Items[0].A.X - 50) < 0.01 && Math.Abs(editor.Items[0].A.Y - 25) < 0.01, "markup scales with the image");
            editor.Undo();
            Check(editor.CurrentImage.PixelWidth == 900, "resize can be undone");

            editor.CutOut(100, 160, true, SeamStyle.Straight);
            img = editor.CurrentImage;
            var cut = ReadPixels(img);
            Check(img.PixelHeight == 500 && img.PixelWidth == 900, "cut out of 60 rows leaves 500 rows");
            Check(Px(cut, 900, 450, 499) == Px(basePx, 900, 450, 559) && Px(cut, 900, 450, 20) == Px(basePx, 900, 450, 20), "the parts above and below the strip are kept");
            Check(Math.Abs(editor.Items[0].B.Y - 240) < 0.01, "markup below the strip moves up");
            editor.Undo();
            editor.CutOut(100, 160, true, SeamStyle.Torn);
            Check(editor.CurrentImage.PixelHeight == 500, "torn seam cut out keeps the right height");
            editor.Undo();
            editor.CutOut(300, 350, false, SeamStyle.Wave);
            Check(editor.CurrentImage.PixelWidth == 850 && editor.CurrentImage.PixelHeight == 560, "vertical wave cut out removes 50 columns");
            editor.Undo();
            editor.Undo(); // the arrow
            Check(editor.Items.Count == 0 && editor.CurrentImage.PixelWidth == 900, "geometry steps all undo");

            var framed = Solid(200, 120, Colors.White, new Int32Rect(40, 30, 60, 50), Hex("#1E88E5"));
            editor.AddTab(framed, null, "Trim", null);
            bool trimmed = editor.AutoCrop();
            img = editor.CurrentImage;
            Check(trimmed && img.PixelWidth == 60 && img.PixelHeight == 50, "auto-crop trims the plain border to 60 x 50 (" + img.PixelWidth + " x " + img.PixelHeight + ")");
            Check(Near(ReadPixels(img)[0], Hex("#1E88E5"), 0), "auto-crop keeps the content");
            editor.CloseTab(editor.ActiveTab, ask: false);
        }

        private static void EditorEffects(EditorWindow editor, int[] basePx)
        {
            int corner = Px(basePx, 900, 0, 0);
            editor.ApplyBorder(Colors.Red, 10);
            var img = editor.CurrentImage; var px = ReadPixels(img);
            Check(img.PixelWidth == 920 && img.PixelHeight == 580, "border adds 10 px on every side");
            Check(Near(Px(px, 920, 0, 0), Colors.Red, 0) && Near(Px(px, 920, 5, 300), Colors.Red, 0) && Px(px, 920, 10, 10) == corner, "border is red and the image sits inside it");
            editor.Undo();

            editor.ApplyShadow(8, 12, 0.5);
            img = editor.CurrentImage; px = ReadPixels(img);
            Check(img.PixelWidth == 900 + 8 + 24 && img.PixelHeight == 560 + 8 + 24, "drop shadow output is " + img.PixelWidth + " x " + img.PixelHeight);
            int shadow = Px(px, img.PixelWidth, 12 + 900 + 3, 12 + 560 + 3);
            Check(A(Px(px, img.PixelWidth, 0, 0)) == 0 && Px(px, img.PixelWidth, 12, 12) == corner && A(shadow) > 0 && A(shadow) < 255, "shadow is soft and the corner stays clear");
            editor.Undo();

            editor.ApplyTornEdges(Sides.Bottom);
            img = editor.CurrentImage; px = ReadPixels(img);
            int clear = 0;
            for (int x = 0; x < 900; x++) if (A(Px(px, 900, x, 559)) == 0) clear++;
            Check(img.PixelWidth == 900 && img.PixelHeight == 560 && clear == 900 && A(Px(px, 900, 450, 0)) == 255, "torn bottom edge makes the bottom row transparent and keeps the top");
            editor.Undo();
            Check(editor.CurrentImage.PixelWidth == 900 && editor.Items.Count == 0, "effects undo");
        }

        private static void EditorItems(EditorWindow editor)
        {
            var yellow = Hex("#FFF59D");
            var callout = new Annotation { Kind = Tool.Callout, A = new Point(40, 300), B = new Point(220, 380), Tail = new Point(300, 470), Fill = yellow, Colour = Hex("#5D4037"), Stroke = 3, Text = "Check this", Shadow = true };
            var magnify = new Annotation { Kind = Tool.Magnify, A = new Point(600, 300), B = new Point(680, 380), Source = new Point(450, 20), Zoom = 2, Shape = ShapeKind.Ellipse, Colour = Colors.White, Stroke = 3 };
            var pen = new Annotation { Kind = Tool.Pen, Points = new List<Point> { new Point(50, 450), new Point(80, 470), new Point(110, 450) }, Colour = Colors.Red, Stroke = 6 };
            var stamp = new Annotation { Kind = Tool.Stamp, StampId = "check", A = new Point(700, 450), B = new Point(764, 514) };
            foreach (var a in new[] { callout, magnify, pen, stamp }) editor.AddAnnotation(a);
            var px = ReadPixels(editor.RenderFinal());
            Check(Near(Px(px, 900, 60, 305), yellow, 3), "callout is filled with its colour");
            Check(callout.Bounds.Contains(callout.Tail) && callout.Hit(new Point(215, 405)), "callout tail is part of the item");
            Check(Near(Px(px, 900, 640, 340), Hex("#1F2A3C"), 3), "magnifier shows the enlarged area");
            Check(Near(Px(px, 900, 80, 469), Colors.Red, 30), "pen draws its stroke");
            Check(Near(Px(px, 900, 732, 456), Hex("#2E9E4F"), 12), "built-in stamp renders");

            Directory.CreateDirectory(Stamps.Folder);
            var magenta = Color.FromRgb(0xD0, 0x20, 0xC0);
            Save(Solid(20, 20, magenta), Path.Combine(Stamps.Folder, "Self-test mark.png"));
            var user = Stamps.UserStamps().FirstOrDefault(s => s.Name == "Self-test mark");
            Check(user != null, "your own PNG stamps are listed from " + Stamps.Folder);
            if (user != null)
            {
                editor.AddAnnotation(new Annotation { Kind = Tool.Stamp, StampId = user.Id, StampData = user.Data, A = new Point(780, 450), B = new Point(820, 490) });
                Check(Near(Px(ReadPixels(editor.RenderFinal()), 900, 800, 470), magenta, 3), "your own stamp renders");
                editor.Undo();
            }
            File.Delete(Path.Combine(Stamps.Folder, "Self-test mark.png"));
            int drawn = 0;
            foreach (var (id, _) in Stamps.BuiltIn) if (Stamps.Get(id, null) is DrawingImage di && di.Width > 1) drawn++;
            Check(drawn == Stamps.BuiltIn.Length, "all " + Stamps.BuiltIn.Length + " built-in stamps draw");
            for (int i = 0; i < 4; i++) editor.Undo();
            Check(editor.Items.Count == 0, "item test cleaned up");
        }

        private static void EditorSelection(EditorWindow editor)
        {
            Annotation Rect(double x0, double y0, double x1, double y1) => new Annotation { Kind = Tool.Rectangle, A = new Point(x0, y0), B = new Point(x1, y1), Colour = Colors.Red, Stroke = 4 };
            var r1 = Rect(100, 50, 150, 90); var r2 = Rect(200, 120, 260, 160); var r3 = Rect(320, 200, 340, 260);
            foreach (var r in new[] { r1, r2, r3 }) editor.AddAnnotation(r);
            editor.SetSelection(new[] { r1, r2, r3 });
            Check(editor.Selection.Count == 3, "three items selected");
            editor.Align(AlignMode.Left);
            Check(r1.A.X == 100 && r2.A.X == 100 && r3.A.X == 100, "align left lines up left edges at x = 100");
            editor.Undo();
            r1 = editor.Items[0]; r2 = editor.Items[1]; r3 = editor.Items[2];
            Check(r2.A.X == 200, "align can be undone");
            editor.SetSelection(new[] { r1, r2, r3 });
            editor.Align(AlignMode.Bottom);
            Check(r1.B.Y == 260 && r2.B.Y == 260 && r3.B.Y == 260, "align bottom lines up bottom edges at y = 260");
            editor.Undo();
            r1 = editor.Items[0]; r2 = editor.Items[1]; r3 = editor.Items[2];
            editor.SetSelection(new[] { r1, r2, r3 });
            editor.Distribute(true);
            Check(r1.A.X == 100 && Math.Abs(r2.A.X - 205) < 0.01 && r3.A.X == 320, "distribute spaces items evenly (middle at x = " + r2.A.X + ")");
            editor.Undo();
            r1 = editor.Items[0]; r2 = editor.Items[1]; r3 = editor.Items[2];

            editor.SetSelection(new[] { r1, r2 });
            editor.MoveSelection(new Vector(5, -3));
            Check(r1.A == new Point(105, 47) && r2.A == new Point(205, 117) && r3.A == new Point(320, 200), "nudging moves only the selected items");
            editor.SetSelection(new[] { r1 });
            editor.DuplicateSelection();
            Check(editor.Items.Count == 4 && editor.Items[3].A == new Point(117, 59) && editor.Selection.Count == 1 && editor.Selection[0] == editor.Items[3], "duplicate adds an offset copy and selects it");
            editor.SetSelection(new[] { r1 });
            editor.BringToFront();
            Check(editor.Items[3] == r1, "bring to front puts the item last");
            editor.SendToBack();
            Check(editor.Items[0] == r1, "send to back puts the item first");
            editor.SetSelection(new[] { r1, r2 });
            editor.DeleteSelection();
            Check(editor.Items.Count == 2 && !editor.Items.Contains(r1), "delete removes the selected items");
            for (int i = 0; i < 8; i++) editor.Undo();
            Check(editor.Items.Count == 0, "selection test cleaned up");
        }

        /// <summary>The item just drawn stays selected (setting on by default): a press on it moves it, a press elsewhere draws the next one.</summary>
        private static void EditorSelectNew(EditorWindow editor, AppSettings settings)
        {
            Check(new AppSettings().EditorSelectNewItems && AppSettings.FromJson("{}").EditorSelectNewItems, "selecting the item just drawn is on by default, also for older settings");
            bool was = settings.EditorSelectNewItems;
            settings.EditorSelectNewItems = true;
            try
            {
                editor.SelectTool(Tool.Rectangle);
                var box = editor.TestDrag(new Point(100, 100), new Point(220, 180));
                Check(box != null && editor.Items.Contains(box) && editor.Selection.Count == 1 && editor.Selection[0] == box, "a box just drawn is selected");
                var r = box.Box;
                var grabbed = editor.TestDrag(new Point(r.Left, r.Top + r.Height / 2), new Point(r.Left + 15, r.Top + r.Height / 2 + 10));
                Check(grabbed == null && editor.Items.Count == 1 && Math.Abs(box.Box.Left - (r.Left + 15)) < 0.01 && Math.Abs(box.Box.Top - (r.Top + 10)) < 0.01,
                    "dragging the selected box with the box tool moves it instead of drawing another");
                var arrowFree = editor.TestDrag(new Point(500, 300), new Point(600, 380));
                Check(arrowFree != null && editor.Items.Count == 2 && editor.Selection.Count == 1 && editor.Selection[0] == arrowFree, "a drag away from it draws the next box and selects that");
                editor.SelectTool(Tool.Arrow);
                Check(editor.Selection.Count == 0, "switching tools drops the selection");
                var arrow = editor.TestDrag(new Point(300, 60), new Point(420, 120));
                Check(arrow != null && editor.Selection.Count == 1 && editor.Selection[0] == arrow, "an arrow just drawn is selected");
                editor.DeleteSelection();
                Check(!editor.Items.Contains(arrow), "Delete removes the item just drawn");
                settings.EditorSelectNewItems = false;
                var plain = editor.TestDrag(new Point(600, 60), new Point(700, 140));
                Check(plain != null && editor.Items.Contains(plain) && editor.Selection.Count == 0, "with the setting off nothing is selected after drawing");
            }
            finally { settings.EditorSelectNewItems = was; editor.SelectTool(Tool.Select); }
            for (int i = 0; i < 6; i++) editor.Undo();
            Check(editor.Items.Count == 0, "select-new test cleaned up");
        }

        private static void EditorStylesAndInfo(EditorWindow editor, AppSettings settings, CaptureInfo info)
        {
            editor.SetColour(Hex("#123456"));
            Check(settings.EditorRecentColors != null && settings.EditorRecentColors[0] == "#123456", "picked colours go to the recent row");
            editor.SetFill(Hex("#FFF59D"));
            editor.SetShadow(true);
            var saved = editor.SaveQuickStyle("Self-test style");
            var copy = settings.Clone();
            var back = copy.EditorStyles?.FirstOrDefault(s => s.Name == "Self-test style");
            Check(saved != null && back != null && back.Colour == "#123456" && back.Fill == "#FFF59D" && back.Shadow, "quick style is saved in settings and survives a settings round trip");

            var r = new Annotation { Kind = Tool.Rectangle, A = new Point(10, 10), B = new Point(60, 60), Colour = Colors.Red, Stroke = 4 };
            editor.AddAnnotation(r);
            editor.SetSelection(new[] { r });
            editor.ApplyQuickStyle(QuickStyle.BuiltInStyles.First(s => s.Name == "Note blue"));
            Check(r.Colour == Hex("#1565C0") && r.Fill == Hex("#E3F2FD") && r.Shadow && r.Stroke == 3, "applying a quick style restyles the selection");
            editor.Undo();
            Check(editor.Items.Count == 1 && editor.Items[0].Colour == Colors.Red, "a quick style is one undo step");
            editor.RemoveQuickStyle("Self-test style");
            Check(settings.EditorStyles.All(s => s.Name != "Self-test style"), "a saved quick style can be removed");
            editor.Undo();
            editor.SetSelection(new Annotation[0]);
            editor.ApplyQuickStyle(QuickStyle.BuiltInStyles.First(s => s.Name == "Alert red")); // back to plain defaults

            var stamp = editor.InsertCaptureInfo();
            Check(stamp.Kind == Tool.Text && stamp.Text.Contains("Example Notes") && stamp.Text.Contains("Quarterly plan") && stamp.Text.Contains(info.Time.ToString("f")), "capture info stamp has date, app and window title");
            Check(stamp.Bounds.Bottom <= editor.CurrentImage.PixelHeight && editor.Selection.Contains(stamp), "capture info stamp is placed inside the image and selected");
            editor.Undo();
            Check(editor.Items.Count == 0, "style test cleaned up");
        }

        private static void EditorProject(EditorWindow editor, AppSettings settings, string dir, CaptureInfo info)
        {
            var items = new List<Annotation>
            {
                new Annotation { Kind = Tool.Rectangle, A = new Point(20, 30), B = new Point(220, 130), Colour = Hex("#E53935"), Stroke = 4, Fill = Hex("#80FFF59D"), Shadow = true },
                new Annotation { Kind = Tool.Arrow, A = new Point(400, 50), B = new Point(300, 120), Colour = Hex("#1E88E5"), Stroke = 5 },
                new Annotation { Kind = Tool.Text, A = new Point(500, 60), B = new Point(500, 60), Colour = Hex("#212121"), Stroke = 4, Text = "Two\nlines", Font = "Georgia", FontPx = 20 },
                new Annotation { Kind = Tool.Step, A = new Point(232, 140), B = new Point(232, 140), Colour = Hex("#1E88E5"), Stroke = 4 },
                new Annotation { Kind = Tool.Step, A = new Point(232, 330), B = new Point(232, 330), Colour = Hex("#1E88E5"), Stroke = 4 },
                new Annotation { Kind = Tool.Pen, Points = new List<Point> { new Point(1, 2), new Point(3.5, 4.25), new Point(9, 9) }, A = new Point(1, 2), B = new Point(9, 9), Colour = Hex("#43A047"), Stroke = 3 },
                new Annotation { Kind = Tool.Callout, A = new Point(600, 200), B = new Point(780, 260), Tail = new Point(560, 330), Text = "Bubble", Shape = ShapeKind.Ellipse, Colour = Hex("#212121"), Stroke = 2 },
                new Annotation { Kind = Tool.Magnify, A = new Point(700, 400), B = new Point(800, 500), Source = new Point(300, 300), Zoom = 3, Shape = ShapeKind.Rectangle, Colour = Hex("#FFFFFF"), Stroke = 3 },
                new Annotation { Kind = Tool.Blur, A = new Point(640, 394), B = new Point(860, 418), Colour = Hex("#E53935"), Stroke = 4 },
                new Annotation { Kind = Tool.Stamp, StampId = "user:mark.png", StampData = new byte[] { 1, 2, 3, 250 }, A = new Point(10, 400), B = new Point(42, 432) },
            };
            foreach (var a in items) editor.AddAnnotation(a);
            string path = Path.Combine(dir, "round trip.nocap");
            editor.SaveProject(path);
            Check(File.Exists(path) && editor.Tabs[editor.ActiveTab].ProjectPath == path, "project file written");
            using (var zip = ZipFile.OpenRead(path))
                Check(new[] { "base.png", "items.json", "info.json" }.All(n => zip.GetEntry(n) != null), "project is a zip with base.png, items.json and info.json");

            var other = new EditorWindow(Solid(16, 16, Colors.Gray), null, "Other", settings, null) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, ShowActivated = false };
            try
            {
                var doc = other.OpenFile(path);
                Check(other.Tabs.Count == 2 && other.ActiveTab == 1 && doc.ProjectPath == path, "opening a project adds a tab");
                var data = ProjectFile.Load(path);
                Check(data.Version == ProjectFile.Version, "project format version " + data.Version);
                var got = other.Items;
                Check(got.Count == items.Count && got.Select(a => a.Kind).SequenceEqual(items.Select(a => a.Kind)), "every item comes back in order (" + got.Count + ")");
                var diffs = new List<string>();
                for (int i = 0; i < Math.Min(got.Count, items.Count); i++)
                {
                    var x = items[i]; var y = got[i];
                    void D(bool ok, string field) { if (!ok) diffs.Add(x.Kind + "." + field); }
                    D(x.A == y.A && x.B == y.B, "A/B"); D(x.Colour == y.Colour, "Colour"); D(x.Stroke == y.Stroke, "Stroke"); D(x.Text == y.Text, "Text");
                    D(x.Number == y.Number, "Number"); D(x.Fill == y.Fill, "Fill"); D(x.Font == y.Font && x.FontPx == y.FontPx, "Font"); D(x.Shadow == y.Shadow, "Shadow");
                    D(x.Shape == y.Shape, "Shape"); D(x.Tail == y.Tail, "Tail"); D(x.Source == y.Source && x.Zoom == y.Zoom, "Magnify"); D(x.StampId == y.StampId, "StampId");
                    D(x.Points == null ? y.Points == null : y.Points != null && x.Points.SequenceEqual(y.Points), "Points");
                    D(x.StampData == null ? y.StampData == null : y.StampData != null && x.StampData.SequenceEqual(y.StampData), "StampData");
                }
                bool same = diffs.Count == 0;
                Check(same, "items keep their points, colours, text, fonts, shapes, numbers and stamps" + (same ? "" : ": " + string.Join(", ", diffs)));
                Check(got.Where(a => a.Kind == Tool.Step).Select(a => a.Number).SequenceEqual(new[] { 1, 2 }), "step numbers survive");
                Check(ReadPixels(other.CurrentImage).SequenceEqual(ReadPixels(editor.CurrentImage)), "base image comes back pixel for pixel");
                Check(other.Info != null && other.Info.AppName == info.AppName && other.Info.WindowTitle == info.WindowTitle && other.Info.Time == info.Time, "capture info survives");
                var again = other.OpenFile(path);
                Check(again == doc && other.Tabs.Count == 2, "opening the same project again switches to its tab");
            }
            finally { other.DiscardAndClose(); }
            for (int i = 0; i < items.Count; i++) editor.Undo();
            editor.Tabs[editor.ActiveTab].ProjectPath = null;
            Check(editor.Items.Count == 0, "project test cleaned up");
        }

        private static void EditorHooks(EditorWindow editor, string dir)
        {
            var oldRedact = EditorExtensions.SmartRedact; var oldGrab = EditorExtensions.GrabText; var oldSaved = EditorExtensions.Saved;
            try
            {
                EditorExtensions.SmartRedact = img => Task.FromResult<IList<Rect>>(new List<Rect> { new Rect(10, 10, 50, 20), new Rect(100, 100, 40, 10) });
                EditorExtensions.GrabText = img => Task.FromResult(new NoCap.Text.OcrResult { Lines = { new NoCap.Text.OcrLine { Text = "web-01.example.com 192.0.2.10" } } });
                editor.RefreshSmartButtons();
                Check(editor.SmartRedactVisible && editor.GrabTextVisible, "smart redact and grab text buttons show when available");
                var redact = editor.SmartRedactAsync();
                Wait(redact);
                Check(redact.Result == 2 && editor.Items.Count == 2 && editor.Items.All(a => a.Kind == Tool.Pixelate || a.Kind == Tool.Blur), "smart redact hides each found area");
                editor.Undo();
                Check(editor.Items.Count == 0, "smart redact is one undo step");
                var grab = editor.GrabTextAsync(confirm: false);
                Wait(grab);
                Check(grab.Result == "web-01.example.com 192.0.2.10", "grab text returns the recognised text");

                EditorExtensions.SmartRedact = null; EditorExtensions.GrabText = null;
                editor.RefreshSmartButtons();
                Check(!editor.SmartRedactVisible && !editor.GrabTextVisible, "smart redact and grab text hide when not available");

                string savedPath = null; CaptureInfo savedInfo = null;
                EditorExtensions.Saved = (p, i) => { savedPath = p; savedInfo = i; };
                string png = Path.Combine(dir, "saved.png");
                editor.SaveImage(png);
                Check(File.Exists(png) && savedPath == png && savedInfo == editor.Info, "saving calls the Saved hook with the path and capture info");
                var ctx = editor.BuildContext();
                Check(ctx.Image.PixelWidth == 900 && ctx.SavedPath == png && ctx.Info == editor.Info && ctx.Owner == editor, "Send to gets the finished image, path, info and owner");
                editor.Tabs[editor.ActiveTab].SavedPath = null;
            }
            finally { EditorExtensions.SmartRedact = oldRedact; EditorExtensions.GrabText = oldGrab; EditorExtensions.Saved = oldSaved; }

            var sample = ImageOps.Sample(editor.CurrentImage, 50, 300);
            Check(sample == Hex("#E6EAF1"), "colour picker reads the image pixel (" + ImageOps.Hex(sample) + ")");
        }

        private static void EditorTabs(EditorWindow editor, AppSettings settings)
        {
            editor.AddAnnotation(new Annotation { Kind = Tool.Line, A = new Point(1, 1), B = new Point(50, 50), Colour = Colors.Red, Stroke = 2 });
            editor.AddTab(Solid(300, 200, Colors.White), null, "Second", null);
            Check(editor.Tabs.Count == 2 && editor.ActiveTab == 1 && editor.Items.Count == 0 && editor.CurrentImage.PixelWidth == 300, "a new tab has its own image and no markup");
            editor.AddAnnotation(new Annotation { Kind = Tool.Line, A = new Point(1, 1), B = new Point(9, 9), Colour = Colors.Red, Stroke = 2 });
            editor.AddAnnotation(new Annotation { Kind = Tool.Line, A = new Point(2, 2), B = new Point(9, 9), Colour = Colors.Red, Stroke = 2 });
            editor.Undo();
            Check(editor.Items.Count == 1, "undo works inside the second tab");
            editor.SelectTab(0);
            Check(editor.Items.Count == 1 && editor.CurrentImage.PixelWidth == 900, "the first tab is untouched");
            editor.Undo();
            Check(editor.Items.Count == 0, "the first tab undoes its own step");
            editor.SelectTab(1);
            Check(editor.Items.Count == 1, "the second tab's history is separate");
            editor.Redo();
            Check(editor.Items.Count == 2, "redo in the second tab");
            Check(editor.CloseTab(1, ask: false) && editor.Tabs.Count == 1 && editor.ActiveTab == 0, "closing a tab returns to the other");

            editor.AddTab(Solid(40, 30, Colors.White), null, "Left tab", null);
            editor.AddTab(Solid(40, 30, Colors.White), null, "Target tab", null);
            var target = editor.Tabs[editor.ActiveTab];
            editor.AddTab(Solid(40, 30, Colors.White), null, "Right tab", null);
            var tabMenu = editor.BuildTabMenu(target);
            Check(NcMenu.Ids(tabMenu).SequenceEqual(new[] { "closetab", "closeother", "closeall", "-", "closeleft", "closeright" }),
                "the editor tab menu offers single, group, and directional close actions");
            Check(!MenusEnabled(editor.BuildTabMenu(editor.Tabs[0]), "closeleft") &&
                  !MenusEnabled(editor.BuildTabMenu(editor.Tabs[editor.Tabs.Count - 1]), "closeright"),
                "the editor tab menu disables directions without tabs");
            var right = NcMenu.Find(tabMenu, "closeright");
            right.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, right));
            Check(editor.Tabs.Count == 3 && ReferenceEquals(editor.Tabs[editor.ActiveTab], target),
                "closing tabs to the right keeps the clicked tab and selects it when the active tab closes");
            var single = NcMenu.Find(editor.BuildTabMenu(target), "closetab");
            single.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, single));
            Check(editor.Tabs.Count == 2 && !editor.Tabs.Contains(target), "Close tab closes the menu's target");
            editor.CloseTab(1, ask: false);

            var captures = Path.Combine(WorkDir("editor"), "autosave-captures");
            Directory.CreateDirectory(captures);
            var older = Path.Combine(captures, "older.png");
            var newer = Path.Combine(captures, "newer.png");
            ImageFiles.Write(Solid(100, 80, Colors.White), older, 90);
            ImageFiles.Write(Solid(100, 80, Colors.White), newer, 90);
            File.SetLastWriteTimeUtc(older, DateTime.UtcNow.AddDays(-2));
            File.SetLastWriteTimeUtc(newer, DateTime.UtcNow.AddDays(-1));
            string oldFolder = settings.CaptureFolder;
            settings.CaptureFolder = captures;
            try
            {
                editor.OpenFile(older);
                editor.AddAnnotation(new Annotation { Kind = Tool.Line, A = new Point(8, 8), B = new Point(70, 8), Colour = Colors.Red, Stroke = 4 });
                editor.AddAnnotation(new Annotation { Kind = Tool.Line, A = new Point(8, 20), B = new Point(70, 20), Colour = Colors.Blue, Stroke = 4 });
                editor.Undo();
                var expected = ReadPixels(editor.RenderFinal());
                Check(editor.CloseTab(editor.ActiveTab), "closing an edited capture flushes autosave");
                Check(expected.SequenceEqual(ReadPixels(EditorWindow.LoadImageFile(older))),
                    "the existing capture file contains the flattened editor changes");
                Check(EditorWindow.FindRecent(captures).FirstOrDefault().Path == older, "the edited older capture becomes most recent");
                var reopened = editor.OpenFile(older);
                Check(reopened.Items.Count == 1 && reopened.UndoStack.Count == 1 && reopened.RedoStack.Count == 1,
                    "reopening a capture restores both undo and redo history");
                editor.Redo();
                Check(editor.Items.Count == 2, "redo remains usable after reopening");
                editor.Undo();
                editor.Undo();
                Check(editor.Items.Count == 0, "undo can restore the original capture after reopening");
                editor.CloseTab(editor.ActiveTab, ask: false);
            }
            finally { settings.CaptureFolder = oldFolder; }

            editor.Show(); Pump();
            bool wasTabs = settings.EditorOpenInTabs;
            try
            {
                settings.EditorOpenInTabs = true;
                var incoming = new EditorWindow(Solid(120, 80, Colors.Black), null, "New capture", settings, null) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, ShowActivated = false };
                bool joined = EditorWindow.OpenAsTab(incoming);
                Pump();
                Check(joined && editor.Tabs.Count == 2 && editor.CurrentImage.PixelWidth == 120 && !incoming.IsVisible, "a new capture joins the open editor as a tab");
                editor.CloseTab(1, ask: false);
                settings.EditorOpenInTabs = false;
                var separate = new EditorWindow(Solid(120, 80, Colors.Black), null, "Own window", settings, null) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, ShowActivated = false };
                Check(!EditorWindow.OpenAsTab(separate) && editor.Tabs.Count == 1, "with tabs off a capture keeps its own window");
                separate.DiscardAndClose();
            }
            finally { settings.EditorOpenInTabs = wasTabs; }
        }

        private static void EditorUi(EditorWindow editor, AppSettings settings)
        {
            if (editor.Width < 1000 || editor.Height < 680) { editor.Width = Math.Max(editor.Width, 1000); editor.Height = Math.Max(editor.Height, 680); Pump(); editor.UpdateLayout(); } // room for the layout checks (a small capture opens a small editor since 0.1.8)
            // every tool's panel builds, with and without a selection
            foreach (Tool t in Enum.GetValues(typeof(Tool)))
            {
                editor.SelectTool(t);
                Pump();
            }
            Check(editor.CurrentTool == Tool.PathPen, "every tool can be selected and its panel built");
            var items = new[]
            {
                new Annotation { Kind = Tool.Callout, A = new Point(40, 300), B = new Point(220, 380), Tail = new Point(300, 470), Text = "Hi", Colour = Colors.Black, Stroke = 2 },
                new Annotation { Kind = Tool.Magnify, A = new Point(600, 300), B = new Point(680, 380), Source = new Point(450, 20), Colour = Colors.White, Stroke = 3 },
                new Annotation { Kind = Tool.Stamp, StampId = "star", A = new Point(700, 450), B = new Point(764, 514) },
            };
            foreach (var a in items) editor.AddAnnotation(a);
            editor.SelectTool(Tool.Select);
            editor.SetSelection(items);
            Pump();
            editor.SetSelection(new[] { items[0] });
            Pump();
            var shot = Render(editor);
            Check(shot.PixelWidth > 600 && shot.PixelHeight > 300, "editor with panel, selection and handles renders (" + shot.PixelWidth + " x " + shot.PixelHeight + ")");
            Save(shot, Path.Combine(WorkDir("editor"), "editor-tools.png"));
            for (int i = 0; i < items.Length; i++) editor.Undo();

            var page = EditorSettingsPage.Build(settings, null);
            var host = new Window { Content = page, Width = 700, Height = 700, Left = -20000, Top = 0, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Style = (Style)Application.Current.Resources["NcWindow"] };
            host.Show(); Pump();
            Check(((FrameworkElement)host.Content).ActualHeight > 200, "Editor settings page builds");
            host.Close();
        }

        private static void EditorArgs(string dir)
        {
            string project = Path.Combine(dir, "round trip.nocap");
            var found = NoCapApp.EditorFileArgs(new[] { "--updated", Path.Combine(dir, "saved.png"), project, "--startup", Path.Combine(dir, "missing.nocap") });
            Check(found.Count == 1 && found[0] == Path.GetFullPath(project), "NoCap.exe <file.nocap> is recognised (option values and missing files ignored)");
        }
    }
}
