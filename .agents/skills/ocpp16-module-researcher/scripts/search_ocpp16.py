"""Search the local OCPP 1.6 specs, errata sheets and JSON schemas for keywords.

Read-only. See ../REFERENCE.md for usage.
"""

from __future__ import annotations

import argparse
import re
import shutil
import subprocess
import sys
from pathlib import Path

REPO_ROOT = Path(__file__).resolve().parents[4]
DEFAULT_ROOT = REPO_ROOT / "docs" / "OCPP-1.6"

DOCS = {
    "core": "ocpp-1.6 edition 2.pdf",
    "core-errata": "ocpp-1.6-errata-sheet.pdf",
    "json": "ocpp-j-1.6-specification.pdf",
    "json-errata": "ocpp-j-1.6-errata-sheet.pdf",
    "soap": "ocpp-s-1.6-specification.pdf",
    "soap-errata": "ocpp-s-1.6-errata-sheet.pdf",
}
DEFAULT_DOCS = "core,core-errata,json,json-errata"
TOC_LEADER = re.compile(r"(?:\. ?){10,}")


def extract_pages(pdf: Path) -> list[str]:
    if shutil.which("pdftotext"):
        result = subprocess.run(
            ["pdftotext", "-q", "-layout", "-enc", "UTF-8", str(pdf), "-"],
            check=True,
            capture_output=True,
        )
        pages = result.stdout.decode("utf-8", errors="replace").split("\f")
        return pages[:-1] if pages and not pages[-1].strip() else pages
    try:
        import pypdf
    except ImportError:
        sys.exit("Need either pdftotext (poppler) on PATH or the pypdf package.")
    return [page.extract_text() or "" for page in pypdf.PdfReader(str(pdf)).pages]


def parse_page_range(spec: str) -> set[int]:
    pages: set[int] = set()
    for chunk in filter(None, (c.strip() for c in spec.split(","))):
        start, _, end = chunk.partition("-")
        pages.update(range(int(start), int(end or start) + 1))
    return pages


def term_pattern(term: str) -> re.Pattern[str]:
    # \s+ lets a phrase match across the line wraps and padding of -layout text.
    return re.compile(r"\s+".join(map(re.escape, term.split())), re.IGNORECASE)


def excerpt(text: str, patterns: list[re.Pattern[str]], context: int) -> str:
    lines = text.splitlines()
    keep: set[int] = set()
    for pattern in patterns:
        for match in pattern.finditer(text):
            first = text.count("\n", 0, match.start())
            last = text.count("\n", 0, match.end())
            keep.update(range(max(0, first - context), min(len(lines), last + context + 1)))
    out: list[str] = []
    previous = -1
    for index in sorted(keep):
        if index != previous + 1:
            out.append("  [...]")
        if lines[index].strip():
            out.append(lines[index].rstrip())
        previous = index
    return "\n".join(out)


def search_doc(key: str, pdf: Path, terms: list[str], args: argparse.Namespace) -> list[str]:
    patterns = {term: term_pattern(term) for term in terms}
    page_filter = parse_page_range(args.pages) if args.pages else None
    blocks: list[str] = []
    for number, text in enumerate(extract_pages(pdf), start=1):
        if page_filter is not None and number not in page_filter:
            continue
        if len(TOC_LEADER.findall(text)) > 5:
            continue
        hits = [term for term, pattern in patterns.items() if pattern.search(text)]
        if not hits:
            continue
        body = text.rstrip() if args.full else excerpt(text, [patterns[h] for h in hits], args.context)
        blocks.append(f"--- [{key}] {pdf.name}:{number} (matched: {', '.join(hits)}) ---\n{body}\n")
    return blocks


def schema_stem(term: str) -> str:
    stem = re.sub(r"\s+", "", term).lower()
    if stem.endswith((".conf", ".req")):
        stem = stem.removesuffix(".req").replace(".conf", "response")
    return stem


def search_schemas(folder: Path, terms: list[str]) -> list[str]:
    stems = {schema_stem(term) for term in terms}
    patterns = [term_pattern(term) for term in terms]
    blocks: list[str] = []
    mentions: list[str] = []
    for path in sorted(folder.glob("*.json")):
        text = path.read_text(encoding="utf-8-sig")
        if path.stem.lower() in stems:
            blocks.append(f"--- [schema] schemas/json/{path.name} ---\n{text.rstrip()}\n")
        elif any(pattern.search(text) for pattern in patterns):
            mentions.append(path.name)
    if mentions:
        blocks.append(f"--- [schema] also mentioned in: {', '.join(mentions)} ---\n")
    return blocks


def main() -> int:
    parser = argparse.ArgumentParser(description="Search the local OCPP 1.6 documents.")
    parser.add_argument("terms", nargs="+", help="case-insensitive search terms")
    parser.add_argument("--docs", default=DEFAULT_DOCS,
                        help=f"comma list of {', '.join(DOCS)}, or 'all' (default: {DEFAULT_DOCS})")
    parser.add_argument("--root", type=Path, default=DEFAULT_ROOT, help="OCPP 1.6 docs folder")
    parser.add_argument("--pages", help="PDF page range, e.g. 50-80 or 40,60-65; use with a single --docs")
    parser.add_argument("--context", type=int, default=6, help="lines around each hit (default: 6)")
    parser.add_argument("--full", action="store_true", help="print whole matching pages")
    parser.add_argument("--no-schemas", action="store_true", help="skip the JSON schemas")
    parser.add_argument("-o", "--output", type=Path, help="write results here instead of stdout")
    args = parser.parse_args()

    terms = [term for term in args.terms if term.strip()]
    if not terms:
        parser.error("at least one non-empty term is required")
    keys = list(DOCS) if args.docs == "all" else [k.strip() for k in args.docs.split(",")]
    unknown = [key for key in keys if key not in DOCS]
    if unknown:
        parser.error(f"unknown --docs value: {', '.join(unknown)}")

    missing = [str(args.root / DOCS[key]) for key in keys if not (args.root / DOCS[key]).exists()]
    if missing:
        print("Not found:\n  " + "\n  ".join(missing), file=sys.stderr)
        return 2

    blocks: list[str] = []
    for key in keys:
        found = search_doc(key, args.root / DOCS[key], terms, args)
        print(f"{key}: {len(found)} page(s)", file=sys.stderr)
        blocks += found
    if not args.no_schemas:
        blocks += search_schemas(args.root / "schemas" / "json", terms)

    report = "\n".join(blocks) or "No matches."
    if args.output:
        args.output.parent.mkdir(parents=True, exist_ok=True)
        args.output.write_text(report + "\n", encoding="utf-8")
        print(f"Wrote {args.output}", file=sys.stderr)
    else:
        print(report)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
