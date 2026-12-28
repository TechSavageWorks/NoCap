using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;

namespace NoCap
{
    /// <summary>A key combination such as "Ctrl+Shift+PrintScreen".</summary>
    public struct HotkeyGesture : IEquatable<HotkeyGesture>
    {
        public Keys Key { get; }
        public bool Ctrl { get; }
        public bool Shift { get; }
        public bool Alt { get; }
        public bool Win { get; }

        public HotkeyGesture(Keys key, bool ctrl, bool shift, bool alt, bool win)
        {
            Key = key; Ctrl = ctrl; Shift = shift; Alt = alt; Win = win;
        }

        public bool IsEmpty => Key == Keys.None;

        public uint Modifiers => (Ctrl ? Native.MOD_CONTROL : 0) | (Shift ? Native.MOD_SHIFT : 0) | (Alt ? Native.MOD_ALT : 0) | (Win ? Native.MOD_WIN : 0);

        public static bool IsModifierKey(Keys k) =>
            k == Keys.ControlKey || k == Keys.LControlKey || k == Keys.RControlKey ||
            k == Keys.ShiftKey || k == Keys.LShiftKey || k == Keys.RShiftKey ||
            k == Keys.Menu || k == Keys.LMenu || k == Keys.RMenu || k == Keys.LWin || k == Keys.RWin;

        public static bool TryParse(string text, out HotkeyGesture gesture)
        {
            gesture = default;
            if (string.IsNullOrWhiteSpace(text)) return true; // empty = not bound
            bool ctrl = false, shift = false, alt = false, win = false;
            Keys key = Keys.None;
            foreach (var raw in text.Split('+'))
            {
                string part = raw.Trim();
                switch (part.ToLowerInvariant())
                {
                    case "ctrl": case "control": ctrl = true; continue;
                    case "shift": shift = true; continue;
                    case "alt": alt = true; continue;
                    case "win": case "windows": win = true; continue;
                    case "prtscn": case "printscreen": case "print screen": key = Keys.PrintScreen; continue;
                }
                if (key != Keys.None) return false;
                if (!Enum.TryParse(part, true, out key) || IsModifierKey(key) || key == Keys.None) return false;
            }
            if (key == Keys.None) return false;
            gesture = new HotkeyGesture(key, ctrl, shift, alt, win);
            return true;
        }

        public override string ToString()
        {
            if (IsEmpty) return "";
            var parts = new List<string>();
            if (Ctrl) parts.Add("Ctrl");
            if (Shift) parts.Add("Shift");
            if (Alt) parts.Add("Alt");
            if (Win) parts.Add("Win");
            parts.Add(KeyName(Key));
            return string.Join("+", parts);
        }

        /// <summary>Friendly label for display, e.g. "Ctrl + Shift + PrtScn".</summary>
        public string DisplayText => IsEmpty ? "Not set" : ToString().Replace("PrintScreen", "PrtScn").Replace("+", " + ");

        private static string KeyName(Keys k)
        {
            if (k >= Keys.D0 && k <= Keys.D9) return ((int)(k - Keys.D0)).ToString();
            return k.ToString();
        }

        public bool Equals(HotkeyGesture other) => Key == other.Key && Ctrl == other.Ctrl && Shift == other.Shift && Alt == other.Alt && Win == other.Win;
        public override bool Equals(object obj) => obj is HotkeyGesture g && Equals(g);
        public override int GetHashCode() => ((int)Key * 31) ^ (int)Modifiers;
    }

    /// <summary>Registers global hotkeys on a hidden message window and raises <see cref="Pressed"/> on the UI thread.</summary>
    internal sealed class HotkeyManager : NativeWindow, IDisposable
    {
        private readonly Dictionary<int, CaptureAction> _registered = new Dictionary<int, CaptureAction>();
        private int _nextId = 0x4E43; // "NC"

        public event Action<CaptureAction> Pressed;

        // ---- capture presets (capture modes area): preset hotkeys share the registration and duplicate checks ----
        private readonly Dictionary<int, string> _registeredPresets = new Dictionary<int, string>();
        /// <summary>Raised with a preset's id when its hotkey is pressed.</summary>
        public event Action<string> PresetPressed;
        /// <summary>Preset id to the reason its hotkey couldn't be registered, from the last <see cref="RegisterAll"/>.</summary>
        public Dictionary<string, string> PresetFailures { get; private set; } = new Dictionary<string, string>();

        private void RegisterPresets(AppSettings settings, Dictionary<HotkeyGesture, CaptureAction> seen)
        {
            PresetFailures = new Dictionary<string, string>();
            var seenPresets = new Dictionary<HotkeyGesture, string>();
            foreach (var p in settings.CapturePresets ?? new List<NoCap.Capture.CapturePreset>())
            {
                if (p == null || string.IsNullOrWhiteSpace(p.Hotkey) || string.IsNullOrEmpty(p.Id)) continue;
                if (!HotkeyGesture.TryParse(p.Hotkey, out var g)) { PresetFailures[p.Id] = $"\"{p.Hotkey}\" isn't a valid shortcut."; continue; }
                if (g.IsEmpty) continue;
                if (seen.TryGetValue(g, out var action)) { PresetFailures[p.Id] = $"{g.DisplayText} is already used for {Describe(action)}."; continue; }
                if (seenPresets.TryGetValue(g, out var otherName)) { PresetFailures[p.Id] = $"{g.DisplayText} is already used for the preset \"{otherName}\"."; continue; }
                seenPresets[g] = p.DisplayName;
                int id = _nextId++;
                if (Native.RegisterHotKey(Handle, id, g.Modifiers | Native.MOD_NOREPEAT, (uint)g.Key)) _registeredPresets[id] = p.Id;
                else PresetFailures[p.Id] = $"{g.DisplayText} is in use by another app or by Windows.";
            }
            foreach (var f in PresetFailures) Log.Warn($"Hotkey for preset {f.Key}: {f.Value}");
        }
        // ---- end capture presets ----

        public HotkeyManager()
        {
            CreateHandle(new CreateParams { Caption = "NoCapHotkeys", Parent = new IntPtr(-3) /* HWND_MESSAGE */ });
        }

        /// <summary>Registers every binding; returns a message per action that could not be registered.</summary>
        public Dictionary<CaptureAction, string> RegisterAll(AppSettings settings)
        {
            UnregisterAll();
            var failures = new Dictionary<CaptureAction, string>();
            var seen = new Dictionary<HotkeyGesture, CaptureAction>();
            foreach (CaptureAction action in Enum.GetValues(typeof(CaptureAction)))
            {
                string text = settings.GetHotkey(action);
                if (!HotkeyGesture.TryParse(text, out var g)) { failures[action] = $"\"{text}\" isn't a valid shortcut."; continue; }
                if (g.IsEmpty) continue;
                if (seen.TryGetValue(g, out var other)) { failures[action] = $"{g.DisplayText} is already used for {Describe(other)}."; continue; }
                seen[g] = action;
                int id = _nextId++;
                if (Native.RegisterHotKey(Handle, id, g.Modifiers | Native.MOD_NOREPEAT, (uint)g.Key))
                    _registered[id] = action;
                else
                    failures[action] = $"{g.DisplayText} is in use by another app or by Windows.";
            }
            foreach (var f in failures) Log.Warn($"Hotkey for {f.Key}: {f.Value}");
            RegisterPresets(settings, seen); // capture modes
            return failures;
        }

        /// <summary>True when the combination can be registered right now (used to warn while recording).</summary>
        public bool IsAvailable(HotkeyGesture g)
        {
            if (g.IsEmpty) return true;
            int id = 0x7FF0;
            if (!Native.RegisterHotKey(Handle, id, g.Modifiers | Native.MOD_NOREPEAT, (uint)g.Key)) return false;
            Native.UnregisterHotKey(Handle, id);
            return true;
        }

        public void UnregisterAll()
        {
            foreach (int id in _registered.Keys.ToList()) Native.UnregisterHotKey(Handle, id);
            _registered.Clear();
            foreach (int id in _registeredPresets.Keys.ToList()) Native.UnregisterHotKey(Handle, id); // capture modes
            _registeredPresets.Clear();
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Native.WM_HOTKEY && _registered.TryGetValue(m.WParam.ToInt32(), out var action))
            {
                try { Pressed?.Invoke(action); }
                catch (Exception ex) { Log.Error("Hotkey action failed", ex); }
                return;
            }
            if (m.Msg == Native.WM_HOTKEY && _registeredPresets.TryGetValue(m.WParam.ToInt32(), out var presetId)) // capture modes
            {
                try { PresetPressed?.Invoke(presetId); }
                catch (Exception ex) { Log.Error("Preset hotkey failed", ex); }
                return;
            }
            base.WndProc(ref m);
        }

        public void Dispose()
        {
            UnregisterAll();
            DestroyHandle();
        }

        public static string Describe(CaptureAction a)
        {
            switch (a)
            {
                case CaptureAction.Region: return "Capture a region";
                case CaptureAction.LastRegion: return "Capture the last region again";
                case CaptureAction.FullScreen: return "Capture the full screen";
                case CaptureAction.ActiveWindow: return "Capture the active window";
                // capture modes
                case CaptureAction.FixedRegion: return "Capture a fixed-size region";
                case CaptureAction.DelayedRegion: return "Capture a region after a countdown";
                case CaptureAction.MultiRegion: return "Capture several areas at once";
                case CaptureAction.Scrolling: return "Scrolling capture";
                case CaptureAction.ScrollingManual: return "Scrolling capture: scroll it yourself";
                case CaptureAction.ScrollingAuto: return "Scrolling capture: NoCap scrolls";
                case CaptureAction.OpenFile: return "Open an image file in the editor";
                case CaptureAction.OpenClipboard: return "Open the clipboard image in the editor";
                // library area (grab text only where Windows can recognise text)
                case CaptureAction.GrabText: return NoCap.Text.TextRecognizer.IsAvailable ? "Grab text from a region" : a.ToString();
                case CaptureAction.OpenLibrary: return "Open the library";
                case CaptureAction.RecordVideo: return "Record a video (press again to stop)";
                case CaptureAction.RecordGif: return "Record a GIF (press again to stop)";
                default: return a.ToString();
            }
        }

        /// <summary>Turns off Windows' "Use the Print screen key to open screen capture" for this user (on the user's yes). True if the value was written.</summary>
        public static bool ReleasePrintScreenFromSnippingTool()
        {
            try
            {
                using (var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Control Panel\Keyboard"))
                {
                    key.SetValue("PrintScreenKeyForSnippingEnabled", 0, Microsoft.Win32.RegistryValueKind.DWord);
                    Log.Info("Turned off PrintScreenKeyForSnippingEnabled at the user's request");
                    return true;
                }
            }
            catch (Exception ex) { Log.Warn("Couldn't change PrintScreenKeyForSnippingEnabled: " + ex.Message); return false; }
        }

        /// <summary>Windows 11 (and 10 with the setting on) sends PrtScn to Snipping Tool, which blocks a PrtScn hotkey.</summary>
        public static bool SnippingToolOwnsPrintScreen()
        {
            try
            {
                using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Control Panel\Keyboard"))
                {
                    object v = key?.GetValue("PrintScreenKeyForSnippingEnabled");
                    if (v is int i) return i == 1;
                    // Windows 11 builds since late 2023 default to on when the value is absent.
                    var build = Environment.OSVersion.Version.Build;
                    return Environment.OSVersion.Version.Major >= 10 && build >= 22621 && v == null;
                }
            }
            catch { return false; }
        }
    }
}
