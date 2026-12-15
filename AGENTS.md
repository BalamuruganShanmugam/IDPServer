# AGENTS.md — Bold IDP Server

This repository's engineering rules live in **[`.agent/`](.agent/)** and are vendor-neutral: the same control plane governs Claude Code, GitHub Copilot, Cursor, Code Studio, Windsurf, Gemini, and a human with an editor.

## FIRST ACTION for any task (before reading any `src/**`)

Run the Context Gate. It prints the full routed workflow and its required references into your context, and records each gate:

```text
python .agent/tools/harness.py context start <bugfix|feature|refactor|api-change|performance|security|incident|test-backfill|dependency-upgrade|escalation> --task <T-id>
python .agent/tools/harness.py context pass <GATE> --task <T-id> --evidence "..." [--user-confirmed "<user's reply>"]
python .agent/tools/harness.py context check --task <T-id>     # CONTEXT READY or src/** stays locked
```

- Do **not** open, search or list `src/**` (or run `dotnet build` / `dotnet test` / package restore) until `context check` prints `CONTEXT READY`.
- If `context start` prints **ASK THE USER NOW**, stop and relay the question. Never block, defer or abandon another task yourself.
- For bugs, the `ISOLATION` gate requires you to run the bug-isolation interview in chat and pass the user's actual reply with `--user-confirmed`. Do not answer for the user.
- `task.py done` refuses a task whose Context Gate never reached `CONTEXT READY`.

## Naming & PR standard (every task, CI-enforced)

Branch `IDP-<ID>`, commit `<ID>: <summary>`, PR title `Bug(<ID>):` / `Feature(<ID>):`, PR body = `.agent/pr-templates/` exactly as-is. `<ID>` = ADO work item id or tracking issue (digits). Full rule: [`.agent/ONBOARDING.md`](.agent/ONBOARDING.md) → *Naming & PR Standard*. Create PRs with the cloud agent's built-in integration.

## Token-cost rules (read first)

Load only `.agent/ONBOARDING.md` at start. `task-loop.md`, `PROJECT-STATE.md`, `.agent/reference/**`, `docs/**` (index: `docs/INDEX.md`), `.agent/runtime/**` and skills (index: `.agent/skills/INDEX.md`, bodies in `.agent/skill-library/`) are opened **on demand only**. Tests: use `python .agent/tools/ctx.py test` and read the summary, never raw logs. Budget caps: `.agent/budget.yaml`.

## Read these first, in order (on demand, after ONBOARDING)

1. **[`.agent/ONBOARDING.md`](.agent/ONBOARDING.md)** — entry point: prime directives, source precedence, validation hierarchy, factory agents.
2. **[`.agent/workflows/task-loop.md`](.agent/workflows/task-loop.md)** — the operating loop. Follow it rather than improvising a workflow.
3. **[`.agent/PROJECT-STATE.md`](.agent/PROJECT-STATE.md)** — where the project actually is.
4. **[`docs/harness/Product-Vision-Harness.md`](docs/harness/Product-Vision-Harness.md)** — product vision and goals.
5. **[`docs/hlr/Phase1-Core-IDP-HLR.md`](docs/hlr/Phase1-Core-IDP-HLR.md)** — high-level requirements.
6. **[`docs/brd/Business-Requirements.md`](docs/brd/Business-Requirements.md)** — source of truth for backend scope.

```text
python .agent/tools/task.py status
python .agent/tools/harness.py doctor
python .agent/tools/harness.py gate run --lane inner
```

## The rules everything else rests on

1. **Measure, do not assert.** Any claim a tool can measure is decided by that tool. Narration is not proof.
2. **Never weaken a gate** to fit a change (policy: no-weakening).
3. **`NOT RUN` is never `PASS`.** Missing dependencies, missing tool, or skipped suite → record `NOT RUN`.
4. **One task in flight.** Adjacent work is emitted as a new task, not folded (policy: change-scope).
5. **Test first** from requirement + openspec, not from reading the code (policy: test-first).
6. **Minimal diff.** Refactor only code introduced for the current task. No formatting sweeps or drive-by improvements.
7. **Public API is a contract.** Removals/renames/narrowings are breaking changes (policy: public-api-stability).
8. **Autonomy has a boundary.** Park irreversible API, licensing, security, and scope decisions (policy: autonomy-boundary).
9. **Never suppress licensing** or embed keys in source code.
10. **Standard branch / commit / PR naming.** Branch `IDP-<ID>`, commit `<ID>: <summary>`, PR title `Bug(<ID>):` / `Feature(<ID>):`, body = `.agent/pr-templates/` as-is (policy: branch-and-pr).
11. **Gate failure → ask the user.** If any gate fails or cannot run, stop and ask: skip or fix? Never auto-fix or auto-skip (policy: gate-failure-ask-user).
12. **Dispose sandbox branches.** When a temporary sandbox branch serves its purpose and work is committed to the working branch, delete it locally and on remote before session ends (policy: sandbox-branch-disposal).
13. **Context before source.** Understand the complete goal: ORIENT → ROUTE → requirement → one spec → isolation/scope → Context Pack. No `src/**` read, `dotnet build`, or test before `GATE CONTEXT: LOCKED` (policy: context-before-source).
14. **Live preview / publish is a separate workflow.** Only when user *explicitly* asks. Never start a tunnel on your own (policy: preview-deploy).
15. **Spec sync.** Every feature or bug fix that changes `src/**` updates its `openspec` spec automatically, with an `# Implementation Log` row for the task; `task.py done` refuses otherwise (policy: spec-sync).
16. **Mandatory inner-lane harness before PR / completion.** Before opening a pull request or marking any feature or bugfix task complete, run `python3 .agent/tools/harness.py gate run --lane inner` in `bold-idp-server` (and in `bold-idp` if client code changed). If any required gate fails, fix the issue and rerun before proceeding; if a gate cannot execute due to environment limitations, report it as `BLOCKED`, never `PASS`. Do not open a pull request until all required inner-lane gates pass.

---

## Server-Specific Rules

### Backend-First Development

- **CQRS Pattern Enforcement:** Commands, Queries, and Event Handlers are separate, independently tested concerns. Do not mix read and write models.
- **Domain-Driven Design:** Aggregate roots, value objects, and domain events are the primary modeling tools. Do not model arbitrary technical layers.
- **Event-Driven Architecture:** External state changes are published as domain events. Do not use mutable shared references.
- **Entity Framework Core Contracts:** DbContext, entity configurations, and migrations are part of the persistence contract. Changes must be reviewed.
- **Asynchronous Processing:** Background jobs, event handlers, and long-running operations use the job queue. Do not block HTTP responses.
- **API Contracts First:** OpenAPI specifications are generated from controllers and contracts. Do not invent endpoints without specification.

### Security-First Implementation

- **Tenant Isolation:** Every query and command validates tenant context. Multi-tenant data leaks are critical failures.
- **Authorization Gates:** Role-based access control is enforced at the API and application layer. No authorization shortcuts.
- **Audit Trails:** Sensitive operations log audit events. Do not suppress audit logging for any reason.
- **Cryptography Standards:** Use platform cryptography libraries. Do not implement custom encryption.
- **Dependency Scanning:** Third-party packages are scanned for vulnerabilities. CVE failures block deployment.

### Infrastructure & Deployment

- **Infrastructure as Code:** All infrastructure changes are code-reviewed. No manual infrastructure changes.
- **Configuration Management:** Secrets are externalized from code. Configuration is environment-specific.
- **Database Migrations:** Schema changes are versioned and reversible. Breaking migrations are escalated.
- **Health Checks:** APIs expose health endpoints. Liveness and readiness probes are defined.
- **Logging & Monitoring:** Structured logging and metrics are collected. Observability is built in, not bolted on.

---

## This file is an adapter

It is a pointer, not a second source of truth. If it ever contradicts `.agent/`, **`.agent/` wins and this file is a bug to fix.** Put new rules in `.agent/`, never here.

Tier L1 · profile bold-idp-server · contract v1.0
