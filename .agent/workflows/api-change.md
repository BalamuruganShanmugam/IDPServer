---
id: api-change
kind: workflow
version: 1
appliesTo: [all]
invokes: [requirements-analyst, spec-writer, implementer, test-engineer, reviewer]
requires: [definition-of-done, release-readiness]
binding: [autonomy-boundary, spec-before-code, no-weakening, gate-failure-ask-user, spec-sync]
---

# api-change: the server REST API contract changes

## Context Gate

Before you read any `src/**` file, open the gate and pass each step:

```bash
python3 .agent/tools/harness.py context start api-change --task <T-id>
python3 .agent/tools/harness.py context pass <GATE> --task <T-id> --evidence "..."
python3 .agent/tools/harness.py context check --task <T-id>   # must print CONTEXT READY
```

Pass ORIENT, ROUTE, REQUIREMENT, SPEC (one leaf-v3 spec under `openspec/specs/`, found through `openspec/specs/INDEX.md`), SCOPE and LOCKED, in that order.

## Who owns the contract

The server owns the REST API contract under `/api/v1`. The server publishes it through OpenAPI (Swagger). The client (`bold-idp`) consumes that contract. A contract change starts here and may affect the client repository.

## 1. Classify the change (`requirements-analyst`)

| Class | Meaning | Path |
|---|---|---|
| Additive | New optional field, endpoint or query parameter; existing calls still work | Proceed |
| Behavioural | Same shape, different meaning (status, paging, defaults) | Park for the user |
| Breaking | Removed or renamed endpoint, field, route or status code | Park for the user |

Behavioural changes are the riskiest because no compiler flags them. Say so in the analysis.

## 2. Park breaking and behavioural changes

Write the change, its class, affected endpoints and known client calls, your recommendation and the alternatives to `.agent/DECISIONS-REQUIRED.md`, then ask the user. Removals and renames need user approval (policy `autonomy-boundary`). Mark the task blocked until the user answers.

## 3. Coordinate with the client

- Use the same ADO id in both repositories: branch `IDP-<ID>`, commit `<ID>: <summary>`.
- The server change lands first. The client must not call an endpoint or field that the deployed server does not serve.
- List every breaking change for the client repo (`bold-idp`) with the same ADO id, so the client team can plan its change.
- Link the server PR and the client PR to each other in both PR bodies.

## 4. Spec, then code (`spec-writer`, then `implementer`)

Update the openspec spec (`openspec/specs/<domain>/spec.md`) with the new request and response shapes before code. Change the controllers, CQRS commands and queries, and DTOs, then confirm the OpenAPI document shows the new shape. Keep the old shape during rollout when clients still use it. EF Core migrations must be reversible: write a working `Down` method. `test-engineer` adds `dotnet test` tests for the new shape, for error responses, for tenant isolation and for authorization.

## 5. Verify

```bash
python3 .agent/tools/harness.py gate run --lane inner --task <T-id>
python3 .agent/tools/harness.py gate run --lane all --scope full --task <T-id>
```

The inner lane runs 00-restore, 01-build, 02-lint, 03-test and 04-harness-verify. Full verification adds outer-lane 05-docker-build and 06-image-smoke, which build and start the `bold-idp-server:harness` image. If any gate fails or is NOT RUN, stop and ask the user "fix or skip?" (policy `gate-failure-ask-user`).

## 6. Review and close (`reviewer`)

Add the `# Implementation Log` row to the spec (policy `spec-sync`), then run `python3 .agent/tools/task.py done`. PR title: `Feature(<ID>): ...` or `Bug(<ID>): ...`.

## Definition of done

- [ ] Change classified; behavioural changes flagged
- [ ] Breaking or behavioural change approved by the user
- [ ] Breaking changes listed for the client repo with the same ADO id
- [ ] OpenAPI document matches the new contract
- [ ] Tenant isolation and authorization tests added
- [ ] EF migrations are reversible
- [ ] Server PR ready first; both PRs link each other
- [ ] Spec updated before code; Implementation Log row added
- [ ] Inner lane and full verification pass
