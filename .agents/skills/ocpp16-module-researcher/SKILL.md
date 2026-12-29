---
name: ocpp16-module-researcher
description: Research OCPP 1.6 protocol behaviour from the local spec PDFs, errata sheets and JSON schemas. Use when the user asks about an OCPP 1.6 / 1.6-J / 1.6-S message or flow (e.g. "how does StartTransaction work in 1.6", "RemoteStartTransaction.req fields", "what does ChangeConfiguration do"), 1.6 types and enumerations, standard configuration keys, feature profiles, smart charging, or the OCPP-J WebSocket/RPC framing. Do NOT use for OCPP 2.0.1 questions (use `ocpp-module-researcher`) or for implementation work in the codebase.
---

# OCPP 1.6 Module Researcher

Answer protocol questions from the documents in `docs/OCPP-1.6/`, not from memory
and not from 2.0.1 knowledge.

## Sources

| Key | File | Covers |
|---|---|---|
| `core` | `ocpp-1.6 edition 2.pdf` | Behaviour, messages, types, configuration keys |
| `core-errata` | `ocpp-1.6-errata-sheet.pdf` (2025-04) | Corrections to `core` |
| `json` | `ocpp-j-1.6-specification.pdf` | WebSocket connection, RPC framing, CallError codes, TLS |
| `json-errata` | `ocpp-j-1.6-errata-sheet.pdf` (2025-04) | Corrections to `json` and to the JSON schemas |
| `soap`, `soap-errata` | `ocpp-s-1.6-*.pdf` | SOAP transport; only when the user asks about 1.6-S |
| schemas | `schemas/json/*.json` | Wire format. Requests are `<Action>.json`, responses `<Action>Response.json` |

Where things live in `core`: section 3 general concepts (offline, transactions,
smart charging, metering), 4 operations initiated by the Charge Point, 5 operations
initiated by the Central System, 6 message fields, 7 types, 9 configuration keys.

## Workflow

1. **Search.** Pass the message names and the human-readable name; both are used.

   ```bash
   python3 .agents/skills/ocpp16-module-researcher/scripts/search_ocpp16.py \
       "RemoteStartTransaction.req" "RemoteStartTransaction.conf" "Remote Start Transaction"
   ```

   The default run covers `core`, `json`, both of their errata sheets and the schemas.
   For broad terms, write to a temp file with `-o` and read that. See `REFERENCE.md`.

2. **Follow the references.** Search again for the types and configuration keys the
   first results mention (e.g. `ChargingProfile`, `AuthorizeRemoteTxRequests`). Use
   `--full` with `--docs core --pages N` to read a whole page. Sections and errata
   entries often continue on the next page, so read that too. For a sequence or
   state diagram that extracts badly, view the PDF page itself.

3. **Apply the errata.** Never answer from `core` or `json` alone:
   - Errata entries override the spec text. Report the corrected behaviour and cite both.
   - Edition 2 already includes some entries, mostly the older ones. Compare the
     entry's "Old text" with the actual page before saying the spec is wrong.
   - The page and section numbers in errata headings do not reliably match edition 2.
     Locate the text by searching for it.
   - An entry can be superseded by a later one (e.g. the two on `Celcius`/`Celsius`).

4. **Compare the schema with the field table.** If cardinality, type or enum values
   differ, report the mismatch and look for it in `json-errata`. Do not silently pick one.

5. **Answer**, leaving out parts that do not apply:
   1. Direction and purpose (Charge Point ↔ Central System), and the feature profile.
   2. Call/response sequence with preconditions and side effects.
   3. Request fields: type, cardinality, meaning.
   4. Response fields and status values.
   5. Normative rules, quoting `SHALL` / `SHOULD` / `MAY`.
   6. Related configuration keys.
   7. Errata that change any of the above.

   Keep it to about 4 paragraphs unless the user asks for detail.

## 1.6 is not 2.0.1

- Use 1.6 terms: Charge Point, Central System, connector, idTag, `.req` / `.conf`,
  configuration key. Not CSMS, EVSE, variables or `TransactionEvent`.
- 1.6 has no use case ids or `FR.xx` requirement numbers. Cite the section and page.
- If something exists only in 2.0.1, say it is not in 1.6. Do not offer the 2.0.1
  behaviour as the 1.6 answer.

## Citations (mandatory)

- Follow every factual claim, including those in table cells, with its source inline:
  `(docs/OCPP-1.6/ocpp-1.6 edition 2.pdf:57, §5.14)`. In tables, a `Source` column is
  fine when one citation covers the row. For schemas, cite the file path.
- Use **PDF page numbers**, as the script prints them. The numbers printed on the pages
  are lower (by 5 in `core`).
- If a claim cannot be traced to a page, drop it or mark it
  `(inferred from <context>, not directly stated in spec)`.

## Neutrality (mandatory)

Report what the spec says and requires. Do not rank approaches or give recommendations
unless the spec itself does, in which case quote its normative keyword and cite it.

## Not covered locally

The 1.6 security extension (the OCA security whitepaper: security profiles,
`SignCertificate`, `SecurityEventNotification`, `SignedUpdateFirmware`, `GetLog`, …)
is a separate document that is not in the folder. If the topic is missing from the
local files, say so. Do not guess.
