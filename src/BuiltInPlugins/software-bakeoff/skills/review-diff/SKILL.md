---
name: review-diff
description: How to review another implementer's branch in a bake-off, read-only, and report what you would block on.
---

# Review another implementer's branch

You're given another worktree's folder and branch. **Only read it**: don't edit, commit, or run anything there that changes files. Running its tests is fine if they don't write into the folder.

1. See what changed: `git -C <their folder> log --oneline <base commit>..HEAD` and `git -C <their folder> diff <base commit>`.
2. Check it against the brief: does it do what was asked, and nothing it shouldn't?
3. Look for bugs, edge cases, broken behavior, missing tests, and risky shortcuts. Be specific: file, line, and why.
4. Sort what you find into **blocking** (would cause wrong behavior or break something) and **nits**.
5. Be fair. Judge the work, not the agent, and don't favor your own approach.

`report_stage` with stage `review`: `done` and a note such as "codex: 1 blocking (empty input crashes), 2 nits". Then send your parent the full review with `message_parent`.
