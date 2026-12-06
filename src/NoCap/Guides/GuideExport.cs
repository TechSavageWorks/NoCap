using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Media.Imaging;

namespace NoCap.Guides
{
    /// <summary>One step as it is exported: its number in this variant and its finished picture (markers and hidden areas drawn in).</summary>
    internal sealed class ExportStep
    {
        public int Number;
        public GuideStep Step;
        public byte[] Png;          // null for a text-only step
        public int Width, Height;   // pixels
    }

    /// <summary>
    /// Writes a guide as a PDF (<see cref="GuidePdf"/>), a Word document (OOXML written directly, Calibri, Consolas command blocks), a self-contained
    /// interactive HTML checklist (Slate look, images as data URIs, no outside resources) or Markdown with an images folder.
    /// </summary>
    internal static partial class GuideExport
    {
        public static string VariantName(GuideVariant v) => v == GuideVariant.ClientFacing ? "Client-facing version" : "Engineering version";

        /// <summary>Numbers the steps this variant shows and renders their pictures.</summary>
        public static List<ExportStep> Prepare(Guide g, GuideStore store, GuideVariant v)
        {
            var list = new List<ExportStep>();
            int n = 0;
            foreach (var s in g.StepsFor(v))
            {
                var e = new ExportStep { Number = ++n, Step = s };
                var img = store?.LoadImage(g, s);
                if (img != null)
                {
                    var done = GuideRender.Render(img, s, e.Number);
                    e.Png = GuideRender.Png(done);
                    e.Width = done.PixelWidth; e.Height = done.PixelHeight;
                }
                list.Add(e);
            }
            return list;
        }

        public static string StepHeading(ExportStep e) =>
            "Step " + e.Number + (string.IsNullOrWhiteSpace(e.Step.Title) ? "" : ". " + e.Step.Title.Trim());

        private static readonly Regex InlineCode = new Regex("`([^`\\r\\n]+)`", RegexOptions.CultureInvariant);

        /// <summary>Paragraphs of a text field (split on blank lines), each a list of lines.</summary>
        internal static List<List<string>> Paragraphs(string text)
        {
            var result = new List<List<string>>();
            if (string.IsNullOrWhiteSpace(text)) return result;
            foreach (var block in Regex.Split(text.Replace("\r\n", "\n").Trim(), "\n[ \t]*\n"))
            {
                var lines = block.Split('\n').Select(l => l.TrimEnd()).ToList();
                if (lines.Any(l => l.Length > 0)) result.Add(lines);
            }
            return result;
        }

        internal static string Lines(string text) => (text ?? "").Replace("\r\n", "\n").TrimEnd('\n', ' ', '\t');

        // ======================= Word =======================

        public static void WriteDocx(Guide g, GuideVariant v, IList<ExportStep> steps, string path)
        {
            string temp = path + ".tmp";
            using (var fs = File.Create(temp)) WriteDocx(g, v, steps, fs);
            if (File.Exists(path)) File.Delete(path);
            File.Move(temp, path);
        }

        public static void WriteDocx(Guide g, GuideVariant v, IList<ExportStep> steps, Stream output)
        {
            using (var zip = new ZipArchive(output, ZipArchiveMode.Create, true))
            {
                var images = steps.Where(s => s.Png != null).ToList();
                var brand = g.Branding;
                Entry(zip, "[Content_Types].xml",
                    "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                    "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">" +
                    "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>" +
                    "<Default Extension=\"xml\" ContentType=\"application/xml\"/>" +
                    "<Default Extension=\"png\" ContentType=\"image/png\"/>" +
                    "<Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/>" +
                    "<Override PartName=\"/word/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.styles+xml\"/>" +
                    "<Override PartName=\"/word/settings.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.settings+xml\"/>" +
                    (brand == null ? "" : BrandPartType("header") + BrandPartType("footer")) +
                    "<Override PartName=\"/docProps/core.xml\" ContentType=\"application/vnd.openxmlformats-package.core-properties+xml\"/>" +
                    "<Override PartName=\"/docProps/app.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.extended-properties+xml\"/>" +
                    "</Types>");
                Entry(zip, "_rels/.rels",
                    "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                    "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                    "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"word/document.xml\"/>" +
                    "<Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/package/2006/relationships/metadata/core-properties\" Target=\"docProps/core.xml\"/>" +
                    "<Relationship Id=\"rId3\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/extended-properties\" Target=\"docProps/app.xml\"/>" +
                    "</Relationships>");
                string now = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
                Entry(zip, "docProps/core.xml",
                    "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                    "<cp:coreProperties xmlns:cp=\"http://schemas.openxmlformats.org/package/2006/metadata/core-properties\" xmlns:dc=\"http://purl.org/dc/elements/1.1/\" xmlns:dcterms=\"http://purl.org/dc/terms/\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\">" +
                    "<dc:title>" + X(g.DisplayTitle) + "</dc:title><dc:subject>" + X(VariantName(v)) + "</dc:subject>" +
                    "<dcterms:created xsi:type=\"dcterms:W3CDTF\">" + now + "</dcterms:created><dcterms:modified xsi:type=\"dcterms:W3CDTF\">" + now + "</dcterms:modified>" +
                    "</cp:coreProperties>");
                Entry(zip, "docProps/app.xml",
                    "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                    "<Properties xmlns=\"http://schemas.openxmlformats.org/officeDocument/2006/extended-properties\"><Application>NoCap " + X(AppPaths.CurrentVersionText) + "</Application></Properties>");
                Entry(zip, "word/settings.xml",
                    "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                    "<w:settings xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:defaultTabStop w:val=\"720\"/>" +
                    "<w:compat><w:compatSetting w:name=\"compatibilityMode\" w:uri=\"http://schemas.microsoft.com/office/word\" w:val=\"15\"/></w:compat></w:settings>");
                Entry(zip, "word/styles.xml", brand == null ? Styles : WordFont(Regex.Replace(Styles, "1765C5|52657D",
                    m => (m.Value == "1765C5" ? brand.PrimaryHex : brand.SecondaryHex).Substring(1)), brand));

                var rels = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                    "<Relationship Id=\"rIdStyles\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/>" +
                    "<Relationship Id=\"rIdSettings\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/settings\" Target=\"settings.xml\"/>");
                foreach (var e in images)
                {
                    rels.Append("<Relationship Id=\"rIdImg" + e.Number + "\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/image\" Target=\"media/step" + e.Number + ".png\"/>");
                    var entry = zip.CreateEntry("word/media/step" + e.Number + ".png", CompressionLevel.NoCompression); // PNG is already compressed
                    using (var s = entry.Open()) s.Write(e.Png, 0, e.Png.Length);
                }
                if (brand != null) WordBranding(zip, rels, brand);
                rels.Append("</Relationships>");
                Entry(zip, "word/_rels/document.xml.rels", rels.ToString());
                Entry(zip, "word/document.xml", DocumentXml(g, v, steps));
            }
        }

        private static void Entry(ZipArchive zip, string name, string text)
        {
            var e = zip.CreateEntry(name, CompressionLevel.Optimal);
            using (var s = e.Open())
            {
                var bytes = new UTF8Encoding(false).GetBytes(text);
                s.Write(bytes, 0, bytes.Length);
            }
        }

        private const string Styles =
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<w:styles xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\">" +
            "<w:docDefaults><w:rPrDefault><w:rPr><w:rFonts w:ascii=\"Calibri\" w:hAnsi=\"Calibri\" w:eastAsia=\"Calibri\" w:cs=\"Calibri\"/><w:color w:val=\"182638\"/><w:sz w:val=\"22\"/><w:szCs w:val=\"22\"/><w:lang w:val=\"en-US\"/></w:rPr></w:rPrDefault>" +
            "<w:pPrDefault><w:pPr><w:spacing w:after=\"120\" w:line=\"264\" w:lineRule=\"auto\"/></w:pPr></w:pPrDefault></w:docDefaults>" +
            "<w:style w:type=\"paragraph\" w:default=\"1\" w:styleId=\"Normal\"><w:name w:val=\"Normal\"/><w:qFormat/></w:style>" +
            "<w:style w:type=\"paragraph\" w:styleId=\"Title\"><w:name w:val=\"Title\"/><w:basedOn w:val=\"Normal\"/><w:next w:val=\"Normal\"/><w:qFormat/><w:pPr><w:spacing w:after=\"60\"/></w:pPr><w:rPr><w:b/><w:sz w:val=\"48\"/><w:szCs w:val=\"48\"/></w:rPr></w:style>" +
            "<w:style w:type=\"paragraph\" w:styleId=\"Subtitle\"><w:name w:val=\"Subtitle\"/><w:basedOn w:val=\"Normal\"/><w:next w:val=\"Normal\"/><w:qFormat/><w:pPr><w:spacing w:after=\"240\"/></w:pPr><w:rPr><w:color w:val=\"52657D\"/></w:rPr></w:style>" +
            "<w:style w:type=\"paragraph\" w:styleId=\"Heading1\"><w:name w:val=\"heading 1\"/><w:basedOn w:val=\"Normal\"/><w:next w:val=\"Normal\"/><w:qFormat/><w:pPr><w:keepNext/><w:spacing w:before=\"360\" w:after=\"120\"/><w:outlineLvl w:val=\"0\"/></w:pPr><w:rPr><w:b/><w:sz w:val=\"32\"/><w:szCs w:val=\"32\"/></w:rPr></w:style>" +
            "<w:style w:type=\"paragraph\" w:styleId=\"Heading2\"><w:name w:val=\"heading 2\"/><w:basedOn w:val=\"Normal\"/><w:next w:val=\"Normal\"/><w:qFormat/><w:pPr><w:keepNext/><w:pBdr><w:top w:val=\"single\" w:sz=\"4\" w:space=\"8\" w:color=\"D4DCE8\"/></w:pBdr><w:spacing w:before=\"360\" w:after=\"120\"/><w:outlineLvl w:val=\"1\"/></w:pPr><w:rPr><w:b/><w:color w:val=\"1765C5\"/><w:sz w:val=\"28\"/><w:szCs w:val=\"28\"/></w:rPr></w:style>" +
            "<w:style w:type=\"paragraph\" w:customStyle=\"1\" w:styleId=\"NcLabel\"><w:name w:val=\"NoCap Label\"/><w:basedOn w:val=\"Normal\"/><w:pPr><w:keepNext/><w:spacing w:before=\"120\" w:after=\"40\"/></w:pPr><w:rPr><w:b/><w:color w:val=\"52657D\"/><w:sz w:val=\"18\"/><w:szCs w:val=\"18\"/></w:rPr></w:style>" +
            "<w:style w:type=\"paragraph\" w:customStyle=\"1\" w:styleId=\"NcCode\"><w:name w:val=\"NoCap Command\"/><w:basedOn w:val=\"Normal\"/><w:pPr><w:pBdr><w:top w:val=\"single\" w:sz=\"4\" w:space=\"4\" w:color=\"D4DCE8\"/><w:left w:val=\"single\" w:sz=\"4\" w:space=\"4\" w:color=\"D4DCE8\"/><w:bottom w:val=\"single\" w:sz=\"4\" w:space=\"4\" w:color=\"D4DCE8\"/><w:right w:val=\"single\" w:sz=\"4\" w:space=\"4\" w:color=\"D4DCE8\"/></w:pBdr><w:shd w:val=\"clear\" w:color=\"auto\" w:fill=\"F2F5F9\"/><w:spacing w:after=\"160\" w:line=\"240\" w:lineRule=\"auto\"/><w:ind w:left=\"96\" w:right=\"96\"/></w:pPr><w:rPr><w:rFonts w:ascii=\"Consolas\" w:hAnsi=\"Consolas\" w:eastAsia=\"Consolas\" w:cs=\"Consolas\"/><w:noProof/><w:sz w:val=\"19\"/><w:szCs w:val=\"19\"/></w:rPr></w:style>" +
            "<w:style w:type=\"paragraph\" w:customStyle=\"1\" w:styleId=\"NcNote\"><w:name w:val=\"NoCap Engineer Note\"/><w:basedOn w:val=\"Normal\"/><w:pPr><w:pBdr><w:left w:val=\"single\" w:sz=\"18\" w:space=\"8\" w:color=\"1765C5\"/></w:pBdr><w:shd w:val=\"clear\" w:color=\"auto\" w:fill=\"E3EEFC\"/><w:ind w:left=\"160\"/></w:pPr></w:style>" +
            "<w:style w:type=\"paragraph\" w:customStyle=\"1\" w:styleId=\"NcFigure\"><w:name w:val=\"NoCap Figure\"/><w:basedOn w:val=\"Normal\"/><w:pPr><w:spacing w:before=\"120\" w:after=\"240\"/></w:pPr></w:style>" +
            "<w:style w:type=\"character\" w:customStyle=\"1\" w:styleId=\"NcInlineCode\"><w:name w:val=\"NoCap Inline Code\"/><w:rPr><w:rFonts w:ascii=\"Consolas\" w:hAnsi=\"Consolas\" w:cs=\"Consolas\"/><w:shd w:val=\"clear\" w:color=\"auto\" w:fill=\"F2F5F9\"/></w:rPr></w:style>" +
            "</w:styles>";

        private const long EmuPerPixel = 9525, MaxWidthEmu = 5943600, MaxHeightEmu = 6400800; // 6.5 x 7 inches

        private static string DocumentXml(Guide g, GuideVariant v, IList<ExportStep> steps)
        {
            var b = new StringBuilder();
            b.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
            b.Append("<w:document ").Append(WordNamespaces).Append("><w:body>");
            Para(b, "Title", g.DisplayTitle);
            Para(b, "Subtitle", VariantName(v) + "  |  " + (steps.Count == 1 ? "1 step" : steps.Count + " steps"));
            foreach (var p in Paragraphs(g.Summary)) RichPara(b, null, p);

            if (steps.Count > 0)
            {
                Para(b, "Heading1", "Checklist");
                foreach (var e in steps)
                    b.Append("<w:p><w:pPr><w:spacing w:after=\"60\"/><w:ind w:left=\"360\" w:hanging=\"360\"/></w:pPr>")
                     .Append("<w:r><w:rPr><w:rFonts w:ascii=\"Segoe UI Symbol\" w:hAnsi=\"Segoe UI Symbol\"/></w:rPr><w:t xml:space=\"preserve\">☐ </w:t></w:r>")
                     .Append(Run(StepHeading(e) + (v == GuideVariant.Engineering && e.Step.EngineerOnly ? " (engineer only)" : ""))).Append("</w:p>");
                Para(b, "Heading1", "Steps");
            }

            foreach (var e in steps)
            {
                var s = e.Step;
                b.Append("<w:p><w:pPr><w:pStyle w:val=\"Heading2\"/></w:pPr>").Append(Run(StepHeading(e)));
                if (v == GuideVariant.Engineering && s.EngineerOnly) b.Append("<w:r><w:rPr><w:b w:val=\"0\"/><w:color w:val=\"52657D\"/><w:sz w:val=\"20\"/></w:rPr><w:t xml:space=\"preserve\">  (engineer only)</w:t></w:r>");
                b.Append("</w:p>");
                foreach (var p in Paragraphs(s.Text)) RichPara(b, null, p);
                if (s.ShowsCommand(v))
                {
                    Para(b, "NcLabel", s.CommandEngineerOnly ? "Command (engineer only)" : "Command");
                    b.Append("<w:p><w:pPr><w:pStyle w:val=\"NcCode\"/></w:pPr>");
                    var lines = Lines(s.Command).Split('\n');
                    for (int i = 0; i < lines.Length; i++)
                    {
                        if (i > 0) b.Append("<w:r><w:br/></w:r>");
                        b.Append(Run(lines[i]));
                    }
                    b.Append("</w:p>");
                }
                if (s.ShowsNote(v))
                {
                    var paras = Paragraphs(s.EngineerNote);
                    for (int i = 0; i < paras.Count; i++)
                    {
                        b.Append("<w:p><w:pPr><w:pStyle w:val=\"NcNote\"/></w:pPr>");
                        if (i == 0) b.Append("<w:r><w:rPr><w:b/></w:rPr><w:t xml:space=\"preserve\">Engineer note: </w:t></w:r>");
                        AppendRich(b, paras[i]);
                        b.Append("</w:p>");
                    }
                }
                if (e.Png != null)
                {
                    long cx = e.Width * EmuPerPixel, cy = e.Height * EmuPerPixel;
                    double scale = Math.Min(1.0, Math.Min((double)MaxWidthEmu / cx, (double)MaxHeightEmu / cy));
                    cx = (long)(cx * scale); cy = (long)(cy * scale);
                    int id = 100 + e.Number;
                    b.Append("<w:p><w:pPr><w:pStyle w:val=\"NcFigure\"/></w:pPr>")
                     .Append(WordPicture("rIdImg" + e.Number, id, "step" + e.Number + ".png", "Screenshot for " + StepHeading(e), cx, cy, true))
                     .Append("</w:p>");
                }
            }
            b.Append("<w:sectPr>");
            if (g.Branding != null) b.Append("<w:headerReference w:type=\"default\" r:id=\"rIdBrandHeader\"/><w:footerReference w:type=\"default\" r:id=\"rIdBrandFooter\"/>");
            b.Append("<w:pgSz w:w=\"12240\" w:h=\"15840\"/><w:pgMar w:top=\"1080\" w:right=\"1080\" w:bottom=\"1080\" w:left=\"1080\" w:header=\"")
             .Append(g.Branding == null ? "720" : "360").Append("\" w:footer=\"720\" w:gutter=\"0\"/></w:sectPr>");
            b.Append("</w:body></w:document>");
            return b.ToString();
        }

        private static void Para(StringBuilder b, string style, string text) =>
            b.Append("<w:p>").Append(style != null ? "<w:pPr><w:pStyle w:val=\"" + style + "\"/></w:pPr>" : "").Append(Run(text)).Append("</w:p>");

        private static void RichPara(StringBuilder b, string style, List<string> lines)
        {
            b.Append("<w:p>").Append(style != null ? "<w:pPr><w:pStyle w:val=\"" + style + "\"/></w:pPr>" : "");
            AppendRich(b, lines);
            b.Append("</w:p>");
        }

        /// <summary>Lines joined with breaks; `inline code` in Consolas.</summary>
        private static void AppendRich(StringBuilder b, List<string> lines)
        {
            for (int i = 0; i < lines.Count; i++)
            {
                if (i > 0) b.Append("<w:r><w:br/></w:r>");
                int at = 0;
                foreach (Match m in InlineCode.Matches(lines[i]))
                {
                    if (m.Index > at) b.Append(Run(lines[i].Substring(at, m.Index - at)));
                    b.Append("<w:r><w:rPr><w:rStyle w:val=\"NcInlineCode\"/></w:rPr>").Append(T(m.Groups[1].Value)).Append("</w:r>");
                    at = m.Index + m.Length;
                }
                if (at < lines[i].Length) b.Append(Run(lines[i].Substring(at)));
            }
        }

        private static string Run(string text) => "<w:r>" + T(text) + "</w:r>";

        /// <summary>Text with tabs as w:tab (inside a run).</summary>
        private static string T(string text)
        {
            var parts = (text ?? "").Split('\t');
            var sb = new StringBuilder();
            for (int i = 0; i < parts.Length; i++)
            {
                if (i > 0) sb.Append("<w:tab/>");
                if (parts[i].Length > 0) sb.Append("<w:t xml:space=\"preserve\">").Append(X(parts[i])).Append("</w:t>");
            }
            return sb.ToString();
        }

        /// <summary>XML-escaped text with characters XML can't hold removed.</summary>
        internal static string X(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(s.Length);
            foreach (char c in s)
            {
                if (c < 0x20 && c != '\t' && c != '\n' && c != '\r') continue;
                if (c == 0xFFFE || c == 0xFFFF) continue;
                switch (c)
                {
                    case '&': sb.Append("&amp;"); break;
                    case '<': sb.Append("&lt;"); break;
                    case '>': sb.Append("&gt;"); break;
                    case '"': sb.Append("&quot;"); break;
                    case '\'': sb.Append("&apos;"); break;
                    default: sb.Append(c); break;
                }
            }
            return sb.ToString();
        }

        // ======================= HTML checklist =======================

        private static string H(string s) => System.Net.WebUtility.HtmlEncode(s ?? "");

        private static string HtmlRich(List<string> lines) =>
            string.Join("<br>", lines.Select(l => InlineCode.Replace(H(l), m => "<code>" + m.Groups[1].Value + "</code>")));

        public static string Html(Guide g, GuideVariant v, IList<ExportStep> steps)
        {
            var b = new StringBuilder();
            b.Append("<!DOCTYPE html>\n<html lang=\"en\">\n<head>\n<meta charset=\"utf-8\">\n<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">\n");
            b.Append("<meta name=\"generator\" content=\"NoCap ").Append(H(AppPaths.CurrentVersionText)).Append("\">\n");
            b.Append("<title>").Append(H(g.DisplayTitle)).Append("</title>\n<style>\n").Append(Css);
            if (g.Branding != null) b.Append(BrandCss(g.Branding));
            b.Append("</style>\n</head>\n<body>\n<header class=\"top\">\n");
            if (g.Branding != null) HtmlBrandHeader(b, g.Branding);
            b.Append("<p class=\"kicker\">").Append(H(VariantName(v))).Append("</p>\n<h1>").Append(H(g.DisplayTitle)).Append("</h1>\n");
            foreach (var p in Paragraphs(g.Summary)) b.Append("<p class=\"summary\">").Append(HtmlRich(p)).Append("</p>\n");
            b.Append("<div class=\"progress\" role=\"group\" aria-label=\"Progress\"><div class=\"bar\"><span id=\"fill\"></span></div>")
             .Append("<span id=\"count\" aria-live=\"polite\">0 of ").Append(steps.Count).Append(" done</span>")
             .Append("<button type=\"button\" id=\"reset\" class=\"quiet\">Reset</button></div>\n</header>\n<main>\n<ol class=\"steps\">\n");
            foreach (var e in steps)
            {
                var s = e.Step;
                string id = "step-" + e.Number;
                b.Append("<li class=\"step\" id=\"").Append(id).Append("\">\n<label class=\"head\"><input type=\"checkbox\" class=\"done\" data-step=\"").Append(H(s.Id)).Append("\">")
                 .Append("<span class=\"num\">").Append(e.Number).Append("</span><span class=\"title\">")
                 .Append(H(string.IsNullOrWhiteSpace(s.Title) ? "Step " + e.Number : s.Title.Trim())).Append("</span>");
                if (v == GuideVariant.Engineering && s.EngineerOnly) b.Append("<span class=\"tag\">Engineer only</span>");
                b.Append("</label>\n<div class=\"body\">\n");
                foreach (var p in Paragraphs(s.Text)) b.Append("<p>").Append(HtmlRich(p)).Append("</p>\n");
                if (s.ShowsCommand(v))
                {
                    b.Append("<div class=\"cmd\"><div class=\"cmdhead\"><span>").Append(s.CommandEngineerOnly ? "Command (engineer only)" : "Command")
                     .Append("</span><button type=\"button\" class=\"copy\">Copy</button></div><pre><code>").Append(H(Lines(s.Command))).Append("</code></pre></div>\n");
                }
                if (s.ShowsNote(v))
                {
                    b.Append("<div class=\"note\"><strong>Engineer note</strong>");
                    foreach (var p in Paragraphs(s.EngineerNote)) b.Append("<p>").Append(HtmlRich(p)).Append("</p>");
                    b.Append("</div>\n");
                }
                if (e.Png != null)
                    b.Append("<figure><img alt=\"Screenshot for step ").Append(e.Number).Append("\" width=\"").Append(e.Width).Append("\" height=\"").Append(e.Height)
                     .Append("\" src=\"data:image/png;base64,").Append(Convert.ToBase64String(e.Png)).Append("\"></figure>\n");
                b.Append("</div>\n</li>\n");
            }
            b.Append("</ol>\n</main>\n<footer>").Append(string.IsNullOrWhiteSpace(g.Branding?.Footer) ? "Made with NoCap" : H(g.Branding.Footer))
             .Append("</footer>\n<script>\n").Append(Script.Replace("__KEY__", "nocap-guide-" + g.Id)).Append("</script>\n</body>\n</html>\n");
            return b.ToString();
        }

        private const string Css =
":root{--ground:#0d1119;--panel:#151d29;--raised:#192334;--line:#273348;--text:#e6edf8;--muted:#99a9bf;--accent:#1765c5;--accent-text:#6eabff;--soft:#16294a;color-scheme:dark}\n" +
"@media (prefers-color-scheme: light){:root{--ground:#eef2f7;--panel:#ffffff;--raised:#f5f7fb;--line:#d4dce8;--text:#182638;--muted:#52657d;--accent-text:#1765c5;--soft:#e3eefc;color-scheme:light}}\n" +
"*{box-sizing:border-box}html{background:var(--ground)}\n" +
"body{margin:0 auto;max-width:980px;padding:32px 24px 48px;color:var(--text);font:15px/1.55 \"Segoe UI\",system-ui,-apple-system,sans-serif}\n" +
".top{position:sticky;top:0;z-index:2;background:var(--ground);padding:8px 0 16px;border-bottom:1px solid var(--line);margin-bottom:24px}\n" +
".kicker{margin:0;color:var(--accent-text);font-size:12px;font-weight:600;letter-spacing:.06em;text-transform:uppercase}\n" +
"h1{margin:4px 0 8px;font-size:28px;line-height:1.25}.summary{margin:0 0 8px;color:var(--muted)}\n" +
".progress{display:flex;align-items:center;gap:12px;margin-top:12px}.bar{flex:1;height:8px;border-radius:4px;background:var(--raised);border:1px solid var(--line);overflow:hidden}\n" +
"#fill{display:block;height:100%;width:0;background:var(--accent);transition:width .2s}#count{color:var(--muted);font-size:13px;min-width:90px;text-align:right}\n" +
"button{font:inherit;font-size:13px;color:var(--text);background:var(--raised);border:1px solid var(--line);border-radius:6px;padding:4px 12px;cursor:pointer}\n" +
"button:hover{border-color:var(--accent-text)}button:focus-visible,input:focus-visible{outline:2px solid var(--accent-text);outline-offset:2px}\n" +
".steps{list-style:none;margin:0;padding:0;display:flex;flex-direction:column;gap:16px}\n" +
".step{background:var(--panel);border:1px solid var(--line);border-radius:8px;overflow:hidden}\n" +
".head{display:flex;align-items:center;gap:12px;padding:14px 16px;cursor:pointer;border-bottom:1px solid var(--line)}\n" +
".head input{width:20px;height:20px;accent-color:var(--accent);margin:0;flex:none}\n" +
".num{flex:none;display:inline-flex;align-items:center;justify-content:center;width:28px;height:28px;border-radius:50%;background:var(--accent);color:#fff;font-weight:700;font-size:13px}\n" +
".title{font-weight:600;font-size:16px;flex:1}.tag{font-size:11px;font-weight:600;color:var(--accent-text);background:var(--soft);border-radius:4px;padding:2px 8px}\n" +
".body{padding:4px 16px 16px 72px}.body p{margin:10px 0}\n" +
"code{font-family:Consolas,\"Cascadia Mono\",monospace;font-size:13px;background:var(--raised);border:1px solid var(--line);border-radius:4px;padding:0 4px}\n" +
".cmd{margin:12px 0;border:1px solid var(--line);border-radius:6px;overflow:hidden;background:var(--raised)}\n" +
".cmdhead{display:flex;justify-content:space-between;align-items:center;padding:4px 8px 4px 12px;border-bottom:1px solid var(--line);color:var(--muted);font-size:12px;font-weight:600}\n" +
".cmd pre{margin:0;padding:12px;overflow:auto}.cmd pre code{border:0;padding:0;background:none;white-space:pre}\n" +
".note{margin:12px 0;padding:8px 12px;border-left:3px solid var(--accent);background:var(--soft);border-radius:0 6px 6px 0}.note p{margin:4px 0 0}\n" +
"figure{margin:12px 0 0}figure img{max-width:100%;height:auto;border:1px solid var(--line);border-radius:6px;display:block}\n" +
".step.checked .title{text-decoration:line-through;color:var(--muted)}.step.checked .body{opacity:.55}\n" +
"footer{margin-top:32px;color:var(--muted);font-size:12px;text-align:center}\n" +
"@media (max-width:640px){.body{padding-left:16px}}\n" +
"@media print{:root{--ground:#fff;--panel:#fff;--raised:#f5f7fb;--line:#d4dce8;--text:#182638;--muted:#52657d;--accent-text:#1765c5;--soft:#e3eefc}.top{position:static}button,.progress{display:none}.step{break-inside:avoid}.step.checked .body{opacity:1}}\n";

        private const string Script =
"(function(){var key='__KEY__',boxes=[].slice.call(document.querySelectorAll('input.done')),state={};\n" +
"try{state=JSON.parse(localStorage.getItem(key)||'{}')||{}}catch(e){state={}}\n" +
"function save(){try{localStorage.setItem(key,JSON.stringify(state))}catch(e){}}\n" +
"function update(){var n=0;boxes.forEach(function(b){var li=b.closest('.step');if(b.checked){n++;li.classList.add('checked')}else li.classList.remove('checked')});\n" +
"document.getElementById('fill').style.width=(boxes.length?100*n/boxes.length:0)+'%';document.getElementById('count').textContent=n+' of '+boxes.length+' done'}\n" +
"boxes.forEach(function(b){b.checked=!!state[b.getAttribute('data-step')];b.addEventListener('change',function(){state[b.getAttribute('data-step')]=b.checked;save();update()})});\n" +
"document.getElementById('reset').addEventListener('click',function(){state={};save();boxes.forEach(function(b){b.checked=false});update()});\n" +
"[].slice.call(document.querySelectorAll('button.copy')).forEach(function(btn){btn.addEventListener('click',function(){var text=btn.closest('.cmd').querySelector('code').textContent;\n" +
"function done(){btn.textContent='Copied';setTimeout(function(){btn.textContent='Copy'},1500)}\n" +
"function fallback(){var t=document.createElement('textarea');t.value=text;document.body.appendChild(t);t.select();try{document.execCommand('copy');done()}catch(e){}document.body.removeChild(t)}\n" +
"if(navigator.clipboard&&navigator.clipboard.writeText)navigator.clipboard.writeText(text).then(done,fallback);else fallback()})});\n" +
"update()})();\n";

        public static void WriteHtml(Guide g, GuideVariant v, IList<ExportStep> steps, string path) =>
            File.WriteAllText(path, Html(g, v, steps), new UTF8Encoding(false));

        // ======================= Markdown =======================

        /// <summary>The images folder that goes with a Markdown file: "&lt;name&gt;-images" beside it, spaces as dashes.</summary>
        public static string MarkdownImagesFolder(string mdPath) =>
            Regex.Replace(Path.GetFileNameWithoutExtension(mdPath), @"\s+", "-") + "-images";

        public static string Markdown(Guide g, GuideVariant v, IList<ExportStep> steps, string imagesFolder)
        {
            var b = new StringBuilder();
            var brand = g.Branding;
            if (brand != null)
            {
                // the branding above the title: logo (brand.png in the images folder), company and header line
                if (!string.IsNullOrEmpty(brand.LogoPng)) b.Append("![").Append(MdLine(string.IsNullOrWhiteSpace(brand.Company) ? "Logo" : brand.Company + " logo")).Append("](").Append(imagesFolder).Append("/brand.png)\n\n");
                if (!string.IsNullOrWhiteSpace(brand.Company)) b.Append("**").Append(MdLine(brand.Company)).Append("**").Append(string.IsNullOrWhiteSpace(brand.Header) ? "" : "  \n" + MdLine(brand.Header)).Append("\n\n");
                else if (!string.IsNullOrWhiteSpace(brand.Header)) b.Append(MdLine(brand.Header)).Append("\n\n");
            }
            b.Append("# ").Append(MdLine(g.DisplayTitle)).Append("\n\n_").Append(VariantName(v)).Append("_\n\n");
            foreach (var p in Paragraphs(g.Summary)) b.Append(string.Join("  \n", p)).Append("\n\n");
            if (steps.Count > 0)
            {
                b.Append("## Checklist\n\n");
                foreach (var e in steps) b.Append("- [ ] ").Append(MdLine(StepHeading(e))).Append(v == GuideVariant.Engineering && e.Step.EngineerOnly ? " _(engineer only)_" : "").Append('\n');
                b.Append('\n');
            }
            foreach (var e in steps)
            {
                var s = e.Step;
                b.Append("## ").Append(MdLine(StepHeading(e))).Append(v == GuideVariant.Engineering && s.EngineerOnly ? " _(engineer only)_" : "").Append("\n\n");
                foreach (var p in Paragraphs(s.Text)) b.Append(string.Join("  \n", p)).Append("\n\n");
                if (s.ShowsCommand(v))
                {
                    string code = Lines(s.Command);
                    int ticks = 3;
                    foreach (Match m in Regex.Matches(code, "`+")) ticks = Math.Max(ticks, m.Length + 1);
                    string fence = new string('`', ticks);
                    b.Append("**").Append(s.CommandEngineerOnly ? "Command (engineer only)" : "Command").Append("**\n\n").Append(fence).Append('\n').Append(code).Append('\n').Append(fence).Append("\n\n");
                }
                if (s.ShowsNote(v))
                {
                    var paras = Paragraphs(s.EngineerNote);
                    for (int i = 0; i < paras.Count; i++)
                        b.Append("> ").Append(i == 0 ? "**Engineer note:** " : "").Append(string.Join("  \n> ", paras[i])).Append(i < paras.Count - 1 ? "\n>\n" : "\n");
                    b.Append('\n');
                }
                if (e.Png != null) b.Append("![Screenshot for step ").Append(e.Number).Append("](").Append(imagesFolder).Append("/step-").Append(e.Number.ToString("00")).Append(".png)\n\n");
            }
            if (!string.IsNullOrWhiteSpace(brand?.Footer)) b.Append("---\n\n_").Append(MdLine(brand.Footer)).Append("_\n");
            return b.ToString();
        }

        private static string MdLine(string s) => (s ?? "").Replace("\r", " ").Replace("\n", " ").Trim();

        /// <summary>Writes the .md file and its images folder beside it (step-01.png ...). Returns the images folder.</summary>
        public static string WriteMarkdown(Guide g, GuideVariant v, IList<ExportStep> steps, string mdPath)
        {
            string folderName = MarkdownImagesFolder(mdPath);
            string folder = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(mdPath)), folderName);
            byte[] logo = null;
            try { if (!string.IsNullOrEmpty(g.Branding?.LogoPng)) logo = Convert.FromBase64String(g.Branding.LogoPng); } catch (FormatException) { }
            if (steps.Any(s => s.Png != null) || logo != null)
            {
                Directory.CreateDirectory(folder);
                foreach (var old in Directory.GetFiles(folder, "step-*.png")) { try { File.Delete(old); } catch { } }
                foreach (var e in steps.Where(s => s.Png != null)) File.WriteAllBytes(Path.Combine(folder, "step-" + e.Number.ToString("00") + ".png"), e.Png);
                if (logo != null) File.WriteAllBytes(Path.Combine(folder, "brand.png"), logo);
            }
            File.WriteAllText(mdPath, Markdown(g, v, steps, folderName), new UTF8Encoding(false));
            return folder;
        }
    }
}
