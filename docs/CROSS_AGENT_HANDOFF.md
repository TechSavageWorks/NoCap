# Cloud agent handoffs

GitHub is the shared record for Claude and Codex. No local install, provider API key, or chat export is needed.

1. **Before editing:** Find the existing issue and PR. Record approved project scope and acceptance criteria in the issue or draft PR before implementation. Use one writer per branch, never main, and never force-push.
2. **As you work:** Push a reviewed checkpoint after each meaningful change and before a long build or test. Use a draft PR for incomplete work. Record what changed, the exact commit, checks run (including failures or not run), blockers, and the next step in the PR or checkpoint commit. Report a blocked push immediately. Never bulk-stage a dirty checkout or commit secrets, transcripts, private data, or outputs.
3. **At takeover:** Read the latest PR head, checkpoint commits and exact-commit CI. Resume the same branch without repeating passed checks or opening a competing PR. Existing approval and release rules still apply.

GitHub Actions writes the pushed branch, commit, and CI links in **Cross-agent handoff** on same-repo PR updates. It doesn't save unpushed work, watch AI usage, launch the other assistant, or publish anything.

Takeover prompt: “Continue this PR from its latest pushed branch. Read the existing handoff, verify CI for the exact commit, and pick up at the next step.”

To reuse, copy this guide and `.github/workflows/cross-agent-handoff.yml` and link it in shared repo instructions. Verify a same-repo draft PR and a subsequent push before relying on it.

Validation: in the PR, open the newest **Cross-agent handoff** run. Confirm its commit matches the PR head and its checks link points to that same commit. A successful checkpoint is not a successful application build.
