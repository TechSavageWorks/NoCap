using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;

namespace NoCap.Ui
{
    /// <summary>
    /// Keeps NoCap's shortcuts (desktop, Start menu, taskbar pins) showing the chosen app icon. Windows keeps shortcut icons in
    /// a cache keyed by the icon's file and number, so after an update or an icon switch the desktop can go on showing the
    /// old picture. Each shortcut that opens this NoCap.exe is pointed at an icon file whose name carries the style and the
    /// version (a name Windows hasn't cached), then Windows is told the shortcuts changed and asked to refresh its icons.
    /// Runs after an icon switch and once per version at start, in the background.
    /// </summary>
    internal static class ShortcutIcons
    {
        public static string IconDirectory => Path.Combine(AppPaths.LocalDirectory, "icons");

        /// <summary>The icon file for a style in this version, e.g. NoCap-B-0.1.10.ico.</summary>
        public static string IconFileFor(string style) =>
            Path.Combine(IconDirectory, "NoCap-" + AppIcons.Normalize(style) + "-" + AppPaths.CurrentVersionText + ".ico");

        /// <summary>Where NoCap's shortcuts can be: desktops, Start menus and taskbar or Start pins.</summary>
        public static IEnumerable<string> ShortcutFolders()
        {
            string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            return new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
                Environment.GetFolderPath(Environment.SpecialFolder.Programs),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
                Path.Combine(roaming, @"Microsoft\Internet Explorer\Quick Launch\User Pinned"),
            }.Where(f => !string.IsNullOrEmpty(f));
        }

        /// <summary>Starts the update in the background. With onlyIfNew, only when this version hasn't done it yet.</summary>
        public static void UpdateSoon(string style, bool onlyIfNew)
        {
            string exe = AppPaths.ExecutablePath;
            if (onlyIfNew && File.Exists(IconFileFor(style))) return;
            byte[] ico = IconBytes(style); // read the resource on the UI thread
            if (ico == null) return;
            var t = new Thread(() =>
            {
                try
                {
                    var changed = Update(style, ico, exe, ShortcutFolders());
                    Log.Info("Shortcut icons: " + changed.Count + " shortcut(s) now show icon " + AppIcons.Normalize(style));
                    RefreshShell(changed);
                }
                catch (Exception ex) { Log.Warn("Couldn't update shortcut icons: " + ex.Message); }
            }) { IsBackground = true, Name = "NoCap shortcut icons" };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
        }

        public static byte[] IconBytes(string style)
        {
            try
            {
                var s = Application.GetResourceStream(new Uri(AppIcons.UriFor(style)))?.Stream;
                if (s == null) return null;
                using (s) using (var m = new MemoryStream()) { s.CopyTo(m); return m.ToArray(); }
            }
            catch (Exception ex) { Log.Warn("App icon file unavailable: " + ex.Message); return null; }
        }

        /// <summary>
        /// Writes the icon file and points every shortcut in the folders that opens exe (without --editor) at it.
        /// Returns the shortcuts it changed. Shortcuts it can't write (another user's, read-only) are left as they are.
        /// </summary>
        internal static List<string> Update(string style, byte[] ico, string exe, IEnumerable<string> folders, string iconFile = null)
        {
            iconFile = iconFile ?? IconFileFor(style);
            Directory.CreateDirectory(Path.GetDirectoryName(iconFile));
            if (!File.Exists(iconFile) || new FileInfo(iconFile).Length != ico.Length) File.WriteAllBytes(iconFile, ico);
            var changed = new List<string>();
            foreach (var folder in folders)
            {
                if (!Directory.Exists(folder)) continue;
                IEnumerable<string> links;
                try { links = Directory.EnumerateFiles(folder, "*.lnk", SearchOption.AllDirectories).ToList(); }
                catch (Exception) { links = Directory.EnumerateFiles(folder, "*.lnk", SearchOption.TopDirectoryOnly).ToList(); }
                foreach (var lnk in links)
                {
                    try { if (Repoint(lnk, exe, iconFile)) changed.Add(lnk); }
                    catch (Exception ex) { Log.Warn("Shortcut " + Path.GetFileName(lnk) + " left as it is: " + ex.Message); }
                }
            }
            // older icon files nothing points at any more
            try
            {
                foreach (var f in Directory.GetFiles(Path.GetDirectoryName(iconFile), "NoCap-*.ico"))
                    if (!string.Equals(f, iconFile, StringComparison.OrdinalIgnoreCase)) try { File.Delete(f); } catch (Exception) { }
            }
            catch (Exception) { }
            return changed;
        }

        /// <summary>Points one shortcut at the icon file when it opens exe as NoCap (not as the editor). True when it changed.</summary>
        internal static bool Repoint(string lnk, string exe, string iconFile)
        {
            var shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            try
            {
                var sc = Call(shell, "CreateShortcut", lnk);
                try
                {
                    string target = Get(sc, "TargetPath") as string ?? "";
                    string args = Get(sc, "Arguments") as string ?? "";
                    if (!string.Equals(Path.GetFullPath(target), Path.GetFullPath(exe), StringComparison.OrdinalIgnoreCase)) return false;
                    if (args.IndexOf("--editor", StringComparison.OrdinalIgnoreCase) >= 0) return false; // the NoCap Editor keeps its own icon
                    if (args.IndexOf(NoCapApp.LibraryArgument, StringComparison.OrdinalIgnoreCase) >= 0) return false; // and so does the NoCap Library
                    string want = iconFile + ",0";
                    if (string.Equals(Get(sc, "IconLocation") as string, want, StringComparison.OrdinalIgnoreCase)) return false;
                    Set(sc, "IconLocation", want);
                    Call(sc, "Save");
                    return true;
                }
                finally { Marshal.FinalReleaseComObject(sc); }
            }
            catch (ArgumentException) { return false; } // a shortcut to something that isn't a path
            finally { Marshal.FinalReleaseComObject(shell); }
        }

        /// <summary>Tells Explorer the shortcuts changed and asks Windows to refresh its icon cache.</summary>
        internal static void RefreshShell(IEnumerable<string> changed)
        {
            foreach (var lnk in changed) SHChangeNotify(SHCNE_UPDATEITEM, SHCNF_PATHW | SHCNF_FLUSHNOWAIT, lnk, IntPtr.Zero);
            SHChangeNotify(SHCNE_ASSOCCHANGED, SHCNF_IDLIST | SHCNF_FLUSHNOWAIT, IntPtr.Zero, IntPtr.Zero);
            try
            {
                string tool = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "ie4uinit.exe");
                if (!File.Exists(tool)) return;
                bool win10 = Environment.OSVersion.Version >= new Version(10, 0);
                using (var p = Process.Start(new ProcessStartInfo(tool, win10 ? "-show" : "-ClearIconCache") { UseShellExecute = false, CreateNoWindow = true }))
                    p?.WaitForExit(10000);
            }
            catch (Exception ex) { Log.Warn("Icon cache refresh skipped: " + ex.Message); }
        }

        private static object Call(object o, string name, params object[] args) => o.GetType().InvokeMember(name, BindingFlags.InvokeMethod, null, o, args);
        private static object Get(object o, string name) => o.GetType().InvokeMember(name, BindingFlags.GetProperty, null, o, null);
        private static void Set(object o, string name, object value) => o.GetType().InvokeMember(name, BindingFlags.SetProperty, null, o, new[] { value });

        private const int SHCNE_UPDATEITEM = 0x00002000, SHCNE_ASSOCCHANGED = 0x08000000;
        private const uint SHCNF_IDLIST = 0x0000, SHCNF_PATHW = 0x0005, SHCNF_FLUSHNOWAIT = 0x3000;
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern void SHChangeNotify(int ev, uint flags, string item1, IntPtr item2);
        [DllImport("shell32.dll")] private static extern void SHChangeNotify(int ev, uint flags, IntPtr item1, IntPtr item2);
    }
}
