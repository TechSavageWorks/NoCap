using System;
using System.IO;
using System.Security.Cryptography;
using NoCap.Capture;

namespace NoCap.Editor
{
    /// <summary>Editable data beside an image whose public file is the flattened capture.</summary>
    internal static class CaptureEditHistory
    {
        public static string PathFor(string imagePath) => imagePath + ".nocap-edit";

        public static bool Supports(string path, bool stillGif = false)
        {
            switch (Path.GetExtension(path)?.ToLowerInvariant())
            {
                case ".png": case ".jpg": case ".jpeg": case ".bmp": case ".tif": case ".tiff": case ".webp":
                    return true;
                case ".gif": return stillGif || File.Exists(PathFor(path));
                default:
                    return false;
            }
        }

        public static string Fingerprint(string path)
        {
            using (var input = File.OpenRead(path))
            using (var sha = SHA256.Create()) return Convert.ToBase64String(sha.ComputeHash(input));
        }

        public static ProjectFile.Data Load(string path, string hash)
        {
            string history = PathFor(path);
            if (!File.Exists(history)) return null;
            var data = ProjectFile.Load(history);
            return data.ImageHash == hash ? data : null;
        }

        public static string Save(string path, EditorDocument document, int jpegQuality)
        {
            var token = Guid.NewGuid().ToString("N");
            string stagedImage = path + "." + token + ".partial";
            string stagedHistory = PathFor(path) + "." + token + ".partial";
            string backup = path + "." + token + ".backup";
            try
            {
                ImageFiles.Write(EditorWindow.RenderDocument(document), stagedImage, jpegQuality, path);
                string hash = Fingerprint(stagedImage);
                ProjectFile.Save(stagedHistory, document.Image, document.Items, document.Info, document.Title,
                    document.UndoStack, document.RedoStack, hash);
                if (document.SavedHash != Fingerprint(path))
                    throw new IOException("The capture changed on disk while it was open. Use Save as to keep your edits.");
                File.Replace(stagedImage, path, backup, true);
                try
                {
                    string history = PathFor(path);
                    if (File.Exists(history)) File.Replace(stagedHistory, history, null, true);
                    else File.Move(stagedHistory, history);
                }
                catch
                {
                    File.Replace(backup, path, null, true);
                    throw;
                }
                Cleanup(backup);
                return hash;
            }
            finally
            {
                Cleanup(stagedHistory);
                Cleanup(stagedImage);
            }
        }

        private static void Cleanup(string path)
        {
            try { File.Delete(path); }
            catch (IOException ex) { Log.Warn("Capture edit cleanup: " + ex.Message); }
            catch (UnauthorizedAccessException ex) { Log.Warn("Capture edit cleanup: " + ex.Message); }
        }
    }
}
