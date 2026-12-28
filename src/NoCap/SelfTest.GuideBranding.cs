using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;
using NoCap.Guides;

namespace NoCap
{
    internal static partial class SelfTest
    {
        private static GuideBranding SampleGuideBrand()
        {
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(0x16, 0x58, 0x55)), null, new Rect(12, 12, 610, 260), 28, 28);
                var pen = new Pen(Brushes.White, 14);
                dc.DrawLine(pen, new Point(88, 196), new Point(164, 70));
                dc.DrawLine(pen, new Point(164, 70), new Point(242, 196));
                dc.DrawLine(pen, new Point(216, 152), new Point(293, 152));
                dc.DrawLine(pen, new Point(309, 196), new Point(378, 78));
                dc.DrawLine(pen, new Point(378, 78), new Point(443, 196));
                dc.DrawLine(pen, new Point(443, 196), new Point(510, 78));
            }
            var image = new RenderTargetBitmap(640, 288, 96, 96, PixelFormats.Pbgra32);
            image.Render(visual);
            using (var stream = new MemoryStream(GuideRender.Png(image)))
                return new GuideBranding { LogoPng = GuideBranding.ImportLogo(stream), Company = "Field & Lab", Header = "Service procedures",
                    Footer = "Field & Lab | Internal copy", Accent = "#165855", Secondary = "#8B4A24" };
        }

        private static void TestGuideBranding()
        {
            var g = new Guide { Title = "A branded guide", Branding = SampleGuideBrand() };
            var reopened = GuideJson.Clone(g);
            var logo = reopened.Branding.ReadLogo();
            Check(logo != null && logo.PixelWidth == 512 && Math.Abs((double)logo.PixelWidth / logo.PixelHeight - 640.0 / 288) < 0.02 &&
                reopened.Branding.Footer == g.Branding.Footer, "company, footer and portable proportional logo survive a guide save");
            for (int n = 0; n < 30; n++) g.Steps.Add(new GuideStep { Title = "Check item " + (n + 1), Text = "Compare the result with the work order." });
            var steps = GuideExport.Prepare(g, null, GuideVariant.Engineering);
            string html = GuideExport.Html(g, GuideVariant.Engineering, steps);
            Check(html.Contains("Field &amp; Lab") && html.Contains("Service procedures") && html.Contains("Internal copy") && html.Contains("--accent:#165855") &&
                html.Contains("#8B4A24") && html.Contains("alt=\"Guide logo\" src=\"data:image/png;base64,"), "HTML escapes the branding and embeds the logo and both colours");
            using (var ms = new MemoryStream())
            {
                GuideExport.WriteDocx(g, GuideVariant.Engineering, steps, ms);
                ms.Position = 0;
                using (var zip = new ZipArchive(ms, ZipArchiveMode.Read))
                {
                    XDocument Read(string part) { using (var s = zip.GetEntry(part).Open()) return XDocument.Load(s); }
                    XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
                    XNamespace r = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
                    var doc = Read("word/document.xml"); var rels = Read("word/_rels/document.xml.rels").Root.Elements().ToList();
                    var header = Read("word/header1.xml"); var footer = Read("word/footer1.xml");
                    Check(new[] { "header", "footer" }.All(kind => {
                        string id = (string)doc.Descendants(w + (kind + "Reference")).Single().Attribute(r + "id");
                        return rels.Any(rel => (string)rel.Attribute("Id") == id && (string)rel.Attribute("Target") == kind + "1.xml") &&
                            Read("[Content_Types].xml").Root.Elements().Any(item => (string)item.Attribute("PartName") == "/word/" + kind + "1.xml");
                    }), "Word links real repeating header and footer parts with the correct content types");
                    var embed = header.Descendants().Attributes(r + "embed").Single().Value;
                    var logoRel = Read("word/_rels/header1.xml.rels").Root.Elements().Single();
                    Check((string)logoRel.Attribute("Id") == embed && zip.GetEntry("word/" + (string)logoRel.Attribute("Target")).Length > 50 &&
                        header.Root.Value.Contains(g.Branding.Company) && header.Root.Value.Contains(g.Branding.Header) && footer.Root.Value.Contains(g.Branding.Footer) &&
                        Read("word/styles.xml").ToString().Contains("165855"), "Word embeds the company logo, header, footer and accent");
                }
            }
            using (var ms = new MemoryStream())
            {
                GuidePdf.Write(g, GuideVariant.Engineering, steps, ms);
                string pdf = Encoding.ASCII.GetString(ms.ToArray());
                int pages = Regex.Matches(pdf, @"/Type /Page\b").Count;
                Check(pages > 1 && Regex.Matches(pdf, "/BrandLogo Do").Count == pages && Regex.Matches(pdf, "/Subtype /Image").Count == 1 &&
                    Regex.Matches(pdf, Regex.Escape(GuidePdf.PdfString(g.Branding.Company))).Count == pages &&
                    Regex.Matches(pdf, Regex.Escape(GuidePdf.PdfString(g.Branding.Header))).Count == pages &&
                    Regex.Matches(pdf, Regex.Escape(GuidePdf.PdfString(g.Branding.Footer))).Count == pages,
                    "every PDF page repeats the company, header and footer and reuses one embedded logo");
            }
            g.Branding.LogoPng = "invalid";
            Check(g.Branding.ReadLogo() == null && GuideExport.Html(g, GuideVariant.Engineering, steps).Contains("Service procedures"),
                "an unreadable stored logo leaves the remaining branding available");
            g.Branding = null;
            Check(!GuideExport.Html(g, GuideVariant.Engineering, steps).Contains("class=\"brand\"") &&
                GuideJson.Read<Guide>("{\"Title\":\"Older guide\"}").Branding == null, "existing unbranded guides keep the original layout");
        }

        /// <summary>Default branding for new guides, the font, the header strip and Markdown branding.</summary>
        private static void TestGuideBrandingDefaults(AppSettings settings, string work)
        {
            var store = new GuideStore(Path.Combine(work, "BrandDefaults", "Guides"), Path.Combine(work, "BrandDefaults", "GuideTemplates"));
            Check(GuideBranding.LoadDefault(store) == null && store.Create("No default yet").Branding == null, "without a default branding, new guides are unbranded");
            var brand = SampleGuideBrand();
            brand.Font = "Georgia";
            GuideBranding.SaveDefault(store, brand);
            Check(File.Exists(GuideBranding.DefaultPath(store)) && !GuideBranding.DefaultPath(store).StartsWith(store.GuidesRoot, StringComparison.OrdinalIgnoreCase),
                "the default branding is kept beside the guides folder, not inside it");
            var made = store.Create("Branded by default");
            var reopened = GuideStore.Load(store.FolderFor(made));
            Check(reopened.Branding != null && reopened.Branding.Company == brand.Company && reopened.Branding.Font == "Georgia" && reopened.Branding.ReadLogo() != null,
                "a new guide gets the default branding, logo and font, and keeps it after a save");
            var fromTemplate = store.Copy(GuideStarterTemplates.Find("builtin-bug"), asTemplate: false, keepImages: false, title: "From a template");
            var asTemplate = store.Copy(made, asTemplate: true, keepImages: false, title: "Template copy");
            var own = new GuideBranding { Company = "Other team" };
            made.Branding = own; store.Save(made);
            var copyOfOwn = store.Copy(made, asTemplate: false, keepImages: false, title: "Copy keeps its own");
            Check(fromTemplate.Branding?.Company == brand.Company && asTemplate.Branding?.Company == brand.Company && copyOfOwn.Branding?.Company == "Other team",
                "a guide from an unbranded template gets the default; a guide's own branding is never replaced");

            var g = new Guide { Title = "Font check", Branding = brand };
            g.Steps.Add(new GuideStep { Title = "Open the panel", Text = "Use the side menu." });
            var steps = GuideExport.Prepare(g, null, GuideVariant.Engineering);
            Check(GuideExport.Html(g, GuideVariant.Engineering, steps).Contains("body{font-family:\"Georgia\""), "HTML uses the branding's font");
            using (var ms = new MemoryStream())
            {
                GuideExport.WriteDocx(g, GuideVariant.Engineering, steps, ms);
                ms.Position = 0;
                using (var zip = new ZipArchive(ms, ZipArchiveMode.Read))
                using (var r = new StreamReader(zip.GetEntry("word/styles.xml").Open()))
                {
                    string styles = r.ReadToEnd();
                    Check(styles.Contains("w:ascii=\"Georgia\"") && !styles.Contains("w:ascii=\"Calibri\"") && styles.Contains("Consolas"), "Word body text uses the branding's font, commands stay Consolas");
                }
            }
            g.Branding = new GuideBranding { Company = "Field & Lab", Font = "x\";}</style><script>" };
            string evil = GuideExport.Html(g, GuideVariant.Engineering, steps);
            int styleEnd = evil.IndexOf("</style>", StringComparison.Ordinal);
            Check(styleEnd >= 0 && evil.IndexOf("</style>", styleEnd + 1, StringComparison.Ordinal) < 0 &&
                evil.IndexOf("<script>", StringComparison.Ordinal) > styleEnd &&
                evil.IndexOf("<script>", StringComparison.Ordinal) == evil.LastIndexOf("<script>", StringComparison.Ordinal),
                "a stray font name can\x27t break out of the HTML style block");
            g.Branding = brand;

            string md = Path.Combine(work, "BrandDefaults", "Branded guide.md");
            string folder = GuideExport.WriteMarkdown(g, GuideVariant.Engineering, steps, md);
            string text = File.ReadAllText(md);
            Check(File.Exists(Path.Combine(folder, "brand.png")) && text.StartsWith("![Field & Lab logo](Branded-guide-images/brand.png)") &&
                text.Contains("**Field & Lab**  \nService procedures") && text.TrimEnd().EndsWith("_Field & Lab | Internal copy_"),
                "Markdown puts the logo, company and header above the title and the footer at the end");
            g.Branding = null;
            Check(!GuideExport.Markdown(g, GuideVariant.Engineering, steps, "x").Contains("brand.png") && GuideExport.Markdown(g, GuideVariant.Engineering, steps, "x").StartsWith("# Font check"),
                "unbranded Markdown is unchanged");

            var w = new GuideWindow(reopened, store, settings, null) { Width = 1000, Height = 700, WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, ShowActivated = false };
            try
            {
                w.Show(); Pump();
                Check(w.BrandStripText == "Field & Lab +logo", "the guide window shows the guide's logo and company beside its title");
                var dlg = w.ShowBrandingDialogForTest();
                try
                {
                    Pump(); Pump();
                    var shot = Render(dlg);
                    var boxes = FindAll<System.Windows.Controls.ComboBox>(dlg);
                    var ticks = FindAll<System.Windows.Controls.CheckBox>(dlg);
                    Check(boxes.Any(c => (c.SelectedItem as string) == "Georgia") && ticks.Any(c => c.IsChecked == true && (c.Content as string) == "Use for every new guide") && shot.PixelHeight > 300,
                        "the branding dialog shows the font and that this guide's branding is the default");
                    string images = Path.Combine(_dir, "images");
                    Directory.CreateDirectory(images);
                    Save(shot, Path.Combine(images, "guide-branding.png"));
                }
                finally { dlg.Close(); Pump(); }
            }
            finally { w.Close(); Pump(); }
            var plain = store.Create("Plain");
            GuideBranding.SaveDefault(store, null);
            Check(GuideBranding.LoadDefault(store) == null && store.Create("After clearing").Branding == null, "clearing the default stops branding new guides");
            plain.Branding = null; store.Save(plain);
            var w2 = new GuideWindow(plain, store, settings, null) { Width = 1000, Height = 700, WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, ShowActivated = false };
            try { w2.Show(); Pump(); Check(w2.BrandStripText == "", "an unbranded guide shows no brand strip"); }
            finally { w2.Close(); Pump(); }
        }
    }
}
