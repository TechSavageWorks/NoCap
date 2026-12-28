using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using NoCap.Ui;

namespace NoCap.Editor
{
    /// <summary>
    /// A full colour picker in the spirit of Snagit's and Photoshop's: a saturation/value square for the current hue,
    /// hue and opacity sliders, old/new preview, Hex/RGB/HSL/opacity fields, a screen eyedropper and a row of saved colours.
    /// Every change raises <see cref="ColourChanged"/>; finished gestures (mouse-up, Enter, a pick, a saved swatch) raise <see cref="Committed"/>.
    /// </summary>
    internal sealed class ColourPicker : UserControl
    {
        public const int MaxSaved = 24;
        private const double SquareW = 244, SquareH = 150, StripW = 200, StripH = 14; // wide enough that every field shows three digits (0.1.7)

        private readonly List<string> _saved;
        private readonly Action _savedChanged;
        private readonly Color _original;
        private Color _colour;
        private double _h, _s, _v; // hue in degrees 0-360, saturation and value 0-1; kept apart from _colour so greys keep their hue
        private bool _updating;
        private int _savedSelected = -1;

        private readonly Grid _square;
        private readonly SolidColorBrush _hueBrush = new SolidColorBrush();
        private readonly Grid _marker;
        private readonly Strip _hueStrip, _alphaStrip;
        private readonly GradientStop _alphaFrom = new GradientStop(Colors.Transparent, 0), _alphaTo = new GradientStop(Colors.Black, 1);
        private readonly SolidColorBrush _newBrush = new SolidColorBrush();
        private readonly TextBox _hex, _r, _g, _b, _hh, _ss, _ll, _op;
        private readonly TextBlock _hint;
        private readonly WrapPanel _savedPanel = new WrapPanel { Margin = new Thickness(0, 2, 0, 0) };
        private readonly TextBlock _savedEmpty;
        private readonly StackPanel _savedActions;
        private readonly TextBlock _savedActionsLabel;

        /// <summary>Raised on every change of colour, including while a slider or the square is dragged.</summary>
        public event Action<Color> ColourChanged;

        /// <summary>Raised when a change is finished: mouse-up on the square or a slider, Enter in a field, a screen pick or a saved swatch.</summary>
        public event Action<Color> Committed;

        /// <summary>Raised just before and after the screen eyedropper runs, so a popup host can step out of the way.</summary>
        internal event Action ScreenPickStarting, ScreenPickEnded;

        /// <summary>The window the screen eyedropper hides while it runs when this control isn't inside a window (a Popup's child).</summary>
        internal Window OwnerFallback { get; set; }

        public ColourPicker(Color initial, List<string> saved, Action savedChanged)
        {
            _saved = saved ?? new List<string>();
            _savedChanged = savedChanged;
            _original = initial;
            _colour = initial;
            RgbToHsv(initial, out _h, out _s, out _v);
            Focusable = false;
            AutomationProperties.SetName(this, "Colour picker");

            var root = new StackPanel { Width = SquareW };

            // saturation / value square
            var gradients = new Grid { Width = SquareW, Height = SquareH, ClipToBounds = true };
            gradients.Children.Add(new Rectangle { Fill = _hueBrush, RadiusX = 4, RadiusY = 4 });
            gradients.Children.Add(new Rectangle { RadiusX = 4, RadiusY = 4, Fill = Frozen(new LinearGradientBrush(Color.FromArgb(255, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), new Point(0, 0.5), new Point(1, 0.5))) });
            gradients.Children.Add(new Rectangle { RadiusX = 4, RadiusY = 4, Fill = Frozen(new LinearGradientBrush(Color.FromArgb(0, 0, 0, 0), Color.FromArgb(255, 0, 0, 0), new Point(0.5, 0), new Point(0.5, 1))) });
            _marker = new Grid { Width = 14, Height = 14, IsHitTestVisible = false };
            _marker.Children.Add(new Ellipse { Stroke = Frozen(new SolidColorBrush(Color.FromArgb(0xB0, 0, 0, 0))), StrokeThickness = 1 });
            _marker.Children.Add(new Ellipse { Stroke = Brushes.White, StrokeThickness = 2, Margin = new Thickness(1) });
            var layer = new Canvas { IsHitTestVisible = false };
            layer.Children.Add(_marker);
            _square = new Grid { Width = SquareW, Height = SquareH, Background = Brushes.Transparent, Focusable = true, Cursor = Cursors.Cross, FocusVisualStyle = FocusStyle(), ToolTip = "Drag to pick saturation (left to right) and brightness (top to bottom). Arrow keys nudge; Shift moves further." };
            _square.Children.Add(gradients);
            _square.Children.Add(layer);
            AutomationProperties.SetName(_square, "Saturation and brightness");
            _square.MouseLeftButtonDown += (s, e) => { _square.Focus(); _square.CaptureMouse(); SquareAt(e.GetPosition(_square), false); e.Handled = true; };
            _square.MouseMove += (s, e) => { if (_square.IsMouseCaptured) SquareAt(e.GetPosition(_square), false); };
            _square.MouseLeftButtonUp += (s, e) =>
            {
                if (!_square.IsMouseCaptured) return;
                _square.ReleaseMouseCapture();
                SquareAt(e.GetPosition(_square), true);
                e.Handled = true;
            };
            _square.KeyDown += SquareKey;
            root.Children.Add(_square);

            // hue and opacity sliders beside the old/new chip
            var sliders = new Grid { Margin = new Thickness(0, 10, 0, 0) };
            sliders.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            sliders.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var strips = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var rainbow = new LinearGradientBrush { StartPoint = new Point(0, 0.5), EndPoint = new Point(1, 0.5) };
            for (int i = 0; i <= 6; i++) rainbow.GradientStops.Add(new GradientStop(HsvToRgb(i * 60 % 360, 1, 1, 255), i / 6.0));
            _hueStrip = new Strip("Hue", "Hue: drag or use the arrow keys", Frozen(rainbow), null, 1.0 / 360);
            _hueStrip.Moved += (v, commit) => ApplyHsv(v * 360 >= 360 ? 359.999 : v * 360, _s, _v, _colour.A, null, commit);
            strips.Children.Add(_hueStrip);
            var alphaFill = new LinearGradientBrush { StartPoint = new Point(0, 0.5), EndPoint = new Point(1, 0.5) };
            alphaFill.GradientStops.Add(_alphaFrom); alphaFill.GradientStops.Add(_alphaTo);
            _alphaStrip = new Strip("Opacity", "Opacity: drag or use the arrow keys", alphaFill, Checker, 1.0 / 100) { Margin = new Thickness(0, 10, 0, 0) };
            _alphaStrip.Moved += (v, commit) => ApplyHsv(_h, _s, _v, (byte)Math.Round(Clamp01(v) * 255), null, commit);
            strips.Children.Add(_alphaStrip);
            sliders.Children.Add(strips);

            var chip = new Grid { Width = 36, Height = 38, Margin = new Thickness(8, 0, 0, 0) };
            chip.RowDefinitions.Add(new RowDefinition()); chip.RowDefinitions.Add(new RowDefinition());
            var chipBack = new Border { Background = Checker, CornerRadius = new CornerRadius(5) };
            Grid.SetRowSpan(chipBack, 2);
            chip.Children.Add(chipBack);
            var fresh = new Border { Background = _newBrush, CornerRadius = new CornerRadius(5, 5, 0, 0), ToolTip = "New colour" };
            AutomationProperties.SetName(fresh, "New colour");
            chip.Children.Add(fresh);
            var oldBtn = new Button
            {
                Template = PopupMenu.FlatTemplate(), Padding = new Thickness(0), MinWidth = 0, MinHeight = 0, FocusVisualStyle = FocusStyle(), Cursor = Cursors.Hand,
                HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch,
                Content = new Border { Background = Frozen(new SolidColorBrush(initial)), CornerRadius = new CornerRadius(0, 0, 5, 5), Height = 19 },
                ToolTip = "Original colour " + ImageOps.Hex(initial) + " (click to go back to it)",
            };
            AutomationProperties.SetName(oldBtn, "Go back to the original colour " + ImageOps.Hex(initial));
            oldBtn.Click += (s, e) => ApplyColour(_original, null, true, null);
            Grid.SetRow(oldBtn, 1);
            chip.Children.Add(oldBtn);
            var chipEdge = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5), IsHitTestVisible = false };
            chipEdge.SetResourceReference(Border.BorderBrushProperty, "Nc.Line");
            Grid.SetRowSpan(chipEdge, 2);
            chip.Children.Add(chipEdge);
            Grid.SetColumn(chip, 1);
            sliders.Children.Add(chip);
            root.Children.Add(sliders);

            // fields
            var top = new Grid { Margin = new Thickness(0, 12, 0, 0) };
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _hex = Field("Hex", "Colour code (#RGB, #RRGGBB or #AARRGGBB)", "Colour code: #RGB, #RRGGBB or #AARRGGBB", top, 0, 92, code: true);
            _op = Field("Opacity %", "Opacity in percent", "Opacity, 0 to 100 %", top, 1, 54);
            root.Children.Add(top);
            var rgb = ThreeColumns();
            _r = Field("R", "Red, 0 to 255", "Red, 0 to 255", rgb, 0, 0);
            _g = Field("G", "Green, 0 to 255", "Green, 0 to 255", rgb, 1, 0);
            _b = Field("B", "Blue, 0 to 255", "Blue, 0 to 255", rgb, 2, 0);
            root.Children.Add(rgb);
            var hsl = ThreeColumns();
            _hh = Field("H", "Hue in degrees, 0 to 360", "Hue, 0 to 360 degrees", hsl, 0, 0);
            _ss = Field("S", "Saturation in percent, 0 to 100", "Saturation, 0 to 100 %", hsl, 1, 0);
            _ll = Field("L", "Lightness in percent, 0 to 100", "Lightness, 0 to 100 %", hsl, 2, 0);
            root.Children.Add(hsl);
            _hint = new TextBlock { FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0), Visibility = Visibility.Collapsed };
            _hint.SetResourceReference(TextBlock.ForegroundProperty, "Nc.TextMuted");
            AutomationProperties.SetName(_hint, "Colour field hint");
            AutomationProperties.SetLiveSetting(_hint, AutomationLiveSetting.Polite);
            root.Children.Add(_hint);

            // eyedropper and save
            var actions = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
            var pick = new Button { Content = Icons.WithText(EditorIcons.Screen, "Pick from screen"), ToolTip = "Pick a colour from anywhere on the screen", MinWidth = 0, MinHeight = 28, Padding = new Thickness(8, 0, 8, 0), Margin = new Thickness(0, 0, 6, 0) };
            AutomationProperties.SetName(pick, "Pick from screen");
            pick.Click += (s, e) => PickFromScreen();
            actions.Children.Add(pick);
            var save = new Button { Content = "+ Save", ToolTip = "Save this colour to your saved colours", MinWidth = 0, MinHeight = 28, Padding = new Thickness(10, 0, 10, 0) };
            AutomationProperties.SetName(save, "Save this colour");
            save.Click += (s, e) => SaveCurrent();
            actions.Children.Add(save);
            root.Children.Add(actions);

            // saved colours
            var savedTitle = new TextBlock { Text = "Saved colours", FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 2) };
            savedTitle.SetResourceReference(TextBlock.ForegroundProperty, "Nc.TextMuted");
            root.Children.Add(savedTitle);
            _savedEmpty = new TextBlock { Text = "None yet. Use + Save to keep the current colour here.", FontSize = 11.5, TextWrapping = TextWrapping.Wrap };
            _savedEmpty.SetResourceReference(TextBlock.ForegroundProperty, "Nc.TextMuted");
            root.Children.Add(_savedEmpty);
            AutomationProperties.SetName(_savedPanel, "Saved colours");
            root.Children.Add(_savedPanel);
            _savedActions = new StackPanel { Margin = new Thickness(0, 4, 0, 0), Visibility = Visibility.Collapsed };
            _savedActionsLabel = new TextBlock { FontSize = 11.5, Margin = new Thickness(0, 0, 0, 4) };
            _savedActionsLabel.SetResourceReference(TextBlock.ForegroundProperty, "Nc.TextMuted");
            _savedActions.Children.Add(_savedActionsLabel);
            var actionRow = new WrapPanel();
            actionRow.Children.Add(SmallButton("Move left", "Move this saved colour one place left", () => { if (MoveSaved(_savedSelected, -1)) FocusSaved(_savedSelected); }));
            actionRow.Children.Add(SmallButton("Move right", "Move this saved colour one place right", () => { if (MoveSaved(_savedSelected, 1)) FocusSaved(_savedSelected); }));
            actionRow.Children.Add(SmallButton("Remove", "Remove this saved colour", () => RemoveSaved(_savedSelected)));
            actionRow.Children.Add(SmallButton("Done", "Close these saved colour actions", () => { int i = _savedSelected; _savedSelected = -1; BuildSaved(); FocusSaved(i); }));
            _savedActions.Children.Add(actionRow);
            root.Children.Add(_savedActions);

            Content = root;
            BuildSaved();
            Refresh(null);
        }

        // ---------- public surface ----------

        /// <summary>The colour shown. Setting it updates every part of the picker without raising events.</summary>
        public Color Colour
        {
            get => _colour;
            set
            {
                double h, s, v;
                RgbToHsv(value, out h, out s, out v);
                if (s <= 0 || v <= 0) h = _h;
                if (v <= 0) s = _s;
                _h = h; _s = s; _v = v; _colour = value;
                SetHint(null);
                Refresh(null);
            }
        }

        /// <summary>The colour the picker opened with (bottom half of the preview chip).</summary>
        public Color OriginalColour => _original;

        internal TextBox HexBox => _hex;

        /// <summary>Test hook: every field with the widest text it can hold.</summary>
        internal IEnumerable<KeyValuePair<TextBox, string>> FieldsWithWidestText => new[]
        {
            new KeyValuePair<TextBox, string>(_hex, "#FFFFFFFF"), new KeyValuePair<TextBox, string>(_op, "100"),
            new KeyValuePair<TextBox, string>(_r, "255"), new KeyValuePair<TextBox, string>(_g, "255"), new KeyValuePair<TextBox, string>(_b, "255"),
            new KeyValuePair<TextBox, string>(_hh, "360"), new KeyValuePair<TextBox, string>(_ss, "100"), new KeyValuePair<TextBox, string>(_ll, "100"),
        };
        internal string HexText => _hex.Text;
        internal string HintText => _hint.Visibility == Visibility.Visible ? _hint.Text : "";
        internal IReadOnlyList<string> Saved => _saved;

        /// <summary>Moves keyboard focus to the saturation/value square.</summary>
        internal void FocusFirst() => _square.Focus();

        /// <summary>Adds the current colour to the saved colours (newest last). False when it's already there or the list is full.</summary>
        internal bool SaveCurrent()
        {
            string hex = ImageOps.Hex(_colour);
            for (int i = 0; i < _saved.Count; i++)
            {
                Color c;
                if (string.Equals(_saved[i], hex, StringComparison.OrdinalIgnoreCase) || (TryParseHex(_saved[i], out c) && c == _colour))
                {
                    SetHint(hex + " is already saved.");
                    return false;
                }
            }
            if (_saved.Count >= MaxSaved)
            {
                SetHint("You can keep up to " + MaxSaved + " saved colours. Right-click one to remove it first.");
                return false;
            }
            _saved.Add(hex);
            SetHint(null);
            BuildSaved();
            _savedChanged?.Invoke();
            return true;
        }

        internal bool RemoveSaved(int index)
        {
            if (index < 0 || index >= _saved.Count) return false;
            _saved.RemoveAt(index);
            _savedSelected = -1;
            BuildSaved();
            _savedChanged?.Invoke();
            return true;
        }

        internal bool MoveSaved(int index, int delta)
        {
            int to = index + delta;
            if (index < 0 || index >= _saved.Count || to < 0 || to >= _saved.Count || delta == 0) return false;
            string item = _saved[index];
            _saved.RemoveAt(index);
            _saved.Insert(to, item);
            if (_savedSelected == index) _savedSelected = to;
            BuildSaved();
            _savedChanged?.Invoke();
            return true;
        }

        // ---------- colour maths (pure, testable) ----------

        /// <summary>RGB to HSV: hue in degrees 0-360, saturation and value 0-1. Alpha is ignored.</summary>
        internal static void RgbToHsv(Color c, out double h, out double s, out double v)
        {
            double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
            double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
            h = HueOf(r, g, b, max, d);
            s = max <= 0 ? 0 : d / max;
            v = max;
        }

        /// <summary>HSV (hue degrees, saturation and value 0-1) to a colour with the given alpha.</summary>
        internal static Color HsvToRgb(double h, double s, double v, byte a)
        {
            s = Clamp01(s); v = Clamp01(v);
            double c = v * s;
            return FromChroma(h, c, v - c, a);
        }

        /// <summary>RGB to HSL: hue in degrees 0-360, saturation and lightness 0-1. Alpha is ignored.</summary>
        internal static void RgbToHsl(Color c, out double h, out double s, out double l)
        {
            double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
            double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
            h = HueOf(r, g, b, max, d);
            l = (max + min) / 2;
            double den = 1 - Math.Abs(2 * l - 1);
            s = d <= 0 || den <= 0 ? 0 : Clamp01(d / den);
        }

        /// <summary>HSL (hue degrees, saturation and lightness 0-1) to a colour with the given alpha.</summary>
        internal static Color HslToRgb(double h, double s, double l, byte a)
        {
            s = Clamp01(s); l = Clamp01(l);
            double c = (1 - Math.Abs(2 * l - 1)) * s;
            return FromChroma(h, c, l - c / 2, a);
        }

        /// <summary>Parses #RGB, #RRGGBB or #AARRGGBB (the # is optional). 3- and 6-digit forms are opaque.</summary>
        internal static bool TryParseHex(string text, out Color colour)
        {
            colour = Colors.Transparent;
            if (string.IsNullOrWhiteSpace(text)) return false;
            string t = text.Trim();
            if (t.StartsWith("#", StringComparison.Ordinal)) t = t.Substring(1);
            if (t.Length != 3 && t.Length != 6 && t.Length != 8) return false;
            foreach (char ch in t) if (!Uri.IsHexDigit(ch)) return false;
            if (t.Length == 3) t = new string(new[] { t[0], t[0], t[1], t[1], t[2], t[2] });
            if (t.Length == 6) t = "FF" + t;
            uint v = uint.Parse(t, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            colour = Color.FromArgb((byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v);
            return true;
        }

        private static double HueOf(double r, double g, double b, double max, double d)
        {
            if (d <= 0) return 0;
            double h;
            if (max == r) h = (g - b) / d;
            else if (max == g) h = (b - r) / d + 2;
            else h = (r - g) / d + 4;
            h *= 60;
            if (h < 0) h += 360;
            return h >= 360 ? h - 360 : h;
        }

        private static Color FromChroma(double h, double c, double m, byte a)
        {
            h = WrapHue(h);
            double hp = h / 60, x = c * (1 - Math.Abs(hp % 2 - 1));
            double r, g, b;
            if (hp < 1) { r = c; g = x; b = 0; }
            else if (hp < 2) { r = x; g = c; b = 0; }
            else if (hp < 3) { r = 0; g = c; b = x; }
            else if (hp < 4) { r = 0; g = x; b = c; }
            else if (hp < 5) { r = x; g = 0; b = c; }
            else { r = c; g = 0; b = x; }
            return Color.FromArgb(a, ToByte(r + m), ToByte(g + m), ToByte(b + m));
        }

        private static byte ToByte(double v) => (byte)Math.Max(0, Math.Min(255, Math.Round(v * 255)));
        private static double Clamp01(double v) => double.IsNaN(v) ? 0 : Math.Max(0, Math.Min(1, v));
        private static double WrapHue(double h)
        {
            if (double.IsNaN(h) || double.IsInfinity(h)) return 0;
            h %= 360;
            return h < 0 ? h + 360 : h;
        }

        // ---------- applying changes ----------

        private void ApplyHsv(double h, double s, double v, byte a, TextBox source, bool commit)
        {
            _h = WrapHue(h); _s = Clamp01(s); _v = Clamp01(v);
            Apply(HsvToRgb(_h, _s, _v, a), source, commit);
        }

        /// <summary>Takes a colour from a field, a pick or a swatch. Greys and black keep the hue (and black the saturation) already shown.</summary>
        private void ApplyColour(Color c, TextBox source, bool commit, double? hue)
        {
            double h, s, v;
            RgbToHsv(c, out h, out s, out v);
            if (hue.HasValue) h = WrapHue(hue.Value);
            else if (s <= 0 || v <= 0) h = _h;
            if (v <= 0) s = _s;
            _h = h; _s = s; _v = v;
            Apply(c, source, commit);
        }

        private void Apply(Color c, TextBox source, bool commit)
        {
            bool changed = c != _colour;
            _colour = c;
            Refresh(source);
            if (changed) ColourChanged?.Invoke(c);
            if (commit) Committed?.Invoke(c);
        }

        /// <summary>Redraws the square, sliders and chip and rewrites every field but <paramref name="except"/> (the one being typed in).</summary>
        private void Refresh(TextBox except)
        {
            _updating = true;
            try
            {
                var c = _colour;
                _hueBrush.Color = HsvToRgb(_h, 1, 1, 255);
                Canvas.SetLeft(_marker, _s * SquareW - _marker.Width / 2);
                Canvas.SetTop(_marker, (1 - _v) * SquareH - _marker.Height / 2);
                _hueStrip.Value = _h / 360;
                _alphaStrip.Value = c.A / 255.0;
                _alphaFrom.Color = Color.FromArgb(0, c.R, c.G, c.B);
                _alphaTo.Color = Color.FromArgb(255, c.R, c.G, c.B);
                _newBrush.Color = c;
                double hh, ss, ll;
                RgbToHsl(c, out hh, out ss, out ll);
                if (ss <= 0) hh = _h;
                int op = (int)Math.Round(c.A * 100 / 255.0);
                Set(_hex, ImageOps.Hex(c), except);
                Set(_r, c.R.ToString(CultureInfo.InvariantCulture), except);
                Set(_g, c.G.ToString(CultureInfo.InvariantCulture), except);
                Set(_b, c.B.ToString(CultureInfo.InvariantCulture), except);
                Set(_hh, ((int)Math.Round(_h) % 360).ToString(CultureInfo.InvariantCulture), except);
                Set(_ss, ((int)Math.Round(ss * 100)).ToString(CultureInfo.InvariantCulture), except);
                Set(_ll, ((int)Math.Round(ll * 100)).ToString(CultureInfo.InvariantCulture), except);
                Set(_op, op.ToString(CultureInfo.InvariantCulture), except);
                AutomationProperties.SetItemStatus(_square, "Saturation " + (int)Math.Round(_s * 100) + " %, brightness " + (int)Math.Round(_v * 100) + " %");
                AutomationProperties.SetItemStatus(_hueStrip, (int)Math.Round(_h) % 360 + " degrees");
                AutomationProperties.SetItemStatus(_alphaStrip, op + " %");
            }
            finally { _updating = false; }
        }

        private static void Set(TextBox box, string text, TextBox except)
        {
            if (box == null || box == except || box.Text == text) return;
            box.Text = text;
        }

        private void SetHint(string text)
        {
            _hint.Text = text ?? "";
            _hint.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
        }

        // ---------- square ----------

        private void SquareAt(Point p, bool commit)
        {
            ApplyHsv(_h, Clamp01(p.X / SquareW), 1 - Clamp01(p.Y / SquareH), _colour.A, null, commit);
        }

        private void SquareKey(object sender, KeyEventArgs e)
        {
            double step = (Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? 0.1 : 0.01;
            double s = _s, v = _v;
            switch (e.Key)
            {
                case Key.Left: s -= step; break;
                case Key.Right: s += step; break;
                case Key.Up: v += step; break;
                case Key.Down: v -= step; break;
                case Key.Home: s = 0; break;
                case Key.End: s = 1; break;
                case Key.PageUp: v = 1; break;
                case Key.PageDown: v = 0; break;
                default: return;
            }
            ApplyHsv(_h, s, v, _colour.A, null, true);
            e.Handled = true;
        }

        // ---------- fields ----------

        private static Grid ThreeColumns()
        {
            var g = new Grid { Margin = new Thickness(0, 6, 0, 0) };
            for (int i = 0; i < 3; i++) g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            return g;
        }

        private TextBox Field(string label, string automationName, string tip, Grid host, int column, double width, bool code = false)
        {
            var dock = new DockPanel { Margin = new Thickness(column == 0 ? 0 : 6, 0, 0, 0) };
            var t = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0), FontSize = 11.5 };
            t.SetResourceReference(TextBlock.ForegroundProperty, "Nc.TextMuted");
            DockPanel.SetDock(t, Dock.Left);
            dock.Children.Add(t);
            var box = new TextBox { ToolTip = tip, VerticalContentAlignment = VerticalAlignment.Center, MinWidth = 0 };
            if (width > 0) box.Width = width;
            if (code)
            {
                var font = Application.Current?.TryFindResource("CodeFont") as FontFamily;
                if (font != null) box.FontFamily = font;
            }
            AutomationProperties.SetName(box, automationName);
            AutomationProperties.SetLabeledBy(box, t);
            box.TextChanged += (s, e) => FieldChanged(box);
            box.KeyDown += (s, e) =>
            {
                if (e.Key != Key.Enter) return;
                string error;
                if (TryApplyField(box, true, out error)) { SetHint(null); Refresh(null); box.SelectAll(); }
                else SetHint(error);
                e.Handled = true;
            };
            box.GotKeyboardFocus += (s, e) => box.SelectAll();
            box.LostKeyboardFocus += (s, e) => { if (!_updating) { Refresh(null); SetHint(null); } };
            dock.Children.Add(box);
            Grid.SetColumn(dock, column);
            host.Children.Add(dock);
            return box;
        }

        private void FieldChanged(TextBox box)
        {
            if (_updating) return;
            string error;
            SetHint(TryApplyField(box, false, out error) ? null : error);
        }

        private bool TryApplyField(TextBox box, bool commit, out string error)
        {
            error = null;
            if (box == _hex)
            {
                Color c;
                if (!TryParseHex(box.Text, out c)) { error = "Type a colour code like #1765C5, #F80 or #801765C5."; return false; }
                string digits = box.Text.Trim().TrimStart('#');
                if (digits.Length != 8) c.A = _colour.A; // a code without alpha keeps the opacity already set
                ApplyColour(c, box, commit, null);
                return true;
            }
            if (box == _r || box == _g || box == _b)
            {
                double r, g, b;
                if (!Number(_r, "R", 0, 255, out r, out error) || !Number(_g, "G", 0, 255, out g, out error) || !Number(_b, "B", 0, 255, out b, out error)) return false;
                ApplyColour(Color.FromArgb(_colour.A, (byte)Math.Round(r), (byte)Math.Round(g), (byte)Math.Round(b)), box, commit, null);
                return true;
            }
            if (box == _hh || box == _ss || box == _ll)
            {
                double h, s, l;
                if (!Number(_hh, "H", 0, 360, out h, out error) || !Number(_ss, "S", 0, 100, out s, out error) || !Number(_ll, "L", 0, 100, out l, out error)) return false;
                ApplyColour(HslToRgb(h, s / 100, l / 100, _colour.A), box, commit, h);
                return true;
            }
            if (box == _op)
            {
                double p;
                if (!Number(_op, "Opacity", 0, 100, out p, out error)) return false;
                ApplyHsv(_h, _s, _v, (byte)Math.Round(p * 255 / 100), box, commit);
                return true;
            }
            return false;
        }

        private static bool Number(TextBox box, string name, double min, double max, out double value, out string error)
        {
            error = null;
            string t = (box.Text ?? "").Trim().TrimEnd('%', '°').Trim();
            if (!double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && !double.TryParse(t, NumberStyles.Float, CultureInfo.CurrentCulture, out value))
            {
                error = name + " needs a number from " + min + " to " + max + ".";
                return false;
            }
            if (double.IsNaN(value) || value < min || value > max)
            {
                error = name + " goes from " + min + " to " + max + ".";
                return false;
            }
            return true;
        }

        // ---------- eyedropper ----------

        private void PickFromScreen()
        {
            Color? picked = null;
            ScreenPickStarting?.Invoke();
            try { picked = ScreenColorPicker.Pick(Window.GetWindow(this) ?? OwnerFallback); }
            finally { ScreenPickEnded?.Invoke(); }
            if (picked.HasValue)
            {
                SetHint(null);
                ApplyColour(picked.Value, null, true, null);
            }
        }

        // ---------- saved colours ----------

        private void BuildSaved()
        {
            _savedPanel.Children.Clear();
            if (_savedSelected >= _saved.Count) _savedSelected = -1;
            for (int i = 0; i < _saved.Count; i++)
            {
                Color c;
                if (!TryParseHex(_saved[i], out c)) continue;
                int index = i;
                var chip = new Grid { Width = 20, Height = 20 };
                chip.Children.Add(new Border { Background = Checker, CornerRadius = new CornerRadius(4) });
                var face = new Border { Background = Frozen(new SolidColorBrush(c)), CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1) };
                face.SetResourceReference(Border.BorderBrushProperty, "Nc.Line");
                chip.Children.Add(face);
                var ring = new Border { Child = chip, Padding = new Thickness(1), BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(6), BorderBrush = Brushes.Transparent };
                if (index == _savedSelected) ring.SetResourceReference(Border.BorderBrushProperty, "Nc.AccentText");
                string hex = ImageOps.Hex(c);
                var b = new Button
                {
                    Content = ring, Template = PopupMenu.FlatTemplate(), Padding = new Thickness(0), Margin = new Thickness(0, 0, 2, 2), MinWidth = 0, MinHeight = 0,
                    Cursor = Cursors.Hand, FocusVisualStyle = FocusStyle(), Tag = index,
                    ToolTip = hex + "\nClick to use · Right-click (or the Menu key) to move or remove",
                };
                AutomationProperties.SetName(b, "Saved colour " + hex);
                AutomationProperties.SetHelpText(b, "Press Enter to use it, the Menu key or Shift+F10 to move or remove it, Delete to remove it.");
                b.Click += (s, e) => { SetHint(null); ApplyColour(c, null, true, null); };
                b.MouseRightButtonUp += (s, e) => { ShowSavedActions(index); e.Handled = true; };
                b.KeyDown += (s, e) =>
                {
                    bool menu = e.Key == Key.Apps || (e.SystemKey == Key.F10 && (Keyboard.Modifiers & ModifierKeys.Shift) != 0);
                    if (menu) { ShowSavedActions(index); e.Handled = true; }
                    else if (e.Key == Key.Delete) { RemoveSaved(index); FocusSaved(Math.Min(index, _saved.Count - 1)); e.Handled = true; }
                };
                _savedPanel.Children.Add(b);
            }
            _savedEmpty.Visibility = _saved.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            _savedPanel.Visibility = _saved.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            if (_savedSelected >= 0)
            {
                Color sel;
                _savedActionsLabel.Text = "Saved colour " + (TryParseHex(_saved[_savedSelected], out sel) ? ImageOps.Hex(sel) : _saved[_savedSelected]) + ":";
                _savedActions.Visibility = Visibility.Visible;
            }
            else _savedActions.Visibility = Visibility.Collapsed;
        }

        private void ShowSavedActions(int index)
        {
            if (index < 0 || index >= _saved.Count) return;
            _savedSelected = index;
            BuildSaved();
            var first = (_savedActions.Children[1] as Panel)?.Children[0] as UIElement;
            if (first != null) Dispatcher.BeginInvoke(new Action(() => first.Focus()), System.Windows.Threading.DispatcherPriority.Input);
        }

        private void FocusSaved(int index)
        {
            foreach (var child in _savedPanel.Children)
                if (child is Button b && b.Tag is int i && i == index)
                {
                    Dispatcher.BeginInvoke(new Action(() => b.Focus()), System.Windows.Threading.DispatcherPriority.Input);
                    return;
                }
        }

        private Button SmallButton(string text, string tip, Action click)
        {
            var b = new Button { Content = text, ToolTip = tip, MinWidth = 0, MinHeight = 26, Padding = new Thickness(8, 0, 8, 0), Margin = new Thickness(0, 0, 4, 4) };
            AutomationProperties.SetName(b, tip);
            b.Click += (s, e) => click();
            return b;
        }

        // ---------- shared drawing ----------

        private static Brush _checker;

        /// <summary>The grey checkerboard drawn behind translucent colours.</summary>
        internal static Brush Checker
        {
            get
            {
                if (_checker != null) return _checker;
                var group = new DrawingGroup();
                group.Children.Add(new GeometryDrawing(Frozen(new SolidColorBrush(Color.FromRgb(0xFF, 0xFF, 0xFF))), null, new RectangleGeometry(new Rect(0, 0, 8, 8))));
                var dark = Frozen(new SolidColorBrush(Color.FromRgb(0xC8, 0xCD, 0xD4)));
                group.Children.Add(new GeometryDrawing(dark, null, new RectangleGeometry(new Rect(0, 0, 4, 4))));
                group.Children.Add(new GeometryDrawing(dark, null, new RectangleGeometry(new Rect(4, 4, 4, 4))));
                var brush = new DrawingBrush(group) { TileMode = TileMode.Tile, Viewport = new Rect(0, 0, 8, 8), ViewportUnits = BrushMappingMode.Absolute, Stretch = Stretch.None };
                brush.Freeze();
                return _checker = brush;
            }
        }

        private static T Frozen<T>(T f) where T : Freezable
        {
            if (f.CanFreeze) f.Freeze();
            return f;
        }

        private static Style FocusStyle() => Application.Current?.TryFindResource("Nc.Focus") as Style;

        /// <summary>A horizontal 0-1 slider drawn over a brush, with a thumb, mouse dragging and arrow keys.</summary>
        private sealed class Strip : Border
        {
            private readonly Border _thumb;
            private readonly double _step;
            private double _value;

            /// <summary>Value 0-1 and whether the gesture is finished (mouse-up or a key press).</summary>
            public event Action<double, bool> Moved;

            public Strip(string name, string tip, Brush fill, Brush under, double step)
            {
                _step = step;
                Width = StripW; Height = StripH; Focusable = true; Cursor = Cursors.Hand; Background = Brushes.Transparent;
                FocusVisualStyle = FocusStyle(); ToolTip = tip;
                AutomationProperties.SetName(this, name);
                AutomationProperties.SetHelpText(this, "Left and right arrows change it; Shift moves further; Home and End go to the ends.");
                var grid = new Grid();
                if (under != null) grid.Children.Add(new Border { Background = under, CornerRadius = new CornerRadius(3) });
                var face = new Border { Background = fill, CornerRadius = new CornerRadius(3), BorderThickness = new Thickness(1) };
                face.SetResourceReference(Border.BorderBrushProperty, "Nc.Line");
                grid.Children.Add(face);
                var layer = new Canvas { IsHitTestVisible = false };
                _thumb = new Border
                {
                    Width = 10, Height = StripH + 6, CornerRadius = new CornerRadius(3), BorderThickness = new Thickness(1),
                    BorderBrush = Frozen(new SolidColorBrush(Color.FromArgb(0xB0, 0, 0, 0))),
                    Child = new Border { BorderThickness = new Thickness(2), BorderBrush = Brushes.White, CornerRadius = new CornerRadius(2) },
                };
                Canvas.SetTop(_thumb, -3);
                layer.Children.Add(_thumb);
                grid.Children.Add(layer);
                Child = grid;
                MouseLeftButtonDown += (s, e) => { Focus(); CaptureMouse(); Drag(e.GetPosition(this).X, false); e.Handled = true; };
                MouseMove += (s, e) => { if (IsMouseCaptured) Drag(e.GetPosition(this).X, false); };
                MouseLeftButtonUp += (s, e) =>
                {
                    if (!IsMouseCaptured) return;
                    ReleaseMouseCapture();
                    Drag(e.GetPosition(this).X, true);
                    e.Handled = true;
                };
                KeyDown += OnKey;
            }

            public double Value
            {
                get => _value;
                set { _value = Clamp01(value); Canvas.SetLeft(_thumb, _value * StripW - _thumb.Width / 2); }
            }

            private void Drag(double x, bool commit)
            {
                Value = x / StripW;
                Moved?.Invoke(_value, commit);
            }

            private void OnKey(object sender, KeyEventArgs e)
            {
                double step = _step * ((Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? 10 : 1);
                double v = _value;
                switch (e.Key)
                {
                    case Key.Left: case Key.Down: v -= step; break;
                    case Key.Right: case Key.Up: v += step; break;
                    case Key.PageDown: v -= _step * 10; break;
                    case Key.PageUp: v += _step * 10; break;
                    case Key.Home: v = 0; break;
                    case Key.End: v = 1; break;
                    default: return;
                }
                Value = v;
                Moved?.Invoke(_value, true);
                e.Handled = true;
            }
        }
    }

    /// <summary>Shows a <see cref="ColourPicker"/> in a themed popup under an anchor control.</summary>
    internal static class ColourPickerPopup
    {
        /// <summary>The picker most recently opened (for the self-test).</summary>
        internal static ColourPicker LastOpened { get; private set; }

        /// <summary>
        /// Opens the picker below <paramref name="anchor"/>. Every change calls <paramref name="preview"/>; finished changes call <paramref name="commit"/>.
        /// Esc closes and calls preview(initial) to revert. Clicking away keeps the colour, committing it if the last change wasn't committed yet.
        /// </summary>
        public static void Show(FrameworkElement anchor, Color initial, List<string> saved, Action savedChanged, Action<Color> preview, Action<Color> commit, Action closed = null)
        {
            var picker = new ColourPicker(initial, saved, savedChanged) { OwnerFallback = anchor != null ? Window.GetWindow(anchor) : null };
            var card = new Border { Child = picker };
            if (Application.Current?.TryFindResource("Nc.Card") is Style cardStyle) card.Style = cardStyle;
            card.Padding = new Thickness(12);
            card.Margin = new Thickness(0, 0, 8, 8);
            card.Effect = new DropShadowEffect { BlurRadius = 10, ShadowDepth = 2, Opacity = 0.35 };
            card.SetResourceReference(Border.BackgroundProperty, "Nc.Panel");
            card.SetResourceReference(Border.BorderBrushProperty, "Nc.Line");
            card.SetResourceReference(TextElement.ForegroundProperty, "Nc.Text");
            if (Application.Current?.TryFindResource("UiFont") is FontFamily font) TextElement.SetFontFamily(card, font);
            TextElement.SetFontSize(card, 13);

            var popup = new Popup { Child = card, PlacementTarget = anchor, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true };
            bool cancelled = false, stepAside = false;
            Color lastCommitted = initial;
            picker.ColourChanged += c => preview?.Invoke(c);
            picker.Committed += c => { lastCommitted = c; commit?.Invoke(c); };
            picker.ScreenPickStarting += () => { stepAside = true; popup.IsOpen = false; };
            picker.ScreenPickEnded += () => { popup.IsOpen = true; };
            card.PreviewKeyDown += (s, e) =>
            {
                if (e.Key != Key.Escape) return;
                cancelled = true;
                popup.IsOpen = false;
                preview?.Invoke(initial);
                anchor?.Focus();
                e.Handled = true;
            };
            popup.Opened += (s, e) =>
            {
                stepAside = false;
                picker.Dispatcher.BeginInvoke(new Action(picker.FocusFirst), System.Windows.Threading.DispatcherPriority.Input);
            };
            popup.Closed += (s, e) =>
            {
                if (stepAside) return;
                if (!cancelled)
                {
                    var c = picker.Colour;
                    if (c != lastCommitted) { lastCommitted = c; commit?.Invoke(c); }
                }
                closed?.Invoke();
            };
            LastOpened = picker;
            popup.IsOpen = true;
        }
    }
}
