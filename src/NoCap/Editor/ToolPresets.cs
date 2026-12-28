using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.Serialization;
using System.Windows.Media;

namespace NoCap.Editor
{
    /// <summary>A named look for one tool (a blur strength, an arrow colour and width, a spotlight shape and dim). Saved in settings.</summary>
    [DataContract]
    public sealed class ToolPreset : IExtensibleDataObject
    {
        [DataMember(Order = 1)] public string Tool { get; set; }
        [DataMember(Order = 2)] public string Name { get; set; }
        [DataMember(Order = 3)] public string Colour { get; set; }
        [DataMember(Order = 4)] public double Stroke { get; set; }
        [DataMember(Order = 5)] public string Fill { get; set; }      // "" = none (for blur and pixelate: no tint)
        [DataMember(Order = 6)] public string Font { get; set; }      // "" = Segoe UI
        [DataMember(Order = 7)] public double FontSize { get; set; }  // 0 = follows the line width
        [DataMember(Order = 8)] public bool Shadow { get; set; }
        [DataMember(Order = 9)] public string Shape { get; set; }
        [DataMember(Order = 10)] public double Zoom { get; set; }
        [DataMember(Order = 11)] public double Amount { get; set; }   // spotlight dim / highlight strength in %, 0 = the usual
        [DataMember(Order = 12)] public string Mode { get; set; }     // magnifier: "InPlace"; "" or missing = Callout (v0.1.10 and earlier)
        [DataMember(Order = 13)] public string Border { get; set; }   // "#RRGGBB", "none", or ""/missing = the kind's usual (white ring on steps, none elsewhere)
        [DataMember(Order = 14)] public double BorderWidth { get; set; } // 0 = the usual
        [DataMember(Order = 15)] public string Line { get; set; }     // border or outline: "Dashed", "Dotted"; ""/missing = solid
        [DataMember(Order = 16)] public double Feather { get; set; }  // soft edge in px; 0/missing = sharp
        [DataMember(Order = 17)] public double Glow { get; set; }     // neon glow size in px; 0/missing = off
        [DataMember(Order = 18)] public double GlowStrength { get; set; } // neon intensity in %; 0 = the usual
        [DataMember(Order = 19)] public double DashLength { get; set; } // dashed: px, 0 = the usual
        [DataMember(Order = 20)] public double DashGap { get; set; }    // dashed gap or dotted spacing: px, 0 = the usual
        [DataMember(Order = 21, EmitDefaultValue = false)] public bool StampNeonGlow { get; set; }
        [DataMember(Order = 22, EmitDefaultValue = false)] public bool CombineNeonCores { get; set; }
        public ExtensionDataObject ExtensionData { get; set; }

        public ToolPreset Copy() => (ToolPreset)MemberwiseClone();

        internal Tool Kind => Enum.TryParse(Tool, out Tool t) ? t : Editor.Tool.Select;

        internal MagnifyMode ModeValue => !string.IsNullOrEmpty(Mode) && Enum.TryParse(Mode, out MagnifyMode m) ? m : MagnifyMode.Callout;

        internal ShapeKind ShapeValue => Enum.TryParse(Shape, out ShapeKind s) ? s : Kind == Editor.Tool.Callout ? ShapeKind.Rounded : ShapeKind.Ellipse;

        /// <summary>Applies the parts of the look this tool uses.</summary>
        internal void ApplyTo(Annotation a)
        {
            var k = a.Kind;
            if (ToolPresets.UsesColour(k)) a.Colour = ImageOps.ParseColour(Colour, a.Colour);
            if (ToolPresets.UsesStroke(k) && Stroke > 0) a.Stroke = Stroke;
            if (ToolPresets.UsesFill(k)) a.Fill = ImageOps.ParseColour(Fill, Colors.Transparent);
            if (ToolPresets.UsesFont(k)) { a.Font = Font ?? ""; a.FontPx = Math.Max(0, FontSize); }
            if (a.SupportsShadow) a.Shadow = Shadow;
            if (ToolPresets.UsesShape(k)) a.Shape = ShapeValue;
            if (k == Editor.Tool.Magnify && Zoom > 0) a.Zoom = Zoom;
            if (k == Editor.Tool.Magnify) a.Mode = ModeValue;
            if (ToolPresets.UsesAmount(k)) a.Amount = Math.Max(0, Amount);
            if (Annotation.TakesBorder(k)) { a.BorderColour = Annotation.ParseBorder(k, Border); a.BorderWidth = Math.Max(0, BorderWidth); }
            if (Annotation.TakesBorder(k) || Annotation.TakesOutlineStyle(k)) { a.BorderLine = LineValue; a.DashLength = Math.Max(0, DashLength); a.DashGap = Math.Max(0, DashGap); }
            if (Annotation.TakesFeather(k)) a.Feather = Math.Max(0, Feather);
            if (k == Editor.Tool.Stamp) a.StampNeonGlow = StampNeonGlow;
            a.CombineNeonCores = Annotation.TakesGlow(k) && CombineNeonCores;
            if (Annotation.TakesGlow(k)) { a.Glow = Math.Max(0, Glow); a.GlowStrength = Math.Max(0, GlowStrength); }
        }

        internal LineStyle LineValue => !string.IsNullOrEmpty(Line) && Enum.TryParse(Line, out LineStyle l) ? l : LineStyle.Solid;

        /// <summary>The look of an item (or of the tool's current settings) as a preset.</summary>
        internal static ToolPreset From(Annotation a, string name = "")
        {
            var k = a.Kind;
            return new ToolPreset
            {
                Tool = k.ToString(), Name = name ?? "",
                Colour = ToolPresets.UsesColour(k) ? ImageOps.Hex(a.Colour) : "",
                Stroke = ToolPresets.UsesStroke(k) ? a.Stroke : 0,
                Fill = ToolPresets.UsesFill(k) && a.Fill.A > 0 ? ImageOps.Hex(a.Fill) : "",
                Font = ToolPresets.UsesFont(k) ? a.Font ?? "" : "",
                FontSize = ToolPresets.UsesFont(k) ? a.FontPx : 0,
                Shadow = a.SupportsShadow && a.Shadow,
                Shape = ToolPresets.UsesShape(k) ? a.Shape.ToString() : "",
                Zoom = k == Editor.Tool.Magnify ? a.Zoom : 0,
                Amount = ToolPresets.UsesAmount(k) ? a.Amount : 0,
                Mode = k == Editor.Tool.Magnify && a.Mode != MagnifyMode.Callout ? a.Mode.ToString() : "",
                Border = Annotation.TakesBorder(k) ? Annotation.BorderText(k, a.BorderColour) ?? "" : "",
                BorderWidth = Annotation.TakesBorder(k) && a.HasBorder ? a.BorderWidth : 0,
                Line = (Annotation.TakesBorder(k) || Annotation.TakesOutlineStyle(k)) && a.BorderLine != LineStyle.Solid ? a.BorderLine.ToString() : "",
                DashLength = (Annotation.TakesBorder(k) || Annotation.TakesOutlineStyle(k)) && a.BorderLine == LineStyle.Dashed ? a.DashLength : 0,
                DashGap = (Annotation.TakesBorder(k) || Annotation.TakesOutlineStyle(k)) && a.BorderLine != LineStyle.Solid ? a.DashGap : 0,
                Feather = Annotation.TakesFeather(k) ? a.Feather : 0,
                Glow = Annotation.TakesGlow(k) ? a.Glow : 0,
                GlowStrength = Annotation.TakesGlow(k) && a.Glow > 0 ? a.GlowStrength : 0,
                StampNeonGlow = k == Editor.Tool.Stamp && a.StampNeonGlow,
                CombineNeonCores = Annotation.TakesGlow(k) && a.CombineNeonCores,
            };
        }

        /// <summary>A key for the look alone (the name is ignored), used to show which preset is in use.</summary>
        internal string LookKey()
        {
            var probe = new Annotation { Kind = Kind };
            ApplyTo(probe);
            var p = From(probe);
            return string.Join("|", p.Tool, (p.Colour ?? "").ToUpperInvariant(), p.Stroke.ToString("0.##", CultureInfo.InvariantCulture), (p.Fill ?? "").ToUpperInvariant(),
                (p.Font ?? "").ToUpperInvariant(), p.FontSize.ToString("0.##", CultureInfo.InvariantCulture), p.Shadow, p.Shape, p.Zoom.ToString("0.##", CultureInfo.InvariantCulture),
                p.Amount.ToString("0.##", CultureInfo.InvariantCulture), p.Mode ?? "", (p.Border ?? "").ToUpperInvariant(),
                p.BorderWidth.ToString("0.##", CultureInfo.InvariantCulture), p.Line ?? "", p.Feather.ToString("0.##", CultureInfo.InvariantCulture),
                p.Glow.ToString("0.##", CultureInfo.InvariantCulture), p.GlowStrength.ToString("0.##", CultureInfo.InvariantCulture), p.DashLength.ToString("0.##", CultureInfo.InvariantCulture),
                p.DashGap.ToString("0.##", CultureInfo.InvariantCulture), p.StampNeonGlow, p.CombineNeonCores);
        }
    }

    /// <summary>The preset lists for each tool: shipped defaults until the user changes a tool's list, then their own list (in their order).</summary>
    internal static class ToolPresets
    {
        public static bool Has(Tool t) => t != Tool.Select && t != Tool.Crop && t != Tool.CutOut && t != Tool.Eyedropper && t != Tool.Stamp && t != Tool.Area && t != Tool.PathPen;

        public static bool UsesColour(Tool k) => k != Tool.Blur && k != Tool.Pixelate && k != Tool.Spotlight && k != Tool.Crop && k != Tool.CutOut && k != Tool.Eyedropper && k != Tool.Area;
        public static bool UsesStroke(Tool k) => k == Tool.Arrow || k == Tool.Line || k == Tool.Rectangle || k == Tool.Ellipse || k == Tool.Pen || k == Tool.Callout
                                                  || k == Tool.Magnify || k == Tool.Step || k == Tool.Text || k == Tool.Blur || k == Tool.Pixelate;
        public static bool UsesFill(Tool k) => k == Tool.Rectangle || k == Tool.Ellipse || k == Tool.Callout || k == Tool.Text || k == Tool.Blur || k == Tool.Pixelate;
        public static bool UsesFont(Tool k) => k == Tool.Text || k == Tool.Callout;
        public static bool UsesShape(Tool k) => k == Tool.Callout || k == Tool.Spotlight || k == Tool.Magnify;
        public static bool UsesAmount(Tool k) => k == Tool.Spotlight || k == Tool.Highlight;

        private static ToolPreset P(Tool t, string name, string colour = "", double stroke = 0, string fill = "", bool shadow = false,
                                    double fontSize = 0, ShapeKind? shape = null, double zoom = 0, double amount = 0, MagnifyMode mode = MagnifyMode.Callout,
                                    double feather = 0, double glow = 0, double glowStrength = 0) =>
            new ToolPreset { Tool = t.ToString(), Name = name, Colour = colour, Stroke = stroke, Fill = fill, Font = "", FontSize = fontSize, Shadow = shadow, Shape = shape?.ToString() ?? "", Zoom = zoom, Amount = amount,
                             Mode = mode == MagnifyMode.Callout ? "" : mode.ToString(), Feather = feather, Glow = glow, GlowStrength = glowStrength };

        private static readonly Dictionary<Tool, ToolPreset[]> Defaults = new Dictionary<Tool, ToolPreset[]>
        {
            [Tool.Arrow] = new[]
            {
                P(Tool.Arrow, "Red", "#E53935", 4), P(Tool.Arrow, "Bold red", "#E53935", 8, shadow: true), P(Tool.Arrow, "Blue", "#1E88E5", 4),
                P(Tool.Arrow, "Green", "#43A047", 4), P(Tool.Arrow, "Thin black", "#212121", 2), P(Tool.Arrow, "White glow", "#FFFFFF", 6, shadow: true),
                P(Tool.Arrow, "Neon blue", "#00E5FF", 4, glow: 16), P(Tool.Arrow, "Soft red", "#E53935", 5, feather: 3),
            },
            [Tool.Line] = new[]
            {
                P(Tool.Line, "Red", "#E53935", 4), P(Tool.Line, "Thin black", "#212121", 2), P(Tool.Line, "Blue", "#1E88E5", 3), P(Tool.Line, "Yellow bold", "#FDD835", 8),
                P(Tool.Line, "Laser red", "#FF1744", 3, glow: 14, glowStrength: 90), P(Tool.Line, "Lightsaber", "#39FF14", 6, glow: 24, glowStrength: 85),
            },
            [Tool.Rectangle] = new[]
            {
                P(Tool.Rectangle, "Red outline", "#E53935", 4), P(Tool.Rectangle, "Bold red", "#E53935", 8, shadow: true),
                P(Tool.Rectangle, "Blue note", "#1565C0", 3, "#E3F2FD", true), P(Tool.Rectangle, "Sticky note", "#5D4037", 2, "#FFF59D", true),
                P(Tool.Rectangle, "Green outline", "#43A047", 4), P(Tool.Rectangle, "Solid redact", "#212121", 2, "#212121"),
                P(Tool.Rectangle, "Neon pink", "#FF2BD6", 4, glow: 16), P(Tool.Rectangle, "Soft red", "#E53935", 5, feather: 3),
            },
            [Tool.Ellipse] = new[]
            {
                P(Tool.Ellipse, "Red", "#E53935", 4), P(Tool.Ellipse, "Bold red", "#E53935", 8, shadow: true), P(Tool.Ellipse, "Blue", "#1E88E5", 3), P(Tool.Ellipse, "Yellow", "#FDD835", 6),
                P(Tool.Ellipse, "Neon blue", "#00E5FF", 4, glow: 16), P(Tool.Ellipse, "Soft red", "#E53935", 5, feather: 3),
            },
            [Tool.Highlight] = new[]
            {
                P(Tool.Highlight, "Yellow", "#FFEB3B", amount: 45), P(Tool.Highlight, "Green", "#76FF03", amount: 40), P(Tool.Highlight, "Pink", "#FF4081", amount: 35),
                P(Tool.Highlight, "Blue", "#40C4FF", amount: 35), P(Tool.Highlight, "Strong yellow", "#FFEB3B", amount: 65),
                P(Tool.Highlight, "Soft yellow", "#FFEB3B", amount: 50, feather: 6),
            },
            [Tool.Text] = new[]
            {
                P(Tool.Text, "Red", "#E53935", 3, fontSize: 24), P(Tool.Text, "Black", "#212121", 3, fontSize: 20),
                P(Tool.Text, "White on slate", "#FFFFFF", 3, "#263238", true, 18), P(Tool.Text, "Sticky note", "#3E2723", 3, "#FFF59D", true, 18),
                P(Tool.Text, "Blue label", "#FFFFFF", 3, "#1565C0", false, 16),
            },
            [Tool.Callout] = new[]
            {
                P(Tool.Callout, "Classic", "#E53935", 3, "#FFFFFF", shape: ShapeKind.Rounded), P(Tool.Callout, "Blue", "#1565C0", 3, "#E3F2FD", shape: ShapeKind.Rounded),
                P(Tool.Callout, "Sticky note", "#5D4037", 2, "#FFF59D", true, shape: ShapeKind.Rectangle), P(Tool.Callout, "Dark", "#90A4AE", 2, "#263238", true, shape: ShapeKind.Rounded),
                P(Tool.Callout, "Thought", "#E53935", 3, "#FFFFFF", shape: ShapeKind.Ellipse),
            },
            [Tool.Step] = new[]
            {
                P(Tool.Step, "Red", "#E53935", 4), P(Tool.Step, "Blue", "#1E88E5", 4), P(Tool.Step, "Black", "#212121", 4), P(Tool.Step, "Large red", "#E53935", 8, shadow: true), P(Tool.Step, "Green", "#43A047", 4),
            },
            [Tool.Pen] = new[]
            {
                P(Tool.Pen, "Red", "#E53935", 4), P(Tool.Pen, "Blue", "#1E88E5", 3), P(Tool.Pen, "Fine black", "#212121", 2), P(Tool.Pen, "Marker", "#FDD835", 12),
                P(Tool.Pen, "Neon pink", "#FF2BD6", 4, glow: 14), P(Tool.Pen, "Airbrush", "#E53935", 10, feather: 6),
            },
            [Tool.Blur] = new[]
            {
                P(Tool.Blur, "Light", stroke: 3), P(Tool.Blur, "Medium", stroke: 6), P(Tool.Blur, "Heavy", stroke: 12),
                P(Tool.Blur, "Frosted", stroke: 16, fill: "#73FFFFFF"), P(Tool.Blur, "Smoked", stroke: 12, fill: "#73000000"),
                P(Tool.Blur, "Feathered", stroke: 8, feather: 12),
            },
            [Tool.Pixelate] = new[]
            {
                P(Tool.Pixelate, "Fine", stroke: 3), P(Tool.Pixelate, "Medium", stroke: 6), P(Tool.Pixelate, "Coarse", stroke: 12),
                P(Tool.Pixelate, "Blocky", stroke: 16), P(Tool.Pixelate, "Dark blocks", stroke: 12, fill: "#80000000"),
                P(Tool.Pixelate, "Feathered", stroke: 8, feather: 12),
            },
            [Tool.Spotlight] = new[]
            {
                P(Tool.Spotlight, "Soft oval", shape: ShapeKind.Ellipse, amount: 40), P(Tool.Spotlight, "Oval", shape: ShapeKind.Ellipse, amount: 60),
                P(Tool.Spotlight, "Box", shape: ShapeKind.Rectangle, amount: 60), P(Tool.Spotlight, "Dark box", shape: ShapeKind.Rectangle, amount: 80),
                P(Tool.Spotlight, "Rounded", shape: ShapeKind.Rounded, amount: 60), P(Tool.Spotlight, "Feathered oval", shape: ShapeKind.Ellipse, amount: 60, feather: 16),
            },
            [Tool.Magnify] = new[]
            {
                P(Tool.Magnify, "2× round", "#E53935", 4, shadow: true, shape: ShapeKind.Ellipse, zoom: 2), P(Tool.Magnify, "3× round", "#E53935", 4, shadow: true, shape: ShapeKind.Ellipse, zoom: 3),
                P(Tool.Magnify, "2× square", "#1E88E5", 4, shadow: true, shape: ShapeKind.Rectangle, zoom: 2), P(Tool.Magnify, "4× dark", "#212121", 3, shadow: true, shape: ShapeKind.Ellipse, zoom: 4),
                P(Tool.Magnify, "2× in place", "#FFFFFF", 3, shadow: true, shape: ShapeKind.Ellipse, zoom: 2, mode: MagnifyMode.InPlace),
            },
        };

        /// <summary>The shipped presets for a tool (copies).</summary>
        public static List<ToolPreset> BuiltIn(Tool t) => Defaults.TryGetValue(t, out var list) ? list.Select(p => p.Copy()).ToList() : new List<ToolPreset>();

        /// <summary>True once the user has saved, renamed, removed or moved a preset of this tool.</summary>
        public static bool IsCustomised(AppSettings s, Tool t) => s.EditorPresets != null && s.EditorPresets.Any(p => p.Kind == t);

        /// <summary>The presets shown for a tool, in order.</summary>
        public static List<ToolPreset> For(AppSettings s, Tool t) =>
            IsCustomised(s, t) ? s.EditorPresets.Where(p => p.Kind == t).Select(p => p.Copy()).ToList() : BuiltIn(t);

        /// <summary>Replaces the tool's list (an empty list restores the shipped presets).</summary>
        public static void SetFor(AppSettings s, Tool t, IEnumerable<ToolPreset> list)
        {
            var all = (s.EditorPresets ?? new List<ToolPreset>()).Where(p => p.Kind != t).ToList();
            all.AddRange(list.Select(p => { var c = p.Copy(); c.Tool = t.ToString(); return c; }));
            s.EditorPresets = all;
        }

        public static void Restore(AppSettings s, Tool t) => SetFor(s, t, Enumerable.Empty<ToolPreset>());

        /// <summary>The look the tool uses now: what it was last set to, else its first preset.</summary>
        public static ToolPreset Current(AppSettings s, Tool t)
        {
            var saved = s.EditorToolStyles?.FirstOrDefault(p => p.Kind == t);
            if (saved != null) return saved.Copy();
            var first = For(s, t).FirstOrDefault();
            return first ?? new ToolPreset { Tool = t.ToString(), Name = "", Colour = "#E53935", Stroke = 4, Fill = "", Font = "", Shape = "" };
        }

        public static void SetCurrent(AppSettings s, Tool t, ToolPreset look)
        {
            var list = (s.EditorToolStyles ?? new List<ToolPreset>()).Where(p => p.Kind != t).ToList();
            var c = look.Copy(); c.Tool = t.ToString();
            list.Add(c);
            s.EditorToolStyles = list;
        }

        /// <summary>The preset whose look matches, if any.</summary>
        public static ToolPreset Matching(AppSettings s, Tool t, ToolPreset look)
        {
            var key = look.LookKey();
            return For(s, t).FirstOrDefault(p => p.LookKey() == key);
        }

        /// <summary>A free name like "My blur 2".</summary>
        public static string NewName(AppSettings s, Tool t, string label)
        {
            var names = new HashSet<string>(For(s, t).Select(p => p.Name), StringComparer.OrdinalIgnoreCase);
            for (int i = 1; ; i++)
            {
                var n = "My " + label.ToLowerInvariant() + (i > 1 ? " " + i : "");
                if (!names.Contains(n)) return n;
            }
        }
    }
}
