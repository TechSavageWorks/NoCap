using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NoCap.Capture;
using NoCap.Editor;
using NoCap.Library;
using NoCap.Text;
using NoCap.Themes;
using NoCap.Ui;

namespace NoCap
{
    internal static partial class SelfTest
    {
        static partial void TestLibrary(AppSettings settings)
        {
            string work = WorkDir("library");
            var before = SampleImage(240, 120);
            var after = SampleImage(180, 180);
            var horizontal = CaptureComparison.Compose(before, after, false, out var labels);
            var stacked = CaptureComparison.Compose(before, after, true, out var stackLabels);
            Check(horizontal.PixelWidth == 372 && horizontal.PixelHeight == 158
                && labels[0].Text == "Before" && labels[1].Text == "After" && labels[1].A.X > labels[0].A.X,
                "Library comparison aligns images side by side with editable labels");
            Check(stacked.PixelWidth == 180 && stacked.PixelHeight == 358 && stackLabels[1].A.Y > stackLabels[0].A.Y,
                "Library comparison stacks images at a matched width");
            TestLibrarySettings();
            TestRedactionPatterns();
            TestRedactionRects();
            TestIndexStore(work);
            TestRescan(work);
            var query = TestQueries(work);
            TestRename(query.Item1, query.Item2);
            TestThumbnails(work);
            TestRecycleBin(work);
            TestCaptureHooks(settings);
            TestFontEstimation();
            TestGrabTextWindow(settings);
            TestLibraryWindow(settings, query.Item1, query.Item2, work);
            TestCaptureTileDeletion(settings, work);
            TestDeviceAddress();
            const string sampleText = "Device details\r\n02:ab:95:7f:b7:03 \u2713";
            var copy = ClipboardHelper.TrySetTextAsync(sampleText);
            Wait(copy);
            Check(copy.Result && Clipboard.GetText() == sampleText, "Unicode text survives clipboard worker shutdown");
            TestOcr();
        }

        private static void TestLibrarySettings()
        {
            var d = new AppSettings();
            Check(d.GrabTextKeepLineBreaks && d.LibraryReadText && d.LibraryTileSize == 180 && d.LibrarySort == "Newest" && d.LibraryGroup == "None" && d.OcrLanguage == "", "library defaults: line breaks kept, text read while open, medium tiles, newest first");
            d.OcrLanguage = "en-US"; d.LibraryTileSize = 240; d.LibraryGroup = "FileType";
            var c = d.Clone();
            Check(c.OcrLanguage == "en-US" && c.LibraryTileSize == 240 && c.LibraryGroup == "FileType", "library settings and Group by survive Clone (serialised)");
            Check(AppSettings.FromJson("{\"LibrarySort\":\"Largest\"}").LibraryGroup == "None", "older library settings default to no grouping");
            Check(d.GetHotkey(CaptureAction.OpenLibrary) == "" && d.GetHotkey(CaptureAction.GrabText) == "", "library and grab text have no default hotkey");
            var app = (NoCapApp)Application.Current;
            Check(app.ActionHandlers.ContainsKey(CaptureAction.OpenLibrary), "Open library action is registered");
            Check(app.ActionHandlers.ContainsKey(CaptureAction.GrabText) == TextRecognizer.IsAvailable, "Grab text is registered only where text recognition works (" + (TextRecognizer.IsAvailable ? "available" : TextRecognizer.UnavailableReason) + ")");
            Check((EditorExtensions.GrabText != null) == TextRecognizer.IsAvailable && (EditorExtensions.SmartRedact != null) == TextRecognizer.IsAvailable, "editor GrabText and SmartRedact hooks follow availability");
            Check(HotkeyManager.Describe(CaptureAction.OpenLibrary) == "Open the library", "Open library has a hotkey description");
        }

        // ---------------- smart redact patterns ----------------

        private static void TestRedactionPatterns()
        {
            var positives = new (string Text, SensitiveKind Kind)[]
            {
                ("test@example.com", SensitiveKind.Email), ("192.0.2.10", SensitiveKind.IPv4), ("10.1.1.1/24", SensitiveKind.IPv4), ("IP: 192.168.1.20,", SensitiveKind.IPv4),
                ("2001:db8::1", SensitiveKind.IPv6), ("fe80::1ff:fe23:4567:890a", SensitiveKind.IPv6),
                ("00:1A:2B:3C:4D:5E", SensitiveKind.MacAddress), ("00-1a-2b-3c-4d-5e", SensitiveKind.MacAddress), ("001a.2b3c.4d5e", SensitiveKind.MacAddress),
                ("https://x.example/cb?token=abc123", SensitiveKind.UrlWithToken), ("https://h.example/a?sig=Zm9vYmFy", SensitiveKind.UrlWithToken), ("https://user:pw@host.example/x", SensitiveKind.UrlWithToken),
                ("+1 (555) 010-0199", SensitiveKind.Phone), ("555-010-0199", SensitiveKind.Phone), ("+44 20 7946 0958", SensitiveKind.Phone),
                ("4111 1111 1111 1111", SensitiveKind.CardNumber), ("4111111111111111", SensitiveKind.CardNumber),
                ("3f2504e0-4f89-11d3-9a0c-0305e82c3301", SensitiveKind.Guid), ("ABCD1-EF2GH-3IJK4-LM5NO-P6QRS", SensitiveKind.ProductKey),
                ("5CG1234XYZ", SensitiveKind.KeyLike), ("C02XK1ZTJGH5", SensitiveKind.KeyLike), ("ghp_aB3dE5fG7hJ9kL1mN3pQ5rS7tU9vW1xY3z", SensitiveKind.KeyLike),
                ("AKIAIOSFODNN7EXAMPLE", SensitiveKind.KeyLike), ("e3b0c44298fc1c149afbfc8996fb92427ae41e4649b934ca495991b7852b855", SensitiveKind.KeyLike),
            };
            int hits = 0;
            foreach (var p in positives)
            {
                var m = SmartRedactor.FindMatches(p.Text);
                bool ok = m.Any(x => x.Kind == p.Kind);
                if (ok) hits++; else Fail("smart redact finds " + p.Kind + " in \"" + p.Text + "\" (got " + string.Join(", ", m) + ")");
            }
            Check(hits == positives.Length, "smart redact: " + hits + " of " + positives.Length + " sensitive samples found with the right kind");

            var negatives = new[]
            {
                "1.2.3", "v2.4.1", "10.0.19041.1", "Version 1.2.3.4", "v1.2.3.4", "build 22621.2715", "12:30:45", "10:30 AM", "2026-12-05", "NoCap 2026-12-05 13.45.10",
                "NoCap", "Windows11", "x86_64", "HelloWorld", "SomeVeryLongCamelCaseIdentifierName", "MicrosoftWindows10Enterprise", "999.999.999.999", "ISO-8601", "SHA256",
                "std::vector", "a::b", "$1,234.56", "Total: 1,234,567", "https://example.com/docs/page", "4111 1111 1111 1112", "port 8080", "utf8mb4_unicode_ci", "Order 12345678",
                "The quick brown fox", "Copyright 2026",
            };
            var fps = negatives.Where(SmartRedactor.IsSensitive).ToList();
            Check(fps.Count == 0, "smart redact ignores " + negatives.Length + " look-alikes (versions, times, dates, words)" + (fps.Count > 0 ? ": false positives " + string.Join(" | ", fps) : ""));

            var line = SmartRedactor.FindMatches("Reach admin@corp.example from 10.0.0.5 (MAC 00:1A:2B:3C:4D:5E) version 1.2.3.4");
            Check(line.Select(x => x.Kind).SequenceEqual(new[] { SensitiveKind.Email, SensitiveKind.IPv4, SensitiveKind.MacAddress }) && line[1].Value == "10.0.0.5",
                "one line: email, IP and MAC found in order, version skipped (" + string.Join(", ", line) + ")");

            Check(SmartRedactor.Luhn("79927398713") && !SmartRedactor.Luhn("79927398710") && SmartRedactor.Luhn("4111111111111111") && !SmartRedactor.Luhn("4111111111111112") && !SmartRedactor.Luhn("12a4"),
                "Luhn checksum accepts valid and rejects invalid numbers");
        }

        private static void TestRedactionRects()
        {
            var r = new OcrResult();
            var l1 = new OcrLine { Text = "NoCap 192.0.2.10 test@example.com" };
            l1.Words.Add(new OcrWord("NoCap", new Rect(10, 10, 80, 20)));
            l1.Words.Add(new OcrWord("192.0.2.10", new Rect(100, 10, 120, 20)));
            l1.Words.Add(new OcrWord("test@example.com", new Rect(230, 10, 200, 20)));
            r.Lines.Add(l1);
            var l2 = new OcrLine { Text = "Call +1 (555) 010-0199 now" };
            foreach (var (t, x) in new[] { ("Call", 10.0), ("+1", 60.0), ("(555)", 90.0), ("010-0199", 150.0), ("now", 260.0) }) l2.Words.Add(new OcrWord(t, new Rect(x, 50, 40, 20)));
            r.Lines.Add(l2);
            var rects = SmartRedactor.FindRects(r, 3, 300, 100);
            var expected = new[] { new Rect(97, 7, 126, 26), new Rect(227, 7, 73, 26), new Rect(57, 47, 136, 26) };
            Check(rects.Count == 3 && expected.All(e => rects.Any(x => Close(x, e))),
                "redact rectangles: padded word boxes, a phone number split over three words becomes one box, clamped to the image (" + string.Join("; ", rects) + ")");
            var merged = SmartRedactor.FindRects(new OcrResult { Lines = { new OcrLine { Words = { new OcrWord("10.0.0.1", new Rect(0, 0, 50, 10)), new OcrWord("10.0.0.2", new Rect(52, 0, 50, 10)) } } } }, 3);
            Check(merged.Count == 1 && Close(merged[0], new Rect(-3, -3, 108, 16)), "touching boxes merge into one");

            Check(TextRecognizer.ChooseScale(144, 110, 2600) == 3 && TextRecognizer.ChooseScale(400, 110, 1000) == 2,
                "OCR: small selections are enlarged up to 3x within the engine limit");
            Check(Math.Abs(TextRecognizer.ChooseScale(800, 600, 2600) - 2) < 1e-9 && Math.Abs(TextRecognizer.ChooseScale(5200, 1000, 2600) - 0.5) < 1e-9 && Math.Abs(TextRecognizer.ChooseScale(2000, 100, 2600) - 1) < 1e-9,
                "OCR scale: small captures enlarged 2x, huge ones shrunk to the engine's limit");
        }

        private static string ImagesDir() { string d = Path.Combine(_dir, "images"); Directory.CreateDirectory(d); return d; }

        private static bool Close(Rect a, Rect b) => Math.Abs(a.X - b.X) < 0.01 && Math.Abs(a.Y - b.Y) < 0.01 && Math.Abs(a.Width - b.Width) < 0.01 && Math.Abs(a.Height - b.Height) < 0.01;

        // ---------------- index store ----------------

        private static void TestIndexStore(string work)
        {
            string root = Path.Combine(work, "store-root");
            string dir = Path.Combine(work, "store");
            Directory.CreateDirectory(root);
            for (int i = 0; i < 3; i++) Save(SampleImage(40 + i, 30), Path.Combine(root, "s" + i + ".png"));

            var store = new LibraryStore(dir);
            var index = new LibraryIndex(store);
            Check(index.Count == 0 && store.LastRecovery == "", "a new library starts empty without recovery");
            index.Rescan(root);
            var s0 = index.Find(Path.Combine(root, "s0.png"));
            index.AddTag(s0, "  Network   gear ");
            index.AddTag(s0, "network GEAR");          // same tag, other case: ignored
            index.SetFavourite(s0, true);
            index.SetText(s0, "line one\r\nüñíçødé");
            index.Flush();
            Check(File.Exists(store.IndexFile) && !File.Exists(store.TempFile), "index written atomically (no temporary file left)");

            var again = new LibraryIndex(new LibraryStore(dir));
            var b0 = again.Find(Path.Combine(root, "s0.png"));
            Check(again.Count == 3 && b0 != null && b0.TagList.SequenceEqual(new[] { "Network gear" }) && b0.Favourite && b0.OcrText == "line one\r\nüñíçødé" && b0.OcrDone,
                "index round trip keeps items, tags (normalised, no duplicates), favourite and Unicode text");

            // a crash mid-write leaves a stale temporary file: it is ignored and the next save replaces it
            File.WriteAllText(store.TempFile, "{ half written");
            var afterCrash = new LibraryIndex(new LibraryStore(dir));
            afterCrash.AddTag(afterCrash.Find(Path.Combine(root, "s1.png")), "second");
            afterCrash.Flush();
            Check(afterCrash.Store.LastRecovery == "" && !File.Exists(store.TempFile) && File.Exists(store.BackupFile), "stale temp file ignored; the next save replaces it and keeps a .bak");

            // corrupted index: recovered from the backup
            File.WriteAllText(store.IndexFile, "{\"Version\":1,\"Items\":[{\"Path\":");
            var recovered = new LibraryIndex(new LibraryStore(dir));
            Check(recovered.Store.LastRecovery == "backup" && recovered.Count == 3 && recovered.Find(Path.Combine(root, "s0.png"))?.Favourite == true && File.Exists(store.IndexFile + ".corrupt"),
                "a corrupted index is set aside (.corrupt) and the backup is used");

            // both unreadable: start empty, a rescan fills it again
            File.WriteAllText(store.IndexFile, "garbage");
            File.WriteAllText(store.BackupFile, "garbage too");
            var empty = new LibraryIndex(new LibraryStore(dir));
            Check(empty.Store.LastRecovery == "empty" && empty.Count == 0, "with index and backup unreadable the library starts empty instead of failing");
            var refilled = empty.Rescan(root);
            empty.Flush();
            Check(refilled.Added.Count == 3 && new LibraryIndex(new LibraryStore(dir)).Count == 3, "a rescan rebuilds it and it saves cleanly again");
        }

        // ---------------- rescan ----------------

        private static void TestRescan(string work)
        {
            string root = Path.Combine(work, "rescan");
            if (Directory.Exists(root)) Directory.Delete(root, true);
            string month = Path.Combine(root, "2026-12");
            Directory.CreateDirectory(month);
            string a = Path.Combine(month, "a.png"), b = Path.Combine(month, "b.png"), c = Path.Combine(root, "c.mp4"), d = Path.Combine(month, "d.gif");
            Save(SampleImage(64, 40), a);
            Save(SampleImage(64, 40), b);
            File.WriteAllBytes(c, new byte[] { 0, 0, 0, 24, 0x66, 0x74, 0x79, 0x70 });
            File.WriteAllText(Path.Combine(root, "notes.txt"), "not a capture");
            File.WriteAllText(Path.Combine(month, "e.png.partial"), "half");
            var index = new LibraryIndex(new LibraryStore(Path.Combine(work, "rescan-store")));

            var r1 = index.Rescan(root);
            Check(Names(r1.Added).SequenceEqual(new[] { "a.png", "b.png", "c.mp4" }) && r1.Removed.Count == 0 && r1.Changed.Count == 0,
                "first rescan adds exactly the captures (ignores .txt and .partial): " + string.Join(", ", Names(r1.Added)));
            index.AddTag(index.Find(a), "keep me");
            var r2 = index.Rescan(root);
            Check(!r2.Any, "a rescan with nothing changed reports nothing");

            WriteGif(d);
            File.Delete(b);
            Save(SampleImage(80, 50), a);
            File.SetLastWriteTimeUtc(a, DateTime.UtcNow.AddMinutes(5));
            var r3 = index.Rescan(root);
            Check(Names(r3.Added).SequenceEqual(new[] { "d.gif" }) && Names(r3.Removed).SequenceEqual(new[] { "b.png" }) && Names(r3.Changed).SequenceEqual(new[] { "a.png" }),
                "rescan detects added, removed and changed files exactly (" + r3 + ")");
            var ai = index.Find(a);
            Check(ai.TagList.Contains("keep me") && ai.Size == new FileInfo(a).Length && !ai.OcrDone, "a changed file keeps its tags; size updated, text to be read again");
            Check(index.Find(c).Kind == LibraryKind.Video && index.Find(d).Kind == LibraryKind.Gif && ai.Kind == LibraryKind.Image, "file kinds: image, video, GIF");

            // a capture saved outside the folder (editor Save as) stays while it exists
            string outside = Path.Combine(work, "elsewhere", "saved.png");
            Directory.CreateDirectory(Path.GetDirectoryName(outside));
            Save(SampleImage(30, 30), outside);
            var ext = index.Record(outside, new CaptureInfo { AppName = "Notepad" }, root);
            Check(ext != null && ext.External && !index.Rescan(root).Removed.Any(), "a file saved outside the captures folder is kept by a rescan");
            File.Delete(outside);
            Check(Names(index.Rescan(root).Removed).SequenceEqual(new[] { "saved.png" }), "and forgotten once it's deleted");
        }

        private static List<string> Names(IEnumerable<string> paths) => paths.Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToList();

        private static void WriteGif(string path)
        {
            var enc = new GifBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(SampleImage(48, 32)));
            using (var fs = File.Create(path)) enc.Save(fs);
        }

        // ---------------- queries ----------------

        private static Tuple<LibraryIndex, string> TestQueries(string work)
        {
            string root = Path.Combine(work, "query");
            if (Directory.Exists(root)) Directory.Delete(root, true);
            Directory.CreateDirectory(root);
            var now = new DateTime(2026, 12, 9, 15, 0, 0); // a Wednesday
            var index = new LibraryIndex(new LibraryStore(Path.Combine(work, "query-store")));
            LibraryItem Add(string name, string app, string title, string url, DateTime time)
            {
                string p = Path.Combine(root, name);
                if (name.EndsWith(".png")) Save(SampleImage(120 + name.Length, 80), p);
                else if (name.EndsWith(".gif")) WriteGif(p);
                else File.WriteAllBytes(p, new byte[] { 1, 2, 3, (byte)name.Length });
                return index.Record(p, new CaptureInfo { AppName = app, WindowTitle = title, Url = url, Time = time }, root);
            }
            var shot1 = Add("shot1.png", "Microsoft Edge", "Fleet status - Edge", "https://example.com/fleet", new DateTime(2026, 12, 9, 10, 0, 0));
            var anim = Add("anim.gif", "", "", "", new DateTime(2026, 12, 8, 12, 0, 0));
            var shot2 = Add("shot2.png", "Windows Terminal", "ssh admin@core", "", new DateTime(2026, 12, 7, 9, 0, 0));
            var clip = Add("clip.mp4", "", "", "", new DateTime(2026, 12, 1, 8, 0, 0));
            var proj = Add("proj.nocap", "", "", "", new DateTime(2026, 11, 29, 8, 0, 0));
            var shot3 = Add("shot3.png", "Microsoft Edge", "Docs", "", new DateTime(2026, 10, 30, 8, 0, 0));
            index.AddTag(shot1, "network"); index.AddTag(shot2, "network"); index.AddTag(shot2, "ssh");
            index.SetFavourite(shot1, true);
            index.SetText(shot1, "core switch 192.0.2.10");
            Check(index.Count == 6 && shot1.App == "Microsoft Edge" && shot1.Url == "https://example.com/fleet" && shot1.Time == new DateTime(2026, 12, 9, 10, 0, 0),
                "Record stores app, window, web address and capture time");

            void Q(string what, Action<LibraryQuery> set, params string[] expected)
            {
                var q = new LibraryQuery();
                set(q);
                var got = index.Query(q, now, DayOfWeek.Monday).Select(i => i.Name).OrderBy(n => n, StringComparer.Ordinal).ToList();
                var want = expected.OrderBy(n => n, StringComparer.Ordinal).ToList();
                Check(got.SequenceEqual(want), "query " + what + " -> " + (got.Count == 0 ? "(none)" : string.Join(", ", got)) + (got.SequenceEqual(want) ? "" : " (expected " + string.Join(", ", want) + ")"));
            }
            Q("text 'edge' (app)", q => q.Text = "edge", "shot1.png", "shot3.png");
            Q("text '192.0.2.10' (recognised text)", q => q.Text = "192.0.2.10", "shot1.png");
            Q("text 'SSH' (title and tag, any case)", q => q.Text = "SSH", "shot2.png");
            Q("text 'network core' (all words)", q => q.Text = "network core", "shot1.png", "shot2.png");
            Q("text 'fleet' (web address)", q => q.Text = "example.com/fleet", "shot1.png");
            Q("text 'clip' (file name)", q => q.Text = "clip", "clip.mp4");
            Q("type video", q => q.Kind = LibraryKind.Video, "clip.mp4");
            Q("type GIF", q => q.Kind = LibraryKind.Gif, "anim.gif");
            Q("type project", q => q.Kind = LibraryKind.Project, "proj.nocap");
            Q("today", q => q.Date = DatePreset.Today, "shot1.png");
            Q("this week (Monday start)", q => q.Date = DatePreset.ThisWeek, "shot1.png", "anim.gif", "shot2.png");
            Q("this month", q => q.Date = DatePreset.ThisMonth, "shot1.png", "anim.gif", "shot2.png", "clip.mp4");
            Q("custom 1-30 Nov", q => { q.Date = DatePreset.Custom; q.From = new DateTime(2026, 11, 1); q.To = new DateTime(2026, 11, 30); }, "proj.nocap");
            Q("app Microsoft Edge", q => q.App = "microsoft edge", "shot1.png", "shot3.png");
            Q("tag network", q => q.Tags.Add("network"), "shot1.png", "shot2.png");
            Q("tags network + ssh", q => { q.Tags.Add("network"); q.Tags.Add("SSH"); }, "shot2.png");
            Q("favourites", q => q.FavouritesOnly = true, "shot1.png");
            Q("images from Edge this week", q => { q.Kind = LibraryKind.Image; q.App = "Microsoft Edge"; q.Date = DatePreset.ThisWeek; }, "shot1.png");

            var newest = index.Query(new LibraryQuery(), now, DayOfWeek.Monday).Select(i => i.Name).ToList();
            Check(newest.SequenceEqual(new[] { "shot1.png", "anim.gif", "shot2.png", "clip.mp4", "proj.nocap", "shot3.png" }), "sorted newest first: " + string.Join(", ", newest));
            var byName = index.Query(new LibraryQuery { Sort = LibrarySort.Name }, now).Select(i => i.Name).ToList();
            Check(byName.SequenceEqual(new[] { "anim.gif", "clip.mp4", "proj.nocap", "shot1.png", "shot2.png", "shot3.png" }), "sorted by name");
            var byApp = LibraryGrouping.Partition(index.Query(new LibraryQuery { Sort = LibrarySort.Oldest }, now), LibraryGroupBy.App, now, DayOfWeek.Monday);
            Check(byApp.Select(g => g.Heading).SequenceEqual(new[] { "Microsoft Edge", "Windows Terminal", "Unknown app" })
                && byApp[0].Items.Select(i => i.Name).SequenceEqual(new[] { "shot3.png", "shot1.png" }),
                "library groups by app without changing the selected order inside a group");
            File.SetLastWriteTimeUtc(shot3.Path, now.ToUniversalTime());
            index.Rescan(root);
            var byDate = LibraryGrouping.Partition(index.Query(new LibraryQuery(), now), LibraryGroupBy.Date, now, DayOfWeek.Monday);
            Check(byDate.Select(g => g.Heading).SequenceEqual(new[] { "Today", "Yesterday", "Earlier this week", "Last week", "Earlier this year" })
                && byDate[0].Items.SequenceEqual(new[] { shot1 })
                && byDate.Single(g => g.Heading == "Earlier this year").Items.Contains(shot3)
                && shot3.ModifiedUtcTicks != shot3.CapturedUtcTicks,
                "library date grouping handles day and week boundaries and prefers capture time to a newer edit");
            var byInitial = LibraryGrouping.Partition(index.Query(new LibraryQuery(), now), LibraryGroupBy.Name, now, DayOfWeek.Monday);
            Check(byInitial.Select(g => g.Heading).SequenceEqual(new[] { "A", "C", "P", "S" }) && byInitial.Last().Items.Count == 3,
                "library name grouping uses the capture filename's initial");
            var byExtension = LibraryGrouping.Partition(index.Query(new LibraryQuery(), now), LibraryGroupBy.FileType, now, DayOfWeek.Monday);
            Check(byExtension.Select(g => g.Heading).SequenceEqual(new[] { "GIF", "MP4", "NOCAP", "PNG" }) && byExtension.Last().Items.Count == 3,
                "library file type grouping uses the actual extension");
            var tags = index.TagCounts();
            Check(tags.Count == 2 && tags[0].Key == "network" && tags[0].Value == 2 && tags[1].Key == "ssh" && tags[1].Value == 1, "tag cloud counts: network 2, ssh 1");
            Check(index.Apps().SequenceEqual(new[] { "Microsoft Edge", "Windows Terminal" }), "app filter lists each app once");
            Check(index.RemoveTag(shot2, "SSH") && !index.Query(new LibraryQuery { Tags = { "ssh" } }, now).Any(), "removing a tag takes it out of tag queries");
            index.AddTag(shot2, "ssh");
            return Tuple.Create(index, root);
        }

        private static void TestRename(LibraryIndex index, string root)
        {
            var item = index.Find(Path.Combine(root, "shot3.png"));
            index.AddTag(item, "renamed");
            string err = index.Rename(item, "Edge docs.png");
            Check(err == null && File.Exists(Path.Combine(root, "Edge docs.png")) && !File.Exists(Path.Combine(root, "shot3.png")) && ReferenceEquals(index.Find(Path.Combine(root, "Edge docs.png")), item) && item.TagList.Contains("renamed"),
                "rename moves the file, keeps the extension and keeps its tags");
            Check(index.Rename(item, "a/b")?.Contains("can't contain") == true, "rename refuses invalid characters");
            Check(index.Rename(item, "shot1")?.Contains("already a file") == true, "rename refuses to overwrite another file");
            Check(index.Rename(item, "EDGE DOCS") == null && File.Exists(Path.Combine(root, "EDGE DOCS.png")) && item.Name == "EDGE DOCS.png", "rename can change only the letter case");
        }

        // ---------------- thumbnails ----------------

        private static void TestThumbnails(string work)
        {
            string dir = Path.Combine(work, "thumbs-src");
            Directory.CreateDirectory(dir);
            var cache = new ThumbnailCache(Path.Combine(work, "thumbs"));
            int reportedW = 0, reportedH = 0;
            cache.SizeFound = (i, w, h) => { reportedW = w; reportedH = h; };

            LibraryItem Item(string name, BitmapSource img)
            {
                string p = Path.Combine(dir, name);
                if (img != null) Save(img, p);
                return LibraryItem.FromFile(new FileInfo(p));
            }
            var wide = Item("wide.png", SampleImage(1000, 500));
            var t = cache.GetOrCreate(wide);
            Check(t != null && t.PixelWidth == 320 && t.PixelHeight == 160 && reportedW == 1000 && reportedH == 500, "landscape 1000x500 -> 320x160 thumbnail; source size reported");
            Check(File.Exists(cache.PathFor(wide)), "thumbnail cached on disk");
            Check(cache.FromMemory(wide) != null, "the decoded thumbnail is cached in memory");
            cache.ClearMemory();
            Check(cache.FromMemory(wide) == null && File.Exists(cache.PathFor(wide)), "clearing thumbnail memory leaves the disk cache available");
            var fresh = new ThumbnailCache(cache.Directory).GetOrCreate(wide);
            Check(fresh.PixelWidth == 320 && fresh.PixelHeight == 160, "cached thumbnail loads back at the same size");
            var tall = cache.GetOrCreate(Item("tall.png", SampleImage(300, 900)));
            Check(tall.PixelHeight == 320 && Math.Abs(tall.PixelWidth - 107) <= 1, "portrait 300x900 -> about 107x320 (" + tall.PixelWidth + "x" + tall.PixelHeight + ")");
            var small = cache.GetOrCreate(Item("small.png", SampleImage(100, 50)));
            Check(small.PixelWidth == 100 && small.PixelHeight == 50, "a small image is never enlarged");

            string gif = Path.Combine(dir, "anim.gif");
            WriteGif(gif);
            var g = cache.GetOrCreate(LibraryItem.FromFile(new FileInfo(gif)));
            Check(g != null && g.PixelWidth == 48 && g.PixelHeight == 32, "GIF thumbnail from its first frame");

            string proj = Path.Combine(dir, "drawing.nocap");
            using (var zip = ZipFile.Open(proj, ZipArchiveMode.Create))
            {
                zip.CreateEntryFromFile(Path.Combine(dir, "wide.png"), "preview.png");
                var e = zip.CreateEntry("document.json");
                using (var w = new StreamWriter(e.Open())) w.Write("{}");
            }
            var pt = cache.GetOrCreate(LibraryItem.FromFile(new FileInfo(proj)));
            Check(pt != null && pt.PixelWidth == 320 && pt.PixelHeight == 160, "NoCap project thumbnail from its preview picture");

            // changing the file changes the key, so a stale thumbnail is never shown
            string oldKey = ThumbnailCache.KeyFor(wide);
            Save(SampleImage(600, 600), wide.Path);
            var changed = LibraryItem.FromFile(new FileInfo(wide.Path));
            Check(ThumbnailCache.KeyFor(changed) != oldKey && cache.GetOrCreate(changed).PixelWidth == 320 && cache.GetOrCreate(changed).PixelHeight == 320, "a changed file gets a new thumbnail");
            int pruned = cache.Prune(new[] { changed });
            Check(pruned >= 4 && File.Exists(cache.PathFor(changed)) && Directory.EnumerateFiles(cache.Directory, "*.png", SearchOption.AllDirectories).Count() == 1, "prune removes thumbnails of files no longer in the library (" + pruned + ")");

            var ph = ThumbnailCache.Placeholder(LibraryKind.Video, true);
            Check(ph.PixelWidth == 160 && ph.PixelHeight == 100, "placeholder tile renders");
        }

        private static void TestRecycleBin(string work)
        {
            string f1 = Path.Combine(work, "recycle-me 1.png"), f2 = Path.Combine(work, "recycle-me 2.png");
            Save(SampleImage(20, 20), f1);
            Save(SampleImage(20, 20), f2);
            bool ok = LibraryNative.DeleteToRecycleBin(new[] { f1, f2 }, IntPtr.Zero, false, out var error);
            Check(ok && !File.Exists(f1) && !File.Exists(f2), "two files moved to the Recycle Bin in one call" + (error != null ? " (" + error + ")" : ""));
            Check(LibraryNative.DeleteToRecycleBin(new[] { f1 }, IntPtr.Zero, false, out _), "deleting a file that's already gone is fine");
        }

        // ---------------- hooks ----------------

        private static void TestCaptureHooks(AppSettings settings)
        {
            Check(CapturePipeline.Captured != null && EditorExtensions.Saved != null, "capture and editor-save hooks are set");
            string inside = Path.Combine(settings.EffectiveCaptureFolder, "2026-12", "hooked.png");
            string outside = Path.Combine(WorkDir("library"), "saved-elsewhere.png");
            Directory.CreateDirectory(Path.GetDirectoryName(inside));
            Save(SampleImage(50, 40), inside);
            Save(SampleImage(50, 40), outside);
            var t = new DateTime(2026, 12, 5, 13, 45, 10);
            CapturePipeline.Captured(inside, new CaptureInfo { AppName = "Test App", WindowTitle = "Router config", Url = "https://192.0.2.1/", Time = t, Mode = "Region" });
            EditorExtensions.Saved(outside, null);
            var sw = Stopwatch.StartNew();
            LibraryItem a = null, b = null;
            while (sw.ElapsedMilliseconds < 10000 && (a == null || b == null))
            {
                Pump(); Thread.Sleep(20);
                a = LibraryService.Index.Find(inside); b = LibraryService.Index.Find(outside);
            }
            Check(a != null && a.App == "Test App" && a.WindowTitle == "Router config" && a.Url == "https://192.0.2.1/" && a.Mode == "Region" && a.Time == t && !a.External,
                "a saved capture is indexed with what it came from");
            Check(b != null && b.External, "an editor save outside the captures folder is indexed as external");
            LibraryService.Flush();
            Check(File.Exists(Path.Combine(LibraryService.Folder, "index.json")), "the app's index lives in %LOCALAPPDATA%\\NoCap\\library");
        }

        // ---------------- windows ----------------

        private static void TestFontEstimation()
        {
            // Fixed word bounds isolate the font matcher from installed OCR languages.
            var visual = new DrawingVisual();
            var words = new OcrResult();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawRectangle(Brushes.Black, null, new Rect(0, 0, 380, 42));
                dc.DrawRectangle(Brushes.White, null, new Rect(0, 42, 380, 42));
                for (int row = 0; row < 2; row++)
                {
                    var line = new OcrLine { Text = row == 0 ? "Application update ready" : "Installer package available" };
                    var face = new Typeface(new FontFamily(row == 0 ? "Segoe UI" : "Consolas"), FontStyles.Normal,
                        row == 0 ? FontWeights.SemiBold : FontWeights.Normal, FontStretches.Normal);
                    int x = 10, y = 4 + row * 42;
                    foreach (string word in line.Text.Split(' '))
                    {
                        var glyphs = new FormattedText(word, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                            face, row == 0 ? 20 : 14, row == 0 ? Brushes.White : Brushes.Black, 1.0);
                        dc.DrawText(glyphs, new Point(x, y));
                        int width = (int)Math.Ceiling(glyphs.Width);
                        line.Words.Add(new OcrWord(word, new Rect(x, y, width, glyphs.Height)));
                        x += width + 8;
                    }
                    words.Lines.Add(line);
                }
            }
            var sample = new RenderTargetBitmap(380, 84, 96, 96, PixelFormats.Pbgra32);
            sample.Render(visual);
            sample.Freeze();
            var estimate = FontMatch.EstimateAsync(sample, words);
            Wait(estimate);
            var lines = estimate.Result?.LineMatches;
            Check(lines?.Length == 2 && lines[0].Family == "Segoe UI" && lines[0].Weight == 600 && lines[0].Pixels == 20
                && lines[1].Family == "Consolas" && lines[1].Weight == 400 && lines[1].Pixels == 14,
                "Grab Text distinguishes a semibold heading on dark from smaller regular text on light");
            var blank = FontMatch.EstimateAsync(sample, new OcrResult());
            Wait(blank);
            Check(blank.Result == null, "no font guessed without text");
        }

        private static void TestGrabTextWindow(AppSettings settings)
        {
            var result = new OcrResult();
            result.Lines.Add(new OcrLine { Text = "line one", Words = { new OcrWord("line", new Rect(0, 0, 10, 10)), new OcrWord("one", new Rect(12, 0, 10, 10)) } });
            result.Lines.Add(new OcrLine { Text = "line two", Words = { new OcrWord("line", new Rect(0, 12, 10, 10)), new OcrWord("two", new Rect(12, 12, 10, 10)) } });
            var s = settings.Clone();
            s.GrabTextKeepLineBreaks = true;
            var font = new FontMatch { Family = "Consolas", Pixels = 18, Bold = true };
            var other = new FontMatch { Family = "Segoe UI", Weight = 600, Pixels = 14 };
            font.Alternatives = new[] { other };
            font.LineMatches = new[] { other, font };
            s.GrabTextMatchFont = false;
            var w = new GrabTextWindow(result, s, null, new System.Drawing.Rectangle(100, 100, 200, 80), true, font) { ShowActivated = false };
            w.Left = -20000; w.Show(); w.Left = -20000; Pump();
            Check(w.CurrentText == "line one\r\nline two", "grab text window shows one line per line");
            w.MatchFont = true;
            Check(s.GrabTextMatchFont && w.CurrentText == "line one\r\nline two", "font change preserves recognized text");
            w.FontChoice = 1;
            Check(w.PointSize == 10.5, "preview can switch to a runner-up estimate");
            w.PointSize = 12.5;
            Check(w.PointSize == 12.5 && w.CurrentText == "line one\r\nline two", "point correction keeps the text intact");
            w.FontChoice = 0;
            var formatted = GrabTextWindow.CopyAsync(w.CurrentText, font);
            Wait(formatted);
            Check(formatted.Result && Clipboard.GetText() == w.CurrentText &&
                Clipboard.GetText(TextDataFormat.Rtf).Contains("Consolas") && Clipboard.GetText(TextDataFormat.Rtf).Contains("Segoe UI"),
                "matched fonts publish mixed rich text and plain Unicode text");
            w.MatchFont = false;
            var plain = GrabTextWindow.CopyAsync(w.CurrentText, null);
            Wait(plain);
            Check(plain.Result && !s.GrabTextMatchFont && !Clipboard.ContainsText(TextDataFormat.Rtf), "plain copy clears previous rich format");
            w.KeepLineBreaks = false; Pump();
            Check(w.CurrentText == "line one line two" && !s.GrabTextKeepLineBreaks, "turning line breaks off joins the lines and is remembered");
            var shot = Render(w);
            Check(shot.PixelWidth >= 300, "grab text window renders");
            Save(shot, Path.Combine(ImagesDir(), "grab-text.png"));
            w.Close();
        }

        private static void TestLibraryWindow(AppSettings settings, LibraryIndex index, string root, string work)
        {
            var s = settings.Clone();
            s.LibraryReadText = false;
            var thumbs = new ThumbnailCache(Path.Combine(work, "window-thumbs"));
            foreach (var theme in new[] { ThemeManager.Dark, ThemeManager.Light })
            {
                ThemeManager.Apply(theme);
                var w = new LibraryWindow(s, null, index, thumbs, () => root, false)
                {
                    WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, Width = 1200, Height = 760, ShowActivated = false,
                };
                w.Show(); w.Left = -20000;
                Wait(w.Ready);
                Pump();
                Check(LibraryWindow.Instance == w && w.Results.Count == index.Count && index.Count == 6, theme + " library window opens and lists every capture (" + w.Results.Count + ")");
                Check(w.Columns >= 2 && w.RowCount == (w.Results.Count + w.Columns - 1) / w.Columns, theme + " grid lays out " + w.Columns + " per row in " + w.RowCount + " rows");
                w.SetSearch("edge");
                Check(w.Results.Count == 2, theme + " search narrows the grid");
                w.SetSearch("");
                w.Select(w.Results[0], false, false);
                w.Select(w.Results[2], false, true);
                Check(w.Selection.Count == 3, theme + " Shift-click selects a range");
                w.Select(w.Results[0], false, false);
                var sw = Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < 3000) { Pump(); Thread.Sleep(15); }
                var shot = Render(w);
                Check(shot.PixelWidth >= 1000, theme + " library window renders");
                var group = CaptureDeleteVisuals(w).OfType<ComboBox>().SingleOrDefault(cb => AutomationProperties.GetName(cb) == "Group by");
                Check(group != null && group.IsVisible && ((group.SelectedItem as ComboBoxItem)?.Content as string) == "None",
                    theme + " Library has a visible Group by control, initially None");
                if (group != null)
                {
                    var selected = w.Results[0];
                    group.SelectedItem = group.Items.OfType<ComboBoxItem>().Single(i => (LibraryGroupBy)i.Tag == LibraryGroupBy.FileType);
                    Pump();
                    Check(w.GroupHeadings.SequenceEqual(new[] { "GIF", "MP4", "NOCAP", "PNG" })
                        && w.Selection.Contains(selected) && s.LibraryGroup == "FileType", theme + " group headers render and a change keeps selection");
                    var first = w.Results[0];
                    var second = w.Results[1];
                    w.Select(first, false, false);
                    w.MoveRows(1, true);
                    Check(w.Selection.Count == 2 && w.Selection.Contains(first) && w.Selection.Contains(second),
                        theme + " Shift+Down extends to the next group, not an invisible blank cell");
                    w.SetSearch("edge");
                    Check(w.GroupHeadings.SequenceEqual(new[] { "PNG" }) && w.Results.Count == 2, theme + " search hides empty group sections");
                    w.SetSearch("");
                    w.MoveRows(-w.RowCount, false);
                    Pump();
                    var gif = w.Results[0];
                    var mp4 = w.Results[1];
                    w.Select(gif, false, false);
                    w.Select(mp4, true, false);
                    var gifButton = GroupHeader(w, "Collapse GIF (1)");
                    Check(gifButton != null && gifButton.Focusable && gifButton.IsTabStop,
                        theme + " group heading is a keyboard-accessible button with a count");
                    gifButton?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Pump();
                    Check(w.Results.Count == 5 && !w.Results.Contains(gif) && w.Selection.SequenceEqual(new[] { mp4 })
                        && GroupHeader(w, "Expand GIF (1)") != null, theme + " clicking a heading folds its own items and removes hidden selections");
                    w.SetSearch("edge");
                    w.SetSearch("");
                    Check(!w.Results.Contains(gif), theme + " a folded group stays folded through search");
                    RevealGroupHeader(w, "GIF")?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Pump();
                    Check(w.Results.Count == 6 && w.Results[0] == gif && !w.Selection.Contains(gif),
                        theme + " expanding restores captures in order without reselecting them");
                    var nextVisible = w.Results.FirstOrDefault(i => i.Extension.Equals(".nocap", StringComparison.OrdinalIgnoreCase));
                    var mp4Button = RevealGroupHeader(w, "MP4");
                    mp4Button?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Pump();
                    Check(mp4Button != null && !w.Results.Contains(mp4), theme + " second group's button collapses its row");
                    w.Select(gif, false, false);
                    w.MoveRows(1, false);
                    Check(nextVisible != null && w.Selection.Contains(nextVisible) && !w.Selection.Contains(mp4),
                        theme + " Down moves across a folded group to the next visible capture");
                    if (theme == ThemeManager.Dark)
                    {
                        RevealGroupHeader(w, "GIF"); // keep the folded MP4 header visible in the screenshot
                        Save(Render(w), Path.Combine(ImagesDir(), "library.png"));
                    }
                    RevealGroupHeader(w, "MP4")?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Pump();
                    Check(w.Results.Count == 6 && w.Results[1] == mp4, theme + " second group expands in place");
                    w.Width = w.MinWidth;
                    Pump();
                    var search = CaptureDeleteVisuals(w).OfType<TextBox>().Single(tb => AutomationProperties.GetName(tb) == "Search captures");
                    var groupPoint = group.TranslatePoint(new Point(0, 0), w);
                    var searchPoint = search.TranslatePoint(new Point(0, 0), w);
                    Check(search.ActualWidth >= 100 && groupPoint.X + group.ActualWidth <= w.ActualWidth
                        && groupPoint.Y >= searchPoint.Y + search.ActualHeight, theme + " minimum width keeps search and Group by visible on separate rows");
                    bool stable = true;
                    bool sawStacked = false;
                    for (int width = 1070; width <= 1200; width += 13)
                    {
                        w.Width = width;
                        w.UpdateLayout(); Pump();
                        double y = group.TranslatePoint(new Point(0, 0), w).Y;
                        double searchY = search.TranslatePoint(new Point(0, 0), w).Y;
                        sawStacked |= y > searchY + search.ActualHeight;
                        w.UpdateLayout(); Pump();
                        stable &= Math.Abs(group.TranslatePoint(new Point(0, 0), w).Y - y) < 1;
                    }
                    Check(stable && sawStacked, theme + " resized toolbar layout settles without oscillation");
                    Check(LibraryWindow.StackOrdering(554, 275, 84) && !LibraryWindow.StackOrdering(555, 275, 84),
                        theme + " toolbar switches at a fixed width independent of the runner's monitor");
                    group.SelectedIndex = 0;
                    Pump();
                    Check(!w.GroupHeadings.Any() && s.LibraryGroup == "None", theme + " choosing None restores the original grid");
                }
                w.Close(); Pump();
                Check(LibraryWindow.Instance == null, theme + " library window closes");
            }
            ThemeManager.Apply(ThemeManager.Dark);

            var app = (NoCapApp)Application.Current;
            var sw2 = new SettingsWindow(app) { Width = 960, Height = 700, WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, ShowActivated = false };
            sw2.Show();
            sw2.Navigate("library");
            Pump();
            Check(Render(sw2).PixelWidth > 400, "settings page 'library' renders");
            sw2.Close();
        }

        private static Button GroupHeader(LibraryWindow window, string name) =>
            CaptureDeleteVisuals(window).OfType<Button>().FirstOrDefault(b =>
                b.IsVisible && AutomationProperties.GetAutomationId(b) == "LibraryGroupHeader" && AutomationProperties.GetName(b) == name);

        private static Button RevealGroupHeader(LibraryWindow window, string heading)
        {
            var list = CaptureDeleteVisuals(window).OfType<ListBox>()
                .FirstOrDefault(box => AutomationProperties.GetName(box) == "Captures");
            var row = list?.Items.OfType<LibraryRow>().FirstOrDefault(r => r.Heading == heading);
            if (row == null) return null;
            list.ScrollIntoView(row);
            window.UpdateLayout();
            Pump();
            var container = list.ItemContainerGenerator.ContainerFromItem(row);
            return container == null ? null : CaptureDeleteVisuals(container).OfType<LibraryRowView>().FirstOrDefault()?.GroupButton;
        }

        private static void TestCaptureTileDeletion(AppSettings settings, string work)
        {
            var s = settings.Clone();
            s.LibraryReadText = false;
            s.LibraryTileSize = 120;
            s.EditorShowRecent = true;
            s.EditorRecentHeight = 64;
            CloseScreenSnipping();
            foreach (var theme in new[] { ThemeManager.Dark, ThemeManager.Light })
            {
                ThemeManager.Apply(theme);
                var folder = Path.Combine(work, "discardable-" + theme);
                Directory.CreateDirectory(folder);
                s.CaptureFolder = folder;
                var paths = Enumerable.Range(0, 5).Select(i => Path.Combine(folder, "delete-fixture-" + i + ".png")).ToArray();
                foreach (var path in paths) Save(SampleImage(160, 90), path);
                var editor = new EditorWindow(SampleImage(400, 250), null, "Capture deletion fixture", s, null)
                {
                    WindowStartupLocation = WindowStartupLocation.Manual, Left = 30, Top = 30, Width = 560, Height = 505,
                };
                try
                {
                    editor.Show(); editor.Activate(); Pump();
                    editor.ReloadRecent();
                    // Recents also legitimately shows saved edit history from earlier self-test sections.
                    // Select only our generated paths and verify them before approving any test deletion.
                    var expected = new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
                    var byPath = new Dictionary<string, Button>(StringComparer.OrdinalIgnoreCase);
                    bool ready = ScPumpUntil(() =>
                    {
                        byPath = editor.RecentButtons
                            .Where(b => expected.Contains(EditorWindow.RecentPathOf(b)))
                            .ToDictionary(EditorWindow.RecentPathOf, StringComparer.OrdinalIgnoreCase);
                        return expected.SetEquals(byPath.Keys);
                    }, 7000);
                    Check(ready, theme + " compact editor shows all five synthetic Recents (" + byPath.Count
                        + " fixtures among " + editor.RecentButtons.Count + " visible Recents)");
                    if (!ready) continue;
                    byPath[paths[1]].BringIntoView(); byPath[paths[1]].Focus(); Pump();
                    editor.SelectRecent(paths[0], true, false);
                    editor.SelectRecent(paths[1], true, false);
                    var intendedSelection = new HashSet<string>(new[] { paths[0], paths[1] }, StringComparer.OrdinalIgnoreCase);
                    bool onlyFixtures = intendedSelection.SetEquals(editor.RecentSelection);
                    Check(onlyFixtures, theme + " the active Recents selection contains only the intended test captures");
                    if (!onlyFixtures) continue;
                    // Activated() can rebuild Recents, detaching the Button we validated earlier.
                    // Resolve the same fixture in the current editor visual tree after any activation.
                    Button LiveRecent(string path, bool focus)
                    {
                        var source = PresentationSource.FromVisual(editor);
                        Button live = null;
                        bool found = source != null && ScPumpUntil(() =>
                        {
                            live = editor.RecentButtons.FirstOrDefault(b =>
                                StringComparer.OrdinalIgnoreCase.Equals(EditorWindow.RecentPathOf(b), path)
                                && PresentationSource.FromVisual(b) == source);
                            if (live == null) return false;
                            live.BringIntoView();
                            editor.UpdateLayout();
                            return PresentationSource.FromVisual(live) == source
                                && live.IsVisible && live.ActualWidth > 0 && live.ActualHeight > 0
                                && (!focus || (live.Focus() && live.IsKeyboardFocusWithin));
                        }, 5000);
                        return found ? live : null;
                    }
                    string batchTitle = "Move 2 captures to the Recycle Bin?";
                    // Exercise popup Delete before opening a confirmation from the owner window.
                    // Otherwise the previous modal can retain the hosted desktop's popup input grab.
                    if (theme == ThemeManager.Dark)
                    {
                        // Drive the same native mouse route a person uses; do not synthesize
                        // a menu that may never acquire a WindowSource keyboard grab.
                        var handle = new System.Windows.Interop.WindowInteropHelper(editor).Handle;
                        editor.Activate(); DoSetForeground(handle);
                        if (GetWindowRect(handle, out var frame))
                            RealCtrlClick(new Point((frame.Left + frame.Right) / 2, frame.Top + 14), ctrl: false);
                        Pump();
                        var thumbnail = LiveRecent(paths[1], focus: false);
                        Check(thumbnail != null && intendedSelection.SetEquals(editor.RecentSelection),
                            "Recents still has the connected native target and exact fixture selection after activation");
                        if (thumbnail == null || !intendedSelection.SetEquals(editor.RecentSelection)) continue;
                        var at = ScreenCentre(thumbnail);
                        var pixel = new System.Drawing.Point((int)Math.Round(at.X), (int)Math.Round(at.Y));
                        var vs = System.Windows.Forms.SystemInformation.VirtualScreen;
                        int nx = (int)Math.Round((pixel.X - vs.Left) * 65535.0 / Math.Max(1, vs.Width - 1));
                        int ny = (int)Math.Round((pixel.Y - vs.Top) * 65535.0 / Math.Max(1, vs.Height - 1));
                        bool ownerHit = CaptureNative.GetAncestor(CaptureNative.WindowFromPoint(ToPoint(pixel)), 2 /* GA_ROOT */) == handle;
                        ContextMenu menu = null;
                        if (ownerHit)
                        {
                            const uint move = 0x0001, rightDown = 0x0008, rightUp = 0x0010, abs = 0x8000, desk = 0x4000;
                            ScMouseEvent(move | abs | desk | rightDown, nx, ny, 0, UIntPtr.Zero);
                            ScPumpFor(40);
                            ScMouseEvent(move | abs | desk | rightUp, nx, ny, 0, UIntPtr.Zero);
                        }
                        bool menuOpened = ownerHit && ScPumpUntil(() =>
                        {
                            menu = PresentationSource.CurrentSources.OfType<System.Windows.Interop.HwndSource>()
                                .Where(source => source.RootVisual != null)
                                .SelectMany(source => CaptureDeleteVisuals(source.RootVisual).OfType<ContextMenu>())
                                .FirstOrDefault(candidate => candidate.IsOpen && ReferenceEquals(candidate.PlacementTarget, thumbnail));
                            return menu != null;
                        }, 3000);
                        bool menuFocused = menuOpened && ScPumpUntil(() =>
                        {
                            if (menu.IsKeyboardFocusWithin) return true;
                            var first = NcMenu.Find(menu, "open");
                            return first != null && ReferenceEquals(Keyboard.Focus(first), first);
                        }, 3000);
                        bool popupDelete = menuFocused && intendedSelection.SetEquals(editor.RecentSelection)
                            && AnswerCaptureDelete(editor, () => DoKey(0x2E), batchTitle, false);
                        Check(popupDelete && !menu.IsOpen && paths.All(File.Exists),
                            "Delete works while the advertised Recents context menu is open (owner hit="
                            + ownerHit + ", menu opened=" + menuOpened + ", menu focused=" + menuFocused
                            + ", dialog=" + popupDelete + ")");
                        if (menu?.IsOpen == true) { menu.IsOpen = false; Pump(); }
                    }
                    editor.Activate(); Pump();
                    var focusedRecent = LiveRecent(paths[1], focus: true);
                    Check(focusedRecent != null && intendedSelection.SetEquals(editor.RecentSelection),
                        theme + " live Recents tile has focus with the original selection");
                    if (focusedRecent == null || !intendedSelection.SetEquals(editor.RecentSelection)) continue;
                    Check(AnswerCaptureDelete(editor, () => DoKey(0x2E), batchTitle, false)
                        && paths.All(File.Exists) && editor.RecentSelection.Count == 2,
                        theme + " focused Recents Delete prompts for the selection; cancel changes nothing");
                    // The canvas is not a tab stop: a real click must still move focus away from Recents.
                    var recentBeforeCanvas = LiveRecent(paths[1], focus: true);
                    Check(recentBeforeCanvas != null, theme + " live thumbnail has focus before the canvas click");
                    if (recentBeforeCanvas == null) continue;
                    RealCtrlClick(ScreenCentre(editor.CanvasFocusTarget), ctrl: false); Pump();
                    Check(editor.CanvasFocusTarget.IsKeyboardFocusWithin
                        && !AnswerCaptureDelete(editor, () => DoKey(0x2E), null, false)
                        && editor.RecentSelection.Count == 2 && paths.All(File.Exists),
                        theme + " clicking the editor canvas releases Recents focus; Delete leaves the files alone");
                    var delete = editor.RecentDeleteButtons.First(b => AutomationProperties.GetName(b) == "Delete " + Path.GetFileName(paths[0]));
                    delete.BringIntoView(); delete.Focus(); Pump();
                    Check(delete.ActualWidth >= 22 && delete.ActualHeight >= 22 && delete.ToolTip is string,
                        theme + " compact Recents trash button fits and has a tooltip");
                    Check(!AnswerCaptureDelete(editor, () => DoKey(0x2E), null, false) && paths.All(File.Exists),
                        theme + " Delete with the Recents trash button focused does not act on the selection");
                    Check(AnswerCaptureDelete(editor, () => DoKey(0x20), "Move " + Path.GetFileName(paths[0]) + " to the Recycle Bin?", true)
                        && !File.Exists(paths[0]) && paths.Skip(1).All(File.Exists)
                        && editor.RecentSelection.SequenceEqual(new[] { paths[1] }),
                        theme + " keyboard activation of Recents trash deletes one capture and keeps the other selected");
                }
                finally { editor.Close(); Pump(); }

                var index = new LibraryIndex(new LibraryStore(Path.Combine(work, "discardable-index-" + theme)));
                index.Rescan(folder);
                var thumbs = new ThumbnailCache(Path.Combine(work, "discardable-thumbs-" + theme));
                var library = new LibraryWindow(s, null, index, thumbs, () => folder, false)
                {
                    WindowStartupLocation = WindowStartupLocation.Manual, Left = 30, Top = 30, Width = 880, Height = 570,
                };
                try
                {
                    library.Show(); library.Activate(); Wait(library.Ready); Pump();
                    var first = index.Find(paths[1]);
                    var second = index.Find(paths[2]);
                    var third = index.Find(paths[3]);
                    Check(first != null && second != null && third != null, theme + " compact Library lists fixture files");
                    if (first == null || second == null || third == null) continue;
                    library.Select(first, false, false); library.Select(second, true, false); library.Select(third, true, false);
                    var search = CaptureDeleteVisuals(library).OfType<TextBox>().First(b => AutomationProperties.GetName(b) == "Search captures");
                    search.Focus(); Pump();
                    Check(!AnswerCaptureDelete(library, () => DoKey(0x2E), null, false) && File.Exists(paths[1]) && File.Exists(paths[2]),
                        theme + " Delete in Library search never deletes captures");
                    var tile = library.TileFor(first);
                    Check(tile != null && tile.DeleteButton.ActualWidth >= 22 && AutomationProperties.GetName(tile.DeleteButton) == "Delete " + first.Name,
                        theme + " compact Library trash button fits and has a per-item accessible name");
                    if (tile == null) continue;
                    tile.DeleteButton.BringIntoView();
                    library.Activate(); Pump(); library.UpdateLayout();
                    var at = ScreenCentre(tile.DeleteButton);
                    var hit = library.InputHitTest(library.PointFromScreen(at)) as DependencyObject;
                    bool clicked = AnswerCaptureDelete(library, () => RealCtrlClick(at, ctrl: false),
                        "Move " + first.Name + " to the Recycle Bin?", true);
                    Check(clicked && !File.Exists(paths[1]) && File.Exists(paths[2]) && library.Selection.Count == 2 && library.Selection.Contains(second) && library.Selection.Contains(third),
                        theme + " pointer click on Library trash does not expand deletion or change unaffected selection"
                        + " (dialog=" + clicked + ", target=" + File.Exists(paths[1]) + ", selection=" + library.Selection.Count
                        + ", hit=" + hit?.GetType().Name + ", active=" + library.IsActive + ")");
                    // The Windows shell operation can take foreground from a hosted window after recycling.
                    // Restore it as a user would before sending the next physical key.
                    library.Activate();
                    var handle = new WindowInteropHelper(library).Handle;
                    DoSetForeground(handle);
                    if (!ScPumpUntil(() => library.IsActive, 750) && GetWindowRect(handle, out var rect))
                        RealCtrlClick(new Point((rect.Left + rect.Right) / 2, rect.Top + 14), ctrl: false);
                    library.FocusGrid(); Pump();
                    bool active = library.IsActive && Keyboard.FocusedElement is ListBox;
                    bool batch = active && AnswerCaptureDelete(library, () => DoKey(0x2E), "Move 2 captures to the Recycle Bin?", true);
                    Check(batch && !File.Exists(paths[2]) && !File.Exists(paths[3]) && File.Exists(paths[4]) && library.Selection.Count == 0,
                        theme + " focused Library Delete recycles the remaining selection only (active grid=" + active + ", dialog=" + batch + ")");
                }
                finally { library.Close(); thumbs.Dispose(); Pump(); }
            }
            // Do not leave the pointer over the thumbnails in the next editor-window test.
            DoMoveTo(new Point(0, 0)); Pump();
            ThemeManager.Apply(ThemeManager.Dark);
        }

        private static IEnumerable<DependencyObject> CaptureDeleteVisuals(DependencyObject parent)
        {
            yield return parent;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
                foreach (var x in CaptureDeleteVisuals(VisualTreeHelper.GetChild(parent, i))) yield return x;
        }

        private static bool AnswerCaptureDelete(Window owner, Action trigger, string title, bool approve)
        {
            int confirmations = 0;
            bool matched = false;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(25) };
            timer.Tick += (s, e) =>
            {
                foreach (var dialog in Application.Current.Windows.OfType<NcDialog>().Where(d => d.Owner == owner && d.IsVisible).ToList())
                {
                    confirmations++;
                    if (dialog.Title != title || confirmations != 1)
                    {
                        Line("  info capture deletion dialog: " + dialog.Title + "; expected " + (title ?? "none"));
                        dialog.Close(); continue;
                    }
                    var answer = CaptureDeleteVisuals(dialog).OfType<Button>()
                        .FirstOrDefault(b => Equals(b.Content, approve ? "Move to Recycle Bin" : "Cancel"));
                    if (answer == null) { dialog.Close(); continue; }
                    matched = true;
                    answer.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
            };
            timer.Start();
            try { trigger(); ScPumpUntil(() => confirmations > 0, title == null ? 300 : 3000); Pump(); }
            finally { timer.Stop(); }
            return title == null ? confirmations > 0 : confirmations == 1 && matched;
        }

        // ---------------- text recognition ----------------

        private static void TestDeviceAddress()
        {
            const string value = "02:ab:95:7f:b7:03";
            using (var bitmap = new System.Drawing.Bitmap(240, 44))
            using (var graphics = System.Drawing.Graphics.FromImage(bitmap))
            using (var font = new System.Drawing.Font("Tahoma", 11, System.Drawing.GraphicsUnit.Pixel))
            {
                graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
                foreach (string candidate in new[] { value, value.Substring(0, 16) })
                {
                    graphics.Clear(System.Drawing.Color.White);
                    System.Windows.Forms.TextRenderer.DrawText(graphics, candidate, font, new System.Drawing.Point(110, 12),
                        System.Drawing.Color.Black, System.Drawing.Color.White, System.Windows.Forms.TextFormatFlags.NoPadding);
                    var source = new FormatConvertedBitmap(ImageFiles.ToBitmapSource(bitmap), PixelFormats.Bgra32, null, 0);
                    var pixels = new byte[240 * 44 * 4];
                    source.CopyPixels(pixels, 240 * 4, 0);
                    var label = new OcrLine { Text = "MAC address:", Words = { new OcrWord("MAC address:", new Rect(8, 14, 75, 10)) } };
                    var result = new OcrResult { Lines = { label } };
                    DeviceAddressReader.Recover(result, pixels, 240, 44);
                    DeviceAddressReader.Recover(result, pixels, 240, 44);
                    Check(label.Text == (candidate == value ? "MAC address: " + value : "MAC address:"),
                        "Recover a complete address once and leave truncated addresses alone (" + candidate.Length + ")");
                }
            }
        }

        private static void TestOcr()
        {
            if (!TextRecognizer.IsAvailable) { Skip("text recognition: " + TextRecognizer.UnavailableReason); return; }
            Line("  info OCR languages: " + string.Join(", ", TextRecognizer.Languages().Select(kv => kv.Key)));
            var image = RenderText("NoCap 192.0.2.10 test@example.com", 1000, 120, 36);
            Save(image, Path.Combine(WorkDir("library"), "ocr-sample.png"));
            var task = TextRecognizer.RecognizeAsync(image);
            Wait(task, 30000);
            var result = task.Result;
            var words = result.Words.Select(x => x.Text).ToList();
            Line("  info recognised: " + string.Join(" | ", words));
            string joined = string.Concat(result.ToText(false).Where(ch => !char.IsWhiteSpace(ch)));
            var ip = result.Words.FirstOrDefault(x => x.Text.Contains("192.0.2.10")) ?? result.Words.FirstOrDefault(x => x.Text.Contains("192"));
            var mail = result.Words.FirstOrDefault(x => x.Text.IndexOf("test@example.com", StringComparison.OrdinalIgnoreCase) >= 0) ?? result.Words.FirstOrDefault(x => x.Text.Contains("@"));
            Check(words.Any(x => x.Equals("NoCap", StringComparison.OrdinalIgnoreCase)) && joined.Contains("192.0.2.10") && joined.IndexOf("test@example.com", StringComparison.OrdinalIgnoreCase) >= 0 && ip != null && mail != null,
                "OCR reads NoCap, the IP address and the email");
            Check(result.Words.All(x => x.Bounds.Left >= -1 && x.Bounds.Top >= -1 && x.Bounds.Right <= image.PixelWidth + 1 && x.Bounds.Bottom <= image.PixelHeight + 1) && ip != null && ip.Bounds.Left > 100 && ip.Bounds.Height > 15 && ip.Bounds.Height < 80,
                "word rectangles are in the image's pixels (scale undone)");

            var redact = EditorExtensions.SmartRedact(image);
            Wait(redact, 30000);
            var rects = redact.Result;
            bool Covers(OcrWord w) => w != null && rects.Any(r => r.Contains(new Point(w.Bounds.Left + w.Bounds.Width / 2, w.Bounds.Top + w.Bounds.Height / 2)));
            var nocap = result.Words.FirstOrDefault(x => x.Text.Equals("NoCap", StringComparison.OrdinalIgnoreCase));
            Check(Covers(ip) && Covers(mail) && !Covers(nocap), "Smart redact covers the IP and the email but not the word NoCap (" + rects.Count + " boxes)");

            var grab = EditorExtensions.GrabText(image);
            Wait(grab, 30000);
            Check(grab.Result.ToText(true).Contains("192.0.2.10"), "editor Grab text returns the text");

            var sampleVisual = new DrawingVisual();
            using (var dc = sampleVisual.RenderOpen())
            {
                dc.DrawImage(RenderText("Inside", 600, 120, 36), new Rect(0, 0, 600, 120));
                dc.DrawImage(RenderText("Outside", 600, 120, 36), new Rect(0, 120, 600, 120));
            }
            var sample = new RenderTargetBitmap(600, 240, 96, 96, PixelFormats.Pbgra32);
            sample.Render(sampleVisual);
            sample.Freeze();
            var editor = new EditorWindow(sample, null, "Area OCR", new AppSettings(), null)
            {
                WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, ShowActivated = false,
            };
            try
            {
                editor.Show();
                Pump();
                var area = editor.TestDragArea(ShapeKind.Rectangle, new Point(0, 0), new Point(550, 120));
                Check(area != null, "dragging over one OCR sample line marks an area");
                Save(editor.AreaPicture(), Path.Combine(WorkDir("library"), "ocr-selected-area.png"));
                var before = ReadPixels(editor.RenderFinal());
                var selected = editor.GrabCurrentTextAsync(false);
                Wait(selected, 30000);
                var text = selected.Result?.Trim();
                Check(string.Equals(text, "INSIDE", StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(Clipboard.GetText().Trim(), text, StringComparison.Ordinal),
                    "Windows OCR copies the selected line only (" + text + ")");
                Check(before.SequenceEqual(ReadPixels(editor.RenderFinal())) && ReferenceEquals(area, editor.Area),
                    "copying OCR text leaves the picture and marked area intact");
            }
            finally { editor.Close(); }

        }

        private static BitmapSource RenderText(string text, int width, int height, double size)
        {
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, width, height));
                var ft = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), size, Brushes.Black, 1.0);
                dc.DrawText(ft, new Point(24, (height - ft.Height) / 2));
            }
            var rtb = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            rtb.Freeze();
            return rtb;
        }
    }
}
