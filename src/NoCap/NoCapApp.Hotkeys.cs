using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Threading;
using NoCap.Capture;
using NoCap.Ui;

namespace NoCap
{
    /// <summary>Hotkey presses (tap or hold), and getting the shortcuts working when Windows or another app holds them at startup.</summary>
    internal sealed partial class NoCapApp
    {
        private HoldWatcher _hold;
        private DispatcherTimer _hotkeyRetry;
        private int _hotkeyRetries;
        private static readonly int[] RetrySeconds = { 2, 5, 10, 20 };

        private void OnHotkey(CaptureAction a)
        {
            Log.Info("Hotkey pressed: " + a);
            if (a == CaptureAction.Region && Settings.HoldTarget is CaptureAction target && !IsCapturing
                && HotkeyGesture.TryParse(Settings.GetHotkey(a), out var g) && !g.IsEmpty)
            {
                if (_hold != null && _hold.Running) return; // the key is still being watched from the first press
                if (HoldKeys != null && HoldKeys.Hooked && !HoldKeys.IsDown((int)g.Key) && HeldBeforeRelease(HoldKeys.LastPressMs, HoldKeys.SinceReleaseMs, Settings.HoldMs))
                {
                    // Windows sent the shortcut only when the key was let go, after a long press: that was a hold
                    Log.Info("Region shortcut held (reported on release, " + HoldKeys.LastPressMs + " ms): " + target);
                    Capture(target);
                    return;
                }
                // GetAsyncKeyState may miss a held PrtScn, so the hook's view of the key decides; a key taken from a remote window counts too
                _hold = new HoldWatcher(Settings.HoldMs, () => (HoldKeys?.IsDown((int)g.Key) ?? false) || HoldWatcher.KeyDown(g.Key) || (RemoteKeys?.IsHeld(g.Key) ?? false) || (AdminKeys?.IsHeld(g.Key) ?? false));
                NoteReleaseOnlyKey(g);
                _hold.Start(outcome =>
                {
                    if (outcome == HoldWatcher.Outcome.Hold) Log.Info("Region shortcut held: " + target);
                    Capture(outcome == HoldWatcher.Outcome.Hold ? target : CaptureAction.Region);
                });
                return;
            }
            Capture(a);
        }

        /// <summary>A shortcut that arrives just after the key was let go from a press at least as long as a hold.</summary>
        internal static bool HeldBeforeRelease(int lastPressMs, int sinceReleaseMs, int holdMs) =>
            lastPressMs >= Math.Max(150, Math.Min(3000, holdMs)) && sinceReleaseMs >= 0 && sinceReleaseMs < 1000;

        internal KeyHoldHook HoldKeys { get; private set; }
        private int _releaseOnlyPresses;

        /// <summary>Starts watching the region shortcut's key for hold to capture.</summary>
        private void StartHoldKeys()
        {
            HoldKeys = new KeyHoldHook();
            HoldKeys.Start();
            UpdateHoldKey();
        }

        /// <summary>The key the hold hook watches follows the region shortcut.</summary>
        internal void UpdateHoldKey()
        {
            if (HoldKeys == null) return;
            HoldKeys.Key = HotkeyGesture.TryParse(Settings.GetHotkey(CaptureAction.Region), out var g) && !g.IsEmpty ? (int)g.Key : 0;
        }

        /// <summary>
        /// Some keyboards (many laptops) send PrtScn's press and release together when the key is let go, so a hold can't be seen.
        /// After a few such presses NoCap says once which shortcut to use instead.
        /// </summary>
        private void NoteReleaseOnlyKey(HotkeyGesture g)
        {
            if (HoldKeys == null || !HoldKeys.Hooked || Settings.HoldTipShown) return;
            // they chose their own keys for scrolling capture (a macro key, F13...), so they know how to start one
            if (HoldTipNotNeeded(Settings)) return;
            bool releaseOnly = !HoldKeys.IsDown((int)g.Key) && HoldKeys.LastPressMs >= 0 && HoldKeys.LastPressMs < 25 && HoldKeys.SinceReleaseMs < 500;
            if (!releaseOnly) { _releaseOnlyPresses = 0; return; }
            if (++_releaseOnlyPresses < 3) return;
            Settings.HoldTipShown = true;
            SaveSettingsSoon();
            string scroll = HotkeyGesture.TryParse(Settings.GetHotkey(CaptureAction.Scrolling), out var sg) && !sg.IsEmpty ? sg.DisplayText : null;
            Log.Info("The region key arrives only when it's let go, so holding it can't be told from a tap");
            Tray?.Balloon("Holding " + g.DisplayText + " can't work on this keyboard",
                "It only tells Windows about the key when you let go. " + (scroll != null ? "Press " + scroll + " for a scrolling capture instead." : "Set a scrolling capture shortcut in Settings > Hotkeys."), false);
        }

        internal static bool HoldTipNotNeeded(AppSettings s)
        {
            string own = s.GetHotkey(CaptureAction.Scrolling) ?? "";
            AppSettings.DefaultHotkeys.TryGetValue(CaptureAction.Scrolling, out var def);
            return own.Length > 0 && !string.Equals(own, def ?? "", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Startup: shortcuts another copy of NoCap or Windows still held are tried again a few times, then explained once in a dialog
        /// with a fix (Snipping Tool's PrtScn setting, or other keys).
        /// </summary>
        private void RetryHotkeysAfterStartup(Dictionary<CaptureAction, string> failures)
        {
            if (failures.Count == 0) return;
            _hotkeyRetries = 0;
            _hotkeyRetry?.Stop();
            _hotkeyRetry = new DispatcherTimer { Interval = TimeSpan.FromSeconds(RetrySeconds[0]) };
            _hotkeyRetry.Tick += (s, e) =>
            {
                _hotkeyRetry.Stop();
                var still = _hotkeys.RegisterAll(Settings);
                if (still.Count == 0) { Log.Info("Shortcuts registered on retry " + (_hotkeyRetries + 1)); _hotkeyRetry = null; return; }
                _hotkeyRetries++;
                if (_hotkeyRetries < RetrySeconds.Length) { _hotkeyRetry.Interval = TimeSpan.FromSeconds(RetrySeconds[_hotkeyRetries]); _hotkeyRetry.Start(); return; }
                _hotkeyRetry = null;
                if (still.ContainsKey(CaptureAction.Region)) ShowHotkeyFix(still);
            };
            _hotkeyRetry.Start();
        }

        /// <summary>The main capture shortcut can't be registered: say why and offer the fix.</summary>
        internal void ShowHotkeyFix(Dictionary<CaptureAction, string> failures)
        {
            HotkeyGesture.TryParse(Settings.GetHotkey(CaptureAction.Region), out var g);
            bool snipping = g.Key == System.Windows.Forms.Keys.PrintScreen && HotkeyManager.SnippingToolOwnsPrintScreen();
            string details = string.Join("\n", failures.Select(f => HotkeyManager.Describe(f.Key) + ": " + f.Value)) + "\n\nLog: " + Log.FilePath;
            if (snipping)
            {
                var answer = NcDialog.Ask(null, g.DisplayText + " opens Snipping Tool, not NoCap",
                    "Windows is set to send the Print Screen key to Snipping Tool. NoCap can turn that Windows setting off for you (you can turn it back on in Windows keyboard settings), or you can pick other keys.",
                    details, "Turn it off and use PrtScn", "Pick other keys", false, DialogKind.Warning);
                if (answer == true)
                {
                    if (HotkeyManager.ReleasePrintScreenFromSnippingTool())
                    {
                        var after = _hotkeys.RegisterAll(Settings);
                        if (!after.ContainsKey(CaptureAction.Region)) { Tray?.Balloon("PrtScn now captures with NoCap", "Windows' Snipping Tool shortcut is off.", false); return; }
                        NcDialog.Show(null, "Windows needs a moment", "The setting is off, but Windows hasn't let go of the key yet. Sign out and back in, or pick other keys in Settings > Hotkeys.",
                            string.Join("\n", after.Select(f => HotkeyManager.Describe(f.Key) + ": " + f.Value)), "OK", null, false, DialogKind.Info);
                    }
                    else NcDialog.Show(null, "Couldn't change the Windows setting", "Turn off \"Use the Print screen key to open screen capture\" in Windows keyboard settings, or pick other keys in Settings > Hotkeys.", details, "OK", null, false, DialogKind.Warning);
                    return;
                }
                if (answer == false) ShowSettings("hotkeys");
                return;
            }
            var pick = NcDialog.Ask(null, "Your capture shortcut isn't working",
                g.DisplayText + " is held by another app or by Windows, so pressing it won't capture. Close the other screenshot app and try again, or pick other keys.",
                details, "Try again", "Pick other keys", false, DialogKind.Warning);
            if (pick == true)
            {
                var again = _hotkeys.RegisterAll(Settings);
                if (again.ContainsKey(CaptureAction.Region)) ShowHotkeyFix(again);
                else Tray?.Balloon("Shortcuts are working", g.DisplayText + " captures with NoCap again.", false);
            }
            else if (pick == false) ShowSettings("hotkeys");
        }
    }
}
