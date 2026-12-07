using System;
using System.Collections.Generic;
using System.Linq;
using NoCap.Ui;

namespace NoCap.Editor
{
    /// <summary>One thing the editor toolbar can hold.</summary>
    internal sealed class ToolbarItemInfo
    {
        public string Id;
        public string Label;
        public string Icon;      // path data, or null for a text button (1:1)
        public int Priority;     // higher stays visible longer when the toolbar is narrow; int.MaxValue never moves to More
        public bool Locked;      // can be moved but not taken off (Save)
    }

    /// <summary>
    /// The editor toolbar's layout: which buttons it shows, in which order, on which side, and where the dividers go.
    /// Stored as two lists of ids (left and right side); "|" is a divider. Null means the built-in layout, so buttons
    /// added in later versions show up for everyone who hasn't customised theirs.
    /// </summary>
    internal static class ToolbarLayout
    {
        public const string Divider = "|";

        public static readonly IReadOnlyList<ToolbarItemInfo> Catalog = new List<ToolbarItemInfo>
        {
            I("select", "Select, move and resize", Icons.Select, 100),
            I("area", "Select area", EditorIcons.SelectArea, 90),
            I("arrow", "Arrow", Icons.Arrow, 95),
            I("line", "Line", Icons.Line, 95),
            I("rectangle", "Rectangle", Icons.Rectangle, 95),
            I("ellipse", "Ellipse", Icons.Ellipse, 95),
            I("pen", "Freehand pen", EditorIcons.Pen, 95),
            I("pathpen", "Path pen", EditorIcons.PathPen, 80),
            I("highlight", "Highlight", Icons.Highlight, 95),
            I("text", "Text", Icons.Text, 85),
            I("callout", "Callout", EditorIcons.Callout, 85),
            I("step", "Numbered step", Icons.Step, 85),
            I("stamp", "Stamp", EditorIcons.Stamp, 85),
            I("blur", "Blur", EditorIcons.Blur, 75),
            I("pixelate", "Pixelate", Icons.Pixelate, 75),
            I("spotlight", "Spotlight", EditorIcons.Spotlight, 75),
            I("magnify", "Magnify", EditorIcons.Magnify, 75),
            I("crop", "Crop", Icons.Crop, 55),
            I("cutout", "Cut out a strip", EditorIcons.CutOut, 55),
            I("image", "Image menu", EditorIcons.ImageOps, 55),
            I("effects", "Effects menu", EditorIcons.Effects, 55),
            I("eyedropper", "Pick a colour", EditorIcons.Eyedropper, 30),
            I("redact", "Smart redact", EditorIcons.Redact, 30),
            I("grabtext", "Grab text", EditorIcons.GrabText, 30),
            I("undo", "Undo", Icons.Undo, 65),
            I("redo", "Redo", Icons.Redo, 65),
            I("fit", "Fit to window", Icons.Fit, 65),
            I("actual", "Actual pixels (1:1)", null, 65),
            I("theme", "Light or dark theme", Icons.Moon, 10),
            I("open", "Open", Icons.Folder, 20),
            I("clipboard", "Open from clipboard", EditorIcons.FromClipboard, 19),
            I("library", "Library", EditorIcons.Library, 18),
            I("capture", "Capture", Icons.Camera, 50),
            I("send", "Send to", EditorIcons.Send, 45),
            I("guide", "Guide", Icons.Step, 42),
            I("copy", "Copy", Icons.Copy, int.MaxValue),
            I("saveas", "Save as", Icons.Folder, 40),
            new ToolbarItemInfo { Id = "save", Label = "Save", Icon = Icons.Save, Priority = int.MaxValue, Locked = true },
        };

        public static readonly IReadOnlyList<string> DefaultLeft = new[]
        {
            "select", "area", Divider,
            "arrow", "line", "rectangle", "ellipse", "pen", "pathpen", "highlight", Divider,
            "text", "callout", "step", "stamp", Divider,
            "blur", "pixelate", "spotlight", "magnify", Divider,
            "crop", "cutout", "image", "effects", Divider,
            "eyedropper", "redact", "grabtext", Divider,
            "undo", "redo", "fit", "actual",
        };

        public static readonly IReadOnlyList<string> DefaultRight = new[] { "theme", "open", "clipboard", "library", "capture", "send", "guide", "copy", "saveas", "save" };

        private static ToolbarItemInfo I(string id, string label, string icon, int priority) =>
            new ToolbarItemInfo { Id = id, Label = label, Icon = icon, Priority = priority };

        public static ToolbarItemInfo Find(string id) => Catalog.FirstOrDefault(c => c.Id == id);

        /// <summary>
        /// True when a button always stays on the toolbar: Save (built in) or one the user pinned. A pinned button can be
        /// moved but not taken off, and it never goes behind More when the window is narrow.
        /// </summary>
        public static bool IsPinned(AppSettings s, string id)
        {
            var info = Find(id);
            return info != null && (info.Locked || (s?.EditorToolbarPinned?.Contains(id) ?? false));
        }

        /// <summary>True for a button the user pinned (Save is pinned by NoCap, so it isn't one of these).</summary>
        public static bool IsUserPinned(AppSettings s, string id) => s?.EditorToolbarPinned?.Contains(id) ?? false;

        /// <summary>How long a button stays visible as the toolbar narrows: pinned ones never move to More.</summary>
        public static int PriorityOf(AppSettings s, string id) => IsPinned(s, id) ? int.MaxValue : (Find(id)?.Priority ?? 10);

        /// <summary>
        /// Pins or unpins a button. Pins are kept only for buttons the toolbar shows (unknown ids and repeats go), and
        /// null when there are none. Returns true when it changed.
        /// </summary>
        public static bool SetPinned(AppSettings s, string id, bool pinned)
        {
            var info = Find(id);
            if (s == null || info == null || info.Locked) return false;
            var list = (s.EditorToolbarPinned ?? new List<string>()).ToList();
            bool had = list.Contains(id);
            if (had == pinned) return false;
            if (pinned) list.Add(id); else list.RemoveAll(x => x == id);
            s.EditorToolbarPinned = list.Count == 0 ? null : list;
            return true;
        }

        /// <summary>Drops pins for buttons the layout no longer shows, unknown ids and repeats; true when it changed.</summary>
        public static bool CleanPins(AppSettings s, IEnumerable<string> left, IEnumerable<string> right)
        {
            if (s?.EditorToolbarPinned == null) return false;
            var shown = new HashSet<string>(left.Concat(right));
            var clean = s.EditorToolbarPinned.Where(id => shown.Contains(id) && Find(id) != null && !Find(id).Locked).Distinct().ToList();
            if (clean.SequenceEqual(s.EditorToolbarPinned)) return false;
            s.EditorToolbarPinned = clean.Count == 0 ? null : clean;
            return true;
        }

        /// <summary>
        /// Cleans a stored layout: drops unknown ids and repeats, collapses dividers, trims dividers at the ends, and
        /// puts Save back at the right end if it went missing. Null or empty lists give the built-in layout.
        /// </summary>
        public static (List<string> Left, List<string> Right) Normalize(IEnumerable<string> left, IEnumerable<string> right)
        {
            bool custom = (left != null && left.Any()) || (right != null && right.Any());
            if (!custom) return (DefaultLeft.ToList(), DefaultRight.ToList());
            var seen = new HashSet<string>();
            List<string> Clean(IEnumerable<string> src)
            {
                var o = new List<string>();
                foreach (var raw in src ?? Enumerable.Empty<string>())
                {
                    string id = (raw ?? "").Trim().ToLowerInvariant();
                    if (id == Divider) { if (o.Count > 0 && o[o.Count - 1] != Divider) o.Add(Divider); continue; }
                    if (Find(id) == null || !seen.Add(id)) continue;
                    o.Add(id);
                }
                while (o.Count > 0 && o[o.Count - 1] == Divider) o.RemoveAt(o.Count - 1);
                return o;
            }
            var l = Clean(left);
            var r = Clean(right);
            foreach (var locked in Catalog.Where(c => c.Locked)) if (!seen.Contains(locked.Id)) r.Add(locked.Id);
            return (l, r);
        }

        /// <summary>
        /// The buttons a customised layout from before v0.1.22 knew about (the catalog up to v0.1.10). A layout saved
        /// then never heard of Library (v0.1.11) or Select area (v0.1.15), so they must be added, not read as removed.
        /// </summary>
        internal static readonly IReadOnlyList<string> KnownBeforeV0122 = new[]
        {
            "select", "arrow", "line", "rectangle", "ellipse", "pen", "highlight", "text", "callout", "step", "stamp",
            "blur", "pixelate", "spotlight", "magnify", "crop", "cutout", "image", "effects", "eyedropper", "redact",
            "grabtext", "undo", "redo", "fit", "actual", "theme", "open", "clipboard", "capture", "send", "copy", "saveas", "save",
        };

        /// <summary>Every button id in the catalog (what a layout saved now knows about).</summary>
        public static List<string> AllIds() => Catalog.Select(c => c.Id).ToList();

        /// <summary>
        /// Adds buttons that are newer than a customised layout (ones it never knew, so the user can't have taken them
        /// off) at their built-in place: after the nearest built-in neighbour the layout has. Buttons the user took off
        /// stay off. Updates <see cref="AppSettings.EditorToolbarKnown"/>; true when the settings changed and need saving.
        /// </summary>
        public static bool AddNewButtons(AppSettings s)
        {
            if (s == null) return false;
            bool custom = (s.EditorToolbarLeft != null && s.EditorToolbarLeft.Count > 0) || (s.EditorToolbarRight != null && s.EditorToolbarRight.Count > 0);
            if (!custom) { if (s.EditorToolbarKnown == null) return false; s.EditorToolbarKnown = null; return true; }
            var known = new HashSet<string>(s.EditorToolbarKnown ?? (IEnumerable<string>)KnownBeforeV0122);
            var all = AllIds();
            if (all.All(known.Contains)) return false;
            var left = (s.EditorToolbarLeft ?? new List<string>()).ToList();
            var right = (s.EditorToolbarRight ?? new List<string>()).ToList();
            foreach (var id in all.Where(i => !known.Contains(i)))
            {
                if (left.Contains(id) || right.Contains(id)) continue;
                bool onLeft = DefaultLeft.Contains(id);
                var side = onLeft ? left : right;
                var defaults = (onLeft ? DefaultLeft : DefaultRight).Where(d => d != Divider).ToList();
                int at = defaults.IndexOf(id), place = -1;
                for (int i = at - 1; i >= 0 && place < 0; i--) { int k = side.IndexOf(defaults[i]); if (k >= 0) place = k + 1; }
                for (int i = at + 1; i < defaults.Count && place < 0; i++) { int k = side.IndexOf(defaults[i]); if (k >= 0) place = k; }
                if (place < 0) place = onLeft ? 0 : side.Count;
                side.Insert(place, id);
            }
            s.EditorToolbarLeft = left;
            s.EditorToolbarRight = right;
            s.EditorToolbarKnown = all;
            return true;
        }

        /// <summary>True when the lists are the built-in layout (then nothing is stored).</summary>
        public static bool IsDefault(IList<string> left, IList<string> right) =>
            left.SequenceEqual(DefaultLeft) && right.SequenceEqual(DefaultRight);

        /// <summary>Items in the catalog that the layout doesn't show (the customise window's "Available" list).</summary>
        public static List<string> Unused(IEnumerable<string> left, IEnumerable<string> right)
        {
            var used = new HashSet<string>(left.Concat(right));
            return Catalog.Where(c => !used.Contains(c.Id)).Select(c => c.Id).ToList();
        }

        /// <summary>Splits a side into groups at its dividers.</summary>
        public static List<List<string>> Groups(IEnumerable<string> side)
        {
            var groups = new List<List<string>> { new List<string>() };
            foreach (var id in side)
            {
                if (id == Divider) { if (groups[groups.Count - 1].Count > 0) groups.Add(new List<string>()); }
                else groups[groups.Count - 1].Add(id);
            }
            if (groups[groups.Count - 1].Count == 0) groups.RemoveAt(groups.Count - 1);
            return groups;
        }

        /// <summary>
        /// Moves an item (or a new divider when id is "|" and fromIndex is -1) to a place in a side. Used by drag and
        /// drop and by the keyboard; returns the index it landed at.
        /// </summary>
        /// <summary>The place nearest <paramref name="desired"/> where a divider can go (between two buttons, not beside another divider), or -1 when there's none.</summary>
        public static int DividerSpot(IList<string> side, int desired)
        {
            for (int d = 0; d <= side.Count; d++)
                foreach (int p in new[] { desired + d, desired - d })
                    if (p > 0 && p < side.Count && side[p - 1] != Divider && side[p] != Divider) return p;
            return -1;
        }

        public static int Move(List<string> from, int fromIndex, List<string> to, int toIndex)
        {
            if (from == null || fromIndex < 0) throw new ArgumentException("nothing to move");
            string id = from[fromIndex];
            from.RemoveAt(fromIndex);
            if (ReferenceEquals(from, to) && toIndex > fromIndex) toIndex--;
            toIndex = Math.Max(0, Math.Min(to.Count, toIndex));
            to.Insert(toIndex, id);
            return toIndex;
        }
    }
}
