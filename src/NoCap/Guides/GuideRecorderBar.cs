using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using NoCap.Recording;
using NoCap.Themes;
using NoCap.Ui;

namespace NoCap.Guides
{
    /// <summary>
    /// Starts and finishes a recorded guide: shows the recorder bar, runs <see cref="GuideRecorder"/>, and on Finish
    /// writes the steps into a new guide (or the guide it was started from) and opens it.
    /// </summary>
    internal static class GuideRecordingSession
    {
        public static GuideRecorder Recorder { get; private set; }
        public static GuideRecorderBar Bar { get; private set; }
        private static GuideWindow _into;
        private static readonly List<Window> _hidden = new List<Window>();

        public static bool Active => Recorder != null;
        public static event Action Changed;

        /// <summary>Self-test only: record NoCap's own windows too (the test clicks a window of its own).</summary>
        internal static bool IncludeOwnWindows { get; set; }
        /// <summary>Self-test only: no dialogs (a modal dialog would stop the test).</summary>
        internal static bool Quiet { get; set; }

        /// <summary>Starts recording. <paramref name="into"/>: add the steps to this guide instead of a new one. <paramref name="hide"/>: minimised while recording.</summary>
        public static bool Start(GuideWindow into = null, Window hide = null)
        {
            if (Active) { Bar?.Flash(); return false; }
            string folder = System.IO.Path.Combine(AppPaths.LocalDirectory, "GuideRecording", Guide.NewId());
            try
            {
                var r = new GuideRecorder(folder) { IncludeOwnWindows = IncludeOwnWindows };
                var bar = new GuideRecorderBar();
                bar.Show();
                r.IgnoreWindow = new WindowInteropHelper(bar).Handle;
                r.Changed += n => bar.Dispatcher.BeginInvoke(new Action(() => bar.SetCount(n)));
                bar.PauseToggled += p => r.Paused = p;
                bar.TypingToggled += on => r.RecordTyping = on;
                bar.StopRequested += () => { var _ = FinishAsync(); };
                bar.CancelRequested += () => Cancel(ask: true);
                Recorder = r; Bar = bar; _into = into;
                _hidden.Clear();
                foreach (var h in new[] { hide, into })
                    if (h != null && h.IsLoaded && !_hidden.Contains(h)) { _hidden.Add(h); h.WindowState = WindowState.Minimized; }
                r.Start();
                if (!r.Hooked) bar.SetNote("Windows didn't allow the mouse and keyboard hooks, so only apps opening and closing are recorded.");
                Changed?.Invoke();
                return true;
            }
            catch (Exception ex)
            {
                Log.Error("Guide recording failed to start", ex);
                Cleanup();
                if (!Quiet) NcDialog.Error(null, "Couldn't start recording", "The details below are also in the log.", ex);
                return false;
            }
        }

        /// <summary>Stops, writes the steps into the guide and opens it. Null when nothing was recorded.</summary>
        public static async Task<GuideWindow> FinishAsync()
        {
            var r = Recorder;
            if (r == null) return null;
            Bar?.ShowStopping();
            List<RecordedAction> actions;
            try { actions = await r.StopAsync(); }
            catch (Exception ex) { Log.Error("Guide recording failed to stop", ex); actions = new List<RecordedAction>(); }
            GuideWindow w = null;
            RestoreHidden(except: _into); // the guide the steps go into comes back last, in front
            try
            {
                w = Save(actions, _into, GuideHost.Store);
                if (w == null && actions.Count == 0 && !Quiet)
                    NcDialog.Show(null, "Nothing was recorded", "Start recording, then click, type and open apps as you normally would. Each action becomes a step.");
            }
            catch (Exception ex) { Log.Error("Recorded guide not saved", ex); if (!Quiet) NcDialog.Error(null, "Couldn't save the recorded guide", "The details below are also in the log.", ex); }
            finally
            {
                try { if (Directory.Exists(r.Folder)) Directory.Delete(r.Folder, true); } catch (Exception ex) { Log.Warn("Guide recording folder not deleted: " + ex.Message); }
                var into = _into;
                Cleanup();
                if (w == null && into != null && into.IsLoaded && into.WindowState == WindowState.Minimized) into.WindowState = WindowState.Normal;
            }
            return w;
        }

        /// <summary>Throws the recording away.</summary>
        public static void Cancel(bool ask)
        {
            var r = Recorder;
            if (r == null) return;
            if (ask && r.Count > 0 && NcDialog.Ask(Bar, "Throw this recording away?", r.Count + (r.Count == 1 ? " action was" : " actions were") + " recorded. Nothing is added to a guide.", null, "Throw away", "Keep recording", true, DialogKind.Confirm) != true) return;
            r.Discard();
            RestoreHidden(except: null);
            Cleanup();
        }

        private static void Cleanup()
        {
            try { Recorder?.Dispose(); } catch { }
            Recorder = null;
            try { Bar?.Close(); } catch { }
            Bar = null; _into = null; _hidden.Clear();
            Changed?.Invoke();
        }

        private static void RestoreHidden(Window except)
        {
            foreach (var h in _hidden)
                if (h != except && h.IsLoaded && h.WindowState == WindowState.Minimized) h.WindowState = WindowState.Normal;
        }

        /// <summary>Writes recorded steps into <paramref name="into"/>, or a new guide that it opens. Null when there were no steps.</summary>
        internal static GuideWindow Save(List<RecordedAction> actions, GuideWindow into, GuideStore store)
        {
            var steps = GuideStepWriter.Build(actions, System.Windows.Forms.SystemInformation.DoubleClickTime, Math.Max(2, System.Windows.Forms.SystemInformation.DoubleClickSize.Width / 2));
            if (steps.Count == 0) return null;
            if (into != null && into.IsLoaded)
            {
                into.AddRecordedSteps(steps);
                if (into.WindowState == WindowState.Minimized) into.WindowState = WindowState.Normal;
                into.Activate();
                return into;
            }
            var g = store.Create(GuideStepWriter.TitleFor(actions));
            g.Summary = "Recorded with NoCap on " + DateTime.Now.ToString("d MMMM yyyy") + ". Check each step's wording, and hide anything private, before you share it.";
            foreach (var s in steps) Attach(store, g, s);
            store.Save(g);
            return GuideHost.Open(g, collect: false);
        }

        /// <summary>Adds a recorded step to a guide: its picture copied into the guide's folder, markers moved into picture pixels.</summary>
        internal static void Attach(GuideStore store, Guide g, RecordedStep rs)
        {
            var s = rs.Step;
            if (!string.IsNullOrEmpty(rs.Image) && File.Exists(rs.Image))
            {
                string dir = System.IO.Path.Combine(store.FolderFor(g), GuideStore.ImagesFolder);
                Directory.CreateDirectory(dir);
                s.Image = s.Id + ".png";
                File.Copy(rs.Image, System.IO.Path.Combine(dir, s.Image), true);
                foreach (var m in rs.Marks)
                {
                    int x = m.X - rs.ImageBounds.X, y = m.Y - rs.ImageBounds.Y;
                    if (x >= 0 && y >= 0 && x < rs.ImageBounds.Width && y < rs.ImageBounds.Height) s.Markers.Add(new GuideMarker { X = x, Y = y });
                }
            }
            g.Steps.Add(s);
        }
    }

    /// <summary>
    /// The small always-on-top bar while a guide is recorded: step count, pause, typing on/off, finish and throw away.
    /// Kept out of the pictures on Windows 10 2004+, and clicks on it are never recorded.
    /// </summary>
    internal sealed class GuideRecorderBar : Window
    {
        public const string KeyboardIcon = "M1.5,4.5 H14.5 V11.5 H1.5 Z M4,7 H4.6 M6.7,7 H7.3 M9.4,7 H10 M12,7 H12.6 M5,9.3 H11";

        private readonly TextBlock _text = new TextBlock();
        private readonly Ellipse _dot = new Ellipse { Width = 10, Height = 10, Margin = new Thickness(2, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        private readonly ToggleButton _pause, _typing;
        private readonly Button _finish, _cancel;
        private bool _paused;
        private int _count;

        public event Action<bool> PauseToggled;
        public event Action<bool> TypingToggled;
        public event Action StopRequested;
        public event Action CancelRequested;

        public bool Excluded { get; private set; }
        public string StatusText => _text.Text;
        internal Button FinishButton => _finish;

        public GuideRecorderBar()
        {
            Title = "NoCap guide recorder";
            Style = (Style)Application.Current.Resources["NcWindow"];
            Icon = AppIcons.WindowIcon;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            SizeToContent = SizeToContent.WidthAndHeight;
            ShowInTaskbar = false;
            Topmost = true;
            ShowActivated = false;
            WindowStartupLocation = WindowStartupLocation.Manual;

            _dot.SetResourceReference(Shape.FillProperty, "Nc.Danger");
            _text.VerticalAlignment = VerticalAlignment.Center;
            _text.MinWidth = 170;
            _text.SetResourceReference(TextBlock.ForegroundProperty, "Nc.Text");

            _pause = Tool(RecIcons.Pause, "Pause recording");
            _pause.Click += (s, e) => { _paused = _pause.IsChecked == true; UpdateText(); PauseToggled?.Invoke(_paused); };
            _typing = Tool(KeyboardIcon, "");
            _typing.IsChecked = true;
            _typing.Click += (s, e) => { UpdateTypingTip(); TypingToggled?.Invoke(_typing.IsChecked == true); };
            UpdateTypingTip();
            _finish = new Button { Content = Icons.WithText(RecIcons.Stop, "Finish"), Style = (Style)Application.Current.Resources["Nc.Primary"], Margin = new Thickness(4, 0, 0, 0), MinWidth = 0, ToolTip = "Stop and turn what you did into a guide" };
            AutomationProperties.SetName(_finish, "Finish recording the guide");
            _finish.Click += (s, e) => StopRequested?.Invoke();
            _cancel = new Button { Content = Icons.Make(RecIcons.Cancel), Margin = new Thickness(4, 0, 0, 0), MinWidth = 30, Padding = new Thickness(6, 0, 6, 0), ToolTip = "Throw this recording away" };
            AutomationProperties.SetName(_cancel, "Throw the recording away");
            _cancel.Click += (s, e) => CancelRequested?.Invoke();

            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 6, 8, 6) };
            var grip = new StackPanel { Orientation = Orientation.Horizontal, Background = Brushes.Transparent, Cursor = Cursors.SizeAll, ToolTip = "Drag to move" };
            grip.Children.Add(_dot);
            grip.Children.Add(_text);
            grip.MouseLeftButtonDown += (s, e) => { try { DragMove(); } catch (InvalidOperationException) { } };
            row.Children.Add(grip);
            row.Children.Add(_pause);
            row.Children.Add(_typing);
            row.Children.Add(Separator());
            row.Children.Add(_cancel);
            row.Children.Add(_finish);

            var frame = new Border { Child = row, BorderThickness = new Thickness(1) };
            frame.SetResourceReference(Border.BackgroundProperty, "Nc.Panel");
            frame.SetResourceReference(Border.BorderBrushProperty, "Nc.Line");
            Content = frame;

            SourceInitialized += (s, e) =>
            {
                ThemeManager.ApplyTitleBar(this);
                Excluded = CaptureExclusion.TryExclude(new WindowInteropHelper(this).Handle);
            };
            Loaded += (s, e) =>
            {
                var work = SystemParameters.WorkArea;
                Left = work.Left + (work.Width - ActualWidth) / 2;
                Top = work.Top + 8;
            };
            UpdateText();
        }

        private static ToggleButton Tool(string icon, string tip)
        {
            var t = new ToggleButton { Style = (Style)Application.Current.Resources["Nc.Tool"], Content = Icons.Make(icon), ToolTip = tip, Margin = new Thickness(2, 0, 0, 0), MinWidth = 32 };
            AutomationProperties.SetName(t, tip);
            return t;
        }

        private static FrameworkElement Separator()
        {
            var r = new Rectangle { Width = 1, Margin = new Thickness(6, 4, 6, 4) };
            r.SetResourceReference(Shape.FillProperty, "Nc.Line");
            return r;
        }

        private void UpdateTypingTip()
        {
            string tip = _typing.IsChecked == true
                ? "Typed text is recorded (never in password boxes). Click to leave it out"
                : "Typed text is left out: steps say \"Type your text\". Click to record it";
            _typing.ToolTip = tip;
            AutomationProperties.SetName(_typing, _typing.IsChecked == true ? "Record typed text: on" : "Record typed text: off");
        }

        private void UpdateText()
        {
            _text.Text = (_paused ? "Paused" : "Recording a guide") + " · " + (_count == 1 ? "1 action" : _count + " actions");
            _pause.Content = Icons.Make(_paused ? RecIcons.Play : RecIcons.Pause);
            _pause.ToolTip = _paused ? "Resume recording" : "Pause recording (nothing is recorded until you resume)";
            AutomationProperties.SetName(_pause, _paused ? "Resume recording" : "Pause recording");
            _dot.SetResourceReference(Shape.FillProperty, _paused ? "Nc.Warning" : "Nc.Danger");
        }

        public void SetCount(int n) { _count = n; UpdateText(); }

        public void SetNote(string note) { ToolTip = note; _text.Text = "Recording (limited)"; }

        public void ShowStopping()
        {
            _text.Text = "Writing the guide…";
            _pause.IsEnabled = _typing.IsEnabled = _finish.IsEnabled = _cancel.IsEnabled = false;
        }

        /// <summary>Draws attention to the bar (a second Start while recording).</summary>
        public void Flash()
        {
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Topmost = false; Topmost = true;
        }
    }
}
