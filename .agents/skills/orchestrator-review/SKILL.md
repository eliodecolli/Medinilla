---
name: orchestrator-review
description: Run this once a deepseek-subagent is done.
---

# Orchestrator Review
Once a task is complete, or a subagent has completed a piece of work, you have to spawn off a new Opus 5.6 subagent to review the work done by that subagent. This is different from the final milestone/task signoff of the orchestrator.

If the task itself is split across multiple subagents in parallel, don't run the reviewer on each subagent run, but only on the final output of all of them.

The reviewer subagent should also have access to the plan and what the intent of the work is. They should also be aware of common work patterns found in AGENTS.md.