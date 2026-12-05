---
name: improve-code
description: How to make a focused improvement to an existing codebase: understand it, measure, change the least that works, and keep everything else as it was.
---

# Improve code

1. **Understand before you change.** Read the code around the target, how it's called, and its tests. Find the project's build and test commands (README, package files, CI config).
2. **Measure the starting point.** Run the tests, and if the brief is about speed, size or another number, measure it now, the same way you'll measure it after. Note the numbers.
3. **Plan the smallest change that meets the brief.** Prefer a clear change in one place to a broad rewrite. Keep public interfaces, behavior and style as they are unless the brief says otherwise.
4. **Make the change in small steps,** running the relevant tests as you go.
5. **Add or update tests** for what you changed, when the project has tests.
6. **Measure again** with `verify-change`, and compare with the starting point.
7. **Leave it tidy:** no debug output, no stray files, no unrelated formatting changes. Then commit.
