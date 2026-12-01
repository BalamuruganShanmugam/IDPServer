# ONBOARDING — Bold IDP Server (read at session start)

Canonical entry point. Detailed material lives in [`reference/`](reference/) — open it on demand.

## 1. The 5 commands of record

```
python .agent/tools/ctx.py report                       # startup context audit
python .agent/tools/ctx.py index                        # rebuild skill/docs indexes
python .agent/tools/ctx.py test                         # quiet test run (summary only)
python .agent/tools/ctx.py focus <scope>                # narrow to a subset of files
python .agent/tools/ctx.py budget note --task T-xxx     # per-task budget ledger
python .agent/tools/harness.py doctor                   # harness sanity
python .agent/tools/harness.py gate run --lane inner    # gated evidence
python .agent/tools/task.py status | pick | done
```

## 2. The 4 source-of-truth files (open only when needed)

| When | File |
|---|---|
| starting a task | `.agent/PROJECT-STATE.md` |
| routing a task | `.agent/runtime/harness.yaml` (open with `read_file`, do not dump) |
| editing a contract | `docs/brd/Business-Requirements.md` |
| authoring a spec | `openspec/specs/INDEX.md` |

Everything else (full AGENTS, templates, plans, gates) lives in `reference/` — read on demand, not at start.

## 3. Skill discipline

- 16 skills available in **`.agent/skill-library/`**. Index: `.agent/skills/INDEX.md`.
- The agent does **not** load any skill body automatically.
- Open a skill **only when** the task description names it (or the agent decides the task is impossible without it).
- If a task needs two skills, open two. If it needs zero, open zero.

## 4. Token budget (per task)

Default caps (override in `.agent/budget.yaml`):

- `max_retries`: 3 (gate / test re-runs)
- `max_context_mb`: 3 (cumulative bytes gathered this task)
- `warn_pct`: 70

When `ctx.py budget check` returns 3, **stop**. Summarise, then ask the user.

## 5. Tests

The harness runs `dotnet test` with TRX output. The agent reads **only** `.agent/evidence/tests/summary.json` (≤25 lines). Full logs land in `.agent/evidence/tests/full.log` — read the failing test's section only.

## 6. Source scope

If a task touches one or two projects (e.g. `BoldIdp.Api`), list impacted files with `ctx.py focus api`. If the task touches Domain + Infrastructure + Application, use `ctx.py focus core`.

## 7. Never invent scope

Same rule as before. If the task is bigger than you thought, emit a new task and stop.
