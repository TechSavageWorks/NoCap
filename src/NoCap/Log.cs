using System;
using System.IO;
using System.Text;

namespace NoCap
{
    /// <summary>Small file log in %LOCALAPPDATA%\NoCap\logs, rotated at 1 MB with one previous file kept.</summary>
    internal static class Log
    {
        private static readonly object Gate = new object();

        public static string FilePath => Path.Combine(AppPaths.LogDirectory, "nocap.log");

        public static void Info(string message) => Write("INFO", message);
        public static void Warn(string message) => Write("WARN", message);
        public static void Error(string message, Exception ex = null) => Write("ERROR", ex == null ? message : message + ": " + ex);

        private static void Write(string level, string message)
        {
            try
            {
                lock (Gate)
                {
                    Directory.CreateDirectory(AppPaths.LogDirectory);
                    var info = new FileInfo(FilePath);
                    if (info.Exists && info.Length > 1024 * 1024)
                    {
                        string old = FilePath + ".1";
                        if (File.Exists(old)) File.Delete(old);
                        File.Move(FilePath, old);
                    }
                    File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {level} {message}{Environment.NewLine}", Encoding.UTF8);
                }
            }
            catch
            {
                // Logging must never break the app.
            }
        }
    }
}
