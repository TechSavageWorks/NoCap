using System;
using System.Linq;
using NoCap.Editor;
using NoCap.Guides;

namespace NoCap
{
    /// <summary>
    /// Guides area: step-by-step process and tutorial documents. A guide that collects takes every capture as its
    /// next step (CapturePipeline.TakeCapture); the editor's Send to adds its picture; the tray opens the guides list.
    /// </summary>
    internal sealed partial class NoCapApp
    {
        partial void InitGuides()
        {
            GuideHost.Settings = Settings;
            GuideHost.SaveSettings = SaveSettingsSoon;
            GuideHost.Capture = () => Capture(CaptureAction.Region);
            GuideHost.IsCapturing = () => IsCapturing;
            GuideHost.Store = GuideStore.Default;

            CapturePipeline.TakeCapture = r => GuideSession.TryTake(r, Settings.GuideMarkPointer);
            EditorExtensions.Saved += (path, info) => GuideSession.ImageSaved(path);
            if (!EditorExtensions.SendTo.Any(a => a.Label == GuideSendToLabel))
                EditorExtensions.SendTo.Add(new SendToAction { Label = GuideSendToLabel, Group = "Guide", Glyph = "Step", Run = GuideHost.AddFromEditor });
            EditorExtensions.Guides = GuideHost.ForEditor(); // the editor toolbar's Guide button

            // tray: one item after Open editor ("Guides", or the collecting guide's name)
            var menu = Tray?.TrayMenu;
            if (menu == null) return;
            var item = new System.Windows.Forms.ToolStripMenuItem("Guides");
            item.Click += (s, e) =>
            {
                var collector = GuideSession.Collector;
                if (collector != null && collector.IsLoaded) { if (collector.WindowState == System.Windows.WindowState.Minimized) collector.WindowState = System.Windows.WindowState.Normal; collector.Activate(); }
                else GuideHost.ShowHome();
            };
            Tray.AddFileItem(item); // library and files group
            var record = new System.Windows.Forms.ToolStripMenuItem("Record a guide");
            record.Click += (s, e) =>
            {
                if (GuideRecordingSession.Active) { var _ = GuideRecordingSession.FinishAsync(); }
                else GuideHost.Record();
            };
            Tray.AddFileItem(record);
            menu.Opening += (s, e) =>
            {
                var c = GuideSession.Collector;
                record.Text = GuideRecordingSession.Active ? "Finish recording the guide" : "Record a guide";
                item.Text = c != null ? "Guide: " + Trim(c.Guide.DisplayTitle) + " (" + c.Guide.Steps.Count + (c.Guide.Steps.Count == 1 ? " step)" : " steps)") : "Guides";
            };
        }

        internal const string GuideSendToLabel = "Add as a guide step";

        private static string Trim(string s) => s.Length > 32 ? s.Substring(0, 31) + "…" : s;
    }
}
