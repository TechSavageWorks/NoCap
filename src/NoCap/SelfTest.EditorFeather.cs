using System;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NoCap.Editor;

namespace NoCap
{
    /// <summary>Feathered (soft) edges and the neon glow.</summary>
    internal static partial class SelfTest
    {
        private static int[] RenderOnGrey(params Annotation[] items)
        {
            var grey = Solid(400, 300, Color.FromRgb(0x80, 0x80, 0x80));
            var doc = new EditorDocument { Image = grey };
            doc.Items.AddRange(items);
            return ReadPixels(EditorWindow.RenderDocument(doc));
        }

        private static int Luma(int p) => (299 * R(p) + 587 * G(p) + 114 * Bl(p)) / 1000;

        private static void EditorFeather(EditorWindow editor, AppSettings settings)
        {
            settings.EditorToolStyles = null;
            // which tools offer what
            foreach (var k in new[] { Tool.Line, Tool.Arrow, Tool.Pen, Tool.Rectangle, Tool.Ellipse, Tool.Highlight, Tool.Blur, Tool.Pixelate, Tool.Spotlight })
            {
                editor.SelectTool(k); Pump();
                Check(editor.HasPanelSection("Feather edges"), k + " settings have Feather edges");
                Check(editor.HasPanelSection("Neon glow") == Annotation.TakesGlow(k), k + (Annotation.TakesGlow(k) ? " can" : " can't") + " glow");
            }
            foreach (var k in new[] { Tool.Text, Tool.Step, Tool.Callout })
            {
                editor.SelectTool(k); Pump();
                Check(!editor.HasPanelSection("Feather edges") && !editor.HasPanelSection("Neon glow"), k + " has no feather or glow");
            }

            // each tool remembers its own feather and glow
            editor.SelectTool(Tool.Rectangle); Pump();
            editor.SetFeather(8); editor.SetGlow(16); Pump();
            Check(editor.HasPanelSection("Glow strength"), "glow strength shows once the glow is on");
            editor.SetGlowStrength(100); Pump();
            var look = editor.CurrentLook(Tool.Rectangle);
            Check(look.Feather == 8 && look.Glow == 16 && look.GlowStrength == 100, "rectangle remembers feather and glow (" + look.Feather + ", " + look.Glow + ", " + look.GlowStrength + ")");
            editor.SelectTool(Tool.Ellipse); Pump();
            Check(editor.CurrentLook(Tool.Ellipse).Feather == 0 && editor.CurrentLook(Tool.Ellipse).Glow == 0, "ellipse keeps its own (none)");
            editor.SelectTool(Tool.Rectangle); Pump();
            Check(editor.CurrentLook(Tool.Rectangle).Glow == 16, "switching back brings the glow back");
            Check(settings.Clone().EditorToolStyles.Any(t => t.Tool == "Rectangle" && t.Feather == 8 && t.Glow == 16), "feather and glow survive a settings round trip");
            editor.SetGlow(0); editor.SetFeather(0); Pump();
            Check(!editor.HasPanelSection("Glow strength"), "glow strength hides when the glow is off");

            // looks
            var plain = ToolPresets.BuiltIn(Tool.Line)[0];
            var soft = plain.Copy(); soft.Feather = 4;
            var neon = plain.Copy(); neon.Glow = 16;
            Check(plain.LookKey() != soft.LookKey() && plain.LookKey() != neon.LookKey() && soft.LookKey() != neon.LookKey(), "feather and glow make different looks");
            var probe = new Annotation { Kind = Tool.Line };
            neon.ApplyTo(probe);
            Check(probe.HasGlow && ToolPreset.From(probe).LookKey() == neon.LookKey(), "a neon preset applies and reads back the same");
            var text = new Annotation { Kind = Tool.Text };
            neon.Copy().ApplyTo(text);
            Check(!text.HasGlow && !text.HasFeather, "text never takes a glow or feather");
            Check(ToolPresets.BuiltIn(Tool.Line).Any(p => p.Glow > 0) && ToolPresets.BuiltIn(Tool.Blur).Any(p => p.Feather > 0), "NoCap ships neon and feathered presets");
            var neonSet = Templates.BuiltInStyleSets.FirstOrDefault(s => s.Name == "Neon");
            Check(neonSet != null && neonSet.LookFor(Tool.Arrow)?.Glow > 0 && neonSet.LookFor(Tool.Ellipse)?.Glow > 0 && neonSet.LookFor(Tool.Text)?.Glow == 0, "a Neon style set glows the drawn tools");

            // drawn into the picture, on a plain grey picture so edges are easy to read
            var grey = Color.FromRgb(0x80, 0x80, 0x80);
            int w = 400;
            Annotation Line(double feather = 0, double glow = 0) => new Annotation { Kind = Tool.Line, A = new Point(60, 100), B = new Point(340, 100), Colour = Hex("#E53935"), Stroke = 4, Feather = feather, Glow = glow };
            var sharp = RenderOnGrey(Line());
            var feathered = RenderOnGrey(Line(feather: 8));
            Check(Near(Px(sharp, w, 200, 104), grey, 3) && !Near(Px(feathered, w, 200, 104), grey, 6), "a feathered line softens past its edge");
            Check(R(Px(feathered, w, 200, 100)) < R(Px(sharp, w, 200, 100)) && R(Px(feathered, w, 200, 100)) > 0x80, "its middle is softer but still red");

            var cyan = Hex("#00E5FF");
            var glowing = RenderOnGrey(new Annotation { Kind = Tool.Line, A = new Point(60, 100), B = new Point(340, 100), Colour = cyan, Stroke = 4, Glow = 16 });
            var core = Px(glowing, w, 200, 100);
            Check(R(core) > 190 && G(core) > 230 && Bl(core) > 230, "a neon line burns white in the middle (" + R(core) + "," + G(core) + "," + Bl(core) + ")");
            var halo = Px(glowing, w, 200, 110);
            Check(Bl(halo) > 0x80 + 20 && R(halo) < Bl(halo), "and glows its own colour around it (" + R(halo) + "," + G(halo) + "," + Bl(halo) + ")");
            var arrow = RenderOnGrey(new Annotation { Kind = Tool.Arrow, A = new Point(60, 200), B = new Point(340, 200), Colour = cyan, Stroke = 4, Glow = 16 });
            Check(Bl(Px(arrow, w, 330, 200)) > 230, "a neon arrow keeps its head");
            var box = RenderOnGrey(new Annotation { Kind = Tool.Rectangle, A = new Point(100, 60), B = new Point(300, 240), Colour = Hex("#FF2BD6"), Stroke = 4, Glow = 16 });
            Check(Luma(Px(box, w, 200, 60)) > 200 && Near(Px(box, w, 200, 150), grey, 3), "a neon box glows on its outline and leaves the middle alone");

            Annotation Pix(double feather) => new Annotation { Kind = Tool.Pixelate, A = new Point(100, 60), B = new Point(300, 240), Stroke = 8, Feather = feather };
            var stripes = Solid(400, 300, grey, new Int32Rect(0, 0, 400, 150), Colors.White);
            int[] Patch(double feather) { var d = new EditorDocument { Image = stripes }; d.Items.Add(Pix(feather)); return ReadPixels(EditorWindow.RenderDocument(d)); }
            var hard = Patch(0); var faded = Patch(12); var bare = ReadPixels(stripes);
            Check(Px(faded, w, 101, 148) == Px(bare, w, 101, 148) || Near(Px(faded, w, 101, 148), Colors.White, 4), "a feathered pixelate area fades out at its edge");
            Check(Px(hard, w, 101, 148) != Px(bare, w, 101, 148), "a sharp one covers right to its edge");
            Check(Math.Abs(Luma(Px(faded, w, 200, 150)) - Luma(Px(hard, w, 200, 150))) <= 2, "the middle is pixelated as before");

            Annotation Spot(double feather) => new Annotation { Kind = Tool.Spotlight, A = new Point(100, 60), B = new Point(300, 240), Shape = ShapeKind.Rectangle, Feather = feather };
            var spotHard = RenderOnGrey(Spot(0)); var spotSoft = RenderOnGrey(Spot(16));
            Check(Near(Px(spotHard, w, 103, 150), grey, 3) && Luma(Px(spotSoft, w, 103, 150)) < 0x80 - 5, "a feathered spotlight softens into the lit part");
            Check(Luma(Px(spotSoft, w, 1, 1)) == Luma(Px(spotHard, w, 1, 1)), "but stays fully dim at the picture's edge");
            Save(EditorWindow.RenderDocument(new EditorDocument { Image = Solid(400, 300, Color.FromRgb(0x10, 0x14, 0x1C)), Items =
            {
                new Annotation { Kind = Tool.Line, A = new Point(40, 60), B = new Point(360, 60), Colour = Hex("#39FF14"), Stroke = 6, Glow = 24, GlowStrength = 85 },
                new Annotation { Kind = Tool.Arrow, A = new Point(40, 140), B = new Point(220, 140), Colour = cyan, Stroke = 4, Glow = 16 },
                new Annotation { Kind = Tool.Ellipse, A = new Point(250, 100), B = new Point(360, 200), Colour = Hex("#FF2BD6"), Stroke = 4, Glow = 16 },
                new Annotation { Kind = Tool.Rectangle, A = new Point(40, 200), B = new Point(220, 270), Colour = Hex("#FF1744"), Stroke = 4, Feather = 4 },
            } }), System.IO.Path.Combine(WorkDir("editor"), "editor-neon.png"));

            // project files keep them
            var path = System.IO.Path.Combine(WorkDir("editor"), "neon.nocap");
            ProjectFile.Save(path, stripes, new[] { Line(feather: 6), Line(glow: 16), Pix(12) }, null, "Neon");
            var back = ProjectFile.Load(path).Items;
            Check(back.Count == 3 && back[0].Feather == 6 && back[0].Glow == 0 && back[1].Glow == 16 && back[2].Feather == 12, "project files keep feather and glow");
            settings.EditorToolStyles = null;
            editor.SelectTool(Tool.Arrow); Pump();
        }
    }
}
