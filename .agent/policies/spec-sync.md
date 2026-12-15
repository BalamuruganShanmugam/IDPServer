---
id: spec-sync
kind: policy
version: 1
appliesTo: [feature, bugfix, incident]
---

# Spec Sync — Bold IDP

`openspec/` is the source of truth. Every task starts by reading a spec, so a spec that
does not match the code misleads the next task. When a feature or bug fix changes product
code, the agent updates the spec **automatically, in the same task**. Do not ask the user
for permission; report what was changed in the final summary.

## When

Any `feature`, `bugfix` or `incident` task that changes product code under `src/`
(test-only changes do not count).

## What to update

1. **The linked spec** - the `spec.md` passed at the Context Gate SPEC step
   (for example `openspec/specs/schema-management/S-005R/spec.md`). Required.
   - Change the requirement, behaviour, acceptance-criteria and decision sections so they
     describe what was actually built or fixed: new or changed behaviour, fields,
     validations, error handling, authorization rules, API contract, decisions the user made.
   - Bug fix: record the corrected behaviour as the expected behaviour. If the spec was
     silent or wrong, add or fix the rule.
   - Keep the header unchanged, especially `Spec format: leaf-v3` (the Context Gate needs it).
   - Do not delete requirements that still apply. Mark removed behaviour as removed.
   - Do not invent scope. Describe only what the code now does and the requirement asked for.
2. **An Implementation Log row** - at the end of the spec, under a `# Implementation Log`
   heading (create it once if missing):

   ```markdown
   # Implementation Log

   | Date | Task | Work item | Type | What changed | Sections updated |
   |---|---|---|---|---|---|
   | 2026-11-20 | T-002 | IDP-1056926 | feature | Draft save now keeps unsaved field edits | R4, Acceptance Criteria |
   ```

3. **Other openspec documents, when affected** - if the change also alters something a cited
   document states (architecture notes, `openspec/specs/<domain>/spec.md` files, work packages,
   `openspec/specs/INDEX.md` scope line), update those too. Not checked by the harness, but required.

## Enforced by the harness

`task.py done` refuses a feature/bug task that changed `src/**` unless:

- the linked `spec.md` changed during the task,
- it still has `Spec format: leaf-v3`, and
- its `# Implementation Log` has an entry with the task id.

`--override` does not bypass this. Only a human can accept an out-of-date spec, with
`--approved-by "<name>"`, which is journalled.

## Order

Implement → run tests locally → **update the spec** → run gates → `task.py done`.
Spec edits do not make test evidence stale (the evidence fingerprint ignores `openspec/`).
