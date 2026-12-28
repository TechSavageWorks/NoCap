using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.Linq;
using System.Runtime.Serialization;

namespace NoCap.Capture
{
    /// <summary>
    /// How the capture selector (region picker) looks: the outline round what's highlighted or dragged, the
    /// crosshair, the dimming outside, the size label, the magnifier and the numbered badges of several picked areas.
    /// Saved in settings (<see cref="AppSettings.PickerLook"/>). Every field is optional: null (or missing in an
    /// older file) means the usual NoCap look for that part, so a look saved by one version reads the same in another.
    /// </summary>
    [DataContract]
    public sealed class PickerLook : IExtensibleDataObject
    {
        [DataMember(Order = 1)] public string OutlineColour { get; set; }     // "#RRGGBB"
        [DataMember(Order = 2)] public double? OutlineWidth { get; set; }     // px, 1..12
        [DataMember(Order = 3)] public string OutlineLine { get; set; }       // Solid, Dashed, Dotted, DashDot
        [DataMember(Order = 4)] public bool? OutlineContrast { get; set; }    // a black or white line under it, so it shows on any picture
        [DataMember(Order = 5)] public bool? Handles { get; set; }            // squares on the corners and edges of the selection
        [DataMember(Order = 6)] public string PickedColour { get; set; }      // several areas: their outline and number badges
        [DataMember(Order = 7)] public bool? Crosshair { get; set; }
        [DataMember(Order = 8)] public string CrosshairColour { get; set; }
        [DataMember(Order = 9)] public double? CrosshairWidth { get; set; }   // px, 1..6
        [DataMember(Order = 10)] public string CrosshairLine { get; set; }
        [DataMember(Order = 11)] public int? CrosshairOpacity { get; set; }   // %, 10..100
        [DataMember(Order = 12)] public string DimColour { get; set; }
        [DataMember(Order = 13)] public int? DimOpacity { get; set; }         // %, 0..90
        [DataMember(Order = 14)] public bool? Label { get; set; }             // the size and name label
        [DataMember(Order = 15)] public string LabelBack { get; set; }
        [DataMember(Order = 16)] public string LabelText { get; set; }
        [DataMember(Order = 17)] public int? LabelOpacity { get; set; }       // %, 30..100
        [DataMember(Order = 18)] public double? LabelSize { get; set; }       // pt, 8..16
        [DataMember(Order = 19)] public int? MagnifierZoom { get; set; }      // screen px per pixel, 4..16
        [DataMember(Order = 20)] public int? MagnifierCells { get; set; }     // pixels across (odd), 9..31
        [DataMember(Order = 21)] public bool? MagnifierGrid { get; set; }
        [DataMember(Order = 22)] public string Cursor { get; set; }           // Cross, Arrow, None
        [DataMember(Order = 23)] public bool? MagnifierCrosshair { get; set; } // lines edge to edge through the middle pixel
        public ExtensionDataObject ExtensionData { get; set; }

        public static readonly string[] Lines = { "Solid", "Dashed", "Dotted", "DashDot" };
        public static readonly string[] Cursors = { "Cross", "Arrow", "None" };

        // the usual look (v0.1.50 and earlier)
        internal static readonly Color UsualAccent = Color.FromArgb(0x08, 0xB9, 0xF2);
        internal static readonly Color UsualDim = Color.FromArgb(0x0d, 0x11, 0x19);
        internal static readonly Color UsualLabelBack = Color.FromArgb(0x0d, 0x11, 0x19);
        internal static readonly Color UsualLabelText = Color.FromArgb(0xe6, 0xed, 0xf8);

        // ---- resolved values (what the picker draws) ----
        internal Color Outline => ParseColour(OutlineColour, UsualAccent);
        internal float OutlinePx => (float)Clamp(OutlineWidth ?? 2, 1, 12);
        internal string OutlineStyle => NormalLine(OutlineLine, "Solid");
        internal bool Contrast => OutlineContrast ?? false;
        internal bool ShowHandles => Handles ?? false;
        internal Color Picked => ParseColour(PickedColour, Outline);
        internal bool ShowCrosshair => Crosshair ?? true;
        internal Color CrossColour => ParseColour(CrosshairColour, Outline);
        internal float CrossPx => (float)Clamp(CrosshairWidth ?? 1, 1, 6);
        internal string CrossStyle => NormalLine(CrosshairLine, "Dashed");
        internal int CrossAlpha => (int)Math.Round(Clamp(CrosshairOpacity ?? 70, 10, 100) * 2.55);
        internal Color Dim => ParseColour(DimColour, UsualDim);
        internal int DimAlpha => (int)Math.Round(Clamp(DimOpacity ?? 47, 0, 90) * 2.55);
        internal bool ShowLabel => Label ?? true;
        internal Color LabelBackColour => ParseColour(LabelBack, UsualLabelBack);
        internal Color LabelTextColour => ParseColour(LabelText, UsualLabelText);
        internal int LabelAlpha => (int)Math.Round(Clamp(LabelOpacity ?? 92, 30, 100) * 2.55);
        internal float LabelPt => (float)Clamp(LabelSize ?? 9, 8, 16);
        internal int Zoom => (int)Clamp(MagnifierZoom ?? 8, 4, 16);
        internal int Cells { get { int c = (int)Clamp(MagnifierCells ?? 15, 9, 31); return c % 2 == 0 ? c + 1 : c; } }
        internal bool Grid => MagnifierGrid ?? true;
        internal bool MagCross => MagnifierCrosshair ?? true;
        internal string CursorKind => Cursors.FirstOrDefault(c => string.Equals(c, Cursor, StringComparison.OrdinalIgnoreCase)) ?? "Cross";

        public PickerLook Copy() => (PickerLook)MemberwiseClone();

        /// <summary>True when both draw the same (ignoring how the values are spelled).</summary>
        internal bool SameAs(PickerLook o) => o != null && Key == o.Key;

        internal string Key => string.Join("|", Hex(Outline), OutlinePx, OutlineStyle, Contrast, ShowHandles, Hex(Picked), ShowCrosshair, Hex(CrossColour), CrossPx,
            CrossStyle, CrossAlpha, Hex(Dim), DimAlpha, ShowLabel, Hex(LabelBackColour), Hex(LabelTextColour), LabelAlpha, LabelPt, Zoom, Cells, Grid, CursorKind, MagCross);

        private static double Clamp(double v, double lo, double hi) => double.IsNaN(v) ? lo : Math.Max(lo, Math.Min(hi, v));

        private static string NormalLine(string s, string usual) => Lines.FirstOrDefault(l => string.Equals(l, s, StringComparison.OrdinalIgnoreCase)) ?? usual;

        internal static string Hex(Color c) => "#" + c.R.ToString("X2") + c.G.ToString("X2") + c.B.ToString("X2");

        internal static Color ParseColour(string s, Color fallback)
        {
            if (string.IsNullOrWhiteSpace(s)) return fallback;
            s = s.Trim().TrimStart('#');
            if ((s.Length != 6 && s.Length != 8) || !uint.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint v)) return fallback;
            if (s.Length == 6) v |= 0xFF000000;
            return Color.FromArgb((int)(v >> 24), (int)((v >> 16) & 0xFF), (int)((v >> 8) & 0xFF), (int)(v & 0xFF));
        }

        /// <summary>Black or white, whichever stands out on the colour.</summary>
        internal static Color Against(Color c) => (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) > 150 ? Color.Black : Color.White;

        // ---- built-in themes (shipped in code, never stored) ----

        internal const string UsualName = "NoCap blue";

        internal static readonly IReadOnlyList<KeyValuePair<string, PickerLook>> BuiltIn = new List<KeyValuePair<string, PickerLook>>
        {
            new KeyValuePair<string, PickerLook>(UsualName, new PickerLook()),
            new KeyValuePair<string, PickerLook>("High contrast", new PickerLook
            {
                OutlineColour = "#FFD400", OutlineWidth = 3, OutlineContrast = true, CrosshairColour = "#FFD400", CrosshairLine = "Solid", CrosshairOpacity = 100,
                DimColour = "#000000", DimOpacity = 65, LabelBack = "#000000", LabelText = "#FFD400", LabelOpacity = 100, LabelSize = 11, Handles = true,
            }),
            new KeyValuePair<string, PickerLook>("Black and white dashes", new PickerLook
            {
                OutlineColour = "#000000", OutlineWidth = 1, OutlineLine = "Dashed", OutlineContrast = true, CrosshairColour = "#FFFFFF", CrosshairLine = "Dotted",
                DimColour = "#000000", DimOpacity = 35, PickedColour = "#000000",
            }),
            new KeyValuePair<string, PickerLook>("Red dashed", new PickerLook
            {
                OutlineColour = "#E53935", OutlineWidth = 2, OutlineLine = "Dashed", CrosshairColour = "#E53935", DimOpacity = 40, Handles = true,
            }),
            new KeyValuePair<string, PickerLook>("Minimal", new PickerLook
            {
                OutlineColour = "#FFFFFF", OutlineWidth = 1, Crosshair = false, DimOpacity = 25, LabelOpacity = 70, Cursor = "Cross",
            }),
            new KeyValuePair<string, PickerLook>("Neon", new PickerLook
            {
                OutlineColour = "#FF2BD6", OutlineWidth = 3, CrosshairColour = "#00F0FF", CrosshairOpacity = 90, PickedColour = "#00F0FF",
                DimColour = "#12002A", DimOpacity = 60, LabelBack = "#1A0033", LabelText = "#FF8BEB",
            }),
            new KeyValuePair<string, PickerLook>("Green dotted", new PickerLook
            {
                OutlineColour = "#39D353", OutlineWidth = 2, OutlineLine = "Dotted", CrosshairColour = "#39D353", CrosshairLine = "Dotted",
                DimColour = "#00140A", DimOpacity = 50, LabelBack = "#00140A", LabelText = "#7CF29A",
            }),
            new KeyValuePair<string, PickerLook>("Light", new PickerLook
            {
                OutlineColour = "#0067C0", OutlineWidth = 2, CrosshairColour = "#0067C0", DimColour = "#FFFFFF", DimOpacity = 45,
                LabelBack = "#FFFFFF", LabelText = "#1B1F24", LabelOpacity = 96,
            }),
            new KeyValuePair<string, PickerLook>("Orange, big and bold", new PickerLook
            {
                OutlineColour = "#FF7A00", OutlineWidth = 5, CrosshairColour = "#FF7A00", CrosshairWidth = 2, CrosshairLine = "Solid", Handles = true,
                LabelSize = 13, MagnifierZoom = 10, MagnifierCells = 17, DimOpacity = 55,
            }),
        };

        internal static PickerLook FindBuiltIn(string name) => BuiltIn.FirstOrDefault(b => string.Equals(b.Key, name, StringComparison.OrdinalIgnoreCase)).Value;
    }

    /// <summary>A look the user saved under a name (settings <see cref="AppSettings.PickerThemes"/>).</summary>
    [DataContract]
    public sealed class PickerTheme : IExtensibleDataObject
    {
        [DataMember(Order = 1)] public string Name { get; set; }
        [DataMember(Order = 2)] public PickerLook Look { get; set; }
        public ExtensionDataObject ExtensionData { get; set; }
    }

    /// <summary>
    /// The pens, brushes and fonts for one <see cref="PickerLook"/>, and the drawing of each overlay part. The region
    /// picker and the settings preview both draw through this, so the preview is exactly what the picker shows.
    /// </summary>
    internal sealed class PickerPaint : IDisposable
    {
        public readonly PickerLook Look;
        private readonly Pen _outline, _under, _picked, _pickedUnder, _cross, _grid, _magCross, _magCrossUnder, _magCentre, _magFrame, _handleEdge;
        private readonly SolidBrush _labelBack, _labelFore, _handleFill, _badgeBack, _badgeFore;
        public readonly Font LabelFont, BadgeFont, MonoFont;
        public readonly int LabelHeight, Reach, CrossReach, MagCells, MagZoom, MagSize;
        public const int LabelWidth = 560;
        public const int MagInfo = 40;
        public const int HandleSize = 7;

        public PickerPaint(PickerLook look)
        {
            Look = (look ?? new PickerLook()).Copy();
            var l = Look;
            _outline = MakePen(l.Outline, l.OutlinePx, l.OutlineStyle);
            _picked = MakePen(l.Picked, l.OutlinePx, l.OutlineStyle);
            _under = new Pen(PickerLook.Against(l.Outline), l.OutlinePx + 2);
            _pickedUnder = new Pen(PickerLook.Against(l.Picked), l.OutlinePx + 2);
            _cross = MakePen(Color.FromArgb(l.CrossAlpha, l.CrossColour), l.CrossPx, l.CrossStyle);
            _grid = new Pen(Color.FromArgb(40, PickerLook.Against(l.LabelBackColour)));
            _magCentre = new Pen(l.Outline, 2);
            _magCross = new Pen(Color.FromArgb(220, l.Outline), 1);
            _magCrossUnder = new Pen(Color.FromArgb(110, PickerLook.Against(l.Outline)), 3);
            _magFrame = new Pen(l.Outline, 1);
            _handleEdge = new Pen(PickerLook.Against(l.Outline), 1);
            _handleFill = new SolidBrush(l.Outline);
            _labelBack = new SolidBrush(Color.FromArgb(l.LabelAlpha, l.LabelBackColour));
            _labelFore = new SolidBrush(l.LabelTextColour);
            _badgeBack = new SolidBrush(l.Picked);
            _badgeFore = new SolidBrush(PickerLook.Against(l.Picked));
            LabelFont = new Font("Segoe UI", l.LabelPt, FontStyle.Regular, GraphicsUnit.Point);
            BadgeFont = new Font("Segoe UI", 9f, FontStyle.Bold, GraphicsUnit.Point);
            MonoFont = new Font("Consolas", 9f, FontStyle.Regular, GraphicsUnit.Point);
            LabelHeight = Math.Max(24, (int)Math.Ceiling(LabelFont.GetHeight() + 8));
            // how far the outline reaches past the selection's edge line, either side (strips the picker repaints)
            int half = (int)Math.Ceiling(l.OutlinePx / 2) + 1 + (l.Contrast ? 1 : 0);
            Reach = Math.Max(2, l.ShowHandles ? Math.Max(half, HandleSize / 2 + 2) : half);
            CrossReach = (int)Math.Ceiling(l.CrossPx / 2) + 1;
            MagCells = l.Cells; MagZoom = l.Zoom; MagSize = MagCells * MagZoom;
        }

        private static Pen MakePen(Color c, float width, string line)
        {
            var p = new Pen(c, width);
            switch (line)
            {
                case "Dashed": p.DashStyle = DashStyle.Custom; p.DashPattern = new[] { 4f, 3f }; break;
                case "Dotted": p.DashStyle = DashStyle.Custom; p.DashPattern = new[] { 1f, 1.5f }; break;
                case "DashDot": p.DashStyle = DashStyle.Custom; p.DashPattern = new[] { 5f, 2f, 1f, 2f }; break;
            }
            return p;
        }

        /// <summary>The selection or a picked area's outline (and handles), drawn just inside the box like v0.1.50's.</summary>
        public void DrawOutline(Graphics g, Rectangle box, bool picked = false, bool showPreviewHandles = true)
        {
            if (box.Width <= 0 || box.Height <= 0) return;
            var keep = g.PixelOffsetMode;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            if (Look.Contrast) g.DrawRectangle(picked ? _pickedUnder : _under, box.X, box.Y, box.Width - 1, box.Height - 1);
            g.DrawRectangle(picked ? _picked : _outline, box.X, box.Y, box.Width - 1, box.Height - 1);
            if (Look.ShowHandles && showPreviewHandles && !picked && box.Width > HandleSize * 3 && box.Height > HandleSize * 3)
            {
                int cx = box.X + box.Width / 2, cy = box.Y + box.Height / 2, r = box.Right - 1, b = box.Bottom - 1;
                foreach (var p in new[] { new Point(box.X, box.Y), new Point(cx, box.Y), new Point(r, box.Y), new Point(box.X, cy), new Point(r, cy), new Point(box.X, b), new Point(cx, b), new Point(r, b) })
                {
                    var h = new Rectangle(p.X - HandleSize / 2, p.Y - HandleSize / 2, HandleSize, HandleSize);
                    g.FillRectangle(_handleFill, h);
                    g.DrawRectangle(_handleEdge, h.X, h.Y, h.Width - 1, h.Height - 1);
                }
            }
            g.PixelOffsetMode = keep;
        }

        // Working grips on the active picked box are separate from the optional hover decorations.
        internal void DrawEditHandles(Graphics g, Rectangle box)
        {
            foreach (var grip in MultiSelectionEdit.Grips)
            {
                var h = MultiSelectionEdit.Handle(box, grip);
                if (h.IsEmpty) continue;
                g.FillRectangle(_handleFill, h);
                g.DrawRectangle(_handleEdge, h.X, h.Y, h.Width - 1, h.Height - 1);
            }
        }

        public void DrawCrosshair(Graphics g, Point at, Rectangle area)
        {
            if (!Look.ShowCrosshair) return;
            var keep = g.PixelOffsetMode;
            g.PixelOffsetMode = PixelOffsetMode.Default;
            g.DrawLine(_cross, area.Left, at.Y, area.Right, at.Y);
            g.DrawLine(_cross, at.X, area.Top, at.X, area.Bottom);
            g.PixelOffsetMode = keep;
        }

        public void DrawBadge(Graphics g, string text, Point at)
        {
            var size = g.MeasureString(text, BadgeFont);
            var r = new RectangleF(at.X + 4, at.Y + 4, Math.Max(20, size.Width + 8), 20);
            g.FillRectangle(_badgeBack, r);
            g.DrawString(text, BadgeFont, _badgeFore, r.X + (r.Width - size.Width) / 2, r.Y + 2);
        }

        public void DrawLabel(Graphics g, Rectangle at, string text)
        {
            if (!Look.ShowLabel) return;
            var size = g.MeasureString(text, LabelFont);
            var box = new Rectangle(at.X, at.Y, Math.Min(at.Width, (int)size.Width + 14), LabelHeight);
            g.FillRectangle(_labelBack, box);
            g.DrawString(text, LabelFont, _labelFore, new RectangleF(box.X + 7, box.Y + (LabelHeight - size.Height) / 2, box.Width - 9, size.Height + 2));
        }

        /// <summary>The magnifier at <paramref name="r"/> (MagSize wide, MagSize + MagInfo tall): source pixels round the cursor, grid, centre cell, position and colour.</summary>
        public void DrawMagnifier(Graphics g, Rectangle r, Image source, Point cursor, Color pixel, string info)
        {
            var src = new Rectangle(cursor.X - MagCells / 2, cursor.Y - MagCells / 2, MagCells, MagCells);
            var dest = new Rectangle(r.X, r.Y, MagSize, MagSize);
            g.FillRectangle(_labelBack, r);
            var keepI = g.InterpolationMode; var keepP = g.PixelOffsetMode;
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.DrawImage(source, dest, src, GraphicsUnit.Pixel);
            g.PixelOffsetMode = PixelOffsetMode.Default;
            if (Look.Grid)
                for (int i = 1; i < MagCells; i++)
                {
                    g.DrawLine(_grid, dest.X + i * MagZoom, dest.Y, dest.X + i * MagZoom, dest.Bottom);
                    g.DrawLine(_grid, dest.X, dest.Y + i * MagZoom, dest.Right, dest.Y + i * MagZoom);
                }
            int c = MagCells / 2 * MagZoom;
            if (Look.MagCross) DrawMagCross(g, dest, c);
            g.DrawRectangle(_magCentre, dest.X + c, dest.Y + c, MagZoom, MagZoom);
            g.DrawRectangle(_magFrame, r.X, r.Y, r.Width - 1, r.Height - 1);
            g.DrawString(info, MonoFont, _labelFore, r.X + 6, r.Y + MagSize + 3);
            using (var swatch = new SolidBrush(pixel)) g.FillRectangle(swatch, r.Right - 22, r.Y + MagSize + 10, 14, 14);
            g.InterpolationMode = keepI; g.PixelOffsetMode = keepP;
        }

        /// <summary>
        /// A crosshair edge to edge through the middle pixel's centre, for lining up a single pixel. It stops at the
        /// centre box so the pixel under the pointer stays clear; a soft contrasting line under it keeps it visible on any colour.
        /// </summary>
        private void DrawMagCross(Graphics g, Rectangle dest, int c)
        {
            int mx = dest.X + c + MagZoom / 2, my = dest.Y + c + MagZoom / 2;
            int lo = c - 1, hi = c + MagZoom + 1; // the centre box (2 px pen) plus a pixel of air
            foreach (var pen in new[] { _magCrossUnder, _magCross })
            {
                g.DrawLine(pen, dest.X, my, dest.X + lo, my);
                g.DrawLine(pen, dest.X + hi, my, dest.Right - 1, my);
                g.DrawLine(pen, mx, dest.Y, mx, dest.Y + lo);
                g.DrawLine(pen, mx, dest.Y + hi, mx, dest.Bottom - 1);
            }
        }

        /// <summary>The picker's mouse pointer for this look.</summary>
        public System.Windows.Forms.Cursor Cursor()
        {
            switch (Look.CursorKind)
            {
                case "Arrow": return System.Windows.Forms.Cursors.Arrow;
                case "None": return HiddenCursor.Value;
                default: return System.Windows.Forms.Cursors.Cross;
            }
        }

        private static readonly Lazy<System.Windows.Forms.Cursor> HiddenCursor = new Lazy<System.Windows.Forms.Cursor>(() =>
        {
            // a fully transparent 32 x 32 cursor: the crosshair alone shows where the pointer is
            using (var bmp = new Bitmap(32, 32, PixelFormat.Format32bppArgb))
                return new System.Windows.Forms.Cursor(bmp.GetHicon());
        });

        /// <summary>
        /// A sample of the picker in this look, <paramref name="w"/> x <paramref name="h"/>: a made-up desktop with two
        /// windows, a highlighted area with its label, one more picked area, the crosshair and the magnifier.
        /// </summary>
        public static Bitmap Preview(PickerLook look, bool magnifier, int w = 560, int h = 300)
        {
            using (var paint = new PickerPaint(look))
            using (var desk = SampleDesktop(w, h))
            {
                var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(bmp))
                {
                    g.DrawImageUnscaled(desk, 0, 0);
                    using (var veil = new SolidBrush(Color.FromArgb(paint.Look.DimAlpha, paint.Look.Dim))) g.FillRectangle(veil, 0, 0, w, h);
                    var sel = new Rectangle(w * 30 / 100, h * 34 / 100, w * 40 / 100, h * 40 / 100);
                    var picked = new Rectangle(w * 5 / 100, h * 60 / 100, w * 18 / 100, h * 26 / 100);
                    g.DrawImage(desk, sel, sel, GraphicsUnit.Pixel);
                    g.DrawImage(desk, picked, picked, GraphicsUnit.Pixel);
                    paint.DrawOutline(g, picked, picked: true);
                    paint.DrawBadge(g, "1", picked.Location);
                    paint.DrawOutline(g, sel);
                    var cursor = new Point(sel.Right - sel.Width / 4, sel.Bottom - sel.Height / 3);
                    paint.DrawCrosshair(g, cursor, new Rectangle(0, 0, w, h));
                    paint.DrawLabel(g, new Rectangle(sel.X, Math.Max(2, sel.Y - paint.LabelHeight - 6), PickerPaint.LabelWidth, paint.LabelHeight),
                        $"{sel.Width} × {sel.Height}  Pane: Report");
                    if (magnifier)
                    {
                        var r = new Rectangle(cursor.X + 16, Math.Max(4, Math.Min(h - paint.MagSize - MagInfo - 4, cursor.Y - paint.MagSize / 2)), paint.MagSize, paint.MagSize + MagInfo);
                        if (r.Right > w - 4) r.X = cursor.X - 16 - r.Width;
                        var state = g.Save();
                        g.SetClip(new Rectangle(r.X, r.Y, r.Width, r.Height));
                        paint.DrawMagnifier(g, r, desk, cursor, desk.GetPixel(Math.Min(w - 1, cursor.X), Math.Min(h - 1, cursor.Y)), $"{cursor.X}, {cursor.Y}\n#" +
                            PickerLook.Hex(desk.GetPixel(Math.Min(w - 1, cursor.X), Math.Min(h - 1, cursor.Y))).TrimStart('#'));
                        g.Restore(state);
                    }
                }
                return bmp;
            }
        }

        private static Bitmap SampleDesktop(int w, int h)
        {
            var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            using (var sky = new LinearGradientBrush(new Rectangle(0, 0, w, h), Color.FromArgb(0x2B, 0x5D, 0x8C), Color.FromArgb(0x7A, 0xB6, 0xD9), 60f))
            {
                g.FillRectangle(sky, 0, 0, w, h);
                void Window(Rectangle r, Color bar)
                {
                    g.FillRectangle(Brushes.White, r);
                    using (var b = new SolidBrush(bar)) g.FillRectangle(b, r.X, r.Y, r.Width, 18);
                    using (var line = new SolidBrush(Color.FromArgb(0xD0, 0xD7, 0xDE)))
                        for (int y = r.Y + 30; y < r.Bottom - 10; y += 14) g.FillRectangle(line, r.X + 12, y, (r.Width - 24) * (2 + (y / 14) % 3) / 4, 6);
                    using (var p = new Pen(Color.FromArgb(0x8C, 0x95, 0x9F))) g.DrawRectangle(p, r.X, r.Y, r.Width - 1, r.Height - 1);
                }
                Window(new Rectangle(w * 3 / 100, h * 8 / 100, w * 46 / 100, h * 84 / 100), Color.FromArgb(0x1F, 0x29, 0x37));
                Window(new Rectangle(w * 26 / 100, h * 20 / 100, w * 62 / 100, h * 66 / 100), Color.FromArgb(0x0B, 0x5C, 0xAD));
                using (var accent = new SolidBrush(Color.FromArgb(0xE5, 0x39, 0x35))) g.FillEllipse(accent, w * 60 / 100, h * 50 / 100, 26, 26);
                using (var green = new SolidBrush(Color.FromArgb(0x2E, 0xA0, 0x43))) g.FillRectangle(green, w * 40 / 100, h * 54 / 100, 60, 18);
            }
            return bmp;
        }

        public void Dispose()
        {
            foreach (var d in new IDisposable[] { _outline, _under, _picked, _pickedUnder, _cross, _grid, _magCross, _magCrossUnder, _magCentre, _magFrame, _handleEdge,
                _labelBack, _labelFore, _handleFill, _badgeBack, _badgeFore, LabelFont, BadgeFont, MonoFont }) d.Dispose();
        }
    }
}
