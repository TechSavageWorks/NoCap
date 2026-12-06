using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using NoCap.Guides;
using NoCap.Themes;

namespace NoCap
{
    // v0.1.48: the guide recorder (Guides/GuideRecorder.cs): record clicks, typing, shortcuts and apps, then write the steps.
    internal static partial class SelfTest
    {
        private static void TestGuideRecorder(AppSettings settings)
        {
            string work = WorkDir("guide-recorder");
            var store = new GuideStore(Path.Combine(work, "Guides"), Path.Combine(work, "GuideTemplates"));
            var oldStore = GuideHost.Store;
            GuideHost.Store = store;
            try
            {
                TestGuideStepWriter();
                TestGuideRecorderAttach(store, work);
                TestGuideRecorderLive(store);
            }
            finally
            {
                GuideHost.Store = oldStore;
                GuideRecordingSession.IncludeOwnWindows = false;
                if (GuideRecordingSession.Active) GuideRecordingSession.Cancel(ask: false);
            }
        }

        private static RecordedAction Act(RecordedKind kind, double atSeconds, string element = "", string type = "", string text = "", int x = 100, int y = 80, string app = "Notepad", int pid = 42) =>
            new RecordedAction
            {
                Kind = kind, At = new DateTime(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc).AddSeconds(atSeconds), Element = element, ElementType = type, Text = text,
                Point = new System.Drawing.Point(x, y), App = app, Process = app.ToLowerInvariant(), ProcessId = pid, Window = "Untitled - " + app,
            };

        private static void TestGuideStepWriter()
        {
            var save = Act(RecordedKind.Click, 0, "Save", "button");
            var steps = GuideStepWriter.Build(new List<RecordedAction> { save });
            Check(steps.Count == 1 && steps[0].Step.Title == "Click Save" && steps[0].Step.Text == "Click the Save button in Notepad." && steps[0].Marks.Count == 1,
                "a click on a button: \"Click Save\" / \"Click the Save button in Notepad.\" with one marker (" + steps.FirstOrDefault()?.Step.Text + ")");
            Check(steps[0].Step.Source == "Notepad - Untitled - Notepad", "the step's source names the app and its window");

            steps = GuideStepWriter.Build(new List<RecordedAction> { Act(RecordedKind.Click, 0, "Report.docx", "list item"), Act(RecordedKind.Click, 0.2, "Report.docx", "list item", x: 101) });
            Check(steps.Count == 1 && steps[0].Step.Title == "Double-click Report.docx", "two quick clicks on the same spot are one double-click step (" + string.Join(" | ", steps.Select(s => s.Step.Title)) + ")");
            steps = GuideStepWriter.Build(new List<RecordedAction> { Act(RecordedKind.Click, 0, "Report.docx", "list item"), Act(RecordedKind.Click, 2, "Report.docx", "list item") });
            Check(steps.Count == 2 && steps[0].Step.Title == "Select Report.docx", "two clicks seconds apart stay two steps, and an item reads \"Select\"");
            steps = GuideStepWriter.Build(new List<RecordedAction> { Act(RecordedKind.Click, 0, "Save As…", "menu item"), Act(RecordedKind.RightClick, 1, "Desktop", "list item") });
            Check(steps[0].Step.Title == "Choose Save As…" && steps[1].Step.Title == "Right-click Desktop" && steps[1].Step.Text.Contains("A menu opens"), "menu items read \"Choose\", right-clicks say a menu opens");
            steps = GuideStepWriter.Build(new List<RecordedAction> { Act(RecordedKind.Click, 0) });
            Check(steps[0].Step.Title == "Click the marked spot" && steps[0].Step.Text == "Click the marked spot in Notepad.", "a click on something without a name points at the marker");

            var typed = Act(RecordedKind.Type, 0, "File name", "box", "report.docx");
            typed.EndKey = "Enter";
            steps = GuideStepWriter.Build(new List<RecordedAction> { typed });
            Check(steps[0].Step.Title == "Type “report.docx”" && steps[0].Step.Text == "Type “report.docx” in the File name box in Notepad, then press Enter.",
                "typing: \"Type “report.docx” in the File name box in Notepad, then press Enter.\" (" + steps[0].Step.Text + ")");
            var secret = Act(RecordedKind.Type, 0, "Password", "box", "hunter2");
            secret.Secret = true;
            steps = GuideStepWriter.Build(new List<RecordedAction> { secret });
            var all = steps[0].Step.Title + steps[0].Step.Text + steps[0].Step.Command + steps[0].Step.EngineerNote;
            Check(steps[0].Step.Title == "Type your password" && !all.Contains("hunter2"), "a password box never shows what was typed, only \"Type your password\"");
            steps = GuideStepWriter.Build(new List<RecordedAction> { Act(RecordedKind.Type, 0, "Notes", "box", "") });
            Check(steps[0].Step.Title == "Type your text", "with typing left out the step says \"Type your text\"");
            string longText = "Get-ADComputer -Filter * | Select-Object Name, OperatingSystem, LastLogonDate";
            steps = GuideStepWriter.Build(new List<RecordedAction> { Act(RecordedKind.Type, 0, "", "", longText) });
            Check(steps[0].Step.Title == "Type the text below" && steps[0].Step.Command == longText && !steps[0].Step.CommandEngineerOnly, "long typing goes in the step's copyable command block, shown in both versions");

            var keys = Act(RecordedKind.Keys, 0, text: "Ctrl+S");
            var down = Act(RecordedKind.Keys, 1, text: "Down"); down.Count = 3;
            steps = GuideStepWriter.Build(new List<RecordedAction> { keys, down });
            Check(steps[0].Step.Title == "Press Ctrl+S" && steps[0].Step.Text == "Press Ctrl+S in Notepad." && steps[1].Step.Title == "Press Down 3 times" && steps[0].Marks.Count == 0, "shortcuts and repeated keys: \"Press Ctrl+S\", \"Press Down 3 times\"");

            var alt = Act(RecordedKind.Keys, 0, text: "Alt+Tab");
            var sw = Act(RecordedKind.Switched, 0.4, app: "Excel", pid: 7); sw.Window = "Budget.xlsx - Excel";
            steps = GuideStepWriter.Build(new List<RecordedAction> { alt, sw });
            Check(steps.Count == 1 && steps[0].Step.Title == "Switch to Excel" && steps[0].Step.Text == "Switch to Excel (Budget.xlsx - Excel) with Alt+Tab.", "Alt+Tab and the switch it made are one step (" + string.Join(" | ", steps.Select(s => s.Step.Text)) + ")");

            var close = Act(RecordedKind.Click, 0, "Close", "button");
            var closed = Act(RecordedKind.AppClosed, 1.5);
            steps = GuideStepWriter.Build(new List<RecordedAction> { close, closed });
            Check(steps.Count == 1 && steps[0].Step.Text == "Click the Close button in Notepad. Notepad closes.", "a click that closed the app says so instead of a separate step");
            steps = GuideStepWriter.Build(new List<RecordedAction> { Act(RecordedKind.AppClosed, 0) });
            Check(steps.Count == 1 && steps[0].Step.Title == "Close Notepad", "an app closed some other way is its own step");
            var opened = Act(RecordedKind.AppOpened, 0); opened.Window = "Untitled - Notepad";
            steps = GuideStepWriter.Build(new List<RecordedAction> { opened });
            Check(steps[0].Step.Title == "Notepad opens" && steps[0].Step.Text == "Notepad opens (Untitled - Notepad).", "an app that opened: \"Notepad opens\"");

            var s1 = Act(RecordedKind.Scroll, 0); s1.Count = -1;
            var s2 = Act(RecordedKind.Scroll, 0.5); s2.Count = -2;
            steps = GuideStepWriter.Build(new List<RecordedAction> { s1, s2 });
            Check(steps.Count == 1 && steps[0].Step.Title == "Scroll down", "scrolling in a row is one \"Scroll down\" step");
            var drag = Act(RecordedKind.Drag, 0, "Report.docx", "list item"); drag.End = new System.Drawing.Point(400, 300);
            steps = GuideStepWriter.Build(new List<RecordedAction> { drag });
            Check(steps[0].Step.Title == "Drag Report.docx" && steps[0].Marks.Count == 2, "a drag marks where it started and ended");

            Check(GuideStepWriter.TitleFor(new List<RecordedAction> { Act(RecordedKind.Click, 0), Act(RecordedKind.Click, 1), Act(RecordedKind.Click, 2, app: "Excel") }) == "Recorded steps in Notepad and Excel"
                && GuideStepWriter.TitleFor(new List<RecordedAction>()) == "Recorded steps", "a recorded guide is titled from the apps used most");
            Check(GuideStepWriter.KeyName(0x0D) == "Enter" && GuideStepWriter.KeyName(0x74) == "F5" && GuideStepWriter.KeyName(0x22) == "Page Down" && GuideStepWriter.KeyName(0x53) == "S", "key names as people say them");
            Check(GuideStepWriter.Unnamed(0xFF) && GuideStepWriter.Unnamed(0xAD) && !GuideStepWriter.Unnamed(0x0D) && !GuideStepWriter.Unnamed(0x6B),
                "vendor and media keys (0xFF) are left out instead of \"Press Key FF\"");
            steps = GuideStepWriter.Build(new List<RecordedAction> { Act(RecordedKind.Click, 0, "0", ""), Act(RecordedKind.Click, 5, "7", "button") });
            Check(steps[0].Step.Title == "Click the marked spot" && steps[1].Step.Title == "Click 7",
                "a bare number from an unnamed part reads \"the marked spot\", a named button keeps it (" + string.Join(" | ", steps.Select(x => x.Step.Title)) + ")");
            Check(GuideRecorder.FriendlyApp("explorer", "Windows Explorer") == "File Explorer" && GuideRecorder.FriendlyApp("notepad", "Notepad") == "Notepad" && GuideRecorder.FriendlyApp("tool", "") == "tool",
                "apps go by the name people know");
        }

        private static void TestGuideRecorderAttach(GuideStore store, string work)
        {
            string png = Path.Combine(work, "shot.png");
            Save(SampleImage(300, 200), png);
            var g = store.Create("Attach test");
            var rs = new RecordedStep { Step = new GuideStep { Title = "Click Save" }, Image = png, ImageBounds = new System.Drawing.Rectangle(1000, 500, 300, 200) };
            rs.Marks.Add(new System.Drawing.Point(1050, 560));
            rs.Marks.Add(new System.Drawing.Point(10, 10)); // outside the picture
            GuideRecordingSession.Attach(store, g, rs);
            var s = g.Steps.Single();
            Check(s.HasImage && File.Exists(store.ImagePath(g, s)) && s.Markers.Count == 1 && s.Markers[0].X == 50 && s.Markers[0].Y == 60,
                "a recorded step's picture is copied into the guide and its marker moved into picture pixels (outside points dropped)");
            store.Delete(g);
        }

        /// <summary>Records a real session against a window of our own: clicks, typing, a password box, a shortcut, a click on the bar.</summary>
        private static void TestGuideRecorderLive(GuideStore store)
        {
            var save = new Button { Content = "Save report", Margin = new Thickness(12), Height = 36 };
            var name = new TextBox { Margin = new Thickness(12), Height = 30 };
            AutomationProperties.SetName(name, "File name");
            var pass = new PasswordBox { Margin = new Thickness(12), Height = 30 };
            AutomationProperties.SetName(pass, "Password");
            var panel = new StackPanel();
            panel.Children.Add(save); panel.Children.Add(name); panel.Children.Add(pass);
            var win = new Window { Title = "Recorder test form", Width = 460, Height = 260, Content = panel, Topmost = true, WindowStartupLocation = WindowStartupLocation.Manual, Left = 260, Top = 220 };
            win.Show(); win.Activate(); Pump();
            GuideWindow result = null;
            try
            {
                CloseScreenSnipping(); win.Activate(); Pump();
                if (DragCovered(ScreenCentre(save), win, "the test form's Save button")) return;
                GuideRecordingSession.IncludeOwnWindows = true;
                GuideRecordingSession.Quiet = true;
                Check(GuideRecordingSession.Start(), "Record a guide starts recording");
                var rec = GuideRecordingSession.Recorder;
                var bar = GuideRecordingSession.Bar;
                Pump();
                Check(GuideRecordingSession.Active && rec != null && bar != null && bar.IsVisible && bar.Topmost, "the recorder bar is on screen, on top, while recording");
                if (rec == null) return;
                Check(rec.Hooked, "the recorder's mouse and keyboard hooks are set while recording");
                Check(!GuideRecordingSession.Start(), "a second Record while recording doesn't start another");
                string folder = rec.Folder;
                var barPoint = bar.PointToScreen(new Point(30, bar.ActualHeight / 2));
                // screen points are worked out here: the input thread can't touch WPF elements
                Point savePoint = ScreenCentre(save), namePoint = ScreenCentre(name), passPoint = ScreenCentre(pass);

                RunInput(() =>
                {
                    ClickAt(savePoint); Thread.Sleep(700);
                    ClickAt(namePoint); Thread.Sleep(300);
                    foreach (ushort vk in new ushort[] { 0x48, 0x45, 0x4C, 0x4C, 0x4F }) { DoKey(vk); Thread.Sleep(40); }
                    DoKey(0x0D); Thread.Sleep(300);
                    ClickAt(passPoint); Thread.Sleep(300);
                    foreach (ushort vk in new ushort[] { 0x53, 0x33, 0x43, 0x52, 0x45, 0x54 }) { DoKey(vk); Thread.Sleep(40); }
                    Thread.Sleep(GuideRecorder.TypingIdleMs + 600);
                    KeyWithCtrl(0x53); Thread.Sleep(300);
                    ClickAt(barPoint); Thread.Sleep(300); // the bar itself is never recorded
                });
                Check(pass.Password == "s3cret" && name.Text == "hello", "the typing reached the form (\"" + name.Text + "\")");
                Check(rec.Count >= 6, "the recorder counted the actions (" + rec.Count + ")");
                Check(bar.StatusText.Contains(rec.Count + " actions"), "the bar shows how many actions were recorded (" + bar.StatusText + ")");

                var finish = GuideRecordingSession.FinishAsync();
                Wait(finish, 30000);
                result = finish.Result;
                Pump();
                Check(!GuideRecordingSession.Active && !bar.IsVisible, "Finish stops recording and closes the bar");
                Check(!Directory.Exists(folder), "the recording's own picture folder is deleted once the guide has its copies");
                Check(result != null, "Finish opens the recorded guide");
                if (result == null) return;
                var titles = result.Guide.Steps.Select(s => s.Title).ToList();
                Line("  info recorded steps: " + string.Join(" | ", titles));
                Check(titles.Contains("Click Save report"), "the button click became \"Click Save report\"");
                Check(titles.Contains("Click File name"), "the click in the box became \"Click File name\"");
                var typedStep = result.Guide.Steps.FirstOrDefault(s => s.Title == "Type “hello”");
                Check(typedStep != null && typedStep.Text.Contains("then press Enter") && typedStep.Text.Contains("File name box"), "the typing became \"Type “hello” in the File name box ..., then press Enter\"");
                Check(titles.Contains("Type your password"), "typing in the password box became \"Type your password\"");
                Check(titles.Contains("Press Ctrl+S"), "the shortcut became \"Press Ctrl+S\"");
                string everything = string.Join("\n", result.Guide.Steps.Select(s => s.Title + s.Text + s.Command + s.EngineerNote + s.Source));
                Check(!everything.Contains("s3cret") && !everything.Contains("s3c"), "nothing typed in the password box is kept anywhere in the guide");
                Check(!everything.Contains("guide recorder"), "clicks on the recorder bar are not steps");
                Check(titles.IndexOf("Click Save report") < titles.IndexOf("Click File name") && titles.IndexOf("Click File name") < titles.IndexOf("Type your password"), "steps are in the order they happened");
                var first = result.Guide.Steps.FirstOrDefault(s => s.Title == "Click Save report");
                var img = first == null ? null : store.LoadImage(result.Guide, first);
                Check(img != null && first.Markers.Count == 1 && first.Markers[0].X > 0 && first.Markers[0].X < img.PixelWidth && first.Markers[0].Y < img.PixelHeight,
                    "a click step has a picture of the window with a marker on what was clicked");
                Check(result.Guide.Title.StartsWith("Recorded steps", StringComparison.Ordinal) && result.Guide.Summary.Contains("Recorded with NoCap"), "the guide gets a title and summary (" + result.Guide.Title + ")");
                if (File.Exists(Log.FilePath))
                {
                    string log = File.ReadAllText(Log.FilePath);
                    Check(!log.Contains("s3cret") && !log.Contains("hello"), "nothing typed is written to NoCap's log");
                }
                string images = Path.Combine(_dir, "images");
                Directory.CreateDirectory(images);
                try { Save(Render(result), Path.Combine(images, "guide-recorder.png")); } catch (Exception ex) { Line("  info screenshot not saved: " + ex.Message); }

                // record more steps into the open guide
                int before = result.Guide.Steps.Count;
                Check(GuideRecordingSession.Start(result), "Record steps in a guide starts recording into it");
                RunInput(() => { ClickAt(savePoint); Thread.Sleep(500); });
                var more = GuideRecordingSession.FinishAsync();
                Wait(more, 30000);
                Pump();
                Check(more.Result == result && result.Guide.Steps.Count == before + 1 && result.Guide.Steps.Last().Title == "Click Save report", "steps recorded into an open guide are added after its last step");

                // throw a recording away
                int guides = store.List(templates: false).Count;
                Check(GuideRecordingSession.Start(), "recording starts again");
                string thrown = GuideRecordingSession.Recorder?.Folder;
                RunInput(() => { ClickAt(savePoint); Thread.Sleep(500); });
                GuideRecordingSession.Cancel(ask: false);
                Pump();
                Check(!GuideRecordingSession.Active && store.List(templates: false).Count == guides && (thrown == null || !Directory.Exists(thrown)), "throwing a recording away adds no guide and deletes its pictures");

                // the guide home window and the tray offer it
                var home = GuidesHomeWindow.ShowFor();
                Pump();
                bool homeButton = home != null && RecorderFind<Button>(home).Any(b => (b.Content as string) == "Record a guide");
                home?.Close();
                Check(homeButton, "the guides window has a Record a guide button");
                Check(RecorderFind<Button>(result).Any(b => (b.Content as string) == "Record steps"), "a guide window has a Record steps button");
            }
            finally
            {
                if (GuideRecordingSession.Active) GuideRecordingSession.Cancel(ask: false);
                GuideRecordingSession.IncludeOwnWindows = false;
                GuideRecordingSession.Quiet = false;
                result?.Close();
                win.Close();
                Pump();
            }
        }

        private static IEnumerable<T> RecorderFind<T>(DependencyObject root) where T : DependencyObject
        {
            if (root == null) yield break;
            int n = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < n; i++)
            {
                var c = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
                if (c is T t) yield return t;
                foreach (var x in RecorderFind<T>(c)) yield return x;
            }
        }

        /// <summary>Runs real (injected) input on another thread while this UI thread pumps.</summary>
        private static void RunInput(Action input)
        {
            bool done = false;
            Exception error = null;
            var t = new Thread(() => { try { input(); } catch (Exception ex) { error = ex; } finally { done = true; } }) { IsBackground = true, Name = "NoCap self-test input" };
            t.Start();
            var clock = Stopwatch.StartNew();
            while (!done && clock.ElapsedMilliseconds < 30000) { Pump(); Thread.Sleep(5); }
            for (int i = 0; i < 20; i++) { Pump(); Thread.Sleep(10); }
            if (error != null) Line("  info input failed: " + error.Message);
        }

        private static void ClickAt(Point p)
        {
            DoMoveTo(p); Thread.Sleep(80);
            DoButton(DoLeftDown); Thread.Sleep(50); DoButton(DoLeftUp);
        }

        private static void KeyWithCtrl(ushort vk)
        {
            var down = new DoInput { type = 1 }; down.u.ki = new DoKeyInput { vk = 0x11 };
            var up = new DoInput { type = 1 }; up.u.ki = new DoKeyInput { vk = 0x11, flags = 2 };
            DoSendInput(1, new[] { down }, Marshal.SizeOf(typeof(DoInput))); Thread.Sleep(50);
            try { DoKey(vk); Thread.Sleep(50); }
            finally { DoSendInput(1, new[] { up }, Marshal.SizeOf(typeof(DoInput))); }
        }
    }
}
