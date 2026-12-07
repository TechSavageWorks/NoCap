using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using NoCap.Capture;

namespace NoCap.Library
{
    internal enum LibrarySort { Newest, Oldest, Name, Largest, App }

    internal enum DatePreset { Any, Today, ThisWeek, ThisMonth, Custom }

    /// <summary>A search over the index. Every set field narrows the result.</summary>
    internal sealed class LibraryQuery
    {
        public string Text = "";
        public LibraryKind? Kind;
        public DatePreset Date = DatePreset.Any;
        public DateTime? From;      // Custom: first day included (local)
        public DateTime? To;        // Custom: last day included (local)
        public string App;
        public List<string> Tags = new List<string>();
        public bool FavouritesOnly;
        public LibrarySort Sort = LibrarySort.Newest;
    }

    internal sealed class RescanResult
    {
        public List<string> Added = new List<string>();
        public List<string> Removed = new List<string>();
        public List<string> Changed = new List<string>();
        public bool Any => Added.Count + Removed.Count + Changed.Count > 0;
        public override string ToString() => "+" + Added.Count + " -" + Removed.Count + " ~" + Changed.Count;
    }

    /// <summary>
    /// The library: every capture file under the captures folder (plus ones saved elsewhere from the editor), with
    /// capture metadata, tags, favourites and recognised text. Thread-safe; changes are written by <see cref="SaveSoon"/>.
    /// </summary>
    internal sealed class LibraryIndex
    {
        private readonly object _gate = new object();
        private readonly object _flushGate = new object();
        private readonly Dictionary<string, LibraryItem> _items = new Dictionary<string, LibraryItem>(StringComparer.OrdinalIgnoreCase);
        private readonly LibraryStore _store;
        private Timer _saveTimer;
        private bool _dirty;
        private string _root;

        public LibraryStore Store => _store;
        public event Action Changed;

        public LibraryIndex(LibraryStore store)
        {
            _store = store;
            var data = store.Load();
            _root = data.Root;
            foreach (var item in data.Items) _items[item.Path] = item;
        }

        public int Count { get { lock (_gate) return _items.Count; } }
        public string Root { get { lock (_gate) return _root; } }

        public List<LibraryItem> Items { get { lock (_gate) return _items.Values.ToList(); } }

        public LibraryItem Find(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            lock (_gate) return _items.TryGetValue(Full(path), out var i) ? i : null;
        }

        private static string Full(string path)
        {
            try { return Path.GetFullPath(path); } catch { return path; }
        }

        internal static bool Under(string path, string root)
        {
            if (string.IsNullOrEmpty(root)) return false;
            string r = root.TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            return path.StartsWith(r, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Brings the index in line with the folder: new files are added, missing ones removed, and files whose size or
        /// write time changed are refreshed (their tags and favourite stay; size, thumbnail and recognised text reset).
        /// Cheap: one directory walk and a size+time compare, no file is opened.
        /// </summary>
        public RescanResult Rescan(string root)
        {
            var result = new RescanResult();
            root = Full(root);
            var onDisk = new Dictionary<string, FileInfo>(StringComparer.OrdinalIgnoreCase);
            if (Directory.Exists(root))
            {
                foreach (var f in SafeEnumerate(root))
                    if (LibraryItem.KindOf(f.Name) != null && !f.Name.EndsWith(".partial", StringComparison.OrdinalIgnoreCase)) onDisk[f.FullName] = f;
            }
            lock (_gate)
            {
                _root = root;
                foreach (var item in _items.Values.ToList())
                {
                    if (onDisk.TryGetValue(item.Path, out var f))
                    {
                        if (f.Length != item.Size || f.LastWriteTimeUtc.Ticks != item.ModifiedUtcTicks)
                        {
                            item.Size = f.Length;
                            item.ModifiedUtcTicks = f.LastWriteTimeUtc.Ticks;
                            item.Width = item.Height = 0;
                            item.OcrDone = false; item.OcrText = null;
                            result.Changed.Add(item.Path);
                        }
                        continue;
                    }
                    bool keep = !Under(item.Path, root) && item.External && File.Exists(item.Path);
                    if (keep)
                    {
                        var ext = new FileInfo(item.Path);
                        if (ext.Length != item.Size || ext.LastWriteTimeUtc.Ticks != item.ModifiedUtcTicks)
                        {
                            item.Size = ext.Length; item.ModifiedUtcTicks = ext.LastWriteTimeUtc.Ticks;
                            item.Width = item.Height = 0; item.OcrDone = false; item.OcrText = null;
                            result.Changed.Add(item.Path);
                        }
                        continue;
                    }
                    _items.Remove(item.Path);
                    result.Removed.Add(item.Path);
                }
                foreach (var kv in onDisk)
                {
                    if (_items.ContainsKey(kv.Key)) continue;
                    _items[kv.Key] = LibraryItem.FromFile(kv.Value);
                    result.Added.Add(kv.Key);
                }
                if (result.Any) _dirty = true;
            }
            if (result.Any) { Log.Info("Library rescan of " + root + ": " + result); RaiseChanged(); SaveSoon(); }
            return result;
        }

        private static IEnumerable<FileInfo> SafeEnumerate(string root)
        {
            var pending = new Stack<string>();
            pending.Push(root);
            while (pending.Count > 0)
            {
                string dir = pending.Pop();
                FileInfo[] files = null;
                try
                {
                    var di = new DirectoryInfo(dir);
                    files = di.GetFiles();
                    foreach (var sub in di.GetDirectories())
                        if ((sub.Attributes & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint)) == 0) pending.Push(sub.FullName);
                }
                catch (Exception ex) { Log.Warn("Library can't read " + dir + ": " + ex.Message); }
                if (files == null) continue;
                foreach (var f in files) yield return f;
            }
        }

        /// <summary>Adds or updates a file with what it was captured from. Called after a capture is saved and after the editor saves.</summary>
        public LibraryItem Record(string path, CaptureInfo info, string root)
        {
            if (string.IsNullOrEmpty(path) || LibraryItem.KindOf(path) == null) return null;
            path = Full(path);
            var f = new FileInfo(path);
            if (!f.Exists) return null;
            LibraryItem item;
            lock (_gate)
            {
                if (!_items.TryGetValue(path, out item))
                {
                    item = LibraryItem.FromFile(f);
                    _items[path] = item;
                }
                else if (f.Length != item.Size || f.LastWriteTimeUtc.Ticks != item.ModifiedUtcTicks)
                {
                    item.Size = f.Length; item.ModifiedUtcTicks = f.LastWriteTimeUtc.Ticks;
                    item.Width = item.Height = 0; item.OcrDone = false; item.OcrText = null;
                }
                if (!Under(path, root ?? _root)) item.External = true;
                if (info != null)
                {
                    if (item.CapturedUtcTicks == 0 && info.Time != default) item.CapturedUtcTicks = info.Time.ToUniversalTime().Ticks;
                    if (!string.IsNullOrWhiteSpace(info.AppName)) item.App = info.AppName.Trim();
                    if (!string.IsNullOrWhiteSpace(info.WindowTitle)) item.WindowTitle = info.WindowTitle.Trim();
                    if (!string.IsNullOrWhiteSpace(info.Url)) item.Url = info.Url.Trim();
                    if (!string.IsNullOrWhiteSpace(info.Host)) item.Host = info.Host.Trim();
                    if (!string.IsNullOrWhiteSpace(info.Mode)) item.Mode = info.Mode;
                }
                _dirty = true;
            }
            RaiseChanged();
            SaveSoon();
            return item;
        }

        // ---------------- edits ----------------

        public static string NormaliseTag(string tag)
        {
            if (tag == null) return "";
            string t = string.Join(" ", tag.Split(new[] { ' ', '\t', '\r', '\n', ',' }, StringSplitOptions.RemoveEmptyEntries));
            return t.Length > 40 ? t.Substring(0, 40).Trim() : t;
        }

        public bool AddTag(LibraryItem item, string tag)
        {
            tag = NormaliseTag(tag);
            if (item == null || tag.Length == 0) return false;
            lock (_gate)
            {
                if (item.TagList.Any(t => string.Equals(t, tag, StringComparison.OrdinalIgnoreCase))) return false;
                item.TagList.Add(tag);
                _dirty = true;
            }
            RaiseChanged(); SaveSoon();
            return true;
        }

        public bool RemoveTag(LibraryItem item, string tag)
        {
            if (item == null) return false;
            bool removed;
            lock (_gate) { removed = item.TagList.RemoveAll(t => string.Equals(t, tag, StringComparison.OrdinalIgnoreCase)) > 0; if (removed) _dirty = true; }
            if (removed) { RaiseChanged(); SaveSoon(); }
            return removed;
        }

        public void SetFavourite(LibraryItem item, bool favourite)
        {
            if (item == null) return;
            lock (_gate) { if (item.Favourite == favourite) return; item.Favourite = favourite; _dirty = true; }
            RaiseChanged(); SaveSoon();
            try { FavouriteChanged?.Invoke(this, item.Path, favourite); }
            catch (Exception ex) { Log.Warn("Favourite change listener failed: " + ex.Message); }
        }

        /// <summary>Any index's favourite changed (the editor's recent strip redraws its stars from it).</summary>
        public static event Action<LibraryIndex, string, bool> FavouriteChanged;

        public void SetText(LibraryItem item, string text)
        {
            if (item == null) return;
            lock (_gate) { item.OcrText = text ?? ""; item.OcrDone = true; _dirty = true; }
            SaveSoon();
        }

        public void SetSize(LibraryItem item, int width, int height)
        {
            if (item == null || (item.Width == width && item.Height == height)) return;
            lock (_gate) { item.Width = width; item.Height = height; _dirty = true; }
            SaveSoon();
        }

        /// <summary>Renames the file on disk and in the index (extension kept). Returns an error message or null.</summary>
        public string Rename(LibraryItem item, string newName)
        {
            if (item == null) return "Nothing is selected.";
            newName = (newName ?? "").Trim();
            string ext = Path.GetExtension(item.Path);
            if (newName.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) newName = newName.Substring(0, newName.Length - ext.Length).TrimEnd();
            if (newName.Length == 0) return "Type a name.";
            if (newName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return "A file name can't contain any of these: \\ / : * ? \" < > |";
            if (newName.EndsWith(".") ) return "A file name can't end with a dot.";
            string target = Path.Combine(Path.GetDirectoryName(item.Path) ?? "", newName + ext);
            if (string.Equals(target, item.Path, StringComparison.Ordinal)) return null;
            bool caseOnly = string.Equals(target, item.Path, StringComparison.OrdinalIgnoreCase);
            if (!caseOnly && File.Exists(target)) return "There's already a file called " + Path.GetFileName(target) + " in that folder.";
            try
            {
                if (caseOnly)
                {
                    string temp = item.Path + ".renaming";
                    File.Move(item.Path, temp);
                    File.Move(temp, target);
                }
                else File.Move(item.Path, target);
            }
            catch (Exception ex) { return "Windows couldn't rename it: " + ex.Message; }
            string oldHistory = NoCap.Editor.CaptureEditHistory.PathFor(item.Path);
            string newHistory = NoCap.Editor.CaptureEditHistory.PathFor(target);
            if (!caseOnly && File.Exists(oldHistory))
            {
                try { File.Move(oldHistory, newHistory); }
                catch (Exception ex)
                {
                    try { File.Move(target, item.Path); }
                    catch (Exception recovery) { Log.Warn("Could not restore the capture name: " + recovery.Message); }
                    return "Windows couldn't move the capture's edit history: " + ex.Message;
                }
            }
            lock (_gate)
            {
                _items.Remove(item.Path);
                item.Path = target;
                _items[target] = item;
                _dirty = true;
            }
            RaiseChanged(); SaveSoon();
            return null;
        }

        public void Remove(IEnumerable<string> paths)
        {
            bool any = false;
            lock (_gate) foreach (var p in paths) any |= _items.Remove(Full(p));
            if (!any) return;
            lock (_gate) _dirty = true;
            RaiseChanged(); SaveSoon();
        }

        // ---------------- queries ----------------

        /// <summary>First and last instant (local) of a date preset relative to <paramref name="now"/>. Week starts on the culture's first day.</summary>
        public static void Range(DatePreset preset, DateTime now, DayOfWeek firstDay, DateTime? from, DateTime? to, out DateTime start, out DateTime end)
        {
            switch (preset)
            {
                case DatePreset.Today: start = now.Date; end = start.AddDays(1); break;
                case DatePreset.ThisWeek:
                    int back = ((int)now.DayOfWeek - (int)firstDay + 7) % 7;
                    start = now.Date.AddDays(-back); end = start.AddDays(7); break;
                case DatePreset.ThisMonth: start = new DateTime(now.Year, now.Month, 1); end = start.AddMonths(1); break;
                case DatePreset.Custom:
                    start = from?.Date ?? DateTime.MinValue;
                    end = to.HasValue ? to.Value.Date.AddDays(1) : DateTime.MaxValue;
                    break;
                default: start = DateTime.MinValue; end = DateTime.MaxValue; break;
            }
        }

        public List<LibraryItem> Query(LibraryQuery q, DateTime now) => Query(q, now, CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek);

        public List<LibraryItem> Query(LibraryQuery q, DateTime now, DayOfWeek firstDay)
        {
            q = q ?? new LibraryQuery();
            Range(q.Date, now, firstDay, q.From, q.To, out var start, out var end);
            var terms = (q.Text ?? "").Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            List<LibraryItem> all;
            lock (_gate) all = _items.Values.ToList();
            IEnumerable<LibraryItem> r = all.Where(i =>
            {
                if (q.Kind.HasValue && i.Kind != q.Kind.Value) return false;
                if (q.FavouritesOnly && !i.Favourite) return false;
                if (!string.IsNullOrEmpty(q.App) && !string.Equals(i.App ?? "", q.App, StringComparison.OrdinalIgnoreCase)) return false;
                if (q.Date != DatePreset.Any) { var t = i.Time; if (t < start || t >= end) return false; }
                foreach (var tag in q.Tags)
                    if (!(i.Tags ?? new List<string>()).Any(x => string.Equals(x, tag, StringComparison.OrdinalIgnoreCase))) return false;
                foreach (var term in terms) if (!Matches(i, term)) return false;
                return true;
            });
            switch (q.Sort)
            {
                case LibrarySort.Oldest: r = r.OrderBy(i => i.Time).ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase); break;
                case LibrarySort.Name: r = r.OrderBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase); break;
                case LibrarySort.Largest: r = r.OrderByDescending(i => i.Size).ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase); break;
                case LibrarySort.App: r = r.OrderBy(i => string.IsNullOrEmpty(i.App) ? "￿" : i.App, StringComparer.CurrentCultureIgnoreCase).ThenByDescending(i => i.Time); break;
                default: r = r.OrderByDescending(i => i.Time).ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase); break;
            }
            return r.ToList();
        }

        private static bool Matches(LibraryItem i, string term)
        {
            bool Has(string s) => s != null && s.IndexOf(term, StringComparison.CurrentCultureIgnoreCase) >= 0;
            return Has(i.Name) || Has(i.WindowTitle) || Has(i.App) || Has(i.Host) || Has(i.Url) || Has(i.OcrText) || (i.Tags != null && i.Tags.Any(Has));
        }

        /// <summary>Tag cloud: each tag (first spelling seen) with how many files carry it, most used first.</summary>
        public List<KeyValuePair<string, int>> TagCounts()
        {
            var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var spelling = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            lock (_gate)
                foreach (var i in _items.Values)
                    if (i.Tags != null)
                        foreach (var t in i.Tags.Distinct(StringComparer.OrdinalIgnoreCase))
                        {
                            counts[t] = counts.TryGetValue(t, out var c) ? c + 1 : 1;
                            if (!spelling.ContainsKey(t)) spelling[t] = t;
                        }
            return counts.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.CurrentCultureIgnoreCase)
                .Select(kv => new KeyValuePair<string, int>(spelling[kv.Key], kv.Value)).ToList();
        }

        /// <summary>Apps that captures came from, alphabetical.</summary>
        public List<string> Apps()
        {
            lock (_gate)
                return _items.Values.Select(i => i.App).Where(a => !string.IsNullOrWhiteSpace(a))
                    .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(a => a, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        // ---------------- persistence ----------------

        private void RaiseChanged()
        {
            try { Changed?.Invoke(); } catch (Exception ex) { Log.Warn("Library change handler: " + ex.Message); }
        }

        /// <summary>Writes the index about a second after the last change (many small edits make one write).</summary>
        public void SaveSoon()
        {
            lock (_gate)
            {
                _dirty = true;
                if (_saveTimer == null) _saveTimer = new Timer(_ => { try { Flush(); } catch (Exception ex) { Log.Error("Library index save failed", ex); } }, null, Timeout.Infinite, Timeout.Infinite);
                _saveTimer.Change(900, Timeout.Infinite);
            }
        }

        /// <summary>Writes pending changes now.</summary>
        public void Flush()
        {
            lock (_flushGate)
            {
                LibraryData data;
                lock (_gate)
                {
                    if (!_dirty) return;
                    _dirty = false;
                    // copies, so the background write never sees a tag list mid-edit
                    data = new LibraryData { Root = _root, Items = _items.Values.OrderBy(i => i.Path, StringComparer.OrdinalIgnoreCase).Select(i => i.Clone()).ToList() };
                }
                try { _store.Save(data); }
                catch { lock (_gate) _dirty = true; throw; }
            }
        }
    }
}
