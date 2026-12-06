using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using NoCap.Capture;

namespace NoCap
{
    /// <summary>The capture bar's card on Settings > Capture.</summary>
    internal sealed partial class SettingsWindow
    {
        private Border CaptureBarCard()
        {
            var edge = new ComboBox { MinWidth = 180 };
            foreach (var e in CaptureBarWindow.Edges)
                edge.Items.Add(new ComboBoxItem { Content = e == "Top" ? "Top of the screen" : e == "Bottom" ? "Bottom of the screen" : e + " side of the screen", Tag = e });
            edge.SelectedItem = edge.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == CaptureBarWindow.NormalizeEdge(S.CaptureBarEdge)) ?? edge.Items[0];
            AutomationProperties.SetName(edge, "Capture bar position");
            edge.SelectionChanged += (s, e) =>
            {
                if (!(edge.SelectedItem is ComboBoxItem i)) return;
                S.CaptureBarEdge = (string)i.Tag;
                _app.SaveSettingsSoon();
                _app.ApplyCaptureBar();
            };
            var edgeRow = Row("Where the bar sits", "You can also drag it by its dots to any edge of any screen.", edge);

            var delay = new ComboBox { MinWidth = 180 };
            foreach (var d in CaptureBarWindow.DelayChoices) delay.Items.Add(new ComboBoxItem { Content = d == 0 ? "No delay" : d + " seconds", Tag = d });
            delay.SelectedItem = delay.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (int)i.Tag == S.CaptureBarDelay) ?? delay.Items[0];
            AutomationProperties.SetName(delay, "Capture bar delay");
            delay.SelectionChanged += (s, e) =>
            {
                if (!(delay.SelectedItem is ComboBoxItem i)) return;
                S.CaptureBarDelay = (int)i.Tag;
                _app.SaveSettingsSoon();
                _app.ApplyCaptureBar();
            };
            var delayRow = Row("Bar delay", "Captures started from the bar wait this long. The bar's clock button changes it too.", delay);

            var keep = Check("Keep the bar open", "Off: it folds into a small tab until the pointer comes near.", S.CaptureBarKeepOpen, v => { S.CaptureBarKeepOpen = v; _app.ApplyCaptureBar(); });
            void Enable(bool on) { edgeRow.IsEnabled = delayRow.IsEnabled = keep.IsEnabled = on; }

            // which of the two: the bar at the screen edge, the capture widget window, both, or neither
            var show = new ComboBox { MinWidth = 200, Tag = "capture-launchers" };
            foreach (var (tag, text) in new[] { ("Both", "Both"), ("Bar", "The capture bar"), ("Widget", "The capture widget"), ("None", "Neither") })
                show.Items.Add(new ComboBoxItem { Content = text, Tag = tag });
            string now = S.CaptureBar && S.CaptureWidget ? "Both" : S.CaptureBar ? "Bar" : S.CaptureWidget ? "Widget" : "None";
            show.SelectedItem = show.Items.OfType<ComboBoxItem>().First(i => (string)i.Tag == now);
            AutomationProperties.SetName(show, "Show the capture bar or the capture widget");
            show.SelectionChanged += (s, e) =>
            {
                if (!(show.SelectedItem is ComboBoxItem i)) return;
                string v = (string)i.Tag;
                _app.SetCaptureBar(v == "Both" || v == "Bar");
                _app.SetCaptureWidget(v == "Both" || v == "Widget");
                Enable(S.CaptureBar);
            };
            var openWidget = new Button { Content = "Open the capture widget", Style = (Style)Application.Current.Resources["Nc.Link"], HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(-6, 0, 0, 4) };
            openWidget.Click += (s, e) => _app.ShowCaptureWidget(activate: true);
            var showRow = Row("Show", "The bar is a small tab at the edge of the screen that opens into capture buttons. The widget is a small window to set up a capture (picture, video or all-in-one, effect, share, delay) with one big Capture button; it opens when NoCap starts.", show);
            Enable(S.CaptureBar);
            return Card("Capture bar and capture widget", showRow, openWidget, edgeRow, delayRow, keep);
        }
    }
}
