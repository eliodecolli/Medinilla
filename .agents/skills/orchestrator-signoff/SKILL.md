---
name: orchestrator-signoff
description: Run this once a specific milestone or task has been completed, reviewed, and is ready to be shipped.
---

# Orchestrator-Signoff
We need to keep track of the status of the current plan. Therefore, once changes have been completed, we need to update the plan docs. Including plan summary/status, and potentially update other manuscripts (such as milestones, tasks, or architecture decision) that need to do so (for instance in case we need to change a technical decision).

## When the whole plan is finished
Before closing the plan, collect what is still open: issues found but not fixed, follow-ups, and changes the user postponed. Save each topic as a placeholder task in `docs/lookahead/<TOPIC_NAME>.md` (git-ignored), and check first whether a placeholder for it already exists. Say whether a problem was confirmed or only reported. Then link the placeholders from the plan's `PLAN.md`.

```markdown
# <Topic>
**Status:** placeholder, not planned yet
**From:** `docs/plans/<plan-name>/`

## Problem
## To decide when this is planned
## Starting points
```

Do not plan or implement these items unless the user asks.
