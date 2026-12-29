# Orchestrator Feedback Reference

Failure logs are written by `.agents/refinement/logs/log-append.py`.

## Log files

- Stored in `.agents/refinement/logs/` as `<date-time>_runs.log` (e.g. `2026-12-29T17-36-00_runs.log`).
- If the latest log file is less than or equal to 24 hours old, the entry is appended to it.
- If the latest log file is more than 24 hours old (or none exists), a new log file is created.

## CLI usage

```bash
python3 .agents/refinement/logs/log-append.py \
  --issue-summary "Subagent ignored the existing mapper and duplicated logic." \
  --subagent-goal "Add the new webhook event mapper." \
  --task-summary "Implemented mapping inline in the service." \
  --task-name "TASK_002_WEBHOOK_EVENT" \
  --initiative-name "webhook-events" \
  --milestone-name "M_001_CORE_EVENTS"
```

Arguments:

| Argument | Required | Description |
| --- | --- | --- |
| `--issue-summary` | Yes | What went wrong with the subagent's output or prompt. |
| `--subagent-goal` | Yes | The goal given to the subagent. |
| `--task-summary` | Yes | Short summary of what the subagent actually did. |
| `--task-name` | Yes | Name of the task the subagent worked on. |
| `--initiative-name` | Yes | Name of the initiative/plan. |
| `--milestone-name` | No | Name of the milestone, if applicable. |
| `--date` | No | Failure timestamp as an ISO datetime (defaults to now). |

The script prints the path of the log file it wrote to.

## Searching feedback

Use `.agents/refinement/logs/feedback-search.py` to read matching entries from the log files. Results are returned newest first.

```bash
python3 .agents/refinement/logs/feedback-search.py --query "mapper"
```

Arguments:

| Argument | Description |
| --- | --- |
| `-q`, `--query` | Case-insensitive text search across all entry fields. |
| `--initiative-name` | Filter by initiative name (case-insensitive substring). |
| `--milestone-name` | Filter by milestone name (case-insensitive substring). |
| `--task-name` | Filter by task name (case-insensitive substring). |
| `--since` | Only entries on or after this ISO datetime. |
| `--until` | Only entries on or before this ISO datetime. |
| `--limit` | Maximum number of entries to return. |
| `--json` | Output entries as a JSON array. |
| `--log-dir` | Directory containing the log files (defaults to the script's directory). |

## Programmatic usage

```python
from datetime import datetime
from log_append import LogEntry, append_entry

entry = LogEntry(
    date=datetime.now(),
    issue_summary="Subagent ignored the existing mapper and duplicated logic.",
    subagent_goal="Add the new webhook event mapper.",
    task_summary="Implemented mapping inline in the service.",
    task_name="TASK_002_WEBHOOK_EVENT",
    initiative_name="webhook-events",
    milestone_name="M_001_CORE_EVENTS",
)
append_entry(entry)
```
