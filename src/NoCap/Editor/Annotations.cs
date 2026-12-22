using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace NoCap.Editor
{
    // Values are stored by name in project files; append new tools at the end.
    internal enum Tool { Select, Arrow, Line, Rectangle, Ellipse, Highlight, Text, Step, Pixelate, Crop, Pen, Callout, Blur, Spotlight, Magnify, Stamp, Eyedropper, CutOut, Area, PathPen }

    /// <summary>Outline of a callout, spotlight or magnifier. Stored by name; append new shapes at the end.</summary>
    internal enum ShapeKind { Rounded, Rectangle, Ellipse, Freeform }

    /// <summary>How a magnifier shows its area. Callout (the look before v0.1.11, and the default for older projects): an outline on the area
    /// joined to a loupe beside it. In place: the area is enlarged where it sits, with no connector.</summary>
    internal enum MagnifyMode { Callout, InPlace }

    /// <summary>How a border or outline is drawn. Stored by name; append new styles at the end.</summary>
    internal enum LineStyle { Solid, Dashed, Dotted }

    /// <summary>One markup item, stored in image pixel coordinates so export is exact at any zoom.</summary>
    internal sealed partial class Annotation
    {
        public Tool Kind;
        public Point A, B;            // line/arrow endpoints, or the two corners of a box
        public Color Colour;
        public double Stroke;
        public string Text = "";
        public int Number;

        public Color Fill = Colors.Transparent;   // alpha 0 = no fill
        public string Font = "";                  // empty = Segoe UI
        public double FontPx;                     // 0 = follows the stroke width
        public bool Shadow;
        public List<PathAnchor> Anchors;
        public bool ClosedPath;
        public List<Point> Points;                // freehand pen
        public Point Tail;                        // callout tail tip
        public ShapeKind Shape;                   // callout, spotlight and magnifier outline
        public Point Source;                      // magnifier: centre of the area that is enlarged
        public MagnifyMode Mode;                  // magnifier: callout (default, as before v0.1.11) or in place
        public List<Point> Outline;               // freeform spotlight / magnifier: the lasso, 0..1 inside the shape's box (null = none)
        public double Zoom = 2;                   // magnifier zoom
        public double Amount;                     // spotlight dim / highlight strength in %, 0 = the usual
        public string StampId = "";
        public byte[] StampData;                  // the user's own PNG stamp travels with the item (and the project file)
        public Color? BorderChoice;               // a real border drawn into the picture (TakesBorder kinds); null = the kind's usual
        public Color BorderColour { get => BorderChoice ?? DefaultBorder(Kind); set => BorderChoice = value; } // alpha 0 = none
        public double BorderWidth;                // 0 = the usual width for the kind
        public LineStyle BorderLine;              // solid, dashed or dotted: the border, or the outline of a shape that already has one
        public double DashLength;                 // dashed: length of each dash in px (0 = 3 x the line width)
        public double DashGap;                    // dashed: space between dashes; dotted: dot centre to dot centre, in px (0 = 2 x the line width)
        public double Feather;                    // soft edge in pixels (TakesFeather kinds); 0 = a sharp edge, as before v0.1.41
        public double Glow;                       // neon glow size in pixels (TakesGlow kinds): the line colour glows round a white-hot core; 0 = off
        public bool CombineNeonCores;
        public bool StampNeonGlow;                // image items can use a white-hot outline instead of the soft halo
        public double GlowStrength;               // neon glow intensity in %, 0 = the usual (75)

        // arrows: the stroke the head is sized for, so a neon arrow's core and glow share one head (0 = Stroke)
        private double _headFor;

        // cached blur/pixelate patch; recomputed when the box, strength or base image changes
        private BitmapSource _patch;
        private object _patchKey;
        private BitmapSource _mask;   // feathered blur/pixelate edge
        private object _maskKey;

        public Rect Box => new Rect(A, B);

        public Annotation Clone()
        {
            var c = (Annotation)MemberwiseClone();
            if (Anchors != null) c.Anchors = Anchors.Select(a => a.Clone()).ToList();
            if (Points != null) c.Points = new List<Point>(Points);
            if (Outline != null) c.Outline = new List<Point>(Outline);
            return c;
        }

        /// <summary>Moves every point, the magnified area too (crop, cut out).</summary>
        public void Offset(Vector v)
        {
            A += v; B += v; Tail += v; Source += v;
            if (Points != null) for (int i = 0; i < Points.Count; i++) Points[i] += v;
            if (Anchors != null) foreach (var a in Anchors) a.Map(p => p + v);
        }

        /// <summary>A move by the user: a magnifier keeps looking at the same place.</summary>
        public void MoveBy(Vector v)
        {
            var s = Source;
            Offset(v);
            if (Kind == Tool.Magnify && Mode == MagnifyMode.Callout) Source = s;
        }

        /// <summary>Maps every point through f (rotate, flip, resize the image).</summary>
        public void Transform(Func<Point, Point> f)
        {
            if (Angle != 0) { TransformTurned(f); return; }
            if (Kind == Tool.Text)
            {
                var b = Bounds;
                var centre = new Point(b.X + b.Width / 2, b.Y + b.Height / 2);
                var shift = f(centre) - centre;
                A += shift; B += shift;
                return;
            }
            // a freeform outline is kept relative to the box: map it through the old box and measure it again in the new one (rotate and flip turn it too)
            var outline = Outline != null && Outline.Count > 2 ? MapOutline(Outline, Box).Select(f).ToList() : null;
            A = f(A); B = f(B); Tail = f(Tail); Source = f(Source);
            if (Points != null) for (int i = 0; i < Points.Count; i++) Points[i] = f(Points[i]);
            if (Anchors != null) foreach (var a in Anchors) a.Map(f);
            if (IsBoxed) { var r = new Rect(A, B); A = r.TopLeft; B = r.BottomRight; }
            if (outline != null) Outline = NormaliseOutline(outline, out _);
        }

        public bool IsBoxed => Kind != Tool.Arrow && Kind != Tool.Line && Kind != Tool.Text && Kind != Tool.Step && Kind != Tool.Pen;
        public bool IsResizable => IsBoxed || Kind == Tool.Pen;
        public bool HasText => Kind == Tool.Text || Kind == Tool.Callout;
        public bool HasFill => Fill.A > 0;
        public bool HasBorder => BorderColour.A > 0 && TakesBorder(Kind);

        /// <summary>Kinds that can have a border of their own: colour, width and line style.</summary>
        public static bool TakesBorder(Tool k) => k == Tool.Blur || k == Tool.Pixelate || k == Tool.Highlight || k == Tool.Spotlight || k == Tool.Text || k == Tool.Stamp || k == Tool.Step;
        /// <summary>Kinds whose outline is their line colour and width already; they add only the line style.</summary>
        public static bool TakesOutlineStyle(Tool k) => k == Tool.Rectangle || k == Tool.Ellipse || k == Tool.Callout || k == Tool.Magnify;
        /// <summary>A new or older item's border: numbered steps had a white ring before borders could be changed; the rest had none.</summary>
        public static Color DefaultBorder(Tool k) => k == Tool.Step ? Colors.White : Colors.Transparent;
        /// <summary>A border as saved (project files, tool looks): its colour, "none" where the kind's usual border is turned off, or null for the usual.</summary>
        internal static string BorderText(Tool k, Color c) => c.A > 0 ? (c == DefaultBorder(k) ? null : ImageOps.Hex(c)) : DefaultBorder(k).A > 0 ? "none" : null;
        /// <summary>Reads BorderText back; missing (older files and looks) is the kind's usual border.</summary>
        internal static Color ParseBorder(Tool k, string s) =>
            string.IsNullOrEmpty(s) ? DefaultBorder(k) : s == "none" ? Colors.Transparent : ImageOps.ParseColour(s, DefaultBorder(k));
        /// <summary>The border width drawn: the chosen one, or the usual for the kind.</summary>
        public double BorderPx => BorderWidth > 0 ? BorderWidth : Kind == Tool.Step ? Math.Max(1.5, StepDiameter / 14) : 2;
        /// <summary>Kinds whose edge can be feathered (softened into the picture).</summary>
        public static bool TakesFeather(Tool k) => k == Tool.Line || k == Tool.Arrow || k == Tool.Pen || k == Tool.Rectangle || k == Tool.Ellipse
                                                    || k == Tool.Highlight || k == Tool.Blur || k == Tool.Pixelate || k == Tool.Spotlight || k == Tool.Stamp;
        /// <summary>Drawn kinds that can glow like neon, a laser or a lightsaber.</summary>
        public static bool TakesGlow(Tool k) => k == Tool.Line || k == Tool.Arrow || k == Tool.Pen || k == Tool.Rectangle || k == Tool.Ellipse || k == Tool.Stamp;
        public bool HasFeather => Feather > 0 && TakesFeather(Kind);
        public bool HasGlow => Glow > 0 && TakesGlow(Kind);
        /// <summary>The glow's intensity, 0..1.</summary>
        public double GlowOpacity => (GlowStrength > 0 ? Math.Min(100, GlowStrength) : 75) / 100.0;
        /// <summary>The neon core: the line colour run almost to white, so it looks white-hot inside its colour.</summary>
        public Color GlowCore => WhiteHot(Colour);

        private static Color WhiteHot(Color colour) => Color.FromArgb(colour.A,
            (byte)(colour.R + (255 - colour.R) * 0.8), (byte)(colour.G + (255 - colour.G) * 0.8), (byte)(colour.B + (255 - colour.B) * 0.8));
        /// <summary>Pixels lifted out of the picture with the Select area tool (a stamp carrying its own PNG).</summary>
        public bool IsCapturedPointer => Kind == Tool.Stamp && StampId == NoCap.Capture.CapturedPointer.StampId && StampData != null;
        public bool IsPiece => Kind == Tool.Stamp && StampId == EditorWindow.PieceId && StampData != null;
        /// <summary>Kinds drawn from the picture underneath (blur, pixelate, magnifier), which must see picture pieces too.</summary>
        public bool SamplesPicture => Kind == Tool.Blur || Kind == Tool.Pixelate || Kind == Tool.Magnify;

        /// <summary>Resizes the item to a new box (handles on the selection).</summary>
        public void SetBox(Rect r)
        {
            if (r.Width < 1) r.Width = 1;
            if (r.Height < 1) r.Height = 1;
            if (Kind == Tool.Pen && Points != null && Points.Count > 0)
            {
                var old = PointsBox();
                double sx = old.Width < 0.5 ? 1 : r.Width / old.Width, sy = old.Height < 0.5 ? 1 : r.Height / old.Height;
                for (int i = 0; i < Points.Count; i++) Points[i] = new Point(r.X + (Points[i].X - old.X) * sx, r.Y + (Points[i].Y - old.Y) * sy);
            }
            A = r.TopLeft; B = r.BottomRight;
        }

        public Rect PointsBox()
        {
            if (Points == null || Points.Count == 0) return Box;
            double x0 = Points.Min(p => p.X), y0 = Points.Min(p => p.Y), x1 = Points.Max(p => p.X), y1 = Points.Max(p => p.Y);
            return new Rect(x0, y0, x1 - x0, y1 - y0);
        }

        /// <summary>The box the resize handles act on.</summary>
        public Rect HandleBox => Kind == Tool.Pen ? PointsBox() : Box;

        public FontFamily FontFamilyValue => new FontFamily(string.IsNullOrWhiteSpace(Font) ? "Segoe UI" : Font);
        public double FontSize => FontPx > 0 ? FontPx : Math.Max(12, Stroke * 3.5 + 10);
        public double StepDiameter => Math.Max(22, Stroke * 4 + 18);
        private Thickness TextPadding => HasFill || HasBorder ? new Thickness(8 + (HasBorder ? BorderPx / 2 : 0), 4 + (HasBorder ? BorderPx / 2 : 0), 8 + (HasBorder ? BorderPx / 2 : 0), 4 + (HasBorder ? BorderPx / 2 : 0)) : new Thickness(4, 2, 4, 2);

        /// <summary>The extent of the upright item; Bounds is where it is drawn.</summary>
        internal Rect LocalBounds
        {
            get
            {
                if (Anchors?.Count >= 2)
                {
                    var pathBounds = PathAnchor.GeometryOf(Anchors, ClosedPath).Bounds;
                    if (pathBounds.IsEmpty) pathBounds = new Rect(Anchors[0].At, Anchors[0].At);
                    pathBounds.Inflate(Stroke / 2 + (Kind == Tool.Arrow ? 8 : 2), Stroke / 2 + (Kind == Tool.Arrow ? 8 : 2));
                    return pathBounds;
                }
                switch (Kind)
                {
                    case Tool.Text:
                        var ft = Measure();
                        var p = TextPadding;
                        return new Rect(A.X, A.Y, Math.Max(ft.Width, 8) + p.Left + p.Right, ft.Height + p.Top + p.Bottom);
                    case Tool.Step:
                        double d = StepDiameter;
                        return new Rect(A.X - d / 2, A.Y - d / 2, d, d);
                    case Tool.Pen:
                        var pb = PointsBox(); pb.Inflate(Stroke / 2 + 2, Stroke / 2 + 2); return pb;
                    case Tool.Callout:
                        var cb = Box; cb.Union(Tail); cb.Inflate(Stroke / 2 + 2, Stroke / 2 + 2); return cb;
                    case Tool.Stamp:
                    case Tool.Spotlight:
                    case Tool.Blur:
                    case Tool.Pixelate:
                        return Box;
                    default:
                        var r = Box; r.Inflate(Stroke / 2 + 2, Stroke / 2 + 2); return r;
                }
            }
        }

        public FormattedText Measure() =>
#pragma warning disable CS0618 // PixelsPerDip overload is .NET 4.6.2+, kept simple for one DPI-agnostic image space
            new FormattedText(string.IsNullOrEmpty(Text) ? " " : Text, System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface(FontFamilyValue, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal), FontSize, Brushes.Black);
#pragma warning restore CS0618

        public bool Hit(Point p)
        {
            p = ToLocal(p);
            double tolerance = Math.Max(6, Stroke + 4);
            if (Anchors?.Count >= 2)
            {
                var path = PathAnchor.GeometryOf(Anchors, ClosedPath);
                return (ClosedPath && HasFill && path.FillContains(p)) || path.StrokeContains(new Pen(Brushes.Black, 2 * tolerance), p);
            }
            switch (Kind)
            {
                case Tool.Arrow:
                case Tool.Line:
                    return DistanceToSegment(p, A, B) <= tolerance;
                case Tool.Pen:
                    if (Points == null || Points.Count == 0) return false;
                    if (Points.Count == 1) return (p - Points[0]).Length <= tolerance;
                    for (int i = 1; i < Points.Count; i++) if (DistanceToSegment(p, Points[i - 1], Points[i]) <= tolerance) return true;
                    return false;
                case Tool.Rectangle:
                case Tool.Ellipse:
                    if (HasFill && Box.Contains(p)) return true;
                    var outer = Box; outer.Inflate(tolerance, tolerance);
                    var inner = Box; inner.Inflate(-tolerance, -tolerance);
                    return outer.Contains(p) && (inner.IsEmpty || inner.Width <= 0 || !inner.Contains(p));
                case Tool.Callout:
                    return Box.Contains(p) || DistanceToSegment(p, Centre(Box), Tail) <= tolerance;
                default:
                    return LocalBounds.Contains(p);
            }
        }

        internal static double DistanceToSegment(Point p, Point a, Point b)
        {
            var ab = b - a; var ap = p - a;
            double len = ab.LengthSquared;
            double t = len < 0.001 ? 0 : Math.Max(0, Math.Min(1, (ap.X * ab.X + ap.Y * ab.Y) / len));
            return (p - (a + ab * t)).Length;
        }

        internal static Point Centre(Rect r) => new Point(r.X + r.Width / 2, r.Y + r.Height / 2);

        /// <summary>Area the magnifier enlarges, in image pixels.</summary>
        public Rect SourceRect
        {
            get
            {
                double z = Math.Max(1, Zoom);
                var b = Box;
                var c = Mode == MagnifyMode.InPlace ? Centre(b) : Source; // in place: the area under the loupe's own centre
                return new Rect(c.X - b.Width / z / 2, c.Y - b.Height / z / 2, b.Width / z, b.Height / z);
            }
        }

        /// <summary>Box snapped to whole pixels inside the image (blur, pixelate).</summary>
        public Int32Rect PixelBox(BitmapSource image)
        {
            var r = Angle == 0 ? Box : TurnedBounds(Box);
            int x0 = (int)Math.Max(0, Math.Floor(r.X)), y0 = (int)Math.Max(0, Math.Floor(r.Y));
            int x1 = (int)Math.Min(image.PixelWidth, Math.Ceiling(r.Right)), y1 = (int)Math.Min(image.PixelHeight, Math.Ceiling(r.Bottom));
            return new Int32Rect(x0, y0, Math.Max(0, x1 - x0), Math.Max(0, y1 - y0));
        }

        public double BlurRadius => Math.Max(4, Stroke * 2);
        public int PixelBlock => (int)Math.Max(6, Math.Round(Stroke * 2.5));

        /// <summary>Builds the visual for this item. The base image is needed by blur, pixelate, spotlight and magnify.</summary>
        public UIElement Render(BitmapSource baseImage)
        {
            var el = HasGlow && Kind != Tool.Stamp ? RenderNeon(baseImage) : RenderCore(baseImage);
            // callouts and magnifiers put the shadow on their outline only; a glow takes the place of a shadow
            bool shadow = Shadow && SupportsShadow && !HasGlow && Kind != Tool.Callout && Kind != Tool.Magnify;
            // blur, pixelate and spotlight feather their own edge (a mask, or only the dimmed part); the rest soften the whole drawing
            if (HasFeather && Kind != Tool.Blur && Kind != Tool.Pixelate && Kind != Tool.Spotlight)
            {
                el.Effect = Softened(Feather);
                if (shadow && Angle == 0) el = new Canvas { Children = { el } }; // one effect per element: the shadow goes on a holder
            }
            // blur, pixelate and spotlight turn their own shape: the picture they show stays upright
            if (Angle != 0 && Kind != Tool.Blur && Kind != Tool.Pixelate && Kind != Tool.Spotlight)
            {
                el = Turned(el);
                if (shadow) el = new Canvas { Children = { el } }; // the shadow falls the same way at any angle
            }
            if (shadow) el.Effect = new DropShadowEffect { BlurRadius = 8, ShadowDepth = 3, Direction = 315, Opacity = 0.5, Color = Colors.Black };
            return el;
        }

        private static BlurEffect Softened(double radius) => new BlurEffect { Radius = radius, KernelType = KernelType.Gaussian, RenderingBias = RenderingBias.Quality };

        /// <summary>Neon: a wide soft glow and a tight bright one in the line colour, under a thinner white-hot core.</summary>
        private UIElement RenderNeon(BitmapSource baseImage)
        {
            var host = new Canvas();
            double g = Glow, o = GlowOpacity;
            var wide = NeonLayer(Colour, Stroke + g, false).RenderCore(baseImage);
            wide.Effect = Softened(g); wide.Opacity = o;
            var tight = NeonLayer(Colour, Stroke * 1.5 + g / 4, false).RenderCore(baseImage);
            tight.Effect = Softened(Math.Max(2, g / 3)); tight.Opacity = Math.Min(1, o * 1.2);
            host.Children.Add(wide); host.Children.Add(tight); host.Children.Add(NeonLayer(GlowCore, Math.Max(1, Stroke * 0.55), true).RenderCore(baseImage));
            return host;
        }

        private Annotation NeonLayer(Color colour, double stroke, bool fill)
        {
            var layer = Clone();
            layer.Glow = 0; layer.Feather = 0; layer.Shadow = false; layer._headFor = Stroke;
            layer.Colour = colour; layer.Stroke = stroke;
            if (!fill) layer.Fill = Colors.Transparent;
            return layer;
        }

        public bool HasCombiningNeon => HasGlow && CombineNeonCores && (Kind != Tool.Stamp || StampNeonGlow);

        internal UIElement RenderNeonCore(BitmapSource baseImage) => Turned(RenderUprightNeonCore(baseImage));

        private UIElement RenderUprightNeonCore(BitmapSource baseImage)
        {
            if (Kind != Tool.Stamp)
                return NeonLayer(GlowCore, Math.Max(1, Stroke * 0.55), false).RenderCore(baseImage);
            var source = Stamps.Get(StampId, StampData);
            if (source == null) return new Canvas();
            var host = (Canvas)Boxed(new Canvas());
            var outline = StampOutline(source, host.Width, host.Height);
            var area = new Rect(-Glow, -Glow, host.Width + 2 * Glow, host.Height + 2 * Glow);
            host.Clip = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(area), outline);
            host.Children.Add(StampNeonCore(outline));
            return host;
        }

        public bool SupportsShadow => Kind != Tool.Blur && Kind != Tool.Pixelate && Kind != Tool.Spotlight && Kind != Tool.Highlight && Kind != Tool.Crop;

        private UIElement RenderCore(BitmapSource baseImage)
        {
            var brush = Frozen(Colour);
            if (Anchors?.Count >= 2) return RenderEditablePath(brush);
            switch (Kind)
            {
                case Tool.Line:
                    return Positioned(new Line { X1 = A.X, Y1 = A.Y, X2 = B.X, Y2 = B.Y, Stroke = brush, StrokeThickness = Stroke, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
                case Tool.Arrow:
                    return Positioned(new Path { Data = ArrowGeometry(), Stroke = brush, Fill = brush, StrokeThickness = Stroke, StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
                case Tool.Pen:
                    var pl = new Polyline { Stroke = brush, StrokeThickness = Stroke, StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
                    if (Points != null) foreach (var pt in Points) pl.Points.Add(pt);
                    if (pl.Points.Count == 1) pl.Points.Add(pl.Points[0] + new Vector(0.01, 0));
                    return Positioned(pl);
                case Tool.Rectangle:
                    return Boxed(Dashed(new Rectangle { Stroke = brush, StrokeThickness = Stroke, RadiusX = 2, RadiusY = 2, Fill = HasFill ? Frozen(Fill) : null }));
                case Tool.Ellipse:
                    return Boxed(Dashed(new Ellipse { Stroke = brush, StrokeThickness = Stroke, Fill = HasFill ? Frozen(Fill) : null }));
                case Tool.Highlight:
                    return Boxed(Bordered(new Rectangle { Fill = Frozen(Color.FromArgb(Percent(Amount, 0x70), Colour.R, Colour.G, Colour.B)) }));
                case Tool.Text:
                    return RenderText(brush);
                case Tool.Step:
                    double d = StepDiameter;
                    var g = new Grid { Width = d, Height = d };
                    g.Children.Add(Bordered(new Ellipse { Fill = brush }));
                    g.Children.Add(new TextBlock
                    {
                        Text = Number.ToString(), Foreground = IsLight(Colour) ? Brushes.Black : Brushes.White, FontWeight = FontWeights.Bold,
                        FontSize = d * 0.5, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, FontFamily = FontFamilyValue,
                    });
                    Canvas.SetLeft(g, A.X - d / 2); Canvas.SetTop(g, A.Y - d / 2);
                    return g;
                case Tool.Pixelate:
                case Tool.Blur:
                    return RenderPatch(baseImage);
                case Tool.Spotlight:
                    if (baseImage == null) return new Canvas();
                    // a feathered dim reaches past the picture so only its inner edge softens (the picture's own edge clips it)
                    double m = HasFeather ? Feather * 3 : 0;
                    var dim = new Path
                    {
                        Fill = Frozen(Color.FromArgb(Percent(Amount, 0x99), 0, 0, 0)), IsHitTestVisible = false,
                        Data = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(new Rect(-m, -m, baseImage.PixelWidth + 2 * m, baseImage.PixelHeight + 2 * m)), Turned(ShapeIn(Box))),
                    };
                    if (HasFeather) dim.Effect = Softened(Feather);
                    if (!HasBorder) return dim;
                    var lit = new Canvas { IsHitTestVisible = false };
                    lit.Children.Add(dim);
                    lit.Children.Add(Bordered(new Path { Data = Turned(ShapeIn(Box)) }));
                    return lit;
                case Tool.Magnify:
                    return RenderMagnifier(baseImage, brush);
                case Tool.Callout:
                    return RenderCallout(brush);
                case Tool.Stamp:
                    return RenderStamp();
            }
            return new Canvas();
        }

        public Color StampGlowColour => Colour.A > 0 ? Colour : Colors.DeepSkyBlue;

        private UIElement RenderStamp()
        {
            var source = Stamps.Get(StampId, StampData);
            var image = new Image { Source = source, Stretch = Stretch.Fill };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
            if (!HasBorder && !HasGlow) return Boxed(image);

            var host = (Canvas)Boxed(new Canvas());
            image.Width = host.Width;
            image.Height = host.Height;
            if (HasGlow && !StampNeonGlow)
            {
                image.Effect = new DropShadowEffect
                {
                    Color = StampGlowColour, ShadowDepth = 0, BlurRadius = Glow,
                    Opacity = GlowOpacity, RenderingBias = RenderingBias.Quality,
                };
            }
            if (source != null && (HasBorder || (HasGlow && StampNeonGlow)))
            {
                var outline = StampOutline(source, host.Width, host.Height);
                Path Edge(Color colour, double width) => new Path
                {
                    Data = outline, Stroke = Frozen(colour), StrokeThickness = width, StrokeLineJoin = PenLineJoin.Round,
                };
                if (HasGlow && StampNeonGlow)
                {
                    var wide = Edge(StampGlowColour, Glow);
                    wide.Effect = Softened(Glow);
                    wide.Opacity = GlowOpacity;
                    var tight = Edge(StampGlowColour, Math.Max(2, Glow / 2));
                    tight.Effect = Softened(Math.Max(2, Glow / 3));
                    tight.Opacity = Math.Min(1, GlowOpacity * 1.2);
                    host.Children.Add(wide);
                    host.Children.Add(tight);
                }
                if (HasBorder)
                {
                    var border = Edge(BorderColour, 2 * BorderPx);
                    // The source covers the inside half, leaving the chosen width outside its contour.
                    var dashes = DashArray(BorderLine, DashLength, DashGap, BorderPx);
                    if (dashes != null)
                    {
                        border.StrokeDashArray = new DoubleCollection(dashes.Select(d => d / 2));
                        border.StrokeDashCap = BorderLine == LineStyle.Dotted ? PenLineCap.Round : PenLineCap.Flat;
                    }
                    host.Children.Add(border);
                }
                if (HasGlow && StampNeonGlow)
                {
                    host.Children.Add(StampNeonCore(outline));
                }
            }
            host.Children.Add(image);
            return host;
        }

        private static Geometry StampOutline(ImageSource source, double width, double height)
        {
            var outline = StampContour.For(source).Clone();
            outline.Transform = new ScaleTransform(width, height);
            outline.Freeze();
            return outline;
        }

        private Path StampNeonCore(Geometry outline) => new Path
        {
            Data = outline, Stroke = Frozen(WhiteHot(StampGlowColour)), StrokeThickness = Math.Max(3, Glow * 0.45),
            StrokeLineJoin = PenLineJoin.Round, Effect = Softened(Math.Max(2, Glow * 0.3)),
            Opacity = Math.Min(1, GlowOpacity * 1.25),
        };

        private UIElement RenderText(Brush brush)
        {
            var tb = new TextBlock { Text = Text, Foreground = brush, FontFamily = FontFamilyValue, FontWeight = FontWeights.SemiBold, FontSize = FontSize };
            if (!HasFill && !HasBorder)
            {
                if (!Shadow) tb.Effect = new DropShadowEffect { BlurRadius = 3, ShadowDepth = 0, Opacity = 0.55, Color = IsLight(Colour) ? Colors.Black : Colors.White };
                Canvas.SetLeft(tb, A.X + 4); Canvas.SetTop(tb, A.Y + 2);
                return tb;
            }
            if (!HasFill && !Shadow) tb.Effect = new DropShadowEffect { BlurRadius = 3, ShadowDepth = 0, Opacity = 0.55, Color = IsLight(Colour) ? Colors.Black : Colors.White };
            var border = new Border { Background = HasFill ? Frozen(Fill) : null, CornerRadius = new CornerRadius(4), Padding = TextPadding, Child = tb };
            Canvas.SetLeft(border, A.X); Canvas.SetTop(border, A.Y);
            if (!HasBorder) return border;
            // a Border can't dash its edge, so the edge is a rectangle laid over the box
            var host = new Grid();
            Canvas.SetLeft(host, A.X); Canvas.SetTop(host, A.Y);
            Canvas.SetLeft(border, 0); Canvas.SetTop(border, 0);
            host.Children.Add(border);
            host.Children.Add(Bordered(new Rectangle { RadiusX = 4, RadiusY = 4 }));
            return host;
        }

        private UIElement RenderPatch(BitmapSource baseImage)
        {
            if (baseImage == null) return new Canvas();
            var r = PixelBox(baseImage);
            if (r.Width < 1 || r.Height < 1) return new Canvas();
            var key = Tuple.Create(baseImage, r.X, r.Y, r.Width, r.Height, Kind, Stroke);
            if (_patch == null || !key.Equals(_patchKey))
            {
                _patch = Kind == Tool.Blur ? ImageOps.BlurPatch(baseImage, r, BlurRadius) : ImageOps.PixelatePatch(baseImage, r, PixelBlock);
                _patchKey = key;
            }
            var img = new Image { Source = _patch, Stretch = Stretch.Fill, Width = r.Width, Height = r.Height, SnapsToDevicePixels = true };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.NearestNeighbor);
            FrameworkElement el = img;
            if (Angle != 0) el = RenderTurnedPatch(img, r);
            else if (HasFill || HasBorder || HasFeather)
            {
                // a tint over the patch (frosted / smoked looks), faded at a feathered edge, then the border
                var patch = new Grid { Width = r.Width, Height = r.Height };
                patch.Children.Add(img);
                if (HasFill) patch.Children.Add(new Rectangle { Fill = Frozen(Fill) });
                if (HasFeather)
                {
                    var maskKey = Tuple.Create(baseImage.PixelWidth, baseImage.PixelHeight, r.X, r.Y, r.Width, r.Height, Feather);
                    if (_mask == null || !maskKey.Equals(_maskKey)) { _mask = ImageOps.FeatherMask(r, baseImage.PixelWidth, baseImage.PixelHeight, Feather); _maskKey = maskKey; }
                    patch.OpacityMask = new ImageBrush(_mask) { Stretch = Stretch.Fill };
                }
                var g = new Grid { Width = r.Width, Height = r.Height };
                g.Children.Add(patch);
                if (HasBorder) g.Children.Add(Bordered(new Rectangle()));
                el = g;
            }
            Canvas.SetLeft(el, r.X); Canvas.SetTop(el, r.Y);
            return el;
        }

        /// <summary>A turned blur or pixelate: r is the upright area round it, cut (or faded) to the turned box.</summary>
        private FrameworkElement RenderTurnedPatch(Image img, Int32Rect r)
        {
            var origin = new Vector(r.X, r.Y);
            var box = Box; box.Offset(-origin);
            var c = Pivot - origin;
            var turn = new RotateTransform(Angle, c.X, c.Y);
            var patch = new Grid { Width = r.Width, Height = r.Height };
            patch.Children.Add(img);
            if (HasFill) patch.Children.Add(new Rectangle { Fill = Frozen(Fill) });
            int w = (int)Math.Ceiling(box.Width), h = (int)Math.Ceiling(box.Height);
            if (HasFeather && w >= 1 && h >= 1)
            {
                // the mask of the upright box, away from the picture's edges, laid over the turned one
                var maskKey = Tuple.Create(w, h, Feather);
                if (_mask == null || !maskKey.Equals(_maskKey)) { _mask = ImageOps.FeatherMask(new Int32Rect(1, 1, w, h), w + 2, h + 2, Feather); _maskKey = maskKey; }
                patch.OpacityMask = new ImageBrush(_mask) { Stretch = Stretch.Fill, ViewportUnits = BrushMappingMode.Absolute, Viewport = box, TileMode = TileMode.None, Transform = turn };
            }
            else patch.Clip = new RectangleGeometry(box) { Transform = turn };
            var g = new Canvas { Width = r.Width, Height = r.Height };
            g.Children.Add(patch);
            if (HasBorder)
            {
                double inset = Math.Min(BorderPx / 2, Math.Min(box.Width, box.Height) / 2);
                var edge = box; edge.Inflate(-inset, -inset); // inside the box, as on an upright patch
                g.Children.Add(Bordered(new Path { Data = new RectangleGeometry(edge) { Transform = turn } }));
            }
            return g;
        }

        private UIElement RenderMagnifier(BitmapSource baseImage, Brush brush)
        {
            var host = new Canvas();
            if (baseImage == null) return host;
            var box = Box; var src = SourceRect;
            double t = Math.Max(1, Stroke / 2);

            if (Mode == MagnifyMode.Callout)
            {
                // connector from the magnified area to the loupe, then the area's outline
                var c1 = Centre(src); var c2 = Centre(box);
                var dir = c2 - c1;
                if (dir.Length > 1)
                {
                    var p1 = EdgePoint(src, dir); var p2 = EdgePoint(box, -dir);
                    if ((p2 - c1).Length > (p1 - c1).Length)
                        host.Children.Add(new Line { X1 = p1.X, Y1 = p1.Y, X2 = p2.X, Y2 = p2.Y, Stroke = brush, StrokeThickness = t, StrokeDashArray = new DoubleCollection { 3, 2 }, Tag = "connector" });
                }
                host.Children.Add(Dashed(new Path { Data = ShapeIn(src), Stroke = brush, StrokeThickness = t, Tag = "source" }));
            }

            var viewbox = new Rect(src.X / baseImage.PixelWidth, src.Y / baseImage.PixelHeight, src.Width / baseImage.PixelWidth, src.Height / baseImage.PixelHeight);
            var fill = new ImageBrush(baseImage) { Viewbox = viewbox, ViewboxUnits = BrushMappingMode.RelativeToBoundingBox, Stretch = Stretch.Fill };
            RenderOptions.SetBitmapScalingMode(fill, BitmapScalingMode.HighQuality);
            // a lasso's own bounds can sit inside the box; the enlarged picture is laid out on the box, as for the other shapes
            if (Shape == ShapeKind.Freeform) { fill.ViewportUnits = BrushMappingMode.Absolute; fill.Viewport = box; }
            var loupe = Dashed(new Path { Data = ShapeIn(box), Fill = fill, Stroke = brush, StrokeThickness = Math.Max(2, Stroke) });
            if (Shadow) loupe.Effect = new DropShadowEffect { BlurRadius = 10, ShadowDepth = 3, Direction = 315, Opacity = 0.5 };
            host.Children.Add(loupe);
            return host;
        }

        private static Point EdgePoint(Rect r, Vector dir)
        {
            var c = Centre(r);
            double a = Math.Max(0.5, r.Width / 2), b = Math.Max(0.5, r.Height / 2);
            var d = dir; d.Normalize();
            double k = 1 / Math.Sqrt(d.X * d.X / (a * a) + d.Y * d.Y / (b * b));
            return c + d * k;
        }

        private UIElement RenderCallout(Brush brush)
        {
            var host = new Canvas();
            var fillColour = HasFill ? Fill : Colors.White;
            var path = Dashed(new Path { Data = CalloutGeometry(), Fill = Frozen(fillColour), Stroke = brush, StrokeThickness = Math.Max(1, Stroke), StrokeLineJoin = PenLineJoin.Round });
            if (Shadow) path.Effect = new DropShadowEffect { BlurRadius = 8, ShadowDepth = 3, Direction = 315, Opacity = 0.5 };
            host.Children.Add(path);
            var box = Box;
            double inset = Shape == ShapeKind.Ellipse ? 0.15 : 0;
            var textHost = new Border
            {
                Width = Math.Max(1, box.Width), Height = Math.Max(1, box.Height),
                Padding = new Thickness(box.Width * inset + 8, box.Height * inset + 6, box.Width * inset + 8, box.Height * inset + 6),
                Child = new TextBlock
                {
                    Text = Text, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                    FontFamily = FontFamilyValue, FontWeight = FontWeights.SemiBold, FontSize = FontSize,
                    Foreground = IsLight(fillColour) ? Frozen(Color.FromRgb(0x1A, 0x1A, 0x1A)) : Brushes.White,
                },
            };
            Canvas.SetLeft(textHost, box.X); Canvas.SetTop(textHost, box.Y);
            host.Children.Add(textHost);
            return host;
        }

        public Geometry CalloutGeometry()
        {
            var box = Box;
            var shape = ShapeGeometry(box, Shape);
            var c = Centre(box);
            var dir = Tail - c;
            if (box.Contains(Tail) || dir.Length < 1) return shape;
            dir.Normalize();
            var n = new Vector(-dir.Y, dir.X);
            double w = Math.Max(10, Math.Min(40, Math.Min(box.Width, box.Height) * 0.3));
            var tri = new StreamGeometry();
            using (var ctx = tri.Open())
            {
                ctx.BeginFigure(c + n * w / 2, true, true);
                ctx.LineTo(Tail, true, true);
                ctx.LineTo(c - n * w / 2, true, true);
            }
            return new CombinedGeometry(GeometryCombineMode.Union, shape, tri);
        }

        /// <summary>This item's shape (its freeform outline too) drawn in r.</summary>
        public Geometry ShapeIn(Rect r) => ShapeGeometry(r, Shape, Outline);

        public static Geometry ShapeGeometry(Rect r, ShapeKind shape, IList<Point> outline = null)
        {
            switch (shape)
            {
                case ShapeKind.Freeform:
                    var pts = MapOutline(outline != null && outline.Count > 2 ? outline : DefaultOutline, r);
                    var g = new StreamGeometry { FillRule = FillRule.Nonzero }; // a lasso that crosses itself still covers everything inside
                    using (var ctx = g.Open())
                    {
                        ctx.BeginFigure(pts[0], true, true);
                        ctx.PolyLineTo(pts.Skip(1).ToList(), true, true);
                    }
                    g.Freeze();
                    return g;
                case ShapeKind.Ellipse: return new EllipseGeometry(r);
                case ShapeKind.Rounded:
                    double rad = Math.Min(12, Math.Min(r.Width, r.Height) / 4);
                    return new RectangleGeometry(r, rad, rad);
                default: return new RectangleGeometry(r);
            }
        }

        /// <summary>A soft blob, used by freeform previews and a freeform item with no lasso of its own.</summary>
        internal static readonly IList<Point> DefaultOutline = Enumerable.Range(0, 24).Select(i =>
        {
            double t = i * Math.PI * 2 / 24, k = 1 + 0.08 * Math.Sin(3 * t);
            return new Point(0.5 + 0.5 * k / 1.08 * Math.Cos(t), 0.5 + 0.5 * k / 1.08 * Math.Sin(t));
        }).ToList().AsReadOnly();

        /// <summary>Outline points (0..1) placed in a box.</summary>
        internal static List<Point> MapOutline(IList<Point> outline, Rect r) => outline.Select(p => new Point(r.X + p.X * r.Width, r.Y + p.Y * r.Height)).ToList();

        /// <summary>Points in image pixels as an outline (0..1 inside their own box, which is returned). Null for fewer than three points or no area.</summary>
        internal static List<Point> NormaliseOutline(IList<Point> points, out Rect box)
        {
            box = Rect.Empty;
            if (points == null || points.Count < 3) return null;
            double x0 = points.Min(p => p.X), y0 = points.Min(p => p.Y), x1 = points.Max(p => p.X), y1 = points.Max(p => p.Y);
            box = new Rect(x0, y0, x1 - x0, y1 - y0);
            if (box.Width < 1 || box.Height < 1) return null;
            var b = box;
            return points.Select(p => new Point(Math.Round((p.X - b.X) / b.Width, 5), Math.Round((p.Y - b.Y) / b.Height, 5))).ToList();
        }

        /// <summary>A strength in % as an alpha byte; 0 keeps the usual value.</summary>
        internal static byte Percent(double amount, byte usual) => amount > 0 ? (byte)Math.Round(Math.Min(100, amount) * 2.55) : usual;

        internal static bool IsLight(Color c) => (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) > 170;

        private static SolidColorBrush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

        /// <summary>Gives a shape this item's border: colour, width and line style.</summary>
        private T Bordered<T>(T s) where T : Shape
        {
            if (!HasBorder) return s;
            s.Stroke = Frozen(BorderColour);
            s.StrokeThickness = BorderPx;
            return Dashed(s);
        }

        /// <summary>Dashes or dots a shape's line to match BorderLine (solid leaves it alone). Set the shape's StrokeThickness first.</summary>
        private T Dashed<T>(T s) where T : Shape
        {
            var dashes = DashArray(BorderLine, DashLength, DashGap, s.StrokeThickness);
            if (dashes == null) return s;
            s.StrokeDashArray = dashes;
            s.StrokeDashCap = BorderLine == LineStyle.Dotted ? PenLineCap.Round : PenLineCap.Flat;
            return s;
        }

        /// <summary>A WPF dash pattern (in line widths) for a style with lengths in pixels; null for solid. 0 lengths use the usual 3 on, 2 off.</summary>
        internal static DoubleCollection DashArray(LineStyle style, double length, double gap, double thickness)
        {
            double t = Math.Max(0.5, thickness);
            if (style == LineStyle.Dashed) return new DoubleCollection { length > 0 ? length / t : 3, gap > 0 ? gap / t : 2 };
            // a dot is a zero-length dash with round caps, so the gap is centre to centre; keep at least a sliver between dots
            if (style == LineStyle.Dotted) return new DoubleCollection { 0, gap > 0 ? Math.Max(1.05, gap / t) : 2 };
            return null;
        }

        private UIElement Positioned(Shape s) { s.SnapsToDevicePixels = false; return s; }

        private UIElement Boxed(FrameworkElement e)
        {
            var r = Box;
            e.Width = Math.Max(1, r.Width); e.Height = Math.Max(1, r.Height);
            Canvas.SetLeft(e, r.X); Canvas.SetTop(e, r.Y);
            return e;
        }

        private UIElement RenderEditablePath(Brush brush)
        {
            var path = Dashed(new Path
            {
                Data = PathAnchor.GeometryOf(Anchors, ClosedPath), Stroke = brush, StrokeThickness = Stroke,
                Fill = ClosedPath && HasFill ? Frozen(Fill) : null,
                StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            });
            if (Kind != Tool.Arrow) return Positioned(path);
            var end = Anchors[Anchors.Count - 1];
            var previous = Anchors[Anchors.Count - 2];
            Vector tangent = end.At - end.In;
            if (tangent.Length < 0.01) tangent = end.At - previous.Out;
            if (tangent.Length < 0.01) tangent = end.At - previous.At;
            if (tangent.Length < 0.01) return Positioned(path);
            tangent.Normalize();
            double size = Math.Max(10, (_headFor > 0 ? _headFor : Stroke) * 3.2);
            var rear = end.At - tangent * size;
            var normal = new Vector(-tangent.Y, tangent.X) * (size * 0.55);
            var tip = new Polygon { Fill = brush, Stroke = brush, StrokeThickness = Stroke,
                StrokeLineJoin = PenLineJoin.Round, Points = new PointCollection { end.At, rear + normal, rear - normal } };
            return new Canvas { Children = { path, tip } };
        }

        private Geometry ArrowGeometry()
        {
            var dir = B - A;
            double len = dir.Length;
            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                if (len < 1) { ctx.BeginFigure(A, false, false); ctx.LineTo(B, true, false); }
                else
                {
                    dir.Normalize();
                    double head = Math.Min(len * 0.6, Math.Max(10, (_headFor > 0 ? _headFor : Stroke) * 3.2));
                    var normal = new Vector(-dir.Y, dir.X);
                    var baseCentre = B - dir * head;
                    ctx.BeginFigure(A, false, false);
                    ctx.LineTo(baseCentre, true, true);
                    ctx.BeginFigure(B, true, true);
                    ctx.LineTo(baseCentre + normal * head * 0.55, true, true);
                    ctx.LineTo(baseCentre - normal * head * 0.55, true, true);
                }
            }
            geo.Freeze();
            return geo;
        }
    }
}
