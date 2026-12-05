---
name: write-brief
description: How the primary writes the one brief every implementer in a bake-off gets.
---

# Write the brief

One brief, word for word the same for every implementer. Include:

- **Goal:** the improvement in one or two sentences, and why it matters.
- **Done means:** how to tell it worked, as checkable as possible: a test to pass, a number to beat, a behavior to change.
- **Scope:** which parts of the code are in play, and what must not change (public API, file formats, behavior).
- **Starting point:** the base commit from `create_worktree`, and that their current folder is their worktree.
- **How to check:** the build and test commands, if you know them; otherwise ask them to find and report them.
- **Report:** `report_stage` on the `implement` stage with a one-line note, then a summary with `message_parent`.

Keep it under 250 words. Don't suggest an approach: how each agent chooses to solve it is part of what the user wants to see.
