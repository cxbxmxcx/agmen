---
name: bakeoff-rules
description: The rules every implementer in a bake-off follows. Read it before you start.
---

# Bake-off rules

- **Stay in your worktree.** Your current folder is a git worktree made for you, on its own branch. Read and change files only here. Never touch the main repository folder or another implementer's worktree, except to read one you're asked to review.
- **Same start for everyone.** Don't rebase, pull or fetch. Your branch starts at the commit the brief names.
- **Commit, never push.** Commit your finished work on your branch with a clear message. Never push, merge, or delete branches.
- **No outside help.** Don't message the other implementers. If the brief is unclear, make a reasonable choice and say so in your report, or ask your parent with `message_parent` if you're truly blocked.
- **Report as you go.** `report_stage` with `working` when you start a stage, then `done`, `failed` or `blocked`, with a one-line note: what changed, and the test result. For example: "Parser rewritten as a single pass; 42/42 tests pass; import 9.1 s → 0.8 s."
- **Finish with a summary** to your parent via `message_parent`: what you changed and why, how you checked it, the numbers, and anything you'd still worry about.
