using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using NoCap.Editor;
using NoCap.Ui;

namespace NoCap.Recording
{
    /// <summary>
    /// The review window's loop playback and GIF quality: preset tiles (Small, Balanced, Smooth, Best) with the
    /// frame rate, size, colours, dithering and looping they set, all adjustable. The choice is remembered for the
    /// next GIF. In a GIF recording a change makes Save re-encode the file; for a video it shapes Export GIF.
    /// </summary>
    internal sealed partial class TrimWindow
    {
        private GifOutput _gif;
        private readonly ToggleButton _loop;
        private readonly WrapPanel _gifTiles = new WrapPanel();
        private ComboBox _fpsBox, _sizeBox, _colourBox;
        private CheckBox _ditherBox, _gifLoopBox;
        private readonly TextBlock _gifNote = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 4, 0, 0) };
        private bool _syncingGif;

        /// <summary>How many times playback went round (the self-test checks looping).</summary>
        internal int LoopCount { get; private set; }
        internal GifOutput GifChoice => _gif.Copy();
        internal bool LoopOn => _loop?.IsChecked == true;
        internal bool IsLoopButtonShown => _loop != null && _loop.IsVisible;

        /// <summary>The part that loops: the selection when there is one, otherwise everything that's kept.</summary>
        private bool LoopRange(out long start, out long end)
        {
            var kept = _plan.Kept;
            start = end = 0;
            if (kept.Count == 0) return false;
            long a = Math.Min(_in, _out), b = Math.Max(_in, _out);
            bool selection = b - a > 0 && !(a <= 0 && b >= _plan.Duration);
            if (selection)
            {
                start = _plan.NextKept(a);
                end = Math.Min(b, kept[kept.Count - 1].End);
                if (end - start > 10_000) return true;
            }
            start = kept[0].Start;
            end = kept[kept.Count - 1].End;
            return end - start > 10_000;
        }

        // ---------------- GIF quality ----------------

        private FrameworkElement BuildGifRow()
        {
            var card = new Border { CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Padding = new Thickness(12, 10, 12, 10), Margin = new Thickness(0, 10, 0, 0) };
            card.SetResourceReference(Border.BackgroundProperty, "Nc.Panel");
            card.SetResourceReference(Border.BorderBrushProperty, "Nc.Line");
            var stack = new StackPanel();
            var title = new TextBlock { Text = IsGif ? "GIF quality" : "GIF export", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6) };
            title.SetResourceReference(TextBlock.ForegroundProperty, "Nc.Text");
            stack.Children.Add(title);
            stack.Children.Add(_gifTiles);

            var row = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
            _fpsBox = Choice(row, "Frame rate", new[] { 5, 8, 10, 12, 15, 20, 25, 30 }.Select(v => (v, v + " fps")));
            _sizeBox = Choice(row, "Size", RecordingSettings.GifWidthChoices.Select(v => (v, v > 0 ? "Up to " + v + " px" : "Full size")));
            _colourBox = Choice(row, "Colours", RecordingSettings.GifColourChoices.Select(v => (v, v + (v == 256 ? " (most)" : v <= 64 ? " (smallest)" : ""))));
            _ditherBox = new CheckBox { Content = "Smooth colour edges", ToolTip = "Dithering: softer gradients, a slightly bigger file", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0) };
            _gifLoopBox = new CheckBox { Content = "Repeat forever", ToolTip = "Off: the GIF plays once and stops on its last frame", VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(_gifLoopBox, "GIF repeats forever");
            _ditherBox.Click += (s, e) => GifChanged(o => o.Dither = _ditherBox.IsChecked == true);
            _gifLoopBox.Click += (s, e) => SetGifLoop(_gifLoopBox.IsChecked == true);
            _fpsBox.SelectionChanged += (s, e) => { if (_fpsBox.SelectedItem is ComboBoxItem i) GifChanged(o => o.Fps = (int)i.Tag); };
            _sizeBox.SelectionChanged += (s, e) => { if (_sizeBox.SelectedItem is ComboBoxItem i) GifChanged(o => o.MaxWidth = (int)i.Tag); };
            _colourBox.SelectionChanged += (s, e) => { if (_colourBox.SelectedItem is ComboBoxItem i) GifChanged(o => o.Colours = (int)i.Tag); };
            row.Children.Add(_ditherBox);
            row.Children.Add(_gifLoopBox);
            stack.Children.Add(row);
            _gifNote.SetResourceReference(TextBlock.ForegroundProperty, "Nc.TextMuted");
            stack.Children.Add(_gifNote);
            if (IsGif)
            {
                _gifPreviewStatus.SetResourceReference(TextBlock.ForegroundProperty, "Nc.TextMuted");
                stack.Children.Add(_gifPreviewStatus);
            }
            card.Child = stack;
            SyncGifControls();
            return card;
        }

        private static ComboBox Choice(Panel row, string label, IEnumerable<(int Value, string Text)> items)
        {
            var t = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
            t.SetResourceReference(TextBlock.ForegroundProperty, "Nc.TextMuted");
            var box = new ComboBox { MinWidth = 110, Margin = new Thickness(0, 0, 14, 4), VerticalAlignment = VerticalAlignment.Center };
            foreach (var (v, text) in items) box.Items.Add(new ComboBoxItem { Content = text, Tag = v });
            AutomationProperties.SetName(box, "GIF " + label.ToLowerInvariant());
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            sp.Children.Add(t); sp.Children.Add(box);
            row.Children.Add(sp);
            return box;
        }

        private UIElement GifTile(GifPreset p, bool inUse)
        {
            var stack = new StackPanel();
            var name = new TextBlock { Text = p.Name, FontWeight = FontWeights.SemiBold, FontSize = 13 };
            name.SetResourceReference(TextBlock.ForegroundProperty, inUse ? "Nc.AccentText" : "Nc.Text");
            var bars = QualityBars(p.Output);
            var top = new DockPanel();
            DockPanel.SetDock(bars, Dock.Right);
            top.Children.Add(bars); top.Children.Add(name);
            var summary = new TextBlock { Text = p.Summary, FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis };
            summary.SetResourceReference(TextBlock.ForegroundProperty, "Nc.Text");
            var detail = new TextBlock { Text = p.Describe(), FontSize = 11, TextWrapping = TextWrapping.Wrap };
            detail.SetResourceReference(TextBlock.ForegroundProperty, "Nc.TextMuted");
            stack.Children.Add(top); stack.Children.Add(summary); stack.Children.Add(detail);
            var card = new Border { CornerRadius = new CornerRadius(6), Padding = new Thickness(8, 6, 8, 6), BorderThickness = new Thickness(inUse ? 2 : 1), Child = stack, Width = 168 };
            card.SetResourceReference(Border.BorderBrushProperty, inUse ? "Nc.Accent" : "Nc.Line");
            card.SetResourceReference(Border.BackgroundProperty, inUse ? "Nc.AccentSoft" : "Nc.Ground");
            var b = new Button { Content = card, Padding = new Thickness(0), Margin = new Thickness(0, 0, 8, 6), Template = PopupMenu.FlatTemplate(), Tag = p.Name, ToolTip = p.Name + ": " + p.Describe() };
            AutomationProperties.SetName(b, "GIF preset " + p.Name + (inUse ? ", in use" : ""));
            b.Click += (s, e) => GifChanged(o => { var keepLoop = o.Loop; o.Fps = p.Output.Fps; o.MaxWidth = p.Output.MaxWidth; o.Colours = p.Output.Colours; o.Dither = p.Output.Dither; o.Loop = keepLoop; });
            return b;
        }

        /// <summary>Three small meters (motion, size, colour) so the presets can be told apart at a glance.</summary>
        private static FrameworkElement QualityBars(GifOutput o)
        {
            double motion = Math.Min(1, o.Fps / 30.0), size = o.MaxWidth <= 0 ? 1 : Math.Min(1, o.MaxWidth / 1280.0), colour = o.Colours / 256.0;
            var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, ToolTip = "Motion, size and colour" };
            foreach (var v in new[] { motion, size, colour })
            {
                var track = new Grid { Width = 6, Height = 16, Margin = new Thickness(2, 0, 0, 0) };
                var back = new Border { CornerRadius = new CornerRadius(2) };
                back.SetResourceReference(Border.BackgroundProperty, "Nc.Line");
                var fill = new Border { CornerRadius = new CornerRadius(2), Height = Math.Max(3, 16 * v), VerticalAlignment = VerticalAlignment.Bottom };
                fill.SetResourceReference(Border.BackgroundProperty, "Nc.Accent");
                track.Children.Add(back); track.Children.Add(fill);
                sp.Children.Add(track);
            }
            return sp;
        }

        private void GifChanged(Action<GifOutput> change)
        {
            if (_syncingGif) return;
            change(_gif);
            RecordingSettings.Store(_app.Settings, _gif);
            _app.SaveSettingsSoon();
            SyncGifControls();
            if (IsGif) { InvalidateGifPreview(); RequestGifPreview(); }
            RefreshButtons();
            if (IsGif && _gifEncoded && Dirty) SetStatus("Save writes the GIF again with these settings.", warning: false);
        }

        /// <summary>Shows the current choice in the tiles and boxes.</summary>
        private void SyncGifControls()
        {
            if (_fpsBox == null) return;
            _syncingGif = true;
            try
            {
                var match = GifPreset.Matching(_gif);
                _gifTiles.Children.Clear();
                foreach (var p in GifPreset.All) _gifTiles.Children.Add(GifTile(p, p == match));
                Select(_fpsBox, _gif.Fps);
                Select(_sizeBox, _gif.MaxWidth);
                Select(_colourBox, _gif.Colours);
                _ditherBox.IsChecked = _gif.Dither;
                _gifLoopBox.IsChecked = _gif.Loop;
                var notes = new List<string>();
                if (match == null) notes.Add("Custom settings.");
                int recorded = IsGif ? (_r.Store?.Fps ?? _r.Fps) : 0;
                if (recorded > 0 && _gif.Fps > recorded)
                    notes.Add("This GIF was recorded at " + recorded + " fps, so it keeps that rate; your next GIF recording uses " + _gif.Fps + " fps.");
                if (IsGif && _r.Store != null && _gif.MaxWidth > 0 && _gif.MaxWidth >= _r.Store.Width)
                    notes.Add("It's " + _r.Store.Width + " px wide already, so it stays that size.");
                if (!IsGif) notes.Add("Used by Export GIF and by Save as when you pick GIF.");
                _gifNote.Text = string.Join(" ", notes);
                _gifNote.Visibility = notes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            finally { _syncingGif = false; }
        }

        private static void Select(ComboBox box, int value)
        {
            var item = box.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (int)i.Tag == value);
            if (item == null)
            {
                item = new ComboBoxItem { Content = value + "", Tag = value };
                box.Items.Add(item);
            }
            box.SelectedItem = item;
        }

        private void RefreshGifControls(bool idle)
        {
            if (_fpsBox == null) return;
            foreach (var c in new Control[] { _fpsBox, _sizeBox, _colourBox, _ditherBox, _gifLoopBox }) c.IsEnabled = idle;
            _gifTiles.IsEnabled = idle;
        }

        // ---------------- self-test hooks ----------------

        internal void ChooseGifPreset(string name)
        {
            var b = _gifTiles.Children.OfType<Button>().FirstOrDefault(x => (string)x.Tag == name);
            b?.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        }

        internal void SetGifLoop(bool on) { _gifLoopBox.IsChecked = on; GifChanged(o => { o.Loop = on; o.SourceLoopCount = null; }); }
        internal string GifPresetInUse => GifPreset.Matching(_gif)?.Name;
        internal bool SaveEnabled => _save.IsEnabled;
        internal System.Threading.Tasks.Task<bool> SaveForTest() => SaveAsync();
        internal void StartPlayback() => Play();
        internal void StopPlayback() => Pause();
        internal void SetSelection(long a, long b) { _in = a; _out = b; SyncTimeline(); RefreshButtons(); }
        internal long Playhead => _playhead;
        internal bool Playing => _playing;
    }
}
