using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NoCap.Capture;
using NoCap.Recording;
using NoCap.Ui;

namespace NoCap.Editor
{
    internal sealed partial class EditorWindow
    {
        private Button _gifButton, _editGifButton;
        private Border _gifToolbar;
        private EditorDocument _gifDocument;
        private GifAnimation _gif;
        private DispatcherTimer _gifTimer;
        private int _gifFrame, _gifLoops;

        internal Button GifPlaybackButton => _gifButton;
        internal BitmapSource DisplayedImage => (BitmapSource)_imageView.Source;

        private UIElement BuildGifToolbar()
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            var label = new TextBlock
            {
                Text = "GIF animation", FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0)
            };
            label.SetResourceReference(TextBlock.ForegroundProperty, "Nc.Text");
            _gifButton = new Button { Margin = new Thickness(0, 0, 8, 0) };
            SetGifPlaying(false);
            _gifButton.Click += (s, e) => ToggleGifPlayback();
            _editGifButton = new Button
            {
                Content = Icons.WithText(RecIcons.Gif, "Edit GIF"),
                ToolTip = "Trim or cut the animation and change GIF quality"
            };
            _editGifButton.SetResourceReference(Button.StyleProperty, "Nc.Primary");
            AutomationProperties.SetName(_editGifButton, "Edit GIF");
            _editGifButton.Click += async (s, e) => await EditAnimation(_doc);
            row.Children.Add(label);
            row.Children.Add(_gifButton);
            row.Children.Add(_editGifButton);

            _gifToolbar = new Border
            {
                Child = row, Padding = new Thickness(10, 5, 10, 5),
                BorderThickness = new Thickness(0, 0, 0, 1), Visibility = Visibility.Collapsed
            };
            _gifToolbar.SetResourceReference(Border.BackgroundProperty, "Nc.Panel");
            _gifToolbar.SetResourceReference(Border.BorderBrushProperty, "Nc.Line");
            DockPanel.SetDock(_gifToolbar, Dock.Top);
            return _gifToolbar;
        }

        private void SetGifPlaying(bool playing)
        {
            string label = playing ? "Pause GIF" : "Play GIF";
            _gifButton.Content = Icons.WithText(playing ? RecIcons.Pause : RecIcons.Play, label);
            AutomationProperties.SetName(_gifButton, label);
        }

        private async System.Threading.Tasks.Task EditAnimation(EditorDocument document)
        {
            var open = EditorExtensions.EditGif;
            if (open == null || !_docs.Contains(document)) return;
            if (document != _doc) SwitchTo(document);
            if (_gif == null) return;
            StopGifPreview();
            try
            {
                if (!await open(document.AnimatedGifPath, this) || _closing || !_docs.Contains(document)) return;
                if (document.UndoStack.Count == 0 && document.Items.Count == 0)
                {
                    document.AnimatedGifPath = null;
                    document.Image = LoadImageFile(document.SavedPath);
                }
                if (_doc == document) { CloseGif(); LoadImage(); }
                RefreshRecent(force: true);
            }
            catch (Exception ex) { NcDialog.Error(this, "Couldn't refresh the GIF", document.SavedPath, ex); }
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
                        if (_gif != null)
                        {
                            if (_doc.AnimatedGifPath == null && _doc.UndoStack.Count == 0 && _doc.Items.Count == 0)
                                _doc.Image = _gif.ReadFrame(0);
                            _doc.AnimatedGifPath = path;
                        }
                    }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException
                        || ex is ArgumentException || ex is NotSupportedException || ex is System.Runtime.InteropServices.ExternalException)
                    {
                        Log.Warn("GIF playback unavailable: " + ex.Message);
                    }
                }
            }

            StopGifPreview();
            _gifToolbar.Visibility = _gif == null ? Visibility.Collapsed : Visibility.Visible;
            _gifButton.Visibility = _gifToolbar.Visibility;
            _editGifButton.Visibility = _gif == null || EditorExtensions.EditGif == null ? Visibility.Collapsed : Visibility.Visible;
        }

        private void ToggleGifPlayback()
        {
            if (_gifTimer?.IsEnabled == true)
            {
                _gifTimer.Stop();
                SetGifPlaying(false);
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
                    SetGifPlaying(false);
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
                SetGifPlaying(true);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is System.Runtime.InteropServices.ExternalException)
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
            SetGifPlaying(false);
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
        private readonly struct Frame
        {
            public readonly BitmapSource Bitmap;
            public readonly int Left, Top, Disposal, Delay;
            public readonly bool Transparent;

            public Frame(BitmapFrame bitmap)
            {
                Bitmap = bitmap;
                var meta = bitmap.Metadata as BitmapMetadata;
                Left = Number(meta, "/imgdesc/Left");
                Top = Number(meta, "/imgdesc/Top");
                Disposal = Number(meta, "/grctlext/Disposal");
                Delay = Number(meta, "/grctlext/Delay");
                Transparent = Number(meta, "/grctlext/TransparencyFlag") != 0;
            }
        }

        private readonly MemoryStream _stream;
        private readonly List<Frame> _frames = new List<Frame>();
        private readonly int _width, _height, _background;
        private readonly int[] _canvas;
        private int[] _previous;
        private int _index = -1;
        public int FrameCount => _frames.Count;
        public int Width => _width;
        public int Height => _height;
        public int TotalPlays { get; }

        private GifAnimation(MemoryStream stream, GifBitmapDecoder decoder)
        {
            _stream = stream;
            var metadata = decoder.Metadata;
            _width = Number(metadata, "/logscrdesc/Width");
            _height = Number(metadata, "/logscrdesc/Height");
            if (_width <= 0 || _height <= 0 || (long)_width * _height > int.MaxValue / 4)
                throw new ArgumentException("Invalid GIF canvas dimensions.");

            _canvas = new int[_width * _height];
            int backgroundIndex = Number(metadata, "/logscrdesc/BackgroundColorIndex");
            var palette = decoder.Palette?.Colors;
            if (palette != null && backgroundIndex < palette.Count)
            {
                Color color = palette[backgroundIndex];
                _background = unchecked((int)(0xFF000000u | (uint)color.R << 16 | (uint)color.G << 8 | color.B));
            }
            foreach (var frame in decoder.Frames) _frames.Add(new Frame(frame));

            TotalPlays = 1;
            if (Query(metadata, "/appext/Application") is byte[] application &&
                (Encoding.ASCII.GetString(application) == "NETSCAPE2.0" || Encoding.ASCII.GetString(application) == "ANIMEXTS1.0") &&
                Query(metadata, "/appext/Data") is byte[] data && data.Length >= 4 && data[0] == 3 && data[1] == 1)
            {
                int repeats = data[2] | data[3] << 8;
                TotalPlays = repeats == 0 ? 0 : repeats + 1;
            }
        }

        public static GifAnimation Open(string path) => Open(File.ReadAllBytes(path));

        public static GifAnimation Open(byte[] bytes, bool allowStill = false)
        {
            var stream = new MemoryStream(bytes, writable: false);
            GifAnimation animation = null;
            try
            {
                var decoder = new GifBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnDemand);
                if (decoder.Frames.Count > (allowStill ? 0 : 1)) animation = new GifAnimation(stream, decoder);
                return animation;
            }
            finally { if (animation == null) stream.Dispose(); }
        }

        private static object Query(BitmapMetadata metadata, string query)
        {
            try { return metadata?.GetQuery(query); }
            catch (NotSupportedException) { return null; }
        }

        private static int Number(BitmapMetadata metadata, string query) => Convert.ToInt32(Query(metadata, query));

        public TimeSpan Delay(int frame)
        {
            int centiseconds = _frames[frame].Delay;
            return TimeSpan.FromMilliseconds(centiseconds <= 1 ? 100 : centiseconds * 10);
        }

        public BitmapSource ReadFrame(int index)
        {
            if (_index != index)
            {
                if (_index < 0 || index == 0)
                {
                    Fill(0, 0, _width, _height, _frames[0].Transparent ? 0 : _background);
                    _previous = null;
                }
                else
                {
                    var last = _frames[_index];
                    if (last.Disposal == 2)
                        Fill(last.Left, last.Top, last.Bitmap.PixelWidth, last.Bitmap.PixelHeight, last.Transparent ? 0 : _background);
                    if (last.Disposal == 3 && _previous != null)
                        Array.Copy(_previous, _canvas, _canvas.Length);
                }

                var frame = _frames[index];
                if (frame.Disposal == 3)
                {
                    if (_previous == null) _previous = new int[_canvas.Length];
                    Array.Copy(_canvas, _previous, _canvas.Length);
                }

                var bitmap = new FormatConvertedBitmap(frame.Bitmap, PixelFormats.Bgra32, null, 0);
                int width = bitmap.PixelWidth, height = bitmap.PixelHeight;
                var pixels = new int[checked(width * height)];
                bitmap.CopyPixels(pixels, width * 4, 0);
                for (int y = 0; y < Math.Min(height, _height - frame.Top); y++)
                    for (int x = 0; x < Math.Min(width, _width - frame.Left); x++)
                    {
                        int pixel = pixels[y * width + x];
                        if ((pixel >> 24) != 0) _canvas[(frame.Top + y) * _width + frame.Left + x] = pixel;
                    }
                _index = index;
            }

            return CaptureGeometry.ToBgraSource(_canvas, _width, _height);
        }

        private void Fill(int left, int top, int width, int height, int color)
        {
            for (int y = top; y < Math.Min(top + height, _height); y++)
                for (int x = left; x < Math.Min(left + width, _width); x++) _canvas[y * _width + x] = color;
        }

        public void Dispose() => _stream.Dispose();
    }
}
