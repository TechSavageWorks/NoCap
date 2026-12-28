using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Threading;
using NoCap.Editor;

namespace NoCap
{
    /// <summary>Editor area: opens .nocap projects (and images) passed to NoCap.exe, also when NoCap is already running.</summary>
    internal sealed partial class NoCapApp
    {
        private const string OpenFileSignalName = @"Local\NoCap.OpenFile.v1";
        private static string[] EditorFileExtensions => EditorWindow.OpenableExtensions;
        private static EventWaitHandle _openFileSignal;

        private static string OpenRequestsFolder => Path.Combine(AppPaths.LocalDirectory, "open-requests");

        partial void InitEditorTools()
        {
            var args = Environment.GetCommandLineArgs().Skip(1).ToArray();
            if (args.Contains("--self-test")) return;
            StartOpenFileListener();
            EditorWindow.StartCapture = a => Capture(a);
            EditorWindow.CaptureBusy = () => IsCapturing;
            if (args.Contains("--editor") && EditorFileArgs(args).Count == 0)
                Dispatcher.BeginInvoke(new Action(OpenEditorWindow), DispatcherPriority.ApplicationIdle);
            foreach (var path in EditorFileArgs(args))
            {
                string p = path;
                Dispatcher.BeginInvoke(new Action(() => EditorWindow.OpenPath(p, Settings, SaveSettingsSoon)), DispatcherPriority.ApplicationIdle);
            }
        }

        /// <summary>Existing image or .nocap files among the arguments (option values such as update paths are never images).</summary>
        internal static List<string> EditorFileArgs(string[] args)
        {
            var list = new List<string>();
            if (args == null) return list;
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (string.IsNullOrWhiteSpace(a) || a.StartsWith("--", StringComparison.Ordinal)) continue;
                if (i > 0 && args[i - 1].StartsWith("--", StringComparison.Ordinal) && args[i - 1] != "--startup" && args[i - 1] != "--settings" && args[i - 1] != "--editor") continue; // the value of an option
                try
                {
                    if (EditorFileExtensions.Contains(Path.GetExtension(a).ToLowerInvariant()) && File.Exists(a)) list.Add(Path.GetFullPath(a));
                }
                catch (ArgumentException) { }
            }
            return list;
        }

        internal static bool HasEditorFileArg(string[] args) => EditorFileArgs(args).Count > 0 || (args != null && args.Contains("--editor"));

        /// <summary>The line a second launch writes to ask for the editor without a file.</summary>
        internal const string OpenEditorRequest = "::open-editor";

        /// <summary>Opens the editor on its own (Start menu "NoCap Editor", tray "Open editor").</summary>
        public void OpenEditorWindow() => EditorWindow.OpenStandalone(Settings, SaveSettingsSoon);

        /// <summary>Second launch with files: hand them to the running NoCap. False when there are none or it isn't listening.</summary>
        internal static bool ForwardFilesToRunningInstance(string[] args)
        {
            var files = EditorFileArgs(args);
            if (files.Count == 0 && args != null && args.Contains("--editor")) files.Add(OpenEditorRequest);
            if (args != null && args.Contains(LibraryArgument)) files.Add(OpenLibraryRequest);
            if (files.Count == 0) return false;
            try
            {
                using (var signal = EventWaitHandle.OpenExisting(OpenFileSignalName))
                {
                    Directory.CreateDirectory(OpenRequestsFolder);
                    string temp = Path.Combine(OpenRequestsFolder, Guid.NewGuid().ToString("N") + ".tmp");
                    File.WriteAllLines(temp, files);
                    File.Move(temp, Path.ChangeExtension(temp, ".txt"));
                    signal.Set();
                    return true;
                }
            }
            catch (Exception ex)
            {
                Log.Warn("Couldn't pass files to the running NoCap: " + ex.Message);
                return false;
            }
        }

        private void StartOpenFileListener()
        {
            try { _openFileSignal = new EventWaitHandle(false, EventResetMode.AutoReset, OpenFileSignalName); }
            catch (Exception ex) { Log.Warn("Open-file listener not started: " + ex.Message); return; }
            var listener = new Thread(() =>
            {
                while (_openFileSignal.WaitOne()) Dispatcher.BeginInvoke(new Action(OpenRequestedFiles));
            }) { IsBackground = true, Name = "NoCap open-file listener" };
            listener.Start();
        }

        private void OpenRequestedFiles()
        {
            try
            {
                if (!Directory.Exists(OpenRequestsFolder)) return;
                foreach (var f in Directory.GetFiles(OpenRequestsFolder, "*.txt").OrderBy(File.GetCreationTimeUtc))
                {
                    string[] lines;
                    try { lines = File.ReadAllLines(f); File.Delete(f); }
                    catch (IOException) { continue; }
                    foreach (var p in lines)
                    {
                        if (p == OpenEditorRequest) OpenEditorWindow();
                        else if (p == OpenLibraryRequest) Library.LibraryWindow.ShowFor(this);
                        else if (!string.IsNullOrWhiteSpace(p) && File.Exists(p)) EditorWindow.OpenPath(p, Settings, SaveSettingsSoon);
                    }
                }
            }
            catch (Exception ex) { Log.Warn("Opening requested files failed: " + ex.Message); }
        }
    }
}
