using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Xml.Linq;
using Microsoft.Win32;
using NoCap.Editor;

namespace NoCap
{
    internal static partial class SelfTest
    {
        /// <summary>Windows 11's short File Explorer menu: the sparse package's manifest, the IExplorerCommand class in and out of process, and the classic entry left as it was.</summary>
        private static void TestExplorerMenu(AppSettings settings)
        {
            var classicBefore = ClassicEntrySnapshot();
            try
            {
                ExplorerMenuManifest();
                ExplorerMenuPackage();
                ExplorerMenuCommand();
                ExplorerMenuServer();
                ExplorerMenuInstallerCommand();
            }
            finally
            {
                Check(ClassicEntrySnapshot() == classicBefore, "the classic Open in NoCap Editor entry is untouched (" + (classicBefore.Length == 0 ? "not added on this machine" : "added") + ")");
                Check(ExplorerVerb.KeyPath == @"Software\Classes\SystemFileAssociations\image\shell\NoCap.Edit" && ExplorerVerb.Command(@"C:\Apps\NoCap.exe") == "\"C:\\Apps\\NoCap.exe\" --editor \"%1\"",
                    "the classic entry keeps its key and command for Windows 7, 10 and Show more options");
            }
        }

        private static string ClassicEntrySnapshot()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(ExplorerVerb.KeyPath))
                using (var c = Registry.CurrentUser.OpenSubKey(ExplorerVerb.KeyPath + @"\command"))
                    return k == null ? "" : k.GetValue("") + "|" + k.GetValue("Icon") + "|" + c?.GetValue("");
            }
            catch (Exception ex) { return "unreadable: " + ex.Message; }
        }

        private static void ExplorerMenuManifest()
        {
            string xml = ExplorerPackage.TemplateManifest();
            Check(xml != null, "the sparse package manifest is built into NoCap.exe");
            if (xml == null) return;
            var m = ExplorerPackage.Parse(xml);
            var msix = OwnMsixElement();
            Check(msix != null, "NoCap.exe's own manifest has the msix element that gives it package identity");
            if (msix != null)
            {
                Check((string)msix.Attribute("publisher") == m.Publisher, "its publisher matches the package's: " + m.Publisher);
                Check((string)msix.Attribute("packageName") == m.Name, "its package name matches: " + m.Name);
                Check((string)msix.Attribute("applicationId") == m.ApplicationId, "its application id matches: " + m.ApplicationId);
            }
            Check(m.Publisher != null && m.Publisher.StartsWith("CN=", StringComparison.Ordinal), "the publisher is a certificate subject (release.yml checks it against the real signature)");
            Check(m.Version == "0.0.0.0", "the template's version is filled in when the package is built");
            Check(m.Executable == ExplorerPackage.ExeName && m.ServerExecutable == ExplorerPackage.ExeName, "the app and its COM server are NoCap.exe in the external location");
            Check(m.ServerArguments == ExplorerCommandServer.Argument, "Windows starts the server with " + ExplorerCommandServer.Argument);
            Check(string.Equals(m.ServerClassId, ExplorerCommand.ClassId, StringComparison.OrdinalIgnoreCase), "the COM server offers the ExplorerCommand class");
            var want = ExplorerCommand.ImageExtensions.OrderBy(e => e).ToList();
            var got = m.ItemTypes.OrderBy(e => e).ToList();
            Check(want.SequenceEqual(got), "the menu is offered for exactly the editor's picture types (" + string.Join(" ", got) + ")");
            Check(!got.Contains(".nocap") && want.Count == EditorWindow.OpenableExtensions.Length - 1, ".nocap projects are left out");
            Check(m.VerbClassIds.Count == got.Count && m.VerbClassIds.All(c => c == ExplorerCommand.ClassId), "every picture type points at the same class");
            Check(m.AllowExternalContent && !m.ListedInStart, "a package with an external location that adds nothing to Start");
            Check(!ExplorerPackage.OsSupports(new Version(6, 1, 7601)) && !ExplorerPackage.OsSupports(new Version(10, 0, 19045)) && ExplorerPackage.OsSupports(new Version(10, 0, 22000)) && ExplorerPackage.OsSupports(new Version(10, 0, 26100)),
                "registered on Windows 11 only (Windows 10's menu already shows the classic entry)");
            Check(ExplorerPackage.CanServeFrom(@"C:\Apps\NoCap.exe") && !ExplorerPackage.CanServeFrom(@"C:\Downloads\NoCap (1).exe"), "a renamed NoCap.exe isn't registered (the package names NoCap.exe)");
            Check(ExplorerPackage.SameFolder(@"C:\Apps\NoCap\", @"c:\apps\nocap") && !ExplorerPackage.SameFolder(@"C:\Apps\NoCap", @"C:\Apps\NoCap2"), "external locations compare as folders");
        }

        /// <summary>The msix element of the manifest compiled into this NoCap.exe (RT_MANIFEST 1), or null.</summary>
        private static XElement OwnMsixElement()
        {
            IntPtr module = GetModuleHandle(null);
            IntPtr res = FindResource(module, (IntPtr)1, (IntPtr)24);
            if (res == IntPtr.Zero) return null;
            int size = (int)SizeofResource(module, res);
            IntPtr data = LockResource(LoadResource(module, res));
            var bytes = new byte[size];
            Marshal.Copy(data, bytes, 0, size);
            string text = Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');
            XNamespace ns = "urn:schemas-microsoft-com:msix.v1";
            return XDocument.Parse(text).Root.Element(ns + "msix");
        }

        private static void ExplorerMenuPackage()
        {
            var msix = ExplorerPackage.EmbeddedPackage();
            if (msix == null)
            {
                if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true") Fail("CI builds NoCap.exe with the File Explorer package (-p:SparsePackage), but this one has none");
                else Skip("this build has no File Explorer package (built without -p:SparsePackage), so a local build never registers one");
                return;
            }
            string inner = ExplorerPackage.ManifestIn(msix);
            Check(inner != null, "the embedded .msix holds AppxManifest.xml");
            if (inner == null) return;
            var m = ExplorerPackage.Parse(inner);
            var t = ExplorerPackage.Parse(ExplorerPackage.TemplateManifest());
            Check(m.Name == t.Name && m.Publisher == t.Publisher && m.ApplicationId == t.ApplicationId && m.ServerClassId == t.ServerClassId && m.ItemTypes.SequenceEqual(t.ItemTypes),
                "the packed manifest is the template's");
            Check(m.Version == AppPaths.CurrentVersionText + ".0", "the package has NoCap's version (" + m.Version + ")");
            using (var zip = new System.IO.Compression.ZipArchive(new MemoryStream(msix)))
            {
                Check(zip.GetEntry("AppxBlockMap.xml") != null && zip.GetEntry("[Content_Types].xml") != null, "it was packed by makeappx (block map and content types)");
                Check(zip.GetEntry("Assets/NoCapEditor.png") != null, "it carries the logo the manifest names");
                Check(!zip.Entries.Any(e => e.FullName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || e.FullName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)), "and no program files (NoCap.exe stays where it is)");
            }
            if (ExplorerPackage.IsSigned(msix)) { Skip("this build's package is signed; registering it isn't tried by the self-test"); return; }
            string why = ExplorerPackage.Register(AppPaths.ExecutablePath);
            Check(why != null && (why.Contains("signed") || why.Contains("Windows 11")), "an unsigned package is never handed to Windows: " + why);
            Skip("registering the package needs the release's signed .msix; CI's package is unsigned, so the short-menu entry itself can only be seen on a real Windows 11 desktop");
        }

        private static void ExplorerMenuCommand()
        {
            string dir = WorkDir("explorer-menu");
            string png = Path.Combine(dir, "first picture.png"), jpg = Path.Combine(dir, "second.JPG"), txt = Path.Combine(dir, "notes.txt"), project = Path.Combine(dir, "project.nocap");
            foreach (var f in new[] { png, jpg, txt, project }) File.WriteAllBytes(f, new byte[] { 1 });
            var oldLaunch = ExplorerCommand.Launch;
            var oldOn = ExplorerCommand.TurnedOn;
            var launched = new List<KeyValuePair<string, string>>();
            ExplorerCommand.Launch = (exe, args) => launched.Add(new KeyValuePair<string, string>(exe, args));
            ExplorerCommand.TurnedOn = () => true;
            IExplorerCommand cmd = new ExplorerCommand();
            try
            {
                Check(cmd.GetTitle(null, out IntPtr title) == 0 && TakeString(title) == "Open in NoCap Editor", "GetTitle: Open in NoCap Editor");
                Check(cmd.GetIcon(null, out IntPtr icon) == 0, "GetIcon answers");
                string ic = TakeString(icon);
                Check(ic.EndsWith(",0") && File.Exists(ic.Substring(0, ic.Length - 2)), "with the editor icon or NoCap.exe's own: " + ic);
                Check(cmd.GetFlags(out uint flags) == 0 && flags == 0 && cmd.EnumSubCommands(out IntPtr sub) != 0 && sub == IntPtr.Zero, "one plain entry, no submenu");
                Check(cmd.GetCanonicalName(out Guid g) == 0 && g != Guid.Empty, "it has a canonical name");

                Check(StateFor(cmd, png) == ExplorerCommand.ECS_ENABLED, "GetState shows it for a .png");
                Check(StateFor(cmd, jpg) == ExplorerCommand.ECS_ENABLED, "and for a .JPG (any case)");
                Check(StateFor(cmd, txt) == ExplorerCommand.ECS_HIDDEN, "hides it for a text file");
                Check(StateFor(cmd, project) == ExplorerCommand.ECS_HIDDEN, "and for a .nocap project (that opens by double-click)");
                Check(StateFor(cmd, txt, png) == ExplorerCommand.ECS_ENABLED, "shows it when a picture is among the selection");
                Check(cmd.GetState(null, false, out uint none) == 0 && none == ExplorerCommand.ECS_HIDDEN, "hides it with nothing selected");
                ExplorerCommand.TurnedOn = () => false;
                Check(StateFor(cmd, png) == ExplorerCommand.ECS_HIDDEN, "hides it at once when Settings turned the entry off");
                ExplorerCommand.TurnedOn = () => true;

                using (var items = ItemArray(png, txt, jpg))
                    Check(items.Array != null && cmd.Invoke(items.Array, IntPtr.Zero) == 0, "Invoke answers for a picture, a text file and another picture");
                Check(launched.Count == 1 && launched[0].Key == AppPaths.ExecutablePath, "it starts this NoCap.exe once");
                if (launched.Count == 1)
                {
                    var args = SplitCommandLine(launched[0].Value);
                    Check(args.FirstOrDefault() == "--editor", "with --editor: " + launched[0].Value);
                    var files = NoCapApp.EditorFileArgs(args.ToArray());
                    Check(files.Count == 2 && files.Contains(Path.GetFullPath(png)) && files.Contains(Path.GetFullPath(jpg)), "and both pictures, which the editor opens (the text file is left out)");
                }
                launched.Clear();
                using (var items = ItemArray(txt)) cmd.Invoke(items.Array, IntPtr.Zero);
                Check(launched.Count == 0, "nothing starts for a selection without pictures");

                var many = Enumerable.Range(0, 400).Select(i => @"C:\A very long folder name for testing\" + new string('x', 120) + i + ".png").ToList();
                var lines = ExplorerCommand.EditorArguments(many);
                Check(lines.Count > 1 && lines.All(l => l.Length <= 30000 && l.StartsWith("--editor \"")), "a huge selection is split into command lines Windows accepts (" + lines.Count + ")");
                Check(lines.SelectMany(l => SplitCommandLine(l).Skip(1)).SequenceEqual(many), "without losing or reordering a file");

                var factory = new ExplorerCommandFactory();
                Guid iid = typeof(IExplorerCommand).GUID;
                Check(factory.CreateInstance(IntPtr.Zero, ref iid, out IntPtr p) == 0 && p != IntPtr.Zero, "the class factory hands out an IExplorerCommand");
                if (p != IntPtr.Zero) Marshal.Release(p);
                Check(factory.CreateInstance(new IntPtr(1), ref iid, out IntPtr q) == unchecked((int)0x80040110) && q == IntPtr.Zero, "and refuses aggregation");
            }
            finally
            {
                ExplorerCommand.Launch = oldLaunch;
                ExplorerCommand.TurnedOn = oldOn;
            }
        }

        /// <summary>
        /// Out of process, as Explorer uses it: <c>NoCap.exe --explorer-command</c> runs as its own process (started here, where
        /// Windows starts it from the package on a real desktop), and the calls go through Windows' own IExplorerCommand and
        /// IShellItemArray proxies. Then, as a note, the same server started by COM itself from a test-only LocalServer32 entry.
        /// </summary>
        private static void ExplorerMenuServer()
        {
            string dir = WorkDir("explorer-menu");
            string png = Path.Combine(dir, "first picture.png"), txt = Path.Combine(dir, "notes.txt");
            string log = Path.Combine(dir, "server.log");
            try { File.Delete(log); } catch (IOException) { }
            object obj = null;
            Process server = null;
            bool elevated = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
            var root = elevated ? Registry.LocalMachine : Registry.CurrentUser; // elevated processes ignore per-user COM classes
            string key = @"Software\Classes\CLSID\{" + ExplorerCommand.ClassId + "}";
            try
            {
                // the class is known to COM for this test only (removed below); the running server answers for it
                using (var k = root.CreateSubKey(key + @"\LocalServer32"))
                    k.SetValue("", "\"" + AppPaths.ExecutablePath + "\" " + ExplorerCommandServer.Argument + " " + ExplorerCommandServer.TestArgument + " \"" + log + "\"");
                server = Process.Start(new ProcessStartInfo(AppPaths.ExecutablePath, ExplorerCommandServer.Argument + " " + ExplorerCommandServer.TestArgument + " \"" + log + "\"") { UseShellExecute = false });
                var sw = Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < 20000 && !server.HasExited && !ReadServerLog(log).Contains("registered")) Thread.Sleep(50);
                string started = ReadServerLog(log);
                Check(started.Contains("started ") && started.Contains("registered STA"), "NoCap.exe " + ExplorerCommandServer.Argument + " registers the class from its own process (" + sw.ElapsedMilliseconds + " ms): " + OneLine(started));
                Guid clsid = new Guid(ExplorerCommand.ClassId), iid = typeof(IExplorerCommand).GUID;
                int hr = CoCreateInstance(ref clsid, IntPtr.Zero, 4 /* CLSCTX_LOCAL_SERVER */, ref iid, out IntPtr ptr);
                Check(hr == 0 && ptr != IntPtr.Zero, "COM hands out the command from that process (0x" + hr.ToString("X8") + ")");
                if (hr != 0) return;
                obj = Marshal.GetObjectForIUnknown(ptr);
                Marshal.Release(ptr);
                Check(Marshal.IsComObject(obj), "through a proxy (another process), as Explorer sees it");
                var cmd = (IExplorerCommand)obj;
                Check(cmd.GetTitle(null, out IntPtr title) == 0 && TakeString(title) == "Open in NoCap Editor", "GetTitle crosses the process boundary");
                Check(cmd.GetIcon(null, out IntPtr icon) == 0 && (TakeString(icon) ?? "").EndsWith(",0"), "GetIcon too");
                uint st = StateFor(cmd, png);
                Check(ExplorerVerb.IsAdded() ? st == ExplorerCommand.ECS_ENABLED : st == ExplorerCommand.ECS_HIDDEN,
                    "GetState in the server follows the classic entry (" + (ExplorerVerb.IsAdded() ? "on here, so shown" : "off here, so hidden") + ")");
                using (var items = ItemArray(png, txt)) Check(cmd.Invoke(items.Array, IntPtr.Zero) == 0, "Invoke crosses the process boundary with the selected files");
                string text = ReadServerLog(log);
                Check(text.Contains("launch " + AppPaths.ExecutablePath + " --editor \"" + png + "\"") && !text.Contains("notes.txt"), "the server reads the paths from Explorer's item array and would open the picture only");
            }
            catch (Exception ex) { Fail("out-of-process command: " + ex.Message); }
            finally
            {
                if (obj != null) Marshal.FinalReleaseComObject(obj);
                try { root.DeleteSubKeyTree(key, false); } catch (Exception) { }
            }
            if (server != null)
            {
                bool gone = server.WaitForExit(20000);
                Check(gone && server.ExitCode == 0 && ReadServerLog(log).Contains("stopped"), "the server closes by itself once Explorer leaves it alone");
                if (!gone) try { server.Kill(); } catch (Exception) { }
                server.Dispose();
            }
            ExplorerServerStartedByCom();
        }

        /// <summary>
        /// A note, not a check: COM starting the server from a classic LocalServer32 entry (registered for this test only and
        /// removed). On GitHub's runner Windows didn't accept the class from a server it had started this way (0x80080005)
        /// while the same server started directly works; Explorer starts it through the package instead, which only a real
        /// Windows 11 desktop can show.
        /// </summary>
        private static void ExplorerServerStartedByCom()
        {
            string log = Path.Combine(WorkDir("explorer-menu"), "server-com.log");
            try { File.Delete(log); } catch (IOException) { }
            bool elevated = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
            var root = elevated ? Registry.LocalMachine : Registry.CurrentUser; // elevated processes ignore per-user COM classes
            string key = @"Software\Classes\CLSID\{" + ExplorerCommand.ClassId + "}";
            try
            {
                using (var k = root.CreateSubKey(key + @"\LocalServer32"))
                    k.SetValue("", "\"" + AppPaths.ExecutablePath + "\" " + ExplorerCommandServer.Argument + " " + ExplorerCommandServer.TestArgument + " \"" + log + "\"");
                Guid clsid = new Guid(ExplorerCommand.ClassId), iid = typeof(IExplorerCommand).GUID;
                var sw = Stopwatch.StartNew();
                int hr = CoCreateInstance(ref clsid, IntPtr.Zero, 4, ref iid, out IntPtr ptr);
                if (ptr != IntPtr.Zero) Marshal.Release(ptr);
                Line("  note COM starting the server itself (" + (elevated ? "HKLM" : "HKCU") + " LocalServer32): 0x" + hr.ToString("X8") + " in " + sw.ElapsedMilliseconds + " ms; server log: " + OneLine(ReadServerLog(log)));
            }
            catch (Exception ex) { Line("  note COM starting the server itself: " + ex.Message); }
            finally { try { root.DeleteSubKeyTree(key, false); } catch (Exception) { } }
            var wait = Stopwatch.StartNew();
            while (wait.ElapsedMilliseconds < 20000 && ReadServerLog(log).Contains("started ") && !ReadServerLog(log).Contains("stopped")) Thread.Sleep(100);
        }

        private static string ReadServerLog(string file)
        {
            try { return File.Exists(file) ? File.ReadAllText(file) : ""; }
            catch (IOException) { return ""; }
        }

        private static string OneLine(string s) => string.IsNullOrWhiteSpace(s) ? "(empty)" : s.Trim().Replace("\r", "").Replace("\n", " | ");

        /// <summary><c>NoCap.exe --explorer-package register</c> as the installer runs it: never fails setup.</summary>
        private static void ExplorerMenuInstallerCommand()
        {
            string profile = Path.Combine(WorkDir("explorer-menu"), "installer-profile");
            var psi = new ProcessStartInfo(AppPaths.ExecutablePath, ExplorerPackage.Argument + " register") { UseShellExecute = false };
            psi.EnvironmentVariables["NOCAP_PROFILE_DIR"] = profile;
            var sw = Stopwatch.StartNew();
            using (var p = Process.Start(psi))
            {
                bool done = p.WaitForExit(90000);
                Check(done && p.ExitCode == 0, "the installer's register step exits 0 (" + sw.ElapsedMilliseconds + " ms)");
                if (!done) { try { p.Kill(); } catch (Exception) { } return; }
            }
            string logFile = Path.Combine(profile, "local", "logs", "nocap.log");
            string text = File.Exists(logFile) ? File.ReadAllText(logFile) : "";
            if (ExplorerPackage.OsSupports() && ExplorerPackage.EmbeddedPackage() != null)
                Check(text.Contains("Explorer menu: register skipped or failed") && text.Contains("signed"), "and logs why it didn't register CI's unsigned package");
            else Skip("this Windows or build has nothing to register, so the register step only exits");
            Check(!File.Exists(Path.Combine(profile, "roaming", "settings.json")), "it starts nothing else of NoCap (no settings written)");
        }

        private static uint StateFor(IExplorerCommand cmd, params string[] files)
        {
            using (var items = ItemArray(files))
                return cmd.GetState(items.Array, false, out uint state) == 0 ? state : uint.MaxValue;
        }

        private static string TakeString(IntPtr p)
        {
            if (p == IntPtr.Zero) return null;
            try { return Marshal.PtrToStringUni(p); }
            finally { Marshal.FreeCoTaskMem(p); }
        }

        private static List<string> SplitCommandLine(string args)
        {
            IntPtr argv = CommandLineToArgvW("x.exe " + args, out int n);
            var list = new List<string>();
            try { for (int i = 1; i < n; i++) list.Add(Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, i * IntPtr.Size))); }
            finally { LocalFree(argv); }
            return list;
        }

        /// <summary>A shell item array for files, as Explorer passes the selection.</summary>
        private sealed class ShellItems : IDisposable
        {
            public IExplorerShellItemArray Array;
            public void Dispose() { if (Array != null) Marshal.ReleaseComObject(Array); Array = null; }
        }

        private static ShellItems ItemArray(params string[] files)
        {
            var pidls = new IntPtr[files.Length];
            try
            {
                for (int i = 0; i < files.Length; i++)
                    if (SHParseDisplayName(files[i], IntPtr.Zero, out pidls[i], 0, out uint _) != 0) throw new IOException("Couldn't parse " + files[i]);
                int hr = SHCreateShellItemArrayFromIDLists((uint)pidls.Length, pidls, out IExplorerShellItemArray array);
                if (hr != 0) throw new COMException("SHCreateShellItemArrayFromIDLists failed", hr);
                return new ShellItems { Array = array };
            }
            finally { foreach (var p in pidls) if (p != IntPtr.Zero) Marshal.FreeCoTaskMem(p); }
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHParseDisplayName(string name, IntPtr bindingContext, out IntPtr pidl, uint sfgaoIn, out uint sfgaoOut);
        [DllImport("shell32.dll")] private static extern int SHCreateShellItemArrayFromIDLists(uint cidl, IntPtr[] rgpidl, out IExplorerShellItemArray array);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CommandLineToArgvW(string cmdLine, out int numArgs);
        [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr mem);
        [DllImport("ole32.dll")] private static extern int CoCreateInstance(ref Guid clsid, IntPtr outer, uint context, ref Guid iid, out IntPtr ppv);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string name);
        [DllImport("kernel32.dll")] private static extern IntPtr FindResource(IntPtr module, IntPtr name, IntPtr type);
        [DllImport("kernel32.dll")] private static extern IntPtr LoadResource(IntPtr module, IntPtr resInfo);
        [DllImport("kernel32.dll")] private static extern IntPtr LockResource(IntPtr resData);
        [DllImport("kernel32.dll")] private static extern uint SizeofResource(IntPtr module, IntPtr resInfo);
    }
}
