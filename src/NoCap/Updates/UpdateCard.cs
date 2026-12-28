using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using NoCap.Themes;
using NoCap.Ui;

namespace NoCap.Updates
{
    internal enum CardMode { Notice, Settings }

    /// <summary>
    /// The one update design. The bottom-right notice, the Settings "App updates" card and the install dialog
    /// all draw their parts with these functions, from the theme's colours.
    /// </summary>
    internal static class UpdateDesign
    {
        public static bool ReducedMotion => !SystemParameters.ClientAreaAnimation;

        public static string TitleFor(UpdateState s)
        {
            switch (s.Kind)
            {
                case UpdateKind.Checking: return "Checking for updates";
                case UpdateKind.UpToDate: return "You are up to date";
                case UpdateKind.Available: return "Update available";
                case UpdateKind.Downloading: return "Downloading update";
                case UpdateKind.Verifying: return "Verifying update";
                case UpdateKind.Ready: return "Ready to install";
                case UpdateKind.Installing: return "Installing update";
                case UpdateKind.Error: return "Update needs attention";
                default: return "App updates";
            }
        }

        public static string SentenceFor(UpdateState s, bool autoCheck)
        {
            switch (s.Kind)
            {
                case UpdateKind.Checking: return "Looking for a newer NoCap on GitHub.";
                case UpdateKind.UpToDate: return "NoCap " + s.Installed + " is the latest version.";
                case UpdateKind.Available: return "Download it now. Nothing changes until you choose to install.";
                case UpdateKind.Downloading: return "NoCap keeps working while the update downloads.";
                case UpdateKind.Verifying: return "Checking the download's digest and signature.";
                case UpdateKind.Ready: return "Review the update, then NoCap restarts to finish.";
                case UpdateKind.Installing: return "NoCap will close and reopen on the new version.";
                case UpdateKind.Error: return s.Message ?? "Something went wrong with the update.";
                default: return autoCheck ? "NoCap checks for updates shortly after it starts." : "Automatic checks are off. Use Check for updates.";
            }
        }

        private static bool Spins(UpdateKind k) => k == UpdateKind.Checking || k == UpdateKind.Verifying || k == UpdateKind.Installing || k == UpdateKind.Downloading;

        public static FrameworkElement Header(UpdateState s, bool autoCheck)
        {
            bool good = s.Kind == UpdateKind.Ready || s.Kind == UpdateKind.UpToDate;
            bool bad = s.Kind == UpdateKind.Error;
            string glyph = bad ? null
                         : good ? Icons.Check
                         : s.Kind == UpdateKind.Available || s.Kind == UpdateKind.Downloading ? Icons.Download
                         : Icons.Refresh;

            var glyphHost = new ContentControl { Focusable = false, IsTabStop = false, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            glyphHost.SetResourceReference(Control.ForegroundProperty, bad ? "Nc.Danger" : good ? "Nc.Success" : "Nc.AccentText");
            if (glyph != null) glyphHost.Content = Icons.Make(glyph, 20);
            else glyphHost.Content = new TextBlock { Text = "!", FontSize = 20, FontWeight = FontWeights.Bold, Foreground = null };
            if (glyph == null) ((TextBlock)glyphHost.Content).SetResourceReference(TextBlock.ForegroundProperty, "Nc.Danger");

            if (Spins(s.Kind) && glyph == Icons.Refresh && !ReducedMotion)
            {
                var rotate = new RotateTransform();
                glyphHost.RenderTransformOrigin = new Point(0.5, 0.5);
                glyphHost.RenderTransform = rotate;
                rotate.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, 360, TimeSpan.FromSeconds(1.8)) { RepeatBehavior = RepeatBehavior.Forever });
            }

            var tile = new Border { Width = 40, Height = 40, CornerRadius = new CornerRadius(10), Margin = new Thickness(0, 0, 12, 0), Child = glyphHost, VerticalAlignment = VerticalAlignment.Top };
            tile.SetResourceReference(Border.BackgroundProperty, bad ? "Nc.DangerSoft" : good ? "Nc.SuccessSoft" : "Nc.AccentSoft");

            var kicker = new TextBlock { Text = "NOCAP", FontSize = 11, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 1) };
            kicker.SetResourceReference(TextBlock.ForegroundProperty, "Nc.TextMuted");
            var title = new TextBlock { Text = TitleFor(s), FontSize = 16, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
            title.SetResourceReference(TextBlock.ForegroundProperty, "Nc.Text");
            AutomationProperties.SetLiveSetting(title, AutomationLiveSetting.Polite);
            var sentence = new TextBlock { Text = SentenceFor(s, autoCheck), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
            sentence.SetResourceReference(TextBlock.ForegroundProperty, bad ? "Nc.Danger" : "Nc.TextMuted");
            if (bad) AutomationProperties.SetLiveSetting(sentence, AutomationLiveSetting.Assertive);

            var text = new StackPanel();
            text.Children.Add(kicker); text.Children.Add(title); text.Children.Add(sentence);
            var dock = new DockPanel();
            dock.Children.Add(tile);
            dock.Children.Add(text);
            return dock;
        }

        public static Border Tag(string text, bool fresh = false, bool muted = false)
        {
            var t = new TextBlock { Text = text, FontSize = 12 };
            Typography.SetNumeralAlignment(t, FontNumeralAlignment.Tabular);
            t.SetResourceReference(TextBlock.ForegroundProperty, muted ? "Nc.TextMuted" : fresh ? "Nc.AccentText" : "Nc.Text");
            var b = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5), Padding = new Thickness(6, 1, 6, 2), Child = t, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
            b.SetResourceReference(Border.BorderBrushProperty, "Nc.Line");
            if (fresh) b.SetResourceReference(Border.BackgroundProperty, "Nc.AccentSoft");
            return b;
        }

        /// <summary>[1.4.0] → [1.5.0] or "Installed 1.4.0", plus a muted size tag when known.</summary>
        public static FrameworkElement VersionTags(UpdateState s)
        {
            var row = new WrapPanel { Margin = new Thickness(52, 10, 0, 0) };
            if (s.Latest != null && s.HasNewer)
            {
                row.Children.Add(Tag(s.Installed));
                var arrow = new TextBlock { Text = "→", Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
                arrow.SetResourceReference(TextBlock.ForegroundProperty, "Nc.TextMuted");
                row.Children.Add(arrow);
                row.Children.Add(Tag(s.Latest, fresh: true));
                if (s.SizeBytes > 0) row.Children.Add(Tag(FormatBytes(s.SizeBytes), muted: true));
            }
            else row.Children.Add(Tag("Installed " + s.Installed));
            return row;
        }

        public static string FormatBytes(long bytes)
        {
            if (bytes < 1024) return bytes + " B";
            if (bytes < 1024 * 1024) return (bytes / 1024.0).ToString("0") + " KB";
            return (bytes / 1024.0 / 1024.0).ToString("0.0") + " MB";
        }

        // ---------- What's new ----------

        private static readonly Dictionary<string, bool> Expanded = new Dictionary<string, bool>();

        /// <summary>Release notes as safe Markdown: bullets, **bold**, `code` and small headings only. Everything else is plain text.</summary>
        public static List<(bool Heading, bool Bullet, string Text)> ParseNotes(string markdown)
        {
            var result = new List<(bool, bool, string)>();
            foreach (var raw in (markdown ?? "").Replace("\r", "").Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("<!--")) continue;
                if (line.StartsWith("**Full Changelog**", StringComparison.OrdinalIgnoreCase)) continue;
                line = Regex.Replace(line, @"\s+by @[\w\-\[\]]+ in https?://\S+$", "");
                line = Regex.Replace(line, @"\s+in https://github\.com/\S+/pull/\d+$", "");
                if (line.StartsWith("#")) { result.Add((true, false, line.TrimStart('#').Trim())); continue; }
                if (line.StartsWith("- ") || line.StartsWith("* ")) { result.Add((false, true, line.Substring(2).Trim())); continue; }
                result.Add((false, false, line));
            }
            return result;
        }

        /// <summary>Adds **bold** and `code` runs; any other markup (HTML included) stays literal text.</summary>
        public static void AddInlines(InlineCollection inlines, string text)
        {
            foreach (Match m in Regex.Matches(text, @"\*\*(.+?)\*\*|`([^`]+)`|[^*`]+|[*`]"))
            {
                if (m.Groups[1].Success) inlines.Add(new Bold(new Run(m.Groups[1].Value)));
                else if (m.Groups[2].Success)
                {
                    var r = new Run(m.Groups[2].Value) { FontFamily = (FontFamily)Application.Current.Resources["CodeFont"] };
                    r.SetResourceReference(TextElement.BackgroundProperty, "Nc.Hover");
                    inlines.Add(r);
                }
                else inlines.Add(new Run(m.Value));
            }
        }

        private static FrameworkElement NoteLine((bool Heading, bool Bullet, string Text) item)
        {
            var tb = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, item.Heading ? 6 : 2, 0, 2) };
            tb.SetResourceReference(TextBlock.ForegroundProperty, item.Heading ? "Nc.TextMuted" : "Nc.Text");
            if (item.Heading) { tb.Text = item.Text.ToUpperInvariant(); tb.FontSize = 11; tb.FontWeight = FontWeights.SemiBold; return tb; }
            AddInlines(tb.Inlines, item.Text);
            if (!item.Bullet) return tb;
            var dock = new DockPanel();
            var dot = new TextBlock { Text = "•", Margin = new Thickness(0, 2, 8, 0) };
            dot.SetResourceReference(TextBlock.ForegroundProperty, "Nc.AccentText");
            dock.Children.Add(dot);
            dock.Children.Add(tb);
            return dock;
        }

        /// <summary>The What's new card. maxBullets limits the visible part; the rest goes in an "All release notes" expander.</summary>
        public static FrameworkElement WhatsNew(UpdateState s, int maxBullets, string expanderKey, bool fill = false)
        {
            var items = ParseNotes(s.Notes);
            if (items.Count == 0) items.Add((false, true, "Fixes and improvements."));

            var body = new StackPanel();
            var header = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            var tag = Tag(s.Latest ?? s.Installed, fresh: true); tag.Margin = new Thickness(0);
            DockPanel.SetDock(tag, Dock.Right);
            header.Children.Add(tag);
            var h = new TextBlock { Text = "What's new", FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            h.SetResourceReference(TextBlock.ForegroundProperty, "Nc.Text");
            header.Children.Add(h);
            body.Children.Add(header);

            int shownBullets = 0, index = 0;
            for (; index < items.Count; index++)
            {
                if (maxBullets > 0 && items[index].Bullet && shownBullets >= maxBullets) break;
                if (maxBullets > 0 && items[index].Heading) continue; // headings only in the full notes
                body.Children.Add(NoteLine(items[index]));
                if (items[index].Bullet) shownBullets++;
            }
            var rest = items.Skip(index).ToList();
            if (maxBullets > 0 && rest.Any(i => !i.Heading))
            {
                var more = new StackPanel();
                foreach (var it in items) more.Children.Add(NoteLine(it));
                var exp = new Expander { Header = "All release notes", Content = more, Margin = new Thickness(0, 6, 0, 0), IsExpanded = Expanded.TryGetValue(expanderKey ?? "", out bool open) && open };
                exp.SetResourceReference(Control.ForegroundProperty, "Nc.AccentText");
                exp.Expanded += (o, e) => Expanded[expanderKey ?? ""] = true;
                exp.Collapsed += (o, e) => Expanded[expanderKey ?? ""] = false;
                // the full list replaces the short one while open
                exp.Expanded += (o, e) => { for (int i = 1; i < body.Children.Count - 1; i++) body.Children[i].Visibility = Visibility.Collapsed; };
                exp.Collapsed += (o, e) => { for (int i = 1; i < body.Children.Count - 1; i++) body.Children[i].Visibility = Visibility.Visible; };
                body.Children.Add(exp);
                if (exp.IsExpanded) for (int i = 1; i < body.Children.Count - 1; i++) body.Children[i].Visibility = Visibility.Collapsed;
            }

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3) });
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            var bar = new Border { CornerRadius = new CornerRadius(8, 0, 0, 8) };
            bar.SetResourceReference(Border.BackgroundProperty, "Nc.Accent");
            grid.Children.Add(bar);
            FrameworkElement content = body;
            if (fill) content = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
            var panel = new Border { CornerRadius = new CornerRadius(0, 8, 8, 0), BorderThickness = new Thickness(0, 1, 1, 1), Padding = new Thickness(12, 10, 12, 10), Child = content };
            panel.SetResourceReference(Border.BackgroundProperty, "Nc.Raised");
            panel.SetResourceReference(Border.BorderBrushProperty, "Nc.Line");
            Grid.SetColumn(panel, 1);
            grid.Children.Add(panel);
            return grid;
        }

        // ---------- download bar ----------

        public sealed class ProgressParts
        {
            public FrameworkElement Root;
            public TextBlock Label, Percent;
            public ProgressBar Bar;
            public ColumnDefinition Done, Left;
            public TextBlock Note;
        }

        public static ProgressParts Progress(UpdateState s)
        {
            var p = new ProgressParts();
            var root = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
            var labels = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
            p.Percent = new TextBlock { FontWeight = FontWeights.SemiBold };
            Typography.SetNumeralAlignment(p.Percent, FontNumeralAlignment.Tabular);
            p.Percent.SetResourceReference(TextBlock.ForegroundProperty, "Nc.Text");
            DockPanel.SetDock(p.Percent, Dock.Right);
            labels.Children.Add(p.Percent);
            p.Label = new TextBlock();
            Typography.SetNumeralAlignment(p.Label, FontNumeralAlignment.Tabular);
            p.Label.SetResourceReference(TextBlock.ForegroundProperty, "Nc.TextMuted");
            labels.Children.Add(p.Label);
            root.Children.Add(labels);

            var track = new Grid { Height = 9 };
            p.Bar = new ProgressBar { Minimum = 0, Maximum = 100 };
            AutomationProperties.SetName(p.Bar, "Update download progress");
            track.Children.Add(p.Bar);
            // slow diagonal stripes over the filled part
            var stripesHost = new Grid { IsHitTestVisible = false, ClipToBounds = true };
            p.Done = new ColumnDefinition { Width = new GridLength(0, GridUnitType.Star) };
            p.Left = new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) };
            stripesHost.ColumnDefinitions.Add(p.Done); stripesHost.ColumnDefinitions.Add(p.Left);
            if (!ReducedMotion)
            {
                var stripeBrush = new LinearGradientBrush { MappingMode = BrushMappingMode.Absolute, SpreadMethod = GradientSpreadMethod.Repeat, StartPoint = new Point(0, 0), EndPoint = new Point(8, 8) };
                stripeBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0, 255, 255, 255), 0));
                stripeBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0, 255, 255, 255), 0.5));
                stripeBrush.GradientStops.Add(new GradientStop(Color.FromArgb(46, 255, 255, 255), 0.5));
                stripeBrush.GradientStops.Add(new GradientStop(Color.FromArgb(46, 255, 255, 255), 1));
                var move = new TranslateTransform();
                stripeBrush.Transform = move;
                move.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, 16, TimeSpan.FromSeconds(1.6)) { RepeatBehavior = RepeatBehavior.Forever });
                var stripes = new Border { Background = stripeBrush, CornerRadius = new CornerRadius(4.5) };
                stripesHost.Children.Add(stripes);
            }
            track.Children.Add(stripesHost);
            root.Children.Add(track);

            p.Note = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
            root.Children.Add(p.Note);
            p.Root = root;
            UpdateProgress(p, s);
            return p;
        }

        public static void UpdateProgress(ProgressParts p, UpdateState s)
        {
            long total = Math.Max(1, s.SizeBytes);
            double pct = Math.Max(0, Math.Min(100, s.DownloadedBytes * 100.0 / total));
            bool verifying = s.Kind == UpdateKind.Verifying || s.Kind == UpdateKind.Ready || pct >= 100;
            p.Label.Text = verifying ? "Verifying download" : FormatBytes(s.DownloadedBytes) + " of " + FormatBytes(s.SizeBytes);
            p.Percent.Text = ((int)pct) + "%";
            p.Bar.Value = pct;
            p.Done.Width = new GridLength(pct, GridUnitType.Star);
            p.Left.Width = new GridLength(100 - pct, GridUnitType.Star);
            if (verifying) p.Bar.SetResourceReference(Control.ForegroundProperty, "Nc.Success");
            else p.Bar.Foreground = AccentGradient();
            p.Note.Inlines.Clear();
            var check = new Run("✓ ");
            check.SetResourceReference(TextElement.ForegroundProperty, "Nc.Success");
            p.Note.Inlines.Add(check);
            var text = new Run("Checked against the release's SHA-256 digest before it can be installed.");
            text.SetResourceReference(TextElement.ForegroundProperty, "Nc.TextMuted");
            p.Note.Inlines.Add(text);
        }

        private static Brush AccentGradient()
        {
            var accent = (Color)Application.Current.Resources["Nc.Accent.Color"];
            var soft = (Color)Application.Current.Resources["Nc.AccentText.Color"];
            var b = new LinearGradientBrush(accent, soft, 0);
            b.Freeze();
            return b;
        }

        /// <summary>A green check with a short assurance, used in the install dialog.</summary>
        public static FrameworkElement Assurance(string text)
        {
            var dock = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };
            var tick = new ContentControl { Content = Icons.Make(Icons.Check, 14), Focusable = false, IsTabStop = false, Margin = new Thickness(0, 2, 8, 0), VerticalAlignment = VerticalAlignment.Top };
            tick.SetResourceReference(Control.ForegroundProperty, "Nc.Success");
            dock.Children.Add(tick);
            var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
            t.SetResourceReference(TextBlock.ForegroundProperty, "Nc.Text");
            dock.Children.Add(t);
            return dock;
        }

        public static Button IconButton(string glyph, string text, string styleKey, string tag)
        {
            var b = new Button { Content = Icons.WithText(glyph, text), Tag = tag, Margin = new Thickness(0, 0, 8, 0) };
            if (styleKey != null) b.Style = (Style)Application.Current.Resources[styleKey];
            return b;
        }

        public static Button QuietButton(string text, string tag)
        {
            var b = new Button { Content = text, Tag = tag, Margin = new Thickness(0, 0, 8, 0), Style = (Style)Application.Current.Resources["Nc.Link"] };
            return b;
        }

        public static void OpenReleases(string url)
        {
            try { Process.Start(new ProcessStartInfo(url ?? UpdateService.ReleasesPage) { UseShellExecute = true }); }
            catch (Exception ex) { Log.Warn("Couldn't open the releases page: " + ex.Message); }
        }

        /// <summary>Remembers which tagged button had keyboard focus so a re-render can put it back.</summary>
        public static string FocusedTag(DependencyObject root)
        {
            if (Keyboard.FocusedElement is FrameworkElement fe && fe.Tag is string tag && IsInside(fe, root)) return tag;
            return null;
        }

        public static void RestoreFocus(DependencyObject root, string tag)
        {
            if (tag == null) return;
            var target = FindTagged(root, tag);
            if (target != null && target.IsEnabled) target.Focus();
        }

        private static bool IsInside(DependencyObject child, DependencyObject root)
        {
            for (var d = child; d != null; d = VisualTreeHelper.GetParent(d) ?? LogicalTreeHelper.GetParent(d)) if (d == root) return true;
            return false;
        }

        private static FrameworkElement FindTagged(DependencyObject root, string tag)
        {
            if (root is FrameworkElement fe && fe.Tag as string == tag) return fe;
            foreach (object child in LogicalTreeHelper.GetChildren(root))
                if (child is DependencyObject d) { var f = FindTagged(d, tag); if (f != null) return f; }
            return null;
        }
    }

    /// <summary>The live update card used by the notice (compact) and the Settings "App updates" section.</summary>
    internal sealed class UpdateCardView : ContentControl
    {
        private readonly NoCapApp _app;
        private readonly CardMode _mode;
        private UpdateKind? _lastKind;
        private UpdateDesign.ProgressParts _progress;
        private string _lastLatest;
        private bool _lastPostponed;

        public event Action CloseRequested;

        public UpdateCardView(NoCapApp app, CardMode mode)
        {
            _app = app; _mode = mode;
            Focusable = false; IsTabStop = false;
            Refresh();
        }

        public void Refresh()
        {
            var s = _app.Updates?.State ?? new UpdateState { Kind = UpdateKind.Idle };
            bool postponed = _app.Updates?.IsPostponed(s.Latest) == true;
            // cheap path while the download runs: just move the bar
            if (_progress != null && _lastKind == s.Kind && s.Kind == UpdateKind.Downloading)
            {
                UpdateDesign.UpdateProgress(_progress, s);
                return;
            }
            if (_lastKind == s.Kind && _lastLatest == s.Latest && _lastPostponed == postponed && s.Kind != UpdateKind.Error && s.Kind != UpdateKind.UpToDate) return;
            string focused = UpdateDesign.FocusedTag(this);
            _lastKind = s.Kind; _lastLatest = s.Latest; _lastPostponed = postponed;
            Content = Build(s, postponed);
            Dispatcher.BeginInvoke(new Action(() => UpdateDesign.RestoreFocus(this, focused)), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        private FrameworkElement Build(UpdateState s, bool postponed)
        {
            var root = new StackPanel();
            root.Children.Add(UpdateDesign.Header(s, _app.Settings.AutoCheckUpdates));
            if (s.Kind != UpdateKind.Idle && s.Kind != UpdateKind.Checking) root.Children.Add(UpdateDesign.VersionTags(s));

            if (_mode == CardMode.Notice && s.HasNewer && s.Kind == UpdateKind.Available)
            {
                var first = UpdateDesign.ParseNotes(s.Notes).FirstOrDefault(n => n.Bullet || !n.Heading);
                if (first.Text != null)
                {
                    var summary = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(52, 8, 0, 0) };
                    summary.SetResourceReference(TextBlock.ForegroundProperty, "Nc.TextMuted");
                    UpdateDesign.AddInlines(summary.Inlines, first.Text);
                    summary.ToolTip = first.Text;
                    root.Children.Add(summary);
                }
            }

            _progress = null;
            if (s.Kind == UpdateKind.Downloading || s.Kind == UpdateKind.Verifying)
            {
                _progress = UpdateDesign.Progress(s);
                root.Children.Add(_progress.Root);
            }

            if (_mode == CardMode.Settings && s.HasNewer)
            {
                var notes = UpdateDesign.WhatsNew(s, 4, "settings");
                notes.Margin = new Thickness(0, 14, 0, 0);
                root.Children.Add(notes);
            }

            var actions = new WrapPanel { Margin = new Thickness(_mode == CardMode.Notice ? 52 : 0, 14, 0, 0) };
            Button primary = null;
            switch (s.Kind)
            {
                case UpdateKind.Available:
                    primary = UpdateDesign.IconButton(Icons.Download, "Download update", "Nc.Primary", "upd:primary");
                    primary.Click += (o, e) => _app.Updates.Download();
                    break;
                case UpdateKind.Downloading:
                case UpdateKind.Verifying:
                    primary = UpdateDesign.IconButton(Icons.Download, s.Kind == UpdateKind.Verifying ? "Verifying..." : "Downloading...", "Nc.Primary", "upd:primary");
                    primary.IsEnabled = false;
                    break;
                case UpdateKind.Ready:
                    primary = UpdateDesign.IconButton(Icons.Refresh, "Review and restart", "Nc.Primary", "upd:primary");
                    primary.Click += (o, e) => _app.ReviewAndInstall(Window.GetWindow(this));
                    break;
                case UpdateKind.Error:
                    if (s.FailedPhase == UpdatePhase.Check)
                    {
                        primary = UpdateDesign.IconButton(Icons.Refresh, "Check again", "Nc.Primary", "upd:primary");
                        primary.Click += (o, e) => _app.Updates.CheckNow(manual: true);
                    }
                    else
                    {
                        primary = UpdateDesign.IconButton(Icons.Download, "Retry download", "Nc.Primary", "upd:primary");
                        primary.Click += (o, e) => _app.Updates.Download();
                    }
                    break;
            }
            if (primary != null) actions.Children.Add(primary);

            if (_mode == CardMode.Notice)
            {
                var details = UpdateDesign.QuietButton("Details", "upd:details");
                details.Click += (o, e) => _app.ShowSettings("updates");
                actions.Children.Add(details);
                if (s.Kind == UpdateKind.Available || s.Kind == UpdateKind.Ready || s.Kind == UpdateKind.Error)
                {
                    var later = UpdateDesign.QuietButton("Later", "upd:later");
                    later.ToolTip = "Hide this version's notice. A newer version will show again.";
                    later.Click += (o, e) => { if (s.Latest != null) _app.Updates.Postpone(s.Latest); CloseRequested?.Invoke(); };
                    actions.Children.Add(later);
                }
            }
            else
            {
                if ((s.Kind == UpdateKind.Available || s.Kind == UpdateKind.Ready) && !postponed)
                {
                    var notNow = UpdateDesign.QuietButton("Not now", "upd:later");
                    notNow.ToolTip = "Stop the pop-up notice for this version. You can still install it here.";
                    notNow.Click += (o, e) => _app.Updates.Postpone(s.Latest);
                    actions.Children.Add(notNow);
                }
                var history = UpdateDesign.QuietButton("Release history", "upd:history");
                history.Click += (o, e) => UpdateDesign.OpenReleases(UpdateService.ReleasesPage);
                actions.Children.Add(history);
            }
            if (actions.Children.Count > 0) root.Children.Add(actions);
            return root;
        }
    }
}
