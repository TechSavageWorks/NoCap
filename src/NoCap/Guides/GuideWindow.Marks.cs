using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using NoCap.Editor;

namespace NoCap.Guides
{
    internal sealed partial class GuideWindow
    {
        private GuideMarker _selectedMarker, _movingMarker;
        private GuideBox _selectedBox;
        private Vector _grabOffset;
        private DrawingGroup _hiddenDrawing;
        private readonly Rectangle _focusMark = new Rectangle { StrokeThickness = 1.5,
            StrokeDashArray = new DoubleCollection { 2, 3 }, IsHitTestVisible = false, Visibility = Visibility.Collapsed };

        private GuideMarker MarkerAt(Point p) => _currentImage == null ? null : _selected?.Markers.LastOrDefault(
            m => GuideRender.HitMarker(m, p, _currentImage.PixelWidth, _currentImage.PixelHeight));

        private GuideBox BoxAt(Point p) => _selected?.Hidden.LastOrDefault(b => b.Width > 0 && b.Height > 0 &&
            new Rect(b.X, b.Y, b.Width, b.Height).Contains(p));

        private void SelectMark(GuideMarker marker, GuideBox box)
        {
            _selectedMarker = marker;
            _selectedBox = box;
            UpdateMarkFocus();
        }

        private void UpdateMarkFocus()
        {
            Rect rect;
            if (_selectedMarker != null && _currentImage != null)
            {
                var m = _selectedMarker;
                double r = GuideRender.Radius(m, _currentImage.PixelWidth, _currentImage.PixelHeight) + 4;
                rect = m.Style?.Shape == "Arrow" ? new Rect(m.X - 4, m.Y - r * 1.6, r * 1.6 + 4, r * 1.6 + 4) :
                    new Rect(m.X - r, m.Y - r, r * 2, r * 2);
            }
            else if (_selectedBox != null) rect = new Rect(_selectedBox.X, _selectedBox.Y, _selectedBox.Width, _selectedBox.Height);
            else { _focusMark.Visibility = Visibility.Collapsed; return; }
            rect.Intersect(new Rect(0, 0, _currentImage.PixelWidth, _currentImage.PixelHeight));
            if (rect.IsEmpty) { _focusMark.Visibility = Visibility.Collapsed; return; }
            Canvas.SetLeft(_focusMark, rect.X); Canvas.SetTop(_focusMark, rect.Y);
            _focusMark.Width = rect.Width; _focusMark.Height = rect.Height;
            _focusMark.Visibility = Visibility.Visible;
        }

        internal void MoveMarker(GuideMarker marker, Point p)
        {
            if (_currentImage == null || _selected == null || !_selected.Markers.Contains(marker)) return;
            double x = Math.Round(Math.Max(0, Math.Min(_currentImage.PixelWidth - 1, p.X)), 1);
            double y = Math.Round(Math.Max(0, Math.Min(_currentImage.PixelHeight - 1, p.Y)), 1);
            if (marker.X == x && marker.Y == y) return;
            marker.X = x; marker.Y = y;
            RefreshMarks(markerMoved: true);
            Changed();
        }

        private void EditMarkerStyle()
        {
            var target = _selectedMarker;
            var style = (target == null ? Guide.MarkerDefault : target.Style) ?? new GuideMarkerStyle();
            var dialog = new OptionsDialog(this, "Marker style", "Apply",
                target == null ? "Choose the style for new markers in this guide." : "Change the selected click marker.");
            var shape = dialog.AddChoice("Shape", GuideMarkerStyle.Shapes, Array.IndexOf(GuideMarkerStyle.Shapes, style.Shape));
            var colour = dialog.AddColour("Colour", GuideRender.Opaque(style.Colour, GuideRender.Accent), _settings.EditorSavedColours, _saveSettings);
            var size = dialog.AddText("Size", style.Scale.ToString(CultureInfo.InvariantCulture), 90, "% (25 to 300)");
            var number = dialog.AddCheck("Show step number", !style.HideNumber);
            var useDefault = target == null ? null : dialog.AddCheck("Also use for new markers in this guide", false);
            int percent = style.Scale;
            dialog.Validate = () => OptionsDialog.TryInt(size, 25, 300, out percent);
            if (dialog.ShowDialog() != true) return;
            var changed = GuideJson.Clone(style);
            changed.Shape = (string)shape.SelectedItem;
            changed.Colour = ImageOps.Hex(colour.Colour);
            changed.SizePercent = percent;
            changed.HideNumber = number.IsChecked != true;
            if (target != null) target.Style = changed;
            if (target == null || useDefault.IsChecked == true) Guide.MarkerDefault = GuideJson.Clone(changed);
            RefreshMarks(); Changed();
        }

        private void EditHideFill()
        {
            var target = _selectedBox;
            string fill = target == null ? Guide.HideFill ?? GuideBox.Surrounding : target.Fill;
            var dialog = new OptionsDialog(this, "Hide fill", "Apply",
                target == null ? "Choose how new hidden areas are filled in this guide." : "Choose the fill for the selected hidden area.");
            var modes = new[] { GuideBox.Surrounding, null, GuideBox.Blur, GuideBox.Pixelate };
            int current = Array.IndexOf(modes, fill);
            if (current < 0) current = 1;
            var mode = dialog.AddChoice("Fill", new[] { "Surrounding background", "Solid colour", "Blur", "Pixelate" }, current);
            var colour = dialog.AddColour("Solid colour", GuideRender.Opaque(current == 1 ? fill : null, GuideRender.Block),
                _settings.EditorSavedColours, _saveSettings);
            colour.IsEnabled = mode.SelectedIndex == 1;
            mode.SelectionChanged += (s, e) => colour.IsEnabled = mode.SelectedIndex == 1;
            var useDefault = target == null ? null : dialog.AddCheck("Also use for new hidden areas in this guide", false);
            if (dialog.ShowDialog() != true) return;
            string value = mode.SelectedIndex == 1 ? ImageOps.Hex(colour.Colour) : modes[Math.Max(0, mode.SelectedIndex)];
            if (target != null) target.Fill = value;
            if (target == null || useDefault.IsChecked == true) Guide.HideFill = value;
            RefreshMarks(); Changed();
        }
    }
}
