---
id: refactor
kind: workflow
version: 1
appliesTo: [all]
invokes: [implementer, test-engineer, reviewer]
requires: [definition-of-done]
binding: [spec-before-code, no-weakening, gate-failure-ask-user, spec-sync]
---

# refactor: change structure, keep behaviour

## Context Gate

Before you read any `src/**` file, open the gate and pass each step:

```bash
python3 .agent/tools/harness.py context start refactor --task <T-id>
python3 .agent/tools/harness.py context pass <GATE> --task <T-id> --evidence "..."
python3 .agent/tools/harness.py context check --task <T-id>   # must print CONTEXT READY
```

Pass ORIENT, ROUTE, REQUIREMENT, SPEC (one leaf-v3 spec under `openspec/specs/`, found through `openspec/specs/INDEX.md`), SCOPE and LOCKED, in that order.

## The rule this workflow enforces

A refactor does not change behaviour. If behaviour must change, stop and reroute the task as `feature` or `bugfix`. The existing tests are the contract: they pass before and after, without edits.

## 1. Record the baseline

Run the inner lane and record the result in the task log:

```bash
python3 .agent/tools/harness.py gate run --lane inner --task <T-id>
```

If tests do not cover the code you will move, stop. Run the `test-backfill` workflow first. Refactoring untested code is a rewrite without a safety net.

## 2. State the goal and how to observe it

Write one sentence on what improves and how you will know. Examples: three copies of a query handler become one; a controller no longer uses `DbContext` directly; a test can now stub the document service. "Cleaner code" has no stopping point, so it is not a goal.

## 3. Transform in small steps (`implementer`)

- Make one transformation per commit and run the tests after each one. Small commits let `git bisect` find a later break.
- Do not edit tests. A test that must change means behaviour changed; reclassify the task.
- Keep public endpoints, request and response DTOs, and the database schema unchanged. If they must change, use the `api-change` workflow.

## 4. Verify

```bash
python3 .agent/tools/harness.py gate run --lane inner --task <T-id>
```

The inner lane runs 00-restore, 01-build, 02-lint, 03-test (`dotnet test`) and 04-harness-verify. If any gate fails or is NOT RUN, stop and ask the user "fix or skip?" (policy `gate-failure-ask-user`). Do not change a gate to make it pass.

Also confirm that `git diff` on test files is empty and the stated goal is now true.

## 5. Review (`reviewer`)

The reviewer reads the test diff first. A non-empty test diff is the first finding.

## 6. Sync the spec and close

Add an `# Implementation Log` row for the task in the openspec spec (policy `spec-sync`), then run `python3 .agent/tools/task.py done`.

Naming: branch `IDP-<ID>`, commit `<ID>: <summary>`, PR title `Feature(<ID>): ...`.

## Definition of done

- [ ] Test coverage existed, or was added first through `test-backfill`
- [ ] Tests pass without edits
- [ ] The stated goal is observable
- [ ] Public endpoints, DTOs and the schema are unchanged
- [ ] One transformation per commit
- [ ] Inner lane passes; spec Implementation Log row added
