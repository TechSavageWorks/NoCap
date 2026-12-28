using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Automation;
using NoCap.Capture;

namespace NoCap
{
    // The capture picker v0.1.10: single items (desktop icons, list items, taskbar and tray buttons, shapes found in
    // the picture) and the overlay's right-click menu.
    internal static partial class SelfTest
    {
        private static void TestPickerItems(AppSettings settings)
        {
            TestPickerBlob();
            TestPickerItemRules();
            TestPickerListView(View: "LargeIcon");
            TestPickerListView(View: "Details");
            TestPickerDesktopIcons();
            TestPickerSeveral();
            TestPickerEditSeveral();
            TestPickerArrangeFrames();
            TestPickerEscape();
            TestPickerMenu(settings);
        }

        // ---------- v0.1.26: Ctrl or Shift picks several items in the ordinary region picker ----------

        private static void TestPickerSeveral()
        {
            try
            {
                using (var frozen = ScreenCapture.CaptureVirtualScreen(out var vb))
                using (var picker = new RegionSelector(frozen, vb, false))
                {
                    picker.Show();
                    Pump();
                    int w = Math.Min(vb.Width, 900), h = Math.Min(vb.Height, 600);
                    var a = new Rectangle(w / 10, h / 10, w / 5, h / 5);
                    var b = new Rectangle(w / 2, h / 10, w / 5, h / 5);
                    var c = new Rectangle(w / 10, h / 2, w / 5, h / 5);
                    void Drag(Rectangle r, bool add) => picker.TestDrag(r.Location, new Point(r.Right - 1, r.Bottom - 1), add);   // the end pixel is inside
                    Drag(a, true);
                    Check(picker.Picked.Count == 1 && picker.Picked[0] == a && picker.Visible && picker.DialogResult == System.Windows.Forms.DialogResult.None,
                        "a Ctrl or Shift drag adds the area and keeps the picker open (" + picker.Picked.Count + " picked)");
                    Drag(b, true);
                    Check(picker.Picked.Count == 2, "a second Ctrl or Shift drag adds another (" + picker.Picked.Count + ")");
                    Drag(a, true);
                    Check(picker.Picked.Count == 1 && picker.Picked[0] == b, "Ctrl or Shift on an item already picked drops it again, like File Explorer");
                    Drag(a, true);
                    Drag(c, false);
                    var bounds = Rectangle.Union(Rectangle.Union(a, b), c);
                    Check(picker.DialogResult == System.Windows.Forms.DialogResult.OK && picker.SelectedRegions.Count == 3,
                        "a plain drag adds the last one and takes all three (" + picker.SelectedRegions.Count + " areas)");
                    Check(picker.SelectedImage != null && picker.SelectedImage.Width == bounds.Width && picker.SelectedImage.Height == bounds.Height,
                        "the picture spans every picked area (" + picker.SelectedImage?.Width + " × " + picker.SelectedImage?.Height + ", want " + bounds.Width + " × " + bounds.Height + ")");
                    if (picker.SelectedImage != null)
                    {
                        var gap = new Point(b.X + 2 - bounds.X, c.Y + 2 - bounds.Y);   // inside the box, outside every area
                        var px = picker.SelectedImage.GetPixel(gap.X, gap.Y);
                        Check(px.R == 255 && px.G == 255 && px.B == 255, "the space between picked items is plain white (" + px + ")");
                    }
                }
                using (var frozen = ScreenCapture.CaptureVirtualScreen(out var vb))
                using (var picker = new RegionSelector(frozen, vb, false) { AllowMulti = false })
                {
                    picker.Show();
                    Pump();
                    picker.TestDrag(new Point(20, 20), new Point(119, 89), add: true);
                    Check(picker.DialogResult == System.Windows.Forms.DialogResult.OK && picker.SelectedRegions.Count == 1 && picker.SelectedImage?.Width == 100,
                        "where only one area makes sense (scrolling, recording) Ctrl or Shift doesn't collect: the drag is taken at once");
                }
            }
            catch (Exception ex) { Fail("picking several items: " + ex); }
        }

        private static void TestPickerEditSeveral()
    {
        try
        {
            const int down = 0x0201, up = 0x0202, move = 0x0200;
            var size = new Size(520, 360);
            var area = new Rectangle(System.Windows.Forms.Screen.PrimaryScreen.Bounds.Location, size);
            var a = new Rectangle(30, 45, 100, 66);
            var b = new Rectangle(245, 95, 80, 71);
            var moved = new Rectangle(62, 165, 100, 66);
            var resized = new Rectangle(62, 165, 122, 87);
            var marker = new Point(resized.Right - 8, resized.Bottom - 8);
            using (var bitmap = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(bitmap))
                {
                    g.Clear(Color.FromArgb(80, 130, 170));
                    g.FillRectangle(Brushes.Lime, b);
                    g.FillRectangle(Brushes.Red, marker.X, marker.Y, 3, 3);
                }
                foreach (var mode in new[] { PickerMode.Multi, PickerMode.Region })
                using (var picker = new RegionSelector(bitmap, area, false, look: new PickerLook { Handles = false })
                { Mode = mode, UseAutomation = false, MultiTransparent = true })
                {
                    bool add = mode == PickerMode.Region;
                    bool Open() => !picker.IsDisposed && picker.Visible && picker.DialogResult == System.Windows.Forms.DialogResult.None;
                    void Add(Rectangle r) => picker.TestDrag(r.Location, new Point(r.Right - 1, r.Bottom - 1), add);
                    void Press(Point p) => picker.TestPickerMouse(p, down, true);
                    void Move(Point p) => picker.TestPickerMouse(p, move, true);
                    void Release(Point p) => picker.TestPickerMouse(p, up, false);
                    picker.Show();
                    Pump();
                    Add(a);
                    Add(b);
                    Check(Open() && picker.Picked.SequenceEqual(new[] { a, b }), mode + ": collect two picks without taking the screenshot");

                    var origin = new Point(a.Left + 50, a.Top + 33);
                    Press(origin); Release(origin);
                    Check(Open() && picker.Picked.SequenceEqual(new[] { a, b }), mode + ": clicking a picked box selects it for editing without capturing");
                    Press(origin);
                    Move(new Point(origin.X + 32, origin.Y + 120));
                    picker.TestPickerKey(System.Windows.Forms.Keys.Enter);
                    Check(Open() && picker.Picked.SequenceEqual(new[] { a, b }), mode + ": moving previews and Enter during the drag cannot capture");
                    Release(new Point(origin.X + 32, origin.Y + 120));
                    Check(Open() && picker.Picked.SequenceEqual(new[] { moved, b }), mode + ": release keeps the moved box without cropping early");

                    var grip = new Point(moved.Right - 1, moved.Bottom - 1);
                    var end = new Point(grip.X + 22, grip.Y + 21);
                    Press(grip); Move(end); Release(end);
                    Check(Open() && picker.Picked.SequenceEqual(new[] { resized, b }), mode + ": corner handle works even with ordinary hover handles off");
                    Check(new Rectangle(Point.Empty, size).Contains(picker.TestPickerLabel), mode + ": the capture hint fits on a narrow display");
                    if (mode == PickerMode.Multi)
                    {
                        string images = Path.Combine(_dir, "images");
                        Directory.CreateDirectory(images);
                        picker.TestSavePickerFrame(Path.Combine(images, "multi-capture-edit.png")); // synthetic pixels only
                    }

                    var edge = new Point(resized.Left, resized.Top + resized.Height / 2);
                    var far = new Point(edge.X - 90, edge.Y + 14);
                    Press(edge); Move(far); picker.Escape(); Release(far);
                    Check(Open() && picker.Picked.SequenceEqual(new[] { resized, b }), mode + ": Esc cancels just the edit, and release still cannot capture");

                    var other = new Rectangle(350, 40, 55, 40);
                    Add(other);
                    picker.TestPickerKey(System.Windows.Forms.Keys.Delete);
                    Check(Open() && picker.Picked.SequenceEqual(new[] { resized, b }), mode + ": Delete removes the active box without capturing");

                    picker.TestPickerKey(System.Windows.Forms.Keys.Enter);
                    var bounds = Rectangle.Union(resized, b);
                    var ca = resized; ca.Offset(area.Location);
                    var cb = b; cb.Offset(area.Location);
                    Check(picker.DialogResult == System.Windows.Forms.DialogResult.OK && picker.SelectedRegions.SequenceEqual(new[] { ca, cb }),
                        mode + ": only Enter captures the edited areas, preserving their order");
                    using (var result = picker.SelectedImage)
                    {
                        Check(result != null && result.Size == bounds.Size &&
                            result.GetPixel(marker.X - bounds.X, marker.Y - bounds.Y).ToArgb() == Color.Red.ToArgb() &&
                            result.GetPixel(b.X + 5 - bounds.X, b.Y + 5 - bounds.Y).ToArgb() == Color.Lime.ToArgb() &&
                            result.GetPixel(b.X + 5 - bounds.X, resized.Bottom - 5 - bounds.Y).A == 0,
                            mode + ": edited geometry captures newly included pixels and keeps the other pick and transparent gap");
                    }
                }
            }

            var small = new Rectangle(40, 40, 3, 4);
            var corner = SelectionGrip.Right | SelectionGrip.Bottom;
            var target = MultiSelectionEdit.Handle(small, corner);
            Check(!target.IsEmpty && MultiSelectionEdit.HitHandle(small, new Point(target.X + 3, target.Y + 3)) == corner,
                "multi-area: a tiny pick has a separate, hittable corner grip");
            Check(MultiSelectionEdit.HitHandle(small, new Point(small.X + 1, small.Y + 1)) == SelectionGrip.None,
                "multi-area: the center of a tiny pick can still be moved");
            var box = new Rectangle(50, 45, 30, 40);
            Check(MultiSelectionEdit.Apply(box, SelectionGrip.Move, Point.Empty, new Point(-120, 500), size) ==
                new Rectangle(0, 320, 30, 40), "multi-area: movement clamps to the screen without stretching");
            Check(MultiSelectionEdit.Apply(box, SelectionGrip.Left, Point.Empty, new Point(-100, 40), size) ==
                new Rectangle(0, 45, 80, 40), "multi-area: a side moves by one axis and clamps to the screen");
            Check(MultiSelectionEdit.Apply(box, SelectionGrip.Bottom, Point.Empty, new Point(0, -100), size) ==
                new Rectangle(50, 45, 30, 1), "multi-area: dragging past the opposite edge cannot invert the box");
        }
        catch (Exception ex) { Fail("editing multiple picked areas: " + ex); }
    }

    private static void TestPickerArrangeFrames()
    {
        try
        {
            var size = new Size(520, 360);
            var area = new Rectangle(System.Windows.Forms.Screen.PrimaryScreen.Bounds.Location, size);
            var a = new Rectangle(250, 130, 60, 53);
            var b = new Rectangle(35, 45, 80, 45);
            var c = new Rectangle(150, 220, 43, 51);
            var before = new[] { a, b, c };
            var stacked = new[] { new Rectangle(250, 102, 60, 53), b, new Rectangle(150, 167, 43, 51) };
            foreach (var horizontal in new[] { false, true })
            foreach (FrameAnchor edge in Enum.GetValues(typeof(FrameAnchor)))
            {
                int Anchor(Rectangle r) => (horizontal ? r.X : r.Y) +
                    (edge == FrameAnchor.Start ? 0 : (horizontal ? r.Width : r.Height) / (edge == FrameAnchor.Center ? 2 : 1));
                var same = MultiSelectionArrange.Align(before, 1, horizontal, edge, size);
                Check(same.All(r => Anchor(r) == Anchor(b)) && same[1] == b &&
                    same.Select(r => r.Size).SequenceEqual(before.Select(r => r.Size)) &&
                    same.Select(r => horizontal ? r.Y : r.X).SequenceEqual(before.Select(r => horizontal ? r.Y : r.X)),
                    "multi-frame arrangement: " + edge + (horizontal ? " horizontally" : " vertically") + " uses the active frame, keeps size and the other axis");
            }
            var atEdge = new[] { new Rectangle(500, 20, 20, 20), new Rectangle(10, 100, 100, 30) };
            var edgeAligned = MultiSelectionArrange.Align(atEdge, 0, true, FrameAnchor.Start, size);
            Check(edgeAligned.All(r => r.X == 420 && r.Right <= 520), "multi-frame arrangement: all frames stay aligned and inside the desktop at an edge");
            var crowded = new[] { new Rectangle(2, 10, 181, 20), new Rectangle(8, 36, 182, 20), new Rectangle(20, 64, 180, 20) };
            Check(!MultiSelectionArrange.CanSpace(crowded, true, null, size) &&
                MultiSelectionArrange.Space(crowded, true, null, size).SequenceEqual(crowded),
                "multi-frame arrangement: an impossible distribution leaves every box unchanged");
            var narrow = new[] { new Rectangle(0, 10, 180, 20), new Rectangle(195, 35, 120, 18), new Rectangle(327, 64, 183, 20) };
            var spaced = MultiSelectionArrange.Space(narrow, true, null, size);
            Check(spaced[0].Left == 0 && spaced[2].Right == 510 &&
                Math.Abs((spaced[2].Left - spaced[1].Right) - (spaced[1].Left - spaced[0].Right)) <= 1,
                "multi-frame arrangement: distribution uses equal edge gaps with at most one pixel of rounding");

            using (var bitmap = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(bitmap))
                {
                    g.Clear(Color.FromArgb(33, 47, 67));
                    g.FillRectangle(Brushes.CornflowerBlue, stacked[0]);
                    g.FillRectangle(Brushes.SeaGreen, stacked[1]);
                    g.FillRectangle(Brushes.DarkGoldenrod, stacked[2]);
                }
                foreach (var mode in new[] { PickerMode.Multi, PickerMode.Region })
                using (var picker = new RegionSelector(bitmap, area, false) { Mode = mode, UseAutomation = false, MultiTransparent = true })
                {
                    bool Open() => !picker.IsDisposed && picker.Visible && picker.DialogResult == System.Windows.Forms.DialogResult.None;
                    void Add(Rectangle r) => picker.TestDrag(r.Location, new Point(r.Right - 1, r.Bottom - 1), mode == PickerMode.Region);
                    System.Windows.Forms.Keys Key(string letter) => (System.Windows.Forms.Keys)Enum.Parse(typeof(System.Windows.Forms.Keys), letter);
                    void Choose(string key) => picker.TestPickerKey(Key(key));
                    var anchor = new Point(b.X + 30, b.Y + 15);
                    picker.Show();
                    Pump();
                    Add(a);
                    picker.TestRightClick(new Point(a.X + 30, a.Y + 20));
                    Check(!PkItems(picker.TestMenu).Any(mi => PkHeader(mi) == "Align frames"), mode + ": a single frame has no arrangement menu");
                    Choose("Escape");
                    Add(b);
                    picker.TestRightClick(anchor);
                    var two = PkItems(picker.TestMenu).Single(mi => PkHeader(mi) == "Space frames");
                    Check(!PkItems(two).Any(mi => PkHeader(mi).StartsWith("Even ") && mi.IsEnabled) &&
                        PkItems(two).Count(mi => PkHeader(mi).Contains("12 px") && mi.IsEnabled) == 2,
                        mode + ": two boxes support 12 px spacing but not even distribution");
                    Choose("Escape");

                    Add(c);
                    picker.TestRightClick(anchor); // right-clicking the second frame also makes it the anchor
                    Choose("A");
                    Choose("L");
                    Check(Open() && !picker.MenuOpen && picker.Picked.All(r => r.Left == b.Left) && picker.Picked[1] == b,
                        mode + ": actual right-click Align left uses the clicked frame and does not capture");
                    picker.TestPickerKey(System.Windows.Forms.Keys.Control | System.Windows.Forms.Keys.Z);
                    Check(Open() && picker.Picked.SequenceEqual(before), mode + ": Ctrl+Z restores the frames before the arrangement");

                    picker.TestRightClick(anchor);
                    Choose("P");
                    Choose("H");
                    var across = picker.Picked.OrderBy(r => r.Left).ToArray();
                    Check(Open() && across[1].Left - across[0].Right == 46 && across[2].Left - across[1].Right == 46 &&
                        picker.Picked.Select(r => r.Size).SequenceEqual(before.Select(r => r.Size)),
                        mode + ": actual right-click spacing keeps sizes and equalizes horizontal gaps");
                    picker.TestPickerKey(System.Windows.Forms.Keys.Control | System.Windows.Forms.Keys.Z);
                    picker.TestRightClick(anchor);
                    Choose("P");
                    Choose("X");
                    Check(Open() && !picker.MenuOpen && picker.Picked.SequenceEqual(stacked), mode + ": the menu sets 12 px vertical gaps and keeps the editor open");

                    if (mode == PickerMode.Multi)
                        picker.TestSavePickerFrame(Path.Combine(ImagesDir(), "multi-capture-arranged.png")); // only synthetic pixels

                    picker.TestPickerKey(System.Windows.Forms.Keys.Enter);
                    var bounds = Rectangle.Union(Rectangle.Union(stacked[0], stacked[1]), stacked[2]);
                    var expected = stacked.Select(r => { r.Offset(area.Location); return r; });
                    using (var image = picker.SelectedImage)
                    {
                        Check(picker.DialogResult == System.Windows.Forms.DialogResult.OK && picker.SelectedRegions.SequenceEqual(expected) &&
                            image != null && image.Size == bounds.Size &&
                            image.GetPixel(stacked[0].X + 3 - bounds.X, stacked[0].Y + 3 - bounds.Y).ToArgb() == Color.CornflowerBlue.ToArgb(),
                            mode + ": Enter captures the new positions in original pick order, with the expected pixels");
                    }
                }
            }
        }
        catch (Exception ex) { Fail("arranging multiple picked areas: " + ex); }
    }

    // ---------- v0.1.56: the first Esc drops a selection, the next cancels; Esc counts even out of the foreground ----------

        private static void TestPickerEscape()
        {
            try
            {
                using (var frozen = ScreenCapture.CaptureVirtualScreen(out var vb))
                using (var picker = new RegionSelector(frozen, vb, false))
                {
                    picker.Show();
                    Pump();
                    bool Open() => !picker.IsDisposed && picker.Visible && picker.DialogResult == System.Windows.Forms.DialogResult.None;
                    picker.TestDrag(new Point(20, 20), new Point(119, 89), add: true);
                    Check(picker.Picked.Count == 1 && picker.HasSelection, "Esc setup: one area picked with Ctrl or Shift");
                    picker.Escape();
                    Check(picker.Picked.Count == 0 && !picker.HasSelection && Open(), "the first Esc drops the picked areas and keeps the picker open");
                    picker.TestBeginDrag(new Point(40, 40));
                    picker.TestMove(new Point(160, 140));
                    Check(picker.HasSelection, "Esc setup: a drag under way");
                    picker.Escape();
                    Check(!picker.HasSelection && Open(), "Esc during a drag drops the drag and keeps the picker open");

                    // the real key, with another window in front: the picker reads the keyboard itself
                    var other = new System.Windows.Window { Width = 200, Height = 120, Left = vb.X + 10, Top = vb.Y + 10, Topmost = true, ShowInTaskbar = false, Title = "Esc test" };
                    try
                    {
                        other.Show(); other.Activate(); PkPump(200);
                        picker.TestDrag(new Point(20, 20), new Point(119, 89), add: true);
                        PkKey(0x1B, 0, 0, UIntPtr.Zero); PkKey(0x1B, 0, 2, UIntPtr.Zero);
                        PkPump(300);
                        if (picker.Picked.Count == 1 && Open())
                        {
                            Line("  info the real Esc didn't reach the keyboard state here (no input desktop); key checks skipped");
                            picker.Escape();   // drop the area picked for the key check, so the next Esc has nothing selected
                            Check(picker.Picked.Count == 0 && Open(), "Esc drops the picked area again before cancelling");
                        }
                        else
                        {
                            Check(picker.Picked.Count == 0 && Open(), "a real Esc with another window in front drops the picked areas (picker stays open)");
                            PkKey(0x1B, 0, 0, UIntPtr.Zero); PkKey(0x1B, 0, 2, UIntPtr.Zero);
                            PkPump(300);
                            Check(picker.DialogResult == System.Windows.Forms.DialogResult.Cancel, "a second real Esc cancels the capture (" + picker.DialogResult + ")");
                        }
                    }
                    finally { other.Close(); }
                    if (Open()) { picker.Escape(); Pump(); }
                    Check(picker.DialogResult == System.Windows.Forms.DialogResult.Cancel, "Esc with nothing selected cancels the capture");
                }
            }
            catch (Exception ex) { Fail("Esc in the picker: " + ex); }
        }

        // ---------- the picture's own shapes ----------

        private static readonly Color PkGround = Color.FromArgb(243, 243, 243);

        /// <summary>The tight box of every pixel in the rectangle that differs from the ground as the detector counts it.</summary>
        private static Rectangle PkTruth(Bitmap b, Rectangle within)
        {
            int minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1;
            for (int y = within.Top; y < within.Bottom; y++)
                for (int x = within.Left; x < within.Right; x++)
                {
                    var c = b.GetPixel(x, y);
                    if (Math.Abs(c.R - PkGround.R) + Math.Abs(c.G - PkGround.G) + Math.Abs(c.B - PkGround.B) <= VisualBlob.Tolerance) continue;
                    minX = Math.Min(minX, x); minY = Math.Min(minY, y); maxX = Math.Max(maxX, x); maxY = Math.Max(maxY, y);
                }
            return maxX < 0 ? Rectangle.Empty : Rectangle.FromLTRB(minX, minY, maxX + 1, maxY + 1);
        }

        private static void TestPickerBlob()
        {
            using (var b = new Bitmap(360, 260, PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(b))
                {
                    g.Clear(PkGround);
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    // a desktop-style icon: a folder-ish tile with a border, and its label under it
                    using (var fill = new LinearGradientBrush(new Rectangle(60, 40, 48, 48), Color.FromArgb(0x17, 0x65, 0xc5), Color.FromArgb(0x5a, 0x9a, 0xe8), 90f))
                        g.FillRectangle(fill, 60, 40, 48, 48);
                    g.DrawRectangle(Pens.Navy, 60, 40, 47, 47);
                    g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
                    using (var font = new Font("Segoe UI", 9f))
                        g.DrawString("NHCSB-For...", font, Brushes.Black, new RectangleF(34, 89, 100, 18), new StringFormat { Alignment = StringAlignment.Center });
                    // a second icon well away from the first
                    g.FillEllipse(Brushes.IndianRed, 230, 44, 40, 40);
                }
                var truth = PkTruth(b, new Rectangle(20, 20, 140, 110));
                var clip = new Rectangle(0, 0, b.Width, b.Height);
                var onIcon = VisualBlob.Find(b, new Point(84, 64), clip);
                Check(!truth.IsEmpty && RegionSelector.Near(onIcon, truth, 1), "a drawn icon with its label on a flat background gives one tight box: " + onIcon + " (drawn: " + truth + ")");
                Point onLabel = Point.Empty;
                for (int y = truth.Bottom - 2; y > truth.Bottom - 10 && onLabel.IsEmpty; y--)
                    for (int x = truth.Left; x < truth.Right && onLabel.IsEmpty; x++)
                    {
                        var c = b.GetPixel(x, y);
                        if (Math.Abs(c.R - PkGround.R) + Math.Abs(c.G - PkGround.G) + Math.Abs(c.B - PkGround.B) > 200) onLabel = new Point(x, y);
                    }
                var fromLabel = onLabel.IsEmpty ? Rectangle.Empty : VisualBlob.Find(b, onLabel, clip);
                Check(fromLabel == onIcon, "pointing at the label gives the same icon-and-label box (" + fromLabel + ")");
                Check(VisualBlob.Find(b, new Point(20, 200), clip).IsEmpty && VisualBlob.Find(b, new Point(180, 60), clip).IsEmpty, "a point on the flat background gives nothing");
                var second = VisualBlob.Find(b, new Point(250, 64), clip);
                Check(RegionSelector.Near(second, PkTruth(b, new Rectangle(200, 20, 120, 100)), 1), "a second shape far from the first is its own box: " + second);
                var clipped = VisualBlob.Find(b, new Point(84, 64), new Rectangle(40, 30, 90, 50));
                Check(clipped.IsEmpty, "a shape that runs out of the part being searched isn't offered (" + clipped + ")");
            }
            using (var big = new Bitmap(320, 240, PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(big)) { g.Clear(PkGround); g.FillRectangle(Brushes.SeaGreen, 20, 10, 280, 220); }
                Check(VisualBlob.Find(big, new Point(160, 120), new Rectangle(0, 0, 320, 240)).IsEmpty, "a shape bigger than the search area (a panel, not an item) gives nothing");
            }
            using (var noise = new Bitmap(300, 300, PixelFormat.Format32bppArgb))
            {
                var rnd = new Random(3);
                for (int y = 0; y < 300; y++) for (int x = 0; x < 300; x++) noise.SetPixel(x, y, Color.FromArgb(rnd.Next(256), rnd.Next(256), rnd.Next(256)));
                Check(VisualBlob.Find(noise, new Point(150, 150), new Rectangle(0, 0, 300, 300)).IsEmpty, "a busy picture (a photo, no plain background) gives nothing");
            }
            // cost: it runs on a pointer move, so it must be quick
            using (var b = new Bitmap(800, 600, PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(b))
                {
                    g.Clear(PkGround);
                    for (int i = 0; i < 40; i++) g.FillRectangle(Brushes.SteelBlue, 20 + (i % 10) * 76, 20 + (i / 10) * 140, 48, 48);
                }
                using (var surface = DibSurface.From(b))
                {
                    var times = new List<double>();
                    var sw = new Stopwatch();
                    for (int i = 0; i < 200; i++)
                    {
                        var p = new Point(30 + (i * 37) % 740, 30 + (i * 53) % 540);
                        sw.Restart();
                        VisualBlob.Find(surface, p, new Rectangle(0, 0, 800, 600));
                        times.Add(sw.Elapsed.TotalMilliseconds);
                    }
                    times.Sort();
                    double p95 = times[(int)(times.Count * 0.95)];
                    Check(p95 < 6, $"finding a shape takes {times.Average():0.00} ms on average, {p95:0.00} ms at the 95th percentile (it runs on a pointer move)");
                    var onTile = VisualBlob.Find(surface, new Point(44, 44), new Rectangle(0, 0, 800, 600));
                    Check(onTile == new Rectangle(20, 20, 48, 48), "the picker's own picture gives the same answer (" + onTile + ")");
                }
            }
        }

        // ---------- which level is highlighted first ----------

        private static void TestPickerItemRules()
        {
            var screen = new SnapTarget { Bounds = new Rectangle(0, 0, 1920, 1080), IsScreen = true, Title = "Screen 1", Label = "Screen 1" };
            var win = new SnapTarget { Handle = new IntPtr(1), Bounds = new Rectangle(100, 100, 1000, 700), Title = "Documents", IsTopLevel = true };
            ElementHit H(ControlType t, string name, int x, int y, int w, int h) => new ElementHit { Kind = t.LocalizedControlType, TypeId = t.Id, Name = name, Bounds = new Rectangle(x, y, w, h) };
            string Desc(List<SnapTarget> c) => string.Join(" > ", c.Select(t => t.IsTopLevel ? "Window" : t.Label));
            var window = H(ControlType.Window, "Documents", 100, 100, 1000, 700);
            var view = H(ControlType.Pane, "Items View", 300, 200, 800, 600);
            var list = H(ControlType.List, "Items View", 300, 200, 800, 600);

            var icon = H(ControlType.ListItem, "NHCSB-Forms.pdf", 320, 220, 96, 110);
            var nameBox = H(ControlType.Edit, "Name", 324, 300, 88, 28);
            var c1 = RegionSelector.BuildChain(new Point(360, 310), screen, win, new List<ElementHit> { window, view, list, icon, nameBox }, null, null, false);
            Check(c1[RegionSelector.DefaultIndex(c1, false)].Label == "List item: NHCSB-Forms.pdf", "a file in Explorer's icon view is highlighted on its own, even over its name: " + Desc(c1) + " #" + RegionSelector.DefaultIndex(c1, false));
            Check(RegionSelector.DefaultIndex(c1, true) == c1.Count - 1, "Smallest first still goes to the deepest part (" + c1.Last().Label + ")");
            var gap = RegionSelector.BuildChain(new Point(700, 700), screen, win, new List<ElementHit> { window, view, list }, null, null, false);
            Check(!gap[RegionSelector.DefaultIndex(gap, false)].IsItem && gap[RegionSelector.DefaultIndex(gap, false)].Bounds == view.Bounds, "between files it's the items view, as before: " + Desc(gap));

            var row = H(ControlType.DataItem, "Budget.xlsx", 300, 260, 800, 22);
            var c2 = RegionSelector.BuildChain(new Point(500, 270), screen, win, new List<ElementHit> { window, view, list, row }, null, null, false);
            Check(c2[RegionSelector.DefaultIndex(c2, false)].Label == "Data item: Budget.xlsx" || c2[RegionSelector.DefaultIndex(c2, false)].IsItem, "a row in details view is highlighted on its own: " + Desc(c2));
            var listRow = H(ControlType.ListItem, "Budget.xlsx", 300, 260, 800, 22);
            var c2b = RegionSelector.BuildChain(new Point(500, 270), screen, win, new List<ElementHit> { window, view, list, listRow }, null, null, false);
            Check(c2b[RegionSelector.DefaultIndex(c2b, false)].IsItem, "so is a list-view row reported as a list item");

            var huge = H(ControlType.ListItem, "Conversation", 300, 200, 800, 500);
            var c3 = RegionSelector.BuildChain(new Point(500, 400), screen, win, new List<ElementHit> { window, view, list, huge }, null, null, false);
            Check(!c3[RegionSelector.DefaultIndex(c3, false)].IsItem, "a list item the size of a page is a container, not an item: " + c3[RegionSelector.DefaultIndex(c3, false)].Label);

            var toolbarButton = H(ControlType.Button, "Save", 110, 135, 30, 30);
            var c4 = RegionSelector.BuildChain(new Point(120, 150), screen, win, new List<ElementHit> { window, H(ControlType.Pane, "Main", 100, 130, 1000, 670), H(ControlType.ToolBar, "Formatting", 100, 130, 1000, 40), toolbarButton }, null, null, false);
            Check(c4[RegionSelector.DefaultIndex(c4, false)].Label.StartsWith("Pane"), "an app's toolbar button keeps the content first (one wheel turn reaches it): " + Desc(c4));

            // the taskbar and the notification area: each button on its own
            var bar = new SnapTarget { Handle = new IntPtr(7), Bounds = new Rectangle(0, 1032, 1920, 48), Title = "", IsTopLevel = true };
            var tbHits = new List<ElementHit> { H(ControlType.Pane, "Taskbar", 0, 1032, 1920, 48), H(ControlType.Pane, "Running applications", 200, 1032, 1200, 48), H(ControlType.Button, "Notepad", 300, 1032, 48, 48) };
            var c5 = RegionSelector.BuildChain(new Point(320, 1050), screen, bar, tbHits, null, null, false, trayHost: true);
            Check(c5[RegionSelector.DefaultIndex(c5, false)].Label == "Button: Notepad", "a taskbar button is highlighted on its own: " + Desc(c5));
            var c5b = RegionSelector.BuildChain(new Point(320, 1050), screen, bar, tbHits, null, null, false, trayHost: false);
            Check(!c5b[RegionSelector.DefaultIndex(c5b, false)].IsItem, "the same button in an ordinary window follows the ordinary rule");
            var trayIcon = H(ControlType.Button, "Network Internet access", 1700, 1040, 32, 32);
            var c6 = RegionSelector.BuildChain(new Point(1710, 1050), screen, bar, new List<ElementHit> { tbHits[0], H(ControlType.ToolBar, "Notification area", 1600, 1032, 200, 48), trayIcon }, null, null, false, trayHost: true);
            Check(c6[RegionSelector.DefaultIndex(c6, false)].Label == "Button: Network Internet access", "a tray icon is highlighted on its own: " + Desc(c6));
            Check(PickerItems.IsTrayHost("Shell_TrayWnd") && PickerItems.IsTrayHost("NotifyIconOverflowWindow") && PickerItems.IsTrayHost("TopLevelWindowForOverflowXamlIsland") && !PickerItems.IsTrayHost("Notepad"), "the taskbars and the tray's overflow are recognised by class");

            // the desktop: screen > icon, the icon first
            var deskIcon = new SnapTarget { Handle = new IntPtr(9), Bounds = new Rectangle(10, 10, 76, 90), Title = "NHCSB-Forms.pdf", Label = "Desktop icon: NHCSB-Forms.pdf", IsItem = true };
            var d1 = RegionSelector.BuildChain(new Point(40, 40), screen, null, null, null, null, false, desktopItem: deskIcon);
            Check(Desc(d1) == "Screen 1 > Desktop icon: NHCSB-Forms.pdf" && d1[RegionSelector.DefaultIndex(d1, false)] == deskIcon, "a desktop icon is the level inside the screen, highlighted first: " + Desc(d1));
            var d2 = RegionSelector.BuildChain(new Point(500, 500), screen, null, null, null, null, false, desktopItem: null);
            Check(d2.Count == 1 && d2[0].IsScreen, "off the icons the desktop gives the screen, as before");
            Check(RegionSelector.BuildChain(new Point(40, 40), screen, null, null, null, null, true, desktopItem: deskIcon).Count == 1, "window mode leaves desktop icons out");

            // steady hover: an item found by the lookup stays as moves stay inside it
            var seen = new List<List<ElementHit>> { new List<ElementHit> { window, view, list, icon } };
            Check(RegionSelector.DeepestKnown(seen, new Point(330, 230))?.Last().TypeId == ControlType.ListItem.Id, "a file found earlier keeps its kind, so it stays the highlighted level on the next move");
        }

        // ---------- a real list view in another process ----------

        private const string PkListViewScript = @"
param([string]$out, [string]$view)
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
[System.Windows.Forms.Application]::EnableVisualStyles()
$f = New-Object System.Windows.Forms.Form
$f.Text = 'NoCap picker item test'
$f.StartPosition = 'Manual'
$f.Location = New-Object System.Drawing.Point(120, 90)
$f.Size = New-Object System.Drawing.Size(560, 400)
$f.TopMost = $true
$lv = New-Object System.Windows.Forms.ListView
$lv.Dock = 'Fill'
$il = New-Object System.Windows.Forms.ImageList
$il.ImageSize = New-Object System.Drawing.Size(32, 32)
foreach ($c in 'SteelBlue','Goldenrod','SeaGreen','IndianRed') { $b = New-Object System.Drawing.Bitmap 32, 32; $g = [System.Drawing.Graphics]::FromImage($b); $g.Clear([System.Drawing.Color]::FromName($c)); $g.Dispose(); $il.Images.Add($b) }
$lv.LargeImageList = $il
$lv.SmallImageList = $il
[void]$lv.Columns.Add('Name', 200)
[void]$lv.Columns.Add('Size', 90)
$names = 'Alpha report.txt','Beta notes.txt','Gamma list.txt','Delta plan.txt'
for ($i = 0; $i -lt 4; $i++) { $it = New-Object System.Windows.Forms.ListViewItem($names[$i], $i); [void]$it.SubItems.Add('1 KB'); [void]$lv.Items.Add($it) }
$lv.View = $view
$f.Controls.Add($lv)
$f.Add_Shown({
  $f.Activate()
  $lines = @()
  foreach ($it in $lv.Items) { $r = $lv.RectangleToScreen($it.Bounds); $lines += ('{0},{1},{2},{3}' -f $r.X, $r.Y, $r.Width, $r.Height) }
  $c = $lv.RectangleToScreen($lv.ClientRectangle)
  $lines += ('{0},{1},{2},{3}' -f $c.X, $c.Y, $c.Width, $c.Height)
  [IO.File]::WriteAllLines($out + '.tmp', $lines)
  Move-Item -Force ($out + '.tmp') $out
})
[System.Windows.Forms.Application]::Run($f)
";

        private static double PkOverlap(Rectangle a, Rectangle b)
        {
            var i = Rectangle.Intersect(a, b);
            if (i.Width <= 0 || i.Height <= 0) return 0;
            long inter = (long)i.Width * i.Height;
            long union = (long)a.Width * a.Height + (long)b.Width * b.Height - inter;
            return union <= 0 ? 0 : (double)inter / union;
        }

        private static void TestPickerListView(string View)
        {
            string work = Path.Combine(_dir, "picker-listview");
            Directory.CreateDirectory(work);
            string script = Path.Combine(work, "listview.ps1"), result = Path.Combine(work, "items-" + View + ".txt");
            File.WriteAllText(script, PkListViewScript);
            try { File.Delete(result); } catch { }
            Process ps = null;
            try
            {
                try
                {
                    ps = Process.Start(new ProcessStartInfo("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -STA -File \"" + script + "\" -out \"" + result + "\" -view " + View)
                    { UseShellExecute = false, CreateNoWindow = true });
                }
                catch (Exception ex) { Skip("a list view test window needs Windows PowerShell (" + ex.Message + ")"); return; }
                var sw = Stopwatch.StartNew();
                while (!File.Exists(result) && sw.ElapsedMilliseconds < 30000 && !ps.HasExited) { Pump(); Thread.Sleep(100); }
                if (!File.Exists(result)) { Fail("the " + View + " list view test window didn't open in 30 s"); return; }
                Thread.Sleep(500);
                var rects = File.ReadAllLines(result).Where(l => l.Length > 0).Select(l => l.Split(',').Select(int.Parse).ToArray()).Select(a => new Rectangle(a[0], a[1], a[2], a[3])).ToList();
                var client = rects.Last();
                var items = rects.Take(rects.Count - 1).ToList();
                Line("  info " + View + " list view items: " + string.Join("; ", items) + " in " + client);
                Check(items.Count == 4, View + " view: the test window shows its four items");
                if (items.Count == 0) return;

                // the list view messages read the same boxes from outside the process
                IntPtr lvHwnd = IntPtr.Zero, form = IntPtr.Zero;
                var target = items[1];
                Native.EnumWindows((h, l) => { if (Native.WindowText(h) == "NoCap picker item test") { form = h; return false; } return true; }, IntPtr.Zero);
                if (form != IntPtr.Zero)
                    Native.EnumChildWindows(form, (c, l) => { if (Native.ClassName(c).IndexOf("SysListView32", StringComparison.OrdinalIgnoreCase) >= 0) { lvHwnd = c; return false; } return true; }, IntPtr.Zero);
                if (lvHwnd != IntPtr.Zero)
                {
                    var read = ListViewItems.Read(lvHwnd);
                    Line("  info read with list view messages: " + ListViewItems.LastReport + ": " + string.Join("; ", read.Select(r => r.Name + " " + r.Bounds)));
                    Check(read.Count == 4 && read.Zip(items, (r, e) => PkOverlap(r.Bounds, Rectangle.Intersect(e, client)) > 0.9).All(x => x), View + " view: the items' boxes read from another process match the list view's own");
                    if (Environment.Is64BitProcess == Environment.Is64BitOperatingSystem)
                        Check(read.Count > 1 && read[1].Name == "Beta notes.txt", View + " view: and their names (" + (read.Count > 1 ? read[1].Name : "none") + ")");
                }
                else Fail(View + " view: the test window's list view wasn't found (" + (form == IntPtr.Zero ? "no window titled NoCap picker item test" : "no SysListView32 child") + ")");

                var vs = ScreenCapture.VirtualScreen;
                using (var frozen = ScreenCapture.CaptureVirtualScreen(out var vb))
                using (var picker = new RegionSelector(frozen, vb, false))
                {
                    picker.Show();
                    Pump();
                    Point C(Point s) => new Point(s.X - vb.X, s.Y - vb.Y);
                    var centre = new Point(target.X + target.Width / 2, target.Y + target.Height / 2);
                    bool Found() => picker.Chain.Any(c => !c.IsTopLevel && !c.IsScreen && PkOverlap(c.Bounds, target) >= 0.6);
                    picker.TestMove(C(centre));
                    sw.Restart();
                    while (sw.ElapsedMilliseconds < 8000 && !(Found() && (picker.Highlighted?.IsItem ?? false))) { Thread.Sleep(40); Pump(); picker.TestMove(C(new Point(centre.X + (int)(sw.ElapsedMilliseconds / 40 % 2), centre.Y))); }
                    string chainText = string.Join(" > ", picker.Chain.Select(c => (c.IsTopLevel ? "Window" : c.Label) + " " + c.Bounds + (c.IsItem ? " [item]" : "")));
                    Line("  info " + View + " chain at the item: " + chainText + "; highlighted #" + picker.ChainIndex);
                    Check(Found(), View + " view: the picker's levels at an item's centre include that item's box (" + target + ")");
                    var h = picker.Highlighted;
                    Check(h != null && h.IsItem && PkOverlap(h.Bounds, target) >= 0.6, View + " view: the item itself is highlighted by default (" + h?.Label + " " + h?.Bounds + ")");
                    // steady: moves inside the item keep it
                    bool steady = true;
                    var hb = h?.Bounds ?? Rectangle.Empty;
                    for (int i = 1; i <= 12 && !hb.IsEmpty; i++)
                    {
                        var p = new Point(Math.Min(hb.Right - 2, centre.X + (i % 5) - 2), Math.Min(hb.Bottom - 2, centre.Y + (i % 3) - 1));
                        picker.TestMove(C(p));
                        if (picker.Highlighted == null || picker.Highlighted.Bounds != hb) { steady = false; break; }
                    }
                    Check(steady, View + " view: moving inside the item keeps it highlighted on every move, with no flick to the list (" + picker.Highlighted?.Label + ")");
                    // the wheel steps out to the list and the window, and back in
                    int at = picker.ChainIndex;
                    picker.TestWheel(+1);
                    Check(picker.ChainIndex == at - 1 && picker.Highlighted != null && picker.Highlighted.Bounds.Contains(hb), View + " view: one wheel turn up takes the item's container (" + picker.Highlighted?.Label + ")");
                    for (int i = 0; i < 8; i++) picker.TestWheel(+1);
                    Check(picker.Highlighted != null && (picker.Highlighted.IsScreen || picker.Highlighted.IsTopLevel), View + " view: further up reach the window and the screen");
                    for (int i = 0; i < 8; i++) picker.TestWheel(-1);
                    Check(picker.Highlighted != null && picker.Highlighted.Bounds == picker.Chain.Last().Bounds, View + " view: and down again to the smallest level");
                    // an empty part of the list: no item there, the list or content is highlighted
                    var empty = new Point(client.Right - 30, client.Bottom - 30);
                    if (!items.Any(r => r.Contains(empty)))
                    {
                        picker.TestMove(C(empty));
                        Thread.Sleep(300); Pump(); picker.TestMove(C(new Point(empty.X + 1, empty.Y)));
                        Check(picker.Highlighted != null && !picker.Highlighted.IsItem && !picker.Highlighted.IsScreen, View + " view: an empty part of the list highlights the list or window content (" + picker.Highlighted?.Label + ")");
                    }
                    // a click takes the item
                    picker.TestMove(C(centre));
                    Pump();
                    picker.TestClick(C(centre));
                    Check(picker.SelectedRegion.Width > 0 && PkOverlap(picker.SelectedRegion, target) >= 0.6, View + " view: a click captures just the item (" + picker.SelectedRegion + ")");
                }
            }
            catch (Exception ex) { Fail(View + " list view test: " + ex); }
            finally
            {
                try { if (ps != null && !ps.HasExited) ps.Kill(); } catch { }
                Thread.Sleep(200);
            }
        }

        // ---------- desktop icons ----------

        private static void TestPickerDesktopIcons()
        {
            var lv = ListViewItems.DesktopListView();
            if (lv == IntPtr.Zero) { Skip("desktop icons: this machine shows no desktop icon view (no Explorer desktop, or icons hidden)"); return; }
            string made = null;
            try
            {
                var icons = ListViewItems.DesktopIcons();
                Line("  info desktop icons: " + ListViewItems.LastReport + ": " + string.Join("; ", icons.Take(8).Select(i => i.Label + " " + i.Bounds)));
                if (icons.Count == 0)
                {
                    // only under --self-test, and only on a desktop with no icons at all: one temporary file, removed below
                    string desk = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                    if (string.IsNullOrEmpty(desk) || !Directory.Exists(desk)) { Skip("desktop icons: the desktop is empty and its folder isn't there to add a test file"); return; }
                    made = Path.Combine(desk, "NoCap self-test icon.txt");
                    File.WriteAllText(made, "Made by NoCap --self-test; removed when the test ends.");
                    var sw = Stopwatch.StartNew();
                    while (icons.Count == 0 && sw.ElapsedMilliseconds < 8000) { Thread.Sleep(250); Pump(); icons = ListViewItems.DesktopIcons(); }
                    Line("  info after adding a test file: " + ListViewItems.LastReport + ": " + string.Join("; ", icons.Select(i => i.Label + " " + i.Bounds)));
                    if (icons.Count == 0) { Skip("desktop icons: the desktop shows no icon even after adding a file (" + ListViewItems.LastReport + ")"); return; }
                    if (Environment.Is64BitProcess == Environment.Is64BitOperatingSystem)
                        Check(icons.Any(i => i.Title == Path.GetFileName(made) || i.Title == Path.GetFileNameWithoutExtension(made)), "the test file's icon is read with its name (" + string.Join(", ", icons.Select(i => i.Title)) + ")");
                }
                Check(icons.All(i => i.IsItem && i.Bounds.Width >= 16 && i.Bounds.Height >= 16 && i.Bounds.Width <= 400 && i.Bounds.Height <= 400), "every desktop icon has an icon-sized box with its label (" + icons.Count + " icons)");

                using (var frozen = ScreenCapture.CaptureVirtualScreen(out var vb))
                using (var picker = new RegionSelector(frozen, vb, false))
                {
                    picker.Show();
                    Pump();
                    Check(picker.DesktopIcons.Count == icons.Count, "the picker reads the same desktop icons when it opens (" + picker.DesktopIcons.Count + ")");
                    // a point on an icon that no window covers, with room to move a few pixels each way
                    SnapTarget free = null;
                    Point centre = Point.Empty;
                    bool Clear(Point c) { picker.TestMove(c); return !picker.Chain.Any(x => x.IsTopLevel); }
                    foreach (var icon in picker.DesktopIcons)
                    {
                        var ib = icon.Bounds;
                        foreach (var c in new[] { new Point(ib.X + ib.Width / 2, ib.Y + ib.Height / 2), new Point(ib.X + 8, ib.Y + ib.Height / 2), new Point(ib.X + 8, ib.Y + 12) })
                        {
                            var cc = new Point(c.X - vb.X, c.Y - vb.Y);
                            if (Clear(cc) && Clear(new Point(cc.X - 4, cc.Y - 3)) && Clear(new Point(cc.X + 4, cc.Y + 3))) { free = icon; centre = cc; break; }
                        }
                        if (free != null) break;
                    }
                    if (free == null)
                    {
                        var first = picker.DesktopIcons[0];
                        picker.TestMove(new Point(first.Bounds.X + first.Bounds.Width / 2 - vb.X, first.Bounds.Y + first.Bounds.Height / 2 - vb.Y));
                        var cover = picker.Chain.FirstOrDefault(x => x.IsTopLevel);
                        Line("  info covered by: " + (cover == null ? "?" : Native.ClassName(cover.Handle) + " \"" + cover.Title + "\" " + cover.Bounds));
                    }
                    if (free == null) { Skip("desktop icons: every icon is covered by a window here, so the picker can't be pointed at one"); return; }
                    picker.TestMove(centre);
                    Line("  info chain at a desktop icon: " + string.Join(" > ", picker.Chain.Select(c => c.Label + " " + c.Bounds)));
                    Check(picker.Highlighted != null && picker.Highlighted.Bounds == free.Bounds && picker.Highlighted.IsItem, "pointing at a desktop icon highlights just that icon and its label (" + picker.Highlighted?.Label + " " + picker.Highlighted?.Bounds + ")");
                    bool steady = true;
                    for (int i = 1; i <= 15; i++)
                    {
                        picker.TestMove(new Point(centre.X + i % 7 - 3, centre.Y + i % 5 - 2));
                        if (picker.Highlighted == null || picker.Highlighted.Bounds != free.Bounds) { steady = false; break; }
                    }
                    Check(steady, "moving over the icon keeps it highlighted, never flicking to the whole desktop");
                    picker.TestMove(centre);
                    picker.TestWheel(+1);
                    Check(picker.Highlighted != null && picker.Highlighted.IsScreen, "one wheel turn up takes the whole screen");
                    picker.TestWheel(-1);
                    var iconClient = new Rectangle(free.Bounds.X - vb.X, free.Bounds.Y - vb.Y, free.Bounds.Width, free.Bounds.Height);
                    picker.TestClick(centre, add: true);
                    Check(picker.Picked.Count == 1 && picker.Picked[0] == Rectangle.Intersect(iconClient, new Rectangle(0, 0, frozen.Width, frozen.Height)) && picker.Visible,
                        "Ctrl+click on a desktop icon picks it and keeps the picker open for more (" + picker.Picked.Count + ")");
                    picker.TestClick(centre, add: true);
                    Check(picker.Picked.Count == 0, "a second Ctrl+click on the same icon drops it");
                    picker.TestClick(centre);
                    Check(picker.SelectedRegion == free.Bounds, "a click captures the icon with its label (" + picker.SelectedRegion + ")");
                }
            }
            catch (Exception ex) { Fail("desktop icon test: " + ex); }
            finally
            {
                if (made != null) try { File.Delete(made); } catch (Exception ex) { Line("  info couldn't remove the test file: " + ex.Message); }
            }
        }

        // ---------- right-click menu ----------

        private const uint PkLeftDown = 0x0002, PkLeftUp = 0x0004, PkRightDown = 0x0008, PkRightUp = 0x0010;
        [DllImport("user32.dll", EntryPoint = "keybd_event")] private static extern void PkKey(byte vk, byte scan, uint flags, UIntPtr extra);

        private static void PkMouse(Point screen, uint down, uint up)
        {
            CaptureNative.SetCursorPos(screen.X, screen.Y);
            Thread.Sleep(30);
            var size = Marshal.SizeOf(typeof(CaptureNative.INPUT));
            CaptureNative.SendInput(1, new[] { new CaptureNative.INPUT { type = CaptureNative.INPUT_MOUSE, mi = new CaptureNative.MOUSEINPUT { dwFlags = down } } }, size);
            Thread.Sleep(30);
            CaptureNative.SendInput(1, new[] { new CaptureNative.INPUT { type = CaptureNative.INPUT_MOUSE, mi = new CaptureNative.MOUSEINPUT { dwFlags = up } } }, size);
        }

        private static void PkPump(int ms)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < ms) { Pump(); Thread.Sleep(15); }
        }

        private static List<System.Windows.Controls.MenuItem> PkItems(System.Windows.Controls.ItemsControl m) =>
            m.Items.OfType<System.Windows.Controls.MenuItem>().ToList();

        private static string PkHeader(System.Windows.Controls.MenuItem mi) => (mi.Header as string ?? "").Replace("_", "");

        private static void PkChoose(System.Windows.Controls.MenuItem mi) => mi.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent, mi));

        [DllImport("user32.dll")] private static extern bool ReleaseCapture();

        private static void TestPickerMenu(AppSettings settings)
        {
            var started = new List<(CaptureAction, int)>();
            PickerMenu.TestFollowUp = (a, d) => started.Add((a, d));
            try
            {
                // the build machine's own PrtScn opens Windows' Screen Snipping over everything; close it so real clicks reach the overlay
                CloseScreenSnipping();

                // 0.1.10: a right-click flashed the menu and it vanished: WinForms released the mouse after the click, taking it from the menu
                {
                    var pr = System.Windows.Forms.Screen.PrimaryScreen.Bounds;
                    var at0 = new Point(pr.X + pr.Width / 3, pr.Y + pr.Height / 3);
                    using (var frozen = ScreenCapture.CaptureVirtualScreen(out var vb))
                    using (var picker = new RegionSelector(frozen, vb, false))
                    {
                        picker.Show();
                        PkPump(300);
                        // how the old code failed: open the menu, then let the mouse capture go
                        picker.TestRightClick(new Point(at0.X - vb.X, at0.Y - vb.Y));
                        PkPump(200);
                        ReleaseCapture();
                        PkPump(300);
                        Line("  info a menu opened inside the click " + (picker.MenuOpen ? "survives" : "closes") + " when the mouse is let go (the 0.1.10 flash)");
                        if (picker.MenuOpen) { picker.TestMenu.IsOpen = false; PkPump(200); }
                        picker.TestRightClickMessages(new Point(at0.X - vb.X, at0.Y - vb.Y));
                        PkPump(600);
                        bool open1 = picker.MenuOpen;
                        PkPump(1200);
                        Check(open1 && picker.MenuOpen && !picker.IsDisposed && picker.Visible, "a right-click (button down and up on the overlay) opens the menu and it stays open");
                        var cancel = picker.MenuOpen ? PkItems(picker.TestMenu).LastOrDefault() : null;
                        Check(cancel != null && PkHeader(cancel) == "Cancel capture" && cancel.InputGestureText == "Esc", "the menu ends with Cancel capture (Esc)");
                        if (cancel != null) { PkChoose(cancel); PkPump(300); }
                        Check(picker.IsDisposed || !picker.Visible, "Cancel capture ends the capture");
                    }
                }

                var vs = ScreenCapture.VirtualScreen;
                var primary = System.Windows.Forms.Screen.PrimaryScreen.Bounds;
                var at = new Point(primary.X + primary.Width / 3, primary.Y + primary.Height / 3);
                using (var frozen = ScreenCapture.CaptureVirtualScreen(out var vb))
                using (var picker = new RegionSelector(frozen, vb, false))
                {
                    picker.Show();
                    picker.Activate();
                    Native.SetForegroundWindow(picker.Handle);
                    PkPump(300);
                    // a real right-click on the overlay, when the overlay is what's in front at that point
                    var front = CaptureNative.WindowFromPoint(new Native.POINT { X = at.X, Y = at.Y });
                    bool reachable = front == picker.Handle || CaptureNative.GetAncestor(front, CaptureNative.GA_ROOT) == picker.Handle;
                    bool real = false;
                    if (reachable)
                    {
                        PkMouse(at, PkRightDown, PkRightUp);
                        PkPump(600);
                        real = picker.MenuOpen;
                    }
                    if (!real)
                    {
                        Skip("a real right-click couldn't be used here (" + (reachable ? "input not delivered" : "another window is in front of the overlay: " + Native.ClassName(front) + " \"" + Native.WindowText(front) + "\"") + "); opening the menu the way the click does");
                        picker.TestRightClick(new Point(at.X - vb.X, at.Y - vb.Y));
                        PkPump(400);
                    }
                    else Check(true, "a right-click in the overlay opens its menu");
                    Check(picker.MenuOpen && !picker.IsDisposed && picker.Visible, "the overlay stays open under its menu");
                    lock (PickerMenu.Trace) foreach (var t in PickerMenu.Trace) Line("  info menu: " + t);
                    var menu = picker.TestMenu;
                    var items = PkItems(menu);
                    var headers = items.Select(PkHeader).ToList();
                    Line("  info menu: " + string.Join(" | ", items.Select(i => PkHeader(i) + (string.IsNullOrEmpty(i.InputGestureText) ? "" : " [" + i.InputGestureText + "]") + (i.IsEnabled ? "" : " (off)"))));
                    var want = new List<string> { "Capture full screen", "Capture this window", "Capture region (continue selecting)", "Scrolling capture", "Fixed size...", "Last region", "Delay" };
                    bool ocr = (System.Windows.Application.Current as NoCapApp)?.ActionHandlers.ContainsKey(CaptureAction.GrabText) ?? false;
                    if (ocr) want.Add("Grab text");
                    want.Add("Cancel capture");
                    Check(headers.SequenceEqual(want), "the menu lists: " + string.Join(", ", headers));
                    if (!ocr) Skip("Grab text isn't in the menu here: text recognition isn't available on this machine (it shows where it is)");
                    var delay = items.FirstOrDefault(i => PkHeader(i) == "Delay");
                    Check(delay != null && PkItems(delay).Select(PkHeader).SequenceEqual(new[] { "3 seconds", "5 seconds", "10 seconds" }), "Delay opens 3, 5 and 10 seconds");
                    string fs = PickerMenu.Gesture(settings, CaptureAction.FullScreen);
                    Check(items[0].InputGestureText == fs && items.Last().InputGestureText == "Esc", "shortcuts show beside the commands (full screen: \"" + items[0].InputGestureText + "\", cancel: " + items.Last().InputGestureText + ")");
                    // the menu is drawn above the overlay
                    var menuHwnd = PickerMenu.WindowOf(menu);
                    if (menuHwnd != IntPtr.Zero && Native.GetWindowRect(menuHwnd, out var mr))
                    {
                        // walk the z-order down from the menu: the overlay must come after it (another app's window may cover both)
                        bool above = false;
                        int steps = 0;
                        for (var h = Native.GetWindow(menuHwnd, 2 /* GW_HWNDNEXT */); h != IntPtr.Zero && steps < 5000; h = Native.GetWindow(h, 2), steps++)
                            if (h == picker.Handle) { above = true; break; }
                        var mid = new Native.POINT { X = mr.Left + mr.Width / 3, Y = mr.Top + mr.Height / 2 };
                        var under = CaptureNative.WindowFromPoint(mid);
                        Line("  info at the menu's middle: " + (under == menuHwnd || CaptureNative.GetAncestor(under, CaptureNative.GA_ROOT) == menuHwnd ? "the menu" : Native.ClassName(under) + " \"" + Native.WindowText(under) + "\""));
                        Check(above, "the menu shows on top of the overlay (above it in the z-order)");
                        try
                        {
                            using (var shot = ScreenCapture.CaptureRect(Rectangle.Inflate(mr.ToRectangle(), 12, 12), false))
                                shot.Save(Path.Combine(ImagesDir(), "picker-menu.png"), ImageFormat.Png);
                        }
                        catch (Exception ex) { Line("  info menu picture not saved: " + ex.Message); }
                    }
                    else Fail("the menu has no window of its own");
                    // the keyboard: Esc closes the menu only
                    if (real)
                    {
                        PkKey(0x1B, 0, 0, UIntPtr.Zero); PkKey(0x1B, 0, 2, UIntPtr.Zero);
                        PkPump(400);
                        Check(!picker.MenuOpen && !picker.IsDisposed && picker.Visible, "Esc closes the menu and leaves the overlay open");
                    }
                    else { menu.IsOpen = false; PkPump(200); }

                    // Capture region (continue selecting) keeps the overlay
                    picker.TestRightClick(new Point(at.X - vb.X, at.Y - vb.Y));
                    PkPump(300);
                    PkChoose(PkItems(picker.TestMenu).First(i => PkHeader(i).StartsWith("Capture region")));
                    PkPump(200);
                    Check(!picker.MenuOpen && !picker.IsDisposed && picker.Visible && picker.DialogResult == System.Windows.Forms.DialogResult.None, "Capture region closes the menu and keeps selecting");

                    // Cancel closes the overlay (with a real click on it where input reaches the menu)
                    picker.TestRightClick(new Point(at.X - vb.X, at.Y - vb.Y));
                    PkPump(400);
                    var cancel = PkItems(picker.TestMenu).Last();
                    bool clicked = false;
                    if (real)
                    {
                        var p = cancel.PointToScreen(new System.Windows.Point(cancel.ActualWidth / 3, cancel.ActualHeight / 2));
                        PkMouse(new Point((int)p.X, (int)p.Y), PkLeftDown, PkLeftUp);
                        PkPump(500);
                        clicked = picker.IsDisposed || !picker.Visible;
                    }
                    if (!clicked) { PkChoose(cancel); PkPump(300); }
                    Check(picker.IsDisposed || !picker.Visible, "choosing Cancel closes the overlay" + (clicked ? " (clicked)" : ""));
                    Check(picker.DialogResult == System.Windows.Forms.DialogResult.Cancel && picker.SelectedImage == null, "and nothing is captured");
                }

                // Capture full screen takes the monitor under the pointer from the frozen picture
                using (var frozen = ScreenCapture.CaptureVirtualScreen(out var vb))
                using (var picker = new RegionSelector(frozen, vb, false))
                {
                    picker.Show();
                    PkPump(200);
                    picker.TestRightClick(new Point(at.X - vb.X, at.Y - vb.Y));
                    PkPump(300);
                    PkChoose(PkItems(picker.TestMenu)[0]);
                    PkPump(200);
                    var expect = settings.FullScreenScope == "AllMonitors" ? vb : Rectangle.Intersect(System.Windows.Forms.Screen.FromPoint(at).Bounds, vb);
                    Check(picker.DialogResult == System.Windows.Forms.DialogResult.OK && picker.SelectedRegion == expect && picker.SelectedImage != null, "Capture full screen takes the screen under the pointer (" + picker.SelectedRegion + ")");
                }

                // Delay > 5 seconds closes this picker and starts a delayed region capture after it
                using (var frozen = ScreenCapture.CaptureVirtualScreen(out var vb))
                using (var picker = new RegionSelector(frozen, vb, false))
                {
                    picker.Show();
                    PkPump(200);
                    picker.TestRightClick(new Point(at.X - vb.X, at.Y - vb.Y));
                    PkPump(300);
                    var delay = PkItems(picker.TestMenu).First(i => PkHeader(i) == "Delay");
                    PkChoose(PkItems(delay)[1]);
                    PkPump(200);
                    Check((picker.IsDisposed || !picker.Visible) && started.Count == 1 && started[0].Item1 == CaptureAction.Region && started[0].Item2 == 5, "Delay > 5 seconds closes the overlay and starts a region capture with a 5 second countdown");
                }
                Check(PickerMenu.FollowUp(PickerMenuCommand.Scrolling)?.action == CaptureAction.Scrolling && PickerMenu.FollowUp(PickerMenuCommand.Fixed)?.action == CaptureAction.FixedRegion
                      && PickerMenu.FollowUp(PickerMenuCommand.GrabText)?.action == CaptureAction.GrabText && PickerMenu.FollowUp(PickerMenuCommand.FullScreen) == null,
                    "Scrolling capture, Fixed size and Grab text start their own captures; full screen, this window and last region are taken from the frozen screen");
            }
            catch (Exception ex) { Fail("picker menu test: " + ex); }
            finally { PickerMenu.TestFollowUp = null; }
        }
    }
}
