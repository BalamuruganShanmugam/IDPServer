---
id: incident
kind: workflow
version: 1
appliesTo: [all]
invokes: [requirements-analyst, security-auditor, implementer, test-engineer, reviewer]
requires: [definition-of-done, security-review, release-readiness]
binding: [autonomy-boundary, no-weakening, gate-failure-ask-user, spec-sync]
---

# incident: a failure that affects users now

## Context Gate

Before you read any `src/**` file, open the gate and pass each step:

```bash
python3 .agent/tools/harness.py context start incident --task <T-id>
python3 .agent/tools/harness.py context pass <GATE> --task <T-id> --evidence "..."
python3 .agent/tools/harness.py context check --task <T-id>   # must print CONTEXT READY
```

Pass ORIENT, ROUTE, REQUIREMENT, SPEC (one leaf-v3 spec under `openspec/specs/`, found through `openspec/specs/INDEX.md`), ISOLATION and LOCKED. For ISOLATION, run the interview in `.agent/skills/bug-isolation/SKILL.md` in chat and pass the user's actual reply with `--user-confirmed "<reply>"`. Do not answer for the user.

## 0. Confirm it is an incident

It is an incident when users are affected now, tenant data is at risk, or a vulnerability is open to use. Otherwise route it as `bugfix` or `security`.

## 1. Contain first

Stop the impact before you diagnose: roll back to the previous server image tag, disable the feature, or revoke an exposed credential. Rollback and credential changes need the user's approval; ask, then record the time and the action. Diagnosis waits because every minute spent understanding is a minute of user impact.

## 2. Preserve evidence

Before any restart or redeploy, capture the server image tag, structured logs, the correlation id, the failing `/api/v1` request and response, and the commit SHA. A restart often destroys the state that explains the failure. If a credential was exposed, ask the user to rotate it and never paste its value anywhere.

## 3. Write the timeline

Record first occurrence, detection and containment with timestamps, and what changed just before (deploy, config, dependency, EF migration). Keep guesses in a separate, labelled section.

## 4. Isolate the bug

Run `.agent/skills/bug-isolation/SKILL.md` if ISOLATION has not produced a Bug Report yet. It decides whether the fault is in the server code, the database or a dependency. Use the correlation id to follow one request through the structured logs. A client fault moves to the `bold-idp` repository with the same ADO id.

## 5. Fix through the bugfix flow

Follow `.agent/workflows/bugfix-workflow.md`: a failing test that reproduces the failure, then the fix. Expedite it; do not skip steps. Then run:

```bash
python3 .agent/tools/harness.py gate run --lane inner --task <T-id>
python3 .agent/tools/harness.py gate run --lane all --scope full --task <T-id>
```

The inner lane runs 00-restore, 01-build, 02-lint, 03-test and 04-harness-verify. Full verification adds 05-docker-build and 06-image-smoke. If any gate fails or is NOT RUN, stop and ask the user "fix or skip?" (policy `gate-failure-ask-user`).

## 6. Close the gap

Ask why no gate caught this, and file the missing gate, test or policy as a new task. Add the spec `# Implementation Log` row (policy `spec-sync`) and run `python3 .agent/tools/task.py done`. Naming: branch `IDP-<ID>`, commit `<ID>: <summary>`, PR title `Bug(<ID>): ...`.

## Definition of done

- [ ] Contained, with time and action recorded
- [ ] Evidence preserved before any restart
- [ ] Exposed credentials rotated by the user
- [ ] Bug Report with Isolation Findings confirmed by the user
- [ ] Reproducing test added; inner lane and full verification pass
- [ ] Harness gap filed as a task
