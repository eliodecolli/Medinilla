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
