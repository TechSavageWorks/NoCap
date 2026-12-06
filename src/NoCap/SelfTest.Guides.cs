using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;
using NoCap.Capture;
using NoCap.Editor;
using NoCap.Guides;
using NoCap.Themes;

namespace NoCap
{
    // v0.1.10: guide builder (process and tutorial documents) in Guides/.
    internal static partial class SelfTest
    {
        private static void TestGuides(AppSettings settings)
        {
            string work = WorkDir("guides");
            var store = new GuideStore(Path.Combine(work, "Guides"), Path.Combine(work, "GuideTemplates"));
            var oldStore = GuideHost.Store;
            GuideHost.Store = store;
            try
            {
                TestGuideSettingsAndHooks(settings);
                var g = TestGuideModel(store);
                TestGuideClickPoints();
                TestGuideRender();
                TestGuideMarkup();
                TestGuideBranding();
                TestGuideBrandingDefaults(settings, work); // default branding, font, header strip, Markdown
                TestGuideExports(store, g, work);
                TestGuideTemplates(store, g);
                TestGuideStarterTemplates(store, settings);
                TestGuideWindows(store, settings);
            }
            finally { GuideHost.Store = oldStore; }
            Line("  -- guide recorder");
            TestGuideRecorder(settings); // v0.1.48, SelfTest.GuideRecorder.cs
        }

        private static void TestGuideSettingsAndHooks(AppSettings settings)
        {
            var d = new AppSettings();
            Check(d.GuideMarkPointer && d.GuideExportVariant == "Engineering" && string.IsNullOrEmpty(d.GuideExportFolder), "guide settings default: mark the pointer, engineering version");
            var old = AppSettings.FromJson("{\"Theme\":\"Light\"}");
            Check(old.GuideMarkPointer && old.GuideExportVariant == "Engineering", "a settings file from before guides gets the guide defaults");
            d.GuideMarkPointer = false; d.GuideExportVariant = "Client";
            var back = d.Clone();
            Check(!back.GuideMarkPointer && back.GuideExportVariant == "Client", "guide settings round-trip");
            Check(CapturePipeline.TakeCapture != null, "the capture pipeline hands captures to a collecting guide");
            Check(EditorExtensions.SendTo.Count(a => a.Label == NoCapApp.GuideSendToLabel && a.Group == "Guide" && a.Run != null) == 1, "editor Send to has \"" + NoCapApp.GuideSendToLabel + "\" once");
            Check(GuideSession.Collector == null && !GuideSession.TryTake(new CaptureResult { Image = SampleImage(90, 56) }, true), "with no guide collecting, captures go the usual way");
        }

        private static GuideStep Step(string title, string text, string command = "", bool commandEngineer = true, string note = "", bool engineerOnly = false) =>
            new GuideStep { Title = title, Text = text, Command = command, CommandEngineerOnly = commandEngineer, EngineerNote = note, EngineerOnly = engineerOnly };

        private static Guide TestGuideModel(GuideStore store)
        {
            var g = store.Create("Join a workstation to the domain");
            g.Summary = "For the help desk. You need a domain admin account and the workstation's local admin password.";
            g.Steps.Add(Step("Open System Properties", "Press Win+R, type `sysdm.cpl` and press Enter.\nThe System Properties window opens on the Computer Name tab."));
            g.Steps.Add(Step("Check the DNS server", "Open a PowerShell window as administrator and run the command below. The DNS server must be the domain controller.",
                "Get-DnsClientServerAddress -AddressFamily IPv4 | Format-Table -AutoSize", commandEngineer: true, note: "If DNS points at the router, fix DHCP option 6 first."));
            g.Steps.Add(Step("Restart the workstation", "Click Restart now. Sign in with a domain account afterwards.", "Restart-Computer -Force", commandEngineer: false));
            g.Steps.Add(Step("Move the computer object", "In Active Directory Users and Computers, move the computer to the Workstations OU.", "Get-ADComputer WS01 | Move-ADObject -TargetPath 'OU=Workstations,DC=corp,DC=example,DC=com'", engineerOnly: true));
            store.SetImage(g, g.Steps[0], SampleImage(900, 560));
            g.Steps[0].Markers.Add(new GuideMarker { X = 232, Y = 140, Style = new GuideMarkerStyle { Shape = "Arrow", Colour = "#9A4015", SizePercent = 115 } });
            g.Steps[0].Hidden.Add(g.NewHiddenArea(new Rect(640, 394, 220, 24)));
            store.SetImage(g, g.Steps[2], SampleImage(450, 280));
            store.Save(g);

            string folder = store.FolderFor(g);
            Check(File.Exists(Path.Combine(folder, GuideStore.FileName)) && File.Exists(store.ImagePath(g, g.Steps[0])), "a guide is a folder with guide.json and an images folder (" + Path.GetFileName(folder) + ")");
            var loaded = GuideStore.Load(folder);
            Check(loaded.Title == g.Title && loaded.Summary == g.Summary && loaded.Steps.Count == 4, "guide round-trips: title, summary and 4 steps");
            Check(loaded.Steps.Select(s => s.Id).SequenceEqual(g.Steps.Select(s => s.Id)) && loaded.Steps[1].Command == g.Steps[1].Command && loaded.Steps[1].EngineerNote == g.Steps[1].EngineerNote
                  && loaded.Steps[3].EngineerOnly && !loaded.Steps[2].CommandEngineerOnly, "steps keep their ids, commands, notes and engineer-only flags");
            Check(loaded.Steps[0].Markers.Count == 1 && loaded.Steps[0].Markers[0].X == 232 && loaded.Steps[0].Hidden.Count == 1 && loaded.Steps[0].Hidden[0].Width == 220, "click markers and hidden areas round-trip");
            Check(store.LoadImage(loaded, loaded.Steps[0])?.PixelWidth == 900 && store.LoadImage(loaded, loaded.Steps[1]) == null, "step pictures load; a text-only step has none" + (GuideStore.LastError != null ? " (" + GuideStore.LastError + ")" : ""));

            // unknown fields from a newer NoCap survive a save
            string json = File.ReadAllText(Path.Combine(folder, GuideStore.FileName));
            json = json.Replace("\"Format\":", "\"FutureGuideField\":{\"Level\":7},\"Format\":");
            int firstStep = json.IndexOf("\"Id\":", json.IndexOf("\"Steps\"", StringComparison.Ordinal), StringComparison.Ordinal);
            json = json.Insert(firstStep, "\"FutureStepField\":\"kept\",");
            File.WriteAllText(Path.Combine(folder, GuideStore.FileName), json);
            var newer = GuideStore.Load(folder);
            newer.Title += " (edited)";
            store.Save(newer);
            string saved = Regex.Replace(File.ReadAllText(Path.Combine(folder, GuideStore.FileName)), @"\s+", "");
            Check(saved.Contains("\"FutureGuideField\":{\"Level\":7}") && saved.Contains("\"FutureStepField\":\"kept\""), "unknown guide and step fields from a newer version survive a save");
            Check(GuideStore.Load(folder).Title.EndsWith("(edited)"), "the edited guide loads back");
            newer.Title = g.Title; store.Save(newer);

            // reorder, duplicate, delete
            var ids = g.Steps.Select(s => s.Id).ToList();
            g.MoveStep(0, 2);
            Check(g.Steps.Select(s => s.Id).SequenceEqual(new[] { ids[1], ids[2], ids[0], ids[3] }), "moving step 1 to place 3 reorders the rest");
            g.MoveStep(2, 0);
            g.MoveStep(3, 99); g.MoveStep(-1, 0);
            Check(g.Steps.Select(s => s.Id).SequenceEqual(ids), "moving back restores the order; out-of-range moves change nothing");
            var copy = store.Duplicate(g, g.Steps[0]);
            Check(g.Steps[1] == copy && copy.Id != g.Steps[0].Id && copy.Title == g.Steps[0].Title && copy.Markers.Count == 1 && File.Exists(store.ImagePath(g, copy))
                  && store.ImagePath(g, copy) != store.ImagePath(g, g.Steps[0]), "duplicate adds a copy right after it with its own picture file");
            copy.Markers[0].X = 1;
            Check(g.Steps[0].Markers[0].X == 232, "the copy's markers are its own");
            string copyImage = store.ImagePath(g, copy);
            store.DeleteStep(g, copy);
            Check(g.Steps.Count == 4 && !File.Exists(copyImage), "deleting a step removes its picture file");
            Check(g.StepsFor(GuideVariant.Engineering).Count == 4 && g.StepsFor(GuideVariant.ClientFacing).Count == 3, "the client-facing version leaves out the engineer-only step");
            store.Save(g);
            Check(store.List(templates: false).Any(x => x.Id == g.Id), "the guide is listed");
            return g;
        }

        /// <summary>Checks a guide PDF without a PDF library: header, cross-reference offsets, pages, pictures and the text it shows.</summary>
        private static void CheckPdf(string path, string name, Guide g, GuideVariant variant, int pictures)
        {
            var bytes = File.ReadAllBytes(path);
            string raw = Encoding.GetEncoding(28591).GetString(bytes);
            Check(raw.StartsWith("%PDF-1.4") && raw.TrimEnd().EndsWith("%%EOF"), name + " .pdf starts with a PDF header and ends with %%EOF (" + bytes.Length / 1024 + " KB)");
            var startxref = Regex.Match(raw, @"startxref\s+(\d+)\s+%%EOF\s*$");
            bool xrefOk = false;
            int objects = 0;
            if (startxref.Success)
            {
                int at = int.Parse(startxref.Groups[1].Value);
                var head = Regex.Match(raw.Substring(at), @"^xref\s+0 (\d+)\s+");
                if (head.Success)
                {
                    objects = int.Parse(head.Groups[1].Value) - 1;
                    var entries = Regex.Matches(raw.Substring(at + head.Length), @"(\d{10}) (\d{5}) ([nf]) ?\r?\n").Cast<Match>().Take(objects + 1).ToList();
                    xrefOk = entries.Count == objects + 1 && entries.Skip(1).Select((m, i) => (Offset: int.Parse(m.Groups[1].Value), Number: i + 1))
                        .All(e => raw.Substring(e.Offset, Math.Min(20, raw.Length - e.Offset)).StartsWith(e.Number + " 0 obj", StringComparison.Ordinal));
                }
            }
            Check(xrefOk && objects > 6, name + " .pdf cross-reference table points at every object (" + objects + ")");
            int pages = Regex.Matches(raw, @"/Type /Page\b").Count;
            Check(pages >= 1 && raw.Contains("/Count " + pages + " "), name + " .pdf has " + pages + " pages");
            Check(Regex.Matches(raw, @"/Subtype /Image").Count == pictures && Regex.Matches(raw, @"/Filter /FlateDecode").Count == pictures, name + " .pdf embeds each picture once, compressed (" + pictures + ")");
            Check(raw.Contains("/BaseFont /Helvetica ") && raw.Contains("/BaseFont /Courier ") && raw.Contains("/Title (" + g.Title + ")"), name + " .pdf uses the standard fonts and carries the guide's title");
            string text = string.Concat(Regex.Matches(raw, @"\(((?:\\.|[^\\)])*)\) Tj").Cast<Match>().Select(m => Regex.Replace(m.Groups[1].Value, @"\\(.)", "$1") + "\n"));
            Check(text.Contains(g.Title) && text.Contains("Step 1. Open System Properties") && text.Contains("sysdm.cpl") && text.Contains("Restart-Computer -Force") && text.Contains("Page 1 of " + pages),
                name + " .pdf shows the title, numbered steps, commands and page numbers");
            bool engineer = text.Contains("Get-DnsClientServerAddress") && text.Contains("DHCP option 6") && text.Contains("Move the computer object");
            Check(variant == GuideVariant.Engineering ? engineer : !text.Contains("Get-DnsClientServerAddress") && !text.Contains("DHCP option 6") && !text.Contains("Move the computer object") && !text.Contains("engineer only"),
                variant == GuideVariant.Engineering ? "engineering .pdf has engineer-only commands, notes and steps" : "client-facing .pdf leaves out engineer-only commands, notes and steps");
        }

        private static void TestGuideClickPoints()
        {
            var region = new System.Drawing.Rectangle(100, 200, 400, 300);
            var p = GuideSession.ClickPoint(region, 400, 300, new System.Drawing.Point(300, 350), "Region");
            Check(p.HasValue && p.Value.X == 200 && p.Value.Y == 150, "a picked part marks where the pointer was, in picture pixels");
            var scaled = GuideSession.ClickPoint(region, 800, 600, new System.Drawing.Point(300, 350), "FullScreen");
            Check(scaled.HasValue && scaled.Value.X == 400 && scaled.Value.Y == 300, "the marker scales when the picture has more pixels than the area");
            Check(GuideSession.ClickPoint(region, 400, 300, new System.Drawing.Point(499, 499), "Region") == null, "the end of a dragged rectangle (its corner) gets no marker");
            Check(GuideSession.ClickPoint(region, 400, 300, new System.Drawing.Point(50, 50), "Region") == null, "a pointer outside the capture gets no marker");
            Check(GuideSession.ClickPoint(region, 400, 300, new System.Drawing.Point(300, 350), "Scrolling") == null, "scrolling captures get no marker");
        }

        private static void TestGuideMarkup()
        {
            const int width = 120, height = 90;
            int background = unchecked((int)0xFFE0E7EE), secret = unchecked((int)0xFFB30719);
            var pixels = Enumerable.Repeat(background, width * height).ToArray();
            for (int y = 0; y < 26; y++)
                for (int x = 0; x < 36; x++) pixels[y * width + x] = secret;
            var source = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
            var g = new Guide();
            var step = new GuideStep();
            g.Steps.Add(step);
            var cover = g.NewHiddenArea(new Rect(0, 0, 35.2, 25.9));
            step.Hidden.Add(cover);
            var masked = ReadPixels(GuideRender.Render(source, step, 1));
            Check(cover.Fill == GuideBox.Surrounding && cover.Width == 36 && cover.Height == 26 &&
                masked.All(p => p == background), "automatic fill uses only exterior pixels, including at the picture edge");
            Check(ReadPixels(source)[0] == secret, "applying a cover leaves the source picture intact");
            cover.Fill = "#30112233";
            Check(ReadPixels(GuideRender.Render(source, step, 1))[0] == unchecked((int)0xFF112233), "custom hidden-area colour is always opaque");
            // Blur and pixelate: text-like stripes come out opaque, flattened and different from the source.
            var striped = (int[])pixels.Clone();
            for (int y = 40; y < 70; y++)
                for (int x = 40; x < 100; x++) striped[y * width + x] = (x / 2 + y / 3) % 2 == 0 ? unchecked((int)0xFF000000) : unchecked((int)0xFFFFFFFF);
            var stripes = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, striped, width * 4);
            foreach (string mode in new[] { GuideBox.Blur, GuideBox.Pixelate })
            {
                step.Hidden.Clear();
                var obscured = g.NewHiddenArea(new Rect(40, 40, 60, 30));
                obscured.Fill = mode;
                step.Hidden.Add(obscured);
                var o = ReadPixels(GuideRender.Render(stripes, step, 1));
                int Grey(int p) => p & 0xFF;
                var inside = new List<int>();
                for (int y = 40; y < 70; y++) for (int x = 40; x < 100; x++) inside.Add(o[y * width + x]);
                int spread = inside.Max(Grey) - inside.Min(Grey);
                Check(inside.All(p => (p >> 24 & 0xFF) == 0xFF) && spread < 90 && o[0] == striped[0] && o[39 * width + 40] == background && o[70 * width + 40] == background,
                    mode + " hides text-like stripes inside the area only (brightness spread " + spread + " of 255)");
            }
            // A blur over a solid cover must not bring back the red block the cover hides.
            step.Hidden.Clear();
            var solid = g.NewHiddenArea(new Rect(0, 0, 36, 26)); solid.Fill = "#112233";
            var over = g.NewHiddenArea(new Rect(0, 0, 60, 40)); over.Fill = GuideBox.Blur;
            step.Hidden.Add(solid); step.Hidden.Add(over);
            var layered = ReadPixels(GuideRender.Render(source, step, 1));
            bool leaked = false;
            for (int y = 0; y < 40; y++) for (int x = 0; x < 60; x++) { int p = layered[y * width + x]; leaked |= (p >> 16 & 0xFF) > (p >> 8 & 0xFF); }
            Check(!leaked && layered[0] == unchecked((int)0xFF112233), "a blur overlapping a solid cover never shows what the cover hides");
            step.Hidden.Clear();
            step.Hidden.Add(g.NewHiddenArea(new Rect(0, 0, width, height)));
            Check(ReadPixels(GuideRender.Render(source, step, 1)).All(p => p == unchecked((int)0xFF192334)), "covering the entire picture uses an opaque fallback");

            step.Hidden.Clear();
            var rendered = new List<int[]>();
            foreach (string shape in GuideMarkerStyle.Shapes)
            {
                g.MarkerDefault = new GuideMarkerStyle { Shape = shape, SizePercent = 150, Colour = "#D05012", HideNumber = true };
                var marker = g.NewMarker(55, 50);
                step.Markers.Clear(); step.Markers.Add(marker);
                var a = ReadPixels(GuideRender.Render(source, step, 1));
                Check(a[50 * width + 55] == unchecked((int)0xFFD05012) && rendered.All(prev => !prev.SequenceEqual(a)), shape + " draws its chosen colour and distinct shape");
                rendered.Add(a);
                marker.Style.HideNumber = false;
                Check(g.MarkerDefault.HideNumber && !ReadPixels(GuideRender.Render(source, step, 2)).SequenceEqual(a), shape + " can show its number without changing guide defaults");
            }
            var saved = GuideJson.Clone(g);
            var last = saved.Steps[0].Markers.Single();
            Check(last.Style.Shape == "Arrow" && last.Style.Scale == 150 && !last.Style.HideNumber && saved.MarkerDefault.HideNumber &&
                GuideRender.HitMarker(last, new Point(81, 24), width, height), "marker options and arrow hit area survive saving the guide");
        }

        private static void TestGuideRender()
        {
            var plain = SampleImage(600, 400);
            var step = new GuideStep();
            step.Markers.Add(new GuideMarker { X = 300, Y = 200 });
            step.Hidden.Add(new GuideBox { X = 20, Y = 300, Width = 100, Height = 40 });
            var done = GuideRender.Render(plain, step, 3);
            var px = ReadPixels(done);
            int At(int x, int y) => px[y * done.PixelWidth + x] & 0xFFFFFF;
            int accent = (GuideRender.Accent.R << 16) | (GuideRender.Accent.G << 8) | GuideRender.Accent.B;
            int block = (GuideRender.Block.R << 16) | (GuideRender.Block.G << 8) | GuideRender.Block.B;
            Check(done.PixelWidth == 600 && done.PixelHeight == 400, "the exported picture keeps its size");
            Check(At(300, 200) == accent, "the click marker is drawn in the blue accent");
            Check(At(70, 320) == block, "a hidden area is blocked out");
            Check(ReadPixels(plain)[200 * 600 + 300] != px[200 * 600 + 300], "markers are burned in only on export (the stored picture is unchanged)");
        }

        private static void TestGuideExports(GuideStore store, Guide g, string work)
        {
            var eng = GuideExport.Prepare(g, store, GuideVariant.Engineering);
            var cli = GuideExport.Prepare(g, store, GuideVariant.ClientFacing);
            Check(eng.Count == 4 && cli.Count == 3 && cli.Select(e => e.Number).SequenceEqual(new[] { 1, 2, 3 }), "client-facing steps are renumbered without the engineer-only step");
            Check(eng.Count(e => e.Png != null) == 2, "two steps carry pictures");

            // ---- Word ----
            foreach (var (variant, steps, name) in new[] { (GuideVariant.Engineering, eng, "engineering"), (GuideVariant.ClientFacing, cli, "client") })
            {
                string path = Path.Combine(work, "guide-" + name + ".docx");
                GuideExport.WriteDocx(g, variant, steps, path);
                try
                {
                    using (var zip = ZipFile.OpenRead(path))
                    {
                        string Read(string n) { var e = zip.GetEntry(n); if (e == null) return null; using (var r = new StreamReader(e.Open(), Encoding.UTF8)) return r.ReadToEnd(); }
                        string doc = Read("word/document.xml"), styles = Read("word/styles.xml"), types = Read("[Content_Types].xml"), rels = Read("word/_rels/document.xml.rels"), root = Read("_rels/.rels");
                        Check(doc != null && styles != null && types != null && rels != null && root != null, name + " .docx is a zip with the Word parts");
                        XDocument xdoc = null;
                        try { xdoc = XDocument.Parse(doc); XDocument.Parse(styles); XDocument.Parse(types); XDocument.Parse(rels); } catch (Exception ex) { Fail(name + " .docx XML parses: " + ex.Message); }
                        if (xdoc == null) continue;
                        XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
                        string text = string.Concat(xdoc.Descendants(w + "t").Select(t => t.Value));
                        Check(text.Contains(g.Title) && text.Contains("Press Win+R, type ") && text.Contains("sysdm.cpl") && text.Contains("Step 1. Open System Properties"), name + " .docx holds the title, numbered steps and their instructions");
                        Check(styles.Contains("w:ascii=\"Calibri\"") && styles.Contains("w:ascii=\"Consolas\""), name + " .docx uses Calibri, with Consolas for commands");
                        Check(text.Contains("Restart-Computer -Force"), name + " .docx shows a command that isn't engineer-only");
                        bool hasEngineer = text.Contains("Get-DnsClientServerAddress") && text.Contains("fix DHCP option 6") && text.Contains("Move the computer object");
                        Check(variant == GuideVariant.Engineering ? hasEngineer : !text.Contains("Get-DnsClientServerAddress") && !text.Contains("DHCP option 6") && !text.Contains("Move the computer object") && !text.Contains("engineer only"),
                            variant == GuideVariant.Engineering ? "engineering .docx has engineer-only commands, notes and steps" : "client-facing .docx leaves out engineer-only commands, notes and steps");
                        var relIds = new HashSet<string>(XDocument.Parse(rels).Root.Elements().Select(e => (string)e.Attribute("Id")));
                        XNamespace r = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
                        var embeds = xdoc.Descendants().Attributes(r + "embed").Select(a => a.Value).ToList();
                        Check(embeds.Count == steps.Count(s => s.Png != null) && embeds.All(relIds.Contains) && embeds.All(id => zip.GetEntry("word/media/step" + id.Substring("rIdImg".Length) + ".png") != null), name + " .docx embeds each picture once and every picture is in the file");
                        Check(xdoc.Descendants(w + "pStyle").Count(p => (string)p.Attribute(w + "val") == "NcCode") == steps.Count(s => s.Step.ShowsCommand(variant)), name + " .docx puts each command in a shaded Consolas block");
                    }
                }
                catch (InvalidDataException ex) { Fail(name + " .docx is a valid zip: " + ex.Message); }
            }

            // ---- PDF (v0.1.50) ----
            foreach (var (variant, steps, name) in new[] { (GuideVariant.Engineering, eng, "engineering"), (GuideVariant.ClientFacing, cli, "client") })
            {
                string path = Path.Combine(work, "guide-" + name + ".pdf");
                GuidePdf.Write(g, variant, steps, path);
                CheckPdf(path, name, g, variant, steps.Count(e => e.Png != null));
            }
            Check(GuidePdf.PdfString("a (b) \\ é") == "(a \\(b\\) \\\\ \\351)" && GuidePdf.PdfString("日") == "(?)", "PDF text escapes brackets and backslashes, writes accents in WinAnsi and shows other scripts as ?");
            Check(Math.Abs(GuidePdf.Measure("Hello", "F1", 10) - 22.78) < 0.01 && Math.Abs(GuidePdf.Measure("abc", "F3", 10) - 18) < 0.01, "PDF text is measured with Helvetica and Courier widths");

            // ---- HTML checklist ----
            string html = GuideExport.Html(g, GuideVariant.Engineering, eng);
            string chtml = GuideExport.Html(g, GuideVariant.ClientFacing, cli);
            Check(eng.All(e => html.Contains(System.Net.WebUtility.HtmlEncode(e.Step.Title))), "the checklist page shows every step");
            Check(Regex.Matches(html, "type=\"checkbox\"").Count == 4 && Regex.Matches(chtml, "type=\"checkbox\"").Count == 3, "each step has a checkbox (4 engineering, 3 client-facing)");
            Check(html.Contains("id=\"fill\"") && html.Contains("localStorage") && html.Contains("0 of 4 done"), "the checklist page has a progress bar and remembers ticks");
            Check(Regex.Matches(html, "class=\"copy\"").Count == 3 && Regex.Matches(chtml, "class=\"copy\"").Count == 1, "commands get copy buttons (only the shared one in the client-facing page)");
            Check(Regex.Matches(html, "src=\"data:image/png;base64,").Count == 2, "pictures are embedded as data URIs");
            string[] outside = { "http://", "https://", "<link", "@import", "src=\"//", "url(" };
            Check(!outside.Any(o => html.Contains(o)) && !outside.Any(o => chtml.Contains(o)), "the checklist page loads nothing from outside (no URLs)");
            Check(html.Contains("#0d1119") && html.Contains("#1765c5") && html.Contains("prefers-color-scheme: light") && !html.Contains("gradient"), "the checklist page uses the Slate colours, dark by default with a light version");
            Check(html.Contains("<code>sysdm.cpl</code>") && html.Contains("DHCP option 6") && !chtml.Contains("DHCP option 6") && !chtml.Contains("Get-DnsClientServerAddress"), "inline code is formatted; engineer notes and commands stay out of the client page");
            Check(!html.Contains("<script src") && Regex.Matches(html, "<script>").Count == 1, "one inline script, nothing fetched");
            GuideExport.WriteHtml(g, GuideVariant.Engineering, eng, Path.Combine(work, "guide.html"));

            // ---- Markdown ----
            string md = Path.Combine(work, "Domain join guide.md");
            string imgFolder = GuideExport.WriteMarkdown(g, GuideVariant.Engineering, eng, md);
            string mdText = File.ReadAllText(md);
            Check(mdText.StartsWith("# " + g.Title) && mdText.Contains("## Step 1. Open System Properties") && mdText.Contains("- [ ] Step 4. Move the computer object _(engineer only)_"), "Markdown has the title, a checklist and numbered step headings");
            Check(mdText.Contains("```\nGet-DnsClientServerAddress") && mdText.Contains("> **Engineer note:** If DNS points at the router"), "Markdown puts commands in fenced blocks and notes in quotes");
            var links = Regex.Matches(mdText, @"!\[[^\]]*\]\(([^)]+)\)").Cast<Match>().Select(m => m.Groups[1].Value).ToList();
            Check(links.Count == 2 && links.All(l => File.Exists(Path.Combine(work, l.Replace('/', Path.DirectorySeparatorChar)))) && Path.GetFileName(imgFolder) == "Domain-join-guide-images", "Markdown pictures are in " + Path.GetFileName(imgFolder) + " and every link points at one");
            var tricky = new Guide { Title = "Fences" };
            tricky.Steps.Add(Step("Quote", "", "echo ```", commandEngineer: false));
            Check(GuideExport.Markdown(tricky, GuideVariant.ClientFacing, GuideExport.Prepare(tricky, null, GuideVariant.ClientFacing), "x").Contains("````\necho ```\n````"), "a command with backticks gets a longer fence");
        }

        private static void TestGuideTemplates(GuideStore store, Guide g)
        {
            int n = 0;
            string clean = GuideSanitizer.Sanitize("Browse to 192.0.2.10 and sign in as admin@example.com (MAC 00:1A:2B:3C:4D:5E).", ref n);
            Check(n == 3 && clean == "Browse to <ip-address> and sign in as <email> (MAC <mac-address>).", "client details in text become placeholders: " + clean);
            n = 0;
            Check(GuideSanitizer.Sanitize("Click Next, then Finish.", ref n) == "Click Next, then Finish." && n == 0, "plain instructions are left alone");

            var src = GuideJson.Clone(g); src.Folder = store.FolderFor(g);
            src.Branding = SampleGuideBrand();
            src.Steps[0].Text += " The server is 192.0.2.20.";
            var t = store.Copy(src, asTemplate: true, keepImages: false, title: "Domain join template");
            int replaced = GuideSanitizer.Sanitize(t);
            store.Save(t);
            var listed = store.List(templates: true).FirstOrDefault(x => x.Id == t.Id);
            Check(listed != null && listed.IsTemplate && listed.Title == "Domain join template", "a guide saved as a template is listed with the templates");
            Check(listed != null && listed.Steps.Count == g.Steps.Count && listed.Steps.All(s => !s.HasImage && s.Markers.Count == 0) && listed.Steps[1].Command == g.Steps[1].Command,
                "a template without pictures keeps every step's text and command, no pictures");
            Check(replaced >= 1 && listed != null && listed.Steps[0].Text.Contains("<ip-address>") && !listed.Steps[0].Text.Contains("192.0.2.20"), "saving a template can swap client details for placeholders");
            Check(listed != null && listed.Steps.Select(s => s.Id).Intersect(g.Steps.Select(s => s.Id)).Count() == 0 && listed.Id != g.Id, "a template gets its own ids");

            var withPics = store.Copy(g, asTemplate: true, keepImages: true);
            Check(withPics.Steps.Count(s => s.HasImage) == 2 && withPics.Steps.Where(s => s.HasImage).All(s => File.Exists(store.ImagePath(withPics, s))), "a template can keep its pictures");

            var fresh = store.Copy(listed, asTemplate: false, keepImages: true, title: "Join WS-042");
            var reloaded = GuideStore.Load(store.FolderFor(fresh));
            Check(reloaded.Branding?.LogoPng == src.Branding.LogoPng && reloaded.Branding?.Company == src.Branding.Company &&
                reloaded.Branding?.Accent == src.Branding.Accent, "a template without step pictures carries the embedded logo and brand into a new guide");
            Check(!reloaded.IsTemplate && reloaded.FromTemplate == listed.Id && reloaded.Title == "Join WS-042" && reloaded.Steps.Count == listed.Steps.Count
                  && reloaded.Steps.Select(s => s.Title).SequenceEqual(listed.Steps.Select(s => s.Title)), "a new guide from a template has its steps and remembers the template");
            Check(store.List(templates: false).Any(x => x.Id == fresh.Id) && !store.List(templates: true).Any(x => x.Id == fresh.Id), "the new guide is listed with guides, not templates");
            store.Delete(withPics);
            Check(!Directory.Exists(store.FolderFor(withPics)), "deleting a template removes its folder");
            store.Delete(fresh);
        }

        // v0.1.28: templates that come with NoCap; a guide from a template fills its steps with captures in order
        private static void TestGuideStarterTemplates(GuideStore store, AppSettings settings)
        {
            var all = GuideStarterTemplates.All();
            Check(all.Count == 6 && all.Select(t => t.Id).Distinct().Count() == 6 && all.All(GuideStarterTemplates.IsBuiltIn)
                  && all.All(t => t.IsTemplate && t.Title.Length > 0 && t.Summary.Length > 0 && t.Steps.Count >= 5 && t.Steps.All(x => !x.HasImage && x.Title.Length > 0 && x.Text.Length > 0)),
                  "NoCap comes with 6 guide templates, each with a summary and titled steps (" + string.Join(", ", all.Select(t => t.Title)) + ")");
            Check(!ReferenceEquals(GuideStarterTemplates.All()[0], all[0]) && GuideStarterTemplates.Find("builtin-runbook")?.Title == "IT runbook", "each call hands out fresh copies, found by id");
            var runbook = GuideStarterTemplates.Find("builtin-runbook");
            Check(runbook.Steps.Any(x => x.EngineerOnly) && runbook.Steps.Any(x => x.Command.Length > 0) && runbook.StepsFor(GuideVariant.ClientFacing).Count < runbook.Steps.Count,
                  "the IT runbook has commands and an engineer-only rollback step");
            var templates = GuideHost.Templates();
            Check(templates.Take(6).Select(t => t.Id).SequenceEqual(all.Select(t => t.Id)) && templates.Skip(6).All(t => !GuideStarterTemplates.IsBuiltIn(t)) && templates.Count > 6,
                  "the template list has NoCap's own first, then yours (" + templates.Count + ")");

            var mine = GuideHost.CopyToMyTemplates(GuideStarterTemplates.Find("builtin-howto"));
            Check(mine != null && !GuideStarterTemplates.IsBuiltIn(mine) && store.List(templates: true).Any(t => t.Id == mine.Id && t.Title == "How-to guide (my copy)" && t.Steps.Count == 6),
                  "Copy puts an editable copy of a built-in template among your own");
            if (mine != null) store.Delete(mine);

            // a guide from a template: captures fill its steps in order, then go to the end
            var fresh = store.Copy(GuideStarterTemplates.Find("builtin-bug"), asTemplate: false, keepImages: false, title: "Export button does nothing");
            Check(fresh.FromTemplate == "builtin-bug" && fresh.Steps.Count == 6, "a guide started from a built-in template remembers it");
            var w = new GuideWindow(fresh, store, settings, null) { Width = 1100, Height = 760, WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, ShowActivated = false };
            try
            {
                w.Show(); Pump();
                var first = w.AddCapture(SampleImage(400, 260), null, "Sample app");
                Pump();
                Check(first == w.Guide.Steps[0] && w.Guide.Steps.Count == 6 && first.HasImage && first.Title == "Summary" && w.SelectedIndex == 0, "the first capture fills the template's step 1 instead of adding a step");
                var second = w.AddCapture(SampleImage(400, 260), new Point(40, 30), "Sample app");
                Check(second == w.Guide.Steps[1] && second.Markers.Count == 1 && w.Guide.Steps.Count == 6, "the next capture fills step 2, with its marker");
                store.SetImage(w.Guide, w.Guide.Steps[4], SampleImage(200, 120)); // a picture added by hand further down
                var third = w.AddCapture(SampleImage(400, 260), null, "Sample app");
                Check(third == w.Guide.Steps[5], "a capture never fills a step above one that already has its picture (step 6, not 3)");
                var fourth = w.AddCapture(SampleImage(400, 260), null, "Sample app");
                Check(w.Guide.Steps.Count == 7 && fourth == w.Guide.Steps[6] && GuideStore.Load(store.FolderFor(fresh)).Steps.Count(x => x.HasImage) == 5,
                      "once the template's steps are filled, captures are added at the end and saved");
            }
            finally { w.Close(); Pump(); store.Delete(fresh); }

            // the editor's Guide menu starts a guide from a template with its picture
            var oldHook = EditorExtensions.Guides;
            EditorExtensions.Guides = GuideHost.ForEditor();
            var editor = new EditorWindow(SampleImage(330, 200), null, "Template picture", settings, null) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, Width = 1900, Height = 600, ShowActivated = false };
            GuideWindow started = null;
            try
            {
                editor.Show();
                for (int i = 0; i < 4; i++) Pump();
                var entries = editor.GuideMenuEntries();
                var items = entries.Where(e => e.TemplateId != null).ToList();
                Check(entries.Any(e => e.Header && e.Label == "Start from a template with this picture") && items.Count == templates.Count
                      && items.Take(6).Select(e => e.TemplateId).SequenceEqual(all.Select(t => t.Id)) && items.Skip(6).All(e => e.Label.EndsWith("(yours)", StringComparison.Ordinal)),
                      "the editor's Guide menu lists every template, yours marked (" + items.Count + ")");
                int before = store.List(templates: false).Count;
                EditorExtensions.Guides.FromTemplate("builtin-install", editor.BuildContext());
                Pump();
                started = GuideSession.Collector;
                Check(started != null && started.Guide.FromTemplate == "builtin-install" && started.Guide.Steps.Count == 6 && started.Guide.Steps[0].HasImage
                      && started.Guide.Steps[0].Source == "Template picture" && store.List(templates: false).Count == before + 1,
                      "picking one starts that guide with the picture in step 1, collecting the next captures");
                var next = new CaptureResult { Image = SampleImage(300, 200), Region = new System.Drawing.Rectangle(0, 0, 300, 200), Info = new CaptureInfo { AppName = "Installer", Mode = "Region" } };
                Check(GuideSession.TryTake(next, markPointer: false) && started != null && started.Guide.Steps.Count == 6 && started.Guide.Steps[1].HasImage, "and the next capture fills step 2");
            }
            finally
            {
                if (started != null) { GuideSession.SetCollector(started, false); var gone = started.Guide; started.Close(); Pump(); try { store.Delete(gone); } catch { } }
                EditorExtensions.Guides = oldHook;
                editor.DiscardAndClose(); Pump();
            }
        }

        private static void TestEditorGuideButton(GuideWindow w, GuideStore store, AppSettings settings)
        {
            var oldHook = EditorExtensions.Guides;
            EditorExtensions.Guides = GuideHost.ForEditor();
            var info = ToolbarLayout.Find("guide");
            Check(info != null && ToolbarLayout.DefaultRight.Contains("guide"), "the editor toolbar has a Guide button in the built-in layout");
            var editor = new EditorWindow(SampleImage(320, 210), null, "Guide button", settings, null) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, Width = 1900, Height = 600, ShowActivated = false };
            GuideWindow started = null;
            try
            {
                editor.Show();
                for (int i = 0; i < 6; i++) Pump();
                Check(editor.GuideButtonShown && editor.ToolbarItem("guide") is System.Windows.Controls.Button, "the Guide button shows on the editor's toolbar");
                var entries = editor.GuideMenuEntries();
                string labels = string.Join(" | ", entries.Select(e => e.Label ?? "-"));
                Check(entries.Count > 0 && entries[0].Header && entries[0].Label.StartsWith(w.Guide.DisplayTitle.Substring(0, Math.Min(20, w.Guide.DisplayTitle.Length)), StringComparison.Ordinal)
                      && entries.Any(e => e.Label == "Add as step 7") && entries.Any(e => e.Label == "Stop adding new captures as steps")
                      && entries.Any(e => e.Label == "Start a new guide with this picture") && entries.Any(e => e.Label == "All guides and templates..."),
                      "its menu names the open guide and offers step 7, collecting, a new guide and the guides list (" + labels + ")");
                int n = editor.AddToOpenGuide();
                Pump();
                Check(n == 7 && w.Guide.Steps.Count == 7 && w.Guide.Steps[6].Source == "Guide button" && w.PictureSize.Width == 320, "Add as step 7 adds the editor's picture to the open guide (" + n + ")");
                Check(editor.GuideMenuEntries().Any(e => e.Label == "Add as step 8"), "the menu then offers the next step");

                // record a guide from the editor (James, Dec 6: "it should be an option in the editor")
                var rec = editor.GuideMenuEntries();
                var recordEntry = rec.FirstOrDefault(e => e.Label != null && e.Label.StartsWith("Record a guide", StringComparison.Ordinal));
                Check(recordEntry != null && rec.Any(e => e.Label == "Record more steps into this guide"), "the Guide menu offers Record a guide and Record more steps into this guide");
                if (recordEntry != null)
                {
                    GuideRecordingSession.Quiet = true;
                    try
                    {
                        recordEntry.Run();
                        Pump();
                        Check(GuideRecordingSession.Active && editor.WindowState == WindowState.Minimized, "Record a guide from the editor starts recording and tucks the editor away");
                        Check(editor.GuideMenuEntries().Any(e => e.Label == "Finish recording the guide"), "while recording, the Guide menu offers Finish recording the guide");
                        GuideRecordingSession.Cancel(ask: false);
                        Pump();
                        Check(!GuideRecordingSession.Active && editor.WindowState == WindowState.Normal, "throwing the recording away brings the editor back");
                    }
                    finally { if (GuideRecordingSession.Active) GuideRecordingSession.Cancel(ask: false); GuideRecordingSession.Quiet = false; }
                }

                int before = store.List(templates: false).Count;
                started = GuideHost.NewGuideFromEditor(editor.BuildContext());
                Pump();
                Check(started != null && started != w && started.Guide.Steps.Count == 1 && !started.Collecting && GuideSession.Collector == w
                      && store.List(templates: false).Count == before + 1, "Start a new guide with this picture makes a one-step guide that doesn't take later captures");
            }
            finally
            {
                if (started != null) { var gone = started.Guide; started.Close(); Pump(); try { store.Delete(gone); } catch { } }
                EditorExtensions.Guides = oldHook;
                editor.DiscardAndClose(); Pump();
            }
            EditorExtensions.Guides = null;
            var bare = new EditorWindow(SampleImage(120, 80), null, "No guides", settings, null) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, ShowActivated = false };
            try { bare.Show(); Pump(); Check(!bare.GuideButtonShown && bare.GuideMenuEntries().Count == 0, "without the guide builder (editor on its own) the Guide button stays hidden"); }
            finally { EditorExtensions.Guides = oldHook; bare.DiscardAndClose(); Pump(); }
        }

        private static void TestGuideWindows(GuideStore store, AppSettings settings)
        {
            string images = Path.Combine(_dir, "images");
            Directory.CreateDirectory(images);
            var g = store.List(templates: false).First(x => x.Title == "Join a workstation to the domain");
            var oldRedact = EditorExtensions.SmartRedact;
            foreach (var theme in new[] { ThemeManager.Dark, ThemeManager.Light })
            {
                ThemeManager.Apply(theme);
                var w = new GuideWindow(GuideStore.Load(store.FolderFor(g)), store, settings, null) { Width = 1180, Height = 800, WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, ShowActivated = false };
                w.Show(); w.Left = -20000; Pump();
                var shot = Render(w);
                Check(shot.PixelWidth >= 900 && shot.PixelHeight >= 560, theme + " guide builder opens and renders (" + shot.PixelWidth + " x " + shot.PixelHeight + ")");
                Check(w.RowCount == w.Guide.Steps.Count && w.RowCount >= 4 && w.SelectedIndex == 0 && w.PictureSize.Width == 900 && w.RowTitle(0) == "Open System Properties", theme + " guide builder lists the steps and shows step 1's picture");
                if (theme == ThemeManager.Dark) Save(shot, Path.Combine(images, "guide-builder.png"));

                if (theme == ThemeManager.Dark)
                {
                    // steps mode: a capture taken while collecting becomes the next step with a marker
                    GuideSession.SetCollector(w, true);
                    Check(w.Collecting && GuideSession.Collector == w && GuideSession.Target == w, "Add captures as steps makes this guide collect");
                    var r = new CaptureResult { Image = SampleImage(400, 300), Region = new System.Drawing.Rectangle(0, 0, 400, 300), Info = new CaptureInfo { AppName = "Server Manager", Mode = "Region" } };
                    bool taken = GuideSession.TryTake(r, markPointer: false);
                    Pump();
                    Check(taken && w.Guide.Steps.Count == 5 && w.SelectedIndex == 4 && w.Guide.Steps[4].Source == "Server Manager" && w.PictureSize.Width == 400, "a capture while collecting is added as step 5 and selected");
                    Check(File.Exists(store.ImagePath(w.Guide, w.Guide.Steps[4])) && GuideStore.Load(store.FolderFor(w.Guide)).Steps.Count == 5, "the new step is saved straight away");
                    w.SetMarker(new Point(120, 80), add: false);
                    w.HideArea(new Rect(10, 10, 60, 20));
                    Check(w.Guide.Steps[4].Markers.Count == 1 && w.Guide.Steps[4].Markers[0].X == 120 && w.Guide.Steps[4].Hidden.Count == 1, "placing a marker and hiding an area on the picture");
                    w.SetMarker(new Point(90, 80), add: true);
                    var original = w.Selected.Markers[0];
                    w.MoveMarker(original, new Point(500, -10));
                    w.SaveNow();
                    var reopened = GuideStore.Load(store.FolderFor(w.Guide)).Steps[4];
                    Check(reopened.Markers.Count == 2 && reopened.Markers[0].X == 399 && reopened.Markers[0].Y == 0 &&
                        reopened.Markers[1].X == 90 && reopened.Hidden[0].Fill == GuideBox.Surrounding,
                        "moving a marker clamps it to the picture, keeps the other marker and saves the cover mode");

                    // reorder, duplicate and delete through the window
                    var moved = w.Selected;
                    w.MoveSelected(-4);
                    Check(w.Guide.Steps[0] == moved && w.SelectedIndex == 0 && w.RowCount == 5, "moving the selected step to the top (Alt+Up)");
                    w.MoveStep(0, 4);
                    Check(w.Guide.Steps[4] == moved, "moving it back to the end (drag)");
                    var dup = w.DuplicateSelected();
                    Check(dup != null && w.Guide.Steps.Count == 6 && w.SelectedIndex == 5 && w.RowCount == 6, "duplicating a step");
                    w.DeleteSelected(ask: false);
                    Check(w.Guide.Steps.Count == 5 && w.RowCount == 5, "deleting a step");

                    // the editor saving a step picture refreshes the step
                    var step = w.Guide.Steps[4];
                    w.Select(step);
                    ImageFiles.Write(SampleImage(500, 320), store.ImagePath(w.Guide, step), 90);
                    GuideSession.ImageSaved(store.ImagePath(w.Guide, step));
                    Check(w.PictureSize.Width == 500, "saving the step's picture in the editor updates the step");

                    // auto-redact uses the smart redact hook (faked here: OCR isn't on every CI image)
                    EditorExtensions.SmartRedact = img => Task.FromResult<IList<Rect>>(new List<Rect> { new Rect(30, 40, 50, 12) });
                    var redact = w.AutoRedactAsync(new[] { step });
                    Wait(redact);
                    Check(redact.Result == 1 && step.Hidden.Any(b => b.X == 28 && b.Width == 54), "Hide client details hides what smart redact finds");
                    EditorExtensions.SmartRedact = oldRedact;

                    // editor Send to goes to the collecting guide
                    GuideHost.AddFromEditor(new EditorContext { Image = SampleImage(300, 200), Title = "Edited capture" });
                    Check(w.Guide.Steps.Count == 6 && w.Guide.Steps[5].Source == "Edited capture", "editor Send to > Add as a guide step adds the editor's picture");

                    // v0.1.27: the editor toolbar's Guide button
                    TestEditorGuideButton(w, store, settings);

                    // export from the window
                    string out1 = Path.Combine(WorkDir("guides"), "from-window.docx");
                    w.Export(GuideWindow.ExportFormat.Word, GuideVariant.ClientFacing, out1);
                    Check(new FileInfo(out1).Length > 1000, "exporting from the builder writes the file");
                    string out2 = Path.Combine(WorkDir("guides"), "from-window.pdf");
                    w.Export(GuideWindow.ExportFormat.Pdf, GuideVariant.Engineering, out2);
                    Check(File.Exists(out2) && File.ReadAllText(out2).StartsWith("%PDF-", StringComparison.Ordinal), "exporting a PDF from the builder writes the file");

                    GuideSession.SetCollector(w, false);
                    Check(!w.Collecting && GuideSession.Collector == null && !GuideSession.TryTake(r, false), "turning collecting off sends captures the usual way again");
                }
                w.Close();
                Pump();
                Check(!GuideSession.Windows.Contains(w), theme + " closing the builder forgets the window");
            }
            ThemeManager.Apply(ThemeManager.Dark);
            Check(GuideStore.Load(store.FolderFor(g)).Steps.Count == 7, "closing the builder keeps every change");

            var home = new GuidesHomeWindow { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, ShowActivated = false };
            home.Show(); Pump();
            Check(home.GuideCount >= 1 && home.TemplateCount >= 1 && home.BuiltInTemplateCount == 6 && Render(home).PixelWidth > 500, "the guides window lists guides, your templates and NoCap's own (" + home.GuideCount + ", " + home.TemplateCount + ", " + home.BuiltInTemplateCount + ")");
            home.Close();
            Pump();
        }
    }
}
