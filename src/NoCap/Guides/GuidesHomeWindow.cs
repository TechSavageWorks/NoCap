using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using NoCap.Editor;
using NoCap.Themes;
using NoCap.Ui;

namespace NoCap.Guides
{
    /// <summary>What guide windows need from the app (set by NoCapApp.InitGuides, or by the self-test).</summary>
    internal static class GuideHost
    {
        public static AppSettings Settings { get; set; }
        public static Action SaveSettings { get; set; } = () => { };
        public static Action Capture { get; set; }
        public static Func<bool> IsCapturing { get; set; } = () => false;
        public static GuideStore Store { get; set; } = GuideStore.Default;

        /// <summary>Opens a guide (or brings its window forward). collect: new captures become its steps.</summary>
        public static GuideWindow Open(Guide g, bool collect)
        {
            var open = GuideSession.Windows.FirstOrDefault(w => w.Guide.Id == g.Id && w.IsLoaded);
            if (open == null)
            {
                open = new GuideWindow(g, Store, Settings, SaveSettings, Capture, IsCapturing);
                open.Show();
            }
            if (open.WindowState == WindowState.Minimized) open.WindowState = WindowState.Normal;
            open.Activate();
            if (collect) GuideSession.SetCollector(open, true);
            return open;
        }

        /// <summary>Starts a new, empty guide that collects captures straight away.</summary>
        public static GuideWindow NewGuide()
        {
            try { return Open(Store.Create(), collect: true); }
            catch (Exception ex) { Log.Error("New guide failed", ex); NcDialog.Error(null, "Couldn't start a guide", "NoCap couldn't create the guide's folder.", ex); return null; }
        }

        /// <summary>Starts a guide from a template (its steps, text and any pictures), collecting captures.</summary>
        public static GuideWindow FromTemplate(Guide template)
        {
            try
            {
                var g = Store.Copy(template, asTemplate: false, keepImages: true, title: template.Title.EndsWith(" template", StringComparison.OrdinalIgnoreCase) ? template.Title.Substring(0, template.Title.Length - 9) : template.Title);
                return Open(g, collect: true);
            }
            catch (Exception ex) { Log.Error("Guide from template failed", ex); NcDialog.Error(null, "Couldn't start from the template", "The details below are also in the log.", ex); return null; }
        }

        public static void ShowHome() => GuidesHomeWindow.ShowFor();

        /// <summary>Records a new guide from what you do (the recorder bar's Finish opens it). <paramref name="hide"/> is minimised meanwhile.</summary>
        public static bool Record(Window hide = null) => GuideRecordingSession.Start(null, hide);

        /// <summary>Every template to start from: NoCap's own first, then the ones you saved.</summary>
        public static List<Guide> Templates()
        {
            var list = GuideStarterTemplates.All();
            try { list.AddRange(Store.List(templates: true)); }
            catch (Exception ex) { Log.Warn("Listing guide templates failed: " + ex.Message); }
            return list;
        }

        /// <summary>Puts an editable copy of a built-in template among your own templates.</summary>
        public static Guide CopyToMyTemplates(Guide template)
        {
            try { return Store.Copy(template, asTemplate: true, keepImages: false, title: template.Title + " (my copy)"); }
            catch (Exception ex) { Log.Error("Copy template failed", ex); NcDialog.Error(null, "Couldn't copy the template", "The details below are also in the log.", ex); return null; }
        }

        /// <summary>Starts a guide from a template with the editor's picture in its first step. It collects, so the next captures fill the next steps.</summary>
        public static GuideWindow FromTemplateWithPicture(Guide template, EditorContext ctx)
        {
            var w = FromTemplate(template);
            if (w == null || ctx?.Image == null) return w;
            w.AddCapture(ctx.Image, null, SourceOf(ctx));
            Bring(w);
            return w;
        }

        /// <summary>Editor Send to: adds the finished picture as the next step of the open guide, or starts a guide with it.</summary>
        public static void AddFromEditor(EditorContext ctx)
        {
            if (ctx?.Image == null) return;
            var w = GuideSession.Target ?? NewGuide();
            if (w == null) return;
            w.AddCapture(ctx.Image, null, SourceOf(ctx));
            Bring(w);
        }

        private static string SourceOf(EditorContext ctx) =>
            ctx.Info != null ? (!string.IsNullOrWhiteSpace(ctx.Info.Source) ? ctx.Info.Source : ctx.Info.WindowTitle) : ctx.Title;

        private static void Bring(Window w)
        {
            if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
            w.Activate();
        }

        /// <summary>The editor toolbar's Guide button: what it can do with the guide builder.</summary>
        public static EditorGuides ForEditor() => new EditorGuides
        {
            Target = () =>
            {
                var w = GuideSession.Target;
                return w == null ? null : new EditorGuideTarget { Title = w.Guide.DisplayTitle, Steps = w.Guide.Steps.Count, Collecting = w.Collecting };
            },
            AddStep = AddStepFromEditor,
            NewGuideWith = ctx => NewGuideFromEditor(ctx),
            ShowTarget = () => { var w = GuideSession.Target; if (w != null) Bring(w); else ShowHome(); },
            SetCollecting = on => { var w = GuideSession.Target; if (w != null) GuideSession.SetCollector(w, on); },
            ShowAll = ShowHome,
            Templates = () => Templates().Select(t => new EditorGuideTemplate { Id = t.Id, Title = t.DisplayTitle, BuiltIn = GuideStarterTemplates.IsBuiltIn(t) }).ToList(),
            FromTemplate = (id, ctx) =>
            {
                var t = Templates().FirstOrDefault(x => x.Id == id);
                if (t != null) FromTemplateWithPicture(t, ctx);
            },
            Record = (intoOpen, hide) => GuideRecordingSession.Start(intoOpen ? GuideSession.Target : null, hide),
            Recording = () => GuideRecordingSession.Active,
            FinishRecording = () => { var _ = GuideRecordingSession.FinishAsync(); },
        };

        /// <summary>Adds the editor's picture as the open guide's next step without taking the editor's place; the step's number, or 0.</summary>
        public static int AddStepFromEditor(EditorContext ctx)
        {
            var w = GuideSession.Target;
            if (ctx?.Image == null || w == null) return 0;
            w.AddCapture(ctx.Image, null, SourceOf(ctx));
            return w.Guide.Steps.Count;
        }

        /// <summary>A new guide whose first step is the editor's picture. It doesn't collect: later captures still go the usual way.</summary>
        public static GuideWindow NewGuideFromEditor(EditorContext ctx)
        {
            if (ctx?.Image == null) return null;
            GuideWindow w;
            try { w = Open(Store.Create(), collect: false); }
            catch (Exception ex) { Log.Error("New guide failed", ex); NcDialog.Error(null, "Couldn't start a guide", "NoCap couldn't create the guide's folder.", ex); return null; }
            w.AddCapture(ctx.Image, null, SourceOf(ctx));
            Bring(w);
            return w;
        }
    }

    /// <summary>Every guide and template: start a new guide, open one, start from a template, delete.</summary>
    internal sealed class GuidesHomeWindow : Window
    {
        public static GuidesHomeWindow Instance { get; private set; }

        private readonly StackPanel _guides = new StackPanel();
        private readonly StackPanel _templates = new StackPanel();

        public static GuidesHomeWindow ShowFor()
        {
            if (Instance != null && Instance.IsLoaded)
            {
                if (Instance.WindowState == WindowState.Minimized) Instance.WindowState = WindowState.Normal;
                Instance.Refresh();
                Instance.Activate();
                return Instance;
            }
            try
            {
                var w = new GuidesHomeWindow();
                w.Show();
                w.Activate();
                return w;
            }
            catch (Exception ex) { Log.Error("Guides window failed", ex); NcDialog.Error(null, "Couldn't open guides", "The details below are also in the log.", ex); return null; }
        }

        public GuidesHomeWindow()
        {
            Instance = this;
            Title = "NoCap guides";
            Style = (Style)Application.Current.Resources["NcWindow"];
            Icon = AppIcons.WindowIcon;
            Width = 880; Height = 640; MinWidth = 640; MinHeight = 420;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;

            var root = new DockPanel { Margin = new Thickness(20) };
            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 16) };
            var newGuide = new Button { Content = "New guide", Style = (Style)Application.Current.Resources["Nc.Primary"], VerticalAlignment = VerticalAlignment.Top };
            newGuide.ToolTip = "Start an empty guide. Every capture you take while it's open becomes the next step.";
            newGuide.Click += (s, e) => GuideHost.NewGuide();
            var record = new Button { Content = "Record a guide", Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Top };
            record.ToolTip = "Record what you do: each click, what you type, shortcuts and apps you open or close become numbered steps with pictures.";
            record.Click += (s, e) => GuideHost.Record(this);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
            buttons.Children.Add(record);
            buttons.Children.Add(newGuide);
            DockPanel.SetDock(buttons, Dock.Right);
            head.Children.Add(buttons);
            var intro = new StackPanel();
            intro.Children.Add(new TextBlock { Text = "Guides", Style = (Style)Application.Current.Resources["Nc.Heading"], FontSize = 20 });
            intro.Children.Add(new TextBlock { Text = "Step-by-step runbooks and tutorials. Start a guide, then capture as usual: each capture becomes the next numbered step. Or press Record a guide and just do the task: NoCap writes the steps for you. Export to PDF, Word, an interactive checklist page or Markdown, in an engineering or a client-facing version.", Style = (Style)Application.Current.Resources["Nc.Muted"], Margin = new Thickness(0, 4, 16, 0) });
            head.Children.Add(intro);
            DockPanel.SetDock(head, Dock.Top);
            root.Children.Add(head);

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
            grid.Children.Add(Card("Your guides", _guides));
            var t = Card("Templates", _templates);
            Grid.SetColumn(t, 2);
            grid.Children.Add(t);
            root.Children.Add(grid);
            Content = root;

            Refresh();
            Action changed = () => { if (IsLoaded) Refresh(); };
            GuideSession.Changed += changed;
            Activated += (s, e) => Refresh();
            Loaded += (s, e) => ThemeManager.ApplyTitleBar(this);
            Closed += (s, e) => { GuideSession.Changed -= changed; if (Instance == this) Instance = null; };
        }

        public int GuideCount => _guides.Children.OfType<Border>().Count();
        /// <summary>Your own templates listed (not the built-in ones).</summary>
        public int TemplateCount => _templates.Children.OfType<Border>().Count(b => !(b.Tag is string tag && tag == BuiltInTag));
        /// <summary>Built-in templates listed.</summary>
        public int BuiltInTemplateCount => _templates.Children.OfType<Border>().Count(b => b.Tag is string tag && tag == BuiltInTag);
        private const string BuiltInTag = "builtin";

        private static Border Card(string title, StackPanel list)
        {
            var card = new Border { Style = (Style)Application.Current.Resources["Nc.Card"] };
            var dock = new DockPanel();
            var h = new TextBlock { Text = title, Style = (Style)Application.Current.Resources["Nc.Heading"], Margin = new Thickness(0, 0, 0, 10) };
            DockPanel.SetDock(h, Dock.Top);
            dock.Children.Add(h);
            dock.Children.Add(new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            card.Child = dock;
            return card;
        }

        public void Refresh()
        {
            var store = GuideHost.Store;
            _guides.Children.Clear();
            _templates.Children.Clear();
            var guides = store.List(templates: false);
            var templates = store.List(templates: true);
            foreach (var g in guides)
            {
                var guide = g;
                bool collecting = GuideSession.Collector?.Guide.Id == g.Id;
                _guides.Children.Add(Row(g, (collecting ? "Adding captures · " : "") + StepCount(g) + " · edited " + When(g.Modified),
                    ("Open", "Open " + g.DisplayTitle, () => GuideHost.Open(guide, collect: false), true),
                    ("Delete", "Delete " + g.DisplayTitle, () => Delete(guide), false)));
            }
            _templates.Children.Add(SubHeading("Your templates", first: true));
            foreach (var t in templates)
            {
                var template = t;
                _templates.Children.Add(Row(t, StepCount(t),
                    ("Use", "Start a guide from " + t.DisplayTitle, () => GuideHost.FromTemplate(template), true),
                    ("Delete", "Delete the template " + t.DisplayTitle, () => Delete(template), false)));
            }
            if (templates.Count == 0) _templates.Children.Add(Muted("None yet. In a guide, More > Save as template keeps its steps for next time, with client details swapped for placeholders."));
            _templates.Children.Add(SubHeading("Built into NoCap", first: false));
            foreach (var t in GuideStarterTemplates.All())
            {
                var template = t;
                var row = Row(t, StepCount(t) + " · " + t.Summary,
                    ("Use", "Start a guide from " + t.DisplayTitle, () => GuideHost.FromTemplate(template), true),
                    ("Copy", "Copy " + t.DisplayTitle + " to your templates to change it", () => { if (GuideHost.CopyToMyTemplates(template) != null) Refresh(); }, false));
                row.ToolTip = t.Summary;
                row.Tag = BuiltInTag;
                _templates.Children.Add(row);
            }
            if (guides.Count == 0) _guides.Children.Add(Muted("No guides yet. Press New guide, then capture each step as you work, or start from a template."));
        }

        private static TextBlock SubHeading(string text, bool first)
        {
            var t = new TextBlock { Text = text, FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, first ? 0 : 12, 0, 6) };
            t.SetResourceReference(TextBlock.ForegroundProperty, "Nc.TextMuted");
            return t;
        }

        private static TextBlock Muted(string text) => new TextBlock { Text = text, Style = (Style)Application.Current.Resources["Nc.Muted"] };

        private static string StepCount(Guide g) => g.Steps.Count == 1 ? "1 step" : g.Steps.Count + " steps";

        private static string When(string iso) =>
            DateTime.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var t)
                ? t.ToLocalTime().ToString("d MMM yyyy HH:mm", CultureInfo.CurrentCulture) : "";

        private Border Row(Guide g, string sub, params (string Label, string Name, Action Run, bool Primary)[] actions)
        {
            var dock = new DockPanel();
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            foreach (var a in actions)
            {
                var b = new Button { Content = a.Label, MinWidth = 0, Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(12, 0, 12, 0) };
                if (a.Primary) b.Style = (Style)Application.Current.Resources["Nc.Primary"];
                b.MinWidth = 0;
                AutomationProperties.SetName(b, a.Name);
                var run = a.Run;
                b.Click += (s, e) => run();
                buttons.Children.Add(b);
            }
            DockPanel.SetDock(buttons, Dock.Right);
            dock.Children.Add(buttons);
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = g.DisplayTitle, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            var st = new TextBlock { Text = sub, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
            st.SetResourceReference(TextBlock.ForegroundProperty, "Nc.TextMuted");
            text.Children.Add(st);
            dock.Children.Add(text);
            var row = new Border { Child = dock, Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 0, 0, 6), CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1) };
            row.SetResourceReference(Border.BackgroundProperty, "Nc.Raised");
            row.SetResourceReference(Border.BorderBrushProperty, "Nc.Line");
            return row;
        }

        private void Delete(Guide g)
        {
            string what = g.IsTemplate ? "template" : "guide";
            if (NcDialog.Ask(this, "Delete this " + what + "?", "\"" + g.DisplayTitle + "\" and its pictures are deleted. Files you exported stay where they are.", null, "Delete", "Cancel", true, DialogKind.Confirm) != true) return;
            try
            {
                var open = GuideSession.Windows.FirstOrDefault(w => w.Guide.Id == g.Id);
                if (open != null) { open.Close(); if (open.IsVisible) return; }
                GuideHost.Store.Delete(g);
            }
            catch (Exception ex) { NcDialog.Error(this, "Couldn't delete it", GuideHost.Store.FolderFor(g), ex); }
            Refresh();
        }
    }
}
