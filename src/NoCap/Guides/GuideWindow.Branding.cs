using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NoCap.Editor;
using NoCap.Ui;

namespace NoCap.Guides
{
    internal sealed partial class GuideWindow
    {
        private void EditBranding()
        {
            var dlg = BrandingDialog(out var finish);
            finish(dlg.ShowDialog() == true);
        }

        /// <summary>For the self-test: the branding dialog, shown without blocking; close it to throw it away.</summary>
        internal Window ShowBrandingDialogForTest()
        {
            var dlg = BrandingDialog(out _);
            dlg.Show();
            return dlg;
        }

        private OptionsDialog BrandingDialog(out Action<bool> finish)
        {
            var brand = Guide.Branding == null ? new GuideBranding() : GuideJson.Clone(Guide.Branding);
            var saved = GuideBranding.LoadDefault(Store);
            var dlg = new OptionsDialog(this, "Guide branding", "Save", "Include your branding in this guide, its PDF, Word, HTML and Markdown exports, and templates made from it.");
            var company = dlg.AddText("Company", brand.Company);
            var heading = dlg.AddText("Header", brand.Header);
            var footer = dlg.AddText("Footer", brand.Footer);
            company.MaxLength = 100;
            heading.MaxLength = footer.MaxLength = 220;
            var primary = dlg.AddColour("Primary colour", GuideRender.Opaque(brand.PrimaryHex, GuideRender.Accent), _settings.EditorSavedColours, _saveSettings);
            var secondary = dlg.AddColour("Secondary colour", GuideRender.Opaque(brand.SecondaryHex, GuideRender.Block), _settings.EditorSavedColours, _saveSettings);

            var logo = new Image { Width = 135, Height = 46, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Left };
            logo.Source = brand.ReadLogo();
            var panel = new StackPanel();
            panel.Children.Add(logo);
            var buttons = new WrapPanel();
            var remove = SmallButton("Remove", "Remove the guide logo", () => { brand.LogoPng = null; logo.Source = null; });
            buttons.Children.Add(SmallButton("Choose logo", "Choose a PNG or JPEG logo", () =>
            {
                var picker = new Microsoft.Win32.OpenFileDialog { Title = "Choose guide logo", Filter = "Logo pictures|*.png;*.jpg;*.jpeg" };
                if (picker.ShowDialog(dlg) != true) return;
                try
                {
                    using (var s = File.OpenRead(picker.FileName)) brand.LogoPng = GuideBranding.ImportLogo(s);
                    logo.Source = brand.ReadLogo();
                }
                catch (Exception ex) { NcDialog.Error(dlg, "Couldn't open the logo", "Choose a PNG or JPEG picture.", ex); }
            }));
            buttons.Children.Add(remove); panel.Children.Add(buttons);
            dlg.AddRow("Logo", panel);
            string[] fonts = GuideBranding.Fonts;
            int fontAt = Math.Max(0, Array.FindIndex(fonts, f => string.Equals(f, (brand.Font ?? "").Trim(), StringComparison.OrdinalIgnoreCase)));
            var font = dlg.AddChoice("Font", Array.ConvertAll(fonts, f => f.Length == 0 ? "Usual (Calibri in Word)" : f), fontAt);
            font.ToolTip = "Font for Word and HTML exports. PDF exports use Helvetica, which every PDF reader has.";
            bool wasDefault = saved != null && Same(saved, Guide.Branding); // compared before any edits
            var asDefault = dlg.AddCheck("Use for every new guide", wasDefault);
            asDefault.ToolTip = "New guides, and guides started from a template without branding, get this branding";
            bool clear = false, useDefault = false;
            dlg.AddFooterButton("Clear branding", () => { clear = true; dlg.DialogResult = true; });
            if (saved != null) dlg.AddFooterButton("Use my default", () => { useDefault = true; dlg.DialogResult = true; });
            finish = ok => FinishBranding(ok, dlg, brand, saved, wasDefault, clear, useDefault, company, heading, footer, primary, secondary, font, asDefault);
            return dlg;
        }

        private void FinishBranding(bool ok, OptionsDialog dlg, GuideBranding brand, GuideBranding saved, bool wasDefault, bool clear, bool useDefault,
            TextBox company, TextBox heading, TextBox footer, ColourField primary, ColourField secondary, ComboBox font, CheckBox asDefault)
        {
            string[] fonts = GuideBranding.Fonts;
            if (!ok) return;
            if (useDefault) { Guide.Branding = GuideJson.Clone(saved); SaveNow(); ShowBrand(); return; }
            brand.Company = company.Text.Trim(); brand.Header = heading.Text.Trim(); brand.Footer = footer.Text.Trim();
            brand.Accent = ImageOps.Hex(primary.Colour); brand.Secondary = ImageOps.Hex(secondary.Colour);
            brand.Font = font.SelectedIndex > 0 ? fonts[font.SelectedIndex] : null;
            Guide.Branding = clear ? null : brand;
            try
            {
                if (!clear && asDefault.IsChecked == true) GuideBranding.SaveDefault(Store, brand);
                else if (asDefault.IsChecked != true && wasDefault) GuideBranding.SaveDefault(Store, null); // unticked on the guide that was the default
            }
            catch (Exception ex) { NcDialog.Error(this, "Couldn't save the default branding", "The guide's own branding was still saved.", ex); }
            SaveNow();
            ShowBrand();
        }

        private static bool Same(GuideBranding a, GuideBranding b) => a != null && b != null && GuideJson.Write(a) == GuideJson.Write(b);

        // ---- brand strip in the header: the guide's logo and company beside its title; click to edit ----

        private readonly Button _brandStrip = new Button { Margin = new Thickness(0, 0, 12, 0), Padding = new Thickness(6, 2, 6, 2), VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };

        private UIElement BuildBrandStrip()
        {
            _brandStrip.ToolTip = "Guide branding: click to change the logo, company, colours and font";
            System.Windows.Automation.AutomationProperties.SetName(_brandStrip, "Guide branding");
            _brandStrip.Click += (s, e) => EditBranding();
            return _brandStrip;
        }

        /// <summary>Shows the guide's logo and company name in the header, or hides the strip when it has neither.</summary>
        private void ShowBrand()
        {
            var b = Guide?.Branding;
            System.Windows.Media.Imaging.BitmapSource logo = null;
            try { logo = b?.ReadLogo(); } catch { }
            string company = b?.Company?.Trim() ?? "";
            if (logo == null && company.Length == 0) { _brandStrip.Content = null; _brandStrip.Visibility = Visibility.Collapsed; return; }
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            if (logo != null) row.Children.Add(new Image { Source = logo, Height = 28, MaxWidth = 110, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center });
            if (company.Length > 0)
            {
                var name = new TextBlock { Text = company, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 220, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(logo != null ? 8 : 0, 0, 0, 0) };
                name.SetResourceReference(TextBlock.ForegroundProperty, "Nc.Text");
                row.Children.Add(name);
            }
            _brandStrip.Content = row;
            _brandStrip.Visibility = Visibility.Visible;
        }

        /// <summary>For the self-test: what the header strip shows.</summary>
        internal string BrandStripText => _brandStrip.Visibility != Visibility.Visible ? "" :
            ((_brandStrip.Content as Panel)?.Children.OfType<TextBlock>().FirstOrDefault()?.Text ?? "") +
            ((_brandStrip.Content as Panel)?.Children.OfType<Image>().Any() == true ? " +logo" : "");
    }
}
