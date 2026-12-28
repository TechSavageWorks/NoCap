using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace NoCap.Themes
{
    /// <summary>Slate palette for light and dark, swapped at runtime through DynamicResource brushes.</summary>
    internal static class ThemeManager
    {
        public const string System = "System", Dark = "Dark", Light = "Light";

        internal static readonly Dictionary<string, string> DarkColors = new Dictionary<string, string>
        {
            ["Nc.Ground"] = "#0D1119", ["Nc.Panel"] = "#151D29", ["Nc.Raised"] = "#192334", ["Nc.Hover"] = "#202C40",
            ["Nc.Line"] = "#273348", ["Nc.Text"] = "#E6EDF8", ["Nc.TextMuted"] = "#99A9BF",
            ["Nc.Accent"] = "#1765C5", ["Nc.AccentText"] = "#6EABFF", ["Nc.AccentSoft"] = "#16294A", ["Nc.OnAccent"] = "#FFFFFF",
            ["Nc.Success"] = "#4CC38A", ["Nc.SuccessSoft"] = "#12301F", ["Nc.Warning"] = "#F0B54A", ["Nc.WarningSoft"] = "#3A2D12",
            ["Nc.Danger"] = "#FF7B72", ["Nc.DangerFill"] = "#C93C37", ["Nc.DangerSoft"] = "#3A1716", ["Nc.Canvas"] = "#080B11",
        };

        internal static readonly Dictionary<string, string> LightColors = new Dictionary<string, string>
        {
            ["Nc.Ground"] = "#EEF2F7", ["Nc.Panel"] = "#FFFFFF", ["Nc.Raised"] = "#F5F7FB", ["Nc.Hover"] = "#E6ECF4",
            ["Nc.Line"] = "#D4DCE8", ["Nc.Text"] = "#182638", ["Nc.TextMuted"] = "#52657D",
            ["Nc.Accent"] = "#1765C5", ["Nc.AccentText"] = "#1765C5", ["Nc.AccentSoft"] = "#E3EEFC", ["Nc.OnAccent"] = "#FFFFFF",
            ["Nc.Success"] = "#1D7A4C", ["Nc.SuccessSoft"] = "#E2F4EA", ["Nc.Warning"] = "#8A5A00", ["Nc.WarningSoft"] = "#FBF0D9",
            ["Nc.Danger"] = "#B42318", ["Nc.DangerFill"] = "#C93C37", ["Nc.DangerSoft"] = "#FCE8E6", ["Nc.Canvas"] = "#DCE3EC",
        };

        public static string Requested { get; private set; } = Dark;
        public static bool IsDark { get; private set; } = true;
        public static event Action Changed;

        public static void Apply(string requested)
        {
            Requested = Normalize(requested);
            IsDark = Requested == System ? !SystemUsesLightTheme() : Requested == Dark;
            var res = Application.Current.Resources;
            foreach (var kv in IsDark ? DarkColors : LightColors)
            {
                var colour = (Color)ColorConverter.ConvertFromString(kv.Value);
                var brush = new SolidColorBrush(colour);
                brush.Freeze();
                res[kv.Key] = brush;
                res[kv.Key + ".Color"] = colour;
            }
            foreach (Window w in Application.Current.Windows) ApplyTitleBar(w);
            Changed?.Invoke();
        }

        public static string Normalize(string value)
        {
            if (string.Equals(value, Light, StringComparison.OrdinalIgnoreCase)) return Light;
            if (string.Equals(value, System, StringComparison.OrdinalIgnoreCase)) return System;
            return Dark;
        }

        public static bool SystemUsesLightTheme()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                    return key?.GetValue("AppsUseLightTheme") is int v && v == 1;
            }
            catch { return false; }
        }

        public static Brush Brush(string key) => (Brush)Application.Current.Resources[key];

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        /// <summary>Dark title bar on Windows 10 1809+ (attribute 20, 19 on older builds). Silently ignored on Windows 7/8.</summary>
        public static void ApplyTitleBar(Window window)
        {
            if (window == null) return;
            var handle = new WindowInteropHelper(window).Handle;
            if (handle == IntPtr.Zero) { window.SourceInitialized -= OnSourceInitialized; window.SourceInitialized += OnSourceInitialized; return; }
            if (Environment.OSVersion.Version.Major < 10) return;
            int on = IsDark ? 1 : 0;
            try
            {
                if (DwmSetWindowAttribute(handle, 20, ref on, sizeof(int)) != 0) DwmSetWindowAttribute(handle, 19, ref on, sizeof(int));
            }
            catch { }
        }

        private static void OnSourceInitialized(object sender, EventArgs e) => ApplyTitleBar(sender as Window);

        /// <summary>Follows Windows when the user picked System.</summary>
        public static void WatchSystemTheme()
        {
            SystemEvents.UserPreferenceChanged += (s, e) =>
            {
                if (Requested == System && e.Category == UserPreferenceCategory.General)
                    Application.Current?.Dispatcher.BeginInvoke(new Action(() => Apply(System)));
            };
        }
    }
}
