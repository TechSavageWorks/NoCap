using System;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace NoCap.Guides
{
    internal static partial class GuideExport
    {
        private const string WordNamespaces =
            "xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\" " +
            "xmlns:wp=\"http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing\" xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" " +
            "xmlns:pic=\"http://schemas.openxmlformats.org/drawingml/2006/picture\"";
        private const string OfficeRel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/";

        private static string BrandPartType(string kind) => "<Override PartName=\"/word/" + kind +
            "1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml." + kind + "+xml\"/>";

        private static string Relationship(string id, string kind, string path) =>
            "<Relationship Id=\"" + id + "\" Type=\"" + OfficeRel + kind + "\" Target=\"" + path + "\"/>";

        private static string WordPicture(string rel, int id, string name, string description, long cx, long cy, bool border)
        {
            return "<w:r><w:drawing><wp:inline distT=\"0\" distB=\"0\" distL=\"0\" distR=\"0\">" +
                "<wp:extent cx=\"" + cx + "\" cy=\"" + cy + "\"/><wp:docPr id=\"" + id + "\" name=\"" + X(name) + "\" descr=\"" + X(description) + "\"/>" +
                "<wp:cNvGraphicFramePr><a:graphicFrameLocks noChangeAspect=\"1\"/></wp:cNvGraphicFramePr><a:graphic><a:graphicData uri=\"http://schemas.openxmlformats.org/drawingml/2006/picture\"><pic:pic>" +
                "<pic:nvPicPr><pic:cNvPr id=\"" + id + "\" name=\"" + X(name) + "\"/><pic:cNvPicPr/></pic:nvPicPr>" +
                "<pic:blipFill><a:blip r:embed=\"" + rel + "\"/><a:stretch><a:fillRect/></a:stretch></pic:blipFill>" +
                "<pic:spPr><a:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"" + cx + "\" cy=\"" + cy + "\"/></a:xfrm><a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom>" +
                (border ? "<a:ln w=\"9525\"><a:solidFill><a:srgbClr val=\"D4DCE8\"/></a:solidFill></a:ln>" : "") +
                "</pic:spPr></pic:pic></a:graphicData></a:graphic></wp:inline></w:drawing></w:r>";
        }

        private static void WordBranding(ZipArchive zip, StringBuilder rels, GuideBranding brand)
        {
            rels.Append(Relationship("rIdBrandHeader", "header", "header1.xml")).Append(Relationship("rIdBrandFooter", "footer", "footer1.xml"));
            var head = new StringBuilder("<w:hdr ").Append(WordNamespaces).Append("><w:p><w:pPr><w:spacing w:after=\"30\"/></w:pPr>");
            var logo = brand.ReadLogo();
            if (logo != null)
            {
                var png = GuideRender.Png(logo);
                using (var file = zip.CreateEntry("word/media/brand.png", CompressionLevel.NoCompression).Open()) file.Write(png, 0, png.Length);
                Entry(zip, "word/_rels/header1.xml.rels", "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                    Relationship("rIdLogo", "image", "media/brand.png") + "</Relationships>");
                double scale = Math.Min(1, Math.Min(144.0 / logo.PixelWidth, 42.0 / logo.PixelHeight));
                head.Append(WordPicture("rIdLogo", 1, "brand.png", "Guide logo", (long)(logo.PixelWidth * scale * EmuPerPixel),
                    (long)(logo.PixelHeight * scale * EmuPerPixel), false));
                if (!string.IsNullOrWhiteSpace(brand.Company)) head.Append(Run("   "));
            }
            head.Append("<w:r><w:rPr><w:b/><w:color w:val=\"").Append(brand.PrimaryHex.Substring(1)).Append("\"/></w:rPr>")
                .Append(T(brand.Company)).Append("</w:r></w:p>");
            if (!string.IsNullOrWhiteSpace(brand.Header)) Para(head, "NcLabel", brand.Header);
            Entry(zip, "word/header1.xml", head.Append("</w:hdr>").ToString());
            Entry(zip, "word/footer1.xml", "<w:ftr " + WordNamespaces + "><w:p><w:pPr><w:pBdr><w:top w:val=\"single\" w:sz=\"6\" w:space=\"5\" w:color=\"" +
                brand.SecondaryHex.Substring(1) + "\"/></w:pBdr></w:pPr>" + Run(brand.Footer) + "</w:p></w:ftr>");
        }

        /// <summary>The branding's font for the body text (commands stay in Consolas).</summary>
        private static string WordFont(string styles, GuideBranding b) =>
            !b.HasFont ? styles : styles.Replace("w:ascii=\"Calibri\" w:hAnsi=\"Calibri\" w:eastAsia=\"Calibri\" w:cs=\"Calibri\"",
                "w:ascii=\"" + X(b.Font.Trim()) + "\" w:hAnsi=\"" + X(b.Font.Trim()) + "\" w:eastAsia=\"" + X(b.Font.Trim()) + "\" w:cs=\"" + X(b.Font.Trim()) + "\"");

        private static string CssFont(string font) => "\"" + Regex.Replace(font.Trim(), "[\"\\\\<>;{}]", "") + "\"";

        private static string BrandCss(GuideBranding b)
        {
            var c = GuideRender.Opaque(b.PrimaryHex, GuideRender.Accent);
            string badgeText = (c.R * 299 + c.G * 587 + c.B * 114 > 150000) ? "#111" : "#fff";
            return ":root{--accent:" + b.PrimaryHex + "}.num{color:" + badgeText + "}.top{border-color:" + b.SecondaryHex +
                "}.brand{display:flex;align-items:center;gap:1rem;margin:.25rem 0 .75rem}.brand img{max-width:9rem;max-height:2.75rem;object-fit:contain}" +
                ".brand p{margin:0}.brand strong{font-size:1.1rem}footer{border-top:2px solid " + b.SecondaryHex + ";padding-top:1rem}" +
                (b.HasFont ? "body{font-family:" + CssFont(b.Font) + ",\"Segoe UI\",system-ui,-apple-system,sans-serif}" : "");
        }

        private static void HtmlBrandHeader(StringBuilder b, GuideBranding brand)
        {
            var logo = brand.ReadLogo();
            if (logo == null && !brand.HasHeading) return;
            b.Append("<div class=\"brand\">");
            if (logo != null) b.Append("<img alt=\"Guide logo\" src=\"data:image/png;base64,").Append(Convert.ToBase64String(GuideRender.Png(logo))).Append("\">");
            b.Append("<div>");
            if (!string.IsNullOrWhiteSpace(brand.Company)) b.Append("<strong>").Append(H(brand.Company)).Append("</strong>");
            if (!string.IsNullOrWhiteSpace(brand.Header)) b.Append("<p>").Append(H(brand.Header)).Append("</p>");
            b.Append("</div></div>\n");
        }
    }
}
