using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows.Threading;

namespace NoCap.Updates
{
    /// <summary>
    /// Replaces the portable NoCap.exe. The verified new NoCap.exe runs itself as the helper:
    ///   NoCap.exe --apply-update "C:\path\NoCap.exe" &lt;pid&gt; &lt;oldVersion&gt;
    /// It waits for the old copy to close, keeps one rollback copy in %LOCALAPPDATA%\NoCap\backup,
    /// stages the new file beside the target (same drive), swaps it in, starts it and waits for it to report healthy.
    /// If the new copy doesn't come up, the old one is put back and started again with a message.
    /// </summary>
    internal static class PortableUpdater
    {
        public const string HealthyEventName = @"Local\NoCap.UpdateHealthy.v1";
        public static readonly TimeSpan HealthyTimeout = TimeSpan.FromSeconds(45);

        public static int ApplyFromHelper(string target, string pidText, string updatedFrom)
        {
            string self = AppPaths.ExecutablePath;
            string staged = null;
            string backup = null;
            try
            {
                target = Path.GetFullPath(target);
                Log.Info("Update helper " + AppPaths.CurrentVersionText + ": replacing " + target);
                if (!File.Exists(target) || !target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("The NoCap copy to update wasn't found at " + target);
                if (!string.Equals(FileVersionInfo.GetVersionInfo(target).ProductName, "NoCap", StringComparison.Ordinal))
                    throw new InvalidOperationException(target + " isn't NoCap, so it was left alone.");
                if (string.Equals(target, self, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("The update can't replace itself.");

                WaitForExit(pidText);

                // one rollback copy only
                Directory.CreateDirectory(AppPaths.BackupDirectory);
                foreach (var old in Directory.GetFiles(AppPaths.BackupDirectory)) TryDelete(old);
                backup = Path.Combine(AppPaths.BackupDirectory, Path.GetFileName(target));
                File.Copy(target, backup, true);

                // stage on the target's own drive so the swap is a rename, not a cross-volume copy
                staged = Path.Combine(Path.GetDirectoryName(target), "." + Path.GetFileNameWithoutExtension(target) + ".update.tmp");
                File.Copy(self, staged, true);
                Retry(() => File.Replace(staged, target, null, true));
                staged = null;
                Log.Info("Update helper: swapped in the new version");

                using (var healthy = new EventWaitHandle(false, EventResetMode.ManualReset, HealthyEventName))
                {
                    var p = Process.Start(new ProcessStartInfo(target, "--updated " + Quote(updatedFrom)) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(target) });
                    int which = WaitHandle.WaitAny(new WaitHandle[] { healthy, new ProcessWaitHandle(p) }, HealthyTimeout);
                    if (which == 0) { Log.Info("Update helper: new version reported healthy"); return 0; }
                    if (which == WaitHandle.WaitTimeout && !p.HasExited)
                    {
                        // still starting on a slow PC; leave it running rather than fight it
                        Log.Warn("Update helper: new version didn't report healthy in time but is still running");
                        return 0;
                    }
                    throw new InvalidOperationException("The new version closed during startup (exit code " + SafeExitCode(p) + ").");
                }
            }
            catch (Exception ex)
            {
                Log.Error("Update helper failed", ex);
                if (staged != null) TryDelete(staged);
                try
                {
                    if (backup != null && File.Exists(backup)) Retry(() => File.Copy(backup, target, true));
                    if (File.Exists(target))
                        Process.Start(new ProcessStartInfo(target, "--update-failed " + Quote(ex.Message)) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(target) });
                }
                catch (Exception restoreError) { Log.Error("Update helper could not restore the previous version", restoreError); }
                return 2;
            }
        }

        private static void WaitForExit(string pidText)
        {
            if (!int.TryParse(pidText, out int pid)) return;
            try
            {
                using (var p = Process.GetProcessById(pid))
                {
                    if (!p.WaitForExit(30000)) throw new InvalidOperationException("NoCap didn't close in time, so the update wasn't applied.");
                }
            }
            catch (ArgumentException) { /* already gone */ }
        }

        private sealed class ProcessWaitHandle : WaitHandle
        {
            public ProcessWaitHandle(Process p) { SafeWaitHandle = new Microsoft.Win32.SafeHandles.SafeWaitHandle(p.Handle, false); }
        }

        private static string SafeExitCode(Process p) { try { return p.ExitCode.ToString(); } catch { return "unknown"; } }

        private static string Quote(string s) => "\"" + (s ?? "").Replace("\"", "'") + "\"";

        private static void Retry(Action action)
        {
            for (int i = 0; ; i++)
            {
                try { action(); return; }
                catch (IOException) when (i < 20) { Thread.Sleep(250); } // antivirus or Explorer can hold the file briefly
                catch (UnauthorizedAccessException) when (i < 20) { Thread.Sleep(250); }
            }
        }

        private static void TryDelete(string path) { try { if (File.Exists(path)) File.Delete(path); } catch { } }

        /// <summary>Called by the new version on its first start: report healthy, then tidy the download once the helper has exited.</summary>
        public static void CleanupAfterUpdate(string fromVersion)
        {
            Log.Info("Updated from " + fromVersion + " to " + AppPaths.CurrentVersionText);
            try
            {
                using (var healthy = new EventWaitHandle(false, EventResetMode.ManualReset, HealthyEventName)) healthy.Set();
            }
            catch (Exception ex) { Log.Warn("Healthy signal failed: " + ex.Message); }
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
            timer.Tick += (s, e) =>
            {
                timer.Stop();
                UpdateService.CleanUpdateDirectory(keep: null);
                try
                {
                    // leftover staging file from an interrupted swap
                    string staged = Path.Combine(AppPaths.ExecutableDirectory, "." + Path.GetFileNameWithoutExtension(AppPaths.ExecutablePath) + ".update.tmp");
                    if (File.Exists(staged)) File.Delete(staged);
                }
                catch { }
            };
            timer.Start();
        }
    }
}
