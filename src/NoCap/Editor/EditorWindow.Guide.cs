using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using NoCap.Ui;

namespace NoCap.Editor
{
    /// <summary>
    /// The toolbar's Guide button: puts the picture into a step-by-step guide (the guide builder) without leaving the
    /// editor. Add it as the open guide's next step, start a new guide with it, or open the guides list.
    /// </summary>
    internal sealed partial class EditorWindow
    {
        private Button _guideButton;

        internal bool GuideButtonShown => _guideButton != null && _guideButton.Visibility == Visibility.Visible;

        /// <summary>One line of the Guide menu: a header (Run null, Header true), a separator (Label null) or an item.</summary>
        internal sealed class GuideMenuEntry
        {
            public string Label;
            public Action Run;
            public string Icon;
            public bool Header;
            public string TemplateId;   // set on a "start from this template" item
        }

        private Button MakeGuideButton()
        {
            Button guide = null;
            guide = new Button { Content = Icons.WithText(Icons.Step, "Guide"), ToolTip = "Make this picture a step in a step-by-step guide", Margin = new Thickness(2, 0, 6, 0) };
            guide.Click += (s, e) => ShowGuideMenu(MenuAnchor(guide));
            AutomationName(guide, "Guide");
            _menuIcons[guide] = Icons.Step;
            if (EditorExtensions.Guides == null) guide.Visibility = Visibility.Collapsed;
            _guideButton = guide;
            return guide;
        }

        /// <summary>What the Guide menu shows now (the menu and the self-test both use this).</summary>
        internal List<GuideMenuEntry> GuideMenuEntries()
        {
            var list = new List<GuideMenuEntry>();
            var g = EditorExtensions.Guides;
            if (g == null) return list;
            EditorGuideTarget target = null;
            try { target = g.Target?.Invoke(); } catch (Exception ex) { Log.Warn("Guide target failed: " + ex.Message); }
            if (target != null)
            {
                string title = target.Title.Length > 40 ? target.Title.Substring(0, 39) + "…" : target.Title;
                list.Add(new GuideMenuEntry { Label = title + " (" + target.Steps + (target.Steps == 1 ? " step)" : " steps)"), Header = true });
                list.Add(new GuideMenuEntry { Label = "Add as step " + (target.Steps + 1), Icon = Icons.Step, Run = () => AddToOpenGuide() });
                list.Add(new GuideMenuEntry { Label = "Show the guide", Icon = EditorIcons.Library, Run = () => g.ShowTarget?.Invoke() });
                list.Add(new GuideMenuEntry
                {
                    Label = target.Collecting ? "Stop adding new captures as steps" : "Add every new capture as a step",
                    Icon = Icons.Camera,
                    Run = () => { g.SetCollecting?.Invoke(!target.Collecting); Flash(target.Collecting ? "New captures go the usual way again" : "New captures become steps of " + title); },
                });
                if (g.Record != null && !(g.Recording?.Invoke() ?? false))
                    list.Add(new GuideMenuEntry { Label = "Record more steps into this guide", Icon = Icons.Camera, Run = () => RunGuide(() => g.Record(true, this)) });
                list.Add(new GuideMenuEntry());
            }
            if (g.Record != null)
            {
                bool recording = g.Recording?.Invoke() ?? false;
                list.Add(recording
                    ? new GuideMenuEntry { Label = "Finish recording the guide", Icon = Icons.Camera, Run = () => RunGuide(() => g.FinishRecording?.Invoke()) }
                    : new GuideMenuEntry { Label = "Record a guide (do the task, NoCap writes the steps)", Icon = Icons.Camera, Run = () => RunGuide(() => g.Record(false, this)) });
            }
            list.Add(new GuideMenuEntry { Label = "Start a new guide with this picture", Icon = Icons.Step, Run = () => RunGuide(() => g.NewGuideWith?.Invoke(BuildContext())) });
            List<EditorGuideTemplate> templates = null;
            try { templates = g.Templates?.Invoke(); } catch (Exception ex) { Log.Warn("Guide templates failed: " + ex.Message); }
            if (templates != null && templates.Count > 0 && g.FromTemplate != null)
            {
                list.Add(new GuideMenuEntry { Label = "Start from a template with this picture", Header = true });
                foreach (var t in templates)
                {
                    var id = t.Id;
                    string name = t.Title.Length > 40 ? t.Title.Substring(0, 39) + "…" : t.Title;
                    list.Add(new GuideMenuEntry { Label = name + (t.BuiltIn ? "" : " (yours)"), Icon = EditorIcons.Library, Run = () => RunGuide(() => g.FromTemplate(id, BuildContext())), TemplateId = id });
                }
                list.Add(new GuideMenuEntry());
            }
            list.Add(new GuideMenuEntry { Label = "All guides and templates...", Icon = Icons.Folder, Run = () => RunGuide(() => g.ShowAll?.Invoke()) });
            return list;
        }

        private void ShowGuideMenu(UIElement anchor)
        {
            var m = new PopupMenu(anchor);
            foreach (var e in GuideMenuEntries())
            {
                if (e.Header) m.Header(e.Label);
                else if (e.Label == null) m.Separator();
                else m.Item(e.Label, e.Run, e.Icon);
            }
            m.Show();
        }

        /// <summary>Adds the finished picture as the open guide's next step; the editor stays in front. Returns the step's number, or 0.</summary>
        internal int AddToOpenGuide()
        {
            var g = EditorExtensions.Guides;
            if (g?.AddStep == null) return 0;
            int n = 0;
            RunGuide(() => n = g.AddStep(BuildContext()));
            Flash(n > 0 ? "Added as step " + n + " of the guide" : "No guide is open. Start a new guide with this picture instead.");
            return n;
        }

        private void RunGuide(Action a)
        {
            try { a(); }
            catch (Exception ex) { Log.Error("Guide action failed", ex); NcDialog.Error(this, "Couldn't add to the guide", "The image is still here; nothing was lost.", ex); }
        }
    }
}
