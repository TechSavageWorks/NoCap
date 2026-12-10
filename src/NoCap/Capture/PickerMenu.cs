using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Threading;

namespace NoCap.Capture
{
    /// <summary>What the picker's right-click menu can do.</summary>
    internal enum PickerMenuCommand
    {
        FullScreen, ThisWindow, Region, Scrolling, Fixed, LastRegion, Delay3, Delay5, Delay10, GrabText, Cancel,
        AlignLeft, AlignHorizontalCenters, AlignRight, AlignTop, AlignVerticalCenters, AlignBottom,
        SpaceAcross, SpaceDown, GapAcross, GapDown, UndoArrangement,
    }

    /// <summary>
    /// The capture overlay's right-click menu: a WPF context menu in the app's own colours (the Nc.* brushes, so light
    /// and dark both work), with each command's shortcut beside it. Commands that take something already on screen
    /// (full screen, this window, the last region) are finished by the picker from its frozen picture; the others close
    /// the picker and start that capture once this one has ended (<see cref="RunAfter"/>).
    /// </summary>
    internal static class PickerMenu
    {
        internal sealed class Options
        {
            public AppSettings Settings;
            public bool WindowUnderPointer;   // "Capture this window" has something to take
            public bool HasLastRegion;
            public bool GrabText;             // text recognition is available (Windows 10+ with an OCR language)
            public bool ArrangeFrames, CanSpaceAcross, CanSpaceDown, CanGapAcross, CanGapDown, CanUndoArrangement;
        }

        public const string FullScreenText = "Capture _full screen", ThisWindowText = "Capture this _window", RegionText = "Capture _region (continue selecting)",
            ScrollingText = "_Scrolling capture", FixedText = "Fi_xed size...", LastRegionText = "_Last region", DelayText = "_Delay",
            GrabTextText = "_Grab text", CancelText = "_Cancel capture";

        private static ResourceDictionary _styles;

        private static ResourceDictionary Styles
        {
            get
            {
                if (_styles != null) return _styles;
                const string shadow = "<Border.Effect><DropShadowEffect BlurRadius=\"10\" ShadowDepth=\"2\" Opacity=\"0.35\"/></Border.Effect>";
                string xaml =
"<ResourceDictionary xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\">" +
"<Style x:Key=\"Sep\" TargetType=\"Separator\"><Setter Property=\"OverridesDefaultStyle\" Value=\"True\"/><Setter Property=\"Template\"><Setter.Value>" +
"<ControlTemplate TargetType=\"Separator\"><Rectangle Height=\"1\" Margin=\"6,4\" Fill=\"{DynamicResource Nc.Line}\"/></ControlTemplate></Setter.Value></Setter></Style>" +
"<Style x:Key=\"Menu\" TargetType=\"ContextMenu\"><Setter Property=\"OverridesDefaultStyle\" Value=\"True\"/><Setter Property=\"HasDropShadow\" Value=\"False\"/>" +
"<Setter Property=\"Foreground\" Value=\"{DynamicResource Nc.Text}\"/><Setter Property=\"FontFamily\" Value=\"{DynamicResource UiFont}\"/><Setter Property=\"FontSize\" Value=\"13\"/>" +
"<Setter Property=\"Template\"><Setter.Value><ControlTemplate TargetType=\"ContextMenu\">" +
"<Border Background=\"{DynamicResource Nc.Panel}\" BorderBrush=\"{DynamicResource Nc.Line}\" BorderThickness=\"1\" CornerRadius=\"8\" Padding=\"4\" Margin=\"0,0,8,8\">" + shadow +
"<StackPanel IsItemsHost=\"True\" KeyboardNavigation.DirectionalNavigation=\"Cycle\" MinWidth=\"260\"/></Border></ControlTemplate></Setter.Value></Setter></Style>" +
"<Style x:Key=\"Item\" TargetType=\"MenuItem\"><Setter Property=\"OverridesDefaultStyle\" Value=\"True\"/><Setter Property=\"Foreground\" Value=\"{DynamicResource Nc.Text}\"/>" +
"<Setter Property=\"Template\"><Setter.Value><ControlTemplate TargetType=\"MenuItem\">" +
"<Border x:Name=\"Bd\" Background=\"Transparent\" CornerRadius=\"5\" Padding=\"10,5,8,5\" MinHeight=\"30\"><Grid>" +
"<Grid.ColumnDefinitions><ColumnDefinition Width=\"*\"/><ColumnDefinition Width=\"Auto\"/><ColumnDefinition Width=\"14\"/></Grid.ColumnDefinitions>" +
"<ContentPresenter ContentSource=\"Header\" RecognizesAccessKey=\"True\" VerticalAlignment=\"Center\"/>" +
"<TextBlock Grid.Column=\"1\" Text=\"{TemplateBinding InputGestureText}\" Margin=\"28,0,0,0\" VerticalAlignment=\"Center\" FontSize=\"12\" Foreground=\"{DynamicResource Nc.TextMuted}\"/>" +
"<Path x:Name=\"Arrow\" Grid.Column=\"2\" Data=\"M0,0 L4,4 L0,8\" Stroke=\"{DynamicResource Nc.TextMuted}\" StrokeThickness=\"1.4\" HorizontalAlignment=\"Right\" VerticalAlignment=\"Center\" Visibility=\"Collapsed\"/>" +
"<Popup x:Name=\"PART_Popup\" Placement=\"Right\" HorizontalOffset=\"6\" VerticalOffset=\"-6\" AllowsTransparency=\"True\" Focusable=\"False\" PopupAnimation=\"Fade\" " +
"IsOpen=\"{Binding IsSubmenuOpen, RelativeSource={RelativeSource TemplatedParent}}\">" +
"<Border Background=\"{DynamicResource Nc.Panel}\" BorderBrush=\"{DynamicResource Nc.Line}\" BorderThickness=\"1\" CornerRadius=\"8\" Padding=\"4\" Margin=\"0,0,8,8\">" + shadow +
"<StackPanel IsItemsHost=\"True\" KeyboardNavigation.DirectionalNavigation=\"Cycle\" MinWidth=\"120\"/></Border></Popup>" +
"</Grid></Border><ControlTemplate.Triggers>" +
"<Trigger Property=\"Role\" Value=\"SubmenuHeader\"><Setter TargetName=\"Arrow\" Property=\"Visibility\" Value=\"Visible\"/></Trigger>" +
"<Trigger Property=\"IsHighlighted\" Value=\"True\"><Setter TargetName=\"Bd\" Property=\"Background\" Value=\"{DynamicResource Nc.Raised}\"/></Trigger>" +
"<Trigger Property=\"IsKeyboardFocused\" Value=\"True\"><Setter TargetName=\"Bd\" Property=\"Background\" Value=\"{DynamicResource Nc.AccentSoft}\"/></Trigger>" +
"<Trigger Property=\"IsEnabled\" Value=\"False\"><Setter TargetName=\"Bd\" Property=\"Opacity\" Value=\"0.45\"/></Trigger>" +
"</ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter></Style>" +
"</ResourceDictionary>";
                _styles = (ResourceDictionary)XamlReader.Parse(xaml);
                return _styles;
            }
        }

        /// <summary>A shortcut as menus show it ("Ctrl+Shift+PrtScn"), or empty.</summary>
        internal static string Gesture(AppSettings s, CaptureAction a)
        {
            if (s == null) return "";
            return HotkeyGesture.TryParse(s.GetHotkey(a), out var g) && !g.IsEmpty ? g.ToString().Replace("PrintScreen", "PrtScn") : "";
        }

        /// <summary>The menu, ready to open. <paramref name="run"/> gets the chosen command.</summary>
        public static ContextMenu Build(Options o, Action<PickerMenuCommand> run)
        {
            var s = o.Settings;
            // StaysOpen: the picker closes it (outside click, Esc, a choice); WPF's own closing on lost capture or focus
            // fires at once when it's opened from a WinForms window that isn't WPF's, or while another app is in front
            var menu = new ContextMenu { Style = (Style)Styles["Menu"], StaysOpen = true };
            menu.PreviewKeyDown += (x, e) =>
            {
                if (e.Key != System.Windows.Input.Key.Escape) return;
                MenuItem open = null;
                foreach (var it in menu.Items) if (it is MenuItem mi && mi.IsSubmenuOpen) open = mi;
                if (open != null) { open.IsSubmenuOpen = false; open.Focus(); }
                else menu.IsOpen = false;
                e.Handled = true;
            };
            MenuItem Item(ItemsControl parent, string header, PickerMenuCommand cmd, string gesture = "", bool enabled = true)
            {
                var mi = new MenuItem { Header = header, InputGestureText = gesture ?? "", IsEnabled = enabled, Style = (Style)Styles["Item"], Tag = cmd };
                System.Windows.Automation.AutomationProperties.SetName(mi, header.Replace("_", ""));
                mi.Click += (x, e) => { e.Handled = true; run(cmd); };
                parent.Items.Add(mi);
                return mi;
            }
            void Sep() => menu.Items.Add(new Separator { Style = (Style)Styles["Sep"] });

            if (o.ArrangeFrames)
            {
                MenuItem Group(string header)
                {
                    var group = new MenuItem { Header = header, Style = (Style)Styles["Item"] };
                    System.Windows.Automation.AutomationProperties.SetName(group, header.Replace("_", ""));
                    menu.Items.Add(group);
                    return group;
                }
                var align = Group("_Align frames");
                Item(align, "Align _left", PickerMenuCommand.AlignLeft);
                Item(align, "_Horizontal centers", PickerMenuCommand.AlignHorizontalCenters);
                Item(align, "Align _right", PickerMenuCommand.AlignRight);
                Item(align, "Align _top", PickerMenuCommand.AlignTop);
                Item(align, "_Vertical centers", PickerMenuCommand.AlignVerticalCenters);
                Item(align, "Align _bottom", PickerMenuCommand.AlignBottom);

                var space = Group("S_pace frames");
                Item(space, "Even _horizontally", PickerMenuCommand.SpaceAcross, enabled: o.CanSpaceAcross);
                Item(space, "Even _vertically", PickerMenuCommand.SpaceDown, enabled: o.CanSpaceDown);
                Item(space, $"Horizontal, _{MultiSelectionArrange.StandardGap} px apart", PickerMenuCommand.GapAcross, enabled: o.CanGapAcross);
                Item(space, $"Vertical, {MultiSelectionArrange.StandardGap} p_x apart", PickerMenuCommand.GapDown, enabled: o.CanGapDown);
                if (o.CanUndoArrangement) Item(menu, "_Undo arrangement", PickerMenuCommand.UndoArrangement, "Ctrl+Z");
                Sep();
            }

            Item(menu, FullScreenText, PickerMenuCommand.FullScreen, Gesture(s, CaptureAction.FullScreen));
            Item(menu, ThisWindowText, PickerMenuCommand.ThisWindow, Gesture(s, CaptureAction.ActiveWindow), o.WindowUnderPointer);
            Item(menu, RegionText, PickerMenuCommand.Region, Gesture(s, CaptureAction.Region));
            Sep();
            Item(menu, ScrollingText, PickerMenuCommand.Scrolling, Gesture(s, CaptureAction.Scrolling));
            Item(menu, FixedText, PickerMenuCommand.Fixed, Gesture(s, CaptureAction.FixedRegion));
            Item(menu, LastRegionText, PickerMenuCommand.LastRegion, Gesture(s, CaptureAction.LastRegion), o.HasLastRegion);
            var delay = new MenuItem { Header = DelayText, Style = (Style)Styles["Item"], InputGestureText = Gesture(s, CaptureAction.DelayedRegion) };
            System.Windows.Automation.AutomationProperties.SetName(delay, "Delay");
            Item(delay, "_3 seconds", PickerMenuCommand.Delay3);
            Item(delay, "_5 seconds", PickerMenuCommand.Delay5);
            Item(delay, "_10 seconds", PickerMenuCommand.Delay10);
            menu.Items.Add(delay);
            if (o.GrabText)
            {
                Sep();
                Item(menu, GrabTextText, PickerMenuCommand.GrabText, Gesture(s, CaptureAction.GrabText));
            }
            Sep();
            Item(menu, CancelText, PickerMenuCommand.Cancel, "Esc");
            return menu;
        }

        /// <summary>
        /// Opens the menu at the pointer, above the picker. The picker stays the active window and keeps the keyboard,
        /// passing keys on through <see cref="HandleKey"/>; the menu has the mouse. Never activate the menu's own
        /// window or move WPF focus into it: either takes the mouse capture away from the open ContextMenu, which
        /// closes itself when it loses capture (CI trace on 0.1.11: SetForegroundWindow on the popup failed and the
        /// menu had already closed when the call returned, StaysOpen or not).
        /// </summary>
        public static void Open(ContextMenu menu)
        {
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
            Note("opening");
            menu.Opened += (s, e) => Note("opened");
            menu.Closed += (s, e) => Note("closed");
            menu.LostMouseCapture += (s, e) => Note("lost the mouse capture to " + (System.Windows.Input.Mouse.Captured?.GetType().Name ?? "nothing"));
            menu.IsOpen = true;
            Note("IsOpen after opening: " + menu.IsOpen + ", window " + WindowOf(menu));
        }

        /// <summary>True when the menu itself has the keyboard (then keys never reach the picker).</summary>
        internal static bool HasKeyboard(ContextMenu menu) => menu != null && menu.IsKeyboardFocusWithin;

        /// <summary>
        /// A key the picker got while its menu is open and the menu doesn't have the keyboard: Esc closes an open
        /// submenu or the menu, a letter runs the item with that access key (opening Delay's list), Enter runs the
        /// item under the pointer. Returns true when the key was used.
        /// </summary>
        internal static bool HandleKey(ContextMenu menu, System.Windows.Forms.Keys key)
        {
            if (menu == null || !menu.IsOpen) return false;
            MenuItem openSub = null;
            foreach (var it in menu.Items) if (it is MenuItem mi && mi.IsSubmenuOpen) openSub = mi;
            if (key == System.Windows.Forms.Keys.Escape)
            {
                if (openSub != null) openSub.IsSubmenuOpen = false;
                else menu.IsOpen = false;
                return true;
            }
            ItemsControl level = (ItemsControl)openSub ?? menu;
            if (key == System.Windows.Forms.Keys.Enter || key == System.Windows.Forms.Keys.Space)
            {
                var hot = Items(level).FirstOrDefault(i => i.IsMouseOver && i.IsEnabled);
                if (hot == null) return false;
                Invoke(hot);
                return true;
            }
            char c = KeyChar(key);
            if (c == '\0') return false;
            var match = Items(level).FirstOrDefault(i => i.IsEnabled && AccessKey(i.Header as string) == c);
            if (match == null) return false;
            Invoke(match);
            return true;
        }

        private static IEnumerable<MenuItem> Items(ItemsControl level)
        {
            foreach (var it in level.Items) if (it is MenuItem mi) yield return mi;
        }

        private static void Invoke(MenuItem mi)
        {
            if (mi.HasItems) { mi.IsSubmenuOpen = true; return; }
            mi.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, mi));
        }

        private static char KeyChar(System.Windows.Forms.Keys key)
        {
            var k = key & System.Windows.Forms.Keys.KeyCode;
            if (k >= System.Windows.Forms.Keys.A && k <= System.Windows.Forms.Keys.Z) return (char)('a' + (k - System.Windows.Forms.Keys.A));
            if (k >= System.Windows.Forms.Keys.D0 && k <= System.Windows.Forms.Keys.D9) return (char)('0' + (k - System.Windows.Forms.Keys.D0));
            if (k >= System.Windows.Forms.Keys.NumPad0 && k <= System.Windows.Forms.Keys.NumPad9) return (char)('0' + (k - System.Windows.Forms.Keys.NumPad0));
            return '\0';
        }

        /// <summary>The letter after the first single underscore of a header ("Capture _full screen" gives 'f').</summary>
        internal static char AccessKey(string header)
        {
            if (string.IsNullOrEmpty(header)) return '\0';
            for (int i = 0; i < header.Length - 1; i++)
            {
                if (header[i] != '_') continue;
                if (header[i + 1] == '_') { i++; continue; }
                return char.ToLowerInvariant(header[i + 1]);
            }
            return '\0';
        }

        /// <summary>What happened to the last menus (for the self-test log).</summary>
        internal static readonly List<string> Trace = new List<string>();
        private static readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();

        internal static void Note(string what)
        {
            lock (Trace)
            {
                if (Trace.Count > 60) Trace.RemoveAt(0);
                Trace.Add(Clock.ElapsedMilliseconds + " ms " + (what.Length > 1500 ? what.Substring(0, 1500) : what));
            }
        }

        /// <summary>The menu's own window (for the self-test's "is it on top" check), or zero.</summary>
        internal static IntPtr WindowOf(ContextMenu menu) =>
            menu != null && PresentationSource.FromVisual(menu) is HwndSource src ? src.Handle : IntPtr.Zero;

        /// <summary>The capture action and delay a command starts after the picker closes, or null when the picker handles it.</summary>
        internal static (CaptureAction action, int delay)? FollowUp(PickerMenuCommand cmd)
        {
            switch (cmd)
            {
                case PickerMenuCommand.Scrolling: return (CaptureAction.Scrolling, 0);
                case PickerMenuCommand.Fixed: return (CaptureAction.FixedRegion, 0);
                case PickerMenuCommand.Delay3: return (CaptureAction.Region, 3);
                case PickerMenuCommand.Delay5: return (CaptureAction.Region, 5);
                case PickerMenuCommand.Delay10: return (CaptureAction.Region, 10);
                case PickerMenuCommand.GrabText: return (CaptureAction.GrabText, 0);
                default: return null;
            }
        }

        /// <summary>For the self-test: what a follow-up would have started, instead of starting it.</summary>
        internal static Action<CaptureAction, int> TestFollowUp { get; set; }

        /// <summary>
        /// Starts another capture once the one that showed the picker has finished (the pipeline takes one capture at a
        /// time and would only bring the closing picker forward).
        /// </summary>
        public static void RunAfter(CaptureAction action, int delay)
        {
            if (TestFollowUp != null) { TestFollowUp(action, delay); return; }
            var app = System.Windows.Application.Current as NoCapApp;
            if (app == null) return;
            var timer = new DispatcherTimer(DispatcherPriority.Normal, app.Dispatcher) { Interval = TimeSpan.FromMilliseconds(100) };
            int ticks = 0;
            timer.Tick += (s, e) =>
            {
                if (app.IsCapturing && ++ticks < 50) return;   // up to 5 s for the first capture to wind up
                timer.Stop();
                Log.Info("Picker menu: starting " + action + (delay > 0 ? " in " + delay + " s" : ""));
                try { app.Capture(action, delay); }
                catch (Exception ex) { Log.Error("Picker menu command failed", ex); }
            };
            timer.Start();
        }
    }
}
