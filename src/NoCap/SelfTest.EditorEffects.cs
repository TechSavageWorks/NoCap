using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NoCap.Editor;

namespace NoCap
{
    internal static partial class SelfTest
    {
        /// <summary>Border, drop shadow and torn edges with their options: the pixel code, the dialogs with live previews, and remembered choices.</summary>
        private static void EditorEffectOptions(EditorWindow editor, AppSettings settings)
        {
            var dir = WorkDir("editor");
            var blue = Hex("#1E88E5");
            var pic = Solid(200, 120, blue);

            // ---- border ----
            var o = new BorderOptions { Width = 10, Colour = "#E53935", Sides = (int)(Sides.Top | Sides.Bottom) };
            var img = ImageOps.Border(pic, o, Colors.Black); var px = ReadPixels(img);
            Check(img.PixelWidth == 200 && img.PixelHeight == 140, "border on top and bottom only grows the height (" + img.PixelWidth + " x " + img.PixelHeight + ")");
            Check(Near(Px(px, 200, 100, 3), Hex("#E53935"), 0) && Near(Px(px, 200, 100, 10), blue, 0) && Near(Px(px, 200, 0, 70), blue, 0), "the border sits on the chosen sides only");

            o = new BorderOptions { Width = 6, Colour = "#E53935", Placement = "Inside" };
            img = ImageOps.Border(pic, o, Colors.Black); px = ReadPixels(img);
            Check(img.PixelWidth == 200 && img.PixelHeight == 120 && Near(Px(px, 200, 2, 60), Hex("#E53935"), 0) && Near(Px(px, 200, 100, 60), blue, 0), "an inside border keeps the size and paints over the edge");
            Check(ImageOps.BorderShift(o) == new Point(0, 0), "an inside border doesn't move markup");

            o = new BorderOptions { Width = 4, Colour = "#000000", Padding = 8, PaddingColour = "#FFFFFF", Radius = 16 };
            img = ImageOps.Border(pic, o, Colors.Black); px = ReadPixels(img);
            Check(img.PixelWidth == 224 && img.PixelHeight == 144, "border plus gap adds 12 px a side (" + img.PixelWidth + " x " + img.PixelHeight + ")");
            Check(Near(Px(px, 224, 6, 72), Colors.White, 0) && Near(Px(px, 224, 1, 72), Colors.Black, 0) && Near(Px(px, 224, 12, 72), blue, 0), "the gap between picture and border has its own colour");
            Check(A(Px(px, 224, 0, 0)) == 0 && A(Px(px, 224, 112, 0)) == 255, "rounded corners are transparent beyond the curve");
            Check(ImageOps.BorderShift(o) == new Point(12, 12), "markup moves by border plus gap");

            // ---- drop shadow ----
            var so = new ShadowOptions { Direction = "TopLeft", Distance = 10, Blur = 6, Strength = 80, Colour = "#E53935" };
            img = ImageOps.DropShadow(pic, so); px = ReadPixels(img);
            var at = ImageOps.ShadowShift(so);
            Check(img.PixelWidth == 200 + 10 + 12 && at == new Point(16, 16), "a top-left shadow puts its margin above and left (" + img.PixelWidth + ", picture at " + at + ")");
            int sh = Px(px, img.PixelWidth, 8, 8);
            Check(A(sh) > 0 && R(sh) > Bl(sh) && A(Px(px, img.PixelWidth, img.PixelWidth - 1, img.PixelHeight - 1)) == 0, "the shadow is red and falls up and left");
            Check(Near(Px(px, img.PixelWidth, 16, 16), blue, 0), "the picture sits where ShadowShift says");

            so = new ShadowOptions { Direction = "Glow", Distance = 30, Blur = 10, Background = "#FFFFFF" };
            img = ImageOps.DropShadow(pic, so); px = ReadPixels(img);
            Check(img.PixelWidth == 220 && img.PixelHeight == 140, "a glow ignores the distance and grows evenly (" + img.PixelWidth + " x " + img.PixelHeight + ")");
            Check(A(Px(px, 220, 0, 0)) == 255 && Near(Px(px, 220, 0, 0), Colors.White, 2), "the fill behind makes the margin opaque");

            so = new ShadowOptions { Distance = 0, Blur = 0, Radius = 20 };
            img = ImageOps.DropShadow(pic, so); px = ReadPixels(img);
            Check(img.PixelWidth == 200 && A(Px(px, 200, 0, 0)) == 0 && Near(Px(px, 200, 100, 60), blue, 0), "shadow can round the picture's corners first");

            // ---- torn edges ----
            var big = Solid(300, 200, blue);
            int Cleared(BitmapSource b, int row) { var p = ReadPixels(b); int n = 0; for (int x = 0; x < b.PixelWidth; x++) if (A(Px(p, b.PixelWidth, x, row)) == 0) n++; return n; }
            var to = new TornOptions { Sides = (int)Sides.Bottom };
            var t0 = ImageOps.TornEdges(big, to);
            Check(SamePixels(ReadPixels(t0), ReadPixels(ImageOps.TornEdges(big, Sides.Bottom))), "default options tear exactly as before");
            to.Seed = 3;
            Check(!SamePixels(ReadPixels(ImageOps.TornEdges(big, to)), ReadPixels(t0)), "Tear again gives a different tear");
            int shallow = DeepestClear(ImageOps.TornEdges(big, new TornOptions { Sides = (int)Sides.Bottom, Depth = 8 }));
            int deep = DeepestClear(ImageOps.TornEdges(big, new TornOptions { Sides = (int)Sides.Bottom, Depth = 40 }));
            Check(deep > shallow + 10, "a deeper tear reaches further in (" + shallow + " vs " + deep + " rows)");
            foreach (var style in new[] { "Wave", "Zigzag" })
            {
                var b = ImageOps.TornEdges(big, new TornOptions { Sides = (int)Sides.Top, Style = style, Depth = 20, Size = 40 });
                Check(Cleared(b, 0) == 300 && Cleared(b, 199) == 0, style + " edge clears the top row and keeps the bottom");
            }
            var fade = ReadPixels(ImageOps.TornEdges(big, new TornOptions { Sides = (int)Sides.Right, Style = "Fade", Depth = 40 }));
            Check(A(Px(fade, 300, 299, 100)) < 20 && A(Px(fade, 300, 280, 100)) > 100 && A(Px(fade, 300, 280, 100)) < 255 && A(Px(fade, 300, 200, 100)) == 255, "fade out ramps the right edge to transparent");
            var plain = ReadPixels(ImageOps.TornEdges(big, new TornOptions { Sides = (int)Sides.Bottom, Shade = false }));
            bool shadedAny = false; for (int x = 0; x < 300; x++) for (int y = 150; y < 200; y++) { int p = Px(plain, 300, x, y); if (A(p) == 255 && !Near(p, blue, 0)) shadedAny = true; }
            Check(!shadedAny, "shading off leaves the paper colour along the tear");
            var withShadow = new TornOptions { Sides = (int)Sides.Bottom, Shadow = true };
            var ts = ImageOps.TornEdges(big, withShadow);
            Check(ts.PixelWidth > 300 && ImageOps.TornShift(withShadow) == ImageOps.ShadowShift(ImageOps.TornShadow), "a torn edge with a shadow grows like a drop shadow");

            // ---- dialogs, live preview, remembered choices ----
            settings.EditorEffects = null;
            editor.AddTab(SampleImage(400, 260), null, "Effects", null);
            try
            {
                editor.PromptBorder(d =>
                {
                    d.FlushChanged();
                    var before = d.Preview.Source as BitmapSource;
                    Check(before != null && before.PixelWidth > 0, "the border dialog shows a preview straight away");
                    d.Field<TextBox>("Width").Text = "12";
                    d.Field<ColourField>("Colour").Set(Hex("#E53935"));
                    d.Field<TextBox>("Round corners").Text = "24";
                    d.Field<TextBox>("Gap inside").Text = "6";
                    d.FlushChanged();
                    var after = d.Preview.Source as BitmapSource;
                    Check(after != null && !ReferenceEquals(before, after) && after.PixelWidth > before.PixelWidth, "the preview follows the options");
                    d.Field<ComboBox>("Placement").SelectedIndex = 1;
                    d.FlushChanged();
                    Check(d.Field<TextBox>("Gap inside").IsVisible == false, "the gap is hidden for an inside border");
                    d.Field<ComboBox>("Placement").SelectedIndex = 0;
                    d.FlushChanged();
                    Save(Render(d), Path.Combine(dir, "effect-border.png"));
                    d.Field<TextBox>("Width").Text = "abc";
                    Check(!d.Accept(), "a width that isn't a number is refused");
                    d.Field<TextBox>("Width").Text = "12";
                    Check(d.Accept(), "OK adds the border");
                });
                var res = editor.CurrentImage;
                Check(res.PixelWidth == 400 + 36 && res.PixelHeight == 260 + 36, "the border from the dialog is applied (" + res.PixelWidth + " x " + res.PixelHeight + ")");
                Check(settings.EditorEffects?.Border != null && settings.EditorEffects.Border.Width == 12 && settings.EditorEffects.Border.Radius == 24 && settings.EditorEffects.Border.Colour == "#E53935", "the border choices are remembered");
                editor.Undo();

                editor.PromptBorder(d =>
                {
                    Check(d.Field<TextBox>("Width").Text == "12" && d.Field<TextBox>("Round corners").Text == "24", "the border dialog opens with the last choices");
                    d.DialogResult = false;
                });
                Check(editor.CurrentImage.PixelWidth == 400, "cancel leaves the picture alone");

                editor.PromptShadow(d =>
                {
                    d.Field<ComboBox>("Direction").SelectedIndex = (int)ShadowDirection.Glow;
                    d.FlushChanged();
                    Check(!d.Field<TextBox>("Distance").IsVisible, "a glow hides the distance");
                    d.Field<ComboBox>("Direction").SelectedIndex = (int)ShadowDirection.BottomLeft;
                    d.Field<TextBox>("Strength").Text = "70";
                    d.Field<ColourField>("Fill behind").Set(Colors.White);
                    d.FlushChanged();
                    var pv = ReadPixels((BitmapSource)d.Preview.Source);
                    Check(A(pv[0]) == 255, "the shadow preview shows the fill behind");

                    // the preview zooms and pans, and zoomed in it is drawn from the full-size picture
                    var zp = d.PreviewBox;
                    Check(zp != null && zp.IsFitted, "the effect preview opens fitted");
                    var fitted = (BitmapSource)d.Preview.Source;
                    var at = new Point(zp.ViewSize.Width * 0.25, zp.ViewSize.Height * 0.3);
                    var under = zp.PictureAt(at);
                    zp.ZoomTo(2, at);
                    var still = zp.PictureAt(at);
                    Check(!zp.IsFitted && Math.Abs(zp.Zoom - 2) < 1e-6 && (still - under).Length < 0.5, "the preview zooms on the point under the pointer (" + under + " -> " + still + ")");
                    zp.FlushSharp();
                    var sharp = (BitmapSource)d.Preview.Source;
                    Check(sharp.PixelWidth > fitted.PixelWidth && zp.ShownScale > 0.99, "zoomed in, the preview is drawn from the full-size picture (" + fitted.PixelWidth + " -> " + sharp.PixelWidth + ")");
                    var c0 = zp.Centre;
                    zp.PanBy(new Vector(-40, -20));
                    Check(zp.Centre.X > c0.X && zp.Centre.Y > c0.Y, "dragging pans the zoomed preview");
                    d.Field<TextBox>("Strength").Text = "65";
                    d.FlushChanged();
                    Check(!zp.IsFitted && zp.ShownScale > 0.99 && !ReferenceEquals(sharp, d.Preview.Source), "a change while zoomed redraws the sharp, zoomed view");
                    d.Field<TextBox>("Strength").Text = "70";
                    d.FlushChanged();
                    zp.ZoomTo(100, null);
                    Check(Math.Abs(zp.Zoom - ZoomPreview.MaxZoom) < 1e-6, "the preview zoom stops at " + ZoomPreview.MaxZoom * 100 + "%");
                    zp.ZoomTo(2.5, new Point(zp.ViewSize.Width * 0.1, zp.ViewSize.Height * 0.9));
                    Save(Render(d), Path.Combine(dir, "effect-shadow-zoomed.png"));
                    zp.Fit();
                    Check(zp.IsFitted && ((BitmapSource)d.Preview.Source).PixelWidth < sharp.PixelWidth, "Fit goes back to the whole picture");
                    Save(Render(d), Path.Combine(dir, "effect-shadow.png"));
                    Check(d.Accept(), "OK adds the shadow");
                });
                var sopt = settings.EditorEffects.Shadow;
                Check(sopt.Dir == ShadowDirection.BottomLeft && sopt.Strength == 70 && sopt.Background == "#FFFFFF", "the shadow choices are remembered");
                res = editor.CurrentImage;
                Check(res.PixelWidth == 400 + 8 + 28 && A(ReadPixels(res)[0]) == 255, "the shadow from the dialog is applied with its fill (" + res.PixelWidth + ")");
                editor.Undo();

                editor.PromptTorn(d =>
                {
                    d.Field<CheckBox>("Edges Bottom").IsChecked = false;
                    Check(!d.Accept(), "torn edges needs at least one edge");
                    d.Field<CheckBox>("Edges Right").IsChecked = true;
                    d.Field<ComboBox>("Edge style").SelectedIndex = (int)TearStyle.Zigzag;
                    d.Field<TextBox>("Depth").Text = "20";
                    d.FlushChanged();
                    var first = ReadPixels((BitmapSource)d.Preview.Source);
                    d.Field<ComboBox>("Edge style").SelectedIndex = (int)TearStyle.Torn;
                    d.FlushChanged();
                    first = ReadPixels((BitmapSource)d.Preview.Source);
                    Button again = null;
                    foreach (var b in FindChildren<Button>(d)) if ((b.Content as string) == "Tear again") again = b;
                    again?.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    d.FlushChanged();
                    Check(again != null && !SamePixels(ReadPixels((BitmapSource)d.Preview.Source), first), "Tear again changes the preview");
                    Save(Render(d), Path.Combine(dir, "effect-torn.png"));
                    Check(d.Accept(), "OK tears the edge");
                });
                var topt = settings.EditorEffects.Torn;
                Check(topt.SideSet == Sides.Right && topt.Depth == 20 && topt.Seed == 1 && topt.StyleValue == TearStyle.Torn, "the torn edge choices are remembered");
                res = editor.CurrentImage;
                Check(res.PixelWidth == 400 && A(ReadPixels(res)[399]) == 0, "the right edge from the dialog is torn");
                editor.Undo();
            }
            finally { editor.CloseTab(editor.ActiveTab, ask: false); }
        }

        private static int DeepestClear(BitmapSource b)
        {
            var p = ReadPixels(b); int w = b.PixelWidth, h = b.PixelHeight, deepest = 0;
            for (int x = 0; x < w; x++) for (int y = h - 1; y >= 0; y--) { if (A(Px(p, w, x, y)) != 0) { deepest = Math.Max(deepest, h - 1 - y); break; } }
            return deepest;
        }

        private static bool SamePixels(int[] a, int[] b)
        {
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }
    }
}
