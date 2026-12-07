using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NoCap.Themes;
using NoCap.Capture;
using NoCap.Ui;

namespace NoCap.Recording
{
    /// <summary>
    /// Review window after a recording: playback, a timeline with in/out handles and playhead, trimming and cutting,
    /// saving a frame to the editor, Save / Save as (re-encoded with the edits), GIF export of an MP4, copy, show in
    /// folder and delete. A GIF recording is encoded into the captures folder as soon as the window opens.
    /// </summary>
    internal sealed partial class TrimWindow : Window
    {
        private readonly NoCapApp _app;
        private readonly RecordingResult _r;
        private TrimPlan _plan;
        private string _savedSignature = "";
        private long _in, _out, _playhead;
        private readonly TimelineControl _timeline = new TimelineControl();
        private readonly Grid _stage = new Grid { ClipToBounds = true };
        private MediaElement _media;
        private readonly Image _image = new Image { Stretch = Stretch.Uniform };
        private int _shownFrame = -1;
        private readonly DispatcherTimer _tick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
        private bool _playing;
        private long _playBase;
        private readonly Stopwatch _playWatch = new Stopwatch();
        private readonly Button _play, _save, _saveAs, _exportGif, _frame, _copy, _folder, _delete, _markIn, _markOut, _keep, _cut, _reset;
        private readonly TextBlock _timeText = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0), MinWidth = 120 };
        private readonly TextBlock _info = new TextBlock { TextWrapping = TextWrapping.Wrap };
        private readonly TextBlock _status = new TextBlock { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        private readonly ProgressBar _progress = new ProgressBar { Width = 160, Height = 6, Minimum = 0, Maximum = 1, Margin = new Thickness(10, 0, 0, 0), Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Center };
        private CancellationTokenSource _cts;
        private bool _busy, _deleted, _gifEncoded, _mediaBroken;

        /// <summary>The save, export or encode running now (the self-test waits on it).</summary>
        internal Task CurrentWork { get; private set; } = Task.FromResult(true);

        public TrimWindow(NoCapApp app, RecordingResult result)
        {
            _app = app;
            _r = result;
            _plan = new TrimPlan(Math.Max(1, result.Kind == RecordingKind.Gif && result.Store != null ? result.Store.EndTime : result.Duration));
            _out = _plan.Duration;
            Title = result.ImportedGif ? "Edit GIF - NoCap" : "Review recording - NoCap";
            Style = (Style)Application.Current.Resources["NcWindow"];
            Icon = AppIcons.WindowIcon;
            Width = 960; Height = 680; MinWidth = 640; MinHeight = 460;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            WindowPlacementHelper.Restore(this, app.Settings, "RecordingReview");

            _play = ToolButton(RecIcons.Play, "Play", "Play or pause (Space)");
            _markIn = ToolButton(RecIcons.MarkIn, "Start", "Set the selection start at the playhead (I)");
            _markOut = ToolButton(RecIcons.MarkOut, "End", "Set the selection end at the playhead (O)");
            _keep = ToolButton(RecIcons.Keep, "Keep selection", "Trim away everything outside the selection");
            _cut = ToolButton(RecIcons.Cut, "Cut selection", "Remove the selected part from the middle");
            _reset = new Button { Content = "Undo edits", Style = (Style)Application.Current.Resources["Nc.Link"], ToolTip = "Go back to the whole recording" };
            _frame = ToolButton(RecIcons.Frame, "Save frame", "Save the frame at the playhead as a PNG and open it in the editor");
            _exportGif = ToolButton(RecIcons.Gif, "Export GIF", "Make a GIF of this video (with your edits) in the captures folder");
            _copy = ToolButton(Icons.Copy, "Copy file", "Copy the file so you can paste it into a chat, email or folder");
            _folder = ToolButton(Icons.Folder, "Show in folder", null);
            _delete = new Button { Content = Icons.WithText(RecIcons.Trash, "Delete"), Margin = new Thickness(6, 0, 0, 0) };
            AutomationProperties.SetName(_delete, "Delete the recording");
            _saveAs = new Button { Content = "Save as...", Margin = new Thickness(6, 0, 0, 0) };
            _save = new Button { Content = Icons.WithText(Icons.Save, "Save"), Style = (Style)Application.Current.Resources["Nc.Primary"], Margin = new Thickness(6, 0, 0, 0), ToolTip = "Save your edits to this file (Ctrl+S)" };
            AutomationProperties.SetName(_save, "Save");

            _play.Click += (s, e) => TogglePlay();
            _markIn.Click += (s, e) => SetIn(_playhead);
            _markOut.Click += (s, e) => SetOut(_playhead);
            _keep.Click += (s, e) => Edit(p => p.KeepOnly(Math.Min(_in, _out), Math.Max(_in, _out)));
            _cut.Click += (s, e) => Edit(p => p.Remove(Math.Min(_in, _out), Math.Max(_in, _out)));
            _reset.Click += (s, e) => Edit(p => p.Reset());
            _frame.Click += async (s, e) => await SaveFrame();
            _exportGif.Click += (s, e) => ExportGif();
            _copy.Click += (s, e) => CopyFile();
            _folder.Click += (s, e) => ShowInFolder(_r.Path);
            _delete.Click += (s, e) => Delete();
            _saveAs.Click += (s, e) => SaveAs();
            _save.Click += (s, e) => Save();

            _gif = RecordingSettings.GifOutputOf(app.Settings);
            if (result.ImportedGif)
            {
                _gif.Loop = result.GifTotalPlays == 0;
                _gif.SourceLoopCount = result.GifTotalPlays > 1 ? result.GifTotalPlays - 1 : (int?)null;
                _gifEncoded = true;
                _savedSignature = Signature;
            }
            _loop = new ToggleButton
            {
                Style = (Style)Application.Current.Resources["Nc.Tool"], Content = Icons.WithText(RecIcons.Loop, "Loop"), Margin = new Thickness(0, 0, 6, 0),
                ToolTip = "Play the recording (or the selection) over and over (L)", IsChecked = app.Settings.ReviewLoopPlayback, BorderThickness = new Thickness(1),
            };
            _loop.SetResourceReference(Control.BorderBrushProperty, "Nc.Line");
            AutomationProperties.SetName(_loop, "Loop playback");
            _loop.Click += (s, e) => { _app.Settings.ReviewLoopPlayback = _loop.IsChecked == true; _app.SaveSettingsSoon(); };

            _timeline.Plan = _plan;
            _timeline.Scrubbed += t => { if (_playing) Pause(); Seek(t); };
            _timeline.SelectionChanged += (a, b) => { _in = a; _out = b; RefreshButtons(); };
            AutomationProperties.SetName(_timeline, "Timeline. Left and Right move the playhead, I and O set the selection.");

            Content = BuildLayout();
            BuildPlayer();
            UpdateInfo();
            SyncTimeline();
            RefreshButtons();

            _tick.Tick += (s, e) => OnTick();
            PreviewKeyDown += OnKey;
            Loaded += (s, e) =>
            {
                Topmost = true; Topmost = false;
                if (IsGif)
                {
                    RequestGifPreview();
                    if (!_r.ImportedGif) EncodeInitialGif();
                }
                else _gifEncoded = true;
                _timeline.Focus();
            };
            Closing += OnClosing;
            Closed += OnClosed;
            SourceInitialized += (s, e) => ThemeManager.ApplyTitleBar(this);
        }

        private bool IsGif => _r.Kind == RecordingKind.Gif;
        private string Signature => string.Join(";", _plan.Removed.Select(r => r.Start + "-" + r.End)) + (IsGif ? "|" + _gif.Key : "");
        private bool Dirty => Signature != _savedSignature;

        // ---------------- layout ----------------

        private static Button ToolButton(string icon, string text, string tip)
        {
            var b = new Button { Content = Icons.WithText(icon, text), Margin = new Thickness(0, 0, 6, 0), ToolTip = tip };
            AutomationProperties.SetName(b, text);
            return b;
        }

        private FrameworkElement BuildLayout()
        {
            var root = new DockPanel { Margin = new Thickness(16) };

            var head = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
            var title = new TextBlock { Text = Path.GetFileName(_r.Path), Style = (Style)Application.Current.Resources["Nc.Heading"], TextTrimming = TextTrimming.CharacterEllipsis };
            head.Children.Add(title);
            _info.SetResourceReference(TextBlock.ForegroundProperty, "Nc.TextMuted");
            head.Children.Add(_info);
            foreach (var note in new[] { _r.LimitWarning }.Concat(_r.Notes).Where(n => !string.IsNullOrEmpty(n)))
            {
                var t = new TextBlock { Text = note, TextWrapping = TextWrapping.Wrap };
                t.SetResourceReference(TextBlock.ForegroundProperty, "Nc.Text");
                var b = new Border { Child = t, Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(0, 8, 0, 0), CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1) };
                b.SetResourceReference(Border.BackgroundProperty, "Nc.WarningSoft");
                b.SetResourceReference(Border.BorderBrushProperty, "Nc.Warning");
                head.Children.Add(b);
            }
            DockPanel.SetDock(head, Dock.Top);
            root.Children.Add(head);

            // bottom: status, file actions, edit row, timeline (docked from the bottom up)
            var statusRow = new DockPanel { Margin = new Thickness(0, 10, 0, 0), MinHeight = 22 };
            DockPanel.SetDock(_progress, Dock.Right);
            statusRow.Children.Add(_progress);
            _status.SetResourceReference(TextBlock.ForegroundProperty, "Nc.TextMuted");
            statusRow.Children.Add(_status);
            DockPanel.SetDock(statusRow, Dock.Bottom);

            var fileRow = new DockPanel { Margin = new Thickness(0, 10, 0, 0), LastChildFill = false };
            var left = new WrapPanel();
            left.Children.Add(_frame);
            if (!IsGif) left.Children.Add(_exportGif);
            left.Children.Add(_copy);
            left.Children.Add(_folder);
            var right = new StackPanel { Orientation = Orientation.Horizontal };
            right.Children.Add(_delete);
            right.Children.Add(_saveAs);
            right.Children.Add(_save);
            DockPanel.SetDock(left, Dock.Left);
            DockPanel.SetDock(right, Dock.Right);
            fileRow.Children.Add(left);
            fileRow.Children.Add(right);
            DockPanel.SetDock(fileRow, Dock.Bottom);

            var editRow = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
            editRow.Children.Add(_play);
            editRow.Children.Add(_loop);
            _timeText.FontFamily = (FontFamily)Application.Current.Resources["CodeFont"];
            _timeText.SetResourceReference(TextBlock.ForegroundProperty, "Nc.Text");
            var timeHost = new Border { Child = _timeText, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
            editRow.Children.Add(timeHost);
            editRow.Children.Add(_markIn);
            editRow.Children.Add(_markOut);
            editRow.Children.Add(_keep);
            editRow.Children.Add(_cut);
            editRow.Children.Add(_reset);
            DockPanel.SetDock(editRow, Dock.Bottom);

            _timeline.Margin = new Thickness(-12, 10, -12, 0);
            DockPanel.SetDock(_timeline, Dock.Bottom);

            var gifRow = BuildGifRow();
            DockPanel.SetDock(gifRow, Dock.Bottom);
            root.Children.Add(statusRow);
            root.Children.Add(fileRow);
            root.Children.Add(gifRow);
            root.Children.Add(editRow);
            root.Children.Add(_timeline);

            var stageHost = new Border { Child = _stage, CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), ClipToBounds = true };
            stageHost.SetResourceReference(Border.BackgroundProperty, "Nc.Canvas");
            stageHost.SetResourceReference(Border.BorderBrushProperty, "Nc.Line");
            stageHost.MouseLeftButtonUp += (s, e) => TogglePlay();
            root.Children.Add(stageHost);
            return root;
        }

        private void BuildPlayer()
        {
            if (IsGif)
            {
                RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.HighQuality);
                _stage.Children.Add(_image);
                ShowGifFrame(0);
                return;
            }
            _media = new MediaElement { LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Close, ScrubbingEnabled = true, Stretch = Stretch.Uniform, Volume = 0.8 };
            _media.MediaOpened += (s, e) =>
            {
                _media.Pause();
                if (_media.NaturalDuration.HasTimeSpan && !_plan.IsEdited)
                {
                    long d = _media.NaturalDuration.TimeSpan.Ticks;
                    if (d > 0 && Math.Abs(d - _plan.Duration) > 10_000) { SetPlan(new TrimPlan(d)); }
                }
                Seek(_playhead);
            };
            _media.MediaEnded += (s, e) => Pause();
            _media.MediaFailed += (s, e) => { _mediaBroken = true; Pause(); };
            _media.MediaFailed += (s, e) => SetStatus("This PC can't play the video here (" + e.ErrorException?.Message + "). You can still trim and save it.", warning: true);
            _stage.Children.Add(_media);
            OpenMedia();
        }

        private void OpenMedia()
        {
            if (_media == null || !File.Exists(_r.Path)) return;
            try
            {
                _media.Source = new Uri(_r.Path);
                _media.Play(); // Manual mode opens the file on Play; MediaOpened pauses it at the playhead
            }
            catch (Exception ex)
            {
                // MediaElement needs Windows Media Player, which some editions (N, Server) leave out
                _mediaBroken = true;
                Log.Warn("Video preview unavailable: " + ex.Message);
                SetStatus("This PC can't play the video here (" + ex.Message + "). You can still trim and save it.", warning: true);
            }
        }

        /// <summary>Runs a preview action unless the preview isn't available on this PC.</summary>
        private void MediaDo(Action<MediaElement> action)
        {
            if (_media == null || _mediaBroken) return;
            try { action(_media); }
            catch (Exception ex) { _mediaBroken = true; Log.Warn("Video preview: " + ex.Message); }
        }

        private void CloseMedia()
        {
            if (_media == null) return;
            Pause();
            try { _media.Stop(); _media.Close(); _media.Source = null; }
            catch (Exception ex) { Log.Warn("Closing the video preview: " + ex.Message); }
        }

        private void SetPlan(TrimPlan plan)
        {
            _plan = plan;
            _timeline.Plan = plan;
            _in = 0; _out = plan.Duration;
            _playhead = Math.Min(_playhead, plan.Duration);
            _savedSignature = Signature;
            SyncTimeline();
            UpdateInfo();
            RefreshButtons();
        }

        private void UpdateInfo()
        {
            var parts = new List<string> { _r.Width + " x " + _r.Height, _r.Fps + " fps", TimelineControl.Format(_plan.Duration) };
            if (!IsGif) parts.Add(_r.HasAudio ? "with sound" : "no sound");
            try { if (File.Exists(_r.Path)) parts.Add(FormatSize(new FileInfo(_r.Path).Length)); } catch { }
            if (_r.Dropped > 0 && _r.Frames > 0 && _r.Dropped * 20 > _r.Frames) parts.Add(_r.Dropped + " frames skipped (the PC was busy)");
            _info.Text = string.Join("  ·  ", parts);
        }

        private static string FormatSize(long bytes) => bytes >= 1 << 20 ? (bytes / 1048576.0).ToString("0.0") + " MB" : Math.Max(1, bytes / 1024) + " KB";

        private void RefreshButtons()
        {
            bool idle = !_busy && !_deleted;
            bool fileReady = idle && File.Exists(_r.Path) && _gifEncoded;
            bool selection = Math.Abs(_out - _in) > 0 && !(Math.Min(_in, _out) <= 0 && Math.Max(_in, _out) >= _plan.Duration);
            _keep.IsEnabled = idle && selection;
            _cut.IsEnabled = idle && selection;
            _reset.IsEnabled = idle && _plan.IsEdited;
            _reset.Visibility = _plan.IsEdited ? Visibility.Visible : Visibility.Collapsed;
            _markIn.IsEnabled = _markOut.IsEnabled = idle;
            _save.IsEnabled = idle && _gifEncoded && Dirty;
            _saveAs.IsEnabled = idle && (IsGif || File.Exists(_r.Path));
            _exportGif.IsEnabled = fileReady;
            _copy.IsEnabled = fileReady && !Dirty;
            _copy.ToolTip = Dirty ? "Save your edits first, so the copy has them" : "Copy the file so you can paste it into a chat, email or folder";
            _folder.IsEnabled = fileReady;
            _delete.IsEnabled = idle;
            _frame.IsEnabled = idle;
            RefreshGifControls(idle);
        }

        // ---------------- playback ----------------

        private void TogglePlay() { if (_playing) Pause(); else Play(); }

        private void Play()
        {
            if (_busy && !IsGif) return;
            var kept = _plan.Kept;
            if (kept.Count == 0) return;
            long last = kept[kept.Count - 1].End;
            long start = _plan.NextKept(_playhead);
            if (start >= last - 10_000) start = kept[0].Start; // at the end: from the start
            if (LoopOn && LoopRange(out long ls, out long le) && (start < ls || start >= le - 10_000)) start = ls;
            _playing = true;
            _play.Content = Icons.WithText(RecIcons.Pause, "Pause");
            if (IsGif) { _playBase = start; _playWatch.Restart(); }
            else MediaDo(m => { m.Position = TimeSpan.FromTicks(start); m.Play(); });
            _playhead = start;
            _tick.Start();
        }

        private void Pause()
        {
            _playing = false;
            _tick.Stop();
            _playWatch.Stop();
            _play.Content = Icons.WithText(RecIcons.Play, "Play");
            MediaDo(m => m.Pause());
        }

        private void OnTick()
        {
            if (!_playing) return;
            long pos = IsGif ? _playBase + _playWatch.Elapsed.Ticks : MediaPosition();
            if (_plan.IsRemoved(pos))
            {
                long next = _plan.NextKept(pos);
                if (next >= _plan.Duration) pos = _plan.Duration; // the loop check below restarts or stops
                else if (IsGif) { _playBase += next - pos; pos = next; }
                else { MediaDo(m => m.Position = TimeSpan.FromTicks(next)); pos = next; }
            }
            if (LoopOn && LoopRange(out long loopStart, out long loopEnd) && pos >= loopEnd)
            {
                // back to the start of the selection (or the recording) and keep playing
                if (IsGif) { _playBase = loopStart; _playWatch.Restart(); }
                else MediaDo(m => m.Position = TimeSpan.FromTicks(loopStart));
                pos = loopStart;
                LoopCount++;
            }
            else if (pos >= _plan.Duration) { pos = _plan.Duration; StopAtEnd(); }
            _playhead = pos;
            if (IsGif) ShowGifFrame(pos);
            SyncTimeline();
        }

        private void StopAtEnd() => Pause();

        private long MediaPosition()
        {
            if (_media == null || _mediaBroken) return _playhead + 300_000; // no preview: the playhead still moves at about real speed
            try { return _media.Position.Ticks; } catch { _mediaBroken = true; return _playhead; }
        }

        private void Seek(long t)
        {
            _playhead = Math.Max(0, Math.Min(_plan.Duration, t));
            if (IsGif) ShowGifFrame(_playhead);
            else MediaDo(m => { if (m.Source != null) m.Position = TimeSpan.FromTicks(_playhead); });
            SyncTimeline();
        }

        private void ShowGifFrame(long t)
        {
            var store = _r.Store;
            if (store == null || store.Count == 0) return;
            if (ShowEncodedGif(t)) return;
            int i = store.IndexAt(t);
            if (i == _shownFrame) return;
            try
            {
                var bmp = BitmapSource.Create(store.Width, store.Height, 96, 96, store.PreserveTransparency ? PixelFormats.Bgra32 : PixelFormats.Bgr32, null, store.Read(i), store.Width * 4);
                bmp.Freeze();
                _image.Source = bmp;
                _shownFrame = i;
            }
            catch (Exception ex) { Log.Warn("Couldn't show a GIF frame: " + ex.Message); }
        }

        private void SyncTimeline()
        {
            _timeline.In = Math.Min(_in, _out);
            _timeline.Out = Math.Max(_in, _out);
            _timeline.Playhead = _playhead;
            _timeline.InvalidateVisual();
            _timeText.Text = TimelineControl.Format(_playhead) + " / " + TimelineControl.Format(_plan.Duration);
        }

        private long FrameStep => 10_000_000L / Math.Max(1, _r.Fps);

        private void OnKey(object sender, KeyEventArgs e)
        {
            bool onButton = Keyboard.FocusedElement is ButtonBase;
            switch (e.Key)
            {
                case Key.Space when !onButton: TogglePlay(); break;
                case Key.Left when !onButton || Keyboard.FocusedElement == _timeline: Pause(); Seek(_playhead - (Keyboard.Modifiers == ModifierKeys.Shift ? 10_000_000 : FrameStep)); break;
                case Key.Right when !onButton || Keyboard.FocusedElement == _timeline: Pause(); Seek(_playhead + (Keyboard.Modifiers == ModifierKeys.Shift ? 10_000_000 : FrameStep)); break;
                case Key.Home: Pause(); Seek(0); break;
                case Key.End: Pause(); Seek(_plan.Duration); break;
                case Key.I: SetIn(_playhead); break;
                case Key.L when !(Keyboard.FocusedElement is TextBox): _loop.IsChecked = _loop.IsChecked != true; _app.Settings.ReviewLoopPlayback = _loop.IsChecked == true; _app.SaveSettingsSoon(); break;
                case Key.O: SetOut(_playhead); break;
                case Key.S when Keyboard.Modifiers == ModifierKeys.Control: if (_save.IsEnabled) Save(); break;
                case Key.Escape: Close(); break;
                default: return;
            }
            e.Handled = true;
        }

        private void SetIn(long t) { _in = t; if (_out < _in) _out = _plan.Duration; SyncTimeline(); RefreshButtons(); }
        private void SetOut(long t) { _out = t; if (_out < _in) _in = 0; SyncTimeline(); RefreshButtons(); }

        private void Edit(Action<TrimPlan> change)
        {
            var before = _plan.Clone();
            string saved = _savedSignature;
            change(_plan);
            if (_plan.OutputDuration <= 0)
            {
                SetPlan(before);
                _savedSignature = saved;
                SavedGifInPlace = true;
                if (_r.ImportedGif) ReportToLibrary(path, "GIF"); // SetPlan marks the plan as saved; keep the real saved state
                SetStatus("That would cut the whole recording, so nothing was changed.", warning: true);
            }
            _in = 0; _out = _plan.Duration;
            InvalidateGifPreview();
            Seek(_plan.NextKept(_playhead) >= _plan.Duration ? (_plan.Kept.FirstOrDefault().Start) : _plan.NextKept(_playhead));
            RefreshButtons();
            if (_plan.IsEdited) SetStatus("Edits aren't saved yet. Save writes them to this file; Save as makes a new one.", warning: false);
        }

        // ---------------- saving ----------------

        private void SetStatus(string text, bool warning)
        {
            _status.Text = text ?? "";
            _status.SetResourceReference(TextBlock.ForegroundProperty, warning ? "Nc.Warning" : "Nc.TextMuted");
        }

        /// <summary>Runs file work off the UI thread with progress; errors are shown in a themed dialog. True when it worked.</summary>
        private async Task<bool> RunBusy(string text, Action<IProgress<double>, CancellationToken> work)
        {
            if (_busy) return false;
            _busy = true;
            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            Pause();
            SetStatus(text, warning: false);
            _progress.Value = 0;
            _progress.Visibility = Visibility.Visible;
            RefreshButtons();
            var progress = new Progress<double>(v => _progress.Value = v);
            var task = Task.Run(() => work(progress, token), token);
            CurrentWork = task;
            try
            {
                await task;
                return true;
            }
            catch (OperationCanceledException) { SetStatus("Stopped.", warning: true); return false; }
            catch (Exception ex)
            {
                Log.Error(text + " failed", ex);
                SetStatus("That didn't work: " + ex.Message, warning: true);
                if (IsVisible) NcDialog.Error(this, "Couldn't finish", ex.Message, ex);
                return false;
            }
            finally
            {
                _busy = false;
                _progress.Visibility = Visibility.Collapsed;
                RefreshButtons();
            }
        }

        private async void EncodeInitialGif()
        {
            var store = _r.Store;
            if (store == null) return;
            var output = _gif.Copy();
            string path = _r.Path;
            var plan = new TrimPlan(_plan.Duration);
            if (await RunBusy("Making the GIF...", (p, ct) => RecordingExport.StoreToGif(store, path, plan, output, p, ct)))
            {
                _gifEncoded = true;
                if (!_plan.IsEdited && output.Key == _gif.Key) _savedSignature = Signature;
                ReportToLibrary(path, "GIF");
                SetStatus("Saved " + Path.GetFileName(path) + " in your captures folder.", warning: false);
                UpdateInfo();
                RefreshButtons();
            }
        }

        /// <summary>Tells the library about a new recording file so it shows up without a rescan.</summary>
        private void ReportToLibrary(string path, string mode)
        {
            try { CapturePipeline.Captured?.Invoke(path, new CaptureInfo { Time = _r.Started, Mode = mode }); }
            catch (Exception ex) { Log.Warn("Library hook failed: " + ex.Message); }
        }

        internal bool SavedGifInPlace { get; private set; }

        private async void Save() => await SaveAsync();

        private async Task<bool> SaveAsync()
        {
            if (!Dirty) return true;
            var plan = _plan.Clone();
            string path = _r.Path;
            if (IsGif)
            {
                var store = _r.Store; var output = _gif.Copy(); string saved = Signature;
                if (!await RunBusy("Saving the GIF...", (p, ct) => RecordingExport.StoreToGif(store, path, plan, output, p, ct))) return false;
                _savedSignature = saved;
                SavedGifInPlace = true;
                if (_r.ImportedGif) ReportToLibrary(path, "GIF");
            }
            else
            {
                int bitrate = RecordingSettings.Bitrate(_r.Width, _r.Height, _r.Fps, RecordingSettings.Quality(_app.Settings));
                CloseMedia();
                bool ok = await RunBusy("Saving the video...", (p, ct) => RecordingExport.TrimMp4(path, path, plan, bitrate, p, ct));
                if (ok)
                {
                    _playhead = Math.Max(0, plan.Map(_playhead));
                    SetPlan(new TrimPlan(Math.Max(1, plan.OutputDuration)));
                }
                OpenMedia();
                if (!ok) return false;
            }
            SetStatus("Saved " + Path.GetFileName(path) + ".", warning: false);
            UpdateInfo();
            RefreshButtons();
            return true;
        }

        private async void SaveAs()
        {
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Title = "Save the recording as",
                InitialDirectory = Path.GetDirectoryName(_r.Path),
                FileName = Path.GetFileNameWithoutExtension(_r.Path) + " edited",
                Filter = IsGif ? "GIF animation (*.gif)|*.gif" : "MP4 video (*.mp4)|*.mp4|GIF animation (*.gif)|*.gif",
                AddExtension = true, OverwritePrompt = true,
            };
            if (dlg.ShowDialog(this) != true) return;
            string dest = dlg.FileName;
            if (string.Equals(Path.GetFullPath(dest), Path.GetFullPath(_r.Path), StringComparison.OrdinalIgnoreCase)) { Save(); return; }
            var plan = _plan.Clone();
            var s = _app.Settings;
            bool ok;
            if (IsGif)
            {
                var store = _r.Store; var output = _gif.Copy();
                ok = await RunBusy("Saving the GIF...", (p, ct) => RecordingExport.StoreToGif(store, dest, plan, output, p, ct));
            }
            else if (dest.EndsWith(".gif", StringComparison.OrdinalIgnoreCase))
            {
                string src = _r.Path; var output = _gif.Copy();
                ok = await RunBusy("Making the GIF...", (p, ct) => RecordingExport.Mp4ToGif(src, dest, plan, output, p, ct));
            }
            else
            {
                string src = _r.Path;
                int bitrate = RecordingSettings.Bitrate(_r.Width, _r.Height, _r.Fps, RecordingSettings.Quality(s));
                ok = await RunBusy("Saving the video...", (p, ct) =>
                {
                    if (!plan.IsEdited) { File.Copy(src, dest, true); return; }
                    RecordingExport.TrimMp4(src, dest, plan, bitrate, p, ct);
                });
            }
            if (ok) SetStatus("Saved " + dest + ".", warning: false);
        }

        private async void ExportGif()
        {
            var s = _app.Settings;
            string src = _r.Path, dest = RecordingSettings.NextPath(s, "gif", _r.Started);
            var plan = _plan.Clone();
            var output = _gif.Copy();
            if (await RunBusy("Making the GIF...", (p, ct) => RecordingExport.Mp4ToGif(src, dest, plan, output, p, ct)))
            {
                ReportToLibrary(dest, "GIF");
                SetStatus("Saved " + Path.GetFileName(dest) + " next to the video.", warning: false);
            }
        }

        private async Task SaveFrame()
        {
            long t = _playhead;
            Pause();
            try
            {
                BitmapSource frame;
                if (IsGif)
                {
                    var store = _r.Store;
                    frame = BitmapSource.Create(store.Width, store.Height, 96, 96,
                        store.PreserveTransparency ? PixelFormats.Bgra32 : PixelFormats.Bgr32, null, store.Read(store.IndexAt(t)), store.Width * 4);
                }
                else
                {
                    string path = _r.Path;
                    var decoded = await Task.Run(() =>
                    {
                        using (var reader = new Mp4Reader(path, decodeVideo: true, decodeAudio: false))
                            return Tuple.Create(reader.FrameAt(t), reader.Width, reader.Height);
                    });
                    if (decoded.Item1 == null) { SetStatus("There's no frame at that point.", warning: true); return; }
                    frame = BitmapSource.Create(decoded.Item2, decoded.Item3, 96, 96, PixelFormats.Bgr32, null, decoded.Item1, decoded.Item2 * 4);
                }
                frame.Freeze();
                string png = RecordingSettings.NextPath(_app.Settings, "png", DateTime.Now);
                ImageFiles.Write(frame, png, _app.Settings.JpegQuality);
                _app.OpenEditor(new CaptureResult { Image = frame, SavedPath = png, Title = "Frame at " + TimelineControl.Format(t) });
                SetStatus("Saved " + Path.GetFileName(png) + " and opened it in the editor.", warning: false);
            }
            catch (Exception ex)
            {
                Log.Error("Save frame failed", ex);
                NcDialog.Error(this, "Couldn't save the frame", ex.Message, ex);
            }
        }

        private void CopyFile()
        {
            var list = new StringCollection { _r.Path };
            for (int i = 0; i < 8; i++)
            {
                try { Clipboard.SetFileDropList(list); SetStatus("Copied. Paste it into a chat, an email or a folder.", warning: false); return; }
                catch (System.Runtime.InteropServices.ExternalException) { Thread.Sleep(60 + i * 40); }
            }
            SetStatus("The clipboard is busy. Try again in a moment.", warning: true);
        }

        private void ShowInFolder(string path)
        {
            try { Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + path + "\"") { UseShellExecute = true }); }
            catch (Exception ex) { NcDialog.Error(this, "Couldn't open the folder", path, ex); }
        }

        private void Delete()
        {
            if (NcDialog.Ask(this, "Delete this recording?", Path.GetFileName(_r.Path) + " will be deleted for good. This can't be undone.", null, "Delete", "Keep it", true, DialogKind.Warning) != true) return;
            CloseMedia();
            try
            {
                if (File.Exists(_r.Path)) File.Delete(_r.Path);
                _deleted = true;
                Close();
            }
            catch (Exception ex)
            {
                NcDialog.Error(this, "Couldn't delete the recording", _r.Path, ex);
                OpenMedia();
            }
        }

        // ---------------- closing ----------------

        private bool _closingConfirmed;

        private async void OnClosing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            if (_closingConfirmed || _deleted) { WindowPlacementHelper.Save(this, _app.Settings, "RecordingReview"); _app.SaveSettingsSoon(); return; }
            if (_busy)
            {
                bool initial = IsGif && !_gifEncoded;
                var answer = NcDialog.Ask(this, initial ? "The GIF isn't finished yet" : "Still saving",
                    initial ? "If you close now, the GIF won't be saved." : "If you close now, this save is stopped.", null, "Close anyway", "Wait", true, DialogKind.Warning);
                if (answer != true) { e.Cancel = true; return; }
                _cts?.Cancel();
            }
            else if (Dirty && File.Exists(_r.Path))
            {
                var answer = NcDialog.Ask(this, "Save your edits?", "Your trims and cuts aren't saved in " + Path.GetFileName(_r.Path) + " yet.", null, "Save", "Don't save", false, DialogKind.Confirm);
                if (answer == null) { e.Cancel = true; return; }
                if (answer == true)
                {
                    e.Cancel = true;
                    if (await SaveAsync()) { _closingConfirmed = true; Close(); }
                    return;
                }
            }
            WindowPlacementHelper.Save(this, _app.Settings, "RecordingReview");
            _app.SaveSettingsSoon();
        }

        private void OnClosed(object sender, EventArgs e)
        {
            _tick.Stop();
            CloseMedia();
            var store = _r.Store;
            _previewClosed = true;
            _previewCancel?.Cancel();
            _encodedPreview?.Dispose();
            var work = Task.WhenAll(CurrentWork, _previewWork);
            // the frames go once nothing reads them any more
            if (store != null) work.ContinueWith(_ => store.Delete(), TaskScheduler.Default);
        }
    }
}
