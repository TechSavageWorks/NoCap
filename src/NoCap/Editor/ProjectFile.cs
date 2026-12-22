using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NoCap.Capture;

namespace NoCap.Editor
{
    /// <summary>
    /// A .nocap project: a zip holding base.png (the image without markup), items.json (every markup item, still editable)
    /// and info.json (title and capture details). Both JSON files carry the format version.
    /// </summary>
    internal static class ProjectFile
    {
        public const int Version = 1;
        public const string Extension = ".nocap";

        internal sealed class Data
        {
            public BitmapSource Image;
            public List<Annotation> Items = new List<Annotation>();
            public CaptureInfo Info;
            public string Title;
            public int Version;
            public string ImageHash;
            public EditorDocument.State[] Undo = Array.Empty<EditorDocument.State>();
            public EditorDocument.State[] Redo = Array.Empty<EditorDocument.State>();
        }

        public static bool IsProject(string path) => path != null && path.EndsWith(Extension, StringComparison.OrdinalIgnoreCase);

        public static void Save(string path, BitmapSource image, IEnumerable<Annotation> items, CaptureInfo info, string title,
            IEnumerable<EditorDocument.State> undo = null, IEnumerable<EditorDocument.State> redo = null, string imageHash = null, BitmapSource preview = null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".partial";
            try
            {
                using (var fs = File.Create(temp))
                using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
                {
                    WriteImage(zip, "base.png", image);
                    if (preview != null) WriteImage(zip, "preview.png", preview);
                    WriteItems(zip, "items.json", items);
                    WriteJson(zip, "info.json", ToDto(info, title));
                    if (undo != null || redo != null || imageHash != null)
                    {
                        var images = new Dictionary<BitmapSource, string> { [image] = "base.png" };
                        string[] WriteHistory(string stack, IEnumerable<EditorDocument.State> states)
                        {
                            if (states == null) return Array.Empty<string>();
                            return states.Select((state, i) =>
                            {
                                string prefix = stack + "/" + i;
                                if (!images.TryGetValue(state.Image, out string name))
                                {
                                    name = prefix + ".png";
                                    WriteImage(zip, name, state.Image);
                                    images.Add(state.Image, name);
                                }
                                WriteItems(zip, prefix + ".json", state.Items);
                                return name;
                            }).ToArray();
                        }
                        WriteJson(zip, "history.json", new HistoryDto
                        {
                            ImageHash = imageHash, Undo = WriteHistory("undo", undo), Redo = WriteHistory("redo", redo),
                        });
                    }
                }
                if (File.Exists(path)) File.Replace(temp, path, null, true);
                else File.Move(temp, path);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        public static Data Load(string path)
        {
            using (var fs = File.OpenRead(path))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Read))
            {
                var items = ReadJson<ItemsDto>(zip, "items.json");
                if (items?.Version > Version) throw new InvalidDataException("Update NoCap to open this newer project.");
                var info = ReadJson<InfoDto>(zip, "info.json");
                var image = ReadImage(zip, "base.png");
                var cached = new Dictionary<string, BitmapSource> { ["base.png"] = image };
                var history = ReadJson<HistoryDto>(zip, "history.json");
                EditorDocument.State[] ReadHistory(string stack, string[] names)
                {
                    return (names ?? Array.Empty<string>()).Select((name, i) =>
                    {
                        if (!cached.TryGetValue(name, out var bitmap))
                        {
                            bitmap = ReadImage(zip, name);
                            cached.Add(name, bitmap);
                        }
                        return new EditorDocument.State { Image = bitmap, Items = ReadItems(ReadJson<ItemsDto>(zip, stack + "/" + i + ".json")) };
                    }).ToArray();
                }
                return new Data
                {
                    Image = image, Items = ReadItems(items), Version = items?.Version ?? Version,
                    Title = info?.Title, Info = FromDto(info), ImageHash = history?.ImageHash,
                    Undo = ReadHistory("undo", history?.Undo), Redo = ReadHistory("redo", history?.Redo),
                };
            }
        }

        private static void WriteImage(ZipArchive zip, string name, BitmapSource image)
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            using (var buffer = new MemoryStream())
            {
                encoder.Save(buffer);
                buffer.Position = 0;
                using (var entry = zip.CreateEntry(name, CompressionLevel.NoCompression).Open()) buffer.CopyTo(entry);
            }
        }

        private static BitmapSource ReadImage(ZipArchive zip, string name)
        {
            var entry = zip.GetEntry(name) ?? throw new InvalidDataException("Project image is missing: " + name);
            using (var input = entry.Open())
            using (var buffer = new MemoryStream())
            {
                input.CopyTo(buffer);
                buffer.Position = 0;
                var decoder = BitmapDecoder.Create(buffer, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                return ImageOps.Normalize(decoder.Frames[0]);
            }
        }

        private static void WriteItems(ZipArchive zip, string name, IEnumerable<Annotation> items) =>
            WriteJson(zip, name, new ItemsDto { Version = Version, Items = items.Select(ToDto).ToList() });

        private static List<Annotation> ReadItems(ItemsDto items) =>
            (items?.Items ?? new List<ItemDto>()).Select(FromDto).Where(a => a != null).ToList();

        [DataContract]
        private sealed class HistoryDto
        {
            [DataMember] public string ImageHash;
            [DataMember] public string[] Undo;
            [DataMember] public string[] Redo;
        }

        /// <summary>Thumbnail of a project's preview for the recent strip (decoded small).</summary>
        public static BitmapSource Thumbnail(string path, int height)
        {
            using (var fs = File.OpenRead(path))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Read))
            {
                var e = zip.GetEntry("preview.png") ?? zip.GetEntry("base.png");
                if (e == null) return null;
                using (var s = e.Open())
                using (var ms = new MemoryStream())
                {
                    s.CopyTo(ms);
                    ms.Position = 0;
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.DecodePixelHeight = height;
                    bmp.StreamSource = ms;
                    bmp.EndInit();
                    bmp.Freeze();
                    return bmp;
                }
            }
        }

        // ---------- json ----------

        private static readonly DataContractJsonSerializerSettings JsonSettings = new DataContractJsonSerializerSettings { UseSimpleDictionaryFormat = true };

        private static void WriteJson<T>(ZipArchive zip, string name, T value)
        {
            using (var s = zip.CreateEntry(name, CompressionLevel.Optimal).Open())
            using (var writer = JsonReaderWriterFactory.CreateJsonWriter(s, Encoding.UTF8, false, true, "  "))
                new DataContractJsonSerializer(typeof(T), JsonSettings).WriteObject(writer, value);
        }

        private static T ReadJson<T>(ZipArchive zip, string name) where T : class
        {
            var e = zip.GetEntry(name);
            if (e == null) return null;
            using (var s = e.Open()) return (T)new DataContractJsonSerializer(typeof(T), JsonSettings).ReadObject(s);
        }

        private static double[] P(Point p) => new[] { Math.Round(p.X, 3), Math.Round(p.Y, 3) };
        private static Point P(double[] v) => v != null && v.Length >= 2 ? new Point(v[0], v[1]) : new Point();

        private static ItemDto ToDto(Annotation a) => new ItemDto
        {
            Kind = a.Kind.ToString(), A = P(a.A), B = P(a.B), Colour = ImageOps.Hex(a.Colour), Stroke = a.Stroke, Text = a.Text ?? "", Number = a.Number,
            Fill = a.HasFill ? ImageOps.Hex(a.Fill) : "", Font = a.Font ?? "", FontPx = a.FontPx, Shadow = a.Shadow,
            Points = a.Points?.SelectMany(p => P(p)).ToArray(), Tail = P(a.Tail), Shape = a.Shape.ToString(), Source = P(a.Source), Zoom = a.Zoom, Amount = a.Amount,
            StampId = a.StampId ?? "", StampData = a.StampData != null ? Convert.ToBase64String(a.StampData) : null,
            // v0.1.11: written only when not the default, so a project without them opens exactly as before
            Mode = a.Kind == Tool.Magnify && a.Mode != MagnifyMode.Callout ? a.Mode.ToString() : null,
            Outline = a.Outline?.SelectMany(p => new[] { Math.Round(p.X, 5), Math.Round(p.Y, 5) }).ToArray(),
            // v0.1.36: borders; missing = the kind's usual (a white ring on steps, none elsewhere)
            Border = Annotation.TakesBorder(a.Kind) ? Annotation.BorderText(a.Kind, a.BorderColour) : null,
            BorderWidth = Annotation.TakesBorder(a.Kind) ? a.BorderWidth : 0,
            Line = a.BorderLine != LineStyle.Solid ? a.BorderLine.ToString() : null,
            DashLength = a.BorderLine == LineStyle.Dashed ? a.DashLength : 0,
            DashGap = a.BorderLine != LineStyle.Solid ? a.DashGap : 0,
            // v0.1.41: feathered edges and neon glow; missing = sharp, no glow
            Feather = Annotation.TakesFeather(a.Kind) ? a.Feather : 0,
            Glow = Annotation.TakesGlow(a.Kind) ? a.Glow : 0,
            GlowStrength = Annotation.TakesGlow(a.Kind) && a.Glow > 0 ? a.GlowStrength : 0,
            Anchors = a.Anchors?.SelectMany(n => P(n.At).Concat(P(n.In)).Concat(P(n.Out))).ToArray(),
            ClosedPath = a.ClosedPath,
            StampNeonGlow = a.Kind == Tool.Stamp && a.StampNeonGlow,
            CombineNeonCores = Annotation.TakesGlow(a.Kind) && a.CombineNeonCores,
            Angle = a.Angle,
        };

        private static Annotation FromDto(ItemDto d)
        {
            if (d == null || !Enum.TryParse(d.Kind, out Tool kind)) return null; // a tool from a newer NoCap is skipped
            var a = new Annotation
            {
                Kind = kind, A = P(d.A), B = P(d.B), Colour = ImageOps.ParseColour(d.Colour, Colors.Red), Stroke = Math.Max(0, d.Stroke), Text = d.Text ?? "", // stroke kept as saved: stamps use 0
                Number = d.Number, Fill = ImageOps.ParseColour(d.Fill, Colors.Transparent), Font = d.Font ?? "", FontPx = d.FontPx, Shadow = d.Shadow,
                Tail = P(d.Tail), Source = P(d.Source), Zoom = d.Zoom > 0 ? d.Zoom : 2, StampId = d.StampId ?? "", Amount = Math.Max(0, d.Amount),
            };
            if (Enum.TryParse(d.Shape, out ShapeKind shape)) a.Shape = shape;
            if (!string.IsNullOrEmpty(d.Mode) && Enum.TryParse(d.Mode, out MagnifyMode mode)) a.Mode = mode;
            a.BorderColour = Annotation.TakesBorder(kind) ? Annotation.ParseBorder(kind, d.Border) : Colors.Transparent;
            a.BorderWidth = Math.Max(0, d.BorderWidth);
            if (!string.IsNullOrEmpty(d.Line) && Enum.TryParse(d.Line, out LineStyle line)) a.BorderLine = line;
            a.DashLength = Math.Max(0, d.DashLength); a.DashGap = Math.Max(0, d.DashGap);
            a.Feather = Annotation.TakesFeather(kind) ? Math.Max(0, d.Feather) : 0;
            a.Glow = Annotation.TakesGlow(kind) ? Math.Max(0, d.Glow) : 0;
            a.GlowStrength = Math.Max(0, d.GlowStrength);
            a.StampNeonGlow = kind == Tool.Stamp && d.StampNeonGlow;
            a.CombineNeonCores = Annotation.TakesGlow(kind) && d.CombineNeonCores;
            if (d.Outline != null && d.Outline.Length >= 6)
            {
                a.Outline = new List<Point>();
                for (int i = 0; i + 1 < d.Outline.Length; i += 2) a.Outline.Add(new Point(d.Outline[i], d.Outline[i + 1]));
            }
            if (d.Anchors != null && d.Anchors.Length >= 12 && d.Anchors.Length % 6 == 0)
            {
                a.Anchors = new List<PathAnchor>();
                for (int i = 0; i < d.Anchors.Length; i += 6)
                    a.Anchors.Add(new PathAnchor(new Point(d.Anchors[i], d.Anchors[i + 1]))
                    {
                        In = new Point(d.Anchors[i + 2], d.Anchors[i + 3]),
                        Out = new Point(d.Anchors[i + 4], d.Anchors[i + 5]),
                    });
                a.ClosedPath = d.ClosedPath && a.Anchors.Count >= 3;
            }
            if (a.KeepsAngle) a.Angle = Annotation.NormalAngle(d.Angle);
            if (d.Points != null)
            {
                a.Points = new List<Point>();
                for (int i = 0; i + 1 < d.Points.Length; i += 2) a.Points.Add(new Point(d.Points[i], d.Points[i + 1]));
            }
            if (!string.IsNullOrEmpty(d.StampData)) { try { a.StampData = Convert.FromBase64String(d.StampData); } catch (FormatException) { } }
            return a;
        }

        private static InfoDto ToDto(CaptureInfo i, string title) => new InfoDto
        {
            Version = Version, Title = title ?? "", App = "NoCap " + AppPaths.CurrentVersionText,
            Captured = i?.Time.ToString("o", CultureInfo.InvariantCulture), AppName = i?.AppName, ProcessPath = i?.ProcessPath, WindowTitle = i?.WindowTitle,
            Url = i?.Url, Monitor = i?.Monitor, Mode = i?.Mode, HasInfo = i != null,
            Bounds = i == null ? null : new[] { i.Bounds.X, i.Bounds.Y, i.Bounds.Width, i.Bounds.Height },
        };

        private static CaptureInfo FromDto(InfoDto d)
        {
            if (d == null || !d.HasInfo) return null;
            var i = new CaptureInfo { AppName = d.AppName ?? "", ProcessPath = d.ProcessPath ?? "", WindowTitle = d.WindowTitle ?? "", Url = d.Url ?? "", Monitor = d.Monitor ?? "", Mode = d.Mode ?? "" };
            if (DateTime.TryParse(d.Captured, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var t)) i.Time = t;
            if (d.Bounds != null && d.Bounds.Length == 4) i.Bounds = new System.Drawing.Rectangle(d.Bounds[0], d.Bounds[1], d.Bounds[2], d.Bounds[3]);
            return i;
        }
    }

    [DataContract]
    public sealed class ItemsDto
    {
        [DataMember(Name = "version", Order = 1)] public int Version { get; set; }
        [DataMember(Name = "items", Order = 2)] public List<ItemDto> Items { get; set; }
    }

    [DataContract]
    public sealed class ItemDto
    {
        [DataMember(Name = "kind", Order = 1)] public string Kind { get; set; }
        [DataMember(Name = "a", Order = 2)] public double[] A { get; set; }
        [DataMember(Name = "b", Order = 3)] public double[] B { get; set; }
        [DataMember(Name = "colour", Order = 4)] public string Colour { get; set; }
        [DataMember(Name = "stroke", Order = 5)] public double Stroke { get; set; }
        [DataMember(Name = "text", Order = 6, EmitDefaultValue = false)] public string Text { get; set; }
        [DataMember(Name = "number", Order = 7, EmitDefaultValue = false)] public int Number { get; set; }
        [DataMember(Name = "fill", Order = 8, EmitDefaultValue = false)] public string Fill { get; set; }
        [DataMember(Name = "font", Order = 9, EmitDefaultValue = false)] public string Font { get; set; }
        [DataMember(Name = "fontPx", Order = 10, EmitDefaultValue = false)] public double FontPx { get; set; }
        [DataMember(Name = "shadow", Order = 11, EmitDefaultValue = false)] public bool Shadow { get; set; }
        [DataMember(Name = "points", Order = 12, EmitDefaultValue = false)] public double[] Points { get; set; }
        [DataMember(Name = "tail", Order = 13)] public double[] Tail { get; set; }
        [DataMember(Name = "shape", Order = 14)] public string Shape { get; set; }
        [DataMember(Name = "source", Order = 15)] public double[] Source { get; set; }
        [DataMember(Name = "zoom", Order = 16)] public double Zoom { get; set; }
        [DataMember(Name = "stamp", Order = 17, EmitDefaultValue = false)] public string StampId { get; set; }
        [DataMember(Name = "stampPng", Order = 18, EmitDefaultValue = false)] public string StampData { get; set; }
        [DataMember(Name = "amount", Order = 19, EmitDefaultValue = false)] public double Amount { get; set; }
        [DataMember(Name = "mode", Order = 20, EmitDefaultValue = false)] public string Mode { get; set; }        // magnifier: "InPlace"; missing = Callout
        [DataMember(Name = "outline", Order = 21, EmitDefaultValue = false)] public double[] Outline { get; set; } // freeform lasso, x,y pairs 0..1 in the item's box
        [DataMember(Name = "border", Order = 22, EmitDefaultValue = false)] public string Border { get; set; }      // "#RRGGBB", "none", or missing = the kind's usual
        [DataMember(Name = "borderWidth", Order = 23, EmitDefaultValue = false)] public double BorderWidth { get; set; } // 0 = the usual
        [DataMember(Name = "line", Order = 24, EmitDefaultValue = false)] public string Line { get; set; }          // "Dashed" or "Dotted"; missing = solid
        [DataMember(Name = "feather", Order = 25, EmitDefaultValue = false)] public double Feather { get; set; }    // soft edge px; missing = sharp
        [DataMember(Name = "glow", Order = 26, EmitDefaultValue = false)] public double Glow { get; set; }          // neon glow px; missing = off
        [DataMember(Name = "glowStrength", Order = 27, EmitDefaultValue = false)] public double GlowStrength { get; set; } // %; missing = the usual
        [DataMember(Name = "dash", Order = 28, EmitDefaultValue = false)] public double DashLength { get; set; }    // px, 0 = the usual
        [DataMember(Name = "combineNeonCores", Order = 33, EmitDefaultValue = false)] public bool CombineNeonCores { get; set; }
        [DataMember(Name = "anchors", Order = 31, EmitDefaultValue = false)] public double[] Anchors { get; set; }
        [DataMember(Name = "closedPath", Order = 32, EmitDefaultValue = false)] public bool ClosedPath { get; set; }
        [DataMember(Name = "stampNeonGlow", Order = 30, EmitDefaultValue = false)] public bool StampNeonGlow { get; set; }
        [DataMember(Name = "angle", Order = 34, EmitDefaultValue = false)] public double Angle { get; set; }      // degrees clockwise round the middle; missing = upright
        [DataMember(Name = "gap", Order = 29, EmitDefaultValue = false)] public double DashGap { get; set; }        // px (dotted: centre to centre), 0 = the usual
    }

    [DataContract]
    public sealed class InfoDto
    {
        [DataMember(Name = "version", Order = 1)] public int Version { get; set; }
        [DataMember(Name = "title", Order = 2)] public string Title { get; set; }
        [DataMember(Name = "app", Order = 3)] public string App { get; set; }
        [DataMember(Name = "hasCaptureInfo", Order = 4)] public bool HasInfo { get; set; }
        [DataMember(Name = "captured", Order = 5, EmitDefaultValue = false)] public string Captured { get; set; }
        [DataMember(Name = "appName", Order = 6, EmitDefaultValue = false)] public string AppName { get; set; }
        [DataMember(Name = "processPath", Order = 7, EmitDefaultValue = false)] public string ProcessPath { get; set; }
        [DataMember(Name = "windowTitle", Order = 8, EmitDefaultValue = false)] public string WindowTitle { get; set; }
        [DataMember(Name = "url", Order = 9, EmitDefaultValue = false)] public string Url { get; set; }
        [DataMember(Name = "bounds", Order = 10, EmitDefaultValue = false)] public int[] Bounds { get; set; }
        [DataMember(Name = "monitor", Order = 11, EmitDefaultValue = false)] public string Monitor { get; set; }
        [DataMember(Name = "mode", Order = 12, EmitDefaultValue = false)] public string Mode { get; set; }
    }
}
