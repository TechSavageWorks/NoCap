using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace NoCap
{
    /// <summary>An external program in the Send to > Open with list (stored in settings).</summary>
    [DataContract]
    public sealed class OpenWithProgram : IExtensibleDataObject
    {
        [DataMember(Order = 1)] public string Name { get; set; }
        [DataMember(Order = 2)] public string Path { get; set; }
        /// <summary>Command-line arguments; {file} is the capture's full path, {folder} its folder, {name} its file name.</summary>
        [DataMember(Order = 3)] public string Arguments { get; set; }
        public ExtensionDataObject ExtensionData { get; set; }
    }
}

namespace NoCap.Output
{
    internal static class OpenWith
    {
        public const string DefaultArguments = "\"{file}\"";

        /// <summary>Fills the template in one pass (so a path that happens to contain "{name}" isn't expanded again); with no {file} placeholder the quoted path is appended.</summary>
        public static string ExpandArguments(string template, string file)
        {
            file = file ?? "";
            string t = string.IsNullOrWhiteSpace(template) ? DefaultArguments : template;
            if (t.IndexOf("{file}", StringComparison.OrdinalIgnoreCase) < 0) t = t.TrimEnd() + " " + DefaultArguments;
            string folder = "", name = "";
            try { folder = System.IO.Path.GetDirectoryName(file) ?? ""; name = System.IO.Path.GetFileName(file); } catch (ArgumentException) { }
            return Placeholder.Replace(t, m =>
            {
                switch (m.Groups[1].Value.ToLowerInvariant())
                {
                    case "file": return file;
                    case "folder": return folder;
                    default: return name;
                }
            }).Trim();
        }

        private static readonly Regex Placeholder = new Regex(@"\{(file|folder|name)\}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static void Run(OpenWithProgram program, string file)
        {
            if (program == null || string.IsNullOrWhiteSpace(program.Path)) throw new InvalidOperationException("No program is set for this entry.");
            string target = AppCatalog.StoreTargetFor(program.Path.Trim());
            if (AppCatalog.IsStoreTarget(target))
            {
                Log.Info("Open with " + program.Name + ": " + target + " " + file);
                AppCatalog.ActivateForFile(target, file);
                return;
            }
            string exe = Environment.ExpandEnvironmentVariables(target.Trim('"'));
            var psi = new ProcessStartInfo(exe, ExpandArguments(program.Arguments, file)) { UseShellExecute = true };
            try { psi.WorkingDirectory = System.IO.Path.GetDirectoryName(file); } catch (ArgumentException) { }
            Log.Info("Open with " + program.Name + ": " + exe + " " + psi.Arguments);
            using (Process.Start(psi)) { }
        }

        /// <summary>A new list entry for an app found on this PC or picked by the user.</summary>
        public static OpenWithProgram FromApp(InstalledApp app) => new OpenWithProgram
        {
            Name = app.Name, Path = AppCatalog.StoreTargetFor(app.Target), Arguments = DefaultArguments,
        };

        /// <summary>
        /// Moves entries that point inside a Store app's versioned folder (C:\Program Files\WindowsApps\...) to the
        /// app itself, so they survive app updates and start properly. Returns true when anything changed.
        /// </summary>
        public static bool Migrate(AppSettings s)
        {
            bool changed = false;
            foreach (var p in s.OpenWithPrograms ?? new List<OpenWithProgram>())
            {
                string t = AppCatalog.StoreTargetFor(p.Path);
                if (!string.Equals(t, p.Path, StringComparison.Ordinal)) { Log.Info("Open with " + p.Name + ": " + p.Path + " -> " + t); p.Path = t; changed = true; }
            }
            return changed;
        }

        /// <summary>Seeds the list with editors found on this PC the first time (an empty list the user made stays empty).</summary>
        public static void EnsureSeeded(AppSettings s)
        {
            if (s.OpenWithPrograms != null) { Migrate(s); return; }
            s.OpenWithPrograms = new List<OpenWithProgram>();
            try { s.OpenWithPrograms.AddRange(Detect().Select(FromApp)); }
            catch (Exception ex) { Log.Warn("Looking for image editors failed: " + ex.Message); }
        }

        /// <summary>What "Find installed editors" did: the editors it added, and the ones already in the list.</summary>
        internal sealed class DetectResult
        {
            public List<string> Added = new List<string>();
            public List<string> AlreadyListed = new List<string>();
        }

        /// <summary>Adds detected editors that aren't in the list yet.</summary>
        public static DetectResult AddDetected(AppSettings s) => AddDetected(s, Detect());

        internal static DetectResult AddDetected(AppSettings s, IEnumerable<InstalledApp> found)
        {
            s.OpenWithPrograms = s.OpenWithPrograms ?? new List<OpenWithProgram>();
            Migrate(s);
            var r = new DetectResult();
            foreach (var app in found)
            {
                var entry = FromApp(app);
                var existing = s.OpenWithPrograms.FirstOrDefault(x => SameTarget(x.Path, entry.Path));
                if (existing != null) { r.AlreadyListed.Add(existing.Name); continue; }
                s.OpenWithPrograms.Add(entry);
                r.Added.Add(entry.Name);
            }
            return r;
        }

        internal static bool SameTarget(string a, string b)
        {
            a = AppCatalog.StoreTargetFor(a); b = AppCatalog.StoreTargetFor(b);
            if (AppCatalog.IsStoreTarget(a) || AppCatalog.IsStoreTarget(b)) return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
            return string.Equals(AppCatalog.NormalizePath(a), AppCatalog.NormalizePath(b), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>An image editor NoCap knows by name (as Windows lists it) and by program file name.</summary>
        internal sealed class KnownEditor
        {
            public string Name;
            public Regex Title;
            public string[] Exes;
            public KnownEditor(string name, string title, params string[] exes)
            {
                Name = name; Exes = exes;
                Title = new Regex(title, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            }
            public bool MatchesExe(string path)
            {
                string f;
                try { f = System.IO.Path.GetFileName(path ?? ""); } catch (ArgumentException) { return false; }
                return Exes.Any(e => e.Contains("*") ? Regex.IsMatch(f, "^" + Regex.Escape(e).Replace("\\*", ".*") + "$", RegexOptions.IgnoreCase) : string.Equals(f, e, StringComparison.OrdinalIgnoreCase));
            }
        }

        internal static readonly KnownEditor[] Editors =
        {
            new KnownEditor("Paint", @"^(Microsoft )?Paint$", "mspaint.exe"),
            new KnownEditor("Paint 3D", @"^Paint 3D$"),
            new KnownEditor("Paint.NET", @"^paint\.net\b", "PaintDotNet.exe"),
            new KnownEditor("Adobe Photoshop", @"^Adobe Photoshop(?! (Express|Lightroom|Elements|Camera Raw))\b", "Photoshop.exe"),
            new KnownEditor("Photoshop Elements", @"^(Adobe )?Photoshop Elements( \d+)?( Editor)?$", "PhotoshopElementsEditor.exe"),
            new KnownEditor("Photoshop Express", @"^(Adobe )?Photoshop Express$"),
            new KnownEditor("Adobe Illustrator", @"^Adobe Illustrator\b", "Illustrator.exe"),
            new KnownEditor("GIMP", @"^GIMP\b", "gimp-*.exe", "gimp.exe"),
            new KnownEditor("Krita", @"^Krita\b", "krita.exe"),
            new KnownEditor("Affinity Photo", @"^Affinity Photo\b"),
            new KnownEditor("Affinity Designer", @"^Affinity Designer\b"),
            new KnownEditor("Affinity", @"^Affinity$"),
            new KnownEditor("Snagit Editor", @"^Snagit( \d+)? Editor$", "SnagitEditor.exe"),
            new KnownEditor("IrfanView", @"^IrfanView\b", "i_view64.exe", "i_view32.exe"),
            new KnownEditor("XnView MP", @"^XnView( MP)?\b", "xnviewmp.exe", "xnview.exe"),
            new KnownEditor("FastStone Image Viewer", @"^FastStone Image Viewer\b", "FSViewer.exe"),
            new KnownEditor("Inkscape", @"^Inkscape\b", "inkscape.exe"),
            new KnownEditor("PaintShop Pro", @"PaintShop Pro\b", "Corel PaintShop Pro.exe", "Corel PaintShop Pro (64-bit).exe"),
            new KnownEditor("Pinta", @"^Pinta\b", "Pinta.exe"),
            new KnownEditor("Photo Pos Pro", @"^Photo Pos Pro\b"),
            new KnownEditor("Photos", @"^(Microsoft )?Photos$"),
        };

        /// <summary>Image editors on this PC, from the Start menu and Applications folder, App Paths, the installed programs list and usual folders.</summary>
        public static List<InstalledApp> Detect()
        {
            List<InstalledApp> listed = null, appPaths = null, uninstall = null;
            try { listed = AppCatalog.ListAll(); } catch (Exception ex) { Log.Warn("App list failed: " + ex.Message); }
            try { appPaths = AppCatalog.AppPaths(); } catch (Exception ex) { Log.Warn("App Paths failed: " + ex.Message); }
            try { uninstall = AppCatalog.UninstallEntries(); } catch (Exception ex) { Log.Warn("Installed programs list failed: " + ex.Message); }
            var found = DetectFrom(listed, appPaths, uninstall, FixedLocations(), AppCatalog.Exists);
            Log.Info("Image editors found: " + (found.Count == 0 ? "none" : string.Join("; ", found.Select(f => f.Name + " (" + f.Source + ")"))));
            return found;
        }

        /// <summary>The matching rules on their own, so the self-test can feed them made-up entries.</summary>
        internal static List<InstalledApp> DetectFrom(IEnumerable<InstalledApp> listed, IEnumerable<InstalledApp> appPaths, IEnumerable<InstalledApp> uninstall, IEnumerable<InstalledApp> fixedPaths, Func<string, bool> exists)
        {
            var found = new List<InstalledApp>();
            void Add(string name, string target, string source)
            {
                if (string.IsNullOrWhiteSpace(target)) return;
                target = AppCatalog.StoreTargetFor(target.Trim().Trim('"'));
                if (!exists(target)) return;
                if (found.Any(f => SameTarget(f.Target, target))) return;
                if (!AppCatalog.IsStoreTarget(target) && AppCatalog.IsNoise(name, target)) return;
                found.Add(new InstalledApp { Name = name, Target = target, Source = source });
            }

            foreach (var a in listed ?? Enumerable.Empty<InstalledApp>())
            {
                var ed = Editors.FirstOrDefault(e => e.Title.IsMatch(a.Name ?? ""));
                if (ed != null && !AppCatalog.IsNoise(a.Name, a.Target)) Add(a.Name.Trim(), a.Target, a.Source);
            }
            foreach (var a in appPaths ?? Enumerable.Empty<InstalledApp>())
            {
                var ed = Editors.FirstOrDefault(e => e.MatchesExe(a.Target));
                if (ed != null) Add(ed.Name, a.Target, a.Source);
            }
            foreach (var a in uninstall ?? Enumerable.Empty<InstalledApp>())
            {
                var ed = Editors.FirstOrDefault(e => e.Title.IsMatch(a.Name ?? ""));
                if (ed == null || AppCatalog.IsNoise(a.Name, "x.exe")) continue;
                string exe = a.Target != null && ed.MatchesExe(a.Target) ? a.Target : null;
                if (exe == null && !string.IsNullOrEmpty(a.InstallLocation))
                    foreach (var e in ed.Exes.Where(x => !x.Contains("*")))
                    {
                        string c = System.IO.Path.Combine(a.InstallLocation, e);
                        if (exists(c)) { exe = c; break; }
                    }
                if (exe == null && a.Target != null && !System.IO.Path.GetFileName(a.Target).StartsWith("unins", StringComparison.OrdinalIgnoreCase) && ed.Exes.Length == 0) exe = a.Target;
                Add(a.Name.Trim(), exe, a.Source);
            }
            foreach (var a in fixedPaths ?? Enumerable.Empty<InstalledApp>()) Add(a.Name, a.Target, a.Source);
            return found;
        }

        /// <summary>Where the classic editors install when nothing else lists them.</summary>
        private static List<InstalledApp> FixedLocations()
        {
            var list = new List<InstalledApp>();
            string sys = Environment.GetFolderPath(Environment.SpecialFolder.System);
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            void F(string name, string path) => list.Add(new InstalledApp { Name = name, Target = path, Source = "Usual folder" });
            F("Paint", System.IO.Path.Combine(local, "Microsoft", "WindowsApps", "mspaint.exe")); // Windows 11 Paint's app alias
            F("Paint", System.IO.Path.Combine(sys, "mspaint.exe"));
            foreach (var root in ProgramFilesRoots())
            {
                F("Paint.NET", System.IO.Path.Combine(root, "paint.net", "PaintDotNet.exe"));
                F("Krita", System.IO.Path.Combine(root, "Krita (x64)", "bin", "krita.exe"));
                F("IrfanView", System.IO.Path.Combine(root, "IrfanView", "i_view64.exe"));
                foreach (var dir in SafeDirs(root, "GIMP*"))
                {
                    var exe = SafeFiles(System.IO.Path.Combine(dir, "bin"), "gimp-*.exe").Where(f => !System.IO.Path.GetFileName(f).StartsWith("gimp-console", StringComparison.OrdinalIgnoreCase)).OrderByDescending(f => f).FirstOrDefault();
                    if (exe != null) F("GIMP", exe);
                }
                foreach (var dir in SafeDirs(System.IO.Path.Combine(root, "Adobe"), "Adobe Photoshop*"))
                    F(System.IO.Path.GetFileName(dir), System.IO.Path.Combine(dir, "Photoshop.exe"));
            }
            return list;
        }

        private static IEnumerable<string> ProgramFilesRoots() =>
            new[] { Environment.GetEnvironmentVariable("ProgramW6432"), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) }
                .Where(r => !string.IsNullOrEmpty(r)).Distinct(StringComparer.OrdinalIgnoreCase);

        private static IEnumerable<string> SafeDirs(string root, string pattern)
        {
            try { return Directory.Exists(root) ? Directory.GetDirectories(root, pattern) : new string[0]; } catch { return new string[0]; }
        }

        private static IEnumerable<string> SafeFiles(string dir, string pattern)
        {
            try { return Directory.Exists(dir) ? Directory.GetFiles(dir, pattern) : new string[0]; } catch { return new string[0]; }
        }
    }
}
