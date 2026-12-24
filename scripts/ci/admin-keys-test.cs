// End-to-end check of Capture/AdminKeys.cs, started by admin-keys-test.ps1 as administrator:
// a normal NoCap must open its region picker on PrtScn while an administrator window is in front.
// "start" runs NoCap as another account, "window" is the administrator window, "check <on|off>" presses the keys. Compiled with the C# 5 compiler Windows has.
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

static class AdminKeysTest
{
    const byte PrtScn = 0x2C, Esc = 0x1B;
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc f, IntPtr l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out int pid);
    [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
    [DllImport("advapi32.dll")] static extern bool OpenProcessToken(IntPtr p, uint access, out IntPtr token);
    [DllImport("advapi32.dll")] static extern bool GetTokenInformation(IntPtr t, int what, IntPtr b, int n, out int needed);
    [DllImport("advapi32.dll")] static extern IntPtr GetSidSubAuthority(IntPtr sid, int i);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct STARTUPINFO { public int cb; public string a, desktop, title; public int x, y, w, h, cw, ch, fill, flags; public short show, cb2; public IntPtr r2, i, o, e; }
    [StructLayout(LayoutKind.Sequential)] struct PROCESS_INFORMATION { public IntPtr process, thread; public int pid, tid; }
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CreateProcessWithLogonW(string user, string domain, string password, int flags, string app, string cmd, int create, IntPtr env, string dir, ref STARTUPINFO si, out PROCESS_INFORMATION pi);

    /// <summary>Starts a program as another local administrator: Windows gives that sign-in the normal, limited rights a person's desktop has.</summary>
    static int StartAs(string user, string password, string exe, string cmd)
    {
        var si = new STARTUPINFO(); si.cb = Marshal.SizeOf(typeof(STARTUPINFO)); PROCESS_INFORMATION pi;
        bool ok = CreateProcessWithLogonW(user, ".", password, 1, exe, "\"" + exe + "\" " + cmd, 0, IntPtr.Zero, "C:\\", ref si, out pi);
        if (!ok) Console.WriteLine("  FAIL starting " + exe + " as " + user + ": error " + Marshal.GetLastWin32Error());
        return ok ? 0 : 1;
    }

    static int Level(Process p)
    {
        IntPtr token; int n;
        if (!OpenProcessToken(p.Handle, 8, out token)) return -1;
        IntPtr b = Marshal.AllocHGlobal(256);
        GetTokenInformation(token, 25, b, 256, out n);
        return Marshal.ReadInt32(GetSidSubAuthority(Marshal.ReadIntPtr(b), 0));
    }

    static bool Wait(int ms, Func<bool> done)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < ms) { if (done()) return true; Thread.Sleep(50); }
        return done();
    }

    static IntPtr Picker()
    {
        IntPtr found = IntPtr.Zero;
        EnumWindows(delegate(IntPtr h, IntPtr l)
        {
            var s = new StringBuilder(64); GetWindowText(h, s, 64);
            if (IsWindowVisible(h) && s.ToString() == "NoCap region") { found = h; return false; }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    static int Count(int level) { int n = 0; foreach (var p in Process.GetProcessesByName("NoCap")) { try { if (Level(p) == level) n++; } catch { } } return n; }

    static void Press(byte vk) { keybd_event(vk, 0, 0, UIntPtr.Zero); Thread.Sleep(80); keybd_event(vk, 0, 2, UIntPtr.Zero); }

    static int failed;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what); if (!ok) failed++; }

    [STAThread]
    static int Main(string[] a)
    {
        if (a[0] == "window")
        {
            var f = new Form { Text = "Administrator window", Width = 500, Height = 300 };
            f.Shown += delegate { f.Activate(); SetForegroundWindow(f.Handle); };
            Application.Run(f);
            return 0;
        }
        if (a[0] == "start") return StartAs(a[1], a[2], a[3], a[4]);
        Process.EnterDebugMode(); // NoCap runs as another account
        bool on = a[1] == "on";
        Console.WriteLine("Shortcuts over administrator programs: " + a[1]);
        Check(Wait(20000, delegate { return Count(0x2000) == 1; }), "NoCap runs as a normal app");
        Thread.Sleep(4000); // tray, hotkeys
        var win = Process.Start(new ProcessStartInfo(Process.GetCurrentProcess().MainModule.FileName, "window") { UseShellExecute = false });
        try
        {
            Wait(10000, delegate { win.Refresh(); return win.MainWindowHandle != IntPtr.Zero; });
            Check(Level(win) == 0x3000, "the window in front runs as administrator");
            if (on) Check(Wait(15000, delegate { return Count(0x3000) == 1; }), "the helper starts as administrator when that window comes to the front");
            Thread.Sleep(1500);
            SetForegroundWindow(win.MainWindowHandle);
            Check(Wait(3000, delegate { int pid; GetWindowThreadProcessId(GetForegroundWindow(), out pid); return pid == win.Id; }), "and has the focus");
            Thread.Sleep(500);
            Press(PrtScn);
            if (!on) { Thread.Sleep(3000); Check(Picker() == IntPtr.Zero, "PrtScn doesn't reach NoCap (Windows withholds it)"); return failed; }
            Check(Wait(5000, delegate { return Picker() != IntPtr.Zero; }), "PrtScn opens the region picker");
            Check(Wait(2000, delegate { return Picker() != IntPtr.Zero && GetForegroundWindow() == Picker(); }), "the picker has the keyboard");
            Thread.Sleep(500);
            Press(Esc);
            if (!Wait(1500, delegate { return Picker() == IntPtr.Zero; })) Press(Esc);
            Check(Wait(2000, delegate { return Picker() == IntPtr.Zero; }), "Esc closes it");
            foreach (var p in Process.GetProcessesByName("NoCap")) if (Level(p) == 0x2000) p.Kill();
            Check(Wait(3000, delegate { return Process.GetProcessesByName("NoCap").Length == 0; }), "the helper ends with NoCap");
            return failed;
        }
        finally { try { win.Kill(); } catch { } }
    }
}
