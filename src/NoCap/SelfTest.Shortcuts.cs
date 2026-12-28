using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Forms;
using System.Windows.Input;
using NoCap.Capture;
using NoCap.Editor;
using NoCap.Ui;

namespace NoCap
{
    internal static partial class SelfTest
    {
        /// <summary>v0.1.10: shortcuts ahead of every app, the stale hotkey note, the hold tip, the tray order, shortcut icons, Open in NoCap Editor.</summary>
        private static void TestShortcutFixes(AppSettings settings)
        {
            ShortcutsComeFirst();
            AdminShortcuts();
            HotkeyNotes(settings);
            HoldTip();
            TrayOrder();
            ShortcutIconFiles();
            OpenInEditorEntry();
        }

        private static void ShortcutsComeFirst()
        {
            bool everywhere = true, on = true;
            using (var hook = new RemoteKeyHook(() => on, () => RemoteKeyHook.DefaultApps, () => new List<KeyValuePair<HotkeyGesture, Action>>(), () => everywhere))
            {
                Check(hook.ShouldHook("notepad") && hook.ShouldHook("Claude") && hook.ShouldHook("mstsc"), "NoCap's hook goes first whatever window is in front (Notepad, Claude, Remote Desktop)");
                everywhere = false;
                Check(!hook.ShouldHook("notepad") && hook.ShouldHook("ScreenConnect.WindowsClient"), "with 'every app' off, only remote windows");
                on = false;
                Check(!hook.ShouldHook("mstsc"), "and none when the setting is off");
            }
            Check(RemoteKeyHook.IsRemoteApp("ConnectWiseControl.WindowsClient", RemoteKeyHook.DefaultApps), "a ConnectWise-branded ScreenConnect client counts as remote");

            // the real hook on its own thread: a key arriving through Windows is taken and runs the shortcut once
            HotkeyGesture.TryParse("F23", out var f23);
            int ran = 0;
            var bindings = new List<KeyValuePair<HotkeyGesture, Action>> { new KeyValuePair<HotkeyGesture, Action>(f23, () => ran++) };
            using (var hook = new RemoteKeyHook(() => true, () => RemoteKeyHook.DefaultApps, () => bindings, () => true) { TakeInjected = true })
            {
                hook.Start();
                var until = DateTime.UtcNow.AddSeconds(3);
                while (!hook.Hooked && DateTime.UtcNow < until) { Pump(); Thread.Sleep(20); }
                Check(hook.Hooked, "the shortcut hook is in place on its own thread");
                keybd_event(0x86, 0, 0, UIntPtr.Zero);          // F23 down
                keybd_event(0x86, 0, 2, UIntPtr.Zero);          // F23 up
                until = DateTime.UtcNow.AddSeconds(3);
                while (ran == 0 && DateTime.UtcNow < until) { Pump(); Thread.Sleep(20); }
                Check(ran == 1 && hook.Taken == 1, "a pressed shortcut is taken by the hook and runs once (" + ran + ", " + hook.Taken + ")");
                Thread.Sleep(2300); // the hook puts itself back first in line every 2 s
                Check(hook.Hooked, "and stays in place after putting itself back first in line");
                keybd_event(0x86, 0, 0, UIntPtr.Zero);
                keybd_event(0x86, 0, 2, UIntPtr.Zero);
                until = DateTime.UtcNow.AddSeconds(3);
                while (ran < 2 && DateTime.UtcNow < until) { Pump(); Thread.Sleep(20); }
                Check(ran == 2, "and still takes the shortcut afterwards (" + ran + ")");
            }

            var app = System.Windows.Application.Current as NoCapApp;
            if (app == null) { Skip("suspended shortcuts: no app"); return; }
            app.SuspendHotkeys();
            Check(app.ShortcutBindings().Count == 0, "while Settings records new keys the hook takes none");
            app.TryRegisterHotkeys();
            Check(app.ShortcutBindings().Count > 0, "and takes them again afterwards");
        }

        /// <summary>What NoCap and its administrator helper agree on; admin-keys-test.ps1 checks the two running together.</summary>
        private static void AdminShortcuts()
        {
            Check(!AppSettings.FromJson("{}").AdminShortcuts, "shortcuts over administrator programs are off until turned on");
            Check(Integrity.IsAbove(0x3000, 0x2000) && !Integrity.IsAbove(0x2000, 0x2000) && !Integrity.IsAbove(0x3000, 0x3000) && !Integrity.IsAbove(Integrity.Unknown, 0x2000),
                "only a window with higher rights than NoCap needs the helper");
            Check(Integrity.Own >= 0x1000, "NoCap can read its own rights level (0x" + Integrity.Own.ToString("X") + ")");

            HotkeyGesture G(string t) { HotkeyGesture.TryParse(t, out var g); return g; }
            var sent = new List<HotkeyGesture> { G("PrintScreen"), G("Ctrl+Shift+S"), G("F13"), G("A"), G("Shift+B") };
            var got = AdminKeysHelper.Parse(AdminKeysHelper.Format(sent));
            Check(got.Count == 5 && got[0].Equals(sent[0]) && got[1].Equals(sent[1]) && got[2].Equals(sent[2]), "the helper gets the shortcuts as they are");
            Check(got[3].IsEmpty && got[4].IsEmpty, "and refuses keys that only type text (A, Shift+B)");
            Check(AdminKeysHelper.Find(got, Keys.S, true, true, false, false) == 1 && AdminKeysHelper.Find(got, Keys.S, true, false, false, false) == -1
                && AdminKeysHelper.Find(got, Keys.A, false, false, false, false) == -1, "only the exact combination counts");

            int ran = 0;
            using (var keys = new AdminKeys(() => false, () => new List<KeyValuePair<HotkeyGesture, Action>>(), null, null))
            {
                keys.SetSentForTest(new List<KeyValuePair<HotkeyGesture, Action>> { new KeyValuePair<HotkeyGesture, Action>(G("PrintScreen"), () => ran++) });
                keys.OnLine("down 0");
                Check(keys.IsHeld(Keys.PrintScreen), "a key the helper took counts as held");
                keys.OnLine("up 0"); keys.OnLine("down 7"); keys.OnLine("nonsense");
                Pump();
                Check(ran == 1 && !keys.IsHeld(Keys.PrintScreen), "its shortcut runs once, and anything else is ignored (" + ran + ")");
            }
        }

        private static void HotkeyNotes(AppSettings settings)
        {
            var app = System.Windows.Application.Current as NoCapApp;
            if (app == null) { Skip("hotkey notes: no app"); return; }
            string region = settings.GetHotkey(CaptureAction.Region), scroll = settings.GetHotkey(CaptureAction.Scrolling);
            var sw = new SettingsWindow(app) { Width = 960, Height = 700, WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, ShowActivated = false };
            try
            {
                settings.SetHotkey(CaptureAction.Region, "PrintScreen");
                sw.Show(); sw.Navigate("hotkeys"); Pump();
                sw.TestMacroKey(CaptureAction.Scrolling, Key.F13); Pump();
                Check(settings.GetHotkey(CaptureAction.Scrolling) == "F13", "a macro key that sends F13 sets F13 (" + settings.GetHotkey(CaptureAction.Scrolling) + ")");
                string note = sw.HotkeyNote(CaptureAction.Scrolling) ?? "";
                Check(!note.Contains("already used"), "letting go of PrtScn afterwards leaves no 'PrtScn is already used' note (" + note + ")");

                string seen = sw.TestConflictThenLeave(CaptureAction.Scrolling, "PrintScreen"); Pump();
                Check(seen != null && seen.Contains("already used"), "trying keys another shortcut has still says so while you're there");
                Check(settings.GetHotkey(CaptureAction.Scrolling) == "F13", "and keeps the shortcut that stands");
                Check(sw.HotkeyNote(CaptureAction.Scrolling) == null, "the note goes once you leave the box");
            }
            finally
            {
                sw.Close();
                settings.SetHotkey(CaptureAction.Region, region); settings.SetHotkey(CaptureAction.Scrolling, scroll);
                app.TryRegisterHotkeys();
            }
        }

        private static void HoldTip()
        {
            var s = AppSettings.FromJson("{}");
            Check(!NoCapApp.HoldTipNotNeeded(s), "the hold tip can show with the default scrolling shortcut");
            s.SetHotkey(CaptureAction.Scrolling, "F13");
            Check(NoCapApp.HoldTipNotNeeded(s), "but not once scrolling capture has keys of its own (F13)");
            s.SetHotkey(CaptureAction.Scrolling, "");
            Check(!NoCapApp.HoldTipNotNeeded(s), "nor is it held back with no scrolling shortcut");
        }

        private static void TrayOrder()
        {
            var app = System.Windows.Application.Current as NoCapApp;
            if (app == null) { Skip("tray order: no app"); return; }
            var tray = app.Tray;
            bool own = tray == null;
            if (own) tray = new TrayIcon(app);
            try { TrayOrderOf(tray, !own); }
            finally { if (own) tray.Dispose(); }
        }

        private static void TrayOrderOf(TrayIcon tray, bool withGuides)
        {
            if (!withGuides) tray.AddFileItem(new ToolStripMenuItem("Guides")); // as the guide builder adds it
            var order = tray.MenuOrder();
            Line("  tray: " + string.Join(" | ", order));
            int I(string text) => order.FindIndex(t => t == text || (t?.StartsWith(text) ?? false));
            int region = I("Capture region"), rec = I("Record video"), lib = I("Open library"), folder = I("Open captures folder"), set = I("Settings"), upd = I("Check for updates"), ed = I("Open editor"), exit = I("Exit NoCap");
            Check(region >= 0 && rec > region && folder > rec && set > folder && upd > set, "the tray goes captures, recording, files, settings");
            int widget = I("Open the capture widget");
            Check(exit == order.Count - 1 && lib == exit - 1 && widget == lib - 1 && ed == widget - 1 && order[ed - 1] == "-",
                "the capture widget sits between Open editor and Open library in the tray");
            Check(tray.CaptureWidgetItem.Image != null, "the capture widget has its own tray menu icon");
            Check(tray.EditorItem.Font.Bold && tray.EditorItem.Image != null, "Open editor keeps its icon and bold text");
            Check(tray.LibraryItem.Font.Bold && tray.LibraryItem.Image != null && tray.LibraryItem.Text == "Open library", "Open library has the library icon and bold text too");
            int guides = order.FindIndex(t => t != null && (t == "Guides" || t.StartsWith("Guide:")));
            Check(guides > rec && guides < set, "Guides is with the files");
            Check(order.First() != "-" && !order.Zip(order.Skip(1), (a, b) => a == "-" && b == "-").Any(x => x), "no empty groups");
            var before = string.Join("|", order);
            tray.Arrange();
            Check(string.Join("|", tray.MenuOrder()) == before, "putting it in order again changes nothing");
        }

        private static void ShortcutIconFiles()
        {
            string dir = Path.Combine(Path.GetTempPath(), "NoCapShortcutTest-" + Guid.NewGuid().ToString("N").Substring(0, 6));
            Directory.CreateDirectory(Path.Combine(dir, "Programs"));
            try
            {
                string exe = AppPaths.ExecutablePath;
                string main = Path.Combine(dir, "NoCap.lnk"), editor = Path.Combine(dir, "Programs", "NoCap Editor.lnk"), other = Path.Combine(dir, "Notepad.lnk");
                MakeLink(main, exe, "");
                MakeLink(editor, exe, "--editor");
                MakeLink(other, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "notepad.exe"), "");
                byte[] ico = ShortcutIcons.IconBytes("B");
                Check(ico != null && ico.Length > 1000 && ico[2] == 1, "icon B is there to write as a file");
                string file = Path.Combine(dir, "icons", "NoCap-B-test.ico");
                var changed = ShortcutIcons.Update("B", ico, exe, new[] { dir }, file);
                Check(File.Exists(file) && File.ReadAllBytes(file).Length == ico.Length, "the chosen icon is written to its own file");
                Check(changed.Count == 1 && string.Equals(changed[0], main, StringComparison.OrdinalIgnoreCase), "only the shortcut that opens NoCap changes (" + changed.Count + ")");
                Check(string.Equals(LinkIcon(main), file + ",0", StringComparison.OrdinalIgnoreCase), "and it shows the chosen icon (" + LinkIcon(main) + ")");
                Check(!LinkIcon(editor).Contains("NoCap-B"), "the NoCap Editor shortcut keeps its own icon");
                Check(!LinkIcon(other).Contains("NoCap-B"), "other apps' shortcuts are left alone");
                Check(ShortcutIcons.Update("B", ico, exe, new[] { dir }, file).Count == 0, "doing it again changes nothing");
                Check(ShortcutIcons.IconFileFor("C").EndsWith("NoCap-C-" + AppPaths.CurrentVersionText + ".ico"), "each version gets a new icon file name, so Windows can't show a cached old one");
                ShortcutIcons.RefreshShell(changed); // must not throw or hang
                Check(true, "Windows is told the shortcuts changed");
            }
            catch (Exception ex) { Check(false, "shortcut icons: " + ex.Message); }
            finally { try { Directory.Delete(dir, true); } catch (Exception) { } }
        }

        private static void MakeLink(string path, string target, string args)
        {
            var shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            var sc = shell.GetType().InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, null, shell, new object[] { path });
            sc.GetType().InvokeMember("TargetPath", System.Reflection.BindingFlags.SetProperty, null, sc, new object[] { target });
            sc.GetType().InvokeMember("Arguments", System.Reflection.BindingFlags.SetProperty, null, sc, new object[] { args });
            sc.GetType().InvokeMember("Save", System.Reflection.BindingFlags.InvokeMethod, null, sc, null);
        }

        private static string LinkIcon(string path)
        {
            var shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            var sc = shell.GetType().InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, null, shell, new object[] { path });
            return sc.GetType().InvokeMember("IconLocation", System.Reflection.BindingFlags.GetProperty, null, sc, null) as string ?? "";
        }

        private static void OpenInEditorEntry()
        {
            Check(ExplorerVerb.Label == "Open in NoCap Editor", "Explorer's entry is called Open in NoCap Editor");
            const string key = @"Software\Classes\NoCapSelfTest2\shell\NoCap.Edit";
            try
            {
                ExplorerVerb.Add(AppPaths.ExecutablePath, key);
                using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(key, true)) k.SetValue("", ExplorerVerb.OldLabel); // as 0.1.9 made it
                Check(ExplorerVerb.RefreshIcon(AppPaths.ExecutablePath, key), "an 'Edit with NoCap' entry from an earlier NoCap is renamed at start");
                using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(key)) Check((k.GetValue("") as string) == "Open in NoCap Editor", "to Open in NoCap Editor");
            }
            finally { try { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(@"Software\Classes\NoCapSelfTest2", false); } catch (Exception) { } }
        }
    }
}
