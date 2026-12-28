using System.Collections.Generic;
using System.Runtime.Serialization;

namespace NoCap.Editor
{
    /// <summary>A named look (colour, line width, fill, font, shadow) that can be applied to items or used as the tool default. Saved in settings.</summary>
    [DataContract]
    public sealed class QuickStyle : IExtensibleDataObject
    {
        [DataMember(Order = 1)] public string Name { get; set; }
        [DataMember(Order = 2)] public string Colour { get; set; }
        [DataMember(Order = 3)] public double Stroke { get; set; }
        [DataMember(Order = 4)] public string Fill { get; set; }      // "" = no fill
        [DataMember(Order = 5)] public string Font { get; set; }      // "" = Segoe UI
        [DataMember(Order = 6)] public double FontSize { get; set; }  // 0 = follows the line width
        [DataMember(Order = 7)] public bool Shadow { get; set; }
        public ExtensionDataObject ExtensionData { get; set; }

        public bool BuiltIn { get; private set; }

        public QuickStyle Copy() => (QuickStyle)MemberwiseClone();

        private static QuickStyle Make(string name, string colour, double stroke, string fill, bool shadow, double fontSize = 0) =>
            new QuickStyle { Name = name, Colour = colour, Stroke = stroke, Fill = fill, Font = "", FontSize = fontSize, Shadow = shadow, BuiltIn = true };

        /// <summary>A few good starting points, always shown before the user's own.</summary>
        public static readonly IReadOnlyList<QuickStyle> BuiltInStyles = new[]
        {
            Make("Alert red", "#E53935", 4, "", false),
            Make("Note blue", "#1565C0", 3, "#E3F2FD", true),
            Make("Sticky note", "#5D4037", 2, "#FFF59D", true),
            Make("Fine ink", "#212121", 2, "", false),
            Make("Dark label", "#FFFFFF", 2, "#263238", true),
            Make("All good", "#2E7D32", 4, "", false),
        };
    }
}
