# NoCap standing instructions

## Standing release rules

Follow the [shared release standard](https://github.com/TechSavageWorks/.github/blob/main/docs/CROSS_AGENT_HANDOFF.md#standing-release-rules) for every release. Where this app ships on Windows, build, validate, sign as required, publish, and verify its Windows release before starting the related README, tour, screenshots, or demo. Required release metadata stays in the release path. For apps without a Windows deliverable, ship the primary deliverable first.

Reduce runner wait, reuse only matching verified results, cache pinned dependencies and compiler outputs where safe, and run independent work in parallel. Aim for 5–8 minutes from release start to verified publication where feasible, without skipping required tests, signing, or platform checks.

Read first, in this order: this file, [DEVELOPMENT_HANDOFF.md](DEVELOPMENT_HANDOFF.md), then [docs/REPOSITORY_STANDARDS.md](docs/REPOSITORY_STANDARDS.md) (identical in every TechSavage1989 app repo; change it everywhere or nowhere).

## What this is
NoCap is a free Windows screenshot and screen-recording tool in the spirit of Snagit and Greenshot. C# WPF (plus a little WinForms for the tray icon and folder picker) on .NET Framework 4.8, so it runs on Windows 7 SP1 through Windows 11. One self-contained `NoCap.exe` with no NuGet runtime dependencies.

## Working with the owner
- The owner never merges or releases by hand. Claude pushes, opens the PR, merges when checks are green, and publishes signed releases.
- Messages that need the owner start with **⚠️ ACTION NEEDED:**; a published release starts with **🚀 PUBLISHED:**. Every message ends with a short status line.
- v0.1.0 was published Dec 5 2026 with all of phase 1, v0.1.1 and v0.1.2 the same day. Every later code change bumps the version; docs-only changes don't.
- Scrolling capture must never append a frame it couldn't line up (`StitchOptions.AppendWithoutOverlap = false` in the live capture); back off and take a smaller step instead. Blank rows are not evidence of overlap.
- The remote-window keyboard hook may only be set while a listed remote-access app is in front, and may only take NoCap's own shortcuts. Never log or keep other keys.
- Over a program that runs as administrator Windows gives a normal NoCap no keys, by hook or by hotkey. `Capture/AdminKeys.cs` starts `NoCap.exe --admin-keys` as administrator for that, only with the owner's opt-in setting. Keep the helper to NoCap's own shortcuts: no files, no captures, no other keys, and it ends with NoCap (an update replaces its exe).
- The guide recorder (`Guides/GuideRecorder.cs`) is the one other place that watches the mouse and keyboard: only between Start and Finish/throw away, while its bar is on screen. Typed text stays in the guide being recorded, never in the log; a password box (UI Automation IsPassword or an ES_PASSWORD edit) is never kept; NoCap's own windows are skipped. Keep it that way.

## Cloud handoffs (pilot)
- Follow [Cloud agent handoffs](docs/CROSS_AGENT_HANDOFF.md) for in-flight work. Record scope before editing and publish small checkpoints to the task branch during work, not only at the end. Keep incomplete work in a draft PR and preserve existing release approvals.

## Rules
- Never re-run checks that already passed on unchanged code. Record what was verified, at which commit, in DEVELOPMENT_HANDOFF.md.
- Pull requests are gated on the quick self-test set: `SelfTest.QuickSections` (launch, settings, hotkeys, captures, editor and basic tools, update path) plus the sections for the areas the PR changes, picked by `scripts/ci/selftest-sections.ps1` from `scripts/ci/selftest-areas.txt`. A changed file under `src/` that no rule matches runs the full suite, so add a rule when you add an area. The full suite runs on pushes to main and nightly (checks.yml `schedule`); a nightly failure is fixed in the next release. Locally: `NoCap.exe --self-test <dir> --quick --sections "Section name;Other section"`.
- No plain `MessageBox`: use `Ui/NcDialog`. Every window uses `Themes/Controls.xaml` styles and the `Nc.*` brushes so light and dark both work; `SelfTest` checks contrast for both.
- Never auto-download or auto-restart for an update. The update card and the install dialog are the only way in. No background services or scheduled tasks.
- Settings live in `%APPDATA%\NoCap\settings.json`; logs, update cache and downloads in `%LOCALAPPDATA%\NoCap`. Unknown settings fields are preserved (IExtensibleDataObject) so an older version never wipes a newer one's settings.
- Release asset names (`NoCap.exe`, `NoCap-Setup.exe`, `SHA256SUMS`), the single-instance mutex `Local\NoCap.SingleInstance.v1`, the healthy event `Local\NoCap.UpdateHealthy.v1` and the `--apply-update` / `--updated` / `--update-failed` arguments are an update contract with already-installed copies. Don't rename them.
- Bump `<Version>` in `src/NoCap/NoCap.csproj` for a release; the release workflow refuses a mismatch and never replaces an existing release.

## Layout
- `src/NoCap/` the app. `Updates/` checker, verifier, portable swap, update card, notice and install dialog. `Editor/` the image editor. `Capture/` capture pipeline and file output. `Themes/` colors and control styles. `Ui/` dialogs and helpers. `SelfTest.cs` the built-in test suite (`NoCap.exe --self-test <dir>`).
- `installer/NoCap.iss` Inno Setup script (per-user, no admin).
- `scripts/check-root.sh` the tracked-root allowlist; `--self-test` proves it rejects a stray file. `scripts/generate_icon.py` draws `assets/NoCap.ico`.
- `.github/workflows/` `checks.yml` (layout, Windows build, self-test, installer build), `release.yml` (sign and publish), `delete-merged-branches.yml` (shared).
- Root allowlist: README.md, AGENTS.md, CLAUDE.md, DEVELOPMENT_HANDOFF.md, LICENSE, .gitignore, .gitattributes, .github, assets, docs, installer, scripts, src. A new root entry needs a reason here and an update to `scripts/check-root.sh` in the same PR.

## Gotchas

- Builds and signed releases run on SERVER2025, the owner's self-hosted runner (`[self-hosted, server2025]`). It runs as a service account with no admin rights, no desktop, no PowerShell 7, no `gh` and no Azure CLI: Windows steps use `shell: powershell`, `scripts/ci/tools.ps1` (Inno Setup per-user, the signing client per job, OIDC workload-identity sign-in) and `actions/github-script` for GitHub API calls. Pull requests from forks must never get that runner; keep the `runs-on` guard in checks.yml. The self-test needs a desktop, so `windows-self-test` stays on `windows-latest`.
- BUILDVM01's runners (BUILDVM01-1..4, label `buildvm`) also take `server2025` jobs. They run as `BUILDVM01\ghrunner` (not admin) and BUILDVM01 has no Visual C++ runtime, which the signing tool's NavSip.dll needs. The release job's first step runs `scripts/ci/vcruntime-local.ps1`, which does nothing where the runtime is installed and otherwise puts a copy pulled out of Microsoft's signed vc_redist.x64.exe (cached in the runner's tool cache) on PATH. Keep it before any signing step.
- Builds on Linux too (`dotnet build -c Release` with `EnableWindowsTargeting`) but WPF can't run there; the self-test runs on the Windows CI runner.
- `System.IO.Path` vs `System.Windows.Shapes.Path`, and WPF vs WinForms `Button`, `Keys`, `Application`: qualify the type.
- The .NET SDK appends `+<commit>` to ProductVersion; compare only the part before `+`.
- Region picker: never turn WinForms double buffering back on or invalidate the whole form per mouse move; that was the v0.1.0 lag. Add new overlay parts to `OverlayRects` so only their strips repaint. Keep what a move repaints on the pointer's monitor (`CrosshairArea`): Windows refreshes the box round everything that changed, and a crosshair across six screens cut the display from 178 to about 80 updates a second (0.1.134).
- Region picker look (`Capture/PickerLook.cs`): draw every overlay part through `PickerPaint`, so the Settings > Capture look sample matches, and size any new part's repaint strip from the look (`Reach`, `CrossReach`, `LabelHeight`), never from fixed pixels. New `PickerLook` fields are nullable with null = the usual look, and must join `PickerLook.Key`.
- Editor-only guides (selection, effect outlines) go on `_overlay`, never in `Annotation.Render`, so they never reach `RenderFinal` (saved and copied images).
- Toolbar pins (`AppSettings.EditorToolbarPinned`): a pinned button can't be taken off and never moves to More. Always read a button's More order through `ToolbarLayout.PriorityOf`, never `ToolbarItemInfo.Priority` directly; Save is pinned by `Locked`. In the left side a pinned button keeps its whole group visible, since More hides groups.
- A turned item (`Annotation.Angle`) keeps upright geometry in `A`, `B` and `Tail`; `Bounds`, `ToImage` and `ToLocal` give its place in the picture, `LocalBounds` its upright box. Lines, arrows, pen strokes and paths turn their points and keep `Angle` 0.
- Preset previews are cached by look (`ToolPreset.LookKey`); a change to how a tool renders needs no cache work, but a new look field must be added to `LookKey`.
- Never read NoCap's own windows through UI Automation from the UI thread (it deadlocks); use `Capture/OwnWindowParts.cs`, which walks the WPF visual tree.
- The Select area tool's marked area (`PixelArea`) is editor state, never saved or undone. A moved or duplicated area is a `Tool.Stamp` item with `StampId = "piece"` (`Annotation.IsPiece`); keep the stamp picker away from pieces.
- A capture of several areas opens as one picture piece per area over a blank canvas (`Capture/MultiPieces.cs`, `CaptureResult.Pieces` + `EditableImage`). Anything that adds editable items to a capture goes through `CapturePipeline.EditableItems`, so the saved picture, the edit history and the editor agree; a widget Effect flattens them. Tools that sample the picture (`Annotation.SamplesPicture`) get it with the pieces drawn on (`NeonCompositor.WithPieces`).
- Neon glow draws the item three times from clones (`Annotation.RenderNeon`); any new per-item field that changes geometry must survive `Clone()`, and arrow heads are sized from `_headFor` so the glow and core match. An element can carry one `Effect`: feather (BlurEffect) and drop shadow share by wrapping in a holder canvas.
- Anything that changes the editor's picture must go through `MarkDirty`, which also drives copy after every change.
- Never add, update or remove the sparse package from a NoCap.exe that runs inside it (`ExplorerPackage.CurrentPackageFullName() != null`; every NoCap.exe started while it is registered does), and never pass `DeferRegistrationWhenPackagesAreInUse`: Windows finishes a deferred sparse registration without its external location and every start of NoCap fails with "Install failed" (v0.1.99). The installer removes the package from PowerShell before its register step.
- Windows 11 File Explorer menu: `installer/sparse/AppxManifest.xml` and the `msix` element in `src/NoCap/app.manifest` must name the same package, and their Publisher must be the signing certificate's subject exactly (release.yml checks the real signatures). `--explorer-command` and `--explorer-package` are handled before the single-instance lock; keep them that way.
- Scrolling capture of a scaled view (a remote desktop shown smaller) never matches rows exactly; `ScrollStitcher.LikenessShift` lines those up by brightness only when the exact match found nothing and wasn't ambiguous. Keep it strict (clear winner over every other shift and over staying put, few unlike rows) so it never guesses, and keep floating-part tracking off for likeness joins.
- Scrolling capture keeps a floating part (fixed on screen inside the moving band) only in the last view; earlier copies are painted over from later views (`ScrollStitcher.TrackFloating`). Anything that rewrites result rows (TrimEnd, a new append path) must keep `_sources` and `_covered` in step, or the page gets copied from the wrong view.
- The capture bar (`Capture/CaptureBarWindow.cs`) must never take the focus (WS_EX_NOACTIVATE, `ShowActivated = false`, no `Activate()`): its Window button captures the active window, which has to stay the user's. It hides while `IsCapturing`/`IsRecording`, and the self-test must close it before other sections run.
- The capture widget's Effect and Share apply only to its own captures, through `CaptureExtras` on `CapturePipeline.Run`; its switches (open in editor, clipboard, pointer) are the global settings on purpose. Keep `CaptureAction.AllInOne` out of `HotkeyManager.Describe` unless it gets a real hotkey row.
- Releases are gated on a quick core self-test set plus the changed area (James, Dec 6 2026); the full suite runs nightly. Ship small releases as each batch is ready. See DEVELOPMENT_HANDOFF.md "Hand-over, Dec 6 2026".
- On the CI runner a real PrtScn (the hold check) opens Windows' Screen Snipping over everything. A self-test section that clicks or drags real windows calls `CloseScreenSnipping()` first.
- Remote views (Remote Desktop, ScreenConnect, GoToAssist ...) are one picture to UI Automation; the picker finds their windows, dialogs and buttons with `Capture/PictureParts.cs` (straight edges on four sides). Keep it gated on `RegionSelector.IsRemoteView` and keep `At` around a millisecond: it runs on every pointer move. A new remote program goes in `RemoteKeyHook.DefaultApps`; `AppSettings.AddNewRemoteApps` hands it to saved settings once.
- A version merged to main but never published gets its notes folded into the next release by release.yml, so keep each PR's `docs/releases/vX.Y.Z.md` even if its release is skipped.
