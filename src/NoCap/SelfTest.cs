using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NoCap.Editor;
using NoCap.Themes;
using NoCap.Updates;

namespace NoCap
{
    /// <summary>
    /// NoCap.exe --self-test &lt;folder&gt;
    /// Runs the real code paths (settings, hotkeys, files, editor rendering, theme contrast, update checks,
    /// download verification and the portable update swap with rollback) in a throwaway profile, renders the
    /// README screenshots with fictional sample data, and writes self-test.txt. Exit code 0 means every check passed.
    /// </summary>
    internal static partial class SelfTest
    {
        private static readonly StringBuilder Report = new StringBuilder();
        private static int _passed, _failed;
        private static string _dir;

        /// <summary>
        /// The core sections every release must pass (James, Dec 6: "Quick set per release"): launch, settings,
        /// hotkeys, captures, the editor and its basic tools, and the update path. <c>--quick</c> runs these plus any
        /// sections named with <c>--sections</c>; the full suite runs nightly.
        /// </summary>
        internal static readonly string[] QuickSections =
        {
            "Settings", "Hotkeys", "Image files", "Editor", "Theme contrast", "Release notes and versions",
            "Update checks", "Download verification", "Portable update swap", "Capture modes", "Capture overlay",
            "Editor tools and effects",
        };

        /// <summary>Null runs every section; otherwise only sections whose name is in the set.</summary>
        private static HashSet<string> _only;

        /// <summary>
        /// Arguments after <c>--self-test &lt;dir&gt;</c>: <c>--quick</c> (the core set) and <c>--sections "A;B"</c>
        /// (exact section names, added to the quick set or run alone).
        /// </summary>
        public static int Run(string dir, string[] options)
        {
            options = options ?? new string[0];
            bool quick = options.Contains("--quick");
            var named = new List<string>();
            int i = Array.IndexOf(options, "--sections");
            if (i >= 0 && i + 1 < options.Length)
                named.AddRange(options[i + 1].Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).Where(x => x.Length > 0));
            if (quick || named.Count > 0)
            {
                _only = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (quick) foreach (var x in QuickSections) _only.Add(x);
                foreach (var x in named) _only.Add(x);
            }
            return Run(dir);
        }

        public static int Run(string dir)
        {
            _dir = Path.GetFullPath(dir);
            Directory.CreateDirectory(_dir);
            string profile = Path.Combine(_dir, "profile");
            try { if (Directory.Exists(profile)) Directory.Delete(profile, true); } catch { }
            AppPaths.RoamingOverride = Path.Combine(profile, "roaming");
            AppPaths.LocalOverride = Path.Combine(profile, "local");
            if (_only != null) Line("Sections: " + string.Join("; ", _only.OrderBy(x => x)));
            Line("NoCap " + AppPaths.CurrentVersionText + " self-test on " + Environment.OSVersion + ", .NET " + Environment.Version + ", " + DateTime.Now.ToString("u"));

            var app = new NoCapApp { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            NoCapApp.LoadThemeResources(app);
            ThemeManager.Apply(ThemeManager.Dark);

            var settings = new AppSettings { CaptureFolder = Path.Combine(_dir, "captures"), Theme = ThemeManager.Dark, EditorAutoCopy = false }; // the copy-after-change test turns it on
            var sample = new FakeHandler(ReleaseResponder("v0.2.0", SampleNotes, ok: true));
            var updates = new UpdateService(settings, sample);
            app.InitForSelfTest(settings, updates);

            Section("Settings", () => TestSettings());
            Section("Hotkeys", () => TestHotkeys());
            Section("Hold to capture", () => TestHold());
            Section("Image files", () => TestImageFiles(settings));
            Section("Editor", () => TestEditor(settings));
            Section("Theme contrast", () => TestContrast());
            Section("Release notes and versions", () => TestParsing());
            Section("Update checks", () => TestUpdateChecks(settings));
            Section("Download verification", () => TestDownloads(settings));
            Section("Portable update swap", () => TestPortableSwap());
            // feature areas live in SelfTest.<Area>.cs as partial methods
            Section("Capture modes", () => TestCaptureModes(settings));
            Section("Capture overlay", () => TestOverlay(settings));
            Section("Editor tools and effects", () => TestEditorTools(settings));
            Section("Output formats and destinations", () => TestOutputs(settings));
            Section("Library and text recognition", () => TestLibrary(settings));
            Section("Recording", () => TestRecording(settings));
            Section("Editor app, remote windows and scrolling", () => TestNextRelease(settings));
            Section("Editor icon and toolbar", () => TestToolbarRelease(settings));
            Section("Open menus and pop-ups", () => TestPopups());
            Section("Window and content in apps with their own title bar", () => TestContentAreas());
            Section("Editor takes the shape of each capture", () => TestEditorFit(settings));
            Section("Window and content in a real Edge window", () => TestRealEdge());
            Section("Choose the app icon", () => TestAppIcons());
            Section("Guide builder", () => TestGuides(settings));
            Section("Right-click menus, dragging captures out and the recent strip", () => TestContextMenus(settings));
            Section("Library button, tray item, icon and taskbar identity", () => TestLibraryAccess(settings));
            Section("Dragging captures out with a real mouse: recent strip and library to a window and File Explorer", () => TestDragOutReal(settings));
            Section("Picker: single items and the right-click menu", () => TestPickerItems(settings));
            Section("Remote views: parts found in the picture", () => TestRemoteParts(settings));
            Section("Scrolling capture: fixed parts once, live preview", () => TestScrolling(settings));
            Section("Shortcuts ahead of every app, hotkey notes, tray order, shortcut icons", () => TestShortcutFixes(settings));
            Section("Windows 11 File Explorer menu", () => TestExplorerMenu(settings));
            Section("Round tools from the centre, more shapes, zoom styles", () => TestFocusTools(settings));
            Section("Capture bar", () => TestCaptureBar(settings));
            Section("Capture widget", () => TestCaptureWidget(settings));
            Section("Windows and screenshots", () => TestWindows(app, settings, updates));

            if (_only != null)
                foreach (var x in _only.Where(x => !SeenSections.Contains(x, StringComparer.OrdinalIgnoreCase)))
                    Fail("--sections names \"" + x + "\", which isn't a self-test section (names must match exactly)");
            Line("");
            Line(_failed == 0 ? $"PASSED: all {_passed} checks" : $"FAILED: {_failed} of {_passed + _failed} checks");
            if (_only != null) Line($"({_skippedSections} sections not run: quick set; the full suite runs nightly)");
            File.WriteAllText(Path.Combine(_dir, "self-test.txt"), Report.ToString());
            try { updates.Dispose(); } catch { }
            return _failed == 0 ? 0 : 1;
        }

        static partial void TestCaptureModes(AppSettings settings);
        static partial void TestOverlay(AppSettings settings);
        static partial void TestEditorTools(AppSettings settings);
        static partial void TestOutputs(AppSettings settings);
        static partial void TestLibrary(AppSettings settings);
        static partial void TestRecording(AppSettings settings);

        /// <summary>Folder for files a test writes (inside the self-test folder).</summary>
        internal static string WorkDir(string area) { string d = Path.Combine(_dir, "work", area); Directory.CreateDirectory(d); return d; }

        // ---------------- harness ----------------

        private static void Line(string s) { Report.AppendLine(s); }

        private static int _skippedSections;
        private static readonly List<string> SeenSections = new List<string>();

        private static void Section(string name, Action body)
        {
            SeenSections.Add(name);
            if (_only != null && !_only.Contains(name)) { _skippedSections++; return; }
            Line("");
            Line("== " + name);
            File.WriteAllText(Path.Combine(_dir, "self-test.txt"), Report.ToString());
            try { body(); }
            catch (Exception ex) { Fail(name + " crashed: " + ex); }
        }

        private static void Check(bool ok, string what)
        {
            if (ok) { _passed++; Line("  ok   " + what); }
            else Fail(what);
        }

        private static void Fail(string what) { _failed++; Line("  FAIL " + what); }

        /// <summary>Records a check that can't run here (for example no Media Foundation on this Windows edition).</summary>
        private static void Skip(string what) { Line("  skip " + what); }

        private static void Throws(Action a, string contains, string what)
        {
            try { a(); Fail(what + " (no error)"); }
            catch (Exception ex) { Check(contains == null || ex.Message.IndexOf(contains, StringComparison.OrdinalIgnoreCase) >= 0, what + " -> " + ex.Message); }
        }

        private static void Pump()
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
        }

        private static void Wait(Task t, int timeoutMs = 20000)
        {
            var sw = Stopwatch.StartNew();
            while (!t.IsCompleted && sw.ElapsedMilliseconds < timeoutMs) { Pump(); Thread.Sleep(5); }
            if (!t.IsCompleted) throw new TimeoutException("task timed out");
            t.GetAwaiter().GetResult();
        }

        // ---------------- settings ----------------

        private static void TestSettings()
        {
            var d = new AppSettings();
            Check(d.AutoSave && d.CopyToClipboard && d.OpenEditor, "defaults: save, copy and open the editor after each capture");
            Check(d.GetHotkey(CaptureAction.Region) == "PrintScreen", "default region hotkey is PrtScn");
            Check(d.Theme == "Dark" && d.AutoCheckUpdates, "default theme dark, automatic update checks on");

            Directory.CreateDirectory(AppPaths.SettingsDirectory);
            // a settings file written by a future NoCap with fields this version doesn't know
            File.WriteAllText(AppPaths.SettingsFile, "{\"SchemaVersion\":9,\"Theme\":\"Light\",\"FutureFeature\":{\"Enabled\":true,\"Level\":3},\"Hotkeys\":[{\"Action\":\"Region\",\"Gesture\":\"Ctrl+Shift+S\",\"FutureFlag\":1}]}");
            var s = AppSettings.Load();
            Check(s.Theme == "Light" && s.GetHotkey(CaptureAction.Region) == "Ctrl+Shift+S", "newer settings file loads");
            Check(s.AutoSave && s.JpegQuality == 90, "missing fields get defaults");
            s.JpegQuality = 80;
            s.Save();
            string saved = System.Text.RegularExpressions.Regex.Replace(File.ReadAllText(AppPaths.SettingsFile), @"\s+", "");   // the file is indented
            Check(saved.Contains("FutureFeature") && saved.Contains("\"Level\":3") && saved.Contains("FutureFlag"), "unknown fields from a newer version survive a save");
            Check(saved.Contains("\"SchemaVersion\":9"), "a newer schema number is never lowered");
            Check(AppSettings.Load().JpegQuality == 80, "save then load round-trips");

            File.WriteAllText(AppPaths.SettingsFile, "{ this is not json");
            var bad = AppSettings.Load();
            Check(bad.Theme == "Dark" && File.Exists(AppPaths.SettingsFile + ".unreadable"), "an unreadable file falls back to defaults and is kept as .unreadable");
            File.Delete(AppPaths.SettingsFile);

            var clone = s.Clone(); clone.Theme = "Dark";
            Check(s.Theme == "Light", "Clone is independent");
        }

        // ---------------- hotkeys ----------------

        private static void TestHotkeys()
        {
            Check(HotkeyGesture.TryParse("Ctrl+Shift+PrintScreen", out var g) && g.Ctrl && g.Shift && g.Key == System.Windows.Forms.Keys.PrintScreen, "parses Ctrl+Shift+PrintScreen");
            Check(g.DisplayText == "Ctrl + Shift + PrtScn", "shows it as \"" + g.DisplayText + "\"");
            foreach (var kv in AppSettings.DefaultHotkeys)
                Check(HotkeyGesture.TryParse(kv.Value, out var d) && d.ToString() == kv.Value, "default " + kv.Key + " round-trips as " + kv.Value);
            Check(HotkeyGesture.TryParse("", out var empty) && empty.IsEmpty, "an empty shortcut means none");
            Check(!HotkeyGesture.TryParse("Ctrl+NotAKey", out _), "rejects an unknown key");
            Check(HotkeyGesture.TryParse("win+alt+f9", out var w) && w.Win && w.Alt && w.Key == System.Windows.Forms.Keys.F9, "case-insensitive with Win");
        }

        // ---------------- files ----------------

        private static void TestImageFiles(AppSettings settings)
        {
            var now = new DateTime(2026, 12, 5, 13, 45, 10);
            string p1 = ImageFiles.NextCapturePath(settings, now);
            Check(p1.EndsWith(Path.Combine("2026-12", "NoCap 2026-12-05 13.45.10.png")), "capture path: " + p1.Substring(settings.EffectiveCaptureFolder.Length));
            File.WriteAllText(p1, "x");
            string p2 = ImageFiles.NextCapturePath(settings, now);
            Check(p2.EndsWith("NoCap 2026-12-05 13.45.10 (2).png"), "never overwrites: " + Path.GetFileName(p2));
            File.Delete(p1);

            var img = SampleImage(321, 123);
            foreach (var ext in new[] { "png", "jpg", "bmp" })
            {
                string path = Path.Combine(_dir, "write-test." + ext);
                ImageFiles.Write(img, path, 90);
                var back = BitmapFrame.Create(new Uri(path), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                Check(back.PixelWidth == 321 && back.PixelHeight == 123, ext.ToUpperInvariant() + " writes at exact pixel size");
                Check(!File.Exists(path + ".partial"), ext.ToUpperInvariant() + " leaves no partial file");
                File.Delete(path);
            }
        }

        // ---------------- editor ----------------

        private static void TestEditor(AppSettings settings)
        {
            var image = SampleImage(900, 560);
            var editor = new EditorWindow(image, null, "Self-test", settings, null);
            try
            {
                AddSampleMarkup(editor);
                var flat = editor.RenderFinal();
                Check(flat.PixelWidth == 900 && flat.PixelHeight == 560, "flattened output keeps the capture's exact size");
                int before = editor.Items.Count;
                editor.Undo();
                Check(editor.Items.Count == before - 1, "undo removes the last item");
                editor.Redo();
                Check(editor.Items.Count == before, "redo puts it back");
                var steps = editor.Items.Where(i => i.Kind == Tool.Step).Select(i => i.Number).ToList();
                Check(steps.SequenceEqual(new[] { 1, 2, 3 }), "numbered steps count up: " + string.Join(",", steps));

                // pixelate really hides detail: every pixel in one 10x10 block is the same colour
                var pix = editor.Items.First(i => i.Kind == Tool.Pixelate);
                var px = ReadPixels(flat);
                int bx = (int)Math.Min(pix.A.X, pix.B.X) + 2, by = (int)Math.Min(pix.A.Y, pix.B.Y) + 2;
                Check(px[by * 900 + bx] == px[by * 900 + bx + 1] && px[by * 900 + bx] == px[(by + 1) * 900 + bx], "pixelate replaces detail with solid blocks");

                var arrow = editor.Items.First(i => i.Kind == Tool.Arrow);
                var oldA = arrow.A;
                editor.Crop(new Rect(100, 50, 400, 300));
                Check(editor.CurrentImage.PixelWidth == 400 && editor.CurrentImage.PixelHeight == 300, "crop changes the image to 400 x 300");
                var movedArrow = editor.Items.First(i => i.Kind == Tool.Arrow);
                Check(Math.Abs(movedArrow.A.X - (oldA.X - 100)) < 0.01 && Math.Abs(movedArrow.A.Y - (oldA.Y - 50)) < 0.01, "markup moves with the crop");
                editor.Undo();
                Check(editor.CurrentImage.PixelWidth == 900, "crop can be undone");
            }
            finally { editor.DiscardAndClose(); }
        }

        private static void AddSampleMarkup(EditorWindow editor)
        {
            var red = (Color)ColorConverter.ConvertFromString("#E53935");
            var blue = (Color)ColorConverter.ConvertFromString("#1E88E5");
            editor.AddAnnotation(new Annotation { Kind = Tool.Rectangle, A = new Point(262, 132), B = new Point(578, 236), Colour = red, Stroke = 4, Shadow = true });
            editor.AddAnnotation(new Annotation { Kind = Tool.Arrow, A = new Point(720, 90), B = new Point(590, 160), Colour = red, Stroke = 5 });
            editor.AddAnnotation(new Annotation { Kind = Tool.Text, A = new Point(630, 56), B = new Point(630, 56), Colour = red, Stroke = 4, Text = "New this week" });
            editor.AddAnnotation(new Annotation { Kind = Tool.Highlight, A = new Point(250, 318), B = new Point(870, 346), Colour = (Color)ColorConverter.ConvertFromString("#FDD835"), Stroke = 4 });
            editor.AddAnnotation(new Annotation { Kind = Tool.Step, A = new Point(232, 140), B = new Point(232, 140), Colour = blue, Stroke = 4 });
            editor.AddAnnotation(new Annotation { Kind = Tool.Step, A = new Point(232, 330), B = new Point(232, 330), Colour = blue, Stroke = 4 });
            editor.AddAnnotation(new Annotation { Kind = Tool.Step, A = new Point(232, 404), B = new Point(232, 404), Colour = blue, Stroke = 4 });
            editor.AddAnnotation(new Annotation { Kind = Tool.Pixelate, A = new Point(640, 394), B = new Point(860, 418), Colour = red, Stroke = 4 });
            editor.AddAnnotation(new Annotation { Kind = Tool.Blur, A = new Point(684, 240), B = new Point(862, 312), Colour = red, Stroke = 4 });
            editor.AddAnnotation(new Annotation
            {
                Kind = Tool.Callout, A = new Point(18, 430), B = new Point(192, 500), Tail = new Point(560, 365), Text = "Disk nearly full: clean up first",
                Colour = (Color)ColorConverter.ConvertFromString("#5D4037"), Fill = (Color)ColorConverter.ConvertFromString("#FFF59D"), Stroke = 2, FontPx = 14, Shadow = true,
            });
        }

        private static int[] ReadPixels(BitmapSource src)
        {
            var conv = new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
            var data = new int[conv.PixelWidth * conv.PixelHeight];
            conv.CopyPixels(data, conv.PixelWidth * 4, 0);
            return data;
        }

        /// <summary>A fictional dashboard used as capture content (example.com names, 192.0.2.x documentation addresses).</summary>
        public static BitmapSource SampleImage(int width, int height)
        {
            var dv = new DrawingVisual();
            var typeface = new Typeface("Segoe UI");
            var bold = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
            Brush B(string hex) => new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            FormattedText T(string s, double size, Brush b, Typeface tf = null) =>
                new FormattedText(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, tf ?? typeface, size, b, 1.0);
            double sx = width / 900.0, sy = height / 560.0;
            using (var dc = dv.RenderOpen())
            {
                dc.PushTransform(new ScaleTransform(sx, sy));
                dc.DrawRectangle(B("#F4F6FA"), null, new Rect(0, 0, 900, 560));
                dc.DrawRectangle(B("#1F2A3C"), null, new Rect(0, 0, 900, 40));
                dc.DrawText(T("Fleet status  ·  status.example.com", 14, Brushes.White, bold), new Point(16, 11));
                dc.DrawRectangle(B("#E6EAF1"), null, new Rect(0, 40, 200, 520));
                string[] nav = { "Overview", "Servers", "Alerts", "Reports", "Settings" };
                for (int i = 0; i < nav.Length; i++)
                {
                    if (i == 1) dc.DrawRoundedRectangle(B("#D3DCEB"), null, new Rect(10, 58 + i * 34, 180, 28), 6, 6);
                    dc.DrawText(T(nav[i], 13, B("#2B3A52"), i == 1 ? bold : null), new Point(24, 63 + i * 34));
                }
                string[] cards = { "Online", "Updates due", "Disk alerts" };
                string[] values = { "42", "3", "1" };
                for (int i = 0; i < 3; i++)
                {
                    var r = new Rect(220 + i * 225, 60, 205, 90);
                    dc.DrawRoundedRectangle(Brushes.White, new Pen(B("#D9DFE8"), 1), r, 8, 8);
                    dc.DrawText(T(cards[i], 12, B("#5B6B82")), new Point(r.X + 14, r.Y + 12));
                    dc.DrawText(T(values[i], 30, B(i == 2 ? "#C62828" : "#1F2A3C"), bold), new Point(r.X + 14, r.Y + 34));
                }
                dc.DrawRoundedRectangle(Brushes.White, new Pen(B("#D9DFE8"), 1), new Rect(220, 170, 655, 370), 8, 8);
                dc.DrawText(T("Servers", 15, B("#1F2A3C"), bold), new Point(236, 182));
                string[] head = { "Name", "Address", "Status", "Owner" };
                double[] cols = { 236, 430, 580, 690 };
                for (int c = 0; c < 4; c++) dc.DrawText(T(head[c], 12, B("#5B6B82"), bold), new Point(cols[c], 214));
                var rows = new[]
                {
                    new[] { "web-01.example.com", "192.0.2.10", "Online", "ops@example.com" },
                    new[] { "web-02.example.com", "192.0.2.11", "Online", "ops@example.com" },
                    new[] { "db-01.example.com", "192.0.2.20", "Updating", "data@example.com" },
                    new[] { "files.example.com", "192.0.2.30", "Disk 91%", "it@example.com" },
                    new[] { "print.example.com", "192.0.2.40", "Online", "it@example.com" },
                    new[] { "backup.example.com", "192.0.2.50", "Online", "data@example.com" },
                };
                for (int r = 0; r < rows.Length; r++)
                {
                    double y = 246 + r * 37;
                    dc.DrawLine(new Pen(B("#EDF0F5"), 1), new Point(232, y - 8), new Point(862, y - 8));
                    for (int c = 0; c < 4; c++)
                    {
                        var colour = c == 2 ? (rows[r][2] == "Online" ? "#2E7D32" : rows[r][2] == "Updating" ? "#B26A00" : "#C62828") : "#1F2A3C";
                        dc.DrawText(T(rows[r][c], 13, B(colour)), new Point(cols[c], y));
                    }
                }
                dc.Pop();
            }
            var rtb = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            var bgr = new FormatConvertedBitmap(rtb, PixelFormats.Bgr32, null, 0);
            var wb = new WriteableBitmap(bgr);
            wb.Freeze();
            return wb;
        }

        // ---------------- contrast ----------------

        private static double Luminance(Color c)
        {
            double Ch(byte v) { double s = v / 255.0; return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }
            return 0.2126 * Ch(c.R) + 0.7152 * Ch(c.G) + 0.0722 * Ch(c.B);
        }

        public static double Contrast(string a, string b)
        {
            double la = Luminance((Color)ColorConverter.ConvertFromString(a)), lb = Luminance((Color)ColorConverter.ConvertFromString(b));
            return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
        }

        private static void TestContrast()
        {
            var pairs = new[]
            {
                ("Nc.Text", "Nc.Ground"), ("Nc.Text", "Nc.Panel"), ("Nc.Text", "Nc.Raised"),
                ("Nc.TextMuted", "Nc.Ground"), ("Nc.TextMuted", "Nc.Panel"), ("Nc.TextMuted", "Nc.Raised"),
                ("Nc.AccentText", "Nc.Panel"), ("Nc.AccentText", "Nc.Ground"), ("Nc.AccentText", "Nc.AccentSoft"),
                ("Nc.OnAccent", "Nc.Accent"), ("Nc.OnAccent", "Nc.DangerFill"),
                ("Nc.Success", "Nc.Panel"), ("Nc.Success", "Nc.SuccessSoft"), ("Nc.Danger", "Nc.Panel"), ("Nc.Danger", "Nc.DangerSoft"),
                ("Nc.Warning", "Nc.Panel"), ("Nc.Warning", "Nc.WarningSoft"), ("Nc.Text", "Nc.WarningSoft"),
            };
            foreach (var (name, colours) in new[] { ("dark", ThemeManager.DarkColors), ("light", ThemeManager.LightColors) })
                foreach (var (fg, bg) in pairs)
                {
                    double r = Contrast(colours[fg], colours[bg]);
                    Check(r >= 4.5, $"{name}: {fg} on {bg} contrast {r:0.0}:1");
                }
        }

        // ---------------- parsing ----------------

        private const string SampleNotes = "## What's Changed\n* **Scrolling capture** for long pages by @someone in https://github.com/TechSavage1989/NoCap/pull/12\n* Blur tool keeps text unreadable at any zoom\n* Faster `Save as` on network folders\n* Hotkey recorder warns about Snipping Tool\n* Editor remembers your last colour\n\n**Full Changelog**: https://github.com/TechSavage1989/NoCap/compare/v0.1.0...v0.2.0";

        private static void TestParsing()
        {
            Check(UpdateService.Compare("v0.2.0", "0.1.0") > 0 && UpdateService.Compare("0.1.0", "v0.1.0") == 0 && UpdateService.Compare("0.1.9", "0.1.10") < 0, "version comparison (0.1.9 < 0.1.10)");
            Check(UpdateService.ParseVersion("nightly") == null, "non-version tags are ignored");
            string sums = new string('a', 64) + "  NoCap.exe\n" + new string('B', 64) + " *NoCap-Setup.exe\n" + new string('c', 63) + "  short.exe\n";
            Check(UpdateService.ParseSums(sums, "NoCap.exe") == new string('a', 64), "SHA256SUMS two-space format");
            Check(UpdateService.ParseSums(sums, "NoCap-Setup.exe") == new string('b', 64), "SHA256SUMS binary-marker format, lower-cased");
            Check(UpdateService.ParseSums(sums, "short.exe") == null && UpdateService.ParseSums(sums, "missing.exe") == null, "malformed or missing entries are rejected");

            var notes = UpdateDesign.ParseNotes(SampleNotes + "\n- <img src=x onerror=alert(1)>");
            Check(notes.Count(n => n.Bullet) == 6 && notes.Any(n => n.Heading), "notes: bullets and a heading");
            Check(!notes.Any(n => n.Text.Contains("Full Changelog")) && !notes.Any(n => n.Text.Contains("@someone")), "notes: changelog link and credits trimmed");
            Check(notes.Last().Text == "<img src=x onerror=alert(1)>", "notes: HTML stays literal text (never interpreted)");
            var tb = new System.Windows.Controls.TextBlock();
            UpdateDesign.AddInlines(tb.Inlines, "**bold** and `code` and <b>tag</b>");
            Check(tb.Inlines.Count >= 4 && tb.Inlines.OfType<System.Windows.Documents.Bold>().Count() == 1 && new System.Windows.Documents.TextRange(tb.ContentStart, tb.ContentEnd).Text.Contains("<b>tag</b>"), "notes: only bold and code are formatted");
        }

        // ---------------- update checks ----------------

        private static string ReleaseJson(string tag, string notes, bool withAssets = true, string assetUrl = null, string assetDigest = null, long size = 1234, string owner = "TechSavage1989")
        {
            string esc(string s) => s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n");
            string root = "https://github.com/" + owner + "/NoCap/releases/";
            string assets = withAssets
                ? "[{\"name\":\"NoCap.exe\",\"size\":" + size + ",\"browser_download_url\":\"" + (assetUrl ?? root + "download/" + tag + "/NoCap.exe") + "\"" + (assetDigest != null ? ",\"digest\":\"" + assetDigest + "\"" : "") + "},"
                  + "{\"name\":\"NoCap-Setup.exe\",\"size\":" + size + ",\"browser_download_url\":\"" + root + "download/" + tag + "/NoCap-Setup.exe\"},"
                  + "{\"name\":\"SHA256SUMS\",\"size\":200,\"browser_download_url\":\"" + root + "download/" + tag + "/SHA256SUMS\"}]"
                : "[]";
            return "{\"tag_name\":\"" + tag + "\",\"name\":\"NoCap " + tag + "\",\"html_url\":\"" + root + "tag/" + tag + "\",\"draft\":false,\"prerelease\":false,\"body\":\"" + esc(notes) + "\",\"assets\":" + assets + "}";
        }

        private static Func<HttpRequestMessage, HttpResponseMessage> ReleaseResponder(string tag, string notes, bool ok) => req =>
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(ReleaseJson(tag, notes)) };

        private sealed class FakeHandler : HttpMessageHandler
        {
            public Func<HttpRequestMessage, HttpResponseMessage> Respond;
            public int Calls;
            public readonly List<string> Seen = new List<string>();
            public int DelayMs;     // > 0 answers asynchronously after this long, like a real network
            public FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) { Respond = respond; }
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            {
                if (DelayMs > 0) return Task.Run(async () => { await Task.Delay(DelayMs); return Answer(request); });
                return Task.FromResult(Answer(request));
            }
            private HttpResponseMessage Answer(HttpRequestMessage request)
            {
                Interlocked.Increment(ref Calls);
                lock (Seen) Seen.Add(request.RequestUri + (request.Headers.TryGetValues("If-None-Match", out var v) ? " If-None-Match=" + string.Join(",", v) : ""));
                var r = Respond(request);
                if (r.RequestMessage == null) r.RequestMessage = request;
                return r;
            }
        }

        private static void TestUpdateChecks(AppSettings baseSettings)
        {
            var settings = baseSettings.Clone();
            int step = 0;
            var handler = new FakeHandler(req =>
            {
                step++;
                if (step == 1)
                {
                    var r = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(ReleaseJson("v9.1.0", SampleNotes)) };
                    r.Headers.ETag = new System.Net.Http.Headers.EntityTagHeaderValue("\"abc\"");
                    return r;
                }
                if (step == 2) return new HttpResponseMessage(HttpStatusCode.NotModified);
                var limited = new HttpResponseMessage((HttpStatusCode)429);
                limited.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromMinutes(7));
                return limited;
            });
            using (var svc = new UpdateService(settings, handler))
            {
                Wait(svc.CheckAsync(manual: true));
                var s = svc.State;
                Check(s.Kind == UpdateKind.Available && s.Latest == "9.1.0" && s.SizeBytes == 1234, "a newer release shows as available (" + s.Kind + ")");
                Check(s.ReleaseUrl.StartsWith("https://github.com/TechSavage1989/NoCap/releases/"), "release link stays on NoCap's releases page");

                Thread.Sleep(10);
                Wait(svc.CheckAsync(manual: false));
                Check(handler.Seen.Count == 2 && handler.Seen[1].Contains("If-None-Match=\"abc\""), "second check sends the ETag");
                Check(svc.State.Kind == UpdateKind.Available, "304 Not Modified reuses the cached release");

                Wait(svc.CheckAsync(manual: false));
                var limited = svc.State;
                Check(limited.Kind == UpdateKind.Error && limited.Kind != UpdateKind.UpToDate, "rate limit is reported, never as up to date");
                Check(limited.Latest == "9.1.0", "rate limit keeps the release it already knew about");
                int calls = handler.Calls;
                Wait(svc.CheckAsync(manual: true));
                Check(handler.Calls == calls, "Retry-After is honoured: no request until it expires");

                // single flight: two checks at once make one request
                var single = new FakeHandler(req => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(ReleaseJson("v9.1.0", "")) }) { DelayMs = 300 };
                using (var svc2 = new UpdateService(settings.Clone(), single))
                {
                    var t1 = svc2.CheckAsync(true); var t2 = svc2.CheckAsync(false);
                    Wait(Task.WhenAll(t1, t2));
                    Check(single.Calls == 1, "two checks at once make one request");
                }
            }

            var failing = new FakeHandler(req => throw new HttpRequestException("network down"));
            using (var svc = new UpdateService(settings.Clone(), failing))
            {
                Wait(svc.CheckAsync(manual: true));
                Check(svc.State.Kind == UpdateKind.Error && svc.State.Offline, "a failed check says it couldn't reach GitHub, not up to date");
            }

            var same = new FakeHandler(req => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(ReleaseJson("v" + AppPaths.CurrentVersionText, "")) });
            using (var svc = new UpdateService(settings.Clone(), same))
            {
                Wait(svc.CheckAsync(manual: true));
                Check(svc.State.Kind == UpdateKind.UpToDate && !svc.State.HasNewer, "the same version is up to date (no arrow)");
            }

            var none = new FakeHandler(req => new HttpResponseMessage(HttpStatusCode.NotFound));
            using (var svc = new UpdateService(settings.Clone(), none))
            {
                Wait(svc.CheckAsync(manual: true));
                Check(svc.State.Kind == UpdateKind.UpToDate, "no release published yet counts as up to date");
            }

            var noAsset = new FakeHandler(req => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(ReleaseJson("v9.2.0", "", withAssets: false)) });
            using (var svc = new UpdateService(settings.Clone(), noAsset))
            {
                Wait(svc.CheckAsync(manual: true));
                Check(svc.State.Kind == UpdateKind.Error && svc.State.Message.Contains("isn't ready"), "a release without the download waits instead of offering it");
            }

            TestRepositoryMove(settings);

            using (var svc = new UpdateService(settings.Clone(), new FakeHandler(ReleaseResponder("v9.1.0", "", true))))
            {
                Wait(svc.CheckAsync(true));
                svc.Postpone("9.1.0");
                Check(svc.IsPostponed("9.1.0") && !svc.IsPostponed("9.2.0"), "Later postpones only that version");
            }
        }

        // The repository moves from TechSavage1989 to the TechSavageWorks organization. GitHub then answers the old
        // API address from /repositories/<id>/... and lists links under the new owner; both owners must keep working.
        private static void TestRepositoryMove(AppSettings settings)
        {
            const string oldDl = "https://github.com/TechSavage1989/NoCap/releases/download/v9.1.0/";
            const string newDl = "https://github.com/TechSavageWorks/NoCap/releases/download/v9.1.0/";
            Check(UpdateService.IsOwnAssetUrl(oldDl + "NoCap.exe", "NoCap.exe"), "move: an asset under TechSavage1989 is accepted");
            Check(UpdateService.IsOwnAssetUrl(newDl + "NoCap.exe", "NoCap.exe"), "move: an asset under TechSavageWorks is accepted");
            Check(!UpdateService.IsOwnAssetUrl("https://github.com/evil/NoCap/releases/download/v9.1.0/NoCap.exe", "NoCap.exe"), "move: an asset under another owner is refused");
            Check(!UpdateService.IsOwnAssetUrl("https://github.com/TechSavageWorks/Other/releases/download/v9.1.0/NoCap.exe", "NoCap.exe"), "move: another repository is refused");
            Check(!UpdateService.IsOwnAssetUrl("http://github.com/TechSavageWorks/NoCap/releases/download/v9.1.0/NoCap.exe", "NoCap.exe"), "move: plain http is refused");
            Check(!UpdateService.IsOwnAssetUrl(newDl + "NoCap-Setup.exe", "NoCap.exe"), "move: a link to a different file is refused");
            Check(UpdateService.SafeReleaseUrl("https://github.com/TechSavage1989/NoCap/releases/tag/v9.1.0") == "https://github.com/TechSavage1989/NoCap/releases/tag/v9.1.0", "move: an old-owner release link is kept");
            Check(UpdateService.SafeReleaseUrl("https://github.com/TechSavageWorks/NoCap/releases/tag/v9.1.0") == "https://github.com/TechSavageWorks/NoCap/releases/tag/v9.1.0", "move: a TechSavageWorks release link is kept");
            Check(UpdateService.SafeReleaseUrl("https://github.com/evil/NoCap/releases/tag/v9.1.0") == UpdateService.ReleasesPage, "move: another owner's release link falls back to NoCap's releases page");
            Check(UpdateService.ApiUrl == "https://api.github.com/repos/TechSavage1989/NoCap/releases/latest", "move: the feed stays on the old address until the move (GitHub redirects it)");

            // after the move: the API answer comes from /repositories/<id>/ and every link names TechSavageWorks
            var moved = new FakeHandler(req =>
            {
                var r = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(ReleaseJson("v9.1.0", "", owner: "TechSavageWorks")) };
                r.RequestMessage = new HttpRequestMessage(HttpMethod.Get, "https://api.github.com/repositories/1234567890/releases/latest");
                return r;
            });
            using (var svc = new UpdateService(settings.Clone(), moved))
            {
                Wait(svc.CheckAsync(manual: true));
                var s = svc.State;
                Check(s.Kind == UpdateKind.Available && s.Latest == "9.1.0", "move: a release served from /repositories/<id> under TechSavageWorks is offered (" + s.Kind + " " + s.Message + ")");
                Check(s.ReleaseUrl == "https://github.com/TechSavageWorks/NoCap/releases/tag/v9.1.0", "move: the release link under TechSavageWorks is kept");
            }
        }

        // ---------------- downloads ----------------

        private static void TestDownloads(AppSettings baseSettings)
        {
            var settings = baseSettings.Clone();
            byte[] exe = File.ReadAllBytes(AppPaths.ExecutablePath);
            string realHash = Hash(exe);

            // 1. checksum mismatch: deleted, error, nothing left behind
            var tampered = DownloadHandler("v9.1.0", exe, new string('0', 64));
            using (var svc = new UpdateService(settings, tampered))
            {
                Wait(svc.CheckAsync(true));
                Wait(svc.DownloadAsync());
                var s = svc.State;
                Check(s.Kind == UpdateKind.Error && s.FailedPhase == UpdatePhase.Download && s.Message.Contains("SHA-256"), "a wrong checksum is refused: " + s.Message);
                Check(!Directory.Exists(AppPaths.UpdateDirectory) || !Directory.EnumerateFiles(AppPaths.UpdateDirectory, "*", SearchOption.AllDirectories).Any(), "nothing is left in the update folder");
            }

            // 2. redirect to an unexpected host
            var redirected = DownloadHandler("v9.1.0", exe, realHash, redirectTo: "https://downloads.example.com/NoCap.exe");
            using (var svc = new UpdateService(settings, redirected))
            {
                Wait(svc.CheckAsync(true));
                Wait(svc.DownloadAsync());
                Check(svc.State.Kind == UpdateKind.Error && svc.State.Message.Contains("unexpected address"), "a download from another host is refused: " + svc.State.Message);
            }

            // 3. release asset pointing somewhere else
            var foreign = new FakeHandler(req => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(ReleaseJson("v9.1.0", "", assetUrl: "https://example.com/NoCap.exe", size: exe.Length)) });
            using (var svc = new UpdateService(settings, foreign))
            {
                Wait(svc.CheckAsync(true));
                Wait(svc.DownloadAsync());
                Check(svc.State.Kind == UpdateKind.Error && svc.State.Message.Contains("unexpected address"), "an asset link outside NoCap's releases is refused: " + svc.State.Message);
            }

            // 3b. after the repository move: TechSavageWorks links download, another owner's are refused
            var moved = DownloadHandler("v9.1.0", exe, realHash, owner: "TechSavageWorks");
            using (var svc = new UpdateService(settings, moved))
            {
                Wait(svc.CheckAsync(true));
                Wait(svc.DownloadAsync());
                Check(svc.State.Kind == UpdateKind.Error && svc.State.Message.Contains("not 9.1.0"), "move: a TechSavageWorks download passes the address, hash, PE and product checks: " + svc.State.Message);
            }
            var evil = DownloadHandler("v9.1.0", exe, realHash, owner: "evil");
            using (var svc = new UpdateService(settings, evil))
            {
                Wait(svc.CheckAsync(true));
                Wait(svc.DownloadAsync());
                Check(svc.State.Kind == UpdateKind.Error && svc.State.Message.Contains("unexpected address"), "move: a download listed under another owner is refused: " + svc.State.Message);
            }

            // 4. correct checksum: progress reported, then the version check catches a wrong build
            var good = DownloadHandler("v9.1.0", exe, realHash);
            using (var svc = new UpdateService(settings, good))
            {
                var kinds = new List<UpdateKind>();
                svc.StateChanged += () => kinds.Add(svc.State.Kind);
                Wait(svc.CheckAsync(true));
                Wait(svc.DownloadAsync());
                Check(kinds.Contains(UpdateKind.Downloading) && kinds.Contains(UpdateKind.Verifying), "download reports progress then verifies");
                Check(svc.State.Kind == UpdateKind.Error && svc.State.Message.Contains("not 9.1.0"), "hash, PE and product checks pass, and a build with the wrong version is refused: " + svc.State.Message);
            }

            // 5. the verification steps one by one
            string copy = Path.Combine(_dir, "verify-copy.exe");
            File.WriteAllBytes(copy, exe);
            var asset = new GitHubAsset { Name = "NoCap.exe", Size = exe.Length };
            Throws(() => UpdateService.Verify(copy, new string('1', 64), realHash, asset, AppPaths.CurrentVersionText), "SHA-256", "hash mismatch is refused");
            string notExe = Path.Combine(_dir, "not-an.exe");
            File.WriteAllBytes(notExe, Encoding.ASCII.GetBytes(new string('x', 4096)));
            Throws(() => UpdateService.CheckPe(notExe), "Windows program", "a file that isn't a Windows program is refused");
            bool selfSigned = Native.VerifyAuthenticode(AppPaths.ExecutablePath) == 0;
            if (selfSigned)
            {
                try { UpdateService.Verify(copy, realHash, realHash, asset, AppPaths.CurrentVersionText); Check(true, "a signed build from the same publisher passes every check (" + UpdateService.SignerName(copy) + ")"); }
                catch (Exception ex) { Fail("signed build should pass: " + ex.Message); }
                // one changed byte breaks the signature
                var bad = (byte[])exe.Clone(); bad[bad.Length / 2] ^= 0x55;
                string badPath = Path.Combine(_dir, "tampered.exe");
                File.WriteAllBytes(badPath, bad);
                Throws(() => UpdateService.VerifySignature(badPath), "signed", "a tampered signed build is refused");
            }
            else
            {
                Throws(() => UpdateService.Verify(copy, realHash, realHash, asset, AppPaths.CurrentVersionText), "signed", "an unsigned build is refused (this copy is an unsigned test build)");
            }
        }

        private static string Hash(byte[] data)
        {
            using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "").ToLowerInvariant();
        }

        private static FakeHandler DownloadHandler(string tag, byte[] exe, string sumsHash, string redirectTo = null, string owner = "TechSavage1989") => new FakeHandler(req =>
        {
            string url = req.RequestUri.ToString();
            if (url.Contains("api.github.com")) return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(ReleaseJson(tag, SampleNotes, size: exe.Length, owner: owner)) };
            if (url.EndsWith("/SHA256SUMS")) return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(sumsHash + "  NoCap.exe\n" + sumsHash + "  NoCap-Setup.exe\n") };
            var r = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(exe) };
            // GitHub redirects downloads to its asset host; the final address is what gets checked
            r.RequestMessage = new HttpRequestMessage(HttpMethod.Get, redirectTo ?? "https://release-assets.githubusercontent.com/github-production-release-asset/1/NoCap.exe");
            return r;
        });

        // ---------------- portable swap ----------------

        private static void TestPortableSwap()
        {
            string root = Path.Combine(_dir, "swap");
            try { if (Directory.Exists(root)) Directory.Delete(root, true); } catch { }
            string appDir = Path.Combine(root, "app"), newDir = Path.Combine(root, "download"), profile = Path.Combine(root, "profile");
            Directory.CreateDirectory(appDir); Directory.CreateDirectory(newDir);
            string target = Path.Combine(appDir, "NoCap.exe"), fresh = Path.Combine(newDir, "NoCap.exe");
            byte[] oldBytes = File.ReadAllBytes(AppPaths.ExecutablePath);
            // the "new version" is the same program with 16 extra bytes, so the swap can be told apart
            byte[] newBytes = oldBytes.Concat(Encoding.ASCII.GetBytes("NOCAP-SELFTEST16")).ToArray();
            File.WriteAllBytes(target, oldBytes);
            File.WriteAllBytes(fresh, newBytes);
            string oldHash = Hash(oldBytes), newHash = Hash(newBytes);

            int code = RunHelper(fresh, target, profile, failStart: false);
            Check(code == 0, "update helper finished (exit " + code + ")");
            Check(Hash(File.ReadAllBytes(target)) == newHash, "NoCap.exe now holds the new version");
            string backup = Path.Combine(profile, "local", "backup", "NoCap.exe");
            Check(File.Exists(backup) && Hash(File.ReadAllBytes(backup)) == oldHash, "one rollback copy of the old version is kept");
            Check(!File.Exists(Path.Combine(appDir, ".NoCap.update.tmp")), "no staging file left beside NoCap.exe");
            Check(ReadLog(profile).Contains("reported healthy"), "the new version started and reported healthy");
            Check(Directory.GetFiles(appDir).Length == 1, "the app folder holds only NoCap.exe");

            // a new version that dies on startup is rolled back
            File.WriteAllBytes(target, oldBytes);
            code = RunHelper(fresh, target, profile, failStart: true);
            Check(code == 2, "helper reports the failed start (exit " + code + ")");
            Check(Hash(File.ReadAllBytes(target)) == oldHash, "the previous version is put back");
            Check(File.Exists(Path.Combine(profile, "local", "update-failed.txt")), "the restored copy starts and is told what went wrong");
        }

        private static int RunHelper(string helper, string target, string profile, bool failStart)
        {
            var psi = new ProcessStartInfo(helper, "--apply-update \"" + target + "\" none 0.0.1") { UseShellExecute = false };
            psi.EnvironmentVariables["NOCAP_PROFILE_DIR"] = profile;
            psi.EnvironmentVariables["NOCAP_SELFTEST_EXIT_AFTER_HEALTHY"] = "1";
            if (failStart) psi.EnvironmentVariables["NOCAP_SELFTEST_FAIL_START"] = "1";
            using (var p = Process.Start(psi))
            {
                if (!p.WaitForExit(120000)) { try { p.Kill(); } catch { } return -1; }
                Thread.Sleep(1500); // let the relaunched copy finish exiting
                return p.ExitCode;
            }
        }

        private static string ReadLog(string profile)
        {
            string path = Path.Combine(profile, "local", "logs", "nocap.log");
            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var r = new StreamReader(fs)) return r.ReadToEnd();
            }
            catch { return ""; }
        }

        // ---------------- windows and screenshots ----------------

        private static void TestWindows(NoCapApp app, AppSettings settings, UpdateService updates)
        {
            string images = Path.Combine(_dir, "images");
            Directory.CreateDirectory(images);
            Wait(updates.CheckAsync(manual: true)); // example release 0.2.0 for the update screenshots
            Check(updates.State.Kind == UpdateKind.Available, "example update state for screenshots");

            foreach (var theme in new[] { ThemeManager.Dark, ThemeManager.Light })
            {
                ThemeManager.Apply(theme);
                var sw = new SettingsWindow(app) { Width = 960, Height = 700, WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, ShowActivated = false };
                sw.Show();
                foreach (var page in new[] { "general", "capture", "hotkeys", "updates", "about" })
                {
                    sw.Navigate(page);
                    Pump();
                    var shot = Render(sw);
                    Check(shot.PixelWidth > 400, theme + " settings page '" + page + "' renders");
                    if (theme == ThemeManager.Light && page == "general") Save(shot, Path.Combine(images, "settings-general.png"));
                    if (theme == ThemeManager.Dark && page == "updates") Save(shot, Path.Combine(images, "settings-updates.png"));
                    if (theme == ThemeManager.Dark && page == "hotkeys") Save(shot, Path.Combine(images, "settings-hotkeys.png"));
                }
                sw.Width = 600; Pump(); sw.Navigate("general"); Pump();
                Check(Render(sw).PixelWidth > 300, theme + " narrow layout renders (navigation on top)");
                sw.Close();

                var notice = new UpdateNotice(app) { Left = -20000, Top = 0, ShowActivated = false };
                notice.Show(); Pump(); notice.Left = -20000; Pump();
                var n = Render(notice);
                Check(n.PixelHeight > 100, theme + " update notice renders");
                if (theme == ThemeManager.Dark) Save(n, Path.Combine(images, "update-notice.png"));
                notice.Close();
            }

            ThemeManager.Apply(ThemeManager.Dark);
            var editor = new EditorWindow(SampleImage(900, 560), Path.Combine(settings.EffectiveCaptureFolder, "2026-12", "NoCap 2026-12-05 13.45.10.png"), "Fleet status", settings, null)
            {
                WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, ShowActivated = false, Width = 1100, Height = 720,
            };
            AddSampleMarkup(editor);
            editor.Show(); Pump();
            var hero = Render(editor);
            Check(hero.PixelWidth >= 1000, "editor window renders with markup");
            Save(hero, Path.Combine(images, "hero.png"));
            editor.DiscardAndClose();

            foreach (var f in Directory.GetFiles(images, "*.png"))
                Check(new FileInfo(f).Length < 400 * 1024, Path.GetFileName(f) + " is under 400 KB (" + new FileInfo(f).Length / 1024 + " KB)");
        }

        /// <summary>Renders a window's client area (its background plus content) at 1:1.</summary>
        private static BitmapSource Render(Window w)
        {
            w.UpdateLayout();
            var content = (FrameworkElement)w.Content;
            int width = (int)Math.Ceiling(content.ActualWidth), height = (int)Math.Ceiling(content.ActualHeight);
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                if (w.Background != null && !(w.Background is SolidColorBrush sc && sc.Color.A == 0)) dc.DrawRectangle(w.Background, null, new Rect(0, 0, width, height));
                dc.DrawRectangle(new VisualBrush(content), null, new Rect(0, 0, width, height));
            }
            var rtb = new RenderTargetBitmap(Math.Max(1, width), Math.Max(1, height), 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            rtb.Freeze();
            return rtb;
        }

        private static void Save(BitmapSource image, string path)
        {
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(image));
            using (var fs = File.Create(path)) enc.Save(fs);
        }
    }
}
