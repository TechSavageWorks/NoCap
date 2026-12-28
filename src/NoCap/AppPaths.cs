using System;
using System.IO;
using System.Reflection;

namespace NoCap
{
    /// <summary>Where NoCap keeps things. Nothing is written beside the EXE except a short-lived update file.</summary>
    internal static class AppPaths
    {
        public const string AppName = "NoCap";

        /// <summary>Overridable for tests (self-test uses a temporary profile).</summary>
        public static string RoamingOverride { get; set; } = ProfileOverride("roaming");
        public static string LocalOverride { get; set; } = ProfileOverride("local");

        /// <summary>NOCAP_PROFILE_DIR points every NoCap folder at a throwaway profile (self-test and CI only).</summary>
        private static string ProfileOverride(string sub)
        {
            string dir = Environment.GetEnvironmentVariable("NOCAP_PROFILE_DIR");
            return string.IsNullOrWhiteSpace(dir) ? null : Path.Combine(dir, sub);
        }

        public static string SettingsDirectory => RoamingOverride ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), AppName);
        public static string LocalDirectory => LocalOverride ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppName);
        public static string SettingsFile => Path.Combine(SettingsDirectory, "settings.json");
        public static string LogDirectory => Path.Combine(LocalDirectory, "logs");
        public static string UpdateDirectory => Path.Combine(LocalDirectory, "updates");
        public static string BackupDirectory => Path.Combine(LocalDirectory, "backup");
        public static string UpdateCacheFile => Path.Combine(LocalDirectory, "update-cache.json");

        public static string DefaultCaptureFolder =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), AppName);

        public static string ExecutablePath => Assembly.GetExecutingAssembly().Location;
        public static string ExecutableDirectory => Path.GetDirectoryName(ExecutablePath);

        public static Version CurrentVersion
        {
            get
            {
                var v = Assembly.GetExecutingAssembly().GetName().Version;
                return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
            }
        }

        public static string CurrentVersionText => CurrentVersion.ToString(3);

        /// <summary>True when NoCap was installed by its setup (per-user install folder with the installer's marker).</summary>
        public static bool IsInstalledEdition => File.Exists(Path.Combine(ExecutableDirectory, "unins000.exe"));
    }
}
