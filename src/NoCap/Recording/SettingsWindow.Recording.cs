using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using NoCap.Recording;

namespace NoCap
{
    /// <summary>The Recording page of Settings (feat/recording): video, sound and GIF options.</summary>
    internal sealed partial class SettingsWindow
    {
        private FrameworkElement BuildRecording()
        {
            var mf = MediaFoundation.Check();
            var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 8) };
            status.Text = mf.CanRecordVideo
                ? "Videos are saved as MP4 (H.264" + (mf.Aac ? " with AAC sound" : ", no sound encoder found") + ") using Windows' own encoder."
                : "Video recording isn't available on this PC: " + mf.Reason + " GIF recording still works.";
            status.SetResourceReference(TextBlock.ForegroundProperty, mf.CanRecordVideo ? "Nc.TextMuted" : "Nc.Warning");

            var fps = Choice("Video frame rate", RecordingSettings.FpsChoices, RecordingSettings.Fps(S), v => v + " frames a second", v => S.RecordFps = v);
            var quality = Choice("Video quality", RecordingSettings.Qualities, RecordingSettings.Quality(S),
                v => v == "Low" ? "Low (small files)" : v == "High" ? "High (sharp text, larger files)" : "Medium", v => S.RecordQuality = v);

            var video = Card("Video",
                status,
                Row("Frame rate", "More frames make motion smoother and files larger.", fps),
                Row("Quality", null, quality),
                Check("Show the mouse pointer", null, S.RecordShowCursor, v => S.RecordShowCursor = v),
                Check("Count down 3, 2, 1 before recording", "Gives you a moment to get ready.", S.RecordCountdown, v => S.RecordCountdown = v));

            var audio = Card("Sound in videos",
                Check("Record sound from this PC", "What you hear: apps, videos and calls.", S.RecordSystemAudio, v => S.RecordSystemAudio = v),
                Check("Record the microphone", "Uses your default microphone. You can switch both on or off while recording.", S.RecordMicrophone, v => S.RecordMicrophone = v));

            var gifFps = Choice("GIF frame rate", RecordingSettings.GifFpsChoices, RecordingSettings.GifFps(S), v => v + " frames a second", v => S.GifFps = v);
            var gifWidth = Choice("GIF largest width", RecordingSettings.GifWidthChoices, RecordingSettings.GifMaxWidth(S), v => v == 0 ? "Original size" : v + " pixels", v => S.GifMaxWidth = v);
            var gifSecs = Choice("GIF longest recording", RecordingSettings.GifSecondsChoices, RecordingSettings.GifMaxSeconds(S), v => v < 60 ? v + " seconds" : (v / 60) + (v == 60 ? " minute" : " minutes"), v => S.GifMaxSeconds = v);
            var gif = Card("GIF",
                Row("Frame rate", "GIFs grow quickly; 10 is plenty for most screen recordings.", gifFps),
                Row("Largest width", "Wider recordings are scaled down to this.", gifWidth),
                Row("Longest recording", "Recording stops by itself at this length.", gifSecs),
                Check("Smooth colours (dithering)", "Looks better on photos and gradients; plain screens compress better without it.", S.GifDither, v => S.GifDither = v));

            var hint = new TextBlock { Text = "Start a recording from the tray menu, or give Record a video and Record a GIF a hotkey on the Hotkeys page. Press the same hotkey again to stop.", TextWrapping = TextWrapping.Wrap };
            hint.SetResourceReference(TextBlock.ForegroundProperty, "Nc.TextMuted");
            return Page("Recording", "Record the screen as a video or an animated GIF.", video, audio, gif, hint);
        }

        private ComboBox Choice<T>(string name, T[] values, T current, Func<T, string> text, Action<T> set)
        {
            var box = new ComboBox { MinWidth = 180 };
            foreach (var v in values) box.Items.Add(new ComboBoxItem { Content = text(v), Tag = v });
            box.SelectedItem = box.Items.OfType<ComboBoxItem>().FirstOrDefault(i => Equals(i.Tag, current)) ?? box.Items[0];
            AutomationProperties.SetName(box, name);
            box.SelectionChanged += (s, e) => { if (box.SelectedItem is ComboBoxItem i) { set((T)i.Tag); _app.SaveSettingsSoon(); } };
            return box;
        }
    }
}
