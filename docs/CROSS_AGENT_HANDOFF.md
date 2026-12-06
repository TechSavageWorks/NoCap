# Cloud agent handoffs

Use the [current TechSavageWorks handoff guide](https://github.com/TechSavageWorks/.github/blob/main/docs/CROSS_AGENT_HANDOFF.md) for standalone checkpoints and resuming when the user just says **continue**. It replaces this pilot's copied instructions so fixes to the shared process reach NoCap too.

NoCap's pinned **Cross-agent handoff** workflow records the pushed branch, exact commit, and CI links. In the PR, check that its latest run identifies the live head. A green checkpoint does not replace NoCap's own app checks. Keep NoCap's existing scope, release, and review rules in `AGENTS.md`.

GitHub cannot save unpushed edits, copy between private chats, or automatically switch assistants when usage runs out.
