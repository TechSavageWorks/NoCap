using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace NoCap.Editor
{
    /// <summary>
    /// Panning a zoomed image: hold Space and drag (the pointer turns into a hand), or drag with the middle mouse
    /// button. Works with any tool, and never draws or moves anything on the image.
    /// </summary>
    internal partial class EditorWindow
    {
        private bool _spaceHeld;
        private bool _panning;
        private Point _panStart;
        private double _panStartX, _panStartY;
        private MouseButton _panButton;

        /// <summary>True while Space is held for panning (for tests).</summary>
        internal bool SpacePanReady => _spaceHeld;
        internal bool IsPanning => _panning;
        internal Vector ScrollRoom => new Vector(_scroller.ScrollableWidth, _scroller.ScrollableHeight);
        internal Vector ScrollOffset => new Vector(_scroller.HorizontalOffset, _scroller.VerticalOffset);

        private void InitPan()
        {
            PreviewKeyDown += (s, e) =>
            {
                if (e.Key != Key.Space || TypingSomewhere() || RecentLibraryButton.IsKeyboardFocused ||
                    RecentDeleteButtons.Contains(Keyboard.FocusedElement as Button)) return;
                e.Handled = true;   // Space never presses a focused button or types while it pans
                if (_spaceHeld) return;
                _spaceHeld = true;
                ShowPanCursor();
            };
            PreviewKeyUp += (s, e) =>
            {
                if (e.Key != Key.Space || !_spaceHeld) return;
                e.Handled = true;
                _spaceHeld = false;
                if (!_panning || _panButton != MouseButton.Left) ShowPanCursor();
            };
            Deactivated += (s, e) => { _spaceHeld = false; EndPan(); };
            _scroller.PreviewMouseDown += (s, e) =>
            {
                // The drawing surface is not a tab stop. A click/pan on it must nonetheless take focus
                // away from Recents before editing shortcuts such as Delete are handled.
                if (_recentHost.IsKeyboardFocusWithin) _surface.Focus();
                bool left = e.ChangedButton == MouseButton.Left && _spaceHeld;
                bool middle = e.ChangedButton == MouseButton.Middle;
                if (!left && !middle) return;
                if (!(e.OriginalSource is DependencyObject d) || IsScrollBarPart(d)) return;
                BeginPan(e.GetPosition(_scroller), e.ChangedButton);
                e.Handled = true;   // the drawing tool never sees this press
            };
            _scroller.PreviewMouseMove += (s, e) =>
            {
                if (!_panning) return;
                PanTo(e.GetPosition(_scroller));
                e.Handled = true;
            };
            _scroller.PreviewMouseUp += (s, e) =>
            {
                if (!_panning || e.ChangedButton != _panButton) return;
                EndPan();
                e.Handled = true;
            };
            _scroller.LostMouseCapture += (s, e) => { if (_panning) EndPan(); };
        }

        internal void BeginPan(Point at, MouseButton button)
        {
            _panning = true;
            _panButton = button;
            _panStart = at;
            _panStartX = _scroller.HorizontalOffset;
            _panStartY = _scroller.VerticalOffset;
            _scroller.CaptureMouse();
            ShowPanCursor();
        }

        /// <summary>Drags the image with the pointer: moving right shows more of the left side.</summary>
        internal void PanTo(Point at)
        {
            var d = at - _panStart;
            _scroller.ScrollToHorizontalOffset(Math.Max(0, Math.Min(_scroller.ScrollableWidth, _panStartX - d.X)));
            _scroller.ScrollToVerticalOffset(Math.Max(0, Math.Min(_scroller.ScrollableHeight, _panStartY - d.Y)));
        }

        internal void EndPan()
        {
            bool was = _panning;
            _panning = false;
            if (was && _scroller.IsMouseCaptured) _scroller.ReleaseMouseCapture();
            ShowPanCursor();
        }

        private void ShowPanCursor()
        {
            // an override on the scroller wins over the tool's cursor on the image without changing it
            _scroller.Cursor = _panning || _spaceHeld ? Cursors.Hand : null;
            _scroller.ForceCursor = _panning || _spaceHeld;
        }

        private static bool TypingSomewhere()
        {
            var f = Keyboard.FocusedElement as DependencyObject;
            return f is TextBox || f is ComboBox || f is ComboBoxItem || f is PasswordBox;
        }

        private bool IsScrollBarPart(DependencyObject d)
        {
            for (var x = d; x != null && x != _scroller; x = System.Windows.Media.VisualTreeHelper.GetParent(x) ?? LogicalTreeHelper.GetParent(x))
                if (x is ScrollBar) return true;
            return false;
        }
    }
}
