---
id: test-backfill
kind: workflow
version: 1
appliesTo: [all]
invokes: [test-engineer, reviewer]
requires: [definition-of-done]
binding: [spec-before-code, no-weakening, gate-failure-ask-user, spec-sync]
---

# test-backfill: add tests to untested code

## Context Gate

Before you read any `src/**` file, open the gate and pass each step:

```bash
python3 .agent/tools/harness.py context start test-backfill --task <T-id>
python3 .agent/tools/harness.py context pass <GATE> --task <T-id> --evidence "..."
python3 .agent/tools/harness.py context check --task <T-id>   # must print CONTEXT READY
```

Pass ORIENT, ROUTE, REQUIREMENT, SPEC (one leaf-v3 spec under `openspec/specs/`, found through `openspec/specs/INDEX.md`), SCOPE and LOCKED, in that order.

## The rule this workflow enforces

Pin what the code does today; do not correct it. If a test shows a bug, the test still asserts the current behaviour, and the bug becomes a separate `bugfix` task. Fixing while you pin leaves you with no baseline.

## 1. Choose the scope

Cover the code a real task needs, not a whole module. In order of priority:

1. Code the current or next task will change (often before a `refactor`)
2. Files that change often
3. Risky paths: authentication, tenant isolation, authorization and role handling, token issuing, `/api/v1` endpoints
4. Anything else, usually never

## 2. Observe behaviour by running the code (`test-engineer`)

Run handlers, services and endpoints through `dotnet test` and record what they return. Reading the code shows intent; running it shows what ships. For each unit, cover the main path, boundaries, empty or missing data, error responses and side effects such as database writes or events.

## 3. Pin the behaviour

Assert on observed output. Name each test for the behaviour, for example `returns_404_when_document_belongs_to_another_tenant`. Use xUnit tests. A snapshot is acceptable for output you do not yet understand, such as a large JSON response.

## 4. Record surprises

Anything that looks wrong goes in the task log and becomes a `bugfix` task. Leave a comment on the pinned test so nobody "fixes" the test instead of the code:

```csharp
// Pins current behaviour, which looks wrong: see T-042.
// Fix the code under T-042, then update this assertion.
```

## 5. Verify

```bash
python3 .agent/tools/harness.py gate run --lane inner --task <T-id>
```

New tests must pass against unchanged source. Check the `03-test` gate and its trx result. If any gate fails or is NOT RUN, stop and ask the user "fix or skip?" (policy `gate-failure-ask-user`).

## 6. Review and close (`reviewer`)

The reviewer confirms that source files are unchanged and that each test would fail if the behaviour changed. Add the spec `# Implementation Log` row (policy `spec-sync`) and run `python3 .agent/tools/task.py done`. Naming: branch `IDP-<ID>`, commit `<ID>: <summary>`, PR title `Feature(<ID>): ...`.

## Definition of done

- [ ] Scope justified by a task, a change hotspot or a risky path
- [ ] Behaviour found by running the code
- [ ] Current behaviour pinned, including anything that looks wrong
- [ ] Surprises filed as `bugfix` tasks and referenced in comments
- [ ] No source file changed; inner lane passes
