using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Media.Imaging;

namespace NoCap.Guides
{
    /// <summary>
    /// Guides and templates on disk. Each one is a folder named by its id holding guide.json and an images folder:
    /// <c>%LOCALAPPDATA%\NoCap\Guides\&lt;id&gt;\guide.json</c> and <c>images\&lt;step id&gt;.png</c>; templates
    /// the same under <c>GuideTemplates</c>. guide.json is written to a temporary file first, then swapped in.
    /// </summary>
    internal sealed class GuideStore
    {
        public const string FileName = "guide.json", ImagesFolder = "images";

        public string GuidesRoot { get; }
        public string TemplatesRoot { get; }

        public GuideStore(string guidesRoot, string templatesRoot)
        {
            GuidesRoot = guidesRoot;
            TemplatesRoot = templatesRoot;
        }

        public static GuideStore Default => new GuideStore(Path.Combine(AppPaths.LocalDirectory, "Guides"), Path.Combine(AppPaths.LocalDirectory, "GuideTemplates"));

        public string FolderFor(Guide g) => g.Folder ?? (g.Folder = Path.Combine(g.IsTemplate ? TemplatesRoot : GuidesRoot, g.Id));
        public string ImagePath(Guide g, GuideStep s) => s.HasImage ? Path.Combine(FolderFor(g), ImagesFolder, s.Image) : null;

        public Guide Create(string title = "")
        {
            var g = new Guide { Title = title ?? "", Branding = GuideBranding.LoadDefault(this) }; // new guides get the default branding
            Save(g);
            return g;
        }

        public void Save(Guide g)
        {
            string folder = FolderFor(g);
            Directory.CreateDirectory(folder);
            g.Format = Math.Max(g.Format, Guide.CurrentFormat);
            g.Modified = Guide.Now();
            string path = Path.Combine(folder, FileName), temp = path + ".tmp";
            File.WriteAllText(temp, GuideJson.Write(g), new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(temp, path, null);
            else File.Move(temp, path);
        }

        public static Guide Load(string folder)
        {
            var g = GuideJson.Read<Guide>(File.ReadAllText(Path.Combine(folder, FileName), Encoding.UTF8));
            g.Folder = folder;
            return g;
        }

        /// <summary>Every readable guide (or template), newest change first. Unreadable folders are skipped and logged.</summary>
        public List<Guide> List(bool templates)
        {
            var list = new List<Guide>();
            string root = templates ? TemplatesRoot : GuidesRoot;
            if (!Directory.Exists(root)) return list;
            foreach (var dir in Directory.GetDirectories(root))
            {
                if (!File.Exists(Path.Combine(dir, FileName))) continue;
                try { list.Add(Load(dir)); }
                catch (Exception ex) { Log.Warn("Guide in " + dir + " couldn't be read: " + ex.Message); }
            }
            return list.OrderByDescending(g => g.Modified ?? "", StringComparer.Ordinal).ToList();
        }

        public void Delete(Guide g)
        {
            string folder = FolderFor(g);
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }

        /// <summary>Writes a picture as the step's image (replacing any earlier one).</summary>
        public void SetImage(Guide g, GuideStep s, BitmapSource image)
        {
            string dir = Path.Combine(FolderFor(g), ImagesFolder);
            Directory.CreateDirectory(dir);
            string old = ImagePath(g, s);
            s.Image = s.Id + ".png";
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(image));
            string path = Path.Combine(dir, s.Image), temp = path + ".tmp";
            using (var fs = File.Create(temp)) enc.Save(fs);
            if (File.Exists(path)) File.Delete(path);
            File.Move(temp, path);
            if (old != null && !string.Equals(old, path, StringComparison.OrdinalIgnoreCase)) TryDelete(old);
        }

        public void RemoveImage(Guide g, GuideStep s)
        {
            string p = ImagePath(g, s);
            s.Image = "";
            s.Markers.Clear();
            s.Hidden.Clear();
            if (p != null) TryDelete(p);
        }

        /// <summary>The step's picture, read fully into memory so the file stays free for the editor. Null when missing.</summary>
        public BitmapSource LoadImage(Guide g, GuideStep s)
        {
            string p = ImagePath(g, s);
            if (p == null || !File.Exists(p)) return null;
            try
            {
                var img = NoCap.Editor.EditorWindow.LoadImageFile(p); // read fully, so the file stays free for the editor
                if (img.CanFreeze && !img.IsFrozen) img.Freeze();
                LastError = null;
                return img;
            }
            catch (Exception ex) { LastError = ex.Message; Log.Warn("Guide image " + p + " couldn't be read: " + ex.Message); return null; }
        }

        /// <summary>Why the last picture couldn't be read (self-test messages).</summary>
        public static string LastError { get; private set; }

        /// <summary>Adds a copy of a step right after it (its image file is copied too).</summary>
        public GuideStep Duplicate(Guide g, GuideStep s)
        {
            var copy = s.CloneShallow();
            if (s.HasImage)
            {
                string src = ImagePath(g, s);
                copy.Image = copy.Id + ".png";
                if (File.Exists(src)) File.Copy(src, Path.Combine(FolderFor(g), ImagesFolder, copy.Image), true);
                else copy.Image = "";
            }
            int at = g.Steps.IndexOf(s);
            g.Steps.Insert(at < 0 ? g.Steps.Count : at + 1, copy);
            return copy;
        }

        public void DeleteStep(Guide g, GuideStep s)
        {
            string p = ImagePath(g, s);
            g.Steps.Remove(s);
            if (p != null) TryDelete(p);
        }

        /// <summary>
        /// Copies a guide into a new guide or template with its own id and folder. Images are copied only when
        /// keepImages is true (a template without them keeps each step's text, command and notes, no picture).
        /// </summary>
        public Guide Copy(Guide source, bool asTemplate, bool keepImages, string title = null)
        {
            var copy = GuideJson.Clone(source);
            copy.Id = Guide.NewId();
            copy.Folder = null;
            copy.IsTemplate = asTemplate;
            copy.Created = copy.Modified = Guide.Now();
            copy.FromTemplate = source.IsTemplate && !asTemplate ? source.Id : (asTemplate ? null : source.FromTemplate);
            if (title != null) copy.Title = title;
            if (!asTemplate && copy.Branding == null) copy.Branding = GuideBranding.LoadDefault(this); // a guide from an unbranded template gets the default
            string from = FolderFor(source);
            Directory.CreateDirectory(Path.Combine(FolderFor(copy), ImagesFolder));
            for (int i = 0; i < copy.Steps.Count; i++)
            {
                var s = copy.Steps[i];
                string oldImage = s.Image;
                s.Id = Guide.NewId();
                if (asTemplate) s.Source = "";
                if (!s.HasImage) continue;
                string src = Path.Combine(from, ImagesFolder, oldImage);
                if (keepImages && File.Exists(src))
                {
                    s.Image = s.Id + ".png";
                    File.Copy(src, Path.Combine(FolderFor(copy), ImagesFolder, s.Image), true);
                }
                else { s.Image = ""; s.Markers.Clear(); s.Hidden.Clear(); }
            }
            Save(copy);
            return copy;
        }

        private static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); }
            catch (Exception ex) { Log.Warn("Couldn't delete " + path + ": " + ex.Message); }
        }
    }
}
