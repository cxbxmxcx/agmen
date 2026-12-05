---
name: verify-change
description: How to check a change before reporting it done: build, tests, the brief's own measure, and an honest summary of what was and wasn't checked.
---

# Verify a change

- **Build** the project the way its README or CI does, and fix any warnings your change added.
- **Run the full test suite,** not only the tests you touched. Record the counts: passed, failed, skipped.
- **Check the brief's measure** the same way you measured it before, at least three runs if it's a timing, and report before and after.
- **Look at your diff** with `git diff <base commit>` and read it as a reviewer would: anything unintended, unrelated or left over goes.
- **Say what you didn't check,** such as a platform you couldn't run or tests that were already failing before you started (name them).

Report it in one line with `report_stage`, for example: "done: 3 files, +80 −45; 128/128 tests pass; p95 latency 420 ms → 95 ms".
