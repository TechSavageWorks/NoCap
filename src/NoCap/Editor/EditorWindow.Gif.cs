using System;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NoCap.Capture;
using Drawing = System.Drawing;

namespace NoCap.Editor
{
    internal sealed partial class EditorWindow
    {
        private Button _gifButton;
        private EditorDocument _gifDocument;
        private GifAnimation _gif;
        private DispatcherTimer _gifTimer;
        private int _gifFrame, _gifLoops;

        internal Button GifPlaybackButton => _gifButton;
        internal BitmapSource DisplayedImage => (BitmapSource)_imageView.Source;

        private Button BuildGifButton()
        {
            _gifButton = new Button
            {
                Content = "Play GIF",
                Visibility = Visibility.Collapsed,
                Margin = new Thickness(0, 0, 10, 0),
                MinHeight = 22,
                Padding = new Thickness(6, 0, 6, 0)
            };
            _gifButton.Click += (s, e) => ToggleGifPlayback();
            DockPanel.SetDock(_gifButton, Dock.Left);
            return _gifButton;
        }

        private void RefreshGif()
        {
            if (_gifDocument != _doc)
            {
                CloseGif();
                _gifDocument = _doc;
                string path = _doc.SavedPath;
                if (string.Equals(Path.GetExtension(path), ".gif", StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        _gif = GifAnimation.Open(path);
                        if (_gif != null) _doc.AnimatedGifPath = path;
                    }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException
                        || ex is ArgumentException || ex is System.Runtime.InteropServices.ExternalException)
                    {
                        Log.Warn("GIF playback unavailable: " + ex.Message);
                    }
                }
            }

            StopGifPreview();
            _gifButton.Visibility = _gif == null ? Visibility.Collapsed : Visibility.Visible;
        }

        private void ToggleGifPlayback()
        {
            if (_gifTimer?.IsEnabled == true)
            {
                _gifTimer.Stop();
                _gifButton.Content = "Play GIF";
                return;
            }
            if (_gif == null || !_gifButton.IsEnabled) return;

            if (_gifTimer == null)
            {
                _gifTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher);
                _gifTimer.Tick += (s, e) => AdvanceGif();
            }
            ShowGifFrame();
        }

        private void AdvanceGif()
        {
            if (++_gifFrame == _gif.FrameCount)
            {
                _gifFrame = 0;
                if (_gif.TotalPlays > 0 && ++_gifLoops >= _gif.TotalPlays)
                {
                    _gifLoops = 0;
                    _gifTimer.Stop();
                    _gifButton.Content = "Play GIF";
                    return;
                }
            }
            ShowGifFrame();
        }

        private void ShowGifFrame()
        {
            try
            {
                _imageView.Source = _gif.ReadFrame(_gifFrame);
                _gifTimer.Interval = _gif.Delay(_gifFrame);
                _gifTimer.Start();
                _gifButton.Content = "Pause GIF";
            }
            catch (Exception ex) when (ex is ArgumentException || ex is System.Runtime.InteropServices.ExternalException)
            {
                StopGifPreview();
                Log.Warn("GIF frame could not be displayed: " + ex.Message);
                Flash("Could not play this GIF");
            }
        }

        private void StopGifPreview()
        {
            _gifTimer?.Stop();
            _gifFrame = _gifLoops = 0;
            _imageView.Source = _doc.Image;
            _gifButton.Content = "Play GIF";
            _gifButton.IsEnabled = _doc.UndoStack.Count == 0 && _doc.Items.Count == 0;
            _gifButton.ToolTip = _gifButton.IsEnabled ? null : "Undo still-image edits to play the GIF.";
        }

        private void CloseGif()
        {
            _gifTimer?.Stop();
            _gif?.Dispose();
            _gif = null;
            _gifDocument = null;
        }
    }

    internal sealed class GifAnimation : IDisposable
    {
        private readonly MemoryStream _stream;
        private readonly Drawing.Image _image;
        private readonly byte[] _delays;
        public int FrameCount { get; }
        public int TotalPlays { get; }

        private GifAnimation(MemoryStream stream, Drawing.Image image)
        {
            _stream = stream;
            _image = image;
            FrameCount = image.GetFrameCount(FrameDimension.Time);
            _delays = Metadata(0x5100);
            byte[] loops = Metadata(0x5101);
            int repeatCount = loops.Length >= 2 ? BitConverter.ToUInt16(loops, 0) : -1;
            TotalPlays = repeatCount == 0 ? 0 : repeatCount + 2;
        }

        public static GifAnimation Open(string path)
        {
            var stream = new MemoryStream(File.ReadAllBytes(path), writable: false);
            Drawing.Image image = null;
            bool retained = false;
            try
            {
                image = Drawing.Image.FromStream(stream);
                if (!image.FrameDimensionsList.Contains(FrameDimension.Time.Guid)) return null;
                var gif = new GifAnimation(stream, image);
                if (gif.FrameCount <= 1) return null;
                retained = true;
                return gif;
            }
            finally
            {
                if (!retained)
                {
                    image?.Dispose();
                    stream.Dispose();
                }
            }
        }

        private byte[] Metadata(int id) => _image.PropertyIdList.Contains(id)
            ? _image.GetPropertyItem(id).Value : Array.Empty<byte>();

        public TimeSpan Delay(int frame)
        {
            int offset = frame * 4;
            uint centiseconds = offset <= _delays.Length - 4 ? BitConverter.ToUInt32(_delays, offset) : 10;
            return TimeSpan.FromMilliseconds(centiseconds <= 1 ? 100 : Math.Min(centiseconds, 65535) * 10);
        }

        public BitmapSource ReadFrame(int index)
        {
            _image.SelectActiveFrame(FrameDimension.Time, index);
            using (var bitmap = new Drawing.Bitmap(_image.Width, _image.Height, PixelFormat.Format32bppArgb))
            {
                using (var canvas = Drawing.Graphics.FromImage(bitmap))
                    canvas.DrawImageUnscaled(_image, 0, 0);
                return CaptureGeometry.ToBgraSource(bitmap);
            }
        }

        public void Dispose()
        {
            _image.Dispose();
            _stream.Dispose();
        }
    }
}
