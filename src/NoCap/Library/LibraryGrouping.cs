using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace NoCap.Library
{
    internal enum LibraryGroupBy { None, Date, Name, App, FileType }

    internal static class LibraryGrouping
    {
        internal sealed class Group
        {
            public string Key { get; }
            public string Heading { get; }
            public List<LibraryItem> Items { get; }

            public Group(string key, string heading, List<LibraryItem> items)
            {
                Key = key;
                Heading = heading;
                Items = items;
            }
        }

        private static readonly string[] DateHeadings = { "Today", "Yesterday", "Earlier this week", "Last week", "Earlier this month", "Earlier this year", "Older", "Future dates" };

        // Source is the result of the existing query: grouping keeps the selected sort within each section.
        public static List<Group> Partition(List<LibraryItem> source, LibraryGroupBy mode, DateTime now, DayOfWeek firstDay)
        {
            if (source.Count == 0) return new List<Group>();
            var comparer = StringComparer.CurrentCultureIgnoreCase;
            switch (mode)
            {
                case LibraryGroupBy.Date:
                    var today = now.Date;
                    var week = today.AddDays(-(((int)today.DayOfWeek - (int)firstDay + 7) % 7));
                    var month = new DateTime(today.Year, today.Month, 1);
                    var year = new DateTime(today.Year, 1, 1);
                    return source.GroupBy(i => DateBucket(i.Time.Date, today, week, month, year))
                        .OrderBy(g => g.Key).Select(g => new Group(DateHeadings[g.Key], DateHeadings[g.Key], g.ToList())).ToList();
                case LibraryGroupBy.Name:
                    return source.GroupBy(i => NameInitial(i.Name), comparer)
                        .OrderBy(g => g.Key, comparer).Select(g => new Group(g.Key, g.Key, g.ToList())).ToList();
                case LibraryGroupBy.App:
                    return source.GroupBy(i => string.IsNullOrWhiteSpace(i.App) ? "" : i.App.Trim(), comparer)
                        .OrderBy(g => g.Key.Length == 0).ThenBy(g => g.Key, comparer)
                        .Select(g => new Group(g.Key, g.Key.Length == 0 ? "Unknown app" : g.Key, g.ToList())).ToList();
                case LibraryGroupBy.FileType:
                    return source.GroupBy(i => i.Extension.TrimStart('.').ToUpperInvariant(), comparer)
                        .OrderBy(g => g.Key.Length == 0).ThenBy(g => g.Key, comparer)
                        .Select(g => new Group(g.Key, g.Key.Length == 0 ? "Unknown file type" : g.Key, g.ToList())).ToList();
                default:
                    return new List<Group> { new Group(null, null, source) };
            }
        }

        private static string NameInitial(string name)
        {
            if (string.IsNullOrEmpty(name)) return "#";
            var initial = StringInfo.GetNextTextElement(name);
            return initial.Length > 0 && char.IsLetter(initial, 0) ? initial.ToUpper(CultureInfo.CurrentCulture) : "#";
        }

        private static int DateBucket(DateTime date, DateTime today, DateTime week, DateTime month, DateTime year)
        {
            if (date > today) return 7;
            if (date == today) return 0;
            if (date == today.AddDays(-1)) return 1;
            if (date >= week) return 2;
            if (date >= week.AddDays(-7)) return 3;
            if (date >= month) return 4;
            if (date >= year) return 5;
            return 6;
        }
    }
}
