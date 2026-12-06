using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Media.Imaging;
using NoCap.Editor;
using NoCap.Ui;

namespace NoCap.Output
{
    /// <summary>The editor's Send to destinations (print, email, Office, open with, file actions) and the after-capture outputs.</summary>
    internal static class Outputs
    {
        public const string GroupShare = "Share", GroupOffice = "Office", GroupOpenWith = "Open with", GroupFile = "File";
        public const string PrintLabel = "Print...", EmailLabel = "Email...", WordLabel = "Microsoft Word", PowerPointLabel = "Microsoft PowerPoint",
            OneNoteLabel = "Microsoft OneNote", CopyPathLabel = "Copy file path", OpenFolderLabel = "Open containing folder", CopyFileLabel = "Copy as file";

        private static NoCapApp _app;
        private static readonly List<SendToAction> Registered = new List<SendToAction>();
        private static readonly List<SendToAction> OpenWithActions = new List<SendToAction>();

        private static AppSettings Settings => _app?.Settings;

        /// <summary>Folder for temporary copies handed to other programs (%LOCALAPPDATA%\NoCap\temp).</summary>
        public static string TempRoot => Path.Combine(AppPaths.LocalDirectory, "temp");

        public static void Init(NoCapApp app)
        {
            _app = app;
            ImageFormats.PdfPageSize = () => Settings?.PdfPageSize ?? PdfImageWriter.PageImage;
            if (Settings != null) OpenWith.EnsureSeeded(Settings);

            foreach (var a in Registered) EditorExtensions.SendTo.Remove(a);
            Registered.Clear();
            Add(new SendToAction { Label = PrintLabel, Group = GroupShare, Glyph = nameof(Icons.Printer), Run = ctx => Safe(ctx, "Couldn't print", "Windows couldn't print the picture. Check the printer is on and try again.", () => Printing.Print(ctx.Image, ctx.Title)) });
            Add(new SendToAction { Label = EmailLabel, Group = GroupShare, Glyph = nameof(Icons.Mail), Image = MailIcon, Run = Email });
            Add(OfficeAction(WordLabel, Office.WordProgId, Word));
            Add(OfficeAction(PowerPointLabel, Office.PowerPointProgId, PowerPoint));
            Add(OfficeAction(OneNoteLabel, Office.OneNoteProgId, OneNote));
            Add(new SendToAction { Label = CopyPathLabel, Group = GroupFile, Glyph = nameof(Icons.Link), Run = CopyPath });
            Add(new SendToAction { Label = OpenFolderLabel, Group = GroupFile, Glyph = nameof(Icons.Folder), Run = OpenFolder });
            Add(new SendToAction { Label = CopyFileLabel, Group = GroupFile, Glyph = nameof(Icons.Copy), Run = CopyAsFile });
            RefreshOpenWith();

            ThreadPool.QueueUserWorkItem(_ => CleanTemp(TimeSpan.FromDays(2)));
        }

        private static SendToAction OfficeAction(string label, string progId, Action<EditorContext> run) => new SendToAction
        {
            Label = label, Group = GroupOffice, Glyph = nameof(Icons.Document),
            IsAvailable = () => LateCom.IsRegistered(progId),
            Image = () => AppCatalog.Icon(Office.ExePath(progId), 32),
            Run = run,
        };

        /// <summary>Outlook's icon when Outlook will send it, else the default mail program's; null falls back to the envelope glyph.</summary>
        private static System.Windows.Media.ImageSource MailIcon()
        {
            string exe = LateCom.IsRegistered(Office.OutlookProgId) ? Office.ExePath(Office.OutlookProgId) : null;
            return AppCatalog.Icon(exe ?? Office.DefaultMailExe(), 32);
        }

        private static readonly string[] OfficeProgIds = { Office.WordProgId, Office.PowerPointProgId, Office.OneNoteProgId };

        /// <summary>
        /// True when an Open with program is an Office app the Office section already lists (same program file, or the
        /// same name such as "Word" for "Microsoft Word"), so the menu shows it once.
        /// </summary>
        internal static bool CoveredByOffice(OpenWithProgram p)
        {
            if (p == null) return false;
            string file = null;
            try { if (!AppCatalog.IsStoreTarget(p.Path)) file = Path.GetFileName(Environment.ExpandEnvironmentVariables((p.Path ?? "").Trim().Trim('"'))); }
            catch (ArgumentException) { }
            string name = Plain(p.Name);
            var labels = new Dictionary<string, string> { { Office.WordProgId, WordLabel }, { Office.PowerPointProgId, PowerPointLabel }, { Office.OneNoteProgId, OneNoteLabel } };
            foreach (var progId in OfficeProgIds)
            {
                if (!LateCom.IsRegistered(progId)) continue;
                string exe = Office.ExePath(progId);
                bool sameFile = !string.IsNullOrEmpty(file) && (string.Equals(file, Office.ExeNames[progId], StringComparison.OrdinalIgnoreCase)
                    || (exe != null && string.Equals(file, Path.GetFileName(exe), StringComparison.OrdinalIgnoreCase)));
                if (sameFile || (name.Length > 0 && name == Plain(labels[progId]))) return true;
            }
            return false;
        }

        private static string Plain(string name)
        {
            string n = (name ?? "").Trim().ToLowerInvariant();
            if (n.StartsWith("microsoft ")) n = n.Substring(10).Trim();
            if (n.StartsWith("office ")) n = n.Substring(7).Trim();
            return n;
        }

        private static void Add(SendToAction a)
        {
            Registered.Add(a);
            EditorExtensions.SendTo.Add(a);
        }

        /// <summary>Rebuilds the Open with entries from settings (call after the list changes).</summary>
        public static void RefreshOpenWith()
        {
            foreach (var a in OpenWithActions) EditorExtensions.SendTo.Remove(a);
            OpenWithActions.Clear();
            var programs = Settings?.OpenWithPrograms ?? new List<OpenWithProgram>();
            int fileGroup = EditorExtensions.SendTo.FindIndex(a => a.Group == GroupFile);
            foreach (var p in programs.Where(p => !string.IsNullOrWhiteSpace(p.Name) && !string.IsNullOrWhiteSpace(p.Path)))
            {
                var program = p;
                var action = new SendToAction
                {
                    Label = program.Name,
                    Group = GroupOpenWith,
                    IsAvailable = () => AppCatalog.Exists(program.Path) && !CoveredByOffice(program), // listed once, under Office
                    Image = () => AppCatalog.Icon(program.Path, 32),
                    Run = ctx => Safe(ctx, "Couldn't open " + program.Name, "NoCap couldn't start " + program.Path + ". Check the program is still installed, or change it in Settings > Send to.",
                        () => OpenWith.Run(program, SavedOrTempFile(ctx))),
                };
                OpenWithActions.Add(action);
                // keep the Open with section before the file actions
                if (fileGroup >= 0) EditorExtensions.SendTo.Insert(fileGroup++, action);
                else EditorExtensions.SendTo.Add(action);
            }
        }

        // ---------------- destinations ----------------

        private static void Email(EditorContext ctx)
        {
            string file;
            try { file = TempCopy(ctx); }
            catch (Exception ex) { Fail(ctx, "Couldn't prepare the attachment", "NoCap couldn't write a temporary copy of the picture.", ex); return; }
            string subject = SubjectFor(ctx);

            if (LateCom.IsRegistered(Office.OutlookProgId))
            {
                try { Office.OutlookMail(file, subject); return; }
                catch (Exception ex) { Log.Error("Outlook email failed, trying the default mail program", ex); }
            }

            // Simple MAPI on a background STA thread so a mail program that waits for its window doesn't freeze NoCap.
            // No parent window: a parent owned by another thread can deadlock the mail program's modal dialog.
            IntPtr owner = IntPtr.Zero;
            var dispatcher = Application.Current?.Dispatcher;
            var t = new Thread(() =>
            {
                int code; Exception error = null;
                try { code = SimpleMapi.SendMail(owner, subject, file); }
                catch (Exception ex) { code = -1; error = ex; }
                if (code == SimpleMapi.Success || code == SimpleMapi.UserAbort) return;
                Log.Warn("MAPISendMail: " + (error?.Message ?? SimpleMapi.Describe(code)));
                dispatcher?.BeginInvoke(new Action(() => NcDialog.Show(ctx.Owner, "No mail program to send with",
                    "NoCap couldn't find Outlook or a default mail program that accepts attachments. Set a default email app in Windows Settings > Apps > Default apps, or attach the file yourself: it's saved at " + file + ".",
                    error?.ToString() ?? SimpleMapi.Describe(code), "Close", null, false, DialogKind.Warning)));
            }) { IsBackground = true, Name = "NoCap MAPI mail" };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
        }

        private static void Word(EditorContext ctx) =>
            Safe(ctx, "Couldn't send to Word", "Word didn't accept the picture. If Word is showing a dialog, close it and try again.",
                () => Office.Word(TempCopy(ctx), Settings?.OfficeUseActiveDocument == true));

        private static void PowerPoint(EditorContext ctx) =>
            Safe(ctx, "Couldn't send to PowerPoint", "PowerPoint didn't accept the picture. If PowerPoint is showing a dialog, close it and try again.",
                () => Office.PowerPoint(TempCopy(ctx), ctx.Image.PixelWidth, ctx.Image.PixelHeight, Settings?.OfficeUseActiveDocument == true));

        private static void OneNote(EditorContext ctx)
        {
            try { Office.OneNote(ctx.Image, SubjectFor(ctx)); return; }
            catch (Exception ex) { Log.Error("OneNote import failed, falling back to the clipboard", ex); }
            bool copied = ClipboardHelper.TrySetImage(ctx.Image);
            try { using (Process.Start(new ProcessStartInfo("onenote") { UseShellExecute = true })) { } }
            catch (Exception ex) { Log.Warn("Couldn't start OneNote: " + ex.Message); }
            NcDialog.Show(ctx.Owner, "Paste it into OneNote",
                copied ? "OneNote didn't take the picture directly, so it's on the clipboard. Click where you want it on a OneNote page and press Ctrl+V."
                       : "OneNote didn't take the picture directly and the clipboard was busy. Use Copy in the editor, then paste into OneNote with Ctrl+V.",
                null, "OK", null, false, DialogKind.Info);
        }

        private static void CopyPath(EditorContext ctx)
        {
            if (!HasSavedFile(ctx)) { NotSaved(ctx, "copy its path"); return; }
            if (!ClipboardHelper.TrySetText(ctx.SavedPath)) NcDialog.Show(ctx.Owner, "Clipboard busy", "Another program is using the clipboard. Try again in a moment.", null, "OK", null, false, DialogKind.Warning);
        }

        private static void OpenFolder(EditorContext ctx)
        {
            if (!HasSavedFile(ctx)) { NotSaved(ctx, "open its folder"); return; }
            Safe(ctx, "Couldn't open the folder", "Windows Explorer didn't open.", () =>
            {
                using (Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + ctx.SavedPath + "\"") { UseShellExecute = true })) { }
            });
        }

        private static void CopyAsFile(EditorContext ctx) =>
            Safe(ctx, "Couldn't copy the file", "NoCap couldn't put the file on the clipboard.", () =>
            {
                string file = SavedOrTempFile(ctx);
                if (!SetFileDrop(file)) NcDialog.Show(ctx.Owner, "Clipboard busy", "Another program is using the clipboard. Try again in a moment.", null, "OK", null, false, DialogKind.Warning);
            });

        /// <summary>Puts one file on the clipboard as a file drop list (paste into Explorer, chat apps, email).</summary>
        public static bool SetFileDrop(string file)
        {
            var list = new StringCollection { file };
            for (int i = 0; i < 8; i++)
            {
                try { Clipboard.SetFileDropList(list); return true; }
                catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException || ex is System.Runtime.InteropServices.ExternalException)
                {
                    Thread.Sleep(60 + i * 40);
                }
            }
            Log.Warn("Clipboard stayed busy for the file drop list");
            return false;
        }

        // ---------------- after each capture ----------------

        /// <summary>Optional outputs after a capture is delivered: print it, open it with a chosen program.</summary>
        public static void AfterCapture(CaptureResult r)
        {
            var s = Settings;
            if (s == null || r?.Image == null) return;
            var ctx = new EditorContext { Image = r.Image, SavedPath = r.SavedPath, Title = r.Title, Owner = null };
            if (s.AfterCapturePrint)
                Safe(ctx, "Couldn't print", "Windows couldn't print the capture. Check the printer, or turn off printing after each capture in Settings > Send to.", () => Printing.Print(r.Image, r.Title));
            if (!string.IsNullOrWhiteSpace(s.AfterCaptureOpenWith))
            {
                var program = s.OpenWithPrograms?.FirstOrDefault(p => string.Equals(p.Name, s.AfterCaptureOpenWith, StringComparison.OrdinalIgnoreCase));
                if (program == null) { Log.Warn("After-capture program '" + s.AfterCaptureOpenWith + "' is no longer in the Open with list"); return; }
                Safe(ctx, "Couldn't open " + program.Name, "NoCap couldn't start " + program.Path + ". Change or turn off this in Settings > Send to.",
                    () => OpenWith.Run(program, SavedOrTempFile(ctx)));
            }
        }

        // ---------------- files ----------------

        private static bool HasSavedFile(EditorContext ctx) => !string.IsNullOrEmpty(ctx?.SavedPath) && File.Exists(ctx.SavedPath);

        private static void NotSaved(EditorContext ctx, string what) =>
            NcDialog.Show(ctx.Owner, "Save it first", "This capture isn't saved yet, so there's no file to " + what + ". Press Save in the editor, then try again.", null, "OK", null, false, DialogKind.Info);

        /// <summary>The saved file, or a temporary PNG of the image when it hasn't been saved.</summary>
        public static string SavedOrTempFile(EditorContext ctx) => HasSavedFile(ctx) ? ctx.SavedPath : TempCopy(ctx);

        /// <summary>
        /// A PNG of exactly what the editor shows (markup included) in its own folder under %LOCALAPPDATA%\NoCap\temp,
        /// named after the saved file or the title.
        /// </summary>
        public static string TempCopy(EditorContext ctx)
        {
            string stem = !string.IsNullOrEmpty(ctx.SavedPath) ? Path.GetFileNameWithoutExtension(ctx.SavedPath) : SafeName(ctx.Title);
            if (string.IsNullOrWhiteSpace(stem)) stem = Path.GetFileNameWithoutExtension(ImageFiles.DefaultName("png"));
            string dir = Path.Combine(TempRoot, DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + "-" + Guid.NewGuid().ToString("N").Substring(0, 6));
            string path = Path.Combine(dir, stem + ".png");
            ImageFiles.Write(ctx.Image, path, 90);
            return path;
        }

        internal static string SafeName(string title)
        {
            if (string.IsNullOrWhiteSpace(title)) return "";
            var bad = Path.GetInvalidFileNameChars();
            var chars = title.Trim().Select(c => bad.Contains(c) ? ' ' : c).ToArray();
            string s = new string(chars).Trim().TrimEnd('.');
            while (s.Contains("  ")) s = s.Replace("  ", " ");
            return s.Length > 80 ? s.Substring(0, 80).Trim() : s;
        }

        private static string SubjectFor(EditorContext ctx)
        {
            if (!string.IsNullOrEmpty(ctx.SavedPath)) return Path.GetFileNameWithoutExtension(ctx.SavedPath);
            return string.IsNullOrWhiteSpace(ctx.Title) ? "Screenshot" : ctx.Title.Trim();
        }

        /// <summary>Deletes temporary copies older than maxAge. Other programs may still hold newer ones open.</summary>
        public static int CleanTemp(TimeSpan maxAge)
        {
            int removed = 0;
            try
            {
                if (!Directory.Exists(TempRoot)) return 0;
                foreach (var dir in Directory.GetDirectories(TempRoot))
                {
                    try
                    {
                        if (DateTime.Now - Directory.GetLastWriteTime(dir) < maxAge) continue;
                        Directory.Delete(dir, true);
                        removed++;
                    }
                    catch (Exception ex) { Log.Warn("Temp copy still in use: " + dir + " (" + ex.Message + ")"); }
                }
            }
            catch (Exception ex) { Log.Warn("Temp cleanup failed: " + ex.Message); }
            return removed;
        }

        // ---------------- errors ----------------

        private static void Safe(EditorContext ctx, string title, string explanation, Action action)
        {
            try { action(); }
            catch (Exception ex) { Fail(ctx, title, explanation, ex); }
        }

        /// <summary>Self-test hook: when set, errors are handed here instead of showing a dialog (which would wait for a click).</summary>
        internal static Action<string, Exception> ErrorSink { get; set; }

        private static void Fail(EditorContext ctx, string title, string explanation, Exception ex)
        {
            Log.Error(title, ex);
            if (ErrorSink != null) { ErrorSink(title, ex); return; }
            try { NcDialog.Error(ctx?.Owner, title, explanation, ex); }
            catch (Exception dialogError) { Log.Error("Couldn't show the error dialog", dialogError); }
        }
    }
}
