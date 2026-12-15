---
id: context-before-source
kind: policy
version: 1
appliesTo: [all]
---

# Context Before Source — Bold IDP

Restates `AGENTS.md` rule 13 and the *FIRST ACTION* section. No new rules.

Understand the complete goal first: ORIENT → ROUTE → REQUIREMENT → one spec (SPEC) → ISOLATION or SCOPE → LOCKED (the Context Pack).

- Do not open, search or list `src/**`, restore packages, build or run tests until `python3 .agent/tools/harness.py context check --task <id>` prints `CONTEXT READY`.
- The SPEC step takes the one leaf chosen in `openspec/specs/INDEX.md`.
- If `context start` prints **ASK THE USER NOW**, stop and relay the question. Never block, defer or abandon another task yourself.
- For bugs, ISOLATION needs the bug-isolation interview in chat and the user's actual reply in `--user-confirmed`. Do not answer for the user.
- `task.py done` refuses a task whose Context Gate never reached `CONTEXT READY`.
