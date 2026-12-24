using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;

namespace NoCap
{
    /// <summary>Hotkey and tray actions. Numbers are grouped by feature area; never renumber (bindings are stored by name).</summary>
    public enum CaptureAction
    {
        Region = 0,
        LastRegion = 1,
        FullScreen = 2,
        ActiveWindow = 3,

        // capture modes
        FixedRegion = 10,
        DelayedRegion = 11,
        MultiRegion = 12,
        Scrolling = 13,
        OpenFile = 14,
        OpenClipboard = 15,
        ScrollingManual = 16,
        ScrollingAuto = 17,
        AllInOne = 18,      // pick an area, then choose picture, video or GIF (capture widget)

        // recording
        RecordVideo = 30,
        RecordGif = 31,

        // library and text
        GrabText = 40,
        OpenLibrary = 41,
    }

    [DataContract]
    public sealed class HotkeyBinding : IExtensibleDataObject
    {
        [DataMember(Order = 1)] public string Action { get; set; }
        [DataMember(Order = 2)] public string Gesture { get; set; }
        public ExtensionDataObject ExtensionData { get; set; }
    }

    [DataContract]
    public sealed class WindowPlacement : IExtensibleDataObject
    {
        [DataMember(Order = 1)] public string Name { get; set; }
        [DataMember(Order = 2)] public double Left { get; set; }
        [DataMember(Order = 3)] public double Top { get; set; }
        [DataMember(Order = 4)] public double Width { get; set; }
        [DataMember(Order = 5)] public double Height { get; set; }
        [DataMember(Order = 6)] public bool Maximized { get; set; }
        public ExtensionDataObject ExtensionData { get; set; }
    }

    /// <summary>
    /// User settings in %APPDATA%\NoCap\settings.json. Unknown fields written by a newer NoCap are kept
    /// (IExtensibleDataObject), so running an older version never wipes newer settings.
    /// </summary>
    [DataContract]
    public sealed class AppSettings : IExtensibleDataObject
    {
        public const int CurrentSchema = 1;

        [DataMember(Order = 1)] public int SchemaVersion { get; set; }
        [DataMember(Order = 2)] public string Theme { get; set; }
        [DataMember(Order = 3)] public string CaptureFolder { get; set; }
        [DataMember(Order = 4)] public bool MonthlySubfolders { get; set; }
        [DataMember(Order = 5)] public string ImageFormat { get; set; }
        [DataMember(Order = 6)] public bool AutoSave { get; set; }
        [DataMember(Order = 7)] public bool CopyToClipboard { get; set; }
        [DataMember(Order = 8)] public bool OpenEditor { get; set; }
        [DataMember(Order = 9)] public bool IncludeCursor { get; set; }
        [DataMember(Order = 10)] public string FullScreenScope { get; set; }
        [DataMember(Order = 11)] public List<HotkeyBinding> Hotkeys { get; set; }
        [DataMember(Order = 12)] public bool StartWithWindows { get; set; }
        [DataMember(Order = 13)] public bool AutoCheckUpdates { get; set; }
        [DataMember(Order = 14)] public string PostponedVersion { get; set; }
        [DataMember(Order = 15)] public int[] LastRegion { get; set; }
        [DataMember(Order = 16)] public List<WindowPlacement> Windows { get; set; }
        [DataMember(Order = 17)] public string EditorColor { get; set; }
        [DataMember(Order = 18)] public double EditorStroke { get; set; }
        [DataMember(Order = 19)] public int JpegQuality { get; set; }
        [DataMember(Order = 20)] public bool PlayCaptureSound { get; set; }
        [DataMember(Order = 21)] public bool ShowMagnifier { get; set; }
        [DataMember(Order = 22)] public string AppIcon { get; set; }       // "A", "B" or "C": the tray and window icon (the EXE keeps A)

        // ---- capture modes (100-149) ----
        [DataMember(Order = 100)] public int FixedRegionWidth { get; set; }
        [DataMember(Order = 101)] public int FixedRegionHeight { get; set; }
        [DataMember(Order = 102)] public int CaptureDelaySeconds { get; set; }
        [DataMember(Order = 103)] public bool MultiRegionTransparent { get; set; }
        [DataMember(Order = 104)] public int ScrollMaxLength { get; set; }
        [DataMember(Order = 105)] public int ScrollStepDelayMs { get; set; }
        [DataMember(Order = 106)] public bool ScrollHorizontal { get; set; }
        [DataMember(Order = 107)] public List<NoCap.Capture.CapturePreset> CapturePresets { get; set; }
        [DataMember(Order = 108)] public bool HoldEnabled { get; set; }     // hold the region shortcut for another capture
        [DataMember(Order = 109)] public string HoldAction { get; set; }    // a CaptureAction name; Scrolling by default
        [DataMember(Order = 110)] public int HoldMs { get; set; }
        [DataMember(Order = 111)] public bool HotkeyFixOffered { get; set; } // the "shortcut isn't working" notice was shown once
        [DataMember(Order = 112)] public bool RemoteShortcutsFirst { get; set; }   // NoCap's shortcuts win over remote-access windows
        [DataMember(Order = 113)] public List<string> RemoteApps { get; set; }      // process names counted as remote-access windows
        [DataMember(Order = 355)] public bool AdminShortcuts { get; set; }        // shortcuts also over programs that run as administrator (Capture/AdminKeys.cs)
        [DataMember(Order = 356)] public bool AdminShortcutsOffered { get; set; } // the notice about them was shown once
        [DataMember(Order = 114)] public string FileNamePattern { get; set; }       // capture file names, see ImageFiles.NameFromPattern
        [DataMember(Order = 115)] public string ScrollDirection { get; set; }       // "Up", "Down", "Right" or "Both"; null = from ScrollHorizontal
        [DataMember(Order = 116)] public bool DimOutsideCaptureArea { get; set; }   // scrolling, video and GIF: dim the rest of the screen
        [DataMember(Order = 117)] public bool PickSmallestPart { get; set; }        // picker: highlight the control under the pointer instead of the window's content
        [DataMember(Order = 118)] public bool HoldTipShown { get; set; }            // "holding PrtScn can't work on this keyboard" was shown once
        [DataMember(Order = 119)] public bool ShowScrollPreview { get; set; }       // scrolling capture: live preview beside the area
        [DataMember(Order = 120)] public string ScrollMode { get; set; }            // "Mouse" (you scroll, the default) or "Auto"; see ScrollsItself
        // capture bar (Capture/CaptureBar.cs): the small bar at the edge of the screen
        [DataMember(Order = 121)] public bool CaptureBar { get; set; }              // shown (the default) or not
        [DataMember(Order = 122)] public string CaptureBarEdge { get; set; }        // "Top", "Bottom", "Left" or "Right"
        [DataMember(Order = 123)] public double CaptureBarPosition { get; set; }    // 0..1 along that edge (centre of the bar)
        [DataMember(Order = 124)] public string CaptureBarScreen { get; set; }      // the screen's device name; empty = the main screen
        [DataMember(Order = 125)] public bool CaptureBarKeepOpen { get; set; }      // stays open instead of folding into a tab
        [DataMember(Order = 126)] public int CaptureBarDelay { get; set; }          // seconds before a capture from the bar (0, 3, 5 or 10)
        [DataMember(Order = 127)] public bool ScrollArrows { get; set; }            // scrolling capture starts with direction arrows (click: NoCap scrolls; wheel: you do)
        // the capture selector's look (Capture/PickerLook.cs, Settings > Capture look)
        [DataMember(Order = 128)] public NoCap.Capture.PickerLook PickerLook { get; set; }          // null: the usual NoCap blue look
        [DataMember(Order = 129)] public List<NoCap.Capture.PickerTheme> PickerThemes { get; set; } // looks the user saved by name
        // capture widget (Capture/CaptureWidgetWindow.cs): the small capture window
        [DataMember(Order = 141)] public string CaptureWidgetMode { get; set; }     // "Picture", "Video" or "AllInOne"
        [DataMember(Order = 142)] public string CaptureWidgetSelection { get; set; } // a CaptureAction name for pictures
        [DataMember(Order = 143)] public string CaptureWidgetEffect { get; set; }   // a picture template's name; empty = none
        [DataMember(Order = 144)] public string CaptureWidgetShare { get; set; }    // a Send to destination's label; empty = none
        [DataMember(Order = 145)] public bool CaptureWidgetDelayOn { get; set; }
        [DataMember(Order = 146)] public int CaptureWidgetDelay { get; set; }       // seconds
        [DataMember(Order = 147)] public string CaptureWidgetVideoArea { get; set; } // "Region" or "FullScreen"
        [DataMember(Order = 148)] public string CaptureWidgetVideoFormat { get; set; } // "Video" (MP4) or "Gif"
        // ---- end capture modes ----
        // editor (150-199)
        [DataMember(Order = 150)] public bool EditorOpenInTabs { get; set; }
        [DataMember(Order = 151)] public List<NoCap.Editor.QuickStyle> EditorStyles { get; set; }
        [DataMember(Order = 152)] public List<string> EditorRecentColors { get; set; }
        [DataMember(Order = 153)] public bool EditorShowRecent { get; set; }
        [DataMember(Order = 154)] public string EditorFont { get; set; }
        [DataMember(Order = 155)] public string EditorFill { get; set; }
        [DataMember(Order = 156)] public bool EditorShadow { get; set; }
        [DataMember(Order = 157)] public string EditorRedactStyle { get; set; }
        [DataMember(Order = 158)] public double EditorFontSize { get; set; }
        [DataMember(Order = 159)] public List<NoCap.Editor.ToolPreset> EditorPresets { get; set; }      // only tools whose list the user changed
        [DataMember(Order = 160)] public List<NoCap.Editor.ToolPreset> EditorToolStyles { get; set; }   // each tool's current look
        // dashed editor-only border round blur, pixelate, spotlight and highlight; off by default. Stored under a new name
        // so copies that saved the old always-on default ("EditorEffectOutlines", now kept as an unknown field) start off too.
        [DataMember(Order = 161, Name = "EditorEffectBorders")] public bool EditorEffectOutlines { get; set; }
        [DataMember(Order = 162)] public bool EditorAutoCopy { get; set; }      // copy the finished image after every change
        [DataMember(Order = 163)] public double EditorPanelWidth { get; set; }  // the tool settings sidebar
        [DataMember(Order = 164)] public double EditorRecentHeight { get; set; } // the recent captures strip
        [DataMember(Order = 165)] public string EditorSeamStyle { get; set; }   // cut out: Straight, Torn or Wave
        [DataMember(Order = 166)] public int EditorSeamDepth { get; set; }
        [DataMember(Order = 167)] public int EditorSeamSize { get; set; }
        [DataMember(Order = 168)] public bool EditorSeamLine { get; set; }      // off: the two parts just meet
        [DataMember(Order = 169)] public string EditorSeamLineColour { get; set; }
        [DataMember(Order = 170)] public int EditorSeamLineWidth { get; set; }
        [DataMember(Order = 171)] public List<string> EditorSavedColours { get; set; } // the colour picker's saved swatches
        [DataMember(Order = 172)] public List<string> EditorToolbarLeft { get; set; }  // customised toolbar, left side (null: built-in layout)
        [DataMember(Order = 173)] public List<string> EditorToolbarRight { get; set; } // customised toolbar, right side
        [DataMember(Order = 179)] public List<string> EditorToolbarKnown { get; set; } // every toolbar button there was when the layout was customised (later ones get added)
        [DataMember(Order = 188)] public List<string> EditorToolbarPinned { get; set; } // buttons the user pinned: never taken off, never moved to More (Save always is)
        [DataMember(Order = 174)] public string EditorAreaShape { get; set; }   // select area: Rectangle, Ellipse or Freeform
        [DataMember(Order = 175)] public string EditorAreaGap { get; set; }     // select area: "Matching" (colour around it) or "Clear"
        [DataMember(Order = 176)] public NoCap.Editor.EffectSettings EditorEffects { get; set; } // last Border, Drop shadow and Torn edges choices (null: defaults)
        [DataMember(Order = 180)] public List<NoCap.Editor.PictureTemplate> EditorPictureTemplates { get; set; } // the user's own picture templates (shipped ones aren't stored)
        [DataMember(Order = 181)] public List<NoCap.Editor.StyleSet> EditorStyleSets { get; set; }             // the user's own tool style sets
        [DataMember(Order = 182)] public NoCap.Editor.ToolPreset EditorStampLook { get; set; }                  // the stamp tool's border (null: none)
        [DataMember(Order = 197)] public bool EditorSelectNewItems { get; set; } // select each item right after it is drawn (on by default)
        // ---- output (200-249) ----
        /// <summary>PDF page: "image" (the capture's size at 96 dpi), "a4" or "letter" (fitted and centred).</summary>
        [DataMember(Order = 200)] public string PdfPageSize { get; set; }
        /// <summary>Send to > Open with programs. Null until first seeded with editors found on this PC.</summary>
        [DataMember(Order = 201)] public List<OpenWithProgram> OpenWithPrograms { get; set; }
        /// <summary>Word and PowerPoint add to the open document or presentation instead of a new one.</summary>
        [DataMember(Order = 202)] public bool OfficeUseActiveDocument { get; set; }
        [DataMember(Order = 203)] public bool AfterCapturePrint { get; set; }
        /// <summary>Name of an Open with program to run on every capture, or empty.</summary>
        [DataMember(Order = 204)] public string AfterCaptureOpenWith { get; set; }
        // ---- library and text recognition (250-299) ----
        [DataMember(Order = 354)] public bool GrabTextMatchFont { get; set; }
        [DataMember(Order = 250)] public bool GrabTextKeepLineBreaks { get; set; }
        [DataMember(Order = 251)] public bool LibraryReadText { get; set; }
        [DataMember(Order = 252)] public int LibraryTileSize { get; set; }
        [DataMember(Order = 253)] public string LibrarySort { get; set; }
        [DataMember(Order = 254)] public string OcrLanguage { get; set; }
        [DataMember(Order = 255)] public string LibraryGroup { get; set; }
        // ---- end library ----
        // ---- recording (300-349); read through Recording.RecordingSettings, which clamps them ----
        [DataMember(Order = 300)] public int RecordFps { get; set; }
        [DataMember(Order = 301)] public string RecordQuality { get; set; }
        [DataMember(Order = 302)] public bool RecordMicrophone { get; set; }
        [DataMember(Order = 303)] public bool RecordSystemAudio { get; set; }
        [DataMember(Order = 304)] public bool RecordShowCursor { get; set; }
        [DataMember(Order = 305)] public bool RecordCountdown { get; set; }
        [DataMember(Order = 306)] public int GifFps { get; set; }
        [DataMember(Order = 307)] public int GifMaxWidth { get; set; }
        [DataMember(Order = 308)] public int GifMaxSeconds { get; set; }
        [DataMember(Order = 309)] public bool GifDither { get; set; }
        [DataMember(Order = 310)] public int GifColors { get; set; }
        [DataMember(Order = 311)] public bool GifLoop { get; set; }
        [DataMember(Order = 312)] public bool ReviewLoopPlayback { get; set; }
        // ---- guides (350-399): process and tutorial documents (Guides/) ----
        [DataMember(Order = 350)] public bool GuideMarkPointer { get; set; }       // new steps get a click marker where the pointer was
        [DataMember(Order = 351)] public string GuideExportVariant { get; set; }   // "Engineering" or "Client"
        [DataMember(Order = 352)] public string GuideExportFolder { get; set; }    // last export folder, or empty for Documents
        [DataMember(Order = 353)] public List<string> RemoteAppsKnown { get; set; } // the default remote apps this copy has offered: newer defaults join RemoteApps once
        // ---- end guides ----

        public ExtensionDataObject ExtensionData { get; set; }

        public AppSettings() => SetDefaults();

        // DataContract deserialization skips constructors and initializers, so defaults are set here too.
        [OnDeserializing]
        private void OnDeserializing(StreamingContext context) => SetDefaults();

        private void SetDefaults()
        {
            SchemaVersion = CurrentSchema;
            Theme = "Dark";
            AppIcon = "A";
            MonthlySubfolders = true;
            ImageFormat = "png";
            AutoSave = true;
            CopyToClipboard = true;
            OpenEditor = true;
            FullScreenScope = "CurrentMonitor";
            AutoCheckUpdates = true;
            EditorColor = "#E53935";
            EditorStroke = 4;
            JpegQuality = 90;
            ShowMagnifier = true;
            // capture modes
            FixedRegionWidth = 1280;
            FixedRegionHeight = 720;
            CaptureDelaySeconds = 3;
            MultiRegionTransparent = true;
            ScrollMaxLength = 20000;
            ScrollStepDelayMs = 250;
            CapturePresets = NoCap.Capture.CapturePresets.Samples();
            HoldEnabled = true;
            HoldAction = nameof(CaptureAction.Scrolling);
            GuideMarkPointer = true; // guides
            GuideExportVariant = "Engineering";
            HoldMs = 450;
            CaptureBar = true;
            CaptureBarEdge = "Top";
            CaptureBarPosition = 0.5;
            CaptureWidgetMode = "Picture";
            CaptureWidgetSelection = nameof(CaptureAction.Region);
            CaptureWidgetDelay = 3;
            CaptureWidgetVideoArea = "Region";
            CaptureWidgetVideoFormat = "Video";
            // editor
            EditorOpenInTabs = true;
            EditorShowRecent = true;
            EditorFont = "Segoe UI";
            EditorFill = "";
            EditorRedactStyle = "Pixelate";
            EditorEffectOutlines = false;
            EditorAutoCopy = true;
            EditorSelectNewItems = true;
            RemoteShortcutsFirst = true;
            FileNamePattern = ImageFiles.DefaultNamePattern;
            DimOutsideCaptureArea = true;
            ShowScrollPreview = true;
            ScrollMode = "Mouse";
            ScrollArrows = true;
            RemoteApps = new List<string>(NoCap.Capture.RemoteKeyHook.DefaultApps);
            RemoteAppsKnown = new List<string>(NoCap.Capture.RemoteKeyHook.DefaultApps);
            EditorPanelWidth = 236;
            EditorRecentHeight = 70;
            EditorSeamStyle = "Straight";
            EditorSeamDepth = 7;
            EditorSeamSize = 36;
            EditorSeamLine = false;
            EditorSeamLineColour = "#73000000";
            EditorSeamLineWidth = 1;
            EditorAreaShape = "Rectangle";
            EditorAreaGap = "Matching";
            PdfPageSize = "image"; // output
            // library and text recognition
            GrabTextKeepLineBreaks = true;
            LibraryReadText = true;
            LibraryTileSize = 180;
            LibrarySort = "Newest";
            LibraryGroup = "None";
            OcrLanguage = "";
            // recording (300-349)
            RecordFps = Environment.OSVersion.Version < new Version(6, 2) ? 15 : 30; // Windows 7: lighter default
            RecordQuality = "Medium";
            RecordSystemAudio = true;
            RecordShowCursor = true;
            RecordCountdown = true;
            GifFps = 10;
            GifMaxWidth = 800;
            GifMaxSeconds = 30;
            GifDither = true;
            GifColors = 256;
            GifLoop = true;
            ReviewLoopPlayback = true;
        }

        /// <summary>What holding the region shortcut does, or null when holding does nothing.</summary>
        public CaptureAction? HoldTarget =>
            HoldEnabled && Enum.TryParse(HoldAction, out CaptureAction a) && a != CaptureAction.Region && HoldChoices.Contains(a) ? a : (CaptureAction?)null;

        /// <summary>The captures holding the region shortcut can start.</summary>
        public static readonly CaptureAction[] HoldChoices =
        {
            CaptureAction.Scrolling, CaptureAction.ScrollingManual, CaptureAction.ScrollingAuto, CaptureAction.FullScreen, CaptureAction.ActiveWindow, CaptureAction.LastRegion, CaptureAction.DelayedRegion,
            CaptureAction.MultiRegion, CaptureAction.FixedRegion, CaptureAction.RecordVideo, CaptureAction.RecordGif, CaptureAction.GrabText,
        };

        /// <summary>
        /// True when "Scrolling capture" scrolls the window by itself; false (the default, and for any value but "Auto")
        /// when you scroll with the mouse wheel and NoCap joins the pieces as you go.
        /// </summary>
        public bool ScrollsItself => string.Equals(ScrollMode, "Auto", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Whether a scrolling capture starts with direction arrows: "Scrolling capture" and "NoCap scrolls" do while
        /// the setting is on; "scroll it yourself" never does.
        /// </summary>
        public bool OffersScrollArrows(CaptureAction a) => ScrollArrows && (a == CaptureAction.Scrolling || a == CaptureAction.ScrollingAuto);

        /// <summary>Whether a scrolling capture action is the manual (mouse wheel) kind: the two explicit actions, or the setting.</summary>
        public bool IsManualScroll(CaptureAction a) =>
            a == CaptureAction.ScrollingManual || (a == CaptureAction.Scrolling && !ScrollsItself);

        /// <summary>Which way a scrolling capture scrolls: Down, Right, or Both (down each column, then across).</summary>
        public string EffectiveScrollDirection =>
            ScrollDirection == "Up" || ScrollDirection == "Right" || ScrollDirection == "Both" || ScrollDirection == "Down" ? ScrollDirection : (ScrollHorizontal ? "Right" : "Down");

        public static readonly IReadOnlyDictionary<CaptureAction, string> DefaultHotkeys = new Dictionary<CaptureAction, string>
        {
            [CaptureAction.Region] = "PrintScreen",
            [CaptureAction.LastRegion] = "Shift+PrintScreen",
            [CaptureAction.FullScreen] = "Ctrl+PrintScreen",
            [CaptureAction.ActiveWindow] = "Alt+PrintScreen",
            // capture modes
            [CaptureAction.DelayedRegion] = "Ctrl+Shift+PrintScreen",
            [CaptureAction.Scrolling] = "Ctrl+Alt+PrintScreen",
            [CaptureAction.ScrollingManual] = "",
            [CaptureAction.ScrollingAuto] = "",
            [CaptureAction.GrabText] = "",      // library area: no default, pick one in Settings > Hotkeys
            [CaptureAction.OpenLibrary] = "",
            // recording: no default keys, the user picks them
            [CaptureAction.RecordVideo] = "",
            [CaptureAction.RecordGif] = "",
        };

        public string EffectiveCaptureFolder => string.IsNullOrWhiteSpace(CaptureFolder) ? AppPaths.DefaultCaptureFolder : CaptureFolder;

        public string GetHotkey(CaptureAction action)
        {
            var b = Hotkeys?.FirstOrDefault(h => string.Equals(h.Action, action.ToString(), StringComparison.OrdinalIgnoreCase));
            if (b != null) return b.Gesture ?? "";
            return DefaultHotkeys.TryGetValue(action, out var g) ? g : "";
        }

        public void SetHotkey(CaptureAction action, string gesture)
        {
            Hotkeys = Hotkeys ?? new List<HotkeyBinding>();
            var b = Hotkeys.FirstOrDefault(h => string.Equals(h.Action, action.ToString(), StringComparison.OrdinalIgnoreCase));
            if (b == null) Hotkeys.Add(b = new HotkeyBinding { Action = action.ToString() });
            b.Gesture = gesture ?? "";
        }

        public WindowPlacement GetWindow(string name) => Windows?.FirstOrDefault(w => w.Name == name);

        public void SetWindow(WindowPlacement placement)
        {
            Windows = Windows ?? new List<WindowPlacement>();
            Windows.RemoveAll(w => w.Name == placement.Name);
            Windows.Add(placement);
        }

        [OnDeserialized]
        private void OnDeserialized(StreamingContext context)
        {
            if (string.IsNullOrWhiteSpace(Theme)) Theme = "Dark";
            AppIcon = NoCap.Ui.AppIcons.Normalize(AppIcon);
            if (string.IsNullOrWhiteSpace(ImageFormat)) ImageFormat = "png";
            if (string.IsNullOrWhiteSpace(FullScreenScope)) FullScreenScope = "CurrentMonitor";
            if (EditorStroke <= 0) EditorStroke = 4;
            if (JpegQuality < 10 || JpegQuality > 100) JpegQuality = 90;
            if (string.IsNullOrWhiteSpace(EditorColor)) EditorColor = "#E53935";
            AddNewRemoteApps();
        }

        /// <summary>
        /// Remote-access programs added to the defaults since these settings were saved join the list once (GoToAssist and
        /// LogMeIn Rescue in v0.1.103); one the user took out afterwards stays out.
        /// </summary>
        internal void AddNewRemoteApps()
        {
            if (RemoteApps == null) return;   // never set: the defaults apply anyway
            var known = RemoteAppsKnown ?? new List<string>(NoCap.Capture.RemoteKeyHook.DefaultsBefore0103);
            foreach (var app in NoCap.Capture.RemoteKeyHook.DefaultApps)
                if (!known.Contains(app, StringComparer.OrdinalIgnoreCase) && !RemoteApps.Contains(app, StringComparer.OrdinalIgnoreCase)) RemoteApps.Add(app);
            RemoteAppsKnown = new List<string>(NoCap.Capture.RemoteKeyHook.DefaultApps);
        }

        // ---- persistence ----
        private static readonly DataContractJsonSerializerSettings SerializerSettings = new DataContractJsonSerializerSettings { UseSimpleDictionaryFormat = true };

        public static AppSettings Load()
        {
            try
            {
                if (File.Exists(AppPaths.SettingsFile))
                {
                    using (var stream = File.OpenRead(AppPaths.SettingsFile))
                    {
                        var s = (AppSettings)new DataContractJsonSerializer(typeof(AppSettings), SerializerSettings).ReadObject(stream);
                        if (s != null) return s;
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Error("Settings could not be read; keeping a copy and starting from defaults", ex);
                try { File.Copy(AppPaths.SettingsFile, AppPaths.SettingsFile + ".unreadable", true); } catch { }
            }
            return new AppSettings();
        }

        public void Save()
        {
            Directory.CreateDirectory(AppPaths.SettingsDirectory);
            if (SchemaVersion < CurrentSchema) SchemaVersion = CurrentSchema;
            string temp = AppPaths.SettingsFile + ".tmp";
            using (var stream = new MemoryStream())
            {
                using (var writer = JsonReaderWriterFactory.CreateJsonWriter(stream, Encoding.UTF8, false, true, "  "))
                {
                    new DataContractJsonSerializer(typeof(AppSettings), SerializerSettings).WriteObject(writer, this);
                }
                File.WriteAllBytes(temp, stream.ToArray());
            }
            if (File.Exists(AppPaths.SettingsFile)) File.Replace(temp, AppPaths.SettingsFile, null);
            else File.Move(temp, AppPaths.SettingsFile);
        }

        /// <summary>Reads settings from JSON text (tests: a file from an older version).</summary>
        internal static AppSettings FromJson(string json)
        {
            using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(json)))
                return (AppSettings)new DataContractJsonSerializer(typeof(AppSettings), SerializerSettings).ReadObject(stream);
        }

        public AppSettings Clone()
        {
            using (var stream = new MemoryStream())
            {
                var ser = new DataContractJsonSerializer(typeof(AppSettings), SerializerSettings);
                ser.WriteObject(stream, this);
                stream.Position = 0;
                return (AppSettings)ser.ReadObject(stream);
            }
        }
    }
}
