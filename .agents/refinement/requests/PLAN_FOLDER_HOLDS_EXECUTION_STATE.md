# Plan folder holds execution state

**Status:** open
**Raised:** 2026-12-29, at the user's request, from `ocpp-1.6` / `M_001-FOUNDATION`

## Issue
An orchestrator should be able to take over from the plan folder alone. The documented plan structure covers what to build, but not how far the work has got. During M_001 this was missing from the folder:

- which tasks were running, in review or committed
- the branch and the commit for each finished task
- how to build, test and land a task
- where unfinished work was kept (temporary worktrees)

`orchestrator-signoff` updates the plan only after a task is complete, so an interruption in the middle of a task leaves no trace.

## Proposed solution
1. Add an **Execution** section to `PLAN.md` in the plan structure in `AGENTS.md`: branch, build and test commands, how work is landed, and rules agreed with the user.
2. Give every task spec a **Status** line: `not started`, `in progress`, `in review`, `done (<commit>)` or `blocked (<reason>)`.
3. Extend `orchestrator-signoff` to run at every status change, not only on completion.
4. State in `AGENTS.md` that separate handover files are not used.

`docs/plans/ocpp-1.6/` already follows points 1 and 2 as a trial.
