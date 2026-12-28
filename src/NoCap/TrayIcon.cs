using System;
using System.Collections.Generic;
using System.Linq;
using System.Drawing;
using System.Windows.Forms;

namespace NoCap
{
    /// <summary>Notification-area icon: the always-available way to capture, open settings and quit.</summary>
    internal sealed class TrayIcon : IDisposable
    {
        private readonly NotifyIcon _icon;
        private readonly NoCapApp _app;
        private readonly ToolStripMenuItem _region, _last, _full, _window;

        /// <summary>Test hooks: the tray menu and its Open editor item.</summary>
        internal ContextMenuStrip TrayMenu { get; }
        internal ToolStripMenuItem EditorItem { get; }
        internal ToolStripMenuItem CaptureWidgetItem { get; }
        internal ToolStripMenuItem LibraryItem { get; }

        public TrayIcon(NoCapApp app)
        {
            _app = app;
            var menu = new ContextMenuStrip { ShowImageMargin = true }; // room for the Open editor icon
            TrayMenu = menu;
            _region = Item("Capture region", () => app.Capture(CaptureAction.Region));
            _last = Item("Capture last region", () => app.Capture(CaptureAction.LastRegion));
            _full = Item("Capture full screen", () => app.Capture(CaptureAction.FullScreen));
            _window = Item("Capture active window", () => app.Capture(CaptureAction.ActiveWindow));
            var delayed = new ToolStripMenuItem("Capture region after a delay");
            foreach (var secs in new[] { 3, 5, 10 })
                delayed.DropDownItems.Add(Item(secs + " seconds", () => app.Capture(CaptureAction.Region, secs)));
            var openFolder = Item("Open captures folder", app.OpenCaptureFolder);
            var settings = Item("Settings", () => app.ShowSettings());
            var updates = Item("Check for updates", () => app.ShowSettings("updates", checkNow: true));
            var exit = Item("Exit NoCap", app.Quit);
            menu.Items.AddRange(new ToolStripItem[]
            {
                _region, _last, _full, _window, delayed, new ToolStripSeparator(),
                openFolder, settings, updates, new ToolStripSeparator(), exit,
            });
            // ---- capture modes area: fixed, multi-area, scrolling, open image, presets ----
            NoCap.Capture.CaptureModesTray.Install(menu, app, menu.Items.IndexOf(delayed) + 1);
            // ---- end capture modes ----
            menu.Opening += (s, e) => RefreshShortcuts();
            // --- recording (feat/recording): start/stop items after the capture items ---
            int recAt = menu.Items.IndexOf(delayed) + 1;
            var recVideo = Item("Record video", () => app.Capture(CaptureAction.RecordVideo));
            var recGif = Item("Record GIF", () => app.Capture(CaptureAction.RecordGif));
            var recStop = Item("Stop recording", app.StopRecording);
            menu.Items.Insert(recAt, recStop);
            menu.Items.Insert(recAt, recGif);
            menu.Items.Insert(recAt, recVideo);
            menu.Opening += (s, e) =>
            {
                recVideo.Visible = recGif.Visible = !app.IsRecording;
                recStop.Visible = app.IsRecording;
                recVideo.ShortcutKeyDisplayString = Display(app.Settings.GetHotkey(CaptureAction.RecordVideo));
                recGif.ShortcutKeyDisplayString = Display(app.Settings.GetHotkey(CaptureAction.RecordGif));
            };
            // --- end recording ---

            // ---- library and text recognition (library area) ----
            var grabText = Item("Grab text from a region", () => app.Capture(CaptureAction.GrabText));
            var library = Item("Open library", () => app.Capture(CaptureAction.OpenLibrary));
            var libraryIcon = Ui.AppIcons.LibraryTrayIcon(16);
            if (libraryIcon != null) { library.Image = libraryIcon.ToBitmap(); libraryIcon.Dispose(); }
            library.ImageScaling = ToolStripItemImageScaling.SizeToFit;
            library.Font = new Font(menu.Font, System.Drawing.FontStyle.Bold);
            LibraryItem = library;
            var editor = Item("Open editor", app.OpenEditorWindow);
            var editorIcon = Ui.AppIcons.EditorTrayIcon(16);
            if (editorIcon != null) { editor.Image = editorIcon.ToBitmap(); editorIcon.Dispose(); }
            editor.ImageScaling = ToolStripItemImageScaling.SizeToFit;
            editor.Font = new Font(menu.Font, System.Drawing.FontStyle.Bold); // stands out from the capture items
            EditorItem = editor;
            var widget = Item("Open the capture widget", app.ShowCaptureWidget);
            using (var widgetIcon = Ui.AppIcons.CaptureWidgetTrayIcon(16))
                if (widgetIcon != null) widget.Image = widgetIcon.ToBitmap();
            widget.ImageScaling = ToolStripItemImageScaling.SizeToFit;
            CaptureWidgetItem = widget;
            menu.Items.Add(widget);
            menu.Items.Insert(menu.Items.IndexOf(delayed) + 1, grabText);
            menu.Items.Insert(menu.Items.IndexOf(grabText) + 2, library); // first item after the capture section
            menu.Items.Insert(menu.Items.IndexOf(library) + 1, editor);
            menu.Opening += (s, e) =>
            {
                grabText.Visible = app.ActionHandlers.ContainsKey(CaptureAction.GrabText);
                grabText.ShortcutKeyDisplayString = Display(app.Settings.GetHotkey(CaptureAction.GrabText));
                library.ShortcutKeyDisplayString = Display(app.Settings.GetHotkey(CaptureAction.OpenLibrary));
            };
            // ---- end library ----

            _recordingItems.UnionWith(new ToolStripItem[] { recVideo, recGif, recStop });
            _fileItems.UnionWith(new ToolStripItem[] { openFolder });
            _settingsItems.UnionWith(new ToolStripItem[] { settings, updates });
            _bottomItems.AddRange(new ToolStripItem[] { editor, widget, library, exit });
            Arrange();

            _icon = new NotifyIcon
            {
                Icon = LoadIcon(),
                Text = "NoCap " + AppPaths.CurrentVersionText,
                ContextMenuStrip = menu,
                Visible = true,
            };
            _icon.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) app.Capture(CaptureAction.Region); };
            NoCap.Ui.AppIcons.Changed += OnIconChanged;
            _icon.BalloonTipClicked += (s, e) => (_balloonClick ?? app.OpenCaptureFolder)();
        }

        private readonly HashSet<ToolStripItem> _recordingItems = new HashSet<ToolStripItem>();
        private readonly HashSet<ToolStripItem> _fileItems = new HashSet<ToolStripItem>();
        private readonly HashSet<ToolStripItem> _settingsItems = new HashSet<ToolStripItem>();
        private readonly List<ToolStripItem> _bottomItems = new List<ToolStripItem>();

        /// <summary>Adds an item to the settings group (after Settings and Check for updates) and puts the menu back in order.</summary>
        internal void AddSettingsItem(ToolStripItem item)
        {
            if (!TrayMenu.Items.Contains(item)) TrayMenu.Items.Add(item);
            _settingsItems.Add(item);
            Arrange();
        }

        /// <summary>Adds an item to the files group (after Open captures folder) and puts the menu back in order.</summary>
        internal void AddFileItem(ToolStripItem item)
        {
            if (!TrayMenu.Items.Contains(item)) TrayMenu.Items.Add(item);
            _fileItems.Add(item);
            Arrange();
        }

        /// <summary>
        /// Puts the tray menu in its fixed order, whatever order the areas added their items in: captures, then recording,
        /// then files and guides, then settings, then Editor, Capture Widget, Library and Exit NoCap.
        /// </summary>
        internal void Arrange()
        {
            var items = TrayMenu.Items.Cast<ToolStripItem>().Where(i => !(i is ToolStripSeparator)).ToList();
            var captures = items.Where(i => !_recordingItems.Contains(i) && !_fileItems.Contains(i) && !_settingsItems.Contains(i) && !_bottomItems.Contains(i)).ToList();
            var groups = new List<List<ToolStripItem>>
            {
                captures,
                items.Where(_recordingItems.Contains).ToList(),
                items.Where(_fileItems.Contains).ToList(),
                items.Where(_settingsItems.Contains).ToList(),
                _bottomItems.Where(items.Contains).ToList(),
            };
            TrayMenu.SuspendLayout();
            TrayMenu.Items.Clear();
            foreach (var g in groups.Where(g => g.Count > 0))
            {
                if (TrayMenu.Items.Count > 0) TrayMenu.Items.Add(new ToolStripSeparator());
                foreach (var i in g) TrayMenu.Items.Add(i);
            }
            TrayMenu.ResumeLayout();
        }

        /// <summary>The menu's item texts in order, with "-" for a separator (self-test).</summary>
        internal List<string> MenuOrder() => TrayMenu.Items.Cast<ToolStripItem>().Select(i => i is ToolStripSeparator ? "-" : i.Text).ToList();

        private static ToolStripMenuItem Item(string text, Action action)
        {
            var i = new ToolStripMenuItem(text);
            i.Click += (s, e) => action();
            return i;
        }

        private void RefreshShortcuts()
        {
            var s = _app.Settings;
            _region.ShortcutKeyDisplayString = Display(s.GetHotkey(CaptureAction.Region));
            _last.ShortcutKeyDisplayString = Display(s.GetHotkey(CaptureAction.LastRegion));
            _full.ShortcutKeyDisplayString = Display(s.GetHotkey(CaptureAction.FullScreen));
            _window.ShortcutKeyDisplayString = Display(s.GetHotkey(CaptureAction.ActiveWindow));
        }

        private static string Display(string gesture) => HotkeyGesture.TryParse(gesture, out var g) && !g.IsEmpty ? g.DisplayText : "";

        private static Icon LoadIcon()
        {
            var size = SystemInformation.SmallIconSize;
            var chosen = NoCap.Ui.AppIcons.TrayIcon(Math.Max(size.Width, size.Height));
            if (chosen != null) return chosen;
            try { return Icon.ExtractAssociatedIcon(AppPaths.ExecutablePath) ?? SystemIcons.Application; }
            catch { return SystemIcons.Application; }
        }

        private void OnIconChanged()
        {
            var old = _icon.Icon;
            _icon.Icon = LoadIcon();
            if (old != null && !ReferenceEquals(old, SystemIcons.Application)) old.Dispose();
        }

        /// <summary>Self-test: the icon the notification area shows now.</summary>
        internal Icon CurrentIcon => _icon.Icon;

        private Action _balloonClick;

        /// <summary>Shows a notification. Clicking it runs <paramref name="click"/>, or opens the capture folder.</summary>
        public void Balloon(string title, string text, bool warning, Action click = null)
        {
            _balloonClick = click;
            _icon.ShowBalloonTip(4000, title, text, warning ? ToolTipIcon.Warning : ToolTipIcon.Info);
        }

        public void Dispose() { NoCap.Ui.AppIcons.Changed -= OnIconChanged; _icon.Visible = false; _icon.Dispose(); }
    }
}
