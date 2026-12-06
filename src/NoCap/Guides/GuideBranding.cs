using System;
using System.IO;
using System.Runtime.Serialization;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NoCap.Editor;

namespace NoCap.Guides
{
    [DataContract]
    internal sealed class GuideBranding : IExtensibleDataObject
    {
        [DataMember(Order = 1, EmitDefaultValue = false)] public string Company { get; set; }
        [DataMember(Order = 2, EmitDefaultValue = false)] public string Header { get; set; }
        [DataMember(Order = 3, EmitDefaultValue = false)] public string Footer { get; set; }
        [DataMember(Order = 4, EmitDefaultValue = false)] public string Accent { get; set; }
        [DataMember(Order = 5, EmitDefaultValue = false)] public string Secondary { get; set; }
        [DataMember(Order = 6, EmitDefaultValue = false)] public string LogoPng { get; set; }
        public ExtensionDataObject ExtensionData { get; set; }

        public string PrimaryHex => ImageOps.Hex(GuideRender.Opaque(Accent, GuideRender.Accent));
        public string SecondaryHex => ImageOps.Hex(GuideRender.Opaque(Secondary, Color.FromRgb(0x52, 0x65, 0x7D)));
        public bool HasHeading => !string.IsNullOrWhiteSpace(Company) || !string.IsNullOrWhiteSpace(Header);

        private const int MaxSide = 512;

        // Decode directly at display resolution, then encode only the pixels. The guide is portable and carries no source-file metadata.
        public static string ImportLogo(Stream stream)
        {
            var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.OnDemand).Frames[0];
            int w = frame.PixelWidth, h = frame.PixelHeight;
            stream.Position = 0;
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = stream;
            if (Math.Max(w, h) > MaxSide)
            {
                if (w >= h) image.DecodePixelWidth = MaxSide;
                else image.DecodePixelHeight = MaxSide;
            }
            image.EndInit();
            var pixels = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
            return Convert.ToBase64String(GuideRender.Png(new WriteableBitmap(pixels)));
        }

        public BitmapSource ReadLogo()
        {
            if (string.IsNullOrEmpty(LogoPng) || LogoPng.Length > 2000000) return null;
            try
            {
                using (var stream = new MemoryStream(Convert.FromBase64String(LogoPng)))
                {
                    var frame = new PngBitmapDecoder(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.OnDemand).Frames[0];
                    if (frame.PixelWidth > MaxSide || frame.PixelHeight > MaxSide) return null;
                    var pixels = new WriteableBitmap(frame);
                    pixels.Freeze();
                    return pixels;
                }
            }
            catch (Exception ex) { Log.Warn("Guide logo could not be read: " + ex.Message); return null; }
        }
    }
}
