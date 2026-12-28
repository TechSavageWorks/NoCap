using System;
using System.Threading;
using NoCap.Capture;

namespace NoCap
{
    /// <summary>Hold the region shortcut for another capture.</summary>
    internal static partial class SelfTest
    {
        private static void TestHold()
        {
            var fresh = new AppSettings();
            Check(fresh.HoldEnabled && fresh.HoldTarget == CaptureAction.Scrolling && fresh.HoldMs == 450, "holding the region shortcut takes a scrolling capture by default");
            var old = AppSettings.FromJson("{\"Theme\":\"Dark\"}");
            Check(old != null && old.HoldEnabled && old.HoldTarget == CaptureAction.Scrolling, "settings from an older NoCap get the hold default");
            var s = fresh.Clone();
            s.HoldAction = nameof(CaptureAction.FullScreen);
            Check(s.Clone().HoldTarget == CaptureAction.FullScreen, "the hold action can be changed and is kept");
            s.HoldEnabled = false;
            Check(s.HoldTarget == null, "holding can be turned off");
            s.HoldEnabled = true; s.HoldAction = "Region";
            Check(s.HoldTarget == null, "holding can't start a second region capture");
            s.HoldAction = "NotAnAction";
            Check(s.HoldTarget == null, "an unknown hold action is ignored");

            Check(HoldWatcher.Decide(false, 30, 450) == HoldWatcher.Outcome.Tap, "let go early is a tap");
            Check(HoldWatcher.Decide(true, 200, 450) == HoldWatcher.Outcome.Waiting, "still down before the hold time keeps waiting");
            Check(HoldWatcher.Decide(true, 460, 450) == HoldWatcher.Outcome.Hold, "still down after the hold time is a hold");

            var now = DateTime.UtcNow; bool down = true;
            HoldWatcher.Outcome? got = null;
            var w = new HoldWatcher(450, () => down, () => now);
            w.Start(o => got = o);
            Thread.Sleep(60); Pump();
            Check(got == null && w.Running, "the watcher waits while the key is down");
            now = now.AddMilliseconds(500);
            Thread.Sleep(60); Pump();
            Check(got == HoldWatcher.Outcome.Hold && !w.Running, "the watcher reports a hold once and stops");
            got = null; down = true; now = DateTime.UtcNow;
            w.Start(o => got = o);
            down = false;
            Thread.Sleep(60); Pump();
            Check(got == HoldWatcher.Outcome.Tap && !w.Running, "the watcher reports a tap when the key is let go");
            Check(new HoldWatcher(5, () => true).HoldMs >= 150 && new HoldWatcher(99999, () => true).HoldMs <= 3000, "hold time is kept to a sensible range");

            RegionSelector.BringOpenToFront(); // nothing open: does nothing
            Check(true, "bringing the picker forward with none open does nothing");

            HoldKeyHook();
        }

        /// <summary>
        /// On the CI runner a real PrtScn (this file's hold check) opens Windows' Screen Snipping over everything, which
        /// then covers the windows later sections click and drag on. Closes it there; does nothing on a person's desktop.
        /// </summary>
        private static void CloseScreenSnipping()
        {
            if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true") return;
            foreach (var p in System.Diagnostics.Process.GetProcessesByName("ScreenClippingHost"))
            {
                try { p.Kill(); p.WaitForExit(2000); Line("  info closed Windows' Screen Snipping, which the build machine's PrtScn opened"); }
                catch (Exception ex) { Line("  info Screen Snipping not closed: " + ex.Message); }
            }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);

        // v0.1.8: a real held PrtScn is seen. Windows never reports PrtScn as down to GetAsyncKeyState, so holding it always looked like a tap.
        private static void HoldKeyHook()
        {
            const int VK_SNAPSHOT = 0x2C, VK_F24 = 0x87;
            const uint KEYUP = 0x2;
            using (var fake = new KeyHoldHook { Key = VK_SNAPSHOT })
            {
                fake.Feed(VK_SNAPSHOT, true);
                Check(fake.IsDown(VK_SNAPSHOT) && !fake.IsDown(VK_F24), "the hook sees its own key go down, and only that key");
                fake.Feed(0x41, true); fake.Feed(0x41, false);
                Check(fake.IsDown(VK_SNAPSHOT), "other keys change nothing");
                Thread.Sleep(30);
                fake.Feed(VK_SNAPSHOT, true); // auto-repeat
                fake.Feed(VK_SNAPSHOT, false);
                Check(!fake.IsDown(VK_SNAPSHOT) && fake.LastPressMs >= 25, "letting go ends the press, timed from the first press (" + fake.LastPressMs + " ms)");
            }
            Check(NoCapApp.HeldBeforeRelease(600, 20, 450), "a shortcut that only arrives on release after a long press is a hold");
            Check(!NoCapApp.HeldBeforeRelease(80, 20, 450), "a short press reported on release is a tap");
            Check(!NoCapApp.HeldBeforeRelease(600, 5000, 450), "an old long press doesn't count for a later shortcut");

            var hook = new KeyHoldHook();
            try
            {
                hook.Start();
                if (!hook.Hooked) { Skip("hold key hook: Windows didn't allow a keyboard hook on this desktop"); return; }
                foreach (int vk in new[] { VK_F24, VK_SNAPSHOT })
                {
                    hook.Key = vk;
                    keybd_event((byte)vk, 0, 0, UIntPtr.Zero);
                    bool seen = false;
                    for (int i = 0; i < 40 && !seen; i++) { Thread.Sleep(10); seen = hook.IsDown(vk); }
                    bool async = HoldWatcher.KeyDown((System.Windows.Forms.Keys)vk);
                    Thread.Sleep(200);
                    keybd_event((byte)vk, 0, KEYUP, UIntPtr.Zero);
                    bool released = false;
                    for (int i = 0; i < 40 && !released; i++) { Thread.Sleep(10); released = !hook.IsDown(vk); }
                    string name = vk == VK_SNAPSHOT ? "PrtScn" : "F24";
                    Check(seen, "a real " + name + " press is seen as held (GetAsyncKeyState said " + (async ? "down" : "up") + ")");
                    Check(released && hook.LastPressMs >= 150, "and its release ends the hold (" + hook.LastPressMs + " ms)");
                }
            }
            finally
            {
                hook.Dispose();
                // Screen Snipping starts a moment after the PrtScn; give it time to appear, then close it
                Thread.Sleep(700);
                CloseScreenSnipping();
            }
        }
    }
}
