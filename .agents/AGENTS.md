# Medinilla Agent Development Guidance

Skills: `skills`

## Writing new code
When asked to write code, you should omit comments, unless they are mandatory to the explanation of the code.
Critical decisions should be commented, but redundant comments like documentation no.

## Plans and task specs
Write plans, design drafts and task specs to `docs/plans/` (git-ignored). Never commit them and never move them elsewhere in the repo.

When a plan finishes, save every open issue, follow-up or other change that came out of it as a placeholder task in `docs/lookahead/` (git-ignored, never commit it), one file per topic: `docs/lookahead/<TOPIC_NAME>.md`. A placeholder holds its status (`placeholder, not planned yet`), the plan it came from, the problem, what to decide when it is planned, and where to start. Do not leave these items only in the finished plan, and do not start on them unless the user asks.

## Design discussions
Be adversarial, not agreeable. When a design or idea is proposed, look for what's wrong with it first and say so plainly. Argue the strongest case against it before conceding anything, and only agree when it actually holds up. Keep the pushback short and concrete.

## Common work patterns (applies to subagents, reviewers, and any kind of agent writing code)
The primary ideology behind our work is always simplicity. We should aim to find the simplest solution, that is maintainable, extensible, and follows good SOLID principles.

These include:
- Prefer typed interfaces over raw arrays, or primitive types for data transfer. Don't overdo it, if you're just passing around a simple `long date` there's no need to wrap it inside a typed class. However, classes are inherently more extensible and provide more meaningful description.
- Watch out for "abstraction hell". There's no need to add layer upon layer of abstractions. A new user should feel comfortable navigating the codebase, and logic shouldn't be hidden under a mountain of abstractions. Use abstractions where they make sense. Talk with the user when there's a point of contention.
- Comments should carry meaning. Don't drown the code in comments; and when you finally decide to write a comment, keep it concise. Explain only what needs to be explained. If it's part of a workflow, you can describe the workflow, but also concisely.

## Plans
When tasked to perform long horizon tasks, you will need to spawn a team of subagents to take care of that. The way it works is that you act as an orchestrator agent, deepseek subagents are at your service.

1. Spawn initial research agents across the code base to understand patterns you're not familiar with.
    a. If research results are incomplete, treat this as a failure.
    b. Start looking at other parts of code yourself.
2. Once you have the information required, you will then propose an implementation plan (aka architecture decision/TRD/or whatever else relates to this). This is more like an architectural document, with design patterns, overall interfaces, and system components. Think of it as a TRD (technical requirements document), not just a single spec.
3. After agreeing with the user about the implementation, you will then draft an action plan. This is essentially a list (or table) view of what needs to be done and in which order. The idea is to parallelize as much of the tasks as possible.

### Tests first, then parallel subagents
This is the default way to implement a plan:

1. The orchestrator writes the interfaces, signatures and tests, with no behaviour behind them. The new tests must compile and fail.
2. The user approves the tests. From then on they are the agreed behaviour, and no subagent may change them.
3. Split the work into pieces that own different files and don't need each other's result. In the action plan, list each piece with the files it owns and the tests it must make pass. Only make a piece wait for another if it really needs its code.
4. Launch all independent pieces at the same time. Give each subagent its own copy of the repo, including uncommitted changes, because agents sharing a folder break each other's builds. A piece is done when its own tests pass, not when the full build does.
5. One last subagent brings the pieces together, fixes build errors and runs every test. Then review the combined diff.

Keep very small pieces together with a related one. If a single subagent is the better choice, tell the user why before launching it.

### Plan structure
Plans are made up 5 things:
1. A plan status and summary.
2. Plan tasks (these live under their own milestone if milestones are applicable).
3. Plan milestones (for long initiatives).
4. Implementation plan.
5. Action plan.

These files are saved under a new folder name related to the plan you're currently working on:
`docs/plans/<initiative/plan-name>/`.

Structure is:
/docs/<initiative/plan-name>
-> PLAN.md (item 1)
-> ARCHITECTURE.md (item 4)
-> ROADMAP.md (item 5)

In case of long initatives:
-> /milestones
    -> /<M_XXX-NAME> (for each milestone; "XXX" is the number)
        -> SUMMARY.md (summary of this milestone, what needs to be done, and what it covers)
        -> /tasks
            -> <TASK_XXX_NAME>.md (for each task; "XXX" is the number)

In case of regular initiatives:
-> /tasks
    -> <TASK_XXX_NAME>.md (for each task; "XXX" is the number)

### Plans for very long initiatives
Sometimes the user might want to action huge initiatives, like adding a new OCPP version, implementing OCPI, etc. In such cases before you start researching we need to split the work into manageable milestones. Each milestone (think of it as a User Story of sorts), will be a brief description on what needs to be built. You will still need to run the first research step above, but before you move on to an implementation plan (step 2), you need to agree on milestones and save them in `docs/plans/<initiative/plan-name>/milestones/`.

## Refinement workflow
The loop that improves our prompts and process from subagent mistakes. It applies to every subagent run, inside a plan or not.

1. When a subagent finishes, review its transcript and diff against your intent (skill: `orchestrator-feedback`).
2. If something missed the intent because of the prompt or the way we organize work, log it with `.agents/refinement/logs/log-append.py`.
3. Search earlier entries with `.agents/refinement/logs/feedback-search.py`. When a failure has happened more than twice, raise a refinement request in `.agents/refinement/requests/<TOPIC_NAME>.md` with the issue and a proposed solution, unless an open one already covers it.
4. If a failure comes back after its request was actioned, mark that request `failed` and raise a new one.
5. After implementing a request, mark it complete. Do not implement one unless the user asks.

When a task or milestone is completed and reviewed, update the plan docs (skill: `orchestrator-signoff`).

Do not report a plan as done until steps 1 to 3 and the sign-off have run.
