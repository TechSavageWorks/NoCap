using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml;
using Microsoft.Win32;

namespace NoCap.Output
{
    /// <summary>An installed app: a desktop program (an .exe path) or a Store app (shell:AppsFolder\AUMID).</summary>
    internal sealed class InstalledApp
    {
        public string Name { get; set; }
        public string Target { get; set; }
        public string Source { get; set; }      // where it was found, for the log and tests
        public string InstallLocation { get; set; } // uninstall list only
        public bool IsStoreApp => AppCatalog.IsStoreTarget(Target);
        public override string ToString() => Name + " -> " + Target;
    }

    /// <summary>
    /// Finds installed apps the way Windows' Start menu sees them (shell:AppsFolder on Windows 8 and newer, Start menu
    /// shortcuts everywhere), App Paths and the uninstall list, and launches Store apps with a file. Everything here
    /// only reads; nothing is cached on disk.
    /// </summary>
    internal static class AppCatalog
    {
        public const string StorePrefix = @"shell:AppsFolder\";

        public static bool IsStoreTarget(string target) => target != null && target.StartsWith(StorePrefix, StringComparison.OrdinalIgnoreCase);

        public static string StoreAumid(string target) => IsStoreTarget(target) ? target.Substring(StorePrefix.Length) : null;

        // ---------------- every app (for the picker) ----------------

        /// <summary>All launchable apps, sorted by name, one entry per target. Runs the shell work on its own STA thread.</summary>
        public static List<InstalledApp> ListAll()
        {
            var all = new List<InstalledApp>();
            all.AddRange(StartMenuShortcuts());
            all.AddRange(OnSta(AppsFolder) ?? new List<InstalledApp>());
            return Dedupe(all).OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        /// <summary>Keeps the first entry per target, and drops uninstallers, help files and other non-programs.</summary>
        internal static List<InstalledApp> Dedupe(IEnumerable<InstalledApp> apps)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var list = new List<InstalledApp>();
            foreach (var a in apps)
            {
                if (a == null || string.IsNullOrWhiteSpace(a.Name) || string.IsNullOrWhiteSpace(a.Target)) continue;
                if (IsNoise(a.Name, a.Target)) continue;
                string key = IsStoreTarget(a.Target) ? a.Target : NormalizePath(a.Target);
                if (!seen.Add(key)) continue;
                list.Add(a);
            }
            return list;
        }

        private static readonly Regex NoiseName = new Regex(@"\b(uninstall|uninstaller|remove|readme|read me|help|documentation|manual|license|release notes|website|support|updater|update)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        internal static bool IsNoise(string name, string target)
        {
            if (NoiseName.IsMatch(name ?? "")) return true;
            if (IsStoreTarget(target)) return false;
            string file = "";
            try { file = Path.GetFileName(target ?? ""); } catch (ArgumentException) { return true; }
            if (file.StartsWith("unins", StringComparison.OrdinalIgnoreCase) || file.StartsWith("uninst", StringComparison.OrdinalIgnoreCase)) return true;
            return !file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
        }

        internal static string NormalizePath(string path)
        {
            try { return Path.GetFullPath(Environment.ExpandEnvironmentVariables((path ?? "").Trim().Trim('"'))); }
            catch { return path ?? ""; }
        }

        /// <summary>Start menu shortcuts (all users and this user) that point at an .exe.</summary>
        internal static List<InstalledApp> StartMenuShortcuts()
        {
            var list = new List<InstalledApp>();
            var roots = new[] { Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), Environment.GetFolderPath(Environment.SpecialFolder.Programs) };
            var links = new List<string>();
            foreach (var r in roots.Where(r => !string.IsNullOrEmpty(r) && Directory.Exists(r)))
            {
                try { links.AddRange(Directory.EnumerateFiles(r, "*.lnk", SearchOption.AllDirectories)); }
                catch (Exception ex) { Log.Warn("Start menu unreadable: " + ex.Message); }
            }
            if (links.Count == 0) return list;
            var resolved = OnSta(() => links.Select(l => new InstalledApp { Name = Path.GetFileNameWithoutExtension(l), Target = ShortcutTarget(l), Source = "Start menu" }).ToList());
            if (resolved != null) list.AddRange(resolved.Where(a => !string.IsNullOrEmpty(a.Target) && File.Exists(a.Target)));
            return list;
        }

        /// <summary>The program a .lnk points at, or null.</summary>
        public static string ShortcutTarget(string lnk)
        {
            try
            {
                var link = (IShellLinkW)new ShellLink();
                try
                {
                    ((IPersistFile)link).Load(lnk, 0);
                    var sb = new System.Text.StringBuilder(1024);
                    link.GetPath(sb, sb.Capacity, IntPtr.Zero, 0);
                    string t = sb.ToString();
                    return string.IsNullOrWhiteSpace(t) ? null : Environment.ExpandEnvironmentVariables(t);
                }
                finally { Marshal.FinalReleaseComObject(link); }
            }
            catch (Exception ex) { Log.Warn("Shortcut unreadable " + lnk + ": " + ex.Message); return null; }
        }

        /// <summary>The Applications folder (Windows 8 and newer): Store apps by AUMID, desktop apps by path.</summary>
        private static List<InstalledApp> AppsFolder()
        {
            var list = new List<InstalledApp>();
            object shell = null;
            try
            {
                var type = Type.GetTypeFromProgID("Shell.Application");
                if (type == null) return list;
                shell = Activator.CreateInstance(type);
                var folder = Call(shell, "NameSpace", StorePrefix.TrimEnd('\\'));
                if (folder == null) return list; // Windows 7 has no Applications folder
                var items = Call(folder, "Items");
                int count = (int)Get(items, "Count");
                for (int i = 0; i < count; i++)
                {
                    var item = Call(items, "Item", i);
                    if (item == null) continue;
                    string name = Get(item, "Name") as string;
                    string path = Get(item, "Path") as string;
                    string target = ResolveAppsFolderPath(path);
                    if (target != null) list.Add(new InstalledApp { Name = name, Target = target, Source = "Apps folder" });
                    Marshal.ReleaseComObject(item);
                }
            }
            catch (Exception ex) { Log.Warn("Apps folder unreadable: " + ex.Message); }
            finally { if (shell != null) Marshal.ReleaseComObject(shell); }
            return list;
        }

        private static readonly Regex KnownFolderPath = new Regex(@"^\{([0-9A-Fa-f-]{36})\}\\(.+)$", RegexOptions.CultureInvariant);

        /// <summary>
        /// Turns an Applications folder entry into something NoCap can start: a Store app's AUMID becomes
        /// shell:AppsFolder\AUMID, a known-folder path ({GUID}\GIMP 2\bin\gimp.exe) becomes a real path, a plain
        /// path stays. Desktop app IDs without a path (Office, browsers) return null; their Start menu shortcut covers them.
        /// </summary>
        internal static string ResolveAppsFolderPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            path = path.Trim();
            if (path.IndexOf('!') > 0 && path.IndexOf('\\') < 0 && path.IndexOf('/') < 0) return StorePrefix + path;
            var m = KnownFolderPath.Match(path);
            if (m.Success)
            {
                string root = KnownFolder(new Guid(m.Groups[1].Value));
                if (root == null) return null;
                string full = Path.Combine(root, m.Groups[2].Value);
                return full.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(full) ? full : null;
            }
            try
            {
                if (Path.IsPathRooted(path) && path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(path)) return path;
            }
            catch (ArgumentException) { }
            return null;
        }

        internal static string KnownFolder(Guid id)
        {
            try
            {
                if (SHGetKnownFolderPath(ref id, 0, IntPtr.Zero, out IntPtr p) != 0) return null;
                try { return Marshal.PtrToStringUni(p); }
                finally { Marshal.FreeCoTaskMem(p); }
            }
            catch (EntryPointNotFoundException) { return null; }
        }

        // ---------------- App Paths and the uninstall list ----------------

        /// <summary>Every App Paths entry (exe name -> program), this user first.</summary>
        internal static List<InstalledApp> AppPaths()
        {
            var list = new List<InstalledApp>();
            foreach (var root in Roots(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths"))
            {
                using (root)
                {
                    string[] names;
                    try { names = root.GetSubKeyNames(); } catch { continue; }
                    foreach (var n in names)
                    {
                        try
                        {
                            using (var k = root.OpenSubKey(n))
                            {
                                var v = k?.GetValue(null) as string;
                                if (string.IsNullOrWhiteSpace(v)) continue;
                                v = Environment.ExpandEnvironmentVariables(v.Trim().Trim('"'));
                                list.Add(new InstalledApp { Name = Path.GetFileNameWithoutExtension(n), Target = v, Source = "App Paths" });
                            }
                        }
                        catch { }
                    }
                }
            }
            return list;
        }

        /// <summary>Programs in Settings > Apps (the uninstall list), with the .exe taken from DisplayIcon.</summary>
        internal static List<InstalledApp> UninstallEntries()
        {
            var list = new List<InstalledApp>();
            foreach (var root in Roots(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"))
            {
                using (root)
                {
                    string[] names;
                    try { names = root.GetSubKeyNames(); } catch { continue; }
                    foreach (var n in names)
                    {
                        try
                        {
                            using (var k = root.OpenSubKey(n))
                            {
                                string name = k?.GetValue("DisplayName") as string;
                                if (string.IsNullOrWhiteSpace(name)) continue;
                                string exe = ExeFromIcon(k.GetValue("DisplayIcon") as string);
                                string loc = k.GetValue("InstallLocation") as string;
                                list.Add(new InstalledApp { Name = name.Trim(), Target = exe, Source = "Installed programs", InstallLocation = string.IsNullOrWhiteSpace(loc) ? null : Environment.ExpandEnvironmentVariables(loc.Trim().Trim('"')) });
                            }
                        }
                        catch { }
                    }
                }
            }
            return list;
        }

        /// <summary>"C:\x\Photoshop.exe",0 or C:\x\Photoshop.exe,-101 -> C:\x\Photoshop.exe; anything that isn't an .exe -> null.</summary>
        internal static string ExeFromIcon(string icon)
        {
            if (string.IsNullOrWhiteSpace(icon)) return null;
            string s = icon.Trim();
            if (s.StartsWith("\""))
            {
                int end = s.IndexOf('"', 1);
                s = end > 0 ? s.Substring(1, end - 1) : s.Trim('"');
            }
            else
            {
                int comma = s.LastIndexOf(',');
                if (comma > 0 && Regex.IsMatch(s.Substring(comma + 1).Trim(), @"^-?\d+$")) s = s.Substring(0, comma);
            }
            s = Environment.ExpandEnvironmentVariables(s.Trim());
            return s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? s : null;
        }

        private static IEnumerable<RegistryKey> Roots(string subKey)
        {
            var roots = new List<RegistryKey>();
            foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
                foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
                {
                    try
                    {
                        var k = RegistryKey.OpenBaseKey(hive, view).OpenSubKey(subKey);
                        if (k != null) roots.Add(k);
                    }
                    catch (Exception ex) { Log.Warn("Registry unreadable " + subKey + ": " + ex.Message); }
                }
            return roots;
        }

        // ---------------- Store app paths ----------------

        private static readonly Regex PackageFolder = new Regex(@"\\WindowsApps\\(?<name>[^\\_]+)_(?<ver>[\d.]+)_(?<arch>[^\\_]*)_(?<res>[^\\_]*)_(?<pub>[a-z0-9]{13})\\(?<rel>.+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>
        /// A program inside C:\Program Files\WindowsApps (a Store app's versioned folder) becomes
        /// shell:AppsFolder\Family!AppId, which keeps working after the app updates and starts it properly.
        /// Anything else is returned unchanged.
        /// </summary>
        public static string StoreTargetFor(string exePath)
        {
            if (string.IsNullOrWhiteSpace(exePath)) return exePath;
            var m = PackageFolder.Match(exePath.Trim().Trim('"'));
            if (!m.Success) return exePath;
            string family = m.Groups["name"].Value + "_" + m.Groups["pub"].Value;
            string appId = "App";
            try
            {
                string dir = exePath.Trim().Trim('"');
                dir = dir.Substring(0, dir.Length - m.Groups["rel"].Value.Length);
                string manifest = Path.Combine(dir, "AppxManifest.xml");
                string id = File.Exists(manifest) ? AppIdFromManifest(File.ReadAllText(manifest), m.Groups["rel"].Value) : null;
                if (!string.IsNullOrEmpty(id)) appId = id;
            }
            catch (Exception ex) { Log.Warn("Store app manifest unreadable: " + ex.Message); }
            return StorePrefix + family + "!" + appId;
        }

        /// <summary>The Application Id whose Executable is the given package-relative path (or the first application).</summary>
        internal static string AppIdFromManifest(string xml, string relativeExe)
        {
            var doc = new XmlDocument { XmlResolver = null };
            using (var r = XmlReader.Create(new StringReader(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }))
                doc.Load(r);
            string first = null;
            foreach (XmlElement app in doc.GetElementsByTagName("*").OfType<XmlElement>().Where(e => e.LocalName == "Application"))
            {
                string id = app.GetAttribute("Id");
                if (string.IsNullOrEmpty(id)) continue;
                first = first ?? id;
                string exe = app.GetAttribute("Executable").Replace('/', '\\');
                if (!string.IsNullOrEmpty(relativeExe) && string.Equals(exe, relativeExe.Replace('/', '\\'), StringComparison.OrdinalIgnoreCase)) return id;
            }
            return first;
        }

        // ---------------- installed? icon? launch ----------------

        /// <summary>True when the program file exists, or the Store app is installed.</summary>
        public static bool Exists(string target)
        {
            if (string.IsNullOrWhiteSpace(target)) return false;
            if (IsStoreTarget(target)) return ShellItemExists(target);
            try { return File.Exists(Environment.ExpandEnvironmentVariables(target.Trim().Trim('"'))); } catch { return false; }
        }

        private static bool ShellItemExists(string parsingName)
        {
            try
            {
                var iid = typeof(IShellItem).GUID;
                if (SHCreateItemFromParsingName(parsingName, IntPtr.Zero, ref iid, out object item) != 0 || item == null) return false;
                Marshal.ReleaseComObject(item);
                return true;
            }
            catch { return false; }
        }

        private static readonly Dictionary<string, ImageSource> IconCache = new Dictionary<string, ImageSource>(StringComparer.OrdinalIgnoreCase);

        /// <summary>The app's own icon (exe icon, or a Store app's logo), or null. Call on the UI thread; results are cached.</summary>
        public static ImageSource Icon(string target, int size = 32)
        {
            if (string.IsNullOrWhiteSpace(target)) return null;
            string key = size + "|" + target;
            if (IconCache.TryGetValue(key, out var cached)) return cached;
            ImageSource result = null;
            IntPtr hbmp = IntPtr.Zero;
            object item = null;
            try
            {
                string parsing = IsStoreTarget(target) ? target : Environment.ExpandEnvironmentVariables(target.Trim().Trim('"'));
                if (IsStoreTarget(target) || File.Exists(parsing))
                {
                    var iid = typeof(IShellItemImageFactory).GUID;
                    if (SHCreateItemFromParsingName(parsing, IntPtr.Zero, ref iid, out item) == 0 && item is IShellItemImageFactory factory)
                    {
                        if (factory.GetImage(new SIZE { cx = size, cy = size }, SIIGBF.ICONONLY | SIIGBF.BIGGERSIZEOK, out hbmp) == 0 && hbmp != IntPtr.Zero)
                        {
                            result = FromHBitmap(hbmp);
                            result?.Freeze();
                        }
                    }
                }
            }
            catch (Exception ex) { Log.Warn("No icon for " + target + ": " + ex.Message); }
            finally
            {
                if (hbmp != IntPtr.Zero) DeleteObject(hbmp);
                if (item != null) Marshal.ReleaseComObject(item);
            }
            IconCache[key] = result;
            return result;
        }

        /// <summary>
        /// Reads the shell's 32-bit premultiplied bitmap with its alpha intact (Imaging.CreateBitmapSourceFromHBitmap
        /// drops alpha and gives icons black corners). A bitmap with no alpha at all is taken as opaque.
        /// </summary>
        private static BitmapSource FromHBitmap(IntPtr hbmp)
        {
            var bm = new BITMAP();
            if (GetObject(hbmp, Marshal.SizeOf(typeof(BITMAP)), ref bm) == 0 || bm.bmWidth <= 0 || bm.bmHeight == 0) return null;
            int w = bm.bmWidth, h = Math.Abs(bm.bmHeight);
            var bi = new BITMAPINFOHEADER { biSize = Marshal.SizeOf(typeof(BITMAPINFOHEADER)), biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 };
            var px = new byte[w * h * 4];
            IntPtr dc = GetDC(IntPtr.Zero);
            try { if (GetDIBits(dc, hbmp, 0, (uint)h, px, ref bi, 0) == 0) return null; }
            finally { ReleaseDC(IntPtr.Zero, dc); }
            bool anyAlpha = false;
            for (int i = 3; i < px.Length; i += 4) if (px[i] != 0) { anyAlpha = true; break; }
            if (!anyAlpha) for (int i = 3; i < px.Length; i += 4) px[i] = 255;
            return BitmapSource.Create(w, h, 96, 96, PixelFormats.Pbgra32, null, px, w * 4);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAP { public int bmType, bmWidth, bmHeight, bmWidthBytes; public ushort bmPlanes, bmBitsPixel; public IntPtr bmBits; }

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFOHEADER { public int biSize, biWidth, biHeight; public short biPlanes, biBitCount; public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant; }

        [DllImport("gdi32.dll")] private static extern int GetObject(IntPtr h, int size, ref BITMAP bm);
        [DllImport("gdi32.dll")] private static extern int GetDIBits(IntPtr dc, IntPtr bmp, uint start, uint lines, [Out] byte[] bits, ref BITMAPINFOHEADER bi, uint usage);
        [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);

        /// <summary>Starts a Store app with a file, as Explorer's "Open with" does.</summary>
        public static void ActivateForFile(string target, string file)
        {
            string aumid = StoreAumid(target) ?? throw new ArgumentException("Not a Store app: " + target);
            var iid = typeof(IShellItem).GUID;
            int hr = SHCreateItemFromParsingName(file, IntPtr.Zero, ref iid, out object item);
            if (hr != 0) Marshal.ThrowExceptionForHR(hr);
            IShellItemArray array = null;
            try
            {
                hr = SHCreateShellItemArrayFromShellItem((IShellItem)item, typeof(IShellItemArray).GUID, out array);
                if (hr != 0) Marshal.ThrowExceptionForHR(hr);
                var mgr = (IApplicationActivationManager)new ApplicationActivationManager();
                try
                {
                    hr = mgr.ActivateForFile(aumid, array, "open", out uint pid);
                    if (hr != 0) Marshal.ThrowExceptionForHR(hr);
                    Log.Info("Started " + aumid + " (process " + pid + ") with " + file);
                }
                finally { Marshal.ReleaseComObject(mgr); }
            }
            finally
            {
                if (array != null) Marshal.ReleaseComObject(array);
                Marshal.ReleaseComObject(item);
            }
        }

        // ---------------- helpers ----------------

        private static T OnSta<T>(Func<T> work) where T : class
        {
            if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA) return work();
            T result = null;
            var t = new Thread(() => { try { result = work(); } catch (Exception ex) { Log.Warn("App list failed: " + ex.Message); } }) { IsBackground = true };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            t.Join(TimeSpan.FromSeconds(30));
            return result;
        }

        private static object Call(object target, string method, params object[] args) =>
            target.GetType().InvokeMember(method, BindingFlags.InvokeMethod, null, target, args);

        private static object Get(object target, string property) =>
            target.GetType().InvokeMember(property, BindingFlags.GetProperty, null, target, null);

        // ---------------- interop ----------------

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
        private static extern int SHCreateItemFromParsingName(string path, IntPtr pbc, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object item);

        [DllImport("shell32.dll", PreserveSig = true)]
        private static extern int SHCreateShellItemArrayFromShellItem(IShellItem item, [MarshalAs(UnmanagedType.LPStruct)] Guid riid, out IShellItemArray array);

        [DllImport("shell32.dll", PreserveSig = true)]
        private static extern int SHGetKnownFolderPath(ref Guid id, uint flags, IntPtr token, out IntPtr path);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr handle);

        [StructLayout(LayoutKind.Sequential)]
        private struct SIZE { public int cx; public int cy; }

        [Flags]
        private enum SIIGBF { RESIZETOFIT = 0, BIGGERSIZEOK = 1, MEMORYONLY = 2, ICONONLY = 4, THUMBNAILONLY = 8, INCACHEONLY = 16 }

        [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItem
        {
            void BindToHandler(IntPtr pbc, [MarshalAs(UnmanagedType.LPStruct)] Guid bhid, [MarshalAs(UnmanagedType.LPStruct)] Guid riid, out IntPtr ppv);
            void GetParent(out IShellItem ppsi);
            void GetDisplayName(uint sigdnName, out IntPtr ppszName);
            void GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
            void Compare(IShellItem psi, uint hint, out int piOrder);
        }

        [ComImport, Guid("b63ea76d-1f85-456f-a19c-48159efa858b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItemArray { }

        [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItemImageFactory
        {
            [PreserveSig] int GetImage(SIZE size, SIIGBF flags, out IntPtr phbm);
        }

        [ComImport, Guid("2e941141-7f97-4756-ba1d-9decde894a3d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IApplicationActivationManager
        {
            [PreserveSig] int ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string appUserModelId, [MarshalAs(UnmanagedType.LPWStr)] string arguments, uint options, out uint processId);
            [PreserveSig] int ActivateForFile([MarshalAs(UnmanagedType.LPWStr)] string appUserModelId, IShellItemArray itemArray, [MarshalAs(UnmanagedType.LPWStr)] string verb, out uint processId);
            [PreserveSig] int ActivateForProtocol([MarshalAs(UnmanagedType.LPWStr)] string appUserModelId, IShellItemArray itemArray, out uint processId);
        }

        [ComImport, Guid("45BA127D-10A8-46EA-8AB7-56EA9078943C")]
        private class ApplicationActivationManager { }

        [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
        private class ShellLink { }

        [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellLinkW
        {
            void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder pszFile, int cch, IntPtr pfd, uint fFlags);
        }

        [ComImport, Guid("0000010b-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPersistFile
        {
            void GetClassID(out Guid pClassID);
            [PreserveSig] int IsDirty();
            void Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);
        }
    }
}
