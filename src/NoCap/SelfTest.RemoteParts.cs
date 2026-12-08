using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using NoCap.Capture;

namespace NoCap
{
    // v0.1.103: the parts of a remote view (Remote Desktop, ScreenConnect, GoToAssist ...) found in its picture.
    internal static partial class SelfTest
    {
        private static void TestRemoteParts(AppSettings settings)
        {
            TestRemotePartsPicture();
            TestRemotePartsDefault();
            TestRemoteAppsList();
            TestRemotePartsPicker();
        }

        /// <summary>A remote desktop as the remote machine draws it: wallpaper, an app window with a dialog over it, a taskbar.</summary>
        internal sealed class RemoteScene
        {
            public const int W = 1600, H = 900;
            public static readonly Rectangle Window = new Rectangle(120, 60, 1100, 700);
            public static readonly Rectangle TitleBar = new Rectangle(120, 60, 1100, 36);
            public static readonly Rectangle Dialog = new Rectangle(420, 220, 560, 380);
            public static readonly Rectangle ListBox = new Rectangle(444, 280, 512, 200);
            public static readonly Rectangle Ok = new Rectangle(740, 540, 100, 34);
            public static readonly Rectangle Cancel = new Rectangle(856, 540, 100, 34);
            public static readonly Rectangle Taskbar = new Rectangle(0, 852, 1600, 48);
            public static readonly Rectangle Card = new Rectangle(140, 120, 240, 90);   // a card in the window's own side panel

            public static Bitmap Draw()
            {
                var b = new Bitmap(W, H, PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(b))
                {
                    using (var wall = new LinearGradientBrush(new Rectangle(0, 0, W, H), Color.FromArgb(0x9f, 0xc4, 0xe8), Color.FromArgb(0x1c, 0x3f, 0x9a), 35f))
                        g.FillRectangle(wall, 0, 0, W, H);
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    using (var swirl = new Pen(Color.FromArgb(120, 0x4d, 0xb6, 0xff), 60)) g.DrawBezier(swirl, 0, 700, 500, 200, 1000, 900, 1600, 300);
                    g.SmoothingMode = SmoothingMode.None;
                    g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
                    // the app window: a title bar, a side panel with a card, and text in its page
                    g.FillRectangle(Brushes.White, Window);
                    using (var title = new SolidBrush(Color.FromArgb(0xf3, 0xf3, 0xf3))) g.FillRectangle(title, TitleBar);
                    using (var border = new Pen(Color.FromArgb(0x70, 0x70, 0x70))) g.DrawRectangle(border, Window.X, Window.Y, Window.Width - 1, Window.Height - 1);
                    using (var line = new Pen(Color.FromArgb(0xd0, 0xd0, 0xd0))) g.DrawLine(line, Window.X, TitleBar.Bottom, Window.Right - 1, TitleBar.Bottom);
                    using (var font = new Font("Segoe UI", 10f))
                    {
                        g.DrawString("Server Inventory - Guest", font, Brushes.Black, Window.X + 12, Window.Y + 9);
                        using (var card = new SolidBrush(Color.FromArgb(0xfa, 0xfa, 0xfc))) g.FillRectangle(card, Card);
                        using (var cardEdge = new Pen(Color.FromArgb(0xb8, 0xc4, 0xd6))) g.DrawRectangle(cardEdge, Card.X, Card.Y, Card.Width - 1, Card.Height - 1);
                        g.DrawString("Replicate servers", font, Brushes.Navy, Card.X + 10, Card.Y + 10);
                        g.DrawString("Copies whole servers and keeps them in sync.", font, Brushes.DimGray, new RectangleF(Card.X + 10, Card.Y + 34, Card.Width - 20, 50));
                        for (int i = 0; i < 14; i++)
                            g.DrawString("Line " + (i + 1) + " of the page: every node must be able to open the same files.", font, Brushes.Black, 420, 120 + i * 44);
                        // the dialog over it, with a list box and two buttons
                        using (var shadow = new SolidBrush(Color.FromArgb(60, 0, 0, 0))) g.FillRectangle(shadow, Dialog.X + 4, Dialog.Y + 6, Dialog.Width, Dialog.Height);
                        using (var face = new SolidBrush(Color.FromArgb(0xf9, 0xf9, 0xf9))) g.FillRectangle(face, Dialog);
                        using (var edge = new Pen(Color.FromArgb(0x55, 0x55, 0x55))) g.DrawRectangle(edge, Dialog.X, Dialog.Y, Dialog.Width - 1, Dialog.Height - 1);
                        g.DrawString("Select output", font, Brushes.Black, Dialog.X + 20, Dialog.Y + 18);
                        g.FillRectangle(Brushes.White, ListBox);
                        using (var edge = new Pen(Color.FromArgb(0x7a, 0x7a, 0x7a))) g.DrawRectangle(edge, ListBox.X, ListBox.Y, ListBox.Width - 1, ListBox.Height - 1);
                        for (int i = 0; i < 8; i++) g.DrawString("L" + (i + 2) + "   No   Yes   Down   off   0", font, Brushes.Black, ListBox.X + 8, ListBox.Y + 6 + i * 23);
                        using (var okFill = new SolidBrush(Color.FromArgb(0x3b, 0x82, 0xf6))) g.FillRectangle(okFill, Ok);
                        g.DrawString("Copy", font, Brushes.White, Ok.X + 30, Ok.Y + 7);
                        g.FillRectangle(Brushes.White, Cancel);
                        using (var edge = new Pen(Color.FromArgb(0x8a, 0x8a, 0x8a))) g.DrawRectangle(edge, Cancel.X, Cancel.Y, Cancel.Width - 1, Cancel.Height - 1);
                        g.DrawString("Close", font, Brushes.Black, Cancel.X + 28, Cancel.Y + 7);
                    }
                    using (var bar = new SolidBrush(Color.FromArgb(0xee, 0xf0, 0xf4))) g.FillRectangle(bar, Taskbar);
                    for (int i = 0; i < 6; i++) using (var icon = new SolidBrush(Color.FromArgb(0x20 + i * 30, 0x60, 0xc0))) g.FillRectangle(icon, 640 + i * 52, 862, 28, 28);
                }
                return b;
            }

            /// <summary>The picture as a remote-access viewer shows it: scaled down to fit, then compressed.</summary>
            public static Bitmap Viewed(Bitmap remote, double scale, int jpegQuality)
            {
                int w = (int)Math.Round(remote.Width * scale), h = (int)Math.Round(remote.Height * scale);
                var small = new Bitmap(w, h, PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(small))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.DrawImage(remote, new Rectangle(0, 0, w, h));
                }
                var jpeg = ImageCodecInfo.GetImageEncoders().First(e => e.FormatID == ImageFormat.Jpeg.Guid);
                using (var ms = new MemoryStream())
                using (var p = new EncoderParameters(1))
                {
                    p.Param[0] = new EncoderParameter(Encoder.Quality, (long)jpegQuality);
                    small.Save(ms, jpeg, p);
                    small.Dispose();
                    ms.Position = 0;
                    using (var decoded = new Bitmap(ms)) return decoded.Clone(new Rectangle(0, 0, w, h), PixelFormat.Format32bppArgb);
                }
            }

            public static Rectangle Scale(Rectangle r, double s) =>
                Rectangle.FromLTRB((int)Math.Round(r.Left * s), (int)Math.Round(r.Top * s), (int)Math.Round(r.Right * s), (int)Math.Round(r.Bottom * s));

            public static Point Mid(Rectangle r, double s) => new Point((int)((r.X + r.Width / 2) * s), (int)((r.Y + r.Height / 2) * s));
        }

        private static string Boxes(IEnumerable<Rectangle> list) => string.Join(" > ", list.Select(r => r.X + "," + r.Y + " " + r.Width + "x" + r.Height));

        private static void TestRemotePartsPicture()
        {
            using (var remote = RemoteScene.Draw())
            {
                foreach (var (scale, quality) in new[] { (1.0, 100), (0.69, 70), (0.5, 60) })
                    using (var view = scale == 1.0 && quality == 100 ? (Bitmap)remote.Clone() : RemoteScene.Viewed(remote, scale, quality))
                    {
                        string how = scale == 1.0 ? "a remote view at full size" : $"a remote view scaled to {scale:0%} and compressed (JPEG {quality})";
                        var sw = Stopwatch.StartNew();
                        var parts = PictureParts.From(view);
                        long build = sw.ElapsedMilliseconds;
                        int slack = scale == 1.0 ? 2 : 4;
                        bool Has(List<Rectangle> chain, Rectangle want) => chain.Any(r => RegionSelector.Near(r, RemoteScene.Scale(want, scale), slack));

                        var onOk = parts.At(RemoteScene.Mid(RemoteScene.Ok, scale));
                        Check(onOk.Count >= 3 && RegionSelector.Near(onOk[0], RemoteScene.Scale(RemoteScene.Window, scale), slack) && Has(onOk, RemoteScene.Dialog)
                            && RegionSelector.Near(onOk[onOk.Count - 1], RemoteScene.Scale(RemoteScene.Ok, scale), slack),
                            how + ": on a button, the remote window, its dialog and the button are found, outermost first (" + Boxes(onOk) + ")");
                        for (int i = 1; i < onOk.Count; i++)
                            if (!Rectangle.Inflate(onOk[i - 1], 1, 1).Contains(onOk[i]))
                            { Fail(how + ": each part lies inside the one before (" + Boxes(onOk) + ")"); break; }
                        var onCancel = parts.At(RemoteScene.Mid(RemoteScene.Cancel, scale));
                        Check(onCancel.Count > 0 && RegionSelector.Near(onCancel[onCancel.Count - 1], RemoteScene.Scale(RemoteScene.Cancel, scale), slack),
                            how + ": the button beside it is its own part, not one box round both (" + Boxes(onCancel) + ")");
                        var inList = parts.At(new Point((int)((RemoteScene.ListBox.X + 300) * scale), (int)((RemoteScene.ListBox.Y + 100) * scale)));
                        Check(inList.Count > 0 && RegionSelector.Near(inList[inList.Count - 1], RemoteScene.Scale(RemoteScene.ListBox, scale), slack) && Has(inList, RemoteScene.Dialog),
                            how + ": inside a list box, among its lines of text, the list box is the innermost part (" + Boxes(inList) + ")");
                        var onCard = parts.At(RemoteScene.Mid(RemoteScene.Card, scale));
                        Check(onCard.Count > 0 && RegionSelector.Near(onCard[onCard.Count - 1], RemoteScene.Scale(RemoteScene.Card, scale), slack),
                            how + ": a card with a faint border in the window's side panel is found (" + Boxes(onCard) + ")");
                        // a title bar is one shade off the page with a faint divider: at half size and JPEG 60 that divider is
                        // within the noise, so only the larger views are held to finding it
                        var onTitle = parts.At(new Point((int)(700 * scale), (int)(78 * scale)));
                        if (scale >= 0.69) Check(onTitle.Count >= 2 && RegionSelector.Near(onTitle[0], RemoteScene.Scale(RemoteScene.Window, scale), slack) && Has(onTitle, RemoteScene.TitleBar),
                            how + ": on the title bar: the window, then its title bar (" + Boxes(onTitle) + ")");
                        var onWall = parts.At(new Point((int)(1400 * scale), (int)(400 * scale)));
                        Check(onWall.Count == 0, how + ": on the wallpaper (a gradient and a soft swirl) nothing is found (" + Boxes(onWall) + ")");
                        var onBar = parts.At(new Point((int)(300 * scale), (int)(876 * scale)));
                        Check(onBar.Count >= 1 && RegionSelector.Near(onBar[0], RemoteScene.Scale(RemoteScene.Taskbar, scale), slack),
                            how + ": the remote taskbar, which runs to the view's own edges, is found (" + Boxes(onBar) + ")");

                        // cost: built once per view when the pointer first enters it, then asked on every pointer move
                        var times = new List<double>();
                        for (int i = 0; i < 300; i++)
                        {
                            var p = new Point(5 + (i * 37) % (view.Width - 10), 5 + (i * 53) % (view.Height - 10));
                            sw.Restart();
                            parts.At(p);
                            times.Add(sw.Elapsed.TotalMilliseconds);
                        }
                        times.Sort();
                        double p95 = times[(int)(times.Count * 0.95)];
                        Check(build < 400 && p95 < 10, how + $": reading the edges takes {build} ms once; finding the parts under the pointer {times.Average():0.00} ms on average, {p95:0.00} ms at the 95th percentile");
                    }
            }
        }

        private static void TestRemotePartsDefault()
        {
            var screen = new SnapTarget { Bounds = new Rectangle(0, 0, 1920, 1080), IsScreen = true, Label = "Screen" };
            var viewer = new SnapTarget { Handle = new IntPtr(7), Bounds = new Rectangle(0, 0, 1920, 1040), IsTopLevel = true, Title = "MATCHC-DC02 - ScreenConnect" };
            var content = new SnapTarget { Handle = viewer.Handle, Bounds = new Rectangle(0, 40, 1920, 1000), Label = "Window content" };
            var window = new SnapTarget { Handle = viewer.Handle, Bounds = new Rectangle(100, 80, 1200, 800), Label = RegionSelector.PartLabel, IsFound = true };
            var button = new SnapTarget { Handle = viewer.Handle, Bounds = new Rectangle(700, 600, 90, 30), Label = RegionSelector.PartLabel, IsFound = true };
            var chain = new List<SnapTarget> { screen, viewer, content, window, button };
            Check(RegionSelector.DefaultIndex(chain, false) == 3, "in a remote view the remote window found in the picture is highlighted first, not the whole remote screen");
            Check(RegionSelector.DefaultIndex(chain, true) == 4, "with \"smallest part first\" the innermost part found is highlighted");
            var bar = new SnapTarget { Handle = viewer.Handle, Bounds = new Rectangle(0, 0, 1920, 40), Label = "Title bar" };
            var onBar = new List<SnapTarget> { screen, viewer, bar, new SnapTarget { Handle = viewer.Handle, Bounds = new Rectangle(900, 4, 32, 32), Label = RegionSelector.PartLabel, IsFound = true } };
            Check(RegionSelector.DefaultIndex(onBar, false) == 1, "on the viewer's own title bar the viewer window is still highlighted first");
        }

        private static void TestRemoteAppsList()
        {
            Check(RemoteKeyHook.IsRemoteApp("g2ax_session_expert", RemoteKeyHook.DefaultApps) && RemoteKeyHook.IsRemoteApp("LMIRTechConsole", RemoteKeyHook.DefaultApps)
                && RemoteKeyHook.IsRemoteApp("ScreenConnect.WindowsClient", RemoteKeyHook.DefaultApps) && RemoteKeyHook.IsRemoteApp("mstsc", RemoteKeyHook.DefaultApps),
                "GoToAssist and LogMeIn Rescue join Remote Desktop and ScreenConnect in the remote-access list");
            // settings saved by v0.1.102: AnyDesk taken out by the user; the new programs join once, AnyDesk stays out
            var old = new AppSettings { RemoteApps = RemoteKeyHook.DefaultsBefore0103.Where(a => a != "AnyDesk").ToList(), RemoteAppsKnown = null };
            old.AddNewRemoteApps();
            Check(old.RemoteApps.Contains("g2ax_session_expert") && old.RemoteApps.Contains("LMIRTechConsole") && !old.RemoteApps.Contains("AnyDesk"),
                "older settings get the new remote-access programs once, and a program the user took out stays out");
            old.RemoteApps.Remove("LMIRTechConsole");
            old.AddNewRemoteApps();
            Check(!old.RemoteApps.Contains("LMIRTechConsole"), "a new program the user takes out isn't added back next time");
        }

        /// <summary>The real picker over a window that counts as a remote view and shows the scaled, compressed remote desktop.</summary>
        private static void TestRemotePartsPicker()
        {
            const double scale = 0.6;   // fits the CI runner's 1024 x 768 screen
            using (var remote = RemoteScene.Draw())
            using (var view = RemoteScene.Viewed(remote, scale, 75))
            using (var form = new System.Windows.Forms.Form
            {
                FormBorderStyle = System.Windows.Forms.FormBorderStyle.None, StartPosition = System.Windows.Forms.FormStartPosition.Manual,
                ShowInTaskbar = false, TopMost = true, Text = "NoCap self-test remote view", BackgroundImage = view, BackgroundImageLayout = System.Windows.Forms.ImageLayout.None,
            })
            {
                var work = System.Windows.Forms.Screen.PrimaryScreen.WorkingArea;
                if (work.Width < view.Width + 40 || work.Height < view.Height + 40) { Skip("remote parts in the picker: the screen is too small for the test view"); return; }
                form.Bounds = new Rectangle(work.X + 20, work.Y + 20, view.Width, view.Height);
                try
                {
                    CloseScreenSnipping();
                    form.Show();
                    form.Activate();
                    Pump(); System.Threading.Thread.Sleep(300); Pump();
                    using (var frozen = ScreenCapture.CaptureVirtualScreen(out var vb))
                    using (var picker = new RegionSelector(frozen, vb, false) { IsRemoteWindowOverride = h => h == form.Handle })
                    {
                        picker.SmallestFirst = false;
                        picker.Show();
                        Pump();
                        Point At(Point inView) => new Point(form.Left + inView.X - vb.X, form.Top + inView.Y - vb.Y);
                        Rectangle OnScreen(Rectangle r) { var s = RemoteScene.Scale(r, scale); s.Offset(form.Left, form.Top); return s; }
                        var ok = RemoteScene.Mid(RemoteScene.Ok, scale);
                        // the probe may add the form's own UI Automation parts a moment later: move again until it settles
                        var sw = Stopwatch.StartNew();
                        do { picker.TestMove(At(new Point(ok.X + (int)(sw.ElapsedMilliseconds / 50 % 2), ok.Y))); Pump(); System.Threading.Thread.Sleep(50); }
                        while (sw.ElapsedMilliseconds < 1500);
                        Line("  info chain over the remote view's button: " + string.Join(" > ", picker.Chain.Select(c => (c.IsTopLevel ? "Window" : c.Label) + " " + c.Bounds)));
                        Check(picker.Chain.Count(c => c.IsFound) >= 3 && picker.Chain.All(c => !c.IsFound || c.Label == RegionSelector.PartLabel),
                            "inside a remote view the picker adds the parts found in its picture (" + picker.Chain.Count(c => c.IsFound) + ")");
                        Check(picker.Highlighted != null && picker.Highlighted.IsFound && RegionSelector.Near(picker.Highlighted.Bounds, OnScreen(RemoteScene.Window), 4),
                            "the remote window under the pointer is highlighted first (" + picker.Highlighted?.Bounds + ", drawn " + OnScreen(RemoteScene.Window) + ")");
                        for (int i = 0; i < 8 && !(picker.Highlighted != null && RegionSelector.Near(picker.Highlighted.Bounds, OnScreen(RemoteScene.Ok), 4)); i++) picker.TestWheel(-1);
                        Check(picker.Highlighted != null && RegionSelector.Near(picker.Highlighted.Bounds, OnScreen(RemoteScene.Ok), 4),
                            "turning the wheel walks in to the remote button (" + picker.Highlighted?.Bounds + ")");
                        picker.TestClick(At(ok), add: false);
                        Check(RegionSelector.Near(picker.SelectedRegion, OnScreen(RemoteScene.Ok), 4), "a click takes just the remote button (" + picker.SelectedRegion + ")");
                    }
                }
                finally { form.Close(); }
            }
        }
    }
}
