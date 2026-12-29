# Reference: `search_ocpp16.py`

Searches the OCPP 1.6 PDFs and JSON schemas in `docs/OCPP-1.6/`. It is read-only,
and finds the folder relative to the repo, so it runs from any directory.

Requires Python 3.9+ and either `pdftotext` (poppler, preferred because it keeps table
columns aligned) or the `pypdf` package. It does not install anything.

```bash
python3 .agents/skills/ocpp16-module-researcher/scripts/search_ocpp16.py <term> [<term> ...] [options]
```

| Option | Description |
|---|---|
| `--docs <keys>` | Comma list of `core`, `core-errata`, `json`, `json-errata`, `soap`, `soap-errata`, or `all`. Default: the first four. |
| `--pages <range>` | PDF pages, e.g. `50-80` or `40,60-65`. Applies to every selected document, so combine it with a single `--docs` key. |
| `--context <lines>` | Lines shown around each hit (default 6). |
| `--full` | Print whole matching pages. |
| `--no-schemas` | Skip the JSON schemas. |
| `-o, --output <file>` | Write results to a file instead of stdout. |
| `--root <dir>` | Use another OCPP 1.6 docs folder. |

Matching is a case-insensitive substring match, and phrases match across line breaks.
Table-of-contents pages are skipped. A schema is printed in full when a term names its
message (`Reset`, `Reset.req` or `Reset.conf`); other schemas containing a term are
only listed.

## Examples

```bash
S=.agents/skills/ocpp16-module-researcher/scripts/search_ocpp16.py

python3 $S "StopTransactionOnInvalidId" --no-schemas
python3 $S "5.16" --docs core --pages 58-60 --full
python3 $S "CallError" "SecurityError" --docs json,json-errata
```

Exit codes: `0` success (even with no matches), `2` missing documents or bad arguments.
