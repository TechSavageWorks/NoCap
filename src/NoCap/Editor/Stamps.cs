using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NoCap.Editor
{
    internal sealed class StampInfo
    {
        public string Id;       // "check" for built-ins, "user:<file name>" for the user's PNGs
        public string Name;
        public byte[] Data;     // PNG bytes for user stamps, null for built-ins
    }

    /// <summary>
    /// Stamps: NoCap's own vector set (drawn here from geometry, no third-party art) and the user's PNGs in %APPDATA%\NoCap\Stamps.
    /// </summary>
    internal static class Stamps
    {
        public static readonly (string Id, string Name)[] BuiltIn =
        {
            ("check", "Check"), ("cross", "Cross"), ("warning", "Warning"), ("info", "Info"), ("question", "Question"),
            ("star", "Star"), ("heart", "Heart"), ("pin", "Pin"),
            ("arrow-right", "Arrow right"), ("arrow-left", "Arrow left"), ("arrow-up", "Arrow up"), ("arrow-down", "Arrow down"),
            ("n1", "Number 1"), ("n2", "Number 2"), ("n3", "Number 3"), ("n4", "Number 4"), ("n5", "Number 5"),
            ("n6", "Number 6"), ("n7", "Number 7"), ("n8", "Number 8"), ("n9", "Number 9"),
            ("smile", "Happy face"), ("sad", "Sad face"), ("neutral", "Neutral face"), ("wink", "Winking face"), ("surprised", "Surprised face"),
        };

        public const int MaxUserStamps = 80;
        public const long MaxUserStampBytes = 4 * 1024 * 1024;

        public static string Folder => Path.Combine(AppPaths.SettingsDirectory, "Stamps");

        private static readonly Dictionary<string, ImageSource> BuiltInCache = new Dictionary<string, ImageSource>();
        private static readonly ConditionalWeakTable<byte[], ImageSource> UserCache = new ConditionalWeakTable<byte[], ImageSource>();

        public static string NameOf(string id)
        {
            foreach (var b in BuiltIn) if (b.Id == id) return b.Name;
            return id != null && id.StartsWith("user:", StringComparison.Ordinal) ? Path.GetFileNameWithoutExtension(id.Substring(5)) : id;
        }

        /// <summary>The user's PNG stamps (newest names first is not needed; alphabetical), skipping huge or unreadable files.</summary>
        public static List<StampInfo> UserStamps()
        {
            var list = new List<StampInfo>();
            try
            {
                if (!Directory.Exists(Folder)) return list;
                foreach (var f in Directory.EnumerateFiles(Folder, "*.png").OrderBy(f => f, StringComparer.OrdinalIgnoreCase).Take(MaxUserStamps))
                {
                    try
                    {
                        if (new FileInfo(f).Length > MaxUserStampBytes) continue;
                        list.Add(new StampInfo { Id = "user:" + Path.GetFileName(f), Name = Path.GetFileNameWithoutExtension(f), Data = File.ReadAllBytes(f) });
                    }
                    catch (Exception ex) { Log.Warn("Stamp skipped " + f + ": " + ex.Message); }
                }
            }
            catch (Exception ex) { Log.Warn("Stamps folder unreadable: " + ex.Message); }
            return list;
        }

        /// <summary>Natural size for a new stamp: 64 px for built-ins, the PNG's own size (up to 256) for the user's.</summary>
        public static Size DefaultSize(string id, byte[] data)
        {
            if (data == null) return new Size(64, 64);
            if (Get(id, data) is BitmapSource b && b.PixelWidth > 0)
            {
                double s = Math.Min(1, 256.0 / Math.Max(b.PixelWidth, b.PixelHeight));
                return new Size(Math.Max(8, b.PixelWidth * s), Math.Max(8, b.PixelHeight * s));
            }
            return new Size(64, 64);
        }

        public static ImageSource Get(string id, byte[] data)
        {
            if (data != null)
            {
                if (UserCache.TryGetValue(data, out var cached)) return cached;
                ImageSource img = null;
                try
                {
                    var bmp = new BitmapImage();
                    using (var ms = new MemoryStream(data))
                    {
                        bmp.BeginInit();
                        bmp.CacheOption = BitmapCacheOption.OnLoad;
                        bmp.StreamSource = ms;
                        bmp.EndInit();
                    }
                    img = ImageOps.Normalize(bmp);
                }
                catch (Exception ex) { Log.Warn("Stamp image unreadable: " + ex.Message); img = Get("question", null); }
                UserCache.Add(data, img);
                return img;
            }
            id = string.IsNullOrEmpty(id) ? "check" : id;
            lock (BuiltInCache)
            {
                if (BuiltInCache.TryGetValue(id, out var img)) return img;
                var drawing = Build(id);
                var di = new DrawingImage(drawing);
                di.Freeze();
                BuiltInCache[id] = di;
                return di;
            }
        }

        // ---------- the built-in set, drawn on a 64 x 64 grid ----------

        private static Brush B(string hex) { var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); b.Freeze(); return b; }
        private static Pen P(string hex, double w) { var p = new Pen(B(hex), w) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round }; p.Freeze(); return p; }
        private static Geometry G(string data) => Geometry.Parse(data);
        private static readonly Geometry Circle = new EllipseGeometry(new Point(32, 32), 30, 30);

        private static Drawing Build(string id)
        {
            var g = new DrawingGroup();
            // a transparent frame keeps every stamp's drawing 64 x 64, so stretching is uniform
            g.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, 64, 64))));
            void Add(Brush fill, Pen pen, Geometry geo) => g.Children.Add(new GeometryDrawing(fill, pen, geo));
            var white = B("#FFFFFF");
            switch (id)
            {
                case "check":
                    Add(B("#2E9E4F"), P("#FFFFFF", 2.5), Circle);
                    Add(null, P("#FFFFFF", 7), G("M18,33 L28,43 L47,22"));
                    break;
                case "cross":
                    Add(B("#D93025"), P("#FFFFFF", 2.5), Circle);
                    Add(null, P("#FFFFFF", 7), G("M22,22 L42,42 M42,22 L22,42"));
                    break;
                case "warning":
                    Add(B("#F9A825"), P("#5D4300", 2.5), G("M32,5 L61,57 L3,57 Z"));
                    Add(B("#2B2B2B"), null, G("M29,22 H35 L34,42 H30 Z"));
                    Add(B("#2B2B2B"), null, new EllipseGeometry(new Point(32, 49), 3.6, 3.6));
                    break;
                case "info":
                    Add(B("#1E88E5"), P("#FFFFFF", 2.5), Circle);
                    Add(white, null, new EllipseGeometry(new Point(32, 18), 4.5, 4.5));
                    Add(white, null, G("M27,27 H36 V46 H40 V50 H25 V46 H29 V31 H27 Z"));
                    break;
                case "question":
                    Add(B("#8E24AA"), P("#FFFFFF", 2.5), Circle);
                    Add(null, P("#FFFFFF", 6), G("M23,24 A9.5,9.5 0 1 1 37,32 C34,34 32,36 32,40"));
                    Add(white, null, new EllipseGeometry(new Point(32, 49), 4, 4));
                    break;
                case "star":
                    Add(B("#FBC02D"), P("#C68A00", 2.5), StarGeometry());
                    break;
                case "heart":
                    Add(B("#E53935"), P("#B71C1C", 2), G("M32,56 C12,42 5,32 5,21 A13,13 0 0 1 32,15 A13,13 0 0 1 59,21 C59,32 52,42 32,56 Z"));
                    break;
                case "pin":
                    Add(B("#E53935"), P("#8E1B19", 2), G("M32,60 C24,44 14,36 14,24 A18,18 0 0 1 50,24 C50,36 40,44 32,60 Z"));
                    Add(white, null, new EllipseGeometry(new Point(32, 24), 7, 7));
                    break;
                case "arrow-right":
                case "arrow-left":
                case "arrow-up":
                case "arrow-down":
                    double angle = id == "arrow-left" ? 180 : id == "arrow-up" ? -90 : id == "arrow-down" ? 90 : 0;
                    var arrow = G("M5,24 H34 V9 L60,32 L34,55 V40 H5 Z").Clone();
                    arrow.Transform = new RotateTransform(angle, 32, 32);
                    Add(B("#1E88E5"), P("#0D47A1", 2), arrow);
                    break;
                case "smile":
                case "sad":
                case "neutral":
                case "wink":
                case "surprised":
                    Face(g, id);
                    break;
                default:
                    if (id.Length == 2 && id[0] == 'n' && char.IsDigit(id[1]))
                    {
                        Add(B("#1E88E5"), P("#FFFFFF", 2.5), Circle);
                        Add(white, null, DigitGeometry(id.Substring(1)));
                    }
                    else
                    {
                        Add(B("#757575"), P("#FFFFFF", 2.5), Circle);
                        Add(null, P("#FFFFFF", 6), G("M23,24 A9.5,9.5 0 1 1 37,32 C34,34 32,36 32,40"));
                    }
                    break;
            }
            g.Freeze();
            return g;
        }

        private static void Face(DrawingGroup g, string id)
        {
            var dark = B("#3E2723");
            var ink = P("#3E2723", 3.5);
            g.Children.Add(new GeometryDrawing(B("#FDD835"), P("#C49000", 2.5), Circle));
            if (id == "wink") g.Children.Add(new GeometryDrawing(null, ink, G("M18,25 Q23,21 28,25")));
            else g.Children.Add(new GeometryDrawing(dark, null, new EllipseGeometry(new Point(23, 25), 3.5, id == "surprised" ? 5 : 4.5)));
            g.Children.Add(new GeometryDrawing(dark, null, new EllipseGeometry(new Point(41, 25), 3.5, id == "surprised" ? 5 : 4.5)));
            switch (id)
            {
                case "smile": case "wink": g.Children.Add(new GeometryDrawing(null, ink, G("M19,38 Q32,51 45,38"))); break;
                case "sad": g.Children.Add(new GeometryDrawing(null, ink, G("M20,47 Q32,36 44,47"))); break;
                case "neutral": g.Children.Add(new GeometryDrawing(null, ink, G("M21,43 H43"))); break;
                case "surprised": g.Children.Add(new GeometryDrawing(dark, null, new EllipseGeometry(new Point(32, 44), 6, 7.5))); break;
            }
        }

        private static Geometry StarGeometry()
        {
            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                for (int i = 0; i < 10; i++)
                {
                    double r = i % 2 == 0 ? 29 : 12.5, a = -Math.PI / 2 + i * Math.PI / 5;
                    var p = new Point(32 + r * Math.Cos(a), 34 + r * Math.Sin(a));
                    if (i == 0) ctx.BeginFigure(p, true, true); else ctx.LineTo(p, true, true);
                }
            }
            geo.Freeze();
            return geo;
        }

        private static Geometry DigitGeometry(string digit)
        {
#pragma warning disable CS0618 // DPI-independent geometry
            var ft = new FormattedText(digit, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal), 38, Brushes.White);
#pragma warning restore CS0618
            var geo = ft.BuildGeometry(new Point(0, 0));
            var b = geo.Bounds;
            if (b.IsEmpty) return geo;
            var moved = geo.Clone();
            moved.Transform = new TranslateTransform(32 - (b.X + b.Width / 2), 32 - (b.Y + b.Height / 2));
            return moved;
        }
    }
}
