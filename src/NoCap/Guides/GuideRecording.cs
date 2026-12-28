using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;

namespace NoCap.Guides
{
    /// <summary>What the guide recorder saw happen.</summary>
    internal enum RecordedKind { Click, RightClick, MiddleClick, Drag, Type, Keys, Scroll, AppOpened, AppClosed, Switched }

    /// <summary>
    /// One thing the person did while a guide was being recorded (see <see cref="GuideRecorder"/>): a click, a burst
    /// of typing, a shortcut, an app that opened or closed. Kept in memory only while recording; typed text is never
    /// logged, and text typed into a password box is never kept at all (<see cref="Secret"/>).
    /// </summary>
    internal sealed class RecordedAction
    {
        public RecordedKind Kind;
        public DateTime At;
        /// <summary>Screen point (physical pixels) of a click, the start of a drag, or the scroll.</summary>
        public Point Point;
        /// <summary>Where a drag ended.</summary>
        public Point? End;
        /// <summary>App name as people know it ("Notepad"), from the program's file description.</summary>
        public string App = "";
        public string Process = "";
        public int ProcessId;
        /// <summary>Title of the app window the action happened in.</summary>
        public string Window = "";
        /// <summary>Name of the control (from UI Automation), or empty.</summary>
        public string Element = "";
        /// <summary>Kind of control in words: "button", "menu item", "box", "tab", "link"... or empty.</summary>
        public string ElementType = "";
        /// <summary>Typed text (Type) or the key combination (Keys, "Ctrl+S").</summary>
        public string Text = "";
        /// <summary>Typed into a password box: <see cref="Text"/> stays empty and the guide says "type your password".</summary>
        public bool Secret;
        /// <summary>Scroll notches (negative = down) or clicks in a row (2 = double-click).</summary>
        public int Count = 1;
        /// <summary>The picture for this step (a PNG in the recording's folder), or null.</summary>
        public string Image;
        /// <summary>Screen rectangle the picture shows.</summary>
        public Rectangle ImageBounds;
        /// <summary>Typing: the key that ended it (Enter, Tab), shown as "then press Enter".</summary>
        public string EndKey = "";

        public override string ToString() => Kind + " " + (Secret ? "(secret)" : Text) + " " + Element + " in " + App; // self-test messages only, never logged
    }

    /// <summary>A step the recorder made: the guide step and the screen picture it uses, with marker points in screen pixels.</summary>
    internal sealed class RecordedStep
    {
        public GuideStep Step;
        public string Image;
        public Rectangle ImageBounds;
        public List<Point> Marks = new List<Point>();
    }

    /// <summary>
    /// Turns what the recorder saw into guide steps written the way a person would: "Click the Save button",
    /// "Type "report.docx" in the File name box", "Press Ctrl+S", "Open Notepad". Pure: no windows, no files.
    /// </summary>
    internal static class GuideStepWriter
    {
        /// <summary>Longest typed text shown in a step's title; the whole text goes in its copyable command block.</summary>
        public const int TitleTextMax = 40;

        public static List<RecordedStep> Build(IList<RecordedAction> actions, int doubleClickMs = 500, int doubleClickPx = 4)
        {
            var merged = Merge(actions ?? new List<RecordedAction>(), doubleClickMs, doubleClickPx);
            var steps = new List<RecordedStep>();
            foreach (var a in merged)
            {
                var s = Write(a);
                if (s != null) steps.Add(s);
            }
            return steps;
        }

        /// <summary>Joins double-clicks, Alt+Tab with the switch it caused, clicks with the app they closed, scrolls in a row.</summary>
        internal static List<RecordedAction> Merge(IList<RecordedAction> input, int doubleClickMs, int doubleClickPx)
        {
            var list = new List<RecordedAction>();
            foreach (var a in input.Where(x => x != null).OrderBy(x => x.At))
            {
                var last = list.LastOrDefault();
                if (last != null)
                {
                    if (a.Kind == RecordedKind.Click && last.Kind == RecordedKind.Click && last.Count < 3
                        && (a.At - last.At).TotalMilliseconds <= doubleClickMs * last.Count
                        && Math.Abs(a.Point.X - last.Point.X) <= doubleClickPx && Math.Abs(a.Point.Y - last.Point.Y) <= doubleClickPx)
                    { last.Count++; continue; }
                    if (a.Kind == RecordedKind.Scroll && last.Kind == RecordedKind.Scroll && Same(a.Window, last.Window) && Math.Sign(a.Count) == Math.Sign(last.Count) && (a.At - last.At).TotalSeconds < 3)
                    { last.Count += a.Count; continue; }
                    if (a.Kind == RecordedKind.Switched && last.Kind == RecordedKind.Keys && last.Text.StartsWith("Alt+", StringComparison.Ordinal) && (a.At - last.At).TotalSeconds < 4)
                    { list[list.Count - 1] = a; a.EndKey = last.Text; continue; }
                    if (a.Kind == RecordedKind.Switched && Same(a.App, last.App) && last.ProcessId == a.ProcessId) continue; // nothing changed for the reader
                    if (a.Kind == RecordedKind.AppClosed && (last.Kind == RecordedKind.Click || last.Kind == RecordedKind.Keys) && last.ProcessId == a.ProcessId && (a.At - last.At).TotalSeconds < 5)
                    { last.EndKey = "closes"; continue; }
                }
                list.Add(a);
            }
            return list;
        }

        private static bool Same(string a, string b) => string.Equals(a ?? "", b ?? "", StringComparison.OrdinalIgnoreCase);

        private static RecordedStep Write(RecordedAction a)
        {
            var step = new GuideStep { Source = SourceOf(a), CommandEngineerOnly = false };
            var r = new RecordedStep { Step = step, Image = a.Image, ImageBounds = a.ImageBounds };
            // A bare number or symbol from some inner part ("0") reads worse than "the marked spot"; a named button keeps it.
            if (a.ElementType == "" && !(a.Element ?? "").Any(char.IsLetter)) a.Element = "";
            string where = In(a);
            string thing = Thing(a);
            switch (a.Kind)
            {
                case RecordedKind.Click:
                {
                    string verb = a.Count >= 3 ? "Triple-click" : a.Count == 2 ? "Double-click" : ClickVerb(a);
                    step.Title = verb + " " + (string.IsNullOrEmpty(a.Element) ? "the marked spot" : Short(a.Element));
                    step.Text = verb + " " + (thing.Length > 0 ? thing : "the marked spot") + where + "." + (a.EndKey == "closes" ? " " + AppName(a) + " closes." : "");
                    r.Marks.Add(a.Point);
                    break;
                }
                case RecordedKind.RightClick:
                case RecordedKind.MiddleClick:
                {
                    string verb = a.Kind == RecordedKind.RightClick ? "Right-click" : "Middle-click";
                    step.Title = verb + " " + (string.IsNullOrEmpty(a.Element) ? "the marked spot" : Short(a.Element));
                    step.Text = verb + " " + (thing.Length > 0 ? thing : "the marked spot") + where + "." + (a.Kind == RecordedKind.RightClick ? " A menu opens." : "");
                    r.Marks.Add(a.Point);
                    break;
                }
                case RecordedKind.Drag:
                    step.Title = "Drag " + (string.IsNullOrEmpty(a.Element) ? "from the first mark to the second" : Short(a.Element));
                    step.Text = "Drag " + (thing.Length > 0 ? thing : "from the first mark") + " to the second mark" + where + ".";
                    r.Marks.Add(a.Point);
                    if (a.End.HasValue) r.Marks.Add(a.End.Value);
                    break;
                case RecordedKind.Type:
                {
                    string box = thing.Length > 0 ? " in " + thing : "";
                    string then = a.EndKey.Length > 0 ? ", then press " + a.EndKey : "";
                    if (a.Secret)
                    {
                        step.Title = "Type your password";
                        step.Text = "Type your password" + box + where + then + ". NoCap doesn't record what is typed in a password box.";
                    }
                    else if (string.IsNullOrEmpty(a.Text))
                    {
                        step.Title = "Type your text";
                        step.Text = "Type your text" + box + where + then + ".";
                    }
                    else
                    {
                        string text = a.Text ?? "";
                        bool longText = text.Length > TitleTextMax || text.Contains("\n");
                        step.Title = "Type " + (longText ? "the text below" : Quote(text));
                        step.Text = "Type " + (longText ? "the text below" : Quote(text)) + box + where + then + ".";
                        if (longText) step.Command = text;
                    }
                    if (a.Point != Point.Empty) r.Marks.Add(a.Point);
                    break;
                }
                case RecordedKind.Keys:
                    step.Title = "Press " + a.Text + (a.Count > 1 ? " " + a.Count + " times" : "");
                    step.Text = "Press " + a.Text + (a.Count > 1 ? " " + a.Count + " times" : "") + where + "." + (a.EndKey == "closes" ? " " + AppName(a) + " closes." : "");
                    break;
                case RecordedKind.Scroll:
                {
                    string dir = a.Count < 0 ? "down" : "up";
                    step.Title = "Scroll " + dir;
                    step.Text = "Scroll " + dir + where + (thing.Length > 0 ? ", over " + thing : "") + ".";
                    break;
                }
                case RecordedKind.AppOpened:
                    step.Title = AppName(a) + " opens";
                    step.Text = AppName(a) + " opens" + (string.IsNullOrWhiteSpace(a.Window) || Same(a.Window, AppName(a)) ? "" : " (" + Short(a.Window) + ")") + ".";
                    break;
                case RecordedKind.AppClosed:
                    step.Title = "Close " + AppName(a);
                    step.Text = "Close " + AppName(a) + ".";
                    break;
                case RecordedKind.Switched:
                    step.Title = "Switch to " + AppName(a);
                    step.Text = "Switch to " + AppName(a) + (string.IsNullOrWhiteSpace(a.Window) || Same(a.Window, AppName(a)) ? "" : " (" + Short(a.Window) + ")")
                        + (a.EndKey.Length > 0 ? " with " + a.EndKey : "") + ".";
                    break;
                default:
                    return null;
            }
            return r;
        }

        private static string ClickVerb(RecordedAction a)
        {
            switch (a.ElementType)
            {
                case "menu item": case "option": return "Choose";
                case "list item": case "tree item": case "row": return "Select";
                default: return "Click";
            }
        }

        /// <summary>"the Save button", "the File name box", "Recycle Bin" (an item reads best on its own).</summary>
        internal static string Thing(RecordedAction a)
        {
            string name = Short(a.Element);
            if (name.Length == 0) return a.ElementType == "box" ? "the box" : "";
            switch (a.ElementType)
            {
                case "": return Quote(name);
                case "list item": case "tree item": case "row": case "text": return Quote(name);
                default: return "the " + name + " " + a.ElementType;
            }
        }

        private static string In(RecordedAction a)
        {
            string app = AppName(a);
            return app.Length == 0 ? "" : " in " + app;
        }

        internal static string AppName(RecordedAction a) =>
            !string.IsNullOrWhiteSpace(a.App) ? a.App.Trim() : !string.IsNullOrWhiteSpace(a.Process) ? a.Process.Trim() : "";

        private static string SourceOf(RecordedAction a)
        {
            string app = AppName(a), win = (a.Window ?? "").Trim();
            if (win.Length == 0 || Same(win, app)) return app;
            if (app.Length == 0) return win;
            return app + " - " + win;
        }

        internal static string Short(string s)
        {
            s = (s ?? "").Replace("\r", " ").Replace("\n", " ").Replace("&", "").Trim();
            while (s.Contains("  ")) s = s.Replace("  ", " ");
            return s.Length > 60 ? s.Substring(0, 59).TrimEnd() + "…" : s;
        }

        private static string Quote(string s) => "“" + s + "”";

        /// <summary>A key name as people say it: "Enter", "Ctrl+Shift+S", "F5", "Page Down".</summary>
        public static string KeyName(int vk)
        {
            switch (vk)
            {
                case 0x08: return "Backspace";
                case 0x09: return "Tab";
                case 0x0D: return "Enter";
                case 0x13: return "Pause";
                case 0x1B: return "Esc";
                case 0x20: return "Space";
                case 0x21: return "Page Up";
                case 0x22: return "Page Down";
                case 0x23: return "End";
                case 0x24: return "Home";
                case 0x25: return "Left";
                case 0x26: return "Up";
                case 0x27: return "Right";
                case 0x28: return "Down";
                case 0x2C: return "Print Screen";
                case 0x2D: return "Insert";
                case 0x2E: return "Delete";
                case 0x5B: case 0x5C: return "Windows";
                case 0x5D: return "Menu";
                case 0xBA: return ";";
                case 0xBB: return "=";
                case 0xBC: return ",";
                case 0xBD: return "-";
                case 0xBE: return ".";
                case 0xBF: return "/";
                case 0xC0: return "`";
                case 0xDB: return "[";
                case 0xDC: return "\\";
                case 0xDD: return "]";
                case 0xDE: return "'";
            }
            if (vk >= 0x30 && vk <= 0x39) return ((char)vk).ToString();
            if (vk >= 0x41 && vk <= 0x5A) return ((char)vk).ToString();
            if (vk >= 0x60 && vk <= 0x69) return "Num " + (vk - 0x60).ToString(CultureInfo.InvariantCulture);
            if (vk >= 0x70 && vk <= 0x87) return "F" + (vk - 0x6F).ToString(CultureInfo.InvariantCulture);
            switch (vk)
            {
                case 0x6A: return "Num *";
                case 0x6B: return "Num +";
                case 0x6D: return "Num -";
                case 0x6E: return "Num .";
                case 0x6F: return "Num /";
            }
            return "Key " + vk.ToString("X2", CultureInfo.InvariantCulture);
        }

        /// <summary>A key with no name people know (vendor, media or 0xFF keys): the recorder leaves it out.</summary>
        public static bool Unnamed(int vk) => KeyName(vk).StartsWith("Key ", StringComparison.Ordinal);

        /// <summary>A guide title from the apps used most: "Recorded steps in Notepad and Excel".</summary>
        public static string TitleFor(IList<RecordedAction> actions)
        {
            var apps = (actions ?? new List<RecordedAction>()).Select(AppName).Where(x => x.Length > 0)
                .GroupBy(x => x, StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Count()).Select(g => g.Key).Take(2).ToList();
            return apps.Count == 0 ? "Recorded steps" : "Recorded steps in " + string.Join(" and ", apps);
        }
    }
}
