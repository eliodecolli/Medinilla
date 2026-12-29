---
name: orchestrator-feedback
description: Creates a feedback signal from the subagent history and actions.
---

# Orchestrator Feedback
Once a subagent has completed, you need to generate a review of their work. If something they've done does not match your intent, and you think it's because there's something wrong with the prompt, or way we organize stuff then keep a detailed log inside `.agents/refinement/logs/`.

## Feedback reinforcement
To update something around the current project we need to see what went wrong. You can use the `feedback-search` script to search for related keywords. If you see a failure happening more than twice then it's time to escalate that feedback as a "refinement request". Unless there's alreadyt a request for that but it's not being actioned yet.

If the request exists and it's actioned, then we need to mark that as "failed", and escalate a new one.

## Refinement Request
These are saved as their own file under `.agents/refinement/requests`. Example: `.agents/refinement/requests/REFACTOR_WEBHOOK_INTERFACE.md`.
Inside requests you need to describe the issue, and propose a solution.

## Refinement Acting
After implementing a specific refinement you need to mark it as complete.
