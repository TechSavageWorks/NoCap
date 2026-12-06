using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;
using System.Text;
using NoCap.Text;

namespace NoCap.Guides
{
    /// <summary>Which version of a guide to export. Client-facing leaves out engineer-only steps, commands and notes.</summary>
    internal enum GuideVariant { Engineering, ClientFacing }

    /// <summary>
    /// A process or tutorial document: a title, a summary and numbered steps. Stored as guide.json in its own folder
    /// (see <see cref="GuideStore"/>); unknown fields from a newer NoCap are kept (IExtensibleDataObject).
    /// </summary>
    [DataContract]
    internal sealed class Guide : IExtensibleDataObject
    {
        public const int CurrentFormat = 1;

        [DataMember(Order = 1)] public int Format { get; set; }
        [DataMember(Order = 2)] public string Id { get; set; }
        [DataMember(Order = 3)] public string Title { get; set; }
        [DataMember(Order = 4)] public string Summary { get; set; }
        [DataMember(Order = 5)] public bool IsTemplate { get; set; }
        [DataMember(Order = 6)] public string Created { get; set; }     // ISO 8601 UTC
        [DataMember(Order = 7)] public string Modified { get; set; }    // ISO 8601 UTC
        [DataMember(Order = 8)] public string FromTemplate { get; set; } // template id this guide was started from, or null
        [DataMember(Order = 9)] public List<GuideStep> Steps { get; set; }
        [DataMember(Order = 10, EmitDefaultValue = false)] public GuideMarkerStyle MarkerDefault { get; set; }
        [DataMember(Order = 11, EmitDefaultValue = false)] public string HideFill { get; set; }
        [DataMember(Order = 12, EmitDefaultValue = false)] public GuideBranding Branding { get; set; }

        public GuideMarker NewMarker(double x, double y) => new GuideMarker
        {
            X = x, Y = y, Style = MarkerDefault == null ? null : GuideJson.Clone(MarkerDefault)
        };

        public GuideBox NewHiddenArea(System.Windows.Rect area)
        {
            double x = Math.Floor(area.Left), y = Math.Floor(area.Top);
            return new GuideBox { X = x, Y = y, Width = Math.Ceiling(area.Right) - x,
                Height = Math.Ceiling(area.Bottom) - y, Fill = HideFill ?? GuideBox.Surrounding };
        }

        public ExtensionDataObject ExtensionData { get; set; }

        /// <summary>The folder this guide was loaded from or saved to (not stored).</summary>
        public string Folder { get; set; }

        public Guide() => SetDefaults();
        [OnDeserializing] private void OnDeserializing(StreamingContext c) => SetDefaults();

        private void SetDefaults()
        {
            Format = CurrentFormat;
            Id = NewId();
            Title = "";
            Summary = "";
            Created = Modified = Now();
            Steps = new List<GuideStep>();
        }

        [OnDeserialized]
        private void OnDeserialized(StreamingContext c)
        {
            if (string.IsNullOrWhiteSpace(Id)) Id = NewId();
            Title = Title ?? ""; Summary = Summary ?? "";
            Steps = (Steps ?? new List<GuideStep>()).Where(s => s != null).ToList();
        }

        public static string NewId() => System.Guid.NewGuid().ToString("N");
        public static string Now() => DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture);

        public string DisplayTitle => string.IsNullOrWhiteSpace(Title) ? (IsTemplate ? "Untitled template" : "Untitled guide") : Title.Trim();

        public void MoveStep(int from, int to)
        {
            if (from < 0 || from >= Steps.Count) return;
            to = Math.Max(0, Math.Min(Steps.Count - 1, to));
            if (from == to) return;
            var s = Steps[from];
            Steps.RemoveAt(from);
            Steps.Insert(to, s);
        }

        /// <summary>The steps an export of this variant shows, in order.</summary>
        public List<GuideStep> StepsFor(GuideVariant variant) =>
            Steps.Where(s => variant == GuideVariant.Engineering || !s.EngineerOnly).ToList();
    }

    [DataContract]
    internal sealed class GuideStep : IExtensibleDataObject
    {
        [DataMember(Order = 1)] public string Id { get; set; }
        [DataMember(Order = 2)] public string Title { get; set; }
        /// <summary>What to do in this step, in full (never "same as above").</summary>
        [DataMember(Order = 3)] public string Text { get; set; }
        /// <summary>Optional command or code, shown in a monospace block with a copy button.</summary>
        [DataMember(Order = 4)] public string Command { get; set; }
        /// <summary>The command is left out of client-facing exports.</summary>
        [DataMember(Order = 5)] public bool CommandEngineerOnly { get; set; }
        /// <summary>Note for engineers only; never in client-facing exports.</summary>
        [DataMember(Order = 6)] public string EngineerNote { get; set; }
        /// <summary>The whole step is left out of client-facing exports.</summary>
        [DataMember(Order = 7)] public bool EngineerOnly { get; set; }
        /// <summary>Image file name inside the guide's images folder, or empty for a text-only step.</summary>
        [DataMember(Order = 8)] public string Image { get; set; }
        /// <summary>Click markers drawn over the image (pixel coordinates), burned in only on export.</summary>
        [DataMember(Order = 9)] public List<GuideMarker> Markers { get; set; }
        /// <summary>Areas hidden on export (pixel rectangles).</summary>
        [DataMember(Order = 10)] public List<GuideBox> Hidden { get; set; }
        /// <summary>Where the capture came from (app or window), for the step list.</summary>
        [DataMember(Order = 11)] public string Source { get; set; }

        public ExtensionDataObject ExtensionData { get; set; }

        public GuideStep() => SetDefaults();
        [OnDeserializing] private void OnDeserializing(StreamingContext c) => SetDefaults();

        private void SetDefaults()
        {
            Id = Guide.NewId();
            Title = ""; Text = ""; Command = ""; EngineerNote = ""; Image = ""; Source = "";
            CommandEngineerOnly = true; // commands are engineering detail unless the step says otherwise
            Markers = new List<GuideMarker>();
            Hidden = new List<GuideBox>();
        }

        [OnDeserialized]
        private void OnDeserialized(StreamingContext c)
        {
            if (string.IsNullOrWhiteSpace(Id)) Id = Guide.NewId();
            Title = Title ?? ""; Text = Text ?? ""; Command = Command ?? ""; EngineerNote = EngineerNote ?? ""; Image = Image ?? ""; Source = Source ?? "";
            Markers = (Markers ?? new List<GuideMarker>()).Where(m => m != null).ToList();
            Hidden = (Hidden ?? new List<GuideBox>()).Where(b => b != null).ToList();
        }

        public bool HasImage => !string.IsNullOrEmpty(Image);
        public bool ShowsCommand(GuideVariant v) => !string.IsNullOrWhiteSpace(Command) && (v == GuideVariant.Engineering || !CommandEngineerOnly);
        public bool ShowsNote(GuideVariant v) => !string.IsNullOrWhiteSpace(EngineerNote) && v == GuideVariant.Engineering;

        /// <summary>A copy with a new id (the image file is copied by the store).</summary>
        public GuideStep CloneShallow()
        {
            var c = GuideJson.Clone(this);
            c.Id = Guide.NewId();
            return c;
        }
    }

    [DataContract]
    internal sealed class GuideMarker : IExtensibleDataObject
    {
        [DataMember(Order = 1)] public double X { get; set; }
        [DataMember(Order = 2)] public double Y { get; set; }
        [DataMember(Order = 3)] public string Kind { get; set; } = "click";
        [DataMember(Order = 4, EmitDefaultValue = false)] public GuideMarkerStyle Style { get; set; }
        public ExtensionDataObject ExtensionData { get; set; }
    }

    [DataContract]
    internal sealed class GuideMarkerStyle : IExtensibleDataObject
    {
        public static readonly string[] Shapes = { "Ring", "Square", "Crosshair", "Arrow" };
        [DataMember(Order = 1, EmitDefaultValue = false)] public string Shape { get; set; }
        [DataMember(Order = 2, EmitDefaultValue = false)] public string Colour { get; set; }
        [DataMember(Order = 3, EmitDefaultValue = false)] public int SizePercent { get; set; }
        [DataMember(Order = 4, EmitDefaultValue = false)] public bool HideNumber { get; set; }
        public int Scale => SizePercent <= 0 ? 100 : Math.Max(25, Math.Min(300, SizePercent));
        public ExtensionDataObject ExtensionData { get; set; }
    }

    [DataContract]
    internal sealed class GuideBox : IExtensibleDataObject
    {
        public const string Surrounding = "auto";
        /// <summary>Blur or pixelate the covered part instead of painting over it. Older versions read these as the dark cover.</summary>
        public const string Blur = "blur", Pixelate = "pixelate";
        [DataMember(Order = 1)] public double X { get; set; }
        [DataMember(Order = 2)] public double Y { get; set; }
        [DataMember(Order = 3)] public double Width { get; set; }
        [DataMember(Order = 4)] public double Height { get; set; }
        // Older guides used an opaque dark cover. New areas specify auto, blur, pixelate or an opaque RGB colour.
        [DataMember(Order = 5, EmitDefaultValue = false)] public string Fill { get; set; }
        public ExtensionDataObject ExtensionData { get; set; }
    }

    /// <summary>JSON read and write for guides (indented UTF-8, the same serializer settings uses).</summary>
    internal static class GuideJson
    {
        private static readonly DataContractJsonSerializerSettingsHolder Holder = new DataContractJsonSerializerSettingsHolder();

        public static string Write<T>(T value)
        {
            using (var ms = new System.IO.MemoryStream())
            {
                using (var w = System.Runtime.Serialization.Json.JsonReaderWriterFactory.CreateJsonWriter(ms, Encoding.UTF8, false, true, "  "))
                    Holder.For(typeof(T)).WriteObject(w, value);
                return Encoding.UTF8.GetString(ms.ToArray());
            }
        }

        public static T Read<T>(string json) where T : class
        {
            using (var ms = new System.IO.MemoryStream(Encoding.UTF8.GetBytes(json ?? "")))
                return (T)Holder.For(typeof(T)).ReadObject(ms);
        }

        public static T Clone<T>(T value) where T : class => Read<T>(Write(value));

        private sealed class DataContractJsonSerializerSettingsHolder
        {
            private readonly System.Runtime.Serialization.Json.DataContractJsonSerializerSettings _settings =
                new System.Runtime.Serialization.Json.DataContractJsonSerializerSettings { UseSimpleDictionaryFormat = true };
            public System.Runtime.Serialization.Json.DataContractJsonSerializer For(Type t) => new System.Runtime.Serialization.Json.DataContractJsonSerializer(t, _settings);
        }
    }

    /// <summary>Turns client details in text into placeholders for reusable templates (uses the smart-redact patterns).</summary>
    internal static class GuideSanitizer
    {
        public static string Placeholder(SensitiveKind kind)
        {
            switch (kind)
            {
                case SensitiveKind.Email: return "<email>";
                case SensitiveKind.IPv4: return "<ip-address>";
                case SensitiveKind.IPv6: return "<ipv6-address>";
                case SensitiveKind.MacAddress: return "<mac-address>";
                case SensitiveKind.UrlWithToken: return "<url>";
                case SensitiveKind.Phone: return "<phone>";
                case SensitiveKind.CardNumber: return "<card-number>";
                case SensitiveKind.Guid: return "<guid>";
                case SensitiveKind.ProductKey: return "<product-key>";
                default: return "<secret>";
            }
        }

        /// <summary>Replaces every sensitive match, line by line. Returns the text unchanged when nothing is found.</summary>
        public static string Sanitize(string text, ref int replaced)
        {
            if (string.IsNullOrEmpty(text)) return text ?? "";
            var lines = text.Replace("\r\n", "\n").Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                var matches = SmartRedactor.FindMatches(lines[i]);
                if (matches.Count == 0) continue;
                var sb = new StringBuilder();
                int at = 0;
                foreach (var m in matches.OrderBy(m => m.Start).ThenByDescending(m => m.Length))
                {
                    if (m.Start < at) continue; // overlaps one already replaced
                    sb.Append(lines[i], at, m.Start - at).Append(Placeholder(m.Kind));
                    at = m.End;
                    replaced++;
                }
                sb.Append(lines[i].Substring(at));
                lines[i] = sb.ToString();
            }
            return string.Join(text.Contains("\r\n") ? "\r\n" : "\n", lines);
        }

        /// <summary>Sanitizes every text field of a guide in place. Returns how many details were replaced.</summary>
        public static int Sanitize(Guide g)
        {
            int n = 0;
            g.Title = Sanitize(g.Title, ref n);
            g.Summary = Sanitize(g.Summary, ref n);
            if (g.Branding != null)
            {
                g.Branding.Company = Sanitize(g.Branding.Company, ref n);
                g.Branding.Header = Sanitize(g.Branding.Header, ref n);
                g.Branding.Footer = Sanitize(g.Branding.Footer, ref n);
            }
            foreach (var s in g.Steps)
            {
                s.Title = Sanitize(s.Title, ref n);
                s.Text = Sanitize(s.Text, ref n);
                s.Command = Sanitize(s.Command, ref n);
                s.EngineerNote = Sanitize(s.EngineerNote, ref n);
                s.Source = Sanitize(s.Source, ref n);
            }
            return n;
        }
    }
}
