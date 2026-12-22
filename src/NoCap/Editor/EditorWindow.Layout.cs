using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using NoCap.Ui;

namespace NoCap.Editor
{
    /// <summary>
    /// Resizable parts of the editor: the tool settings sidebar on the right and the recent captures strip at the
    /// bottom each have a drag handle (also moved with the arrow keys when focused). Sizes are remembered.
    /// </summary>
    internal sealed partial class EditorWindow
    {
        internal const double MinPanelWidth = 200, MaxPanelWidth = 520;
        internal const double MinRecentHeight = 44, MaxRecentHeight = 240;
        private const double SplitterSize = 5;

        private Border _panelHost;
        private ScrollViewer _recentScroller;
        private Thumb _panelSplitter, _recentSplitter;
        private int _recentDecoded;
        private readonly List<Image> _recentPictures = new List<Image>(); // the thumbnails in the strip, resized with it

        internal double PanelWidth => Clamp(_settings.EditorPanelWidth, MinPanelWidth, MaxPanelWidth, 236);
        internal double RecentHeight => Clamp(_settings.EditorRecentHeight, MinRecentHeight, MaxRecentHeight, 70);
        private double ThumbHeight => Math.Max(24, RecentHeight - 18);
        private int ThumbDecodeHeight => (int)Math.Ceiling(ThumbHeight * Math.Max(1, Dpi.Scale)) + 4;

        private static double Clamp(double v, double min, double max, double fallback) =>
            double.IsNaN(v) || v <= 0 ? fallback : Math.Max(min, Math.Min(max, v));

        private Thumb MakeSplitter(bool horizontal)
        {
            var factory = new FrameworkElementFactory(typeof(Border));
            factory.Name = "Bd";
            factory.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            var template = new ControlTemplate(typeof(Thumb)) { VisualTree = factory };
            var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(Border.BackgroundProperty, new DynamicResourceExtension("Nc.AccentSoft"), "Bd"));
            var focus = new Trigger { Property = UIElement.IsKeyboardFocusedProperty, Value = true };
            focus.Setters.Add(new Setter(Border.BackgroundProperty, new DynamicResourceExtension("Nc.Accent"), "Bd"));
            var drag = new Trigger { Property = Thumb.IsDraggingProperty, Value = true };
            drag.Setters.Add(new Setter(Border.BackgroundProperty, new DynamicResourceExtension("Nc.Accent"), "Bd"));
            template.Triggers.Add(hover); template.Triggers.Add(focus); template.Triggers.Add(drag);

            var t = new Thumb
            {
                Template = template, Focusable = true, IsTabStop = true,
                Cursor = horizontal ? Cursors.SizeNS : Cursors.SizeWE,
                ToolTip = horizontal ? "Drag to make the recent captures bigger or smaller" : "Drag to make the tool settings wider or narrower",
            };
            if (horizontal) t.Height = SplitterSize; else t.Width = SplitterSize;
            DockPanel.SetDock(t, horizontal ? Dock.Bottom : Dock.Right);
            AutomationName(t, horizontal ? "Resize recent captures" : "Resize tool settings");
            t.DragDelta += (s, e) =>
            {
                if (horizontal) SetRecentHeight(RecentHeight - e.VerticalChange, save: false);
                else SetPanelWidth(PanelWidth - e.HorizontalChange, save: false);
            };
            t.DragCompleted += (s, e) => FinishResize(horizontal);
            t.MouseDoubleClick += (s, e) => { if (horizontal) SetRecentHeight(70); else SetPanelWidth(236); e.Handled = true; };
            t.KeyDown += (s, e) =>
            {
                double step = Keyboard.Modifiers == ModifierKeys.Shift ? 48 : 12;
                if (horizontal && (e.Key == Key.Up || e.Key == Key.Down)) { SetRecentHeight(RecentHeight + (e.Key == Key.Up ? step : -step)); e.Handled = true; }
                else if (!horizontal && (e.Key == Key.Left || e.Key == Key.Right)) { SetPanelWidth(PanelWidth + (e.Key == Key.Left ? step : -step)); e.Handled = true; }
            };
            if (horizontal) t.Visibility = _settings.EditorShowRecent ? Visibility.Visible : Visibility.Collapsed;
            return t;
        }

        /// <summary>Sets the sidebar width (kept between 200 and 520 and inside the window).</summary>
        internal void SetPanelWidth(double width, bool save = true)
        {
            double room = ActualWidth > 0 ? ActualWidth - 260 : MaxPanelWidth;
            width = Math.Max(MinPanelWidth, Math.Min(Math.Min(MaxPanelWidth, Math.Max(MinPanelWidth, room)), width));
            _settings.EditorPanelWidth = Math.Round(width);
            if (_panelHost != null) _panelHost.Width = PanelWidth;
            if (save) FinishResize(horizontal: false);
        }

        /// <summary>Sets the recent strip height; the thumbnails grow and shrink with it.</summary>
        internal void SetRecentHeight(double height, bool save = true)
        {
            double room = ActualHeight > 0 ? ActualHeight - 220 : MaxRecentHeight;
            height = Math.Max(MinRecentHeight, Math.Min(Math.Min(MaxRecentHeight, Math.Max(MinRecentHeight, room)), height));
            _settings.EditorRecentHeight = Math.Round(height);
            if (_recentScroller != null) _recentScroller.Height = RecentHeight;
            foreach (var img in _recentPictures) SizeRecentPicture(img);
            if (save) FinishResize(horizontal: true);
        }

        /// <summary>Fits a recent thumbnail to the strip's height; very wide captures stop at 2.3 times the height.</summary>
        private void SizeRecentPicture(Image img)
        {
            img.Height = ThumbHeight;
            img.MaxWidth = ThumbHeight * 2.3;
        }

        private void FinishResize(bool horizontal)
        {
            _saveSettings?.Invoke();
            RefitIfFollowing();
            // bigger thumbnails than were decoded: load them again so they stay sharp
            if (horizontal && ThumbDecodeHeight > _recentDecoded + 8) RefreshRecent(force: true);
        }

        internal double PanelActualWidth => _panelHost?.ActualWidth ?? 0;
        internal double RecentActualHeight => _recentScroller?.ActualHeight ?? 0;
        internal IReadOnlyList<Image> RecentPictures => _recentPictures;
    }
}
