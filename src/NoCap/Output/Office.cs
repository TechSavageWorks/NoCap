using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Win32;
using System.Security;
using System.Text;
using System.Windows.Media.Imaging;
using System.Xml;

namespace NoCap.Output
{
    /// <summary>Outlook, Word, PowerPoint and OneNote through late-bound COM. Every method releases what it touched; callers catch and explain.</summary>
    internal static class Office
    {
        public const string OutlookProgId = "Outlook.Application", WordProgId = "Word.Application",
            PowerPointProgId = "PowerPoint.Application", OneNoteProgId = "OneNote.Application";
        private const int MsoTrue = -1, MsoFalse = 0, PpLayoutBlank = 12, OlMailItem = 0;

        private static readonly Dictionary<string, string> ExeCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>The program file an Office ProgID starts (its COM LocalServer32, else App Paths), or null. Cached; used for menu icons and to spot the same app twice.</summary>
        public static string ExePath(string progId)
        {
            if (string.IsNullOrEmpty(progId)) return null;
            lock (ExeCache)
                if (ExeCache.TryGetValue(progId, out var cached)) return cached;
            string found = null;
            try
            {
                foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
                {
                    found = FromComServer(progId, view);
                    if (found != null) break;
                }
                if (found == null && ExeNames.TryGetValue(progId, out var name)) found = FromAppPaths(name);
            }
            catch (Exception ex) { Log.Warn("No program path for " + progId + ": " + ex.Message); }
            lock (ExeCache) ExeCache[progId] = found;
            return found;
        }

        /// <summary>Usual file names, for App Paths and for matching an Open with entry when the registry lookup finds nothing.</summary>
        internal static readonly Dictionary<string, string> ExeNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { WordProgId, "WINWORD.EXE" }, { PowerPointProgId, "POWERPNT.EXE" }, { OneNoteProgId, "ONENOTE.EXE" }, { OutlookProgId, "OUTLOOK.EXE" },
        };

        /// <summary>The default mail program's file (Windows' Clients\Mail registration), or null.</summary>
        public static string DefaultMailExe()
        {
            lock (ExeCache)
                if (ExeCache.TryGetValue("mail:", out var cached)) return cached;
            string found = null;
            try
            {
                foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
                {
                    string client;
                    using (var k = hive.OpenSubKey(@"Software\Clients\Mail")) client = k?.GetValue(null) as string;
                    if (string.IsNullOrWhiteSpace(client)) continue;
                    foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
                        using (var c = root.OpenSubKey(@"Software\Clients\Mail\" + client + @"\shell\open\command"))
                        {
                            found = ExeFromCommand(c?.GetValue(null) as string);
                            if (found != null) break;
                        }
                    if (found != null) break;
                }
            }
            catch (Exception ex) { Log.Warn("No default mail program: " + ex.Message); }
            lock (ExeCache) ExeCache["mail:"] = found;
            return found;
        }

        private static string FromComServer(string progId, RegistryView view)
        {
            using (var cr = RegistryKey.OpenBaseKey(RegistryHive.ClassesRoot, view))
            {
                string clsid;
                using (var k = cr.OpenSubKey(progId + @"\CLSID")) clsid = k?.GetValue(null) as string;
                if (string.IsNullOrEmpty(clsid))
                {
                    string cur;
                    using (var k = cr.OpenSubKey(progId + @"\CurVer")) cur = k?.GetValue(null) as string;
                    if (!string.IsNullOrEmpty(cur))
                        using (var k = cr.OpenSubKey(cur + @"\CLSID")) clsid = k?.GetValue(null) as string;
                }
                if (string.IsNullOrEmpty(clsid)) return null;
                using (var k = cr.OpenSubKey(@"CLSID\" + clsid + @"\LocalServer32"))
                    return ExeFromCommand(k?.GetValue(null) as string);
            }
        }

        private static string FromAppPaths(string exe)
        {
            foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
                using (var k = hive.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\App Paths\" + exe))
                {
                    string p = ExeFromCommand(k?.GetValue(null) as string);
                    if (p != null) return p;
                }
            return null;
        }

        /// <summary>The program file at the start of a command line ("C:\x\a.exe" /Automation), if it exists.</summary>
        internal static string ExeFromCommand(string command)
        {
            if (string.IsNullOrWhiteSpace(command)) return null;
            string c = Environment.ExpandEnvironmentVariables(command.Trim());
            string path;
            if (c.StartsWith("\""))
            {
                int end = c.IndexOf('"', 1);
                path = end > 1 ? c.Substring(1, end - 1) : null;
            }
            else
            {
                int i = c.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
                path = i > 0 ? c.Substring(0, i + 4) : c;
            }
            try { return path != null && File.Exists(path) ? path : null; }
            catch (ArgumentException) { return null; }
        }

        /// <summary>New Outlook message with the file attached, shown for the user to address and send. Never sends.</summary>
        public static void OutlookMail(string file, string subject)
        {
            object app = null, mail = null, attachments = null, attachment = null;
            try
            {
                app = LateCom.Attach(OutlookProgId);
                mail = LateCom.Call(app, "CreateItem", OlMailItem);
                LateCom.Set(mail, "Subject", subject ?? "");
                attachments = LateCom.Get(mail, "Attachments");
                attachment = LateCom.Call(attachments, "Add", file);
                LateCom.Call(mail, "Display", false);
            }
            finally { LateCom.Release(attachment, attachments, mail, app); }
        }

        /// <summary>Inserts the picture into a new Word document, or the active one when asked and one is open.</summary>
        public static void Word(string file, bool useActive)
        {
            object app = null, docs = null, doc = null, sel = null, shapes = null, pic = null, setup = null;
            try
            {
                app = LateCom.Attach(WordProgId);
                LateCom.Set(app, "Visible", true);
                docs = LateCom.Get(app, "Documents");
                doc = useActive && LateCom.ToInt(LateCom.Get(docs, "Count")) > 0 ? LateCom.Get(app, "ActiveDocument") : LateCom.Call(docs, "Add");
                LateCom.Call(doc, "Activate");
                sel = LateCom.Get(app, "Selection");
                shapes = LateCom.Get(sel, "InlineShapes");
                pic = LateCom.Call(shapes, "AddPicture", file, false, true);
                try
                {
                    // keep it inside the margins
                    setup = LateCom.Get(doc, "PageSetup");
                    double usable = LateCom.ToDouble(LateCom.Get(setup, "PageWidth")) - LateCom.ToDouble(LateCom.Get(setup, "LeftMargin")) - LateCom.ToDouble(LateCom.Get(setup, "RightMargin"));
                    double w = LateCom.ToDouble(LateCom.Get(pic, "Width"));
                    if (usable > 50 && w > usable)
                    {
                        LateCom.Set(pic, "LockAspectRatio", MsoTrue);
                        LateCom.Set(pic, "Width", (float)usable);
                    }
                }
                catch (Exception ex) { Log.Warn("Word picture resize skipped: " + ex.Message); }
                try { LateCom.Call(app, "Activate"); } catch (Exception ex) { Log.Warn("Word activate: " + ex.Message); }
            }
            finally { LateCom.Release(setup, pic, shapes, sel, doc, docs, app); }
        }

        /// <summary>Adds a blank slide to a new presentation (or the active one) with the picture centred and fitted.</summary>
        public static void PowerPoint(string file, int pixelWidth, int pixelHeight, bool useActive)
        {
            object app = null, presentations = null, pres = null, slides = null, slide = null, shapes = null, pic = null, setup = null, window = null, view = null;
            try
            {
                app = LateCom.Attach(PowerPointProgId);
                try { LateCom.Set(app, "Visible", MsoTrue); } catch (Exception ex) { Log.Warn("PowerPoint visible: " + ex.Message); }
                presentations = LateCom.Get(app, "Presentations");
                pres = useActive && LateCom.ToInt(LateCom.Get(presentations, "Count")) > 0
                    ? LateCom.Get(app, "ActivePresentation")
                    : LateCom.Call(presentations, "Add", MsoTrue);
                slides = LateCom.Get(pres, "Slides");
                int index = LateCom.ToInt(LateCom.Get(slides, "Count")) + 1;
                slide = LateCom.Call(slides, "Add", index, PpLayoutBlank);
                setup = LateCom.Get(pres, "PageSetup");
                double sw = LateCom.ToDouble(LateCom.Get(setup, "SlideWidth")), sh = LateCom.ToDouble(LateCom.Get(setup, "SlideHeight"));
                var r = PrintLayout.FitInside(pixelWidth * 0.75, pixelHeight * 0.75, sw, sh, 0.92, false);
                shapes = LateCom.Get(slide, "Shapes");
                pic = LateCom.Call(shapes, "AddPicture", file, MsoFalse, MsoTrue, (float)r.X, (float)r.Y, (float)r.Width, (float)r.Height);
                try
                {
                    window = LateCom.Get(app, "ActiveWindow");
                    view = LateCom.Get(window, "View");
                    LateCom.Call(view, "GotoSlide", index);
                }
                catch (Exception ex) { Log.Warn("PowerPoint go to slide: " + ex.Message); }
                try { LateCom.Call(app, "Activate"); } catch (Exception ex) { Log.Warn("PowerPoint activate: " + ex.Message); }
            }
            finally { LateCom.Release(view, window, pic, shapes, setup, slide, slides, pres, presentations, app); }
        }

        /// <summary>OneNote 2013+: a new page in the default notebook's unfiled (Quick Notes) section with the picture, then opens it.</summary>
        public static void OneNote(BitmapSource image, string title)
        {
            object app = null;
            try
            {
                app = Activator.CreateInstance(Type.GetTypeFromProgID(OneNoteProgId, true));
                string sectionId = UnfiledSection(app);
                var created = LateCom.CallWithOut(app, "CreateNewPage", new object[] { sectionId, "", 0 }, 1);
                string pageId = created[1] as string;
                if (string.IsNullOrEmpty(pageId)) throw new InvalidOperationException("OneNote didn't create a page.");
                LateCom.Call(app, "UpdatePageContent", PageXml(pageId, title, image));
                try { LateCom.Call(app, "NavigateTo", pageId, "", false); } catch (Exception ex) { Log.Warn("OneNote navigate: " + ex.Message); }
            }
            finally { LateCom.Release(app); }
        }

        private static string UnfiledSection(object app)
        {
            try
            {
                // slUnfiledNotesSection = 1; cftSection = 3 creates it if it doesn't exist yet
                string path = LateCom.CallWithOut(app, "GetSpecialLocation", new object[] { 1, "" }, 1)[1] as string;
                if (!string.IsNullOrEmpty(path))
                {
                    string id = LateCom.CallWithOut(app, "OpenHierarchy", new object[] { path, "", "", 3 }, 2)[2] as string;
                    if (!string.IsNullOrEmpty(id)) return id;
                }
            }
            catch (Exception ex) { Log.Warn("OneNote unfiled section lookup: " + ex.Message); }

            // fall back to the hierarchy: the section under UnfiledNotes, or the first section anywhere
            string xml = LateCom.CallWithOut(app, "GetHierarchy", new object[] { "", 3, "" }, 2)[2] as string; // hsSections
            var doc = new XmlDocument();
            doc.LoadXml(xml ?? "");
            XmlNode pick = null;
            foreach (XmlNode n in doc.GetElementsByTagName("one:UnfiledNotes"))
                foreach (XmlNode c in n.ChildNodes) if (c.LocalName == "Section") { pick = c; break; }
            if (pick == null) foreach (XmlNode n in doc.GetElementsByTagName("one:Section")) { pick = n; break; }
            var idAttr = pick?.Attributes?["ID"]?.Value;
            if (string.IsNullOrEmpty(idAttr)) throw new InvalidOperationException("OneNote has no notebook section to add a page to.");
            return idAttr;
        }

        internal static string PageXml(string pageId, string title, BitmapSource image)
        {
            byte[] png;
            using (var ms = new MemoryStream())
            {
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(image));
                enc.Save(ms);
                png = ms.ToArray();
            }
            var sb = new StringBuilder();
            sb.Append("<?xml version=\"1.0\"?>");
            sb.Append("<one:Page xmlns:one=\"http://schemas.microsoft.com/office/onenote/2013/onenote\" ID=\"").Append(SecurityElement.Escape(pageId)).Append("\">");
            sb.Append("<one:Title><one:OE><one:T><![CDATA[").Append((title ?? "Capture").Replace("]]>", "]] >")).Append("]]></one:T></one:OE></one:Title>");
            sb.Append("<one:Image format=\"png\"><one:Position x=\"36\" y=\"86\" z=\"0\"/>");
            sb.Append("<one:Size width=\"").Append(PdfImageWriter.Num(image.PixelWidth * 0.75)).Append("\" height=\"").Append(PdfImageWriter.Num(image.PixelHeight * 0.75)).Append("\"/>");
            sb.Append("<one:Data>").Append(Convert.ToBase64String(png)).Append("</one:Data></one:Image>");
            sb.Append("</one:Page>");
            return sb.ToString();
        }
    }
}
