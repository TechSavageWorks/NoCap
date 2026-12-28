using System.Collections.Generic;
using System.Drawing;
using NoCap.Capture;

namespace NoCap
{
    // v0.1.8: a window and its content are separate targets, also in apps that draw their own title bar.
    internal static partial class SelfTest
    {
        private static void TestContentAreas()
        {
            var win = new Rectangle(100, 100, 1200, 800);
            ChildInfo C(string cls, Rectangle r, string title = "") => new ChildInfo { Class = cls, Title = title, Bounds = r };

            // Chrome / Edge / Electron: the page window
            var page = new Rectangle(100, 190, 1200, 710);
            Check(ContentAreas.Find("Chrome_WidgetWin_1", win, new List<ChildInfo> { C("Chrome_RenderWidgetHostHWND", page), C("Intermediate D3D Window", win) }) == page,
                "a browser's content is its page, below the tabs and address bar");
            Check(ContentAreas.Find("Chrome_WidgetWin_1", win, new List<ChildInfo> { C("Chrome_RenderWidgetHostHWND", win) }).IsEmpty,
                "an app whose page covers its title bar too gets no content guess (UI Automation decides)");
            Check(ContentAreas.Find("Chrome_WidgetWin_1", win, new List<ChildInfo> { C("Chrome_RenderWidgetHostHWND", new Rectangle(100, 190, 200, 100)) }).IsEmpty,
                "a small embedded page isn't the window's content");

            // store apps
            var uwp = ContentAreas.Find("ApplicationFrameWindow", win, new List<ChildInfo> { C("ApplicationFrameTitleBarWindow", new Rectangle(100, 100, 1200, 32)), C("Windows.UI.Core.CoreWindow", win) });
            Check(uwp == Rectangle.FromLTRB(100, 132, 1300, 900), "a store app's content starts under its title bar");

            // Office
            var office = ContentAreas.Find("OpusApp", win, new List<ChildInfo> { C("MsoCommandBarDock", new Rectangle(100, 130, 1200, 150), "MsoDockTop"), C("MsoCommandBarDock", new Rectangle(100, 880, 1200, 20), "MsoDockBottom"), C("_WwG", new Rectangle(150, 300, 1100, 560)) });
            Check(office == Rectangle.FromLTRB(100, 130, 1300, 900), "Office's content starts at the top of the ribbon");

            // File Explorer
            var tab = new Rectangle(100, 200, 1200, 700);
            Check(ContentAreas.Find("CabinetWClass", win, new List<ChildInfo> { C("ShellTabWindowClass", tab), C("DirectUIHWND", new Rectangle(300, 240, 1000, 660)) }) == tab,
                "Explorer's content is the folder pane and file list");

            // nothing known
            Check(ContentAreas.Find("SomeCustomApp", win, new List<ChildInfo> { C("Button", new Rectangle(120, 120, 60, 24)) }).IsEmpty, "an unknown app gets no content guess");

            // in the picker: inside the page the content is highlighted, over the tabs the whole window
            var screen = new SnapTarget { Bounds = new Rectangle(0, 0, 1920, 1080), IsScreen = true, Label = "Screen" };
            var top = new SnapTarget { Bounds = win, IsTopLevel = true, Title = "Browser" };
            var inPage = RegionSelector.CustomFramePart(top, page, new Point(600, 500));
            Check(inPage != null && inPage.Label == "Window content" && inPage.Bounds == page, "pointing into the page gives the window content");
            var chain = RegionSelector.BuildChain(new Point(600, 500), screen, top, null, null, inPage, false);
            Check(chain.Count == 3 && RegionSelector.DefaultIndex(chain, false) == 2, "the content is highlighted first inside the page");
            var onTabs = RegionSelector.CustomFramePart(top, page, new Point(600, 120));
            Check(onTabs != null && onTabs.Label.StartsWith("Title bar") && onTabs.Bounds == Rectangle.FromLTRB(100, 100, 1300, 190), "pointing at the tabs gives the title bar and toolbars");
            chain = RegionSelector.BuildChain(new Point(600, 120), screen, top, null, null, onTabs, false);
            Check(RegionSelector.DefaultIndex(chain, false) == 1, "the whole window is highlighted first over the tabs");
            Check(RegionSelector.CustomFramePart(top, Rectangle.Empty, new Point(600, 500)) == null, "no content known: no extra level");
        }
    }
}
