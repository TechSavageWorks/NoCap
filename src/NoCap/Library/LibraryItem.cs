using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;

namespace NoCap.Library
{
    internal enum LibraryKind { Image, Project, Video, Gif }

    /// <summary>One file in the library index. Stored as JSON in %LOCALAPPDATA%\NoCap\library\index.json.</summary>
    [DataContract]
    internal sealed class LibraryItem : IExtensibleDataObject
    {
        [DataMember(Order = 1)] public string Path { get; set; }
        [DataMember(Order = 2)] public long Size { get; set; }
        [DataMember(Order = 3)] public long ModifiedUtcTicks { get; set; }
        [DataMember(Order = 4)] public long AddedUtcTicks { get; set; }
        [DataMember(Order = 5)] public long CapturedUtcTicks { get; set; }     // 0 = unknown (file time is used)
        [DataMember(Order = 6)] public string App { get; set; }
        [DataMember(Order = 7)] public string WindowTitle { get; set; }
        [DataMember(Order = 8)] public string Url { get; set; }
        [DataMember(Order = 9)] public string Mode { get; set; }
        [DataMember(Order = 10)] public List<string> Tags { get; set; }
        [DataMember(Order = 11)] public bool Favourite { get; set; }
        [DataMember(Order = 12)] public string OcrText { get; set; }
        [DataMember(Order = 13)] public bool OcrDone { get; set; }
        [DataMember(Order = 14)] public int Width { get; set; }
        [DataMember(Order = 15)] public int Height { get; set; }
        /// <summary>Saved outside the captures folder (from the editor's Save as); kept while the file exists.</summary>
        [DataMember(Order = 16)] public bool External { get; set; }
        /// <summary>Remote computer or session (Remote Desktop, ScreenConnect...) the capture shows.</summary>
        [DataMember(Order = 17)] public string Host { get; set; }

        public ExtensionDataObject ExtensionData { get; set; }

        public string Name => System.IO.Path.GetFileName(Path ?? "");
        public string Extension => (System.IO.Path.GetExtension(Path ?? "") ?? "").ToLowerInvariant();
        public LibraryKind Kind => KindOf(Path) ?? LibraryKind.Image;
        public bool IsImage => Kind == LibraryKind.Image;

        /// <summary>When it was captured, or the file's last write time, in local time.</summary>
        public DateTime Time => new DateTime(CapturedUtcTicks > 0 ? CapturedUtcTicks : ModifiedUtcTicks, DateTimeKind.Utc).ToLocalTime();

        public List<string> TagList => Tags ?? (Tags = new List<string>());

        public static LibraryKind? KindOf(string path)
        {
            switch ((System.IO.Path.GetExtension(path ?? "") ?? "").ToLowerInvariant())
            {
                case ".png": case ".jpg": case ".jpeg": case ".bmp": return LibraryKind.Image;
                case ".nocap": return LibraryKind.Project;
                case ".mp4": return LibraryKind.Video;
                case ".gif": return LibraryKind.Gif;
                default: return null;
            }
        }

        public static string KindLabel(LibraryKind k)
        {
            switch (k)
            {
                case LibraryKind.Project: return "NoCap project";
                case LibraryKind.Video: return "Video";
                case LibraryKind.Gif: return "GIF";
                default: return "Image";
            }
        }

        public static LibraryItem FromFile(FileInfo f) => new LibraryItem
        {
            Path = f.FullName,
            Size = f.Length,
            ModifiedUtcTicks = f.LastWriteTimeUtc.Ticks,
            AddedUtcTicks = DateTime.UtcNow.Ticks,
            Tags = new List<string>(),
        };

        public LibraryItem Clone()
        {
            var c = (LibraryItem)MemberwiseClone();
            c.Tags = Tags == null ? new List<string>() : new List<string>(Tags);
            return c;
        }

        public override string ToString() => Name;
    }

    [DataContract]
    internal sealed class LibraryData : IExtensibleDataObject
    {
        public const int CurrentVersion = 1;
        [DataMember(Order = 1)] public int Version { get; set; } = CurrentVersion;
        [DataMember(Order = 2)] public string Root { get; set; }
        [DataMember(Order = 3)] public List<LibraryItem> Items { get; set; } = new List<LibraryItem>();
        public ExtensionDataObject ExtensionData { get; set; }
    }
}
