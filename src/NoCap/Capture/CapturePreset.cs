using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;

namespace NoCap.Capture
{
    /// <summary>A named capture setup: what to capture and what to do with it, optionally on its own hotkey.</summary>
    [DataContract]
    public sealed class CapturePreset : IExtensibleDataObject
    {
        [DataMember(Order = 1)] public string Id { get; set; }
        [DataMember(Order = 2)] public string Name { get; set; }
        [DataMember(Order = 3)] public string Action { get; set; }          // CaptureAction name
        [DataMember(Order = 4)] public int DelaySeconds { get; set; }
        [DataMember(Order = 5)] public bool IncludeCursor { get; set; }
        [DataMember(Order = 6)] public bool OpenEditor { get; set; }
        [DataMember(Order = 7)] public bool AutoSave { get; set; }
        [DataMember(Order = 8)] public bool CopyToClipboard { get; set; }
        [DataMember(Order = 9)] public string ImageFormat { get; set; }     // png, jpg, bmp; empty = as in Settings
        [DataMember(Order = 10)] public string Hotkey { get; set; }         // e.g. "Ctrl+Alt+1"; empty = none
        [DataMember(Order = 11, EmitDefaultValue = false)] public string FileNamePattern { get; set; }
        [DataMember(Order = 12, EmitDefaultValue = false)] public string SaveFolder { get; set; }
        public ExtensionDataObject ExtensionData { get; set; }

        public static CapturePreset New(string name, CaptureAction action) => new CapturePreset
        {
            Id = Guid.NewGuid().ToString("N"), Name = name, Action = action.ToString(),
            OpenEditor = true, AutoSave = true, CopyToClipboard = true, Hotkey = "",
        };

        public static CapturePreset TicketEvidence()
        {
            var preset = New("Ticket evidence", CaptureAction.Region);
            preset.ImageFormat = "png";
            preset.FileNamePattern = "Evidence {source} {date} {time}";
            preset.OpenEditor = false;
            return preset;
        }

        public CaptureAction ActionValue =>
            Enum.TryParse(Action, true, out CaptureAction a) && CapturePresets.Actions.Contains(a) ? a : CaptureAction.Region;

        public string DisplayName => string.IsNullOrWhiteSpace(Name) ? "Untitled preset" : Name.Trim();

        /// <summary>A copy of the settings with this preset's choices applied; the capture pipeline uses it for one capture.</summary>
        public AppSettings ApplyTo(AppSettings settings)
        {
            var s = settings.Clone();
            s.IncludeCursor = IncludeCursor;
            s.OpenEditor = OpenEditor;
            s.AutoSave = AutoSave;
            s.CopyToClipboard = CopyToClipboard;
            if (!string.IsNullOrWhiteSpace(ImageFormat)) s.ImageFormat = ImageFiles.Extension(ImageFormat);
            if (!string.IsNullOrWhiteSpace(FileNamePattern)) s.FileNamePattern = FileNamePattern.Trim();
            if (!string.IsNullOrWhiteSpace(SaveFolder)) s.CaptureFolder = SaveFolder.Trim();
            return s;
        }
    }

    internal static class CapturePresets
    {
        /// <summary>Capture actions a preset can run.</summary>
        public static readonly CaptureAction[] Actions =
        {
            CaptureAction.Region, CaptureAction.LastRegion, CaptureAction.FullScreen, CaptureAction.ActiveWindow,
            CaptureAction.FixedRegion, CaptureAction.DelayedRegion, CaptureAction.MultiRegion, CaptureAction.Scrolling, CaptureAction.ScrollingManual, CaptureAction.ScrollingAuto,
        };

        /// <summary>Presets a first run starts with; fixed ids so they're recognisable later.</summary>
        public static List<CapturePreset> Samples() => new List<CapturePreset>
        {
            new CapturePreset { Id = "sample-clipboard", Name = "Region to the clipboard only", Action = CaptureAction.Region.ToString(), CopyToClipboard = true, Hotkey = "" },
            new CapturePreset { Id = "sample-menu", Name = "Menu or tooltip (3 second delay)", Action = CaptureAction.DelayedRegion.ToString(), DelaySeconds = 3, AutoSave = true, CopyToClipboard = true, OpenEditor = true, Hotkey = "" },
        };

        public static string[] SaveFolders(AppSettings settings) => (settings.CapturePresets ?? new List<CapturePreset>())
            .Where(p => p.AutoSave && !string.IsNullOrWhiteSpace(p.SaveFolder))
            .Select(p => p.SaveFolder.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

        public static CapturePreset Find(AppSettings s, string id) => s.CapturePresets?.FirstOrDefault(p => p.Id == id);

        /// <summary>
        /// What already uses this key combination, as a phrase for a message ("Capture a region", "the preset
        /// \"Docs\""), or null when it's free. The action or preset being edited is left out.
        /// </summary>
        public static string FindConflict(AppSettings s, HotkeyGesture g, CaptureAction? exceptAction, string exceptPresetId)
        {
            if (g.IsEmpty) return null;
            foreach (CaptureAction a in Enum.GetValues(typeof(CaptureAction)))
            {
                if (exceptAction.HasValue && a == exceptAction.Value) continue;
                if (HotkeyGesture.TryParse(s.GetHotkey(a), out var other) && other.Equals(g)) return "\"" + HotkeyManager.Describe(a) + "\"";
            }
            foreach (var p in s.CapturePresets ?? new List<CapturePreset>())
            {
                if (p.Id == exceptPresetId || string.IsNullOrWhiteSpace(p.Hotkey)) continue;
                if (HotkeyGesture.TryParse(p.Hotkey, out var other) && other.Equals(g)) return "the preset \"" + p.DisplayName + "\"";
            }
            return null;
        }
    }
}
