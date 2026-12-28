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

            var showBar = Check("Show the capture bar", "Show capture buttons at the edge of the screen.", S.CaptureBar,
                v => { _app.SetCaptureBar(v); Enable(v); });
            var openWidget = new Button { Content = "Open the capture widget", Style = (Style)Application.Current.Resources["Nc.Link"], HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(-6, 0, 0, 4) };
            openWidget.Click += (s, e) => _app.ShowCaptureWidget();
            Enable(S.CaptureBar);
            return Card("Capture bar and capture widget", showBar, openWidget, edgeRow, delayRow, keep);
        }
    }
}
