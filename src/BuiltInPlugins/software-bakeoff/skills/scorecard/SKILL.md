---
name: scorecard
description: How the primary compares the implementers' results and presents a recommendation.
---

# Score the results

Build one table, one row per implementer, from their reports, their summaries (`read_child`) and the cross-reviews:

| | Agent | Done? | Tests | Brief's measure | Diff size | Blocking review findings | Notes |
|---|---|---|---|---|---|---|---|

- **Done?** whether it met the brief's "done means".
- **Tests** passed / total, and anything newly failing.
- **Brief's measure:** before → after.
- **Diff size** as the Workflow tab shows it, or as the implementer reported it.
- **Blocking review findings** from the other implementer's review.

Then recommend one in two or three sentences: correctness first, then the measure, then the smallest and clearest change. Say plainly where results were close or where you're unsure. The user decides in the Workflow tab.
