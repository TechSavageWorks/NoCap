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
    }
}
