using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization.Json;
using System.Text;

namespace NoCap.Library
{
    /// <summary>
    /// The index file. Writes go to a temporary file that is flushed to disk and then swapped in with
    /// File.Replace, which keeps the previous index as index.json.bak, so a crash or power cut mid-write leaves
    /// either the old index or the new one, never half of one. A file that can't be read is set aside as
    /// index.json.corrupt and the backup is used; if both are unreadable the library starts empty and the
    /// next rescan fills it again (tags and favourites from the unreadable file are the only loss).
    /// </summary>
    internal sealed class LibraryStore
    {
        private static readonly DataContractJsonSerializerSettings Settings = new DataContractJsonSerializerSettings { UseSimpleDictionaryFormat = true };
        private readonly object _gate = new object();

        public string Directory { get; }
        public string IndexFile => Path.Combine(Directory, "index.json");
        public string BackupFile => IndexFile + ".bak";
        public string TempFile => IndexFile + ".tmp";
        public string ThumbnailDirectory => Path.Combine(Directory, "thumbs");

        /// <summary>What the last <see cref="Load"/> had to do: "", "backup" (main file unreadable, backup used) or "empty".</summary>
        public string LastRecovery { get; private set; } = "";

        public LibraryStore(string directory) { Directory = directory; }

        public LibraryData Load()
        {
            lock (_gate)
            {
                LastRecovery = "";
                if (TryRead(IndexFile, out var data, out var error)) return data;
                bool mainExisted = File.Exists(IndexFile);
                if (mainExisted)
                {
                    Log.Warn("Library index unreadable (" + error + "); keeping it as index.json.corrupt");
                    try { File.Copy(IndexFile, IndexFile + ".corrupt", true); } catch { }
                }
                if (TryRead(BackupFile, out data, out _))
                {
                    LastRecovery = "backup";
                    return data;
                }
                if (mainExisted || File.Exists(BackupFile)) LastRecovery = "empty";
                return new LibraryData();
            }
        }

        private static bool TryRead(string path, out LibraryData data, out string error)
        {
            data = null; error = null;
            try
            {
                if (!File.Exists(path)) { error = "missing"; return false; }
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                    data = (LibraryData)new DataContractJsonSerializer(typeof(LibraryData), Settings).ReadObject(fs);
                if (data == null) { error = "empty"; return false; }
                data.Items = data.Items ?? new List<LibraryItem>();
                data.Items.RemoveAll(i => i == null || string.IsNullOrWhiteSpace(i.Path));
                return true;
            }
            catch (Exception ex) { error = ex.Message; data = null; return false; }
        }

        public void Save(LibraryData data)
        {
            lock (_gate)
            {
                System.IO.Directory.CreateDirectory(Directory);
                byte[] bytes;
                using (var ms = new MemoryStream())
                {
                    using (var writer = JsonReaderWriterFactory.CreateJsonWriter(ms, Encoding.UTF8, false, false))
                        new DataContractJsonSerializer(typeof(LibraryData), Settings).WriteObject(writer, data);
                    bytes = ms.ToArray();
                }
                using (var fs = new FileStream(TempFile, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
                {
                    fs.Write(bytes, 0, bytes.Length);
                    fs.Flush(true);
                }
                if (File.Exists(IndexFile))
                {
                    try { File.Replace(TempFile, IndexFile, BackupFile, true); }
                    catch (IOException)
                    {
                        // File.Replace can fail on some network drives; fall back to copy-then-move
                        File.Copy(IndexFile, BackupFile, true);
                        File.Delete(IndexFile);
                        File.Move(TempFile, IndexFile);
                    }
                }
                else File.Move(TempFile, IndexFile);
            }
        }
    }
}
