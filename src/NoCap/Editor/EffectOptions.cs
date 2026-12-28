using System;
using System.Runtime.Serialization;
using System.Windows.Media;

namespace NoCap.Editor
{
    /// <summary>The last choices in the Border, Drop shadow and Torn edges dialogs (settings Order 176). Every class keeps unknown fields.</summary>
    [DataContract]
    public sealed class EffectSettings : IExtensibleDataObject
    {
        [DataMember(Order = 1)] public BorderOptions Border { get; set; }
        [DataMember(Order = 2)] public ShadowOptions Shadow { get; set; }
        [DataMember(Order = 3)] public TornOptions Torn { get; set; }
        public ExtensionDataObject ExtensionData { get; set; }
    }

    internal enum BorderPlacement { Outside, Inside }

    /// <summary>A border round the picture: width, colour, which sides, outside (the picture grows) or inside (drawn over its edge), rounded corners and a gap.</summary>
    [DataContract]
    public sealed class BorderOptions : IExtensibleDataObject
    {
        public const int MaxWidth = 400, MaxRadius = 400, MaxPadding = 400;

        [DataMember(Order = 1)] public int Width { get; set; } = 8;
        [DataMember(Order = 2)] public string Colour { get; set; }            // null: the editor's current colour
        [DataMember(Order = 3)] public string Placement { get; set; } = "Outside";
        [DataMember(Order = 4)] public int Sides { get; set; } = (int)Editor.Sides.All;
        [DataMember(Order = 5)] public int Radius { get; set; }               // rounded outer corners, px (0 = square)
        [DataMember(Order = 6)] public int Padding { get; set; }              // space between picture and border (outside only), px
        [DataMember(Order = 7)] public string PaddingColour { get; set; } = "#FFFFFF";
        public ExtensionDataObject ExtensionData { get; set; }

        [OnDeserializing] private void Defaults(StreamingContext c) { Width = 8; Placement = "Outside"; Sides = (int)Editor.Sides.All; PaddingColour = "#FFFFFF"; }

        internal BorderPlacement Where => Placement == "Inside" ? BorderPlacement.Inside : BorderPlacement.Outside;
        internal Sides SideSet => (Sides)(Sides & (int)Editor.Sides.All);
        internal Color ColourOr(Color fallback) => ImageOps.ParseColour(Colour, fallback);
        internal Color PaddingColourValue => ImageOps.ParseColour(PaddingColour, Colors.White);
        public BorderOptions Copy() => (BorderOptions)MemberwiseClone();
    }

    /// <summary>Which way a drop shadow falls. Glow is an even shadow all round.</summary>
    internal enum ShadowDirection { BottomRight, Bottom, BottomLeft, Left, TopLeft, Top, TopRight, Right, Glow }

    /// <summary>A soft shadow: direction, distance, softness, strength, colour, optional rounded picture corners and a fill behind.</summary>
    [DataContract]
    public sealed class ShadowOptions : IExtensibleDataObject
    {
        public const int MaxDistance = 200, MaxBlur = 200, MaxRadius = 400;

        [DataMember(Order = 1)] public string Direction { get; set; } = "BottomRight";
        [DataMember(Order = 2)] public int Distance { get; set; } = 8;
        [DataMember(Order = 3)] public int Blur { get; set; } = 14;
        [DataMember(Order = 4)] public int Strength { get; set; } = 50;       // % opacity
        [DataMember(Order = 5)] public string Colour { get; set; } = "#000000";
        [DataMember(Order = 6)] public int Radius { get; set; }               // round the picture's corners first
        [DataMember(Order = 7)] public string Background { get; set; } = ""; // "" = transparent, else a fill behind everything
        public ExtensionDataObject ExtensionData { get; set; }

        [OnDeserializing] private void Defaults(StreamingContext c) { Direction = "BottomRight"; Distance = 8; Blur = 14; Strength = 50; Colour = "#000000"; Background = ""; }

        internal ShadowDirection Dir => Enum.TryParse(Direction, out ShadowDirection d) ? d : ShadowDirection.BottomRight;
        internal Color ColourValue => ImageOps.ParseColour(Colour, Colors.Black);
        internal Color BackgroundValue => string.IsNullOrEmpty(Background) ? Colors.Transparent : ImageOps.ParseColour(Background, Colors.Transparent);
        internal double Opacity => Math.Max(0, Math.Min(100, Strength)) / 100.0;

        /// <summary>The shadow's offset in pixels for the direction and distance.</summary>
        internal void Offset(out int dx, out int dy)
        {
            int d = Math.Max(0, Distance);
            switch (Dir)
            {
                case ShadowDirection.Bottom: dx = 0; dy = d; break;
                case ShadowDirection.BottomLeft: dx = -d; dy = d; break;
                case ShadowDirection.Left: dx = -d; dy = 0; break;
                case ShadowDirection.TopLeft: dx = -d; dy = -d; break;
                case ShadowDirection.Top: dx = 0; dy = -d; break;
                case ShadowDirection.TopRight: dx = d; dy = -d; break;
                case ShadowDirection.Right: dx = d; dy = 0; break;
                case ShadowDirection.Glow: dx = 0; dy = 0; break;
                default: dx = d; dy = d; break;   // bottom right, as before v0.1.22
            }
        }

        public ShadowOptions Copy() => (ShadowOptions)MemberwiseClone();
    }

    /// <summary>How an edge is torn: a jagged tear, a wave, a zigzag, or a fade to transparent.</summary>
    internal enum TearStyle { Torn, Wave, Zigzag, Fade }

    /// <summary>Torn edges: which sides, the edge shape, how deep and how wide its teeth are, a shaded paper edge, a soft shadow, and which tear (seed).</summary>
    [DataContract]
    public sealed class TornOptions : IExtensibleDataObject
    {
        public const int MinDepth = 4, MaxDepth = 200, MinSize = 8, MaxSize = 400;

        [DataMember(Order = 1)] public int Sides { get; set; } = (int)Editor.Sides.Bottom;
        [DataMember(Order = 2)] public string Style { get; set; } = "Torn";
        [DataMember(Order = 3)] public int Depth { get; set; } = 14;
        [DataMember(Order = 4)] public int Size { get; set; } = 36;
        [DataMember(Order = 5)] public bool Shade { get; set; } = true;       // darken the paper along the tear
        [DataMember(Order = 6)] public bool Shadow { get; set; }              // a soft shadow under the torn picture
        [DataMember(Order = 7)] public int Seed { get; set; }                 // 0 = the tear NoCap has always made
        public ExtensionDataObject ExtensionData { get; set; }

        [OnDeserializing] private void Defaults(StreamingContext c) { Sides = (int)Editor.Sides.Bottom; Style = "Torn"; Depth = 14; Size = 36; Shade = true; }

        internal TearStyle StyleValue => Enum.TryParse(Style, out TearStyle s) ? s : TearStyle.Torn;
        internal Sides SideSet => (Sides)(Sides & (int)Editor.Sides.All);
        public TornOptions Copy() => (TornOptions)MemberwiseClone();
    }
}
