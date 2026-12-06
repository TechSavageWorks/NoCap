using System;
using System.Collections.Generic;
using System.Linq;

namespace NoCap.Guides
{
    /// <summary>
    /// Templates that come with NoCap, so a guide can start from a shape that works: a how-to, an IT runbook, a
    /// software install, a bug report, onboarding and troubleshooting. They live in code, not on disk, so they can't
    /// be deleted and every version gets the current wording. Using one copies it into a new guide; "Make a copy"
    /// puts an editable copy among your own templates. Placeholders use the same &lt;angle-bracket&gt; style as
    /// Save as template's client-detail placeholders.
    /// </summary>
    internal static class GuideStarterTemplates
    {
        public const string IdPrefix = "builtin-";

        public static bool IsBuiltIn(Guide g) => g?.Id != null && g.Id.StartsWith(IdPrefix, StringComparison.Ordinal);

        /// <summary>Fresh copies of every built-in template, in the order they are offered.</summary>
        public static List<Guide> All() => new List<Guide>
        {
            T("howto", "How-to guide", "Show someone how to do one task, one screen at a time. Replace each step's text with what you did, and capture the screen as you go.",
                S("Before you start", "What you need: <app or website>, an account with <permission>, and about <minutes> minutes."),
                S("Open <app or page>", "Open <app or page>. Capture the screen it opens on."),
                S("Go to <menu or page>", "Click <menu> > <item>. Capture the screen with the item marked."),
                S("Fill in <form or setting>", "Type or pick <values>. Leave everything else as it is."),
                S("Save and check", "Click <Save or OK>, then check that <what the user should see>."),
                S("Done", "You've finished. If something looked different, contact <who to ask>.")),

            T("runbook", "IT runbook", "A change or maintenance procedure for engineers: checks before, the change, how to verify and how to roll back. Commands and notes stay out of the client-facing version.",
                S("Scope and impact", "System: <server or service>. Change ticket: <ticket>. Expected downtime: <minutes>. Who is told: <people or team>."),
                S("Check before you start", "Confirm the service is healthy and a backup or snapshot exists from today.", "Get-Service <service-name> | Select-Object Name, Status", note: "Stop here if the last backup failed."),
                S("Make the change", "Describe exactly what to change, in order. Capture each screen you click through.", "", note: "Keep the old value: <old value>."),
                S("Verify", "Check that <what proves it worked>. Capture the result.", "Test-NetConnection <host> -Port <port>"),
                S("Roll back if needed", "If the check fails, put back <old value> and restart <service>.", "Restart-Service <service-name>", engineerOnly: true),
                S("Close the ticket", "Note the result in <ticket> and tell <people or team> the change is done.")),

            T("install", "Software install", "Install and set up an app on a PC, with the settings to pick on each screen of the installer.",
                S("Download", "Download <app> <version> from <download page>. Check the file is signed by <publisher>."),
                S("Run the installer", "Double-click the file. If Windows asks for permission, click Yes."),
                S("Choose the options", "On <installer screen>, pick <options>. Capture each screen with the choices marked."),
                S("Finish and open", "Click Finish, then open <app> from the Start menu."),
                S("Sign in and set up", "Sign in with <account>, then set <settings>."),
                S("Check it works", "Do <a quick test> and check that <expected result>.")),

            T("bug", "Bug report", "Report a problem so someone else can see it happen: what you did, what you expected and what happened instead.",
                S("Summary", "<One sentence: what goes wrong, where.>\nApp and version: <app> <version>. Windows version: <version>."),
                S("Step 1 to reproduce", "Open <app or page> and <first action>. Capture the screen."),
                S("Step 2 to reproduce", "<Next action>. Capture the screen."),
                S("What should happen", "<What you expected to see.>"),
                S("What happens instead", "<What you saw.> Capture the error or the wrong result, with the important part marked."),
                S("Details for support", "Time it happened: <date and time>. Error code or message: <text>. Happens every time: <yes or no>.", note: "Log location: <path>.")),

            T("onboarding", "New starter setup", "Get a new person ready on their first day: accounts, apps and the first sign-in.",
                S("Before day one", "Accounts created for <name>: <email>, <other systems>. Laptop: <asset tag>.", note: "Licence group: <group>."),
                S("First sign-in", "Turn on the laptop and sign in with <email> and the temporary password. Set a new password when asked."),
                S("Set up multi-factor sign-in", "Install <authenticator app> on the phone and follow the prompts on screen."),
                S("Email and calendar", "Open <mail app> and check that mail arrives. Capture the inbox."),
                S("Shared files and printers", "Open <shared folder or site> and add <printer>."),
                S("Who to ask", "For help, contact <help desk email or phone>.")),

            T("troubleshoot", "Troubleshooting", "Work through a known problem in order, from the quickest fix to the last resort.",
                S("The problem", "Symptom: <what the user sees>. Applies to: <app, system or device>."),
                S("Quick check", "Check <first thing to check>. If that fixes it, stop here."),
                S("Restart <app or service>", "Close <app> completely and open it again, or restart <service>.", "Restart-Service <service-name>"),
                S("Clear <cache or settings>", "Delete or reset <what to clear>. Capture where it is.", "", note: "Back up <file or folder> first."),
                S("Still broken?", "Collect <logs or screenshots> and send them to <team or email> with the time it happened.")),
        };

        /// <summary>The built-in template with this id, or null.</summary>
        public static Guide Find(string id) => All().FirstOrDefault(g => g.Id == id);

        private static Guide T(string key, string title, string summary, params GuideStep[] steps)
        {
            var g = new Guide { Id = IdPrefix + key, Title = title, Summary = summary, IsTemplate = true };
            g.Steps.AddRange(steps);
            return g;
        }

        private static GuideStep S(string title, string text, string command = "", string note = "", bool engineerOnly = false) =>
            new GuideStep { Title = title, Text = text, Command = command ?? "", EngineerNote = note ?? "", EngineerOnly = engineerOnly };
    }
}
