using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Threading;
using NoCap.Library;

namespace NoCap.Editor
{
    internal sealed partial class EditorWindow
    {
        private readonly HashSet<EditorDocument> _pendingAutoSave = new HashSet<EditorDocument>();
        private DispatcherTimer _autoSaveTimer;

        private void RestoreCaptureHistory(EditorDocument document)
        {
            string path = document.SavedPath;
            if (path == null || !CaptureEditHistory.Supports(path) || !File.Exists(path)) return;
            try
            {
                string root = Path.GetFullPath(_settings.EffectiveCaptureFolder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (!Path.GetFullPath(path).StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                    && LibraryService.Index.Find(path) == null) return;

                document.SavedHash = CaptureEditHistory.Fingerprint(path);
                var history = CaptureEditHistory.Load(path, document.SavedHash);
                if (history != null) document.RestoreHistory(history);
            }
            catch (Exception ex) { Log.Warn("Capture edit history could not be loaded: " + ex.Message); }
        }

        private void QueueCaptureAutoSave()
        {
            if (_closing || (_doc.SavedHash == null && _doc.ProjectPath == null)) return;
            _pendingAutoSave.Add(_doc);
            if (_autoSaveTimer == null)
            {
                _autoSaveTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(650) };
                _autoSaveTimer.Tick += (s, e) => FlushCaptureAutoSaves();
            }
            _autoSaveTimer.Stop();
            _autoSaveTimer.Start();
        }

        private void FlushCaptureAutoSaves()
        {
            _autoSaveTimer?.Stop();
            foreach (var document in _pendingAutoSave.ToArray()) AutoSaveCapture(document);
        }

        private void AutoSaveCapture(EditorDocument document)
        {
            if (!_pendingAutoSave.Remove(document) || !document.Dirty || !_docs.Contains(document)) return;
            try { WriteDocument(document); }
            catch (Exception ex)
            {
                Log.Warn("Capture autosave failed: " + ex.Message);
                Flash("Autosave failed. Use Save as to keep your edits.");
                return;
            }
            document.Dirty = false;
            RefreshTabs();
            RefreshRecent(force: true);
        }

        private void WriteDocument(EditorDocument document)
        {
            if (document.ProjectPath != null)
            {
                ProjectFile.Save(document.ProjectPath, document.Image, document.Items, document.Info, document.Title,
                    document.UndoStack, document.RedoStack, preview: RenderDocument(document));
                NotifySaved(document.ProjectPath, document.Info);
            }
            if (document.SavedPath == null || document.AnimatedGifPath != null) return;
            if (document.SavedHash != null)
                document.SavedHash = CaptureEditHistory.Save(document.SavedPath, document, _settings.JpegQuality);
            else ImageFiles.Write(RenderDocument(document), document.SavedPath, _settings.JpegQuality);
            NotifySaved(document.SavedPath, document.Info);
        }
    }
}
