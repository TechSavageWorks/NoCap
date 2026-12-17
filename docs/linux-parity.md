# NoCap for Linux

The Linux edition must preserve the workflows and output of the Windows edition. Use the Windows app as the functional baseline and share platform-neutral behavior where practical. Keep the Windows release independently buildable.

| Area | Linux acceptance criteria |
| --- | --- |
| Capture | Region, last region, fixed-size, window/control, full screen, delayed, multi-region, scrolling in both directions, pointer, widget, capture bar, selector presets, hotkeys and OCR |
| Recording | Region and screen video, microphone and system audio, animated GIF, trimming, playback and frame export |
| Editor | Existing tools and presets, editable paths, effects, selection and redaction, GIF editing and preview, drag and drop, tabs, persistent Library edit history and project files |
| Library and guides | Search, metadata, Recents, before-and-after comparisons, guide recording, guide branding and templates, and PDF, Word, HTML and Markdown export |
| Output and integration | Existing image formats, clipboard, print, file manager, share targets, SFTP, per-preset destinations, theme and settings, verified install and update |
| Safety | Guide recorder consent and visibility, exclusion of password input, explicit update approval and rejection of unmatched live scrolling frames |

Verify on real X11 and Wayland desktop sessions. Include GNOME and KDE when validating compositor-dependent behavior. Test permissions granted, denied and revoked. Desktop portals, accessibility APIs and compositor behavior can affect window selection, global shortcuts, system audio and interaction recording. Track each of those behaviors explicitly before claiming parity, including any desktop-specific limits. Integrations aimed at Windows apps need corresponding Linux workflows, verified with supported targets.

Start by building the existing platform-neutral scrolling stitcher on Linux. This does not implement screen acquisition, portals, the editor UI or packaging. Compare Linux output against the Windows behavior as each shared component moves into service. Keep release assets gated on the matching desktop checks.
