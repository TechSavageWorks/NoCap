using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using NoCap.Editor;
using NoCap.Themes;
using NoCap.Ui;
using NoCap.Updates;

namespace NoCap
{
    internal sealed partial class NoCapApp : Application
    {
        private const string MutexName = @"Local\NoCap.SingleInstance.v1";
        private const string SignalName = @"Local\NoCap.ShowSettings.v1";

        public AppSettings Settings { get; private set; }
        public TrayIcon Tray { get; private set; }
        public UpdateService Updates { get; private set; }
        private HotkeyManager _hotkeys;
        private CapturePipeline _pipeline;
        private SettingsWindow _settingsWindow;
        private UpdateNotice _notice;
        private DispatcherTimer _saveTimer;
        private static Mutex _mutex;
        private static EventWaitHandle _signal;

        [STAThread]
        public static int Main(string[] args)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; // Windows 7 defaults to TLS 1.0
            try
            {
                if (args.Length >= 3 && args[0] == "--apply-update") return PortableUpdater.ApplyFromHelper(args[1], args[2], args.Skip(3).FirstOrDefault());
                if (args.Length >= 2 && args[0] == "--self-test") return SelfTest.Run(args[1], args.Skip(2).ToArray());
                // Windows 11 File Explorer menu (Editor/ExplorerCommand.cs, ExplorerPackage.cs): no single-instance lock, no windows
                if (args.Contains(NoCap.Editor.ExplorerCommandServer.Argument)) return NoCap.Editor.ExplorerCommandServer.Run(args);
                if (args.Length >= 2 && args[0] == NoCap.Editor.ExplorerPackage.Argument) return NoCap.Editor.ExplorerPackage.RunCommand(args[1]);
                if (args.Length >= 3 && args[0] == NoCap.Capture.AdminKeysHelper.Argument) return NoCap.Capture.AdminKeysHelper.Run(args); // no single-instance lock either
                // self-test hook: a "new version" that dies on startup, to prove the helper rolls back
                if (args.Contains("--updated") && Environment.GetEnvironmentVariable("NOCAP_SELFTEST_FAIL_START") == "1") return 3;

                _mutex = new Mutex(true, MutexName, out bool first);
                if (!first)
                {
                    if (ForwardFilesToRunningInstance(args)) return 0; // editor area: open .nocap/image paths in the running NoCap
                    try { EventWaitHandle.OpenExisting(SignalName).Set(); } catch { }
                    return 0;
                }
                _signal = new EventWaitHandle(false, EventResetMode.AutoReset, SignalName);

                var app = new NoCapApp();
                app.Startup += (s, e) => app.Start(args);
                return app.Run();
            }
            catch (Exception ex)
            {
                Log.Error("Fatal error", ex);
                System.Windows.Forms.MessageBox.Show("NoCap hit a problem and has to close:\n\n" + ex.Message + "\n\nDetails are in " + Log.FilePath, "NoCap");
                return 1;
            }
        }

        public static void LoadThemeResources(Application app)
        {
            app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/NoCap;component/Themes/Controls.xaml") });
        }

        private void Start(string[] args)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            DispatcherUnhandledException += (s, e) =>
            {
                Log.Error("Unhandled UI error", e.Exception);
                NcDialog.Error(null, "Something went wrong", "NoCap kept running. The details below are also in the log.", e.Exception);
                e.Handled = true;
            };
            Log.Info("NoCap " + AppPaths.CurrentVersionText + " starting on " + Environment.OSVersion + (AppPaths.IsInstalledEdition ? " (installed)" : " (portable)"));

            bool firstRun = !File.Exists(AppPaths.SettingsFile);
            Settings = AppSettings.Load();
            NoCap.Ui.AppIcons.SetStyle(Settings.AppIcon);   // before the tray and any window take their icon
            if (!Environment.GetCommandLineArgs().Contains("--self-test")) NoCap.Ui.ShortcutIcons.UpdateSoon(Settings.AppIcon, onlyIfNew: true); // desktop and Start menu shortcuts show it too
            LoadThemeResources(this);
            ThemeManager.Apply(Settings.Theme);
            ThemeManager.WatchSystemTheme();

            _pipeline = new CapturePipeline(this);
            Tray = new TrayIcon(this);
            _hotkeys = new HotkeyManager();
            NoCap.Capture.OwnWindowParts.Install();
            _hotkeys.Pressed += OnHotkey;
            RetryHotkeysAfterStartup(RegisterHotkeys(showProblems: true));
            StartRemoteKeys();
            StartHoldKeys();
            StartupRegistration.Sync(Settings.StartWithWindows);
            NoCap.Editor.ExplorerVerb.RefreshIcon(AppPaths.ExecutablePath); // an entry from an earlier NoCap gets the editor icon
            NoCap.Editor.ExplorerPackage.SyncAtStart(AppPaths.ExecutablePath); // Windows 11: the short-menu entry follows the classic one
            Exit += (s, e) => NoCap.Editor.ExplorerPackage.FinishAtExit();

            // second launches ask this instance to show its settings
            var listener = new Thread(() =>
            {
                while (_signal.WaitOne()) Dispatcher.BeginInvoke(new Action(() => ShowSettings()));
            }) { IsBackground = true, Name = "NoCap single-instance listener" };
            listener.Start();

            Updates = new UpdateService(Settings);
            Updates.StateChanged += OnUpdateStateChanged;
            Updates.Start();
            InitAreas();

            string updatedFrom = ArgValue(args, "--updated");
            string updateFailed = ArgValue(args, "--update-failed");
            bool selfTestExit = Environment.GetEnvironmentVariable("NOCAP_SELFTEST_EXIT_AFTER_HEALTHY") == "1";
            if (updateFailed != null && selfTestExit)
            {
                Directory.CreateDirectory(AppPaths.LocalDirectory);
                File.WriteAllText(Path.Combine(AppPaths.LocalDirectory, "update-failed.txt"), updateFailed);
                Shutdown(4);
                return;
            }

            bool startup = args.Contains("--startup") || HasEditorFileArg(args) || args.Contains(LibraryArgument); // opening a file, the editor or the library doesn't show Settings
            if (firstRun || args.Contains("--settings") || (!startup && updatedFrom == null && updateFailed == null)) ShowSettings();
            if (firstRun) Settings.Save();
            if (updatedFrom != null)
            {
                // reported only once the tray icon, hotkeys and update checks are all up
                PortableUpdater.CleanupAfterUpdate(updatedFrom);
                Settings.PostponedVersion = null;
                SaveSettingsSoon();
                if (selfTestExit) { Shutdown(0); return; }
                Tray.Balloon("NoCap updated", "Now running " + AppPaths.CurrentVersionText + ". Your settings were kept.", false);
            }
            if (updateFailed != null)
                Dispatcher.BeginInvoke(new Action(() => NcDialog.Show(null, "The update didn't finish",
                    "NoCap put the previous version back, so everything works as before. You can try the update again from Settings > App updates.",
                    updateFailed + "\n\nLog: " + Log.FilePath, "OK", null, false, DialogKind.Warning)));
        }

        private static string ArgValue(string[] args, string name)
        {
            int i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : (i >= 0 ? "" : null);
        }

        public Dictionary<CaptureAction, string> RegisterHotkeys(bool showProblems)
        {
            var failures = _hotkeys.RegisterAll(Settings);
            UpdateHoldKey();
            var presetProblems = PresetHotkeyProblems(); // capture modes
            if (showProblems && (failures.Count > 0 || presetProblems.Count > 0))
            {
                string list = string.Join("\n", failures.Select(f => HotkeyManager.Describe(f.Key) + ": " + f.Value).Concat(presetProblems));
                Tray.Balloon("Some shortcuts are taken", list + "\nChange them in Settings > Hotkeys.", true);
            }
            return failures;
        }

        public System.Collections.Generic.Dictionary<CaptureAction, string> TryRegisterHotkeys() { HotkeysSuspended = false; var r = _hotkeys.RegisterAll(Settings); UpdateHoldKey(); return r; }
        internal volatile bool HotkeysSuspended;
        public bool IsHotkeyAvailable(HotkeyGesture g) => _hotkeys.IsAvailable(g);
        public void SuspendHotkeys() { HotkeysSuspended = true; _hotkeys.UnregisterAll(); }

        public void Capture(CaptureAction action, int delaySeconds = 0, CaptureExtras extras = null)
        {
            if (ActionHandlers.TryGetValue(action, out var handler)) { handler(); return; }
            _pipeline.Run(action, delaySeconds, null, extras);
        }

        public bool IsCapturing => _pipeline?.IsBusy == true;

        /// <summary>Self-test only: settings and updater without tray, hotkeys or timers.</summary>
        internal void InitForSelfTest(AppSettings settings, UpdateService updates)
        {
            Settings = settings;
            Updates = updates;
            _hotkeys = new HotkeyManager();
            InitAreas();
        }

        /// <summary>Closes every window (editors may ask to save) and exits so the update can replace NoCap. False when the user kept an editor open.</summary>
        public bool CloseWindowsForUpdate()
        {
            foreach (var w in Windows.OfType<EditorWindow>().ToList()) { w.Close(); if (w.IsVisible) return false; }
            return true;
        }

        public void ShutdownForUpdate()
        {
            SaveSettingsNow();
            foreach (var w in Windows.OfType<Window>().ToList()) { try { w.Close(); } catch { } }
            Shutdown();
        }

        public void OpenEditor(CaptureResult r)
        {
            var editor = new EditorWindow(r.EditableImage ?? r.Image, r.SavedPath, r.Title, Settings, SaveSettingsSoon, r.Info, r.Pointer, r.EditableImage != null ? r.Pieces : null, r.SavedHash);

            if (EditorWindow.OpenAsTab(editor)) return; // editor area: joins an open editor as a tab when the setting allows
            editor.Show();
            editor.Activate();
            editor.Topmost = true; editor.Topmost = false; // bring in front of whatever was captured
        }

        public void ShowSettings(string page = null, bool checkNow = false)
        {
            if (_settingsWindow == null || !_settingsWindow.IsLoaded)
            {
                _settingsWindow = new SettingsWindow(this);
                _settingsWindow.Closed += (s, e) => _settingsWindow = null;
                _settingsWindow.Show();
            }
            if (_settingsWindow.WindowState == WindowState.Minimized) _settingsWindow.WindowState = WindowState.Normal;
            _settingsWindow.Activate();
            if (page != null) _settingsWindow.Navigate(page);
            if (checkNow) Updates.CheckNow(manual: true);
        }

        public void OpenCaptureFolder()
        {
            try
            {
                Directory.CreateDirectory(Settings.EffectiveCaptureFolder);
                Process.Start(new ProcessStartInfo("explorer.exe", "\"" + Settings.EffectiveCaptureFolder + "\"") { UseShellExecute = true });
            }
            catch (Exception ex) { NcDialog.Error(null, "Couldn't open the folder", Settings.EffectiveCaptureFolder, ex); }
        }

        /// <summary>Coalesces many small changes (window moves, colour picks) into one atomic write.</summary>
        public void SaveSettingsSoon()
        {
            if (_saveTimer == null)
            {
                _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
                _saveTimer.Tick += (s, e) => { _saveTimer.Stop(); SaveSettingsNow(); };
            }
            _saveTimer.Stop(); _saveTimer.Start();
        }

        public void SaveSettingsNow()
        {
            try { Settings.Save(); }
            catch (Exception ex) { Log.Error("Settings save failed", ex); }
        }

        private void OnUpdateStateChanged()
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                _settingsWindow?.RefreshUpdates();
                var st = Updates.State;
                bool wantNotice = (st.Kind == UpdateKind.Available || st.Kind == UpdateKind.Downloading || st.Kind == UpdateKind.Ready || st.Kind == UpdateKind.Verifying)
                                  && !Updates.IsPostponed(st.Latest) && !Updates.IsInstalling;
                if (wantNotice)
                {
                    if (_notice == null) { _notice = new UpdateNotice(this); _notice.Closed += (s, e) => _notice = null; _notice.Show(); }
                    _notice.Refresh();
                }
                else if (st.Kind == UpdateKind.Error && _notice != null) _notice.Refresh();
                else _notice?.Close();
            }));
        }

        public void ReviewAndInstall(Window owner)
        {
            if (Updates.State.Kind != UpdateKind.Ready) return;
            var dialog = new InstallDialog(this) { Owner = owner != null && owner.IsVisible ? owner : null };
            dialog.ShowDialog();
        }

        public void Quit()
        {
            foreach (var w in Windows.OfType<Window>().ToList()) { w.Close(); if (w.IsVisible) return; } // an editor may cancel to save
            SaveSettingsNow();
            Shutdown();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            try { HoldKeys?.Dispose(); RemoteKeys?.Dispose(); _hotkeys?.Dispose(); Tray?.Dispose(); Updates?.Dispose(); } catch { }
            base.OnExit(e);
        }
    }

    internal static class StartupRegistration
    {
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        public static void Sync(bool enabled)
        {
            try
            {
                using (var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (enabled) key.SetValue("NoCap", "\"" + AppPaths.ExecutablePath + "\" --startup");
                    else if (key.GetValue("NoCap") != null) key.DeleteValue("NoCap", false);
                }
            }
            catch (Exception ex) { Log.Warn("Start with Windows not updated: " + ex.Message); }
        }
    }
}
