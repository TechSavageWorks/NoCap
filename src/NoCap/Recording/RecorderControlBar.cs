using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using NoCap.Themes;
using NoCap.Ui;

namespace NoCap.Recording
{
    /// <summary>
    /// The small always-on-top bar while recording: countdown, elapsed time, pause/resume, stop, cancel and the
    /// microphone / system audio switches. Excluded from the capture on Windows 10 2004+; elsewhere it is placed
    /// outside the recorded area when there's room.
    /// </summary>
    internal sealed class RecorderControlBar : Window
    {
        private readonly RecordingKind _kind;
        private readonly TextBlock _time = new TextBlock();
        private readonly Ellipse _dot = new Ellipse { Width = 10, Height = 10, Margin = new Thickness(2, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        private readonly ToggleButton _pause, _mic, _system;
        private readonly Button _stop, _cancel;
        private bool _counting = true, _paused, _audioLocked;

        public bool Excluded { get; private set; }

        public event Action<bool> PauseToggled;          // true = paused
        public event Action StopRequested;
        public event Action CancelRequested;
        /// <summary>Esc while the bar has the keyboard: throw this take away and pick the area again.</summary>
        public event Action PickAgainRequested;
        public event Action<bool, bool> AudioToggled;    // (microphone?, on)

        public bool MicrophoneOn => _mic.IsChecked == true;
        public bool SystemAudioOn => _system.IsChecked == true;

        public RecorderControlBar(RecordingKind kind, bool microphone, bool systemAudio, bool audioAvailable)
        {
            _kind = kind;
            Title = kind == RecordingKind.Gif ? "NoCap GIF recording" : "NoCap recording";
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
            _time.FontFamily = (FontFamily)Application.Current.Resources["CodeFont"];
            _time.FontSize = 15;
            _time.MinWidth = 96;
            _time.VerticalAlignment = VerticalAlignment.Center;
            _time.SetResourceReference(TextBlock.ForegroundProperty, "Nc.Text");
            AutomationProperties.SetLiveSetting(_time, AutomationLiveSetting.Off);

            _pause = Tool(RecIcons.Pause, "Pause (the recording waits until you resume)");
            _pause.Click += (s, e) => { _paused = _pause.IsChecked == true; UpdatePause(); PauseToggled?.Invoke(_paused); };
            _stop = new Button { Content = Icons.WithText(RecIcons.Stop, "Stop"), Style = (Style)Application.Current.Resources["Nc.Primary"], Margin = new Thickness(4, 0, 0, 0), MinWidth = 0, ToolTip = "Stop and review the recording" };
            AutomationProperties.SetName(_stop, "Stop recording");
            _stop.Click += (s, e) => StopRequested?.Invoke();
            _cancel = new Button { Content = Icons.Make(RecIcons.Cancel), Margin = new Thickness(4, 0, 0, 0), MinWidth = 30, Padding = new Thickness(6, 0, 6, 0), ToolTip = "Cancel and throw the recording away" };
            AutomationProperties.SetName(_cancel, "Cancel recording");
            _cancel.Click += (s, e) => CancelRequested?.Invoke();

            _mic = Tool(RecIcons.Mic, "Microphone");
            _system = Tool(RecIcons.Speaker, "System audio (what you hear)");
            _mic.IsChecked = microphone && audioAvailable;
            _system.IsChecked = systemAudio && audioAvailable;
            _mic.Click += (s, e) => { UpdateAudioTips(); AudioToggled?.Invoke(true, _mic.IsChecked == true); };
            _system.Click += (s, e) => { UpdateAudioTips(); AudioToggled?.Invoke(false, _system.IsChecked == true); };
            if (!audioAvailable) { _mic.IsEnabled = _system.IsEnabled = false; }
            UpdateAudioTips();

            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 6, 8, 6) };
            var grip = new StackPanel { Orientation = Orientation.Horizontal, Background = Brushes.Transparent, Cursor = Cursors.SizeAll, ToolTip = "Drag to move" };
            grip.Children.Add(_dot);
            grip.Children.Add(_time);
            grip.MouseLeftButtonDown += (s, e) => { try { DragMove(); } catch (InvalidOperationException) { } };
            row.Children.Add(grip);
            row.Children.Add(_pause);
            if (kind == RecordingKind.Video) { row.Children.Add(Separator()); row.Children.Add(_mic); row.Children.Add(_system); }
            row.Children.Add(Separator());
            row.Children.Add(_cancel);
            row.Children.Add(_stop);

            var frame = new Border { Child = row, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(0) };
            frame.SetResourceReference(Border.BackgroundProperty, "Nc.Panel");
            frame.SetResourceReference(Border.BorderBrushProperty, "Nc.Line");
            Content = frame;

            PreviewKeyDown += (s, e) =>
            {
                if (e.Key != Key.Escape || e.IsRepeat) return;
                if (PickAgainRequested != null) PickAgainRequested(); else CancelRequested?.Invoke();
                e.Handled = true;
            };
            SourceInitialized += (s, e) =>
            {
                ThemeManager.ApplyTitleBar(this);
                Excluded = CaptureExclusion.TryExclude(new WindowInteropHelper(this).Handle);
            };
            ShowCountdown(0);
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

        private void UpdatePause()
        {
            _pause.Content = Icons.Make(_paused ? RecIcons.Play : RecIcons.Pause);
            _pause.ToolTip = _paused ? "Resume recording" : "Pause (the recording waits until you resume)";
            AutomationProperties.SetName(_pause, _paused ? "Resume recording" : "Pause recording");
            _dot.SetResourceReference(Shape.FillProperty, _paused ? "Nc.Warning" : "Nc.Danger");
        }

        private void UpdateAudioTips()
        {
            if (_audioLocked)
            {
                _mic.ToolTip = _system.ToolTip = "This recording started without sound. Switch audio on before the countdown ends to record it.";
                return;
            }
            _mic.ToolTip = "Microphone: " + (_mic.IsChecked == true ? "on" : "off");
            _system.ToolTip = "System audio (what you hear): " + (_system.IsChecked == true ? "on" : "off");
        }

        /// <summary>Shows "Starting in n" (n = 0 means waiting to start).</summary>
        public void ShowCountdown(int seconds)
        {
            _counting = true;
            _time.Text = seconds > 0 ? "Starting in " + seconds : "Get ready";
            _pause.IsEnabled = false;
            _stop.IsEnabled = false;
        }

        /// <summary>Recording has started. Without an audio track, the audio switches can no longer change anything.</summary>
        public void ShowRecording(bool hasAudioTrack)
        {
            _counting = false;
            _pause.IsEnabled = true;
            _stop.IsEnabled = true;
            if (!hasAudioTrack && _kind == RecordingKind.Video)
            {
                _audioLocked = true;
                _mic.IsEnabled = _system.IsEnabled = false;
                _mic.IsChecked = _system.IsChecked = false;
                UpdateAudioTips();
            }
            SetElapsed(TimeSpan.Zero, false);
        }

        public void ShowStopping()
        {
            _time.Text = _kind == RecordingKind.Gif ? "Saving frames" : "Finishing";
            _pause.IsEnabled = _stop.IsEnabled = _cancel.IsEnabled = _mic.IsEnabled = _system.IsEnabled = false;
        }

        public void SetElapsed(TimeSpan t, bool paused)
        {
            if (_counting) return;
            if (paused != _paused) { _paused = paused; _pause.IsChecked = paused; UpdatePause(); }
            _time.Text = (t.TotalHours >= 1 ? ((int)t.TotalHours) + ":" + t.Minutes.ToString("00") : t.Minutes.ToString("00")) + ":" + t.Seconds.ToString("00") + (paused ? " paused" : "");
        }

        // ---------------- placement (physical pixels) ----------------

        /// <summary>Puts the bar next to the recorded area: below or above it, else on another screen, else inside it
        /// (where it is invisible to the capture only when <see cref="Excluded"/>).</summary>
        public void PlaceNear(System.Drawing.Rectangle area)
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;
            UpdateLayout();
            GetWindowRect(hwnd, out RECT wr);
            int bw = wr.Right - wr.Left, bh = wr.Bottom - wr.Top;
            var screens = System.Windows.Forms.Screen.AllScreens.Select(s => s.WorkingArea).ToArray();
            System.Drawing.Point? pick = null;
            int cx = area.X + (area.Width - bw) / 2;
            foreach (var p in new[] { new System.Drawing.Point(cx, area.Bottom + 12), new System.Drawing.Point(cx, area.Top - bh - 12) })
            {
                var fit = Fit(new System.Drawing.Rectangle(p.X, p.Y, bw, bh), screens, area);
                if (fit.HasValue) { pick = fit; break; }
            }
            if (pick == null && !Excluded)
            {
                // another monitor, bottom centre
                var other = screens.FirstOrDefault(s => !s.IntersectsWith(area));
                if (!other.IsEmpty) pick = new System.Drawing.Point(other.X + (other.Width - bw) / 2, other.Bottom - bh - 24);
            }
            if (pick == null)
            {
                int y = area.Bottom - bh - 24;
                pick = new System.Drawing.Point(Math.Max(area.X, cx), Math.Max(area.Y, y));
            }
            SetWindowPos(hwnd, new IntPtr(-1) /* HWND_TOPMOST */, pick.Value.X, pick.Value.Y, 0, 0, 0x0001 /* NOSIZE */ | 0x0010 /* NOACTIVATE */);
        }

        private static System.Drawing.Point? Fit(System.Drawing.Rectangle bar, System.Drawing.Rectangle[] screens, System.Drawing.Rectangle area)
        {
            foreach (var s in screens)
            {
                if (bar.Bottom <= s.Top || bar.Top >= s.Bottom) continue; // vertically on another screen
                if (bar.Top < s.Top || bar.Bottom > s.Bottom) continue;
                int x = Math.Max(s.Left, Math.Min(s.Right - bar.Width, bar.X));
                var moved = new System.Drawing.Rectangle(x, bar.Y, bar.Width, bar.Height);
                if (moved.Left >= s.Left && moved.Right <= s.Right && !moved.IntersectsWith(area)) return moved.Location;
            }
            return null;
        }

        [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    }
}
