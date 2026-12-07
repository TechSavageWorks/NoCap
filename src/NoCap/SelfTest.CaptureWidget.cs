using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using NoCap.Capture;
using NoCap.Editor;
using NoCap.Recording;
using NoCap.Themes;
using Drawing = System.Drawing;

namespace NoCap
{
    // The capture widget: a small window to set up a capture with one big Capture button (Capture/CaptureWidgetWindow.cs),
    // and All-in-one's chooser (Capture/AllInOneChooser.cs).
    internal static partial class SelfTest
    {
        private static void TestCaptureWidget(AppSettings settings)
        {
            var fresh = new AppSettings();
            Check(fresh.CaptureWidgetMode == "Picture" && fresh.CaptureWidgetSelection == "Region" && !fresh.CaptureWidgetDelayOn && fresh.CaptureWidgetDelay == 3
                  && string.IsNullOrEmpty(fresh.CaptureWidgetEffect) && string.IsNullOrEmpty(fresh.CaptureWidgetShare), "default capture widget choices: picture of a region, no effect, no share, no delay");
            var old = AppSettings.FromJson("{\"SchemaVersion\":1,\"CaptureWidget\":true}");
            Check(old.CaptureWidgetMode == "Picture" && old.CaptureWidgetVideoFormat == "Video", "settings from before the widget get its defaults");

            var s = settings.Clone();
            s.CaptureWidgetMode = "Picture"; s.CaptureWidgetSelection = "Region"; s.CaptureWidgetEffect = ""; s.CaptureWidgetShare = ""; s.CaptureWidgetDelayOn = false; s.CaptureWidgetDelay = 3;
            s.OpenEditor = true; s.CopyToClipboard = true; s.IncludeCursor = false;
            var captures = new List<(CaptureAction Action, int Delay, CaptureExtras Extras)>();
            var records = new List<(RecordingKind Kind, Drawing.Rectangle? Area)>();
            var shared = new List<EditorContext>();
            var presetsRun = new List<string>();
            var opened = new List<string>();
            bool busy = false, video = true;
            var place = new SendToAction { Label = "Fake place", Run = ctx => shared.Add(ctx) };
            var host = new CaptureWidgetHost
            {
                Capture = (a, d, x) => captures.Add((a, d, x)),
                Record = (k, a) => records.Add((k, a)),
                VideoAvailable = () => video,
                Busy = () => busy,
                Destinations = () => new List<SendToAction> { place },
                RunPreset = p => presetsRun.Add(p.Id),
                OpenEditor = () => opened.Add("editor"),
                OpenLibrary = () => opened.Add("library"),
                OpenSettings = page => opened.Add("settings:" + page),
            };
            ThemeManager.Apply(ThemeManager.Dark);
            var w = new CaptureWidgetWindow(s, host) { WindowStartupLocation = WindowStartupLocation.Manual, Left = 40, Top = 40 };
            void Press(ButtonBase b) => b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            void Choose(ComboBox box, object tag) { box.SelectedItem = box.Items.OfType<ComboBoxItem>().First(i => Equals(i.Tag, tag)); Pump(); }
            void Back() { WaitFor(() => w.IsVisible, 2500); }
            try
            {
                w.Show();
                for (int i = 0; i < 4; i++) Pump();
                Check(w.IsVisible && w.ActualWidth > 500 && w.ActualHeight > 150 && w.ActualHeight < 330, "the widget is a small window (" + (int)w.ActualWidth + " x " + (int)w.ActualHeight + ")");
                Check(w.Modes.Keys.SequenceEqual(new[] { "Picture", "Video", "AllInOne" }) && w.Modes["Picture"].IsChecked == true, "modes: Picture (chosen), Video and All-in-one");
                Check(w.CaptureLabel == "Capture" && w.SelectionBox.IsVisible && w.EffectBox.IsVisible && w.ShareBox.IsVisible, "Picture shows Selection, Effect and Share, and a Capture button");
                var names = w.Switches.Select(c => (string)c.Content).ToList();
                Check(new[] { "Open in the editor", "Copy to the clipboard", "Include the pointer", "Delay" }.All(names.Contains), "switches: " + string.Join(", ", names));
                Check(w.SelectionBox.Items.Count == CaptureWidgetWindow.Selections.Length && w.EffectBox.Items.Count == Templates.Pictures(s).Count + 1 && w.ShareBox.Items.Count == 2,
                    "Selection lists every picture capture, Effect every picture template, Share every Send to place (" + w.EffectBox.Items.Count + " effects)");

                // Capture runs the selected capture and the widget steps aside until it's over
                busy = true;
                Press(w.CaptureButton); Pump();
                Check(captures.LastOrDefault().Action == CaptureAction.Region && captures.Last().Delay == 0 && captures.Last().Extras == null, "Capture takes a region with no delay, effect or share");
                Check(!w.IsVisible && w.WaitingForCapture, "the widget hides while the capture runs");
                busy = false;
                Back();
                Check(w.IsVisible, "and comes back once it's over");

                Choose(w.SelectionBox, CaptureAction.FullScreen);
                Check(s.CaptureWidgetSelection == "FullScreen", "choosing Full screen is kept");
                var delay = w.Switches.First(c => (string)c.Content == "Delay");
                delay.IsChecked = true; Pump();
                Choose(w.DelayBox, 5);
                Press(w.CaptureButton); Pump();
                Check(captures.Last().Action == CaptureAction.FullScreen && captures.Last().Delay == 5, "full screen after a 5 second delay");
                Back();
                delay.IsChecked = false; Pump();

                // effect and share go with the capture
                Choose(w.EffectBox, "Framed");
                Choose(w.ShareBox, "Fake place");
                Press(w.CaptureButton); Pump();
                var x = captures.Last().Extras;
                Check(x?.Effect != null && x.Share != null, "an effect and a share go with the capture");
                if (x?.Effect != null)
                {
                    var img = SampleImage(200, 120);
                    var framed = x.Effect(img).Image;
                    Check(framed.PixelWidth > 200 && framed.PixelHeight > 120, "the Framed effect frames the picture (" + framed.PixelWidth + " x " + framed.PixelHeight + ")");
                    x.Share(new CaptureResult { Image = framed, SavedPath = "C:\\x.png", Title = "Sample" });
                    Check(shared.Count == 1 && shared[0].SavedPath == "C:\\x.png" && ReferenceEquals(shared[0].Image, framed), "and the share sends the finished capture there");
                }
                Back();
                Choose(w.EffectBox, ""); Choose(w.ShareBox, "");

                // the switches are NoCap's own settings
                w.Switches.First(c => (string)c.Content == "Open in the editor").IsChecked = false; Pump();
                w.Switches.First(c => (string)c.Content == "Include the pointer").IsChecked = true; Pump();
                Check(!s.OpenEditor && s.IncludeCursor, "the switches change NoCap's settings (open in editor, pointer)");
                w.Switches.First(c => (string)c.Content == "Open in the editor").IsChecked = true; Pump();

                // video
                Press(w.Modes["Video"]); Pump();
                Check(s.CaptureWidgetMode == "Video" && w.CaptureLabel == "Record" && w.VideoAreaBox.IsVisible && w.VideoFormatBox.IsVisible && !w.EffectBox.IsVisible, "Video: what to record, MP4 or GIF, and a Record button");
                names = w.Switches.Select(c => (string)c.Content).ToList();
                Check(new[] { "Microphone", "Sound from this PC", "Show the pointer", "Count down 3, 2, 1" }.All(names.Contains), "video switches: " + string.Join(", ", names));
                Press(w.CaptureButton); Pump();
                Check(records.LastOrDefault().Kind == RecordingKind.Video && records.Last().Area == null, "Record starts a video and lets you pick the area");
                Back();
                Choose(w.VideoAreaBox, "FullScreen"); Choose(w.VideoFormatBox, "Gif");
                Press(w.CaptureButton); Pump();
                Check(records.Last().Kind == RecordingKind.Gif && records.Last().Area.HasValue && records.Last().Area.Value.Width > 300, "full screen as a GIF records the screen straight away (" + records.Last().Area + ")");
                Back();
                video = false; s.CaptureWidgetVideoFormat = "Video";
                w.ShowMode(); Pump();
                Check(s.CaptureWidgetVideoFormat == "Gif" && !((ComboBoxItem)w.VideoFormatBox.Items[0]).IsEnabled, "without a video encoder, it records GIFs");
                video = true;

                // all-in-one
                Press(w.Modes["AllInOne"]); Pump();
                Press(w.CaptureButton); Pump();
                Check(captures.Last().Action == CaptureAction.AllInOne, "All-in-one picks an area first, then asks");
                Back();

                // presets and links
                s.CapturePresets = new List<CapturePreset> { CapturePreset.New("Docs", CaptureAction.Region) };
                var presets = FindAll<Button>(w).First(b => System.Windows.Automation.AutomationProperties.GetName(b) == "Presets");
                Press(presets); Pump();
                Check(w.PresetMenu != null && w.PresetMenu.IsOpen, "Presets opens a menu");
                Click(NcMenu.Find(w.PresetMenu, "preset-" + s.CapturePresets[0].Id)); Pump();
                Check(presetsRun.SequenceEqual(new[] { s.CapturePresets[0].Id }), "running a preset from it");
                Back();
                w.PresetMenu.IsOpen = false;
                foreach (var name in new[] { "Open the editor", "Library", "Settings" })
                    Press(FindAll<Button>(w).First(b => System.Windows.Automation.AutomationProperties.GetName(b) == name));
                Pump();
                Check(opened.SequenceEqual(new[] { "editor", "library", "settings:capture" }), "the editor, library and settings links (" + string.Join(", ", opened) + ")");

                // pictures for the README, in both themes
                Press(w.Modes["Picture"]); Pump();
                var dark = Render(w);
                Check(dark.PixelWidth > 500, "the widget draws in the dark theme");
                Directory.CreateDirectory(Path.Combine(_dir, "images"));
                Save(dark, Path.Combine(_dir, "images", "capture-widget.png"));
                ThemeManager.Apply(ThemeManager.Light); Pump();
                Check(Render(w).PixelWidth > 500, "and in the light theme");
                ThemeManager.Apply(ThemeManager.Dark); Pump();
            }
            finally { w.Close(); Pump(); }
            Check(s.GetWindow("CaptureWidget") != null, "it remembers where it was");

            // All-in-one's chooser beside the picked area
            Check(CaptureModes.Handles(CaptureAction.AllInOne) && CaptureModes.ChooseAllInOne != null, "the capture pipeline runs All-in-one itself");
            var area = new Drawing.Rectangle(200, 150, 400, 250);
            var oldHook = AllInOneChooser.Shown;
            try
            {
                AllInOneChooser seen = null;
                AllInOneChooser.Shown = c => { seen = c; c.Dispatcher.BeginInvoke(new Action(() => c.Finish("Gif"))); };
                var t = AllInOneChooser.AskAsync(area);
                Wait(t, 5000);
                Check(t.Result == "Gif" && seen != null && seen.Choices.ContainsKey("Picture") && seen.Choices.ContainsKey("Gif"), "it offers a picture or a GIF (and a video where Windows can record one), and returns the choice");
                AllInOneChooser.Shown = c => c.Dispatcher.BeginInvoke(new Action(() => c.Finish(null)));
                var t2 = AllInOneChooser.AskAsync(area);
                Wait(t2, 5000);
                Check(t2.Result == null, "Esc or Cancel takes nothing");
            }
            finally { AllInOneChooser.Shown = oldHook; Pump(); }

            // the app opens and closes it
            var app = Application.Current as NoCapApp;
            if (app == null) { Skip("capture widget in the app: no app"); return; }
            Check(app.CaptureWidgetWindow == null, "the widget starts closed");
            try
            {
                if (app.Tray == null) app.ShowCaptureWidget();
                else app.Tray.CaptureWidgetItem.PerformClick();
                Pump();
                var openedWidget = app.CaptureWidgetWindow;
                Check(openedWidget?.IsVisible == true && openedWidget.Icon != null && ReferenceEquals(openedWidget.Icon, NoCap.Ui.AppIcons.CaptureWidgetIcon),
                    "opening the widget shows its own window icon");
                EditorWindow.OpenCaptureWidget?.Invoke(); Pump();
                Check(openedWidget != null && ReferenceEquals(app.CaptureWidgetWindow, openedWidget), "the editor command brings the same widget forward");
            }
            finally { app.CaptureWidgetWindow?.Close(); Pump(); }
        }
    }
}
