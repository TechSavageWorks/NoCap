using System;
using System.IO;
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
            var brand = Guide.Branding == null ? new GuideBranding() : GuideJson.Clone(Guide.Branding);
            var dlg = new OptionsDialog(this, "Guide branding", "Save", "Include your branding in PDF, Word and HTML exports and in templates made from this guide.");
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
            bool clear = false;
            dlg.AddFooterButton("Clear branding", () => { clear = true; dlg.DialogResult = true; });
            if (dlg.ShowDialog() != true) return;
            brand.Company = company.Text.Trim(); brand.Header = heading.Text.Trim(); brand.Footer = footer.Text.Trim();
            brand.Accent = ImageOps.Hex(primary.Colour); brand.Secondary = ImageOps.Hex(secondary.Colour);
            Guide.Branding = clear ? null : brand;
            SaveNow();
        }
    }
}
