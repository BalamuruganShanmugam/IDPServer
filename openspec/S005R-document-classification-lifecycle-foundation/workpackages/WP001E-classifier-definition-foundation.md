# WP001E Classifier Definition Foundation

| Field | Value |
|---|---|
| Work Package ID | WP001E |
| Name | Classifier Definition Foundation |
| Parent Specification | S005R (`../spec.md`) |
| Priority | P0 |
| Dependencies | WP001C |
| Spec references | FR-7E, FR-4A, D6/D7. Planning only; no code was changed by this document. |
| Status | Ready for implementation workflow (planning only; no code changed). Added by architecture refinement R2. |

## Business Objective
Define the `classifier.json` contract so classification rules have one configuration source consumed by the Classification Engine.

## Scope
- `ClassifierDefinition`: keywords with optional weight (weak/strong), regex patterns, example phrases, threshold, confidence rules (contract), LLM escalation settings (default disabled, contract only).
- Effective threshold rule `max(package, global floor)` as a pure function.
- Matching conventions documented in XML docs: case-insensitive, whole word/phrase.

## Out Of Scope
Schema Registry runtime, validation/workflow/dynamic-forms/analytics/AI classification runtimes, package marketplace, Git integration, mapping and test execution, schema designer, package persistence, package APIs/controllers, client changes, EF Core migrations.

## Files Impacted
- src/BoldIdp.Domain/ (SchemaPackages)
- tests/BoldIdp.UnitTests/ClassifierDefinitionTests.cs (new)

## Architecture Requirements
- Reuse: contracts live in Domain (no vendor or Application references); pure logic in Application; no `*V2` types; no I/O; configuration assets only, not runtime engines.
- Governance: minimal diff, test first, additive public API with XML docs, tenant isolation unchanged, `NOT RUN` is never `PASS`.
- Integration: branch `IDP-<ID>`, commit `<ID>: <summary>` once an ID is assigned (Context Gate required before reading `src/**`).

## Acceptance Criteria
- Contract holds all FR-7E attributes; LLM escalation defaults to disabled.
- Effective threshold: package 0.70 with floor 0.5 -> 0.70; fallback package 0.50 -> 0.50.
- Threshold outside 0.0-1.0 rejected.
- No LLM or provider call exists.

## Validation Strategy
- Add failing tests from the acceptance criteria first (test-first policy).
- Run: `dotnet build`, `dotnet test` (unit, architecture, integration).
- Gate: dotnet build, unit, architecture and integration suites green (baseline: 480 unit, 2 arch, 119 integration; 4 pre-existing ApiSmokeTests failures). Any new failure: ask the user (gate-failure-ask-user).
- Unit: tests derived from the acceptance criteria, written first.
- Integration: API/pipeline tests through `WebApplicationFactory` where an endpoint or the processor is touched.
- Regression: full suite against the recorded baseline; no new failures.

## Risks
R20 (weak keywords), R15 (see ../risk-assessment.md).

## Rollback Strategy
Delete the new files; contracts are additive and unreferenced by persistence. Each WP is an independent commit set.
