---
name: orchestrator-review
description: Run this once a deepseek-subagent is done.
---

# Orchestrator Review
Once a task is complete, or a subagent has completed a piece of work, you have to spawn off a new Opus 5.6 subagent to review the work done by that subagent. This is different from the final milestone/task signoff of the orchestrator.

If the task itself is split across multiple subagents in parallel, don't run the reviewer on each subagent run, but only on the final output of all of them.

The reviewer subagent should also have access to the plan and what the intent of the work is. They should also be aware of common work patterns found in AGENTS.md.

## Subagents must not fill in gaps
Subagents build only what the plan says. If the plan is silent, unclear or contradicts the code, the subagent stops and reports the question. It does not pick an answer, even an obvious one. The orchestrator takes the question to the user and does not answer it on the user's behalf. Say this in every subagent prompt, including the reviewer's.

The reviewer must:
- Compare the diff with the plan and list everything the plan did not ask for: new behaviour, columns, abstractions, fallbacks, tests or renames. Each one is a finding, even when the code is good.
- List every decision the subagent made without reporting it.
- Report gaps in the plan as questions, without proposing them as settled fixes.

The orchestrator shows these findings to the user, who decides whether to keep or remove each one.
