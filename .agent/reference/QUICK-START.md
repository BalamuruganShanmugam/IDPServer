# Quick Start — Agent Files & Control Plane

**For the Bold IDP Server backend team**

---

## 30-Second Start

1. **Read in order:**
   ```
   .agent/AGENTS.md
   .agent/task-loop.md
   .agent/PROJECT-STATE.md
   ```

2. **Before any code work:**
   ```
   python .agent/tools/harness.py context start <type> --task <T-id>
   python .agent/tools/harness.py context check --task <T-id>
   ```
   Must print `CONTEXT READY` before opening `src/**`

3. **Do work with evidence:**
   ```
   dotnet build
   dotnet test
   git commit -m "<ID>: <summary>"
   ```

4. **Mark done with gates:**
   ```
   python .agent/tools/harness.py gate run --lane inner
   python .agent/tools/task.py done
   ```

---

## Key Rules (Never Break These)

| Rule | Why | Example |
|------|-----|---------|
| **Context before code** | Understand goal first | Run `context start` before touching `src/**` |
| **Measure, don't assert** | Proof matters | Show test pass, coverage, gate check — not narration |
| **One task at a time** | Scope stays clean | Adjacent work → new task, not this task |
| **Minimal diff** | Git history stays readable | Only code for this task; no formatting sweeps |
| **Test first** | Catch bugs early | Write tests from spec, not from code-reading |
| **Never weaken a gate** | Integrity stays high | If gate fails, ask user to skip or fix — never override |
| **CQRS is separate** | Read/write models distinct | Commands, Queries, Handlers are different types |
| **Tenant data isolated** | Multi-tenant safety | Every query/command validates tenant context |
| **API contracts explicit** | Versioning matters | OpenAPI generated from code; breaking changes escalated |
| **Async over blocking** | Performance matters | Long operations → background jobs; don't block HTTP |

---

## Factory Workflows (14 Types)

Route your work here:

| Type | Workflow | Trigger |
|------|----------|---------|
| Bug | `workflows/bugfix.md` | Observed ≠ Expected |
| Feature | `workflows/feature.md` | Net-new capability |
| API Change | `workflows/api-change.md` | Signature/type/behavior change |
| Performance | `workflows/performance.md` | Latency/throughput improvement |
| Security | `workflows/security.md` | Vulnerability, auth, crypto issue |
| Refactor | `workflows/refactor.md` | Pure restructure; no behavior change |
| Test Backfill | `workflows/test-backfill.md` | Add tests, no code change |
| Dependency Upgrade | `workflows/dependency-upgrade.md` | Package version bump |
| Incident | `workflows/incident.md` | Production failure; containment first |
| Escalation | `workflows/escalation.md` | Stuck; > 3 hypotheses failed |
| Specification | `workflows/specification-workflow.md` | Spec authoring/validation |
| Hotfix | `workflows/hotfix.md` | P0 production issue |
| Deploy | `workflows/deploy.md` | User: "publish" / "deploy" |
| Review | `workflows/reviewer.md` | PR review |

---

## Naming Standard (CI-Enforced)

Every branch, commit, PR must follow this:

```
Branch:        IDP-<ID>
Commit:        <ID>: <summary>
PR Title:      Bug(<ID>): <short>  OR  Feature(<ID>): <short>
PR Body:       .agent/pr-templates/bug.md  OR  feature.md (exact)
```

Example:
```
Branch:        IDP-1056926
Commit:        1056926: Add tenant isolation validation
PR Title:      Feature(1056926): Add tenant isolation validation
PR Body:       (use exact .agent/pr-templates/feature.md)
```

---

## Commands of Record

Use these; they're tested & gated:

```bash
# Proof stack
python .agent/tools/harness.py doctor           # Harness health
python .agent/tools/harness.py gate run --lane inner  # Inner gates
python .agent/tools/task.py status              # Current task status
python .agent/tools/task.py done                # Mark task complete (requires gates PASS)

# Build & test
dotnet build                  # Compile (inner gate: compile)
dotnet test                   # Tests (inner gates: tests, coverage)
dotnet run                    # API local (https://localhost:5001 or http://localhost:5000)

# EFCore
dotnet ef migrations add <name>       # Create migration
dotnet ef database update             # Apply migrations
dotnet ef dbcontext info              # Diagnostics

# Git
git branch --show-current              # Verify branch name
git log -1 --oneline                   # Verify commit message
git diff --staged                      # Review staged changes
```

---

## Backend Patterns (Enforce These)

### CQRS
```
Commands:    BoldIdp.Application/Features/*/Commands/
Queries:     BoldIdp.Application/Features/*/Queries/
Handlers:    BoldIdp.Application/Features/*/Handlers/
```

### Domain-Driven Design
```
Aggregates:   BoldIdp.Domain/*/AggregateRoot.cs
Value Objects: BoldIdp.Domain/*/ValueObject.cs
Domain Events: BoldIdp.Domain/Events/*.cs
Repositories: BoldIdp.Application/Repositories/*.cs
```

### Events
```
Published by: Commands via application service
Handled by:   Event handlers (separate from command handler)
Stored in:    Event store or audit log
```

### Tenant Isolation
```
Every Query:    Where(x => x.TenantId == tenantId)
Every Command:  Validate(command.TenantId == currentTenant)
Never Global:   Unfiltered queries are bugs
```

### API Contracts
```
Controllers:   BoldIdp.Api/Controllers/*.cs (generate OpenAPI)
Contracts:     BoldIdp.Contracts/Requests/*.cs, Responses/*.cs
Versions:      /api/v1/, /api/v2/ (breaking changes = new version)
```

---

## Gates (Before Marking Done)

All must PASS or be SKIPPED (with reason):

```
✓ Compile:     dotnet build
✓ Tests:       dotnet test  (must pass, coverage must meet threshold)
✓ CQRS:        Commands/Queries/Handlers separate? Yes
✓ DDD:         Aggregates/Value Objects/Events intentional? Yes
✓ EFCore:      Migrations reversible? Yes
✓ OpenAPI:     Contract validated? Yes
✓ Tenant:      Tenant isolation verified? Yes
✓ Security:    Auth/crypto/audit review done? Yes (if applicable)
✓ Review:      Code + architecture reviewed? Yes
```

---

## Evidence Location

Store evidence here:

```
.agent/evidence/
  ├─ requirements/         ← Spec, acceptance criteria
  ├─ specifications/       ← Domain model, architecture decisions
  ├─ planning/             ← Task breakdown, dependencies
  ├─ implementation/       ← Code changes, configs, architecture notes
  ├─ testing/              ← Test results, coverage, regression reports
  ├─ review/               ← Code review, approval, feedback
  ├─ security/             ← Security audit, vulnerability assessment
  └─ compliance/           ← Governance, architecture, ownership compliance
```

---

## Server-Specific Domains

### 1. Document Repository
**Files:** `BoldIdp.Api/Controllers/RepositoryController.cs`  
**Spec:** `docs/architecture/document-lifecycle-model.md`  
**Tests:** `tests/BoldIdp.IntegrationTests/Features/Repository/**`

### 2. Smart Extraction
**Files:** `BoldIdp.Application/Features/Extraction/**`  
**Spec:** `docs/architecture/extraction-field-contracts.md`  
**Tests:** `tests/BoldIdp.IntegrationTests/Features/Extraction/**`

### 3. Processing Status
**Files:** `BoldIdp.Api/Controllers/ProcessingStatusController.cs`  
**Spec:** `docs/architecture/document-lifecycle-model.md`  
**Tests:** `tests/BoldIdp.IntegrationTests/Processing/**`

### 4. Background Jobs
**Files:** `BoldIdp.BackgroundJobs/**`  
**Spec:** `openspec/architecture/asynchronous-processing/**`  
**Tests:** `tests/BoldIdp.IntegrationTests/BackgroundJobs/**`

---

## Troubleshooting

**Q: Can I start coding before `context check` prints `CONTEXT READY`?**  
A: No. Context gate locks `src/**` read until context is locked. Run context gate first.

**Q: Can I weaken a gate to make work fit?**  
A: No. If gate fails, ask user: skip or fix? Never override.

**Q: Can I commit to `main`?**  
A: No. Always use branch `IDP-<ID>`. CI rejects commits to `main`.

**Q: Can I skip tests?**  
A: Not for record. `NOT RUN` is not `PASS`. If tests fail/skip, investigate why.

**Q: Can I use `dotnet test --configuration Release`?**  
A: Only if it's in `.agent/harness.yaml` gates. Custom commands aren't factory-verified.

**Q: Can I do a formatting sweep while fixing a bug?**  
A: No. Minimal diff. Only code for this task. Formatting is a separate task.

**Q: Is CQRS optional?**  
A: No. Commands, Queries, Handlers must be separate types. This is non-negotiable.

**Q: Can I skip tenant validation?**  
A: No. Every query/command validates tenant. Multi-tenant leaks are production incidents.

**Q: Can I merge without review?**  
A: No. Code review + architecture review required before merge.

---

## Session Checklist

- [ ] Read `.agent/AGENTS.md` (this session or have it cached)
- [ ] Run `python .agent/tools/harness.py doctor` (harness healthy?)
- [ ] Run `python .agent/tools/task.py status` (what's current?)
- [ ] Resolve ADO `<ID>` (what's the tracking number?)
- [ ] Pick workflow type (bug/feature/etc.?)
- [ ] Run `python .agent/tools/harness.py context start <type> --task <T-id>`
- [ ] Wait for `context check` → `CONTEXT READY`
- [ ] Start work (branch, code, test, commit)
- [ ] Run `python .agent/tools/harness.py gate run --lane inner`
- [ ] All gates PASS?
- [ ] Run `python .agent/tools/task.py done`
- [ ] Clean up: `git branch -d <sandbox-branch>` if applicable
- [ ] End session

---

## Reference

| File | Purpose |
|------|---------|
| `/AGENTS.md` | Root entry point, server rules |
| `/.agent/AGENTS.md` | Control plane, governance, workflows |
| `/.agent/task-loop.md` | Session loop (orient → route → test → fix → gate → close) |
| `/.agent/PROJECT-STATE.md` | Current measured state |
| `/.agent/agents/workflow-orchestrator.md` | Execution authority, task decomposition |
| `/.agent/instructions.md` | Operating protocol |
| `/.agent/project-context.md` | Architecture map, boundaries |
| `/.agent/DECISIONS-REQUIRED.md` | Parking lot for escalations |

---

**Questions?** Check `.agent/AGENTS.md` → Conflicts section, or ask team lead.
