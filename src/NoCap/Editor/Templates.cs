using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NoCap.Editor
{
    /// <summary>
    /// A finished look for the whole picture in one click: torn edges, a border and a drop shadow, any of them left out (null).
    /// Applied in that order as one undo step. The user's own are saved in settings (Order 180).
    /// </summary>
    [DataContract]
    public sealed class PictureTemplate : IExtensibleDataObject
    {
        [DataMember(Order = 1)] public string Name { get; set; }
        [DataMember(Order = 2)] public TornOptions Torn { get; set; }
        [DataMember(Order = 3)] public BorderOptions Border { get; set; }
        [DataMember(Order = 4)] public ShadowOptions Shadow { get; set; }
        public ExtensionDataObject ExtensionData { get; set; }

        public bool BuiltIn { get; internal set; }

        internal bool IsEmpty => Torn == null && Border == null && Shadow == null;

        public PictureTemplate Copy() => new PictureTemplate
        {
            Name = Name, Torn = Torn?.Copy(), Border = Border?.Copy(), Shadow = Shadow?.Copy(), ExtensionData = ExtensionData, BuiltIn = BuiltIn,
        };

        /// <summary>What it does, in words ("Torn edges, border and shadow").</summary>
        internal string Summary
        {
            get
            {
                var parts = new List<string>();
                if (Torn != null) parts.Add(Torn.StyleValue == TearStyle.Fade ? "faded edge" : "torn edge");
                if (Border != null) parts.Add(Border.Width > 0 ? "border" : Border.Padding > 0 ? "margin" : "round corners");
                if (Shadow != null) parts.Add(Shadow.BackgroundValue.A > 0 ? "shadow on a backdrop" : Shadow.Dir == ShadowDirection.Glow ? "glow" : "shadow");
                if (parts.Count == 0) return "";
                var s = parts.Count == 1 ? parts[0] : string.Join(", ", parts.Take(parts.Count - 1)) + " and " + parts[parts.Count - 1];
                return char.ToUpperInvariant(s[0]) + s.Substring(1);
            }
        }
    }

    /// <summary>A look for every drawing tool at once (arrow, shapes, text, callout, steps, highlight, magnifier). Saved in settings (Order 181).</summary>
    [DataContract]
    public sealed class StyleSet : IExtensibleDataObject
    {
        [DataMember(Order = 1)] public string Name { get; set; }
        [DataMember(Order = 2)] public List<ToolPreset> Looks { get; set; }
        public ExtensionDataObject ExtensionData { get; set; }

        public bool BuiltIn { get; internal set; }

        public StyleSet Copy() => new StyleSet { Name = Name, Looks = Looks?.Select(l => l.Copy()).ToList(), ExtensionData = ExtensionData, BuiltIn = BuiltIn };

        /// <summary>The set's look for a tool, or null when the set leaves that tool alone.</summary>
        internal ToolPreset LookFor(Tool t) =>
            Looks?.FirstOrDefault(l => l != null && Enum.TryParse(l.Tool, out Tool k) && k == t && ToolPresets.Has(k));
    }

    /// <summary>The shipped picture templates and tool style sets, the user's own, and applying a picture template to an image.</summary>
    internal static class Templates
    {
        // ---------- picture templates ----------

        private static PictureTemplate T(string name, TornOptions torn = null, BorderOptions border = null, ShadowOptions shadow = null) =>
            new PictureTemplate { Name = name, Torn = torn, Border = border, Shadow = shadow, BuiltIn = true };

        private static readonly PictureTemplate[] ShippedPictures =
        {
            T("Soft card", shadow: new ShadowOptions { Direction = "Bottom", Distance = 6, Blur = 18, Strength = 35, Radius = 12 }),
            T("Framed", border: new BorderOptions { Width = 6, Colour = "#263238" }, shadow: new ShadowOptions { Distance = 8, Blur = 14, Strength = 45 }),
            T("Photo print", border: new BorderOptions { Width = 1, Colour = "#B0BEC5", Padding = 16, PaddingColour = "#FFFFFF" },
                shadow: new ShadowOptions { Direction = "Bottom", Distance = 4, Blur = 12, Strength = 35 }),
            T("Torn bottom", torn: new TornOptions { Sides = (int)Sides.Bottom, Shadow = true }),
            T("Torn sides", torn: new TornOptions { Sides = (int)(Sides.Left | Sides.Right), Depth = 10, Size = 30, Shadow = true }),
            T("Fade out bottom", torn: new TornOptions { Sides = (int)Sides.Bottom, Style = "Fade", Depth = 60 }),
            T("Light backdrop", shadow: new ShadowOptions { Direction = "Glow", Distance = 0, Blur = 28, Strength = 30, Radius = 10, Background = "#ECEFF1" }),
            T("Dark backdrop", shadow: new ShadowOptions { Direction = "Glow", Distance = 0, Blur = 28, Strength = 80, Radius = 10, Background = "#263238" }),
            T("Red alert frame", border: new BorderOptions { Width = 8, Colour = "#E53935", Radius = 10 }),
            T("Thin outline", border: new BorderOptions { Width = 1, Colour = "#9E9E9E" }),
        };

        public static IReadOnlyList<PictureTemplate> BuiltInPictures => ShippedPictures.Select(p => p.Copy()).ToList();

        /// <summary>The shipped templates, then the user's own in the order they saved them.</summary>
        public static List<PictureTemplate> Pictures(AppSettings s) =>
            BuiltInPictures.Concat((s.EditorPictureTemplates ?? new List<PictureTemplate>()).Where(p => p != null && !p.IsEmpty).Select(p => { var c = p.Copy(); c.BuiltIn = false; return c; })).ToList();

        /// <summary>Saves a template under its name (replacing the user's own with that name). False for an empty template or a shipped name.</summary>
        public static bool SavePicture(AppSettings s, PictureTemplate t)
        {
            var name = (t?.Name ?? "").Trim();
            if (name.Length == 0 || t.IsEmpty || ShippedPictures.Any(p => SameName(p.Name, name))) return false;
            var c = t.Copy(); c.Name = name; c.BuiltIn = false;
            var list = (s.EditorPictureTemplates ?? new List<PictureTemplate>()).Where(p => p != null && !SameName(p.Name, name)).ToList();
            list.Add(c);
            s.EditorPictureTemplates = list;
            return true;
        }

        public static bool RemovePicture(AppSettings s, string name) => s.EditorPictureTemplates != null && s.EditorPictureTemplates.RemoveAll(p => p != null && SameName(p.Name, name)) > 0;

        public static bool RenamePicture(AppSettings s, string oldName, string newName)
        {
            newName = (newName ?? "").Trim();
            var p = s.EditorPictureTemplates?.FirstOrDefault(x => x != null && SameName(x.Name, oldName));
            if (p == null || newName.Length == 0 || Pictures(s).Any(x => SameName(x.Name, newName) && !SameName(x.Name, oldName))) return false;
            p.Name = newName;
            return true;
        }

        /// <summary>
        /// Applies the template's torn edges, border and shadow in that order. <paramref name="shift"/> is where the picture's
        /// top-left corner ends up (markup moves by the same amount). Returns the image unchanged when nothing applies.
        /// </summary>
        public static BitmapSource Apply(BitmapSource image, PictureTemplate t, Color fallbackColour, out Point shift)
        {
            shift = new Point(0, 0);
            if (image == null || t == null) return image;
            var img = image;
            if (t.Torn != null && t.Torn.SideSet != Sides.None)
            {
                img = ImageOps.TornEdges(img, t.Torn);
                shift = Add(shift, ImageOps.TornShift(t.Torn));
            }
            var b = t.Border;
            if (b != null && !(b.Width < 1 && (b.Padding < 1 || b.Where == BorderPlacement.Inside) && b.Radius < 1) && !(b.SideSet == Sides.None && b.Radius < 1))
            {
                img = ImageOps.Border(img, b, fallbackColour);
                shift = Add(shift, ImageOps.BorderShift(b));
            }
            if (t.Shadow != null)
            {
                img = ImageOps.DropShadow(img, t.Shadow);
                shift = Add(shift, ImageOps.ShadowShift(t.Shadow));
            }
            return img;
        }

        /// <summary>The template with every pixel amount scaled (for previews on a small copy of the picture).</summary>
        public static PictureTemplate Scaled(PictureTemplate t, double f)
        {
            int S(int px) => px <= 0 ? 0 : Math.Max(1, (int)Math.Round(px * f));
            var c = t.Copy();
            if (c.Torn != null) { c.Torn.Depth = Math.Max(TornOptions.MinDepth, S(c.Torn.Depth)); c.Torn.Size = Math.Max(TornOptions.MinSize, S(c.Torn.Size)); }
            if (c.Border != null) { c.Border.Width = S(c.Border.Width); c.Border.Radius = S(c.Border.Radius); c.Border.Padding = S(c.Border.Padding); }
            if (c.Shadow != null) { c.Shadow.Distance = S(c.Shadow.Distance); c.Shadow.Blur = S(c.Shadow.Blur); c.Shadow.Radius = S(c.Shadow.Radius); }
            return c;
        }

        private static Point Add(Point a, Point b) => new Point(a.X + b.X, a.Y + b.Y);

        // ---------- tool style sets ----------

        /// <summary>A whole set from a few colours: the main ink, the callout fill, the highlighter, and an optional label fill for text.</summary>
        /// <param name="glow">Neon glow (px) on the drawn lines, arrows, boxes, circles and pen; 0 = none.</param>
        private static StyleSet Set(string name, string main, string soft, string highlight, double stroke = 4, bool shadow = false, string label = "", string labelText = null, double glow = 0)
        {
            ToolPreset P(Tool t, string colour, double w = 0, string fill = "", bool sh = false, double fontSize = 0, ShapeKind? shape = null, double zoom = 0, double amount = 0) =>
                new ToolPreset { Tool = t.ToString(), Name = name, Colour = colour, Stroke = w, Fill = fill, Font = "", FontSize = fontSize, Shadow = sh, Shape = shape?.ToString() ?? "", Zoom = zoom, Amount = amount, Mode = "",
                                 Glow = Annotation.TakesGlow(t) ? glow : 0 };
            return new StyleSet
            {
                Name = name, BuiltIn = true,
                Looks = new List<ToolPreset>
                {
                    P(Tool.Arrow, main, stroke, sh: shadow),
                    P(Tool.Line, main, stroke, sh: shadow),
                    P(Tool.Rectangle, main, stroke, sh: shadow),
                    P(Tool.Ellipse, main, stroke, sh: shadow),
                    P(Tool.Pen, main, stroke, sh: shadow),
                    P(Tool.Highlight, highlight, amount: 45),
                    P(Tool.Text, labelText ?? main, 3, label, label.Length > 0 || shadow, 20),
                    P(Tool.Callout, main, 3, soft, shadow, shape: ShapeKind.Rounded),
                    P(Tool.Step, main, stroke, sh: shadow),
                    P(Tool.Magnify, main, Math.Max(3, stroke), sh: true, shape: ShapeKind.Ellipse, zoom: 2),
                },
            };
        }

        private static readonly StyleSet[] ShippedSets =
        {
            Set("Classic red", "#E53935", "#FFFFFF", "#FFEB3B"),
            Set("Ocean blue", "#1E88E5", "#E3F2FD", "#40C4FF"),
            Set("Forest green", "#2E7D32", "#E8F5E9", "#76FF03"),
            Set("Royal purple", "#8E24AA", "#F3E5F5", "#FF4081"),
            Set("Fine ink", "#212121", "#FAFAFA", "#FFEB3B", stroke: 2),
            Set("Bold contrast", "#FFD600", "#212121", "#FFEB3B", stroke: 6, shadow: true, label: "#212121"),
            Set("Labels on slate", "#FF7043", "#263238", "#FFEB3B", shadow: true, label: "#263238", labelText: "#FFFFFF"),
            Set("Neon", "#00E5FF", "#102027", "#00E5FF", label: "#102027", labelText: "#00E5FF", glow: 16),
            Set("Laser red", "#FF1744", "#1A0A0C", "#FF4081", stroke: 3, label: "#1A0A0C", labelText: "#FF8A80", glow: 14),
        };

        public static IReadOnlyList<StyleSet> BuiltInStyleSets => ShippedSets.Select(s => s.Copy()).ToList();

        public static List<StyleSet> StyleSets(AppSettings s) =>
            BuiltInStyleSets.Concat((s.EditorStyleSets ?? new List<StyleSet>()).Where(x => x?.Looks != null && x.Looks.Count > 0).Select(x => { var c = x.Copy(); c.BuiltIn = false; return c; })).ToList();

        public static bool SaveStyleSet(AppSettings s, StyleSet set)
        {
            var name = (set?.Name ?? "").Trim();
            if (name.Length == 0 || set.Looks == null || set.Looks.Count == 0 || ShippedSets.Any(x => SameName(x.Name, name))) return false;
            var c = set.Copy(); c.Name = name; c.BuiltIn = false;
            var list = (s.EditorStyleSets ?? new List<StyleSet>()).Where(x => x != null && !SameName(x.Name, name)).ToList();
            list.Add(c);
            s.EditorStyleSets = list;
            return true;
        }

        public static bool RemoveStyleSet(AppSettings s, string name) => s.EditorStyleSets != null && s.EditorStyleSets.RemoveAll(x => x != null && SameName(x.Name, name)) > 0;

        public static bool RenameStyleSet(AppSettings s, string oldName, string newName)
        {
            newName = (newName ?? "").Trim();
            var x = s.EditorStyleSets?.FirstOrDefault(v => v != null && SameName(v.Name, oldName));
            if (x == null || newName.Length == 0 || StyleSets(s).Any(v => SameName(v.Name, newName) && !SameName(v.Name, oldName))) return false;
            x.Name = newName;
            return true;
        }

        /// <summary>A free name like "My template 2".</summary>
        public static string NewName(IEnumerable<string> taken, string stem)
        {
            var names = new HashSet<string>(taken, StringComparer.OrdinalIgnoreCase);
            for (int i = 1; ; i++)
            {
                var n = stem + (i > 1 ? " " + i : "");
                if (!names.Contains(n)) return n;
            }
        }

        private static bool SameName(string a, string b) => string.Equals((a ?? "").Trim(), (b ?? "").Trim(), StringComparison.OrdinalIgnoreCase);
    }
}
