using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace NoCap.Editor
{
    // Shell interfaces as shobjidl_core.h declares them. They are public because COM only sees public types.

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IExplorerShellItem
    {
        [PreserveSig] int BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int GetParent(out IExplorerShellItem ppsi);
        [PreserveSig] int GetDisplayName(uint sigdnName, out IntPtr ppszName);
        [PreserveSig] int GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
        [PreserveSig] int Compare(IExplorerShellItem psi, uint hint, out int piOrder);
    }

    [ComImport, Guid("b63ea76d-1f85-456f-a19c-48159efa858b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IExplorerShellItemArray
    {
        [PreserveSig] int BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppvOut);
        [PreserveSig] int GetPropertyStore(int flags, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int GetPropertyDescriptionList(IntPtr keyType, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int GetAttributes(int attribFlags, uint sfgaoMask, out uint psfgaoAttribs);
        [PreserveSig] int GetCount(out uint pdwNumItems);
        [PreserveSig] int GetItemAt(uint dwIndex, out IExplorerShellItem ppsi);
        [PreserveSig] int EnumItems(out IntPtr ppenumShellItems);
    }

    /// <summary>IExplorerCommand: one entry on File Explorer's right-click menu (Windows 11's short menu takes only these).</summary>
    [ComImport, Guid("a08ce4d0-fa25-44ab-b57c-c7b1c323e0b9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IExplorerCommand
    {
        [PreserveSig] int GetTitle(IExplorerShellItemArray psiItemArray, out IntPtr ppszName);
        [PreserveSig] int GetIcon(IExplorerShellItemArray psiItemArray, out IntPtr ppszIcon);
        [PreserveSig] int GetToolTip(IExplorerShellItemArray psiItemArray, out IntPtr ppszInfotip);
        [PreserveSig] int GetCanonicalName(out Guid pguidCommandName);
        [PreserveSig] int GetState(IExplorerShellItemArray psiItemArray, [MarshalAs(UnmanagedType.Bool)] bool fOkToBeSlow, out uint pCmdState);
        [PreserveSig] int Invoke(IExplorerShellItemArray psiItemArray, IntPtr pbc);
        [PreserveSig] int GetFlags(out uint pFlags);
        [PreserveSig] int EnumSubCommands(out IntPtr ppEnum);
    }

    [ComImport, Guid("00000001-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IExplorerClassFactory
    {
        [PreserveSig] int CreateInstance(IntPtr pUnkOuter, ref Guid riid, out IntPtr ppvObject);
        [PreserveSig] int LockServer([MarshalAs(UnmanagedType.Bool)] bool fLock);
    }

    /// <summary>
    /// "Open in NoCap Editor" on Windows 11's short File Explorer menu. Windows starts <c>NoCap.exe --explorer-command</c>
    /// (the com:ExeServer of NoCap's sparse package, installer/sparse/AppxManifest.xml) and asks this class, out of
    /// process, so the .NET runtime is never loaded into explorer.exe. Invoke starts <c>NoCap.exe --editor "file" ...</c>,
    /// the same command the classic entry runs, so the running NoCap opens them (NoCapApp.EditorTools).
    /// </summary>
    [ComVisible(true), Guid(ClassId), ClassInterface(ClassInterfaceType.None)]
    public sealed class ExplorerCommand : IExplorerCommand
    {
        public const string ClassId = "3943a8ca-2378-4129-b3fb-b539738e0eb9";
        public const string Title = "Open in NoCap Editor";
        internal static readonly Guid CanonicalName = new Guid("8d1f3f0e-4f0c-4d5e-9a63-2f7d1c0b5a71");

        private const int S_OK = 0, E_FAIL = unchecked((int)0x80004005), E_NOTIMPL = unchecked((int)0x80004001), E_POINTER = unchecked((int)0x80004003);
        internal const uint ECS_ENABLED = 0, ECS_HIDDEN = 2;
        private const uint SIGDN_FILESYSPATH = 0x80058000;

        /// <summary>Starts NoCap.exe with these arguments. The self-test swaps it to record the call instead.</summary>
        internal static Action<string, string> Launch = (exe, args) =>
        {
            var psi = new ProcessStartInfo(exe, args) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe) ?? "" };
            using (Process.Start(psi)) { }
        };

        /// <summary>Whether the entry is switched on: it follows the classic entry (Settings > Editor, or the installer). Self-test hook.</summary>
        internal static Func<bool> TurnedOn = () => ExplorerVerb.IsAdded();

        /// <summary>Called on every request from Explorer, so the server knows it is still wanted.</summary>
        internal static Action Touched;

        /// <summary>Pictures the editor opens (EditorWindow.OpenableExtensions without NoCap's own .nocap projects).</summary>
        internal static IEnumerable<string> ImageExtensions => EditorWindow.OpenableExtensions.Where(e => e != ".nocap");

        internal static bool IsImage(string path)
        {
            try { return !string.IsNullOrEmpty(path) && ImageExtensions.Contains(Path.GetExtension(path).ToLowerInvariant()); }
            catch (ArgumentException) { return false; }
        }

        public int GetTitle(IExplorerShellItemArray items, out IntPtr name)
        {
            Touched?.Invoke();
            name = Marshal.StringToCoTaskMemUni(Title);
            return S_OK;
        }

        public int GetIcon(IExplorerShellItemArray items, out IntPtr icon)
        {
            Touched?.Invoke();
            icon = Marshal.StringToCoTaskMemUni(IconLocation());
            return S_OK;
        }

        /// <summary>The NoCap Editor icon file (as the classic entry shows), else NoCap.exe's own icon. Explorer takes "path,index" without quotes.</summary>
        internal static string IconLocation()
        {
            string ico = null;
            try
            {
                string beside = Path.Combine(AppPaths.ExecutableDirectory, Ui.AppIcons.EditorIconFileName);
                string local = Path.Combine(AppPaths.LocalDirectory, Ui.AppIcons.EditorIconFileName);
                ico = File.Exists(beside) ? beside : File.Exists(local) ? local : null;
            }
            catch (Exception) { }
            return (ico ?? AppPaths.ExecutablePath) + ",0";
        }

        public int GetToolTip(IExplorerShellItemArray items, out IntPtr tip) { tip = IntPtr.Zero; return E_NOTIMPL; }

        public int GetCanonicalName(out Guid guid) { guid = CanonicalName; return S_OK; }

        public int GetState(IExplorerShellItemArray items, bool okToBeSlow, out uint state)
        {
            Touched?.Invoke();
            state = ECS_HIDDEN;
            try
            {
                if (TurnedOn() && Paths(items).Any(IsImage)) state = ECS_ENABLED;
                return S_OK;
            }
            catch (Exception ex) { Log.Warn("Explorer menu: GetState failed: " + ex.Message); return S_OK; }
        }

        public int Invoke(IExplorerShellItemArray items, IntPtr bindContext)
        {
            Touched?.Invoke();
            try
            {
                var files = Paths(items).Where(p => IsImage(p) && File.Exists(p)).ToList();
                if (files.Count == 0) return S_OK;
                AllowSetForegroundWindow(-1); // ASFW_ANY: the NoCap that opens them may bring its editor to the front
                foreach (string args in EditorArguments(files)) Launch(AppPaths.ExecutablePath, args);
                return S_OK;
            }
            catch (Exception ex) { Log.Warn("Explorer menu: opening the pictures failed: " + ex.Message); return E_FAIL; }
        }

        public int GetFlags(out uint flags) { flags = 0; return S_OK; } // ECF_DEFAULT

        public int EnumSubCommands(out IntPtr e) { e = IntPtr.Zero; return E_NOTIMPL; }

        /// <summary><c>--editor "a" "b"</c>, split so no command line passes 30,000 characters (Windows allows 32,767).</summary>
        internal static List<string> EditorArguments(IList<string> files)
        {
            var result = new List<string>();
            var sb = new StringBuilder();
            foreach (string f in files)
            {
                string quoted = " \"" + f + "\"";
                if (sb.Length > 0 && sb.Length + quoted.Length > 30000) { result.Add(sb.ToString()); sb.Clear(); }
                if (sb.Length == 0) sb.Append("--editor");
                sb.Append(quoted);
            }
            if (sb.Length > 0) result.Add(sb.ToString());
            return result;
        }

        /// <summary>The file system paths of the selected items (items with none, such as inside a zip, are left out).</summary>
        internal static List<string> Paths(IExplorerShellItemArray items)
        {
            var list = new List<string>();
            if (items == null || items.GetCount(out uint count) != S_OK) return list;
            for (uint i = 0; i < count; i++)
            {
                if (items.GetItemAt(i, out IExplorerShellItem item) != S_OK || item == null) continue;
                try
                {
                    if (item.GetDisplayName(SIGDN_FILESYSPATH, out IntPtr p) == S_OK && p != IntPtr.Zero)
                    {
                        try { list.Add(Marshal.PtrToStringUni(p)); }
                        finally { Marshal.FreeCoTaskMem(p); }
                    }
                }
                finally { Marshal.ReleaseComObject(item); }
            }
            return list;
        }

        [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(int processId);
    }

    /// <summary>Hands Windows a new <see cref="ExplorerCommand"/> for each request.</summary>
    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    public sealed class ExplorerCommandFactory : IExplorerClassFactory
    {
        private const int S_OK = 0, CLASS_E_NOAGGREGATION = unchecked((int)0x80040110);

        public int CreateInstance(IntPtr outer, ref Guid riid, out IntPtr ppv)
        {
            ppv = IntPtr.Zero;
            if (outer != IntPtr.Zero) return CLASS_E_NOAGGREGATION;
            ExplorerCommand.Touched?.Invoke();
            IntPtr unk = Marshal.GetIUnknownForObject(new ExplorerCommand());
            try
            {
                int hr = Marshal.QueryInterface(unk, ref riid, out ppv);
                Created?.Invoke(riid, hr);
                return hr;
            }
            finally { Marshal.Release(unk); }
        }

        public int LockServer(bool fLock) => S_OK;

        /// <summary>Self-test hook: each CreateInstance with the interface asked for and the result.</summary>
        internal static Action<Guid, int> Created;
    }

    /// <summary>
    /// <c>NoCap.exe --explorer-command</c>: the small COM server process Explorer starts for the entry. It registers the
    /// class, answers Explorer from a message loop, and closes itself once Explorer has left it alone for a while. It
    /// takes no single-instance lock, opens no window and starts nothing else of NoCap.
    /// </summary>
    internal static class ExplorerCommandServer
    {
        public const string Argument = "--explorer-command";
        private const uint CLSCTX_LOCAL_SERVER = 4, REGCLS_MULTIPLEUSE = 1, REGCLS_SUSPENDED = 4;

        /// <summary>Self-test only: <c>--explorer-test &lt;file&gt;</c> records each launch in that file instead of starting NoCap, and closes after 4 s of quiet.</summary>
        public const string TestArgument = "--explorer-test";

        /// <summary>Quiet time before the server closes.</summary>
        internal const int IdleMilliseconds = 3 * 60 * 1000;

        internal static int LastRegisterError;

        /// <summary>Registers the class object for other processes. Returns the cookie, or 0 (and logs) when Windows refused.</summary>
        internal static uint Register(object factory)
        {
            var clsid = new Guid(ExplorerCommand.ClassId);
            int hr = CoRegisterClassObject(ref clsid, factory, CLSCTX_LOCAL_SERVER, REGCLS_MULTIPLEUSE | REGCLS_SUSPENDED, out uint cookie);
            if (hr == 0) hr = CoResumeClassObjects(); // registered, then offered to Windows in one step
            if (hr != 0) { LastRegisterError = hr; Log.Warn("Explorer menu: registering the class failed 0x" + hr.ToString("X8")); if (cookie != 0) CoRevokeClassObject(cookie); return 0; }
            return cookie;
        }

        internal static void Revoke(uint cookie) { if (cookie != 0) CoRevokeClassObject(cookie); }

        public static int Run(string[] args)
        {
            uint cookie = 0;
            int i = Array.IndexOf(args, TestArgument);
            string testLog = i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
            try
            {
                int idle = IdleMilliseconds;
                if (testLog != null)
                {
                    idle = 4000;
                    ExplorerCommand.Launch = (exe, a) => File.AppendAllText(testLog, "launch " + exe + " " + a + Environment.NewLine);
                    File.AppendAllText(testLog, "started " + Process.GetCurrentProcess().Id + Environment.NewLine);
                    ExplorerCommandFactory.Created = (iid, hr) => File.AppendAllText(testLog, "create " + iid + " 0x" + hr.ToString("X8") + Environment.NewLine);
                }
                int last = Environment.TickCount;
                ExplorerCommand.Touched = () => last = Environment.TickCount;
                cookie = Register(new ExplorerCommandFactory());
                if (testLog != null) File.AppendAllText(testLog, (cookie != 0 ? "registered" : "not registered") + " " + System.Threading.Thread.CurrentThread.GetApartmentState() + Environment.NewLine);
                if (cookie == 0) return 2;
                using (var timer = new System.Windows.Forms.Timer { Interval = Math.Min(5000, idle / 4) })
                {
                    timer.Tick += (s, e) => { if (unchecked(Environment.TickCount - last) >= idle) System.Windows.Forms.Application.ExitThread(); };
                    timer.Start();
                    System.Windows.Forms.Application.Run(); // the message loop that delivers Explorer's calls (STA)
                }
                return 0;
            }
            catch (Exception ex)
            {
                Log.Error("Explorer menu server failed", ex);
                if (testLog != null) try { File.AppendAllText(testLog, "error " + ex + Environment.NewLine); } catch (IOException) { }
                return 1;
            }
            finally
            {
                Revoke(cookie);
                if (testLog != null) try { File.AppendAllText(testLog, "stopped" + Environment.NewLine); } catch (IOException) { }
            }
        }

        [DllImport("ole32.dll")] private static extern int CoRegisterClassObject(ref Guid rclsid, [MarshalAs(UnmanagedType.IUnknown)] object pUnk, uint dwClsContext, uint flags, out uint lpdwRegister);
        [DllImport("ole32.dll")] private static extern int CoRevokeClassObject(uint dwRegister);
        [DllImport("ole32.dll")] private static extern int CoResumeClassObjects();
    }
}
