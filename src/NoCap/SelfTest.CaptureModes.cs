using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NoCap.Capture;
using NoCap.Editor;
using NoCap.Ui;
using DPoint = System.Drawing.Point;
using DRect = System.Drawing.Rectangle;
using DSize = System.Drawing.Size;

namespace NoCap
{
    internal static partial class SelfTest
    {
        static partial void TestCaptureModes(AppSettings settings)
        {
            TestPixelFidelity(settings);
            TestCaptureDelivery(settings);
            TestStitching();
            TestMultiArea();
            TestFixedClamp();
            TestDelays(settings);
            TestPresets();
            TestOpenImage();
            TestWindowInfoAndElements();
            TestCaptureModeWindows();
        }

        private static void TestPixelFidelity(AppSettings settings)
        {
            // Odd dimensions, alternating one-pixel lines and all channel values expose
            // subpixel interpolation, accidental rescaling, byte-order and stride mistakes.
            const int w = 257, h = 129;
            var expected = new int[w * h];
            for (int y = 0; y < h; ++y)
                for (int x = 0; x < w; ++x)
                    expected[y * w + x] = unchecked((int)0xff000000) | (((x ^ y) & 1) * 255 << 16)
                        | (((x + 3 * y) & 255) << 8) | ((17 * x + y) & 255);
            var pattern = CaptureGeometry.ToBgraSource(expected, w, h);
            void Compare(BitmapSource image, string step)
            {
                if (image == null || image.PixelWidth != w || image.PixelHeight != h)
                {
                    Check(false, step + " has the original pixel dimensions");
                    return;
                }
                var rgb = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
                var actual = new int[expected.Length];
                rgb.CopyPixels(actual, w * 4, 0);
                int changed = actual.Where((value, i) => ((value ^ expected[i]) & 0xffffff) != 0).Count();
                Check(changed == 0, step + " RGB pixels changed: " + changed + " of " + expected.Length);
            }

            var editor = new EditorWindow(pattern, null, "Pixel fidelity", settings, null)
                { Topmost = true, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.CenterScreen };
            try
            {
                editor.Show();
                editor.ZoomTo(1);
                editor.UpdateLayout();
                ScPumpFor(250);
                CaptureNative.FlushComposition();
                var origin = editor.CanvasImage.PointToScreen(new Point());
                var bounds = new DRect((int)Math.Floor(origin.X + 0.5), (int)Math.Floor(origin.Y + 0.5), w, h);
                using (var desktop = ScreenCapture.CaptureRect(bounds, false))
                {
                    Compare(CaptureGeometry.ToBgraSource(desktop), "Editor at 1:1 on the desktop");
                    Compare(ImageFiles.ToBitmapSource(desktop), "Screen capture conversion");
                }
                editor.ZoomTo(2);
                Check(RenderOptions.GetBitmapScalingMode(editor.CanvasImage) == BitmapScalingMode.NearestNeighbor,
                    "magnified screenshot edges stay sharp");
                editor.ZoomTo(0.65);
                var output = editor.RenderFinal();
                Compare(output, "Editor export at reduced preview zoom");
                string path = Path.Combine(WorkDir("pixel-fidelity"), "exact.png");
                ImageFiles.Write(output, path, 90);
                Compare(EditorWindow.LoadImageFile(path), "Saved PNG");
                var copy = CapturePipeline.StartClipboardCopy(output);
                Wait(copy);
                Check(copy.Result.Copied, "pixel pattern copied successfully");
                Compare(Clipboard.GetImage(), "Windows clipboard bitmap");
                using (var png = Clipboard.GetData("PNG") as Stream)
                    Compare(png == null ? null : BitmapFrame.Create(png, BitmapCreateOptions.PreservePixelFormat,
                        BitmapCacheOption.OnLoad), "Windows clipboard PNG");
            }
            finally { editor.DiscardAndClose(); }
        }

        private static void TestCaptureDelivery(AppSettings settings)
        {
            var app = (NoCapApp)Application.Current;
            var pipeline = new CapturePipeline(app);
            var prior = (settings.AutoSave, settings.CopyToClipboard, settings.OpenEditor, settings.EditorOpenInTabs, settings.ImageFormat);
            settings.AutoSave = settings.CopyToClipboard = settings.OpenEditor = true;
            settings.EditorOpenInTabs = false;
            settings.ImageFormat = "png";
            try
            {
                foreach (bool tall in new[] { false, true })
                {
                    string label = tall ? "tall scrolling capture" : "single screenshot";
                    int w = tall ? 1200 : 480, h = tall ? 4350 : 272;
                    var basePixels = tall ? CaptureGeometry.ToBgraSource(ScrollPage(w, h), w, h) : SampleImage(w, h);
                    var pointer = tall ? null : new Annotation { Kind = Tool.Arrow, A = new Point(15, 30), B = new Point(76, 65), Colour = Colors.Red, Stroke = 4 };
                    var result = new CaptureResult
                    {
                        Image = basePixels, Pointer = pointer, Region = new DRect(0, 0, w, h),
                        Title = "Fixture " + label, Info = CaptureInfoBuilder.ForImport(tall ? "Scrolling" : "Region", "Fixture " + label, DateTime.Now)
                    };
                    var time = Stopwatch.StartNew();
                    var work = pipeline.DeliverAsync(result);
                    bool finished = ScPumpUntil(() => work.IsCompleted, 15000);
                    Check(finished, "capture output: " + label + " completes while its UI is pumped (" + time.ElapsedMilliseconds + " ms)");
                    if (!finished) return;
                    work.GetAwaiter().GetResult();
                    Check(result.SavedPath != null && File.Exists(result.SavedPath), "capture output: " + label + " saves a real PNG");
                    var editor = app.Windows.OfType<EditorWindow>().FirstOrDefault(x => x.Tabs.Any(tab => tab.IsAt(result.SavedPath)) && result.SavedPath != null);
                    try
                    {
                        Check(editor?.CurrentImage.PixelWidth == w && editor.CurrentImage.PixelHeight == h, "capture output: " + label + " opens in the editor at the exact pixel size");
                        Check(result.Copied && Clipboard.ContainsImage() && Clipboard.GetImage()?.PixelHeight == h,
                            "capture output: " + label + " remains in the Windows clipboard after the copy thread completes");
                        if (result.SavedPath == null) continue;
                        string hash = CaptureEditHistory.Fingerprint(result.SavedPath);
                        Check(hash == result.SavedHash && editor?.Tabs[editor.ActiveTab].SavedHash == hash, "capture output: " + label + " hands off the exact saved hash for edit autosave");
                        var saved = EditorWindow.LoadImageFile(result.SavedPath);
                        Check(saved.PixelWidth == w && saved.PixelHeight == h && MatchPixel(saved, result.Image, w / 2, h / 2),
                            "capture output: " + label + " preserves PNG pixels");
                        if (!tall)
                        {
                            var edit = CaptureEditHistory.Load(result.SavedPath, hash);
                            Check(edit?.Items.Count == 1 && edit.Items[0].Kind == Tool.Arrow && editor?.Items.Count == 1
                                && ReferenceEquals(editor.CurrentImage, basePixels),
                                "capture output: a fresh editor uses the in-memory base and editable markup; a reopened file also has its sidecar");
                        }
                    }
                    finally { editor?.Close(); }
                }
            }
            finally
            {
                (settings.AutoSave, settings.CopyToClipboard, settings.OpenEditor, settings.EditorOpenInTabs, settings.ImageFormat) = prior;
            }
        }

        private static bool MatchPixel(BitmapSource first, BitmapSource second, int x, int y)
        {
            byte[] At(BitmapSource image)
            {
                var value = new byte[4];
                var source = image.Format == PixelFormats.Bgra32 ? image : new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
                source.CopyPixels(new Int32Rect(x, y, 1, 1), value, 4, 0);
                return value;
            }
            return At(first).SequenceEqual(At(second));
        }

        // ---------------- synthetic scroll frames ----------------

        /// <summary>A pixel that is different on every row (and varies along the row), so overlaps are unambiguous.</summary>
        private static int ScrollPx(int x, int y) => unchecked((int)(0xFF000000u | (((uint)y * 2654435761u) ^ ((uint)x * 40503u)) & 0x00FFFFFFu));

        private static int[] ScrollPage(int width, int height, int seed = 0)
        {
            var px = new int[width * height];
            for (int y = 0; y < height; y++) for (int x = 0; x < width; x++) px[y * width + x] = ScrollPx(x, y + seed);
            return px;
        }

        private static int[] Rows(int[] page, int width, int top, int rows)
        {
            var f = new int[width * rows];
            Array.Copy(page, top * width, f, 0, f.Length);
            return f;
        }

        private static int[] Stack(int width, params int[][] parts)
        {
            var all = new List<int>();
            foreach (var p in parts) all.AddRange(p);
            return all.ToArray();
        }

        private static bool SameRows(int[] a, int[] b) => a.Length == b.Length && a.SequenceEqual(b);

        private static void TestStitching()
        {
            const int W = 40, H = 100;

            // plain overlap: 300-row page seen through a 100-row window, last step shorter, then no movement
            var page = ScrollPage(W, 300);
            var frames = new[] { 0, 60, 120, 180, 200, 200 }.Select(o => Rows(page, W, o, H)).ToList();
            var r = ScrollStitcher.Stitch(frames, W, H);
            Check(r.Width == W && r.Height == 300, "stitch: plain overlap gives the whole 300-row page (" + r.Width + " x " + r.Height + ")");
            Check(SameRows(r.Pixels, page), "stitch: every pixel matches the page");
            Check(r.Shifts.SequenceEqual(new[] { 60, 60, 60, 20 }), "stitch: measured shifts 60, 60, 60, 20 (" + string.Join(",", r.Shifts) + ")");
            Check(r.ReachedEnd && r.Header == 0 && r.Footer == 0 && r.NoOverlapCount == 0, "stitch: end detected, no header or footer");

            // sticky header (15 rows) and footer (10 rows) stay put while 75 rows of content scroll
            var header = ScrollPage(W, 15, 100000);
            var footer = ScrollPage(W, 10, 200000);
            var content = ScrollPage(W, 200);
            var sticky = new[] { 0, 30, 60, 90, 120, 125, 125 }.Select(o => Stack(W, header, Rows(content, W, o, 75), footer)).ToList();
            var rs = ScrollStitcher.Stitch(sticky, W, H);
            var expected = Stack(W, header, content, footer);
            Check(rs.Header == 15 && rs.Footer == 10, "stitch: sticky header 15 rows and footer 10 rows found (" + rs.Header + ", " + rs.Footer + ")");
            Check(rs.Height == 225 && SameRows(rs.Pixels, expected), "stitch: header and footer kept once, content complete (" + rs.Height + " rows)");

            // no overlap between two frames: the second is appended whole
            var gap = ScrollStitcher.Stitch(new[] { Rows(page, W, 0, H), Rows(page, W, 100, H) }, W, H);
            Check(gap.Height == 200 && gap.NoOverlapCount == 1 && SameRows(gap.Pixels, Rows(page, W, 0, 200)), "stitch: no overlap appends the next frame whole");

            // identical frames: nothing moved, so the result is the first frame
            var still = ScrollStitcher.Stitch(new[] { Rows(page, W, 0, H), Rows(page, W, 0, H), Rows(page, W, 60, H) }, W, H);
            Check(still.ReachedEnd && still.Frames == 1 && still.Height == H && SameRows(still.Pixels, Rows(page, W, 0, H)), "stitch: an unchanged frame ends the capture");

            // stopped scrolling but a caret blinks: still the end, nothing is repeated
            var blink = Rows(page, W, 60, H); blink[50 * W + 3] = unchecked((int)0xFF000000);
            var rbl = ScrollStitcher.Stitch(new[] { Rows(page, W, 0, H), Rows(page, W, 60, H), blink, Rows(page, W, 60, H) }, W, H);
            Check(rbl.ReachedEnd && rbl.Height == 160 && SameRows(rbl.Pixels, Rows(page, W, 0, 160)), "stitch: a blinking caret after the end doesn't repeat the frame (" + rbl.Height + ")");

            var live = new ScrollStitcher(W, H);
            live.Add(Rows(page, W, 0, H));
            Check(live.IsUnmoved(Rows(page, W, 0, H)) && !live.IsUnmoved(Rows(page, W, 60, H)) && live.Frames == 1, "stitch: an unmoved frame is recognised without adding it");

            // length guard
            var capped = ScrollStitcher.Stitch(frames, W, H, new StitchOptions { MaxLength = 150 });
            Check(capped.Truncated && capped.Height == 150 && SameRows(capped.Pixels, Rows(page, W, 0, 150)), "stitch: stops at the maximum length (" + capped.Height + ")");

            // a scrollbar thumb at the right edge changes in every frame; the ignored edge still lets frames match
            var withBar = frames.Select((f, i) =>
            {
                var c = (int[])f.Clone();
                for (int y = 0; y < H; y++) for (int x = W - 4; x < W; x++) c[y * W + x] = (y / 10 == i) ? unchecked((int)0xFF808080) : unchecked((int)0xFFEEEEEE);
                return c;
            }).ToList();
            var rb = ScrollStitcher.Stitch(withBar, W, H, new StitchOptions { IgnoreRight = 4 });
            bool contentOk = rb.Height == 300;
            for (int y = 0; contentOk && y < 300; y++) for (int x = 0; x < W - 4; x++) if (rb.Pixels[y * W + x] != page[y * W + x]) { contentOk = false; break; }
            Check(contentOk && rb.Shifts.SequenceEqual(new[] { 60, 60, 60, 20 }), "stitch: a moving scrollbar thumb is ignored when matching");

            // one changed pixel inside the overlap (a blinking caret) still matches
            var caret = frames.Take(3).Select(f => (int[])f.Clone()).ToList();
            caret[1][5 * W + 7] = unchecked((int)0xFF000000);
            var rc = ScrollStitcher.Stitch(caret, W, H);
            Check(rc.Shifts.SequenceEqual(new[] { 60, 60 }) && rc.Height == 220 && SameRows(rc.Pixels, Rows(page, W, 0, 220)), "stitch: a small change in the overlap still matches");

            TestStitchingChatPages(W, H);

            // horizontal: a 300-column strip seen through a 100-column window
            const int HW = 100, HH = 40;
            var wide = new int[300 * HH];
            for (int y = 0; y < HH; y++) for (int x = 0; x < 300; x++) wide[y * 300 + x] = ScrollPx(y, x);
            var hFrames = new[] { 0, 60, 120, 180, 200, 200 }.Select(o =>
            {
                var f = new int[HW * HH];
                for (int y = 0; y < HH; y++) Array.Copy(wide, y * 300 + o, f, y * HW, HW);
                return f;
            }).ToList();
            var rh = ScrollStitcher.Stitch(hFrames, HW, HH, null, horizontal: true);
            Check(rh.Width == 300 && rh.Height == HH && SameRows(rh.Pixels, wide), "stitch: horizontal scrolling joins left to right (" + rh.Width + " x " + rh.Height + ")");
        }

        /// <summary>
        /// The v0.1.2 bug: a chat page came out with the same messages over and over. Chat pages have wide blank gaps
        /// between messages and a message box floating over the bottom of the conversation, with messages still visible
        /// beside it. Blank rows used to count as matching rows, and the floating box broke every overlap, so whole
        /// frames were appended again and again.
        /// </summary>
        private static void TestStitchingChatPages(int W, int H)
        {
            const int Plain = unchecked((int)0xFF202020);
            // messages: 12 rows of "text" every 40 rows, blank between
            int[] ChatPage(int rows)
            {
                var px = new int[W * rows];
                for (int y = 0; y < rows; y++) for (int x = 0; x < W; x++) px[y * W + x] = (y % 40) < 12 ? ScrollPx(x, y) : Plain;
                return px;
            }
            int[] WithBox(int[] frame)
            {
                // the message box: rows 80..94, columns 4..35; the conversation shows beside and below it
                var f = (int[])frame.Clone();
                for (int y = 80; y < 95; y++) for (int x = 4; x < 36; x++) f[y * W + x] = (y == 80 || y == 94) ? unchecked((int)0xFF707070) : unchecked((int)0xFFF0F0F0);
                return f;
            }

            var chat = ChatPage(400);
            var offsets = new[] { 0, 30, 60, 90, 120, 150, 180, 210, 240, 270, 300, 300 };
            var plainFrames = offsets.Select(o => Rows(chat, W, o, H)).ToList();
            var rp = ScrollStitcher.Stitch(plainFrames, W, H);
            Check(rp.Height == 400 && SameRows(rp.Pixels, chat) && rp.Shifts.All(v => v == 30), "stitch: blank gaps between messages don't confuse the match (" + rp.Height + " rows, shifts " + string.Join(",", rp.Shifts) + ")");

            var boxed = offsets.Select(o => WithBox(Rows(chat, W, o, H))).ToList();
            var rbox = ScrollStitcher.Stitch(boxed, W, H);
            bool contentOk = rbox.Height == 400 && SameRows(Rows(rbox.Pixels, W, 0, 380), Rows(chat, W, 0, 380));
            bool boxOnce = contentOk && SameRows(Rows(rbox.Pixels, W, 380, 20), Rows(boxed.Last(), W, 80, 20));
            Check(contentOk && boxOnce && rbox.NoOverlapCount == 0 && rbox.Footer == 20, "stitch: a floating message box is kept once at the bottom, nothing repeated (" + rbox.Height + " rows, footer " + rbox.Footer + ", no-overlap " + rbox.NoOverlapCount + ")");

            // same box at the top of the conversation (a floating date chip): counted with the header, nothing repeated
            int[] WithChip(int[] frame)
            {
                var f = (int[])frame.Clone();
                for (int y = 2; y < 9; y++) for (int x = 12; x < 28; x++) f[y * W + x] = unchecked((int)0xFF3060C0);
                return f;
            }
            var chipped = offsets.Select(o => WithChip(Rows(chat, W, o, H))).ToList();
            var rchip = ScrollStitcher.Stitch(chipped, W, H);
            Check(rchip.Height == 400 && rchip.NoOverlapCount == 0 && SameRows(Rows(rchip.Pixels, W, 100, 300), Rows(chat, W, 100, 300)), "stitch: a floating chip at the top doesn't repeat (" + rchip.Height + " rows, header " + rchip.Header + ")");

            // blank space alone can't prove where a frame belongs: a live capture rejects it instead of guessing
            var sparse = new int[W * 400];
            for (int y = 0; y < 400; y++) for (int x = 0; x < W; x++) sparse[y * W + x] = (y % 120) < 6 ? ScrollPx(x, y) : Plain;
            var live = new ScrollStitcher(W, H, new StitchOptions { AppendWithoutOverlap = false });
            live.Add(Rows(sparse, W, 0, H));
            var guess = live.Add(Rows(sparse, W, 30, H));
            Check(guess.Rejected && guess.NoOverlap && live.Frames == 1 && live.Length == H, "stitch: a frame only blank space could place is rejected, not guessed");

            // the old fallback still exists for callers that ask for it: no overlap appends the frame whole
            var rnd = ScrollPage(W, 300);
            var keep = ScrollStitcher.Stitch(new[] { Rows(rnd, W, 0, H), Rows(rnd, W, 100, H) }, W, H);
            Check(keep.NoOverlapCount == 1 && keep.Height == 200, "stitch: AppendWithoutOverlap keeps the old behaviour (" + keep.Height + ")");
        }

        // ---------------- multi-area ----------------

        private static void TestMultiArea()
        {
            const int W = 50, H = 40;
            var src = ScrollPage(W, H);
            using (var bmp = CaptureGeometry.ToBitmap(src, W, H))
            {
                var areas = new[] { new DRect(5, 5, 10, 10), new DRect(30, 20, 10, 15), new DRect(8, 8, 10, 4) };
                using (var clear = CaptureGeometry.ComposeMulti(bmp, areas, transparent: true))
                using (var white = CaptureGeometry.ComposeMulti(bmp, areas, transparent: false))
                {
                    Check(clear.Width == 35 && clear.Height == 30, "multi-area: one image of the bounding box (" + clear.Width + " x " + clear.Height + ")");
                    var c = CaptureGeometry.ReadPixels(clear);
                    var w = CaptureGeometry.ReadPixels(white);
                    Check(c[0] == src[5 * W + 5] && c[29 * 35 + 34] == src[34 * W + 39], "multi-area: corners come from the selected areas");
                    Check(c[(3) * 35 + 12] == src[8 * W + 17], "multi-area: an overlapping third area is included");
                    Check(c[15 * 35 + 25] == src[20 * W + 30], "multi-area: second area at its own offset");
                    Check(c[0 * 35 + 20] == 0 && c[25 * 35 + 2] == 0, "multi-area: unselected parts are transparent");
                    Check(w[0 * 35 + 20] == unchecked((int)0xFFFFFFFF) && w[0] == src[5 * W + 5], "multi-area: or white when transparency is off");
                    var source = CaptureGeometry.ToBgraSource(clear);
                    var back = ReadPixels(source);
                    Check(source.PixelWidth == 35 && (back[20] >> 24) == 0 && back[0] == src[5 * W + 5], "multi-area: transparency survives into the editor image");

                    // each area stays its own piece in the editor; screen coordinates (offset by 100) map onto the picture
                    var onScreen = areas.Select(a => new DRect(a.X + 100, a.Y + 100, a.Width, a.Height)).ToList();
                    var bounds = new DRect(105, 105, 35, 30);
                    var split = MultiPieces.Split(clear, bounds, onScreen, transparent: true);
                    Check(split != null && split.Value.Pieces.Count == 3 && split.Value.Pieces.All(p => p.IsPiece), "multi-area: each area opens as its own piece");
                    if (split != null)
                    {
                        var second = split.Value.Pieces[1].Box;
                        Check(Math.Abs(second.X - 25) < 0.01 && Math.Abs(second.Y - 15) < 0.01 && Math.Abs(second.Width - 10) < 0.01 && Math.Abs(second.Height - 15) < 0.01,
                            "multi-area: a piece sits where its area was, at its own size (" + second + ")");
                        var canvas = ReadPixels(split.Value.Canvas);
                        Check(split.Value.Canvas.PixelWidth == 35 && split.Value.Canvas.PixelHeight == 30 && canvas.All(px => px == 0), "multi-area: the pieces lie on a blank see-through canvas");
                        var doc = new NoCap.Editor.EditorDocument { Image = split.Value.Canvas };
                        doc.Items.AddRange(split.Value.Pieces);
                        var flat = ReadPixels(NoCap.Editor.EditorWindow.RenderDocument(doc));
                        bool same = true;
                        foreach (var (x, y) in new[] { (0, 0), (34, 29), (12, 3), (25, 15), (20, 0), (2, 25) }) same &= flat[y * 35 + x] == back[y * 35 + x];
                        Check(same, "multi-area: the saved picture of the pieces matches the flat capture");
                        // a pixelate over a piece works on the piece, not the blank canvas under it
                        doc.Items.Add(new NoCap.Editor.Annotation { Kind = NoCap.Editor.Tool.Pixelate, A = new Point(25, 15), B = new Point(35, 30), Stroke = 4 });
                        var hidden = ReadPixels(NoCap.Editor.EditorWindow.RenderDocument(doc));
                        bool opaque = true; int changed = 0;
                        for (int y = 15; y < 30; y++) for (int x = 25; x < 35; x++) { opaque &= ((uint)hidden[y * 35 + x] >> 24) == 255; if (hidden[y * 35 + x] != back[y * 35 + x]) changed++; }
                        Check(opaque && changed > 0, "multi-area: pixelate over a piece pixelates the piece, not the empty canvas under it (" + changed + " pixels changed)");
                        var result = new CaptureResult { Image = source, Pointer = new NoCap.Editor.Annotation { Kind = NoCap.Editor.Tool.Rectangle } };
                        MultiPieces.Apply(result, clear, bounds, onScreen, transparent: true);
                        var items = CapturePipeline.EditableItems(result);
                        Check(items.Count == 4 && items.Take(3).All(p => p.IsPiece) && items[3] == result.Pointer, "multi-area: the pointer stays on top of the pieces");
                    }
                    var white2 = MultiPieces.Split(white, bounds, onScreen, transparent: false);
                    Check(white2 != null && ReadPixels(white2.Value.Canvas).All(px => px == unchecked((int)0xFFFFFFFF)), "multi-area: a white canvas when transparency is off");
                    Check(MultiPieces.Split(clear, bounds, onScreen.Take(1).ToList(), true) == null, "multi-area: a single area stays one flat picture");
                }
            }
            Throws(() => { using (var b = CaptureGeometry.ToBitmap(src, W, H)) CaptureGeometry.ComposeMulti(b, new[] { new DRect(100, 100, 5, 5) }, true); }, "No area", "multi-area: nothing selected is refused");
        }

        // ---------------- fixed-size frame ----------------

        private static void TestFixedClamp()
        {
            var monitors = new[] { new DRect(0, 0, 1920, 1080), new DRect(1920, 0, 1280, 1024) };
            var desk = new DRect(0, 0, 3200, 1080);
            var s640 = new DSize(640, 480);
            Check(CaptureGeometry.ClampFixed(new DPoint(10, 10), s640, monitors, desk) == new DRect(0, 0, 640, 480), "fixed size: pushed inside the top-left corner");
            Check(CaptureGeometry.ClampFixed(new DPoint(960, 540), s640, monitors, desk) == new DRect(640, 300, 640, 480), "fixed size: centred on the pointer");
            Check(CaptureGeometry.ClampFixed(new DPoint(1900, 500), s640, monitors, desk) == new DRect(1280, 260, 640, 480), "fixed size: stays on the pointer's monitor at its right edge");
            Check(CaptureGeometry.ClampFixed(new DPoint(3190, 1000), s640, monitors, desk) == new DRect(2560, 544, 640, 480), "fixed size: second monitor's bottom-right corner");
            Check(CaptureGeometry.ClampFixed(new DPoint(2500, 500), new DSize(2000, 900), monitors, desk) == new DRect(1200, 50, 2000, 900), "fixed size: larger than a monitor stays on the desktop");
            TestMagnifierPlacement();
            Check(CaptureGeometry.ClampFixed(new DPoint(100, 100), new DSize(4000, 2000), monitors, desk) == desk, "fixed size: larger than the desktop is cut to it");
            Check(CaptureGeometry.ClampFixed(new DPoint(3100, 1060), s640, monitors, desk) == new DRect(2560, 544, 640, 480), "fixed size: pointer below a shorter monitor uses the nearest one");
        }

        private static void TestMagnifierPlacement()
        {
            var lens = new DSize(120, 160);
            var left = new DRect(-1600, 200, 1600, 900);
            var right = new DRect(0, -120, 1920, 1080);
            var screens = new[] { left, right };
            foreach (var screen in screens)
                foreach (var point in new[] { new DPoint(screen.Left, screen.Top), new DPoint(screen.Right - 1, screen.Top),
                    new DPoint(screen.Left, screen.Bottom - 1), new DPoint(screen.Right - 1, screen.Bottom - 1) })
                {
                    var panel = CaptureGeometry.PlaceMagnifier(point, lens, CaptureGeometry.MonitorFor(point, screens, DRect.Union(left, right)));
                    Check(screen.Contains(panel) && !panel.Contains(point) && panel.Size == lens,
                        "capture magnifier: lens and readout stay together at corner " + point + " of " + screen);
                }
            var small = new DRect(-10, 35, 90, 95);
            var reduced = CaptureGeometry.PlaceMagnifier(new DPoint(35, 80), lens, small);
            Check(small.Contains(reduced) && reduced.Width > 0 && reduced.Height < lens.Height,
                "capture magnifier: the entire panel fits a viewport smaller than the readout");

            // James, Dec 9 2026: the lens sits outside the capture frame whenever the screen has room for it
            var desk = new DRect(0, 0, 1920, 1080);
            var upLeft = new DRect(40, 40, 260, 540);   // dragged from the bottom right up to the top left
            var lensUp = CaptureGeometry.PlaceMagnifier(new DPoint(40, 40), lens, desk, upLeft);
            Check(desk.Contains(lensUp) && !lensUp.IntersectsWith(upLeft) && lensUp.Size == lens,
                "capture magnifier: dragging up to the top-left corner keeps the lens outside the frame (" + lensUp + ")");
            var downRight = new DRect(300, 200, 400, 300);
            var plain = CaptureGeometry.PlaceMagnifier(new DPoint(700, 500), lens, desk);
            Check(CaptureGeometry.PlaceMagnifier(new DPoint(700, 500), lens, desk, downRight) == plain && !plain.IntersectsWith(downRight),
                "capture magnifier: a drag down and right keeps the usual spot beside the pointer");
            var upRight = new DRect(300, 200, 400, 300);   // pointer at its top-right corner
            var lensUr = CaptureGeometry.PlaceMagnifier(new DPoint(699, 200), lens, desk, upRight);
            Check(!lensUr.IntersectsWith(upRight) && desk.Contains(lensUr), "capture magnifier: top-right corner drag stays outside the frame");
            var hovered = new DRect(800, 400, 200, 150);   // a hovered item with the pointer inside it
            var lensIn = CaptureGeometry.PlaceMagnifier(new DPoint(850, 450), lens, desk, hovered);
            Check(!lensIn.IntersectsWith(hovered) && desk.Contains(lensIn), "capture magnifier: a hovered item's frame stays clear");
            var label = new DRect(40, 10, 300, 24);
            var lensLabel = CaptureGeometry.PlaceMagnifier(new DPoint(40, 40), lens, desk, upLeft, label);
            Check(!lensLabel.IntersectsWith(upLeft) && !lensLabel.IntersectsWith(label), "capture magnifier: keeps off the size label too");
            var whole = CaptureGeometry.PlaceMagnifier(new DPoint(960, 540), lens, desk, desk);
            Check(whole == CaptureGeometry.PlaceMagnifier(new DPoint(960, 540), lens, desk),
                "capture magnifier: a frame with no room around it keeps the lens beside the pointer");
        }

        private static void TestDelays(AppSettings settings)
        {
            var s = new AppSettings();
            Check(CaptureModes.EffectiveDelay(CaptureAction.DelayedRegion, 0, s) == 3, "delayed capture: 3 seconds by default");
            s.CaptureDelaySeconds = 25;
            Check(CaptureModes.EffectiveDelay(CaptureAction.DelayedRegion, 0, s) == 10, "delayed capture: setting capped at 10 seconds");
            Check(CaptureModes.EffectiveDelay(CaptureAction.Region, 5, s) == 5 && CaptureModes.EffectiveDelay(CaptureAction.Region, 0, s) == 0, "an explicit delay wins; other captures don't wait");
            Check(CaptureModes.PipelineAction(CaptureAction.DelayedRegion) == CaptureAction.Region && CaptureModes.Handles(CaptureAction.Scrolling) && !CaptureModes.Handles(CaptureAction.Region), "action routing");

            var sw = Stopwatch.StartNew();
            var t = DelayCountdown.WaitAsync(1);
            Wait(t, 10000);
            Check(t.Result && sw.ElapsedMilliseconds >= 1000, "countdown waits its full second (" + sw.ElapsedMilliseconds + " ms)");
            Check(!System.Windows.Forms.Application.OpenForms.OfType<CaptureToast>().Any(), "countdown is closed before the capture");
        }

        // ---------------- presets and hotkeys ----------------

        private static void TestPresets()
        {
            var s = new AppSettings();
            Check(s.CapturePresets.Count == 2 && s.CapturePresets.All(p => p.Id.StartsWith("sample-")), "two sample presets on a first run");
            var setHotkeys = AppSettings.DefaultHotkeys.Values.Where(v => !string.IsNullOrEmpty(v)).ToList();
            Check(setHotkeys.Distinct(StringComparer.OrdinalIgnoreCase).Count() == setHotkeys.Count, "default hotkeys are all different (" + setHotkeys.Count + " set, the rest left for the user)");
            foreach (var a in CapturePresets.Actions.Concat(new[] { CaptureAction.OpenFile, CaptureAction.OpenClipboard }))
                Check(HotkeyManager.Describe(a) != a.ToString(), "described for the Hotkeys page: " + HotkeyManager.Describe(a));

            var docs = CapturePreset.New("Docs 1280", CaptureAction.FixedRegion);
            docs.DelaySeconds = 2; docs.IncludeCursor = true; docs.ImageFormat = "jpg"; docs.AutoSave = false; docs.OpenEditor = false; docs.Hotkey = "Ctrl+Alt+Shift+F10";
            docs.SaveFolder = WorkDir("preset-workflow");
            docs.FileNamePattern = "Ticket {source} {date} {time}";
            s.CapturePresets.Add(docs);
            s.FixedRegionWidth = 800; s.FixedRegionHeight = 600; s.ScrollHorizontal = true; s.MultiRegionTransparent = false;
            s.Save();
            string json = File.ReadAllText(AppPaths.SettingsFile);
            var back = AppSettings.Load();
            File.Delete(AppPaths.SettingsFile);
            var d = back.CapturePresets.FirstOrDefault(p => p.Id == docs.Id);
            Check(d != null && d.Name == "Docs 1280" && d.ActionValue == CaptureAction.FixedRegion && d.DelaySeconds == 2 && d.IncludeCursor && d.ImageFormat == "jpg"
                  && d.SaveFolder == docs.SaveFolder && d.FileNamePattern == docs.FileNamePattern
                  && !d.AutoSave && !d.OpenEditor && d.CopyToClipboard && d.Hotkey == "Ctrl+Alt+Shift+F10", "preset save and load round trip");
            Check(back.CapturePresets.Count == 3 && back.FixedRegionWidth == 800 && back.FixedRegionHeight == 600 && back.ScrollHorizontal && !back.MultiRegionTransparent, "capture mode settings round trip");
            Check(json.Contains("\"CapturePresets\""), "presets are stored in settings.json");
            var clone = s.Clone(); clone.CapturePresets[2].Name = "Changed";
            Check(s.CapturePresets[2].Name == "Docs 1280", "Clone copies presets independently");

            var eff = docs.ApplyTo(s);
            Check(eff.ImageFormat == "jpg" && eff.IncludeCursor && !eff.AutoSave && !eff.OpenEditor && eff.CopyToClipboard, "a preset overrides format, pointer, save, editor and copy");
            Check(s.ImageFormat == "png" && !s.IncludeCursor && s.AutoSave, "the user's settings are left alone");
            var now = new DateTime(2026, 12, 6, 13, 14, 15);
            var path = ImageFiles.NextCapturePath(eff, now, new CaptureInfo { AppName = "PowerShell" });
            Check(path == Path.Combine(docs.SaveFolder, "2026-12", "Ticket PowerShell 2026-12-06 13.14.15.jpg")
                && s.CaptureFolder != docs.SaveFolder, "a preset routes its capture to its own folder and filename");
            var ticket = CapturePreset.TicketEvidence();
            var evidence = ticket.ApplyTo(s);
            Check(ticket.ActionValue == CaptureAction.Region && evidence.AutoSave && evidence.CopyToClipboard && !evidence.OpenEditor
                && evidence.FileNamePattern.StartsWith("Evidence ") && string.IsNullOrEmpty(ticket.Hotkey),
                "Ticket evidence saves and copies a region without claiming a hotkey");
            Check(new CapturePreset { Action = "RecordVideo" }.ActionValue == CaptureAction.Region && new CapturePreset { Action = "nonsense" }.ActionValue == CaptureAction.Region, "unknown preset actions fall back to a region");

            HotkeyGesture.TryParse("Ctrl+Alt+Shift+F10", out var f10);
            HotkeyGesture.TryParse("Ctrl+Alt+Shift+F9", out var f9);
            Check((CapturePresets.FindConflict(s, f10, CaptureAction.Region, null) ?? "").Contains("Docs 1280"), "an action shortcut can't reuse a preset's");
            Check(CapturePresets.FindConflict(s, f10, null, docs.Id) == null, "a preset keeps its own shortcut");
            s.SetHotkey(CaptureAction.Region, "Ctrl+Alt+Shift+F9");
            Check((CapturePresets.FindConflict(s, f9, null, docs.Id) ?? "").Contains(HotkeyManager.Describe(CaptureAction.Region)), "a preset can't reuse an action's shortcut");

            // registration: duplicates between actions and presets, and between presets, are reported per preset
            var hs = new AppSettings();
            foreach (CaptureAction a in Enum.GetValues(typeof(CaptureAction))) hs.SetHotkey(a, "");
            hs.SetHotkey(CaptureAction.Region, "Ctrl+Alt+Shift+F9");
            var pa = CapturePreset.New("Uses F9", CaptureAction.Region); pa.Hotkey = "Ctrl+Alt+Shift+F9";
            var pb = CapturePreset.New("First F10", CaptureAction.Region); pb.Hotkey = "Ctrl+Alt+Shift+F10";
            var pc = CapturePreset.New("Second F10", CaptureAction.Region); pc.Hotkey = "Ctrl+Alt+Shift+F10";
            var pd = CapturePreset.New("Broken", CaptureAction.Region); pd.Hotkey = "Ctrl+NotAKey";
            hs.CapturePresets = new List<CapturePreset> { pa, pb, pc, pd };
            using (var hm = new HotkeyManager())
            {
                hm.RegisterAll(hs);
                var f = hm.PresetFailures;
                Check(f.TryGetValue(pa.Id, out var ma) && ma.Contains(HotkeyManager.Describe(CaptureAction.Region)), "registration: a preset using an action's shortcut is reported");
                Check(f.TryGetValue(pc.Id, out var mc) && mc.Contains("First F10"), "registration: two presets with one shortcut are reported");
                Check(f.TryGetValue(pd.Id, out var md) && md.Contains("valid"), "registration: an invalid preset shortcut is reported");
                Check(!f.TryGetValue(pb.Id, out var mb) || mb.Contains("another app"), "registration: the first preset keeps its shortcut");
                hm.UnregisterAll();
            }
        }

        // ---------------- open from file and clipboard ----------------

        private static void TestOpenImage()
        {
            string dir = WorkDir("capture");
            const int W = 20, H = 10;
            var px = ScrollPage(W, H);
            px[0] = 0;  // one fully transparent pixel
            var src = BitmapSource.Create(W, H, 300, 300, PixelFormats.Bgra32, null, px, W * 4);
            string path = Path.Combine(dir, "open-300dpi.png");
            Save(src, path);
            var img = CaptureModes.LoadImageFile(path);
            Check(img.PixelWidth == W && img.PixelHeight == H && Math.Abs(img.DpiX - 96) < 0.01 && img.Format == PixelFormats.Bgra32, "open file: a 300 DPI PNG opens at its pixel size as 96 DPI BGRA");
            Check(ReadPixels(img).SequenceEqual(px), "open file: every pixel, transparency included, is kept");
            try { File.Delete(path); Check(!File.Exists(path), "open file: the file isn't kept open"); }
            catch (IOException) { Fail("open file: the file is still locked"); }
            Throws(() => CaptureModes.LoadImageFile(Path.Combine(dir, "missing.png")), null, "open file: a missing file is an error");
            File.WriteAllText(Path.Combine(dir, "not-an-image.png"), "hello");
            Throws(() => CaptureModes.LoadImageFile(Path.Combine(dir, "not-an-image.png")), null, "open file: a file that isn't a picture is an error");

            var clip = CaptureGeometry.ToBgraSource(ScrollPage(30, 12), 30, 12);
            if (!ClipboardHelper.TrySetImage(clip)) { Skip("open clipboard: the clipboard is busy on this machine"); return; }
            var fromClip = CaptureModes.ReadClipboardImage(out string source);
            Check(fromClip != null && fromClip.PixelWidth == 30 && fromClip.PixelHeight == 12, "open clipboard: the copied picture comes back at its size");
            if (fromClip != null)
            {
                var a = ReadPixels(fromClip); var e = ScrollPage(30, 12);
                Check(a[0] == e[0] && a[11 * 30 + 29] == e[11 * 30 + 29], "open clipboard: pixels are unchanged");
            }
            string drop = Path.Combine(dir, "clipboard-file.png");
            Save(clip, drop);
            try
            {
                Clipboard.SetFileDropList(new System.Collections.Specialized.StringCollection { drop });
                var fromFile = CaptureModes.ReadClipboardImage(out string name);
                Check(fromFile != null && fromFile.PixelWidth == 30 && name == "clipboard-file.png", "open clipboard: a copied image file opens");
            }
            catch (System.Runtime.InteropServices.ExternalException ex) { Skip("open clipboard: couldn't put a file on the clipboard (" + ex.Message + ")"); }
            try { Clipboard.Clear(); } catch { }
            Check(CaptureModes.ReadClipboardImage(out _) == null, "open clipboard: nothing there gives no picture");
        }

        // ---------------- capture info and UI Automation ----------------

        private static void TestWindowInfoAndElements()
        {
            const string title = "NoCap capture-info probe";
            var button = new Button { Content = "Probe button", Width = 140, Height = 40, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(30, 30, 0, 0) };
            var tall = new Border { Height = 3000, Background = Brushes.SteelBlue };
            var scroller = new ScrollViewer { Content = tall, VerticalScrollBarVisibility = ScrollBarVisibility.Visible, Height = 200, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 100, 0, 0) };
            var grid = new Grid();
            grid.Children.Add(button);
            grid.Children.Add(scroller);
            var w = new Window
            {
                Title = title, Content = grid, Width = 420, Height = 360, Left = -20000, Top = 0,
                WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false, ShowInTaskbar = false,
            };
            try
            {
                w.Show(); Pump();
                IntPtr hwnd = new WindowInteropHelper(w).Handle;
                var bounds = Native.VisibleBounds(hwnd);
                var started = DateTime.Now;
                var info = CaptureInfoBuilder.ForWindow(hwnd, bounds, "ActiveWindow");
                Check(info.WindowTitle == title, "capture info: window title \"" + info.WindowTitle + "\"");
                string exe = Process.GetCurrentProcess().MainModule.FileName;
                Check(string.Equals(Path.GetFullPath(info.ProcessPath), Path.GetFullPath(exe), StringComparison.OrdinalIgnoreCase), "capture info: process path " + info.ProcessPath);
                Check(!string.IsNullOrWhiteSpace(info.AppName), "capture info: app name \"" + info.AppName + "\"");
                Check(info.Mode == "ActiveWindow" && info.Bounds == bounds && !string.IsNullOrEmpty(info.Monitor), "capture info: mode, bounds and monitor (" + info.Monitor + ")");
                Check(Math.Abs((info.Time - started).TotalSeconds) < 30, "capture info: time of capture");
                var none = CaptureInfoBuilder.ForWindow(IntPtr.Zero, new DRect(0, 0, 10, 10), "FullScreen");
                Check(none.AppName == "" && none.WindowTitle == "" && none.Mode == "FullScreen", "capture info: a full-screen capture has no app");
                var imported = CaptureInfoBuilder.ForImport("OpenFile", "a.png", new DateTime(2026, 1, 2));
                Check(imported.Mode == "OpenFile" && imported.WindowTitle == "a.png" && imported.Time.Year == 2026, "capture info: opened files keep their name and time");

                // UI Automation: walk down from the window to the button under a point (off the UI thread, as the picker does)
                var center = button.PointToScreen(new Point(button.ActualWidth / 2, button.ActualHeight / 2));
                var corner = button.PointToScreen(new Point(0, 0));
                var pt = new DPoint((int)Math.Round(center.X), (int)Math.Round(center.Y));
                List<ElementHit> chain;
                try
                {
                    var task = Task.Run(() => ElementProbe.Chain(hwnd, pt, 8000));
                    Wait(task, 30000);
                    chain = task.Result;
                }
                catch (Exception ex) { Skip("element lookup: UI Automation isn't usable here (" + ex.Message + ")"); return; }
                if (chain.Count == 0) { Skip("element lookup: UI Automation returned nothing for an off-screen window on this machine"); return; }
                var last = chain[chain.Count - 1];
                bool isButton = false;
                try { isButton = last.Element.Cached.ControlType == ControlType.Button; } catch { }
                Check(chain.Count >= 2 && isButton && last.Name == "Probe button", "element lookup: the button under the point (" + string.Join(" > ", chain.Select(c => c.Label)) + ")");
                Check(Math.Abs(last.Bounds.X - corner.X) <= 2 && Math.Abs(last.Bounds.Y - corner.Y) <= 2 && Math.Abs(last.Bounds.Width - button.ActualWidth * Dpi.For(button)) <= 3,
                    "element lookup: the button's screen rectangle " + last.Bounds);
                Check(last.Label.EndsWith(": Probe button"), "element lookup: label \"" + last.Label + "\"");

                var inScroll = scroller.PointToScreen(new Point(60, 60));
                var sp = new DPoint((int)inScroll.X, (int)inScroll.Y);
                var scrollTask = Task.Run(() =>
                {
                    var c = ElementProbe.Chain(hwnd, sp, 8000);
                    var pattern = ElementProbe.FindScrollable(c, false, out var owner);
                    if (pattern == null) return "";
                    pattern.ScrollVertical(ScrollAmount.LargeIncrement);
                    return owner.Label;
                });
                Wait(scrollTask, 30000);
                Check(scrollTask.Result.Length > 0, "scrolling: finds the scrollable element under the point (" + scrollTask.Result + ")");
                for (int i = 0; i < 20 && scroller.VerticalOffset <= 0; i++) { Pump(); scroller.UpdateLayout(); System.Threading.Thread.Sleep(10); }
                Check(scroller.VerticalOffset > 0, "scrolling: its scroll pattern really moves it (" + scroller.VerticalOffset + ")");
            }
            finally { w.Close(); }
        }

        // ---------------- settings and app hooks ----------------

        private static void TestCaptureModeWindows()
        {
            var app = Application.Current as NoCapApp;
            if (app == null) { Skip("capture mode windows: no app"); return; }
            Check(app.ActionHandlers.ContainsKey(CaptureAction.OpenFile) && app.ActionHandlers.ContainsKey(CaptureAction.OpenClipboard), "open file and clipboard actions are registered");
            var dir = WorkDir("capture");
            var sw = new SettingsWindow(app) { Width = 960, Height = 900, WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, ShowActivated = false };
            try
            {
                sw.Show();
                foreach (var page in new[] { "presets", "capture", "hotkeys" })
                {
                    sw.Navigate(page); Pump();
                    var shot = Render(sw);
                    Check(shot.PixelWidth > 400 && shot.PixelHeight > 300, "settings page '" + page + "' renders with the capture modes");
                    Save(shot, Path.Combine(dir, "settings-" + page + ".png"));
                }
            }
            finally { sw.Close(); }

            var editor = new Editor.EditorWindow(SampleImage(200, 100), null, "Info", app.Settings, null, new CaptureInfo { AppName = "Example", Mode = "Region" });
            try { Check(editor.Info != null && editor.Info.AppName == "Example", "the editor receives the capture info"); }
            finally { editor.DiscardAndClose(); }
        }
    }
}
