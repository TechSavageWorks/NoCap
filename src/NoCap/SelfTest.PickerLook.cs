using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using NoCap.Capture;
using NoCap.Themes;
using Drawing = System.Drawing;

namespace NoCap
{
    // The capture selector's look (Capture/PickerLook.cs): defaults, themes, what the picker draws, and Settings > Capture > Capture look.
    internal static partial class SelfTest
    {
        private static void TestPickerLook()
        {
            // the usual look is v0.1.50's
            var usual = new PickerLook();
            Check(usual.Outline.ToArgb() == Drawing.Color.FromArgb(0x08, 0xB9, 0xF2).ToArgb() && usual.OutlinePx == 2 && usual.OutlineStyle == "Solid"
                && usual.ShowCrosshair && usual.CrossStyle == "Dashed" && usual.DimAlpha == 120 && usual.Zoom == 8 && usual.Cells == 15 && usual.ShowLabel,
                "an empty look is the usual NoCap blue: 2 px solid outline, dashed crosshair, 47% dimming, 15 x 8 magnifier");

            // settings: an older file has no look; a partial one fills the rest with the usual; unknown fields survive
            var old = AppSettings.FromJson("{\"Theme\":\"Dark\"}");
            Check(old.PickerLook == null && new PickerPaint(old.PickerLook).Look.SameAs(usual), "settings from an older version give the usual look");
            var partial = AppSettings.FromJson("{\"PickerLook\":{\"OutlineColour\":\"#FF0000\",\"OutlineWidth\":6,\"FutureField\":3}}");
            Check(partial.PickerLook != null && partial.PickerLook.Outline.R == 255 && partial.PickerLook.OutlinePx == 6 && partial.PickerLook.DimAlpha == 120,
                "a look with only some parts set keeps the usual for the rest");
            var round = AppSettings.FromJson(SettingsJson(partial));
            Check(SettingsJson(round).Contains("FutureField"), "a newer version's look fields survive a save by this one");
            Check(new PickerLook { OutlineWidth = 99, DimOpacity = -5, MagnifierCells = 12, OutlineLine = "wavy" }.OutlinePx == 12
                && new PickerLook { DimOpacity = -5 }.DimAlpha == 0 && new PickerLook { MagnifierCells = 12 }.Cells == 13 && new PickerLook { OutlineLine = "wavy" }.OutlineStyle == "Solid",
                "out-of-range values are held to what the picker can draw");

            // the magnifier's crosshair: on by default, edge to edge through the middle pixel, the middle pixel itself left clear
            Check(usual.MagCross && !new PickerLook { MagnifierCrosshair = false }.SameAs(usual), "the magnifier crosshair is on by default and is part of the look");
            using (var grey = new Drawing.Bitmap(64, 64))
            {
                using (var gg = Drawing.Graphics.FromImage(grey)) gg.Clear(Drawing.Color.FromArgb(128, 128, 128));
                Drawing.Color MagAt(bool cross, int x, int y)
                {
                    using (var paint = new PickerPaint(new PickerLook { MagnifierCrosshair = cross, MagnifierGrid = false, LabelOpacity = 100 }))
                    using (var bmp = new Drawing.Bitmap(paint.MagSize, paint.MagSize + PickerPaint.MagInfo))
                    {
                        using (var g = Drawing.Graphics.FromImage(bmp))
                            paint.DrawMagnifier(g, new Drawing.Rectangle(0, 0, bmp.Width, bmp.Height), grey, new Drawing.Point(32, 32), Drawing.Color.Gray, "32, 32");
                        int mid = paint.MagCells / 2 * paint.MagZoom + paint.MagZoom / 2;
                        return bmp.GetPixel(x < 0 ? mid : x, y < 0 ? mid : y);
                    }
                }
                var usualOutline = usual.Outline;
                bool onEdges = new[] { MagAt(true, -1, 2), MagAt(true, 2, -1), MagAt(true, -1, 115), MagAt(true, 115, -1) }.All(c => Near(c, usualOutline));
                bool offEdges = new[] { MagAt(false, -1, 2), MagAt(false, 2, -1) }.All(c => Near(c, Drawing.Color.Gray));
                Check(onEdges && offEdges, "the magnifier crosshair reaches every edge through the middle pixel, and goes when turned off");
                Check(Near(MagAt(true, -1, -1), Drawing.Color.Gray), "the magnifier crosshair leaves the middle pixel itself clear (" + PickerLook.Hex(MagAt(true, -1, -1)) + ")");
            }

            // themes: distinct, and each draws
            var keys = PickerLook.BuiltIn.Select(b => b.Value.Key).ToList();
            Check(PickerLook.BuiltIn.Count >= 8 && keys.Distinct().Count() == keys.Count, PickerLook.BuiltIn.Count + " built-in themes, all different");
            Check(PickerLook.BuiltIn[0].Key == PickerLook.UsualName && PickerLook.BuiltIn[0].Value.SameAs(usual), "the first theme is the usual look");
            string images = Path.Combine(_dir, "images");
            Directory.CreateDirectory(images);
            foreach (var b in PickerLook.BuiltIn)
                using (var bmp = PickerPaint.Preview(b.Value, magnifier: true))
                {
                    // the sample selection's left edge: a 1 px line may land on the pixel either side of the edge column
                    int ex = bmp.Width * 30 / 100, ey = bmp.Height * 34 / 100 + bmp.Height * 20 / 100;
                    var seen = new[] { -1, 0, 1 }.Select(d => bmp.GetPixel(ex + d, ey)).ToList();
                    Check(seen.Any(c => Near(c, b.Value.Outline)) || b.Value.OutlineStyle != "Solid",
                        "theme '" + b.Key + "' draws its outline in its colour (" + string.Join(", ", seen.Select(PickerLook.Hex)) + ")");
                }

            // the picker draws the look it's given
            const int W = 1200, H = 800;
            using (var frozen = Gradient(W, H))
            {
                var bold = new PickerLook
                {
                    OutlineColour = "#FF0000", OutlineWidth = 8, OutlineContrast = true, Handles = true, Crosshair = false,
                    DimColour = "#FFFFFF", DimOpacity = 0, Label = false, Cursor = "Arrow",
                };
                using (var picker = new RegionSelector(frozen, new Drawing.Rectangle(0, 0, W, H), showMagnifier: false, look: bold) { UseAutomation = false })
                {
                    picker.TestMove(new Drawing.Point(600, 400));
                    picker.Compose(new[] { new Drawing.Rectangle(0, 0, W, H) });
                    var outside = new Drawing.Point(50, 700);
                    Check(picker.BackPixel(outside.X, outside.Y).ToArgb() == frozen.GetPixel(outside.X, outside.Y).ToArgb(), "0% dimming leaves the screen as it is");
                    Check(picker.Cursor == System.Windows.Forms.Cursors.Arrow, "the pointer follows the look (arrow)");
                }
                using (var sample = new Drawing.Bitmap(40, 40))
                using (var graphics = Drawing.Graphics.FromImage(sample))
                using (var hidden = new PickerPaint(bold))
                using (var shown = new PickerPaint(new PickerLook { Crosshair = true, CrosshairLine = "Solid",
                    CrosshairColour = "#FF0000", CrosshairWidth = 3, CrosshairOpacity = 100 }))
                {
                    var pointer = new Drawing.Point(20, 20);
                    graphics.Clear(Drawing.Color.White);
                    hidden.DrawCrosshair(graphics, pointer, new System.Drawing.Rectangle(0, 0, sample.Width, sample.Height));
                    bool blank = sample.GetPixel(20, 5).ToArgb() == Drawing.Color.White.ToArgb() &&
                        sample.GetPixel(5, 20).ToArgb() == Drawing.Color.White.ToArgb();
                    shown.DrawCrosshair(graphics, pointer, new System.Drawing.Rectangle(0, 0, sample.Width, sample.Height));
                    Check(blank && sample.GetPixel(20, 5).G < 100 && sample.GetPixel(5, 20).G < 100,
                        "both crosshair lines are absent when off and visible when on");
                }
                var dim = new PickerLook { DimColour = "#FF0000", DimOpacity = 90 };
                using (var picker = new RegionSelector(frozen, new Drawing.Rectangle(0, 0, W, H), showMagnifier: false, look: dim) { UseAutomation = false })
                {
                    picker.TestMove(new Drawing.Point(600, 400));
                    picker.Compose(new[] { new Drawing.Rectangle(0, 0, W, H) });
                    var p = picker.BackPixel(40, 760);
                    Check(p.R > 200 && p.G < 60, "the dimming takes the look's colour and strength (" + PickerLook.Hex(p) + ")");
                }

                // thick lines leave no trails: partial frames match a full redraw
                foreach (var look in new[] { PickerLook.FindBuiltIn("Orange, big and bold"), PickerLook.FindBuiltIn("High contrast"),
                    new PickerLook { OutlineWidth = 12, OutlineContrast = true, Handles = true, CrosshairWidth = 6, LabelSize = 16, MagnifierZoom = 16, MagnifierCells = 31 } })
                    using (var picker = new RegionSelector(frozen, new Drawing.Rectangle(0, 0, W, H), showMagnifier: true, look: look) { UseAutomation = false })
                    {
                        var full = new[] { new Drawing.Rectangle(0, 0, W, H) };
                        picker.Compose(full);
                        picker.TestDirty = new List<Drawing.Rectangle>();
                        var rnd = new Random(11);
                        var pts = new List<Drawing.Point>();
                        for (int i = 0; i < 120; i++)
                        {
                            var p = new Drawing.Point(40 + rnd.Next(W - 80), 40 + rnd.Next(H - 80));
                            pts.Add(p);
                            picker.TestDirty.Clear();
                            picker.TestMove(p);
                            picker.Compose(picker.TestDirty);
                        }
                        // sample everywhere, and closely round each place the pointer (and the crosshair) has been
                        var samples = Enumerable.Range(0, 3000).Select(_ => new Drawing.Point(rnd.Next(W), rnd.Next(H))).ToList();
                        foreach (var p in pts) for (int d = -8; d <= 8; d++) { samples.Add(new Drawing.Point(Math.Max(0, Math.Min(W - 1, p.X + d)), p.Y)); samples.Add(new Drawing.Point(p.X, Math.Max(0, Math.Min(H - 1, p.Y + d)))); }
                        var partialPx = samples.Select(s => picker.BackPixel(s.X, s.Y)).ToList();
                        picker.Compose(full);
                        int diff = samples.Where((s, i) => picker.BackPixel(s.X, s.Y) != partialPx[i]).Count();
                        Check(diff == 0, "a " + look.OutlinePx + " px outline with a " + look.CrossPx + " px crosshair leaves no trails (" + diff + " of " + samples.Count + " pixels differ)");
                    }
            }

            TestPickerLookSettings(images);
        }

        private static bool Near(Drawing.Color a, Drawing.Color b) => Math.Abs(a.R - b.R) < 40 && Math.Abs(a.G - b.G) < 40 && Math.Abs(a.B - b.B) < 40;

        private static string SettingsJson(AppSettings s)
        {
            using (var stream = new MemoryStream())
            {
                new System.Runtime.Serialization.Json.DataContractJsonSerializer(typeof(AppSettings), new System.Runtime.Serialization.Json.DataContractJsonSerializerSettings { UseSimpleDictionaryFormat = true }).WriteObject(stream, s);
                return System.Text.Encoding.UTF8.GetString(stream.ToArray());
            }
        }

        private static void TestPickerLookSettings(string images)
        {
            var app = Application.Current as NoCapApp;
            if (app == null) { Skip("capture look settings: no app"); return; }
            var keepLook = app.Settings.PickerLook?.Copy();
            var keepThemes = app.Settings.PickerThemes?.ToList();
            string keepTheme = ThemeManager.Requested;
            var sw = new SettingsWindow(app) { Width = 960, Height = 900, WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, ShowActivated = false };
            try
            {
                app.Settings.PickerLook = null;
                sw.Show(); sw.Navigate("capture"); Pump();
                var lookLink = FindAll<Button>(sw).FirstOrDefault(b => Equals(b.Content, "Capture look"));
                Check(lookLink != null, "Capture settings links to Capture look");
                lookLink?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump();
                var combo = FindAll<ComboBox>(sw).FirstOrDefault(c => AutomationProperties.GetName(c) == "Capture look theme");
                Check(combo != null && combo.Items.Count >= PickerLook.BuiltIn.Count, "Settings > Capture > Capture look lists the themes");
                Check(combo != null && (combo.SelectedItem as ComboBoxItem)?.Content as string == PickerLook.UsualName, "with nothing chosen, NoCap blue is selected");
                var preview = FindAll<Image>(sw).FirstOrDefault(i => (i.Tag as string) == "picker-preview");
                Check(preview?.Source != null && preview.Source.Width > 300, "the page shows a sample of the selector");

                if (combo != null)
                {
                    var neon = combo.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Content == "Neon");
                    combo.SelectedItem = neon; Pump();
                    Check(app.Settings.PickerLook != null && app.Settings.PickerLook.SameAs(PickerLook.FindBuiltIn("Neon")), "choosing Neon sets that look");
                }
                var width = FindAll<System.Windows.Controls.Slider>(sw).FirstOrDefault(s => AutomationProperties.GetName(s) == "Outline thickness");
                Check(width != null, "the outline thickness slider is there");
                if (width != null)
                {
                    width.Value = 7; Pump();
                    Check(app.Settings.PickerLook.OutlinePx == 7, "moving the thickness slider changes the outline");
                    combo = FindAll<ComboBox>(sw).FirstOrDefault(c => AutomationProperties.GetName(c) == "Capture look theme");
                    Check((combo?.SelectedItem as ComboBoxItem)?.Content as string == "Custom", "a changed theme shows as Custom");
                }
                var line = FindAll<ComboBox>(sw).FirstOrDefault(c => AutomationProperties.GetName(c) == "Outline line");
                if (line != null)
                {
                    line.SelectedItem = line.Items.OfType<ComboBoxItem>().First(i => (string)i.Tag == "Dotted"); Pump();
                    Check(app.Settings.PickerLook.OutlineStyle == "Dotted", "the line choice makes the outline dotted");
                }

                // save it as my own theme, then it's in the list
                var name = FindAll<TextBox>(sw).FirstOrDefault(t => AutomationProperties.GetName(t) == "Name for your theme");
                var save = FindAll<Button>(sw).FirstOrDefault(b => AutomationProperties.GetName(b) == "Save as my theme");
                if (name != null && save != null)
                {
                    name.Text = "Self-test look";
                    save.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); Pump();
                    Check(app.Settings.PickerThemes.Any(t => t.Name == "Self-test look" && t.Look.SameAs(app.Settings.PickerLook)), "Save as my theme keeps the look under its name");
                    combo = FindAll<ComboBox>(sw).FirstOrDefault(c => AutomationProperties.GetName(c) == "Capture look theme");
                    Check((combo?.SelectedItem as ComboBoxItem)?.Content as string == "Self-test look (yours)", "the saved theme is listed and selected");
                    name.Text = "Neon";
                    int count = app.Settings.PickerThemes.Count;
                    save.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); Pump();
                    Check(app.Settings.PickerThemes.Count == count, "a built-in theme's name can't be reused");
                }
                else Check(false, "the save-theme controls are there");

                foreach (var theme in new[] { ThemeManager.Dark, ThemeManager.Light })
                {
                    ThemeManager.Apply(theme); Pump();
                    sw.Navigate("pickerlook"); Pump();
                    var shot = Render(sw);
                    Check(shot.PixelWidth > 400, theme + " Capture look page renders");
                    if (theme == ThemeManager.Dark) Save(shot, Path.Combine(images, "settings-capture-look.png"));
                }
            }
            finally
            {
                sw.Close();
                ThemeManager.Apply(keepTheme);
                app.Settings.PickerLook = keepLook;
                app.Settings.PickerThemes = keepThemes;
                Pump();
            }
        }
    }
}
