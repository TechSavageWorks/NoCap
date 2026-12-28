using System;
using System.Collections.Generic;
using System.Linq;
using NoCap.Capture;

namespace NoCap
{
    /// <summary>Capture modes area: open-image actions, capture presets and their hotkeys.</summary>
    internal sealed partial class NoCapApp
    {
        partial void InitCaptureModes()
        {
            ActionHandlers[CaptureAction.OpenFile] = () => CaptureModes.OpenFiles(this);
            ActionHandlers[CaptureAction.OpenClipboard] = () => CaptureModes.OpenClipboard(this);
            if (_hotkeys != null)
            {
                _hotkeys.PresetPressed -= OnPresetHotkey;
                _hotkeys.PresetPressed += OnPresetHotkey;
            }
        }

        private void OnPresetHotkey(string presetId)
        {
            var preset = CapturePresets.Find(Settings, presetId);
            if (preset != null) RunPreset(preset);
        }

        /// <summary>Takes a capture the way the preset says (its action, delay, pointer, save, copy, editor and format).</summary>
        public void RunPreset(CapturePreset preset)
        {
            if (preset == null) return;
            var action = preset.ActionValue;
            Log.Info("Running preset \"" + preset.DisplayName + "\" (" + action + ")");
            if (ActionHandlers.TryGetValue(action, out var handler)) { handler(); return; }
            _pipeline?.Run(action, Math.Max(0, Math.Min(60, preset.DelaySeconds)), preset);
        }

        /// <summary>Why each preset hotkey couldn't be registered, from the last registration, keyed by preset id.</summary>
        public Dictionary<string, string> PresetHotkeyFailures => _hotkeys?.PresetFailures ?? new Dictionary<string, string>();

        private List<string> PresetHotkeyProblems() =>
            PresetHotkeyFailures.Select(f => "Preset \"" + (CapturePresets.Find(Settings, f.Key)?.DisplayName ?? f.Key) + "\": " + f.Value).ToList();
    }
}
