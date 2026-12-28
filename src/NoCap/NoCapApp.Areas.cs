using System;
using System.Collections.Generic;

namespace NoCap
{
    /// <summary>
    /// Feature areas plug in here. Each area implements its partial method in NoCapApp.&lt;Area&gt;.cs and may
    /// register handlers for its own CaptureAction values, menu items and editor hooks.
    /// </summary>
    internal sealed partial class NoCapApp
    {
        /// <summary>Handlers for actions the capture pipeline doesn't run itself (recording, library, text ...).</summary>
        internal readonly Dictionary<CaptureAction, Action> ActionHandlers = new Dictionary<CaptureAction, Action>();

        partial void InitCaptureModes();
        partial void InitEditorTools();
        partial void InitOutputs();
        partial void InitLibrary();
        partial void InitRecording();
        partial void InitGuides();
        partial void InitCaptureBar();
        partial void InitCaptureWidget();

        /// <summary>Called once at startup (and by the self-test) after Settings exists.</summary>
        internal void InitAreas()
        {
            InitCaptureModes();
            InitEditorTools();
            InitOutputs();
            InitLibrary();
            InitRecording();
            InitGuides();
            InitCaptureBar(); // last: its buttons depend on the handlers the other areas register
            InitCaptureWidget();
        }
    }
}
