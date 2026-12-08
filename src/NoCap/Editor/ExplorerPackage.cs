using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace NoCap.Editor
{
    /// <summary>
    /// NoCap's sparse package (installer/sparse/AppxManifest.xml): registered on Windows 11 so "Open in NoCap Editor" is on
    /// File Explorer's short right-click menu, next to the classic entry (<see cref="ExplorerVerb"/>, which stays for
    /// "Show more options", Windows 7 and Windows 10). The signed .msix is embedded in NoCap.exe by the release build and
    /// written out when it is registered, with this NoCap.exe's folder as its external location.
    ///
    /// It follows the classic entry: the installer and Settings > Editor switch both, and at start the copy the classic
    /// entry opens brings the package up to its own version. Nothing here may break anything: every failure is logged and
    /// the classic entry keeps working.
    /// </summary>
    internal static class ExplorerPackage
    {
        public const string Argument = "--explorer-package";
        internal const string ManifestResource = "NoCap.Explorer.AppxManifest.xml";
        internal const string PackageResource = "NoCap.Explorer.msix";
        internal const string ExeName = "NoCap.exe";

        private static readonly object Gate = new object();
        private static Task _queue = Task.FromResult(0);
        private static volatile bool _removeAtExit;

        /// <summary>True when turning the entry off has to wait for NoCap to close (Windows would close a running NoCap to remove its package).</summary>
        internal static bool RemovalPending => _removeAtExit;

        // ---------------- what the package says ----------------

        internal sealed class Manifest
        {
            public string Name, Publisher, Version, ApplicationId, Executable, ServerExecutable, ServerArguments, ServerClassId;
            public bool AllowExternalContent, ListedInStart;
            public List<string> ItemTypes = new List<string>();
            public List<string> VerbClassIds = new List<string>();
        }

        internal static Manifest Parse(string xml)
        {
            var doc = XDocument.Parse(xml);
            XNamespace f = "http://schemas.microsoft.com/appx/manifest/foundation/windows10";
            XNamespace uap = "http://schemas.microsoft.com/appx/manifest/uap/windows10";
            XNamespace uap10 = "http://schemas.microsoft.com/appx/manifest/uap/windows10/10";
            XNamespace d5 = "http://schemas.microsoft.com/appx/manifest/desktop/windows10/5";
            XNamespace com = "http://schemas.microsoft.com/appx/manifest/com/windows10";
            var id = doc.Root.Element(f + "Identity");
            var app = doc.Root.Element(f + "Applications")?.Element(f + "Application");
            var exe = doc.Descendants(com + "ExeServer").FirstOrDefault();
            var m = new Manifest
            {
                Name = (string)id?.Attribute("Name"),
                Publisher = (string)id?.Attribute("Publisher"),
                Version = (string)id?.Attribute("Version"),
                ApplicationId = (string)app?.Attribute("Id"),
                Executable = (string)app?.Attribute("Executable"),
                ServerExecutable = (string)exe?.Attribute("Executable"),
                ServerArguments = (string)exe?.Attribute("Arguments"),
                ServerClassId = (string)exe?.Element(com + "Class")?.Attribute("Id"),
                AllowExternalContent = string.Equals((string)doc.Root.Element(f + "Properties")?.Element(uap10 + "AllowExternalContent"), "true", StringComparison.OrdinalIgnoreCase),
                ListedInStart = !string.Equals((string)app?.Element(uap + "VisualElements")?.Attribute("AppListEntry"), "none", StringComparison.OrdinalIgnoreCase),
            };
            foreach (var t in doc.Descendants(d5 + "ItemType"))
            {
                m.ItemTypes.Add(((string)t.Attribute("Type") ?? "").ToLowerInvariant());
                foreach (var v in t.Elements(d5 + "Verb")) m.VerbClassIds.Add(((string)v.Attribute("Clsid") ?? "").ToLowerInvariant());
            }
            return m;
        }

        /// <summary>installer/sparse/AppxManifest.xml as built into NoCap.exe (always there, also in builds without the package).</summary>
        internal static string TemplateManifest()
        {
            using (var s = typeof(ExplorerPackage).Assembly.GetManifestResourceStream(ManifestResource))
            {
                if (s == null) return null;
                using (var r = new StreamReader(s, Encoding.UTF8)) return r.ReadToEnd();
            }
        }

        /// <summary>The .msix built into this NoCap.exe, or null (local and Linux builds have none, so they never register it).</summary>
        internal static byte[] EmbeddedPackage()
        {
            using (var s = typeof(ExplorerPackage).Assembly.GetManifestResourceStream(PackageResource))
            {
                if (s == null) return null;
                using (var ms = new MemoryStream()) { s.CopyTo(ms); return ms.ToArray(); }
            }
        }

        /// <summary>AppxManifest.xml inside a .msix, or null.</summary>
        internal static string ManifestIn(byte[] msix)
        {
            using (var zip = new ZipArchive(new MemoryStream(msix), ZipArchiveMode.Read))
            {
                var e = zip.GetEntry("AppxManifest.xml");
                if (e == null) return null;
                using (var r = new StreamReader(e.Open(), Encoding.UTF8)) return r.ReadToEnd();
            }
        }

        /// <summary>True when the .msix carries a signature (the release build signs it; CI's test build doesn't).</summary>
        internal static bool IsSigned(byte[] msix)
        {
            using (var zip = new ZipArchive(new MemoryStream(msix), ZipArchiveMode.Read)) return zip.GetEntry("AppxSignature.p7x") != null;
        }

        // ---------------- when it applies ----------------

        /// <summary>Windows 11 (build 22000) and later. Windows 10 2004+ could take the package too, but its menu already shows the classic entry, so it would only list it twice.</summary>
        internal static bool OsSupports(Version v) => v != null && (v.Major > 10 || (v.Major == 10 && v.Build >= 22000));
        internal static bool OsSupports() => Environment.OSVersion.Platform == PlatformID.Win32NT && OsSupports(Environment.OSVersion.Version);

        /// <summary>The package's Executable is NoCap.exe, so a renamed copy ("NoCap (1).exe") can't be its external location.</summary>
        internal static bool CanServeFrom(string exe) => string.Equals(Path.GetFileName(exe), ExeName, StringComparison.OrdinalIgnoreCase);

        /// <summary>This process's package full name (it has one when Windows started it as part of the registered package), or null.</summary>
        internal static string CurrentPackageFullName()
        {
            try
            {
                int len = 0;
                int rc = GetCurrentPackageFullName(ref len, null);
                if (rc != 122) return null; // ERROR_INSUFFICIENT_BUFFER; APPMODEL_ERROR_NO_PACKAGE (15700) when there is none
                var sb = new StringBuilder(len);
                return GetCurrentPackageFullName(ref len, sb) == 0 ? sb.ToString() : null;
            }
            catch (EntryPointNotFoundException) { return null; } // Windows 7
            catch (DllNotFoundException) { return null; }
        }

        internal static bool InOwnPackage(string name)
        {
            string full = CurrentPackageFullName();
            return full != null && full.StartsWith(name + "_", StringComparison.OrdinalIgnoreCase);
        }

        internal static bool SameFolder(string a, string b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
            try { return string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase); }
            catch (Exception) { return false; }
        }

        // ---------------- registering and removing ----------------

        /// <summary>Registers the embedded package with <paramref name="exe"/>'s folder as its external location. Null when done, otherwise why not.</summary>
        internal static string Register(string exe)
        {
            if (!OsSupports()) return "needs Windows 11";
            if (!CanServeFrom(exe)) return "NoCap.exe has another name (" + Path.GetFileName(exe) + ")";
            var msix = EmbeddedPackage();
            if (msix == null) return "this build has no File Explorer package";
            if (!IsSigned(msix)) return "this build's File Explorer package isn't signed";
            var m = Parse(ManifestIn(msix));
            string folder = Path.GetDirectoryName(Path.GetFullPath(exe));
            try
            {
                var now = Deployment.Find(m.Name, m.Publisher);
                if (now != null && now.Version == m.Version && SameFolder(now.ExternalPath, folder)) return null; // already there
                // Never change the package from a process running inside it (any NoCap.exe started while it is registered,
                // the installer's register step included): Windows would defer the change until that process ends and then
                // finish it without the external location, and every later start of NoCap.exe fails with "Install failed"
                // (0x80073CF9, v0.1.99). The installer removes the package first, so its register step runs outside it.
                if (CurrentPackageFullName() != null) return "NoCap is running inside the package " + now?.Version + "; the installer updates it";
                if (now != null && !SameFolder(now.ExternalPath, folder))
                {
                    string err = Deployment.Remove(now.FullName); // another folder: start clean so the new location is taken
                    if (err != null) Log.Warn("Explorer menu: removing the package registered for " + now.ExternalPath + " failed: " + err);
                }
                string dir = Path.Combine(AppPaths.LocalDirectory, "explorer-menu");
                Directory.CreateDirectory(dir);
                string file = Path.Combine(dir, "NoCap-" + m.Version + ".msix");
                File.WriteAllBytes(file, msix);
                foreach (var old in Directory.GetFiles(dir, "*.msix").Where(f => !string.Equals(f, file, StringComparison.OrdinalIgnoreCase)))
                    try { File.Delete(old); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                string error = Deployment.Add(file, folder);
                if (error == null) Log.Info("Explorer menu: package " + m.Version + " registered for " + folder);
                return error;
            }
            catch (Exception ex) { return ex.Message; }
        }

        /// <summary>Removes the package if it is registered. Null when done (or nothing to do), otherwise why not.</summary>
        internal static string Remove()
        {
            if (!OsSupports()) return null;
            try
            {
                var m = Parse(TemplateManifest());
                var now = Deployment.Find(m.Name, m.Publisher);
                if (now == null) return null;
                string error = Deployment.Remove(now.FullName);
                if (error == null) Log.Info("Explorer menu: package removed");
                return error;
            }
            catch (Exception ex) { return ex.Message; }
        }

        /// <summary>Runs one step at a time, off the UI thread; failures are logged, never shown or thrown.</summary>
        private static Task Queue(string what, Func<string> step)
        {
            lock (Gate)
            {
                _queue = _queue.ContinueWith(_ =>
                {
                    try { string err = step(); if (err != null) Log.Warn("Explorer menu: " + what + " skipped or failed: " + err); }
                    catch (Exception ex) { Log.Warn("Explorer menu: " + what + " failed: " + ex.Message); }
                }, TaskScheduler.Default);
                return _queue;
            }
        }

        /// <summary>Settings > Editor's switch: the package follows the classic entry.</summary>
        internal static Task SetTurnedOn(bool on, string exe)
        {
            if (!OsSupports()) return Task.FromResult(0);
            if (on) { _removeAtExit = false; return Queue("registering", () => Register(exe)); }
            return Queue("removing", RemoveNowOrAtExit);
        }

        /// <summary>Removes the package now, or when NoCap closes if this NoCap runs inside it (the entry is hidden at once either way: it checks the classic entry).</summary>
        private static string RemoveNowOrAtExit()
        {
            var m = Parse(TemplateManifest());
            if (InOwnPackage(m.Name))
            {
                if (Deployment.Find(m.Name, m.Publisher) != null) { _removeAtExit = true; Log.Info("Explorer menu: package will be removed when NoCap closes"); }
                return null;
            }
            return Remove();
        }

        /// <summary>
        /// At start, off the UI thread. The copy the classic entry opens keeps the package at its own version and folder;
        /// with the classic entry gone the package goes too. Any other copy of NoCap leaves it alone.
        /// </summary>
        internal static void SyncAtStart(string exe)
        {
            if (!OsSupports() || !CanServeFrom(exe)) return;
            Queue("checking", () =>
            {
                if (EmbeddedPackage() == null) return null;
                string target = ExplorerVerb.Target();
                if (target != null && string.Equals(Path.GetFullPath(target), Path.GetFullPath(exe), StringComparison.OrdinalIgnoreCase)) return Register(exe);
                if (!ExplorerVerb.IsAdded()) return RemoveNowOrAtExit();
                return null;
            });
        }

        /// <summary>When NoCap closes: a removal that had to wait for it (Windows may end this process to finish it).</summary>
        internal static void FinishAtExit()
        {
            if (!_removeAtExit) return;
            try
            {
                if (ExplorerVerb.IsAdded()) return; // switched back on meanwhile
                string err = null;
                var t = Task.Run(() => err = Remove());
                if (!t.Wait(15000)) err = "timed out";
                if (err != null) Log.Warn("Explorer menu: removing the package at exit failed: " + err);
            }
            catch (Exception ex) { Log.Warn("Explorer menu: removing the package at exit failed: " + ex.Message); }
        }

        /// <summary><c>NoCap.exe --explorer-package register|remove</c>, run by the installer. Always exits 0 so setup never fails over it.</summary>
        internal static int RunCommand(string verb)
        {
            try
            {
                if (!OsSupports()) return 0;
                string err = null;
                var t = Task.Run(() => err = verb == "remove" ? Remove() : verb == "register" ? Register(AppPaths.ExecutablePath) : "unknown request " + verb);
                if (!t.Wait(120000)) err = "timed out";
                if (err != null) Log.Warn("Explorer menu: " + verb + " skipped or failed: " + err);
            }
            catch (Exception ex) { Log.Warn("Explorer menu: " + verb + " failed: " + ex.Message); }
            return 0;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern int GetCurrentPackageFullName(ref int packageFullNameLength, StringBuilder packageFullName);

        internal sealed class Registered { public string FullName, Version, ExternalPath; }

        /// <summary>
        /// The only part that names Windows Runtime types (Windows.Management.Deployment). Callers check
        /// <see cref="OsSupports()"/> first, and every method is kept out of line, so the JIT never compiles one on Windows 7.
        /// </summary>
        private static class Deployment
        {
            [MethodImpl(MethodImplOptions.NoInlining)]
            public static Registered Find(string name, string publisher)
            {
                var pm = new Windows.Management.Deployment.PackageManager();
                var p = pm.FindPackagesForUser("", name, publisher).FirstOrDefault();
                if (p == null) return null;
                var v = p.Id.Version;
                string path = null;
                try { path = p.EffectiveExternalPath; } catch (Exception) { }
                return new Registered { FullName = p.Id.FullName, Version = v.Major + "." + v.Minor + "." + v.Build + "." + v.Revision, ExternalPath = path };
            }

            [MethodImpl(MethodImplOptions.NoInlining)]
            public static string Add(string msixFile, string externalFolder)
            {
                var pm = new Windows.Management.Deployment.PackageManager();
                var options = new Windows.Management.Deployment.AddPackageOptions
                {
                    ExternalLocationUri = new Uri(externalFolder.TrimEnd('\\') + "\\"),
                    // No DeferRegistrationWhenPackagesAreInUse: a deferred registration of a sparse package is finished later
                    // without its external location and breaks every start of NoCap.exe. While a NoCap from the package runs,
                    // this fails instead (logged) and the registered version keeps working.
                    ForceUpdateFromAnyVersion = true, // the copy the classic entry opens decides the version, also an older one
                };
                var result = pm.AddPackageByUriAsync(new Uri(msixFile), options).AsTask().GetAwaiter().GetResult();
                return result.ExtendedErrorCode == null ? null : result.ErrorText + " (0x" + result.ExtendedErrorCode.HResult.ToString("X8") + ")";
            }

            [MethodImpl(MethodImplOptions.NoInlining)]
            public static string Remove(string fullName)
            {
                var pm = new Windows.Management.Deployment.PackageManager();
                var result = pm.RemovePackageAsync(fullName).AsTask().GetAwaiter().GetResult();
                return result.ExtendedErrorCode == null ? null : result.ErrorText + " (0x" + result.ExtendedErrorCode.HResult.ToString("X8") + ")";
            }
        }
    }
}
