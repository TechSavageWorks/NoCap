using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using NoCap.Themes;
using NoCap.Ui;

namespace NoCap.Updates
{
    /// <summary>
    /// Non-modal notice in the bottom-right of the work area. It only ever shows the card; it never opens a dialog
    /// on its own and never downloads or restarts by itself.
    /// </summary>
    internal sealed class UpdateNotice : Window
    {
        private readonly NoCapApp _app;
        private readonly UpdateCardView _card;
        private readonly Border _frame;

        public UpdateNotice(NoCapApp app)
        {
            _app = app;
            Title = "NoCap update";
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            SizeToContent = SizeToContent.Height;
            Icon = AppIcons.WindowIcon;
            SetResourceReference(FontFamilyProperty, "UiFont");
            FontSize = 13;

            _card = new UpdateCardView(app, CardMode.Notice);
            _card.CloseRequested += Close;

            var close = new Button { Content = "✕", Style = (Style)Application.Current.Resources["Nc.Link"], ToolTip = "Close (the notice comes back at the next check)", Padding = new Thickness(6, 0, 6, 0), MinHeight = 24, Tag = "upd:close" };
            close.Click += (s, e) => Close();
            AutomationName(close, "Close update notice");
            var grid = new Grid();
            grid.Children.Add(_card);
            close.HorizontalAlignment = HorizontalAlignment.Right; close.VerticalAlignment = VerticalAlignment.Top;
            close.Margin = new Thickness(0, -6, -8, 0);
            grid.Children.Add(close);

            _frame = new Border
            {
                CornerRadius = new CornerRadius(12),
                BorderThickness = new Thickness(1, 3, 1, 1),
                Padding = new Thickness(16, 14, 16, 16),
                Margin = new Thickness(14), // room for the shadow
                Child = grid,
                Effect = new DropShadowEffect { BlurRadius = 18, ShadowDepth = 3, Opacity = 0.28, Direction = 270 },
            };
            _frame.SetResourceReference(Border.BackgroundProperty, "Nc.Panel");
            Content = _frame;
            ApplyAccent();

            PreviewKeyDown += (s, e) => { if (e.Key == Key.Escape) Close(); };
            Loaded += (s, e) => Place();
            SizeChanged += (s, e) => Place();
            SystemParameters.StaticPropertyChanged += OnSystemChanged;
            ThemeManager.Changed += ApplyAccent;
            Closed += (s, e) => { SystemParameters.StaticPropertyChanged -= OnSystemChanged; ThemeManager.Changed -= ApplyAccent; };
        }

        private static void AutomationName(UIElement e, string name) => System.Windows.Automation.AutomationProperties.SetName(e, name);

        private void OnSystemChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(SystemParameters.WorkArea)) Dispatcher.BeginInvoke(new Action(Place));
        }

        public void Refresh()
        {
            _card.Refresh();
            ApplyAccent();
        }

        /// <summary>Green top border when ready, red on error, accent otherwise; the rest of the frame uses the line colour.</summary>
        private void ApplyAccent()
        {
            var kind = _app.Updates?.State.Kind;
            var top = ThemeManager.Brush(kind == UpdateKind.Ready ? "Nc.Success" : kind == UpdateKind.Error ? "Nc.Danger" : "Nc.Accent");
            var line = ThemeManager.Brush("Nc.Line");
            // top 3 px in the state colour, the sides and bottom in the line colour (absolute 0..1000 px line)
            var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1000), MappingMode = BrushMappingMode.Absolute };
            brush.GradientStops.Add(new GradientStop(((SolidColorBrush)top).Color, 0));
            brush.GradientStops.Add(new GradientStop(((SolidColorBrush)top).Color, 0.003));
            brush.GradientStops.Add(new GradientStop(((SolidColorBrush)line).Color, 0.003));
            brush.GradientStops.Add(new GradientStop(((SolidColorBrush)line).Color, 1));
            _frame.BorderBrush = brush;
        }

        private void Place()
        {
            var area = SystemParameters.WorkArea;
            double width = Math.Min(380 + 28, area.Width - 16);
            Width = width;
            Left = area.Right - width - 4;
            Top = area.Bottom - ActualHeight - 4;
        }
    }
}
