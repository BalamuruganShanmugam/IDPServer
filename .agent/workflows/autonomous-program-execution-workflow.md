# Autonomous Program Execution Workflow

Bold IDP Enterprise Harness Workflow · Version 1.0 · Status: Approved · Classification: Enterprise Governance Workflow

## Purpose

Controlled, enterprise-grade autonomous delivery of approved specifications. The workflow owns:

- Work package selection, task execution and progress tracking
- Runtime state management and resumability
- Validation, review, security and compliance coordination
- Controlled failure recovery and governance enforcement
- Evidence generation and delivery readiness assessment

Users should not have to decide which work package to run, in what order, when to validate or review, when to stop or continue, how to resume, or how to recover from failure. The workflow manages the lifecycle.

## Enterprise Objectives

Specification-driven development, governance-first delivery, autonomous delivery, auditability, traceability, compliance, controlled execution, runtime awareness, resumability, enterprise-scale operations.

## Supported Repositories and Agent Routing

| Scope | Examples | Primary agent |
|---|---|---|
| Client repository | React, TypeScript, Syncfusion, routing, accessibility, UX workflows; Review / Repository / Upload experiences; UI components, review workspace, queue, viewer integration | `frontend-implementer` |
| Server repository | CQRS, DDD, MediatR, EF Core, application services, infrastructure, persistence, events, hosted services, domain logic, event processing | `implementer` |
| Shared API work | OpenAPI, contracts, API controllers, Swagger, versioning, endpoints | `api-implementer` |

## Entry Criteria

Start only when all planning artifacts exist: approved specification, feature decomposition, backlog, implementation plan, approved architecture, implementation roadmap.

Required files in `.agent/plans/`:

- `<Specification>-Feature-Decomposition.md`
- `<Specification>-Backlog.md`
- `<Specification>-Implementation-Plan.md`

Example: `S-004R-Feature-Decomposition.md`, `S-004R-Backlog.md`, `S-004R-Implementation-Plan.md`.

If any is missing, status is `BLOCKED` (Specification Gap); do not proceed.

## Startup Initialization

Before execution, and before any `src/**` access, run the Context Gate from `AGENTS.md` and read:

1. **Agent configuration** (`.agent/agents/`): `AGENT-MANIFEST.md`, `HARNESS-AGENT-RULES.md`
2. **Governance** (`.agent/governance/`): `ARCHITECTURE-INDEX.md`, `MODULE-OWNERSHIP.md`, `SPECIFICATION-OWNERSHIP.md`, `IMPLEMENTATION-ROADMAP.md`, `DEFINITION-OF-READY.md`, `DEFINITION-OF-DONE.md`
3. **Runtime** (`.agent/runtime/`): `PROJECT-MANIFEST.yaml`, `GOVERNANCE-MANIFEST.yaml`, `RUNTIME-STATE.yaml`, `WORKFLOW-STATE.yaml`
4. **Planning**: specification, feature decomposition, backlog, implementation plan

## Execution Lifecycle

```text
Requested
  -> Governance Validation -> Architecture Validation -> Dependency Validation -> Runtime Validation
  -> Work Package Selection
  -> Implementation -> Testing -> Review -> Security Review -> Compliance Review
  -> Package Approval -> Runtime State Update
  -> Next Work Package
  -> Final Validation -> Completed
```

## Runtime State

File: `.agent/runtime/RUNTIME-STATE.yaml`

```yaml
workflow: S-004R
repository: client
status: in_progress
current_work_package: WP-CS004R-06
completed_packages: [WP-CS004R-01, WP-CS004R-02, WP-CS004R-03]
failed_packages: []
blocked_packages: []
remaining_packages: [WP-CS004R-07, WP-CS004R-08]
```

The state file is updated after every package transition (selected, completed, failed, blocked). It is the single source of truth for resume.

## Work Package Discovery and Selection

Discover from the implementation plan, backlog and runtime state: work packages, dependencies, and completed / pending / blocked / failed sets.

Select the **next ready package**. A package is ready only when:

- all dependencies are complete
- ownership is valid
- architecture is valid
- roadmap is valid
- no blocking defect exists

Dependencies validated before execution: specification, backlog, work package, cross-team and repository dependencies.

## Task Loop (per work package)

```text
Load Package -> Validate Dependencies -> Implement Scope -> Run Tests -> Review
 -> Security Validation -> Compliance Validation -> Evidence Collection
 -> Approve Package -> Update Runtime State -> Select Next Package
```

One package in flight at a time. Adjacent work becomes a new backlog item, not scope creep.

## Validation Gates

### Client

Ownership, Dependency, Roadmap, Architecture, Protected Component, Viewer Preservation, Accessibility, Routing, State Management.

**Protected client components must never be replaced; only additive extension is allowed:** `DocumentViewerPanel`, `DocumentNavigationService`, `ViewerSynchronizationService`, `HighlightOverlayLayer`, `ExtractionViewerPage`.

### Server

Ownership, Dependency, Roadmap, Architecture, CQRS, DDD, EF Core, OpenAPI, Event Driven, Documentation.

## Loops

- **Testing**: unit, integration, regression, component and architecture tests. All must pass before advancing. A skipped or unrunnable suite is `NOT RUN`, never `PASS`.
- **Review**: requirements, acceptance criteria, architecture, governance, traceability, specification alignment. Output: review report.
- **Security**: required when the package touches authentication, authorization, audit, sensitive data, API endpoints, storage or infrastructure. Output: security report.
- **Compliance**: ownership, dependency, architecture, accessibility, runtime and security compliance.

## Evidence

Stored under `.agent/evidence/` for every completed package, in: `requirements/`, `planning/`, `implementation/`, `testing/`, `review/`, `security/`, `compliance/`.

## Autonomous Continuation

Continue automatically when: all tests passed, review passed, security passed, compliance passed, no blocking dependency, no governance violation. Then mark the package completed, update runtime state, execute the next package.

Allowed automatic continuation results: `PASS`, `PASS_WITH_ACCEPTED_RISK`, `COMPLETED_WITH_DOCUMENTED_TECHNICAL_DEBT`.

## Failure Handling

```text
Stop work package -> Capture failure -> Failure report -> Remediation item
 -> Update runtime state -> Mark package failed
```

For every failure create: decision record, backlog item, failure report, remediation plan. Update runtime state, backlog and evidence.

Per repository rule 11 (gate-failure-ask-user), a failed or unrunnable gate is surfaced to the user as skip-or-fix. The workflow never auto-fixes or auto-skips a gate.

## Blocked State

Transition to `BLOCKED` on: specification gap, architecture conflict, missing dependency, security failure, critical test failure, governance violation, ownership conflict. Execution stops.

## Risk Classification

- **Accepted risk** (workflow may continue): known technical debt, deferred enhancement, future optimization. Recorded as a backlog item.
- **Blocking risk** (workflow must stop): missing API contract, specification conflict, security vulnerability, architecture violation.

## Resume

Supported: agent restart, session restart, branch switch, runtime interruption, repository restart.

Resume from the **last successful work package** per `RUNTIME-STATE.yaml`. Never restart from the specification root.

## Release Readiness Gate (before specification closure)

100% work packages, reviews, evidence, compliance, security and validation complete; 0 critical defects; 0 blocking risks.

## Completion Criteria / Enterprise Definition of Done

- Governance and architecture approved; dependencies closed
- All work packages complete; no failed or blocked packages
- Testing complete; all reviews passed
- Security and compliance approved
- Evidence complete; runtime state finalized
- Final validation and release validation passed

## Final Workflow Report

Contents: workflow type, specification, repository, ownership, executed / failed / blocked packages, generated evidence, reports and compliance artifacts, security assessment, final status.

Allowed final status values: `COMPLETED`, `COMPLETED_WITH_RISKS`, `BLOCKED`, `FAILED`, `READY_FOR_TESTING`, `READY_FOR_REVIEW`, `READY_FOR_RELEASE`.

## Behaviour Examples

**Non-blocking issue**

```text
WP-08 -> known dependency missing -> backlog item created -> risk accepted -> continue
```

**Blocking issue**

```text
WP-06 -> specification conflict -> failure report -> runtime updated -> status BLOCKED -> stop
```

**After resolution**

```text
restart -> read runtime state -> resume from last successful work package -> continue
```

## Mandatory Stop Conditions

Specification gap, architecture violation, security failure, critical test failure, missing dependency, governance violation, ownership conflict.

## Success Criteria

Autonomous package selection, progression, validation and resume; governance-first execution; runtime, security and compliance awareness; audit-ready delivery; enterprise traceability.
