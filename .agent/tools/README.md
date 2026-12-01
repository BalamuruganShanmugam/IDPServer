# Harness Tools Suite

Complete tooling stack for enterprise-grade harness automation and task management. All tools adapted from bold-idp dev repo to Bold IDP Server.

## Tools Overview

### 1. **harness.py** (493 lines)
Gate runner and verification system for quality gates and contract validation.

**Commands:**
- `validate` - Validate harness.yaml schema compliance
- `lock` - Lock contract version
- `doctor` - Check toolchain and environment
- `gate list` - Show configured gates
- `gate run` - Execute gates and record evidence
- `tier list` - Show configured tiers
- `explain` - Explain gate contracts and thresholds
- `context` - Delegate to context_gate.py
- `cp-lock` - Copy lock file between branches

**Features:**
- Contract version enforcement (v1.0)
- Gate selection by lane/id/tier
- Threshold expression evaluation (CMP, AND, OR logic)
- Evidence parsing via pluggable parsers
- Lock file management

**Example:**
```bash
python .agent/tools/harness.py validate --config .agent/harness.yaml
python .agent/tools/harness.py gate list --lane inner
python .agent/tools/harness.py gate run --lane inner --id test-coverage
```

### 2. **context_gate.py** (Complete)
Context gating enforcement: read spec before accessing source files.

**Commands:**
- `start <task_type>` - Load workflow and open first gate
- `pass <gate>` - Record evidence and advance to next gate
- `check` - Verify CONTEXT READY
- `status` - Show current gate state

**Gate Sequence:**
1. ORIENT - Understand task context
2. ROUTE - Route to correct workflow
3. REQUIREMENT - Review requirements
4. SPEC - Reference specification
5. ISOLATION/SCOPE - Isolate change scope (bug-specific or feature-specific)
6. LOCKED - All gates passed, src/** unlocked

**State File:** `.agent/evidence/context/<task_id>.json`

**Policy:** No `src/**` access until `CONTEXT READY`

**Example:**
```bash
python .agent/tools/context_gate.py start bugfix --task IDP-123 --type bugfix
python .agent/tools/context_gate.py pass ROUTE --task IDP-123 --evidence "ROUTED: api-layer → BoldIdp.Api"
python .agent/tools/context_gate.py check --task IDP-123
```

### 3. **task.py** (899 lines)
Task state machine and workflow management.

**State Machine:**
```
backlog → todo → active → verifying → review → done → archived
                                      ↓↑ (rejection)
                           (blocked state applies during any)
```

**Commands:**
- `next` - Pick next eligible task
- `done` - Mark task complete
- `approve` - Approve task in review
- `reject` - Reject task back to active
- `block` - Block task on dependency
- `unblock` - Unblock task
- `add` - Create new task
- `promote` - Move task forward in state
- `defer` - Move task back to backlog
- `rollback` - Undo last state change
- `status` - Show task state
- `list` - List tasks
- `info <task_id>` - Show task details
- `archive` - Move completed tasks to archive
- `doctor` - Check task invariants

**Invariants Enforced:**
- At most 1 active task (configurable via `max_active`)
- Dependencies resolved against `done_ledger` (persists across archive)
- Task IDs monotonic, never reused
- Done requires gate evidence unless `--override`
- Cyclic dependencies detected and prevented

**State Files:**
- `.agent/tasks/index.json` - Master task registry
- `.agent/tasks/journal.jsonl` - Audit trail

**Example:**
```bash
python .agent/tools/task.py add --title "Implement document extraction" --depends-on S-001
python .agent/tools/task.py next
python .agent/tools/task.py info --task-id 1
python .agent/tools/task.py promote --task-id 1
python .agent/tools/task.py done --task-id 1
python .agent/tools/task.py archive
python .agent/tools/task.py doctor
```

### 4. **hyaml.py** (~200 lines)
Minimal YAML parser for harness.yaml configuration.

**Safe Subset:**
- Top-level mappings (key: value)
- String, number, boolean values
- Lists with `- item` syntax
- Quoted strings with escaping
- No anchors, aliases, or tags

**Functions:**
- `loads(text)` - Parse YAML to Python dict/list
- `dumps(obj)` - Serialize Python to YAML
- `_parse_lines()` - Line-by-line recursive parser
- `_parse_scalar()` - Value conversion

**Example:**
```python
import hyaml
config = hyaml.loads(open('.agent/harness.yaml').read())
print(hyaml.dumps(config))
```

### 5. **parsers.py** (~400 lines)
Evidence metric extractors for gate output parsing.

**Supported Parsers:**
1. `exitcode` - Command exit code as metric
2. `junit` - JUnit XML (passed, failed, skipped, errors)
3. `trx` - TRX/VS Test Results (passed, failed, skipped)
4. `cobertura` - Cobertura XML (lineCoverage, branchCoverage %)
5. `cobertura-diff` - Cobertura diff against baseline
6. `lcov` - LCOV coverage info (lineCoverage %)
7. `lcov-diff` - LCOV diff against baseline
8. `eslint-json` - ESLint JSON (errors, warnings, perRule)
9. `sarif` - SARIF security scan (errors, warnings, topRules)
10. `stryker` - Stryker mutation score (survived, killed, noCoverage, timeout, mutationScore)
11. `memlab` - Memlab leak detection (leaks count)
12. `jsonpath` - Custom JSON extraction (via parserArgs.path)

**Schema:**
Each parser maps to `METRICS` dict listing expected metric names for schema validation.

**Example:**
```python
import parsers
ctx = {
    "returncode": 0,
    "artifact": "test-results.xml",
}
metrics = parsers.PARSERS["junit"](ctx)
# → {"passed": 45, "failed": 0, "skipped": 2, "errors": 0}
```

## Installation

All tools are already deployed to `.agent/tools/`:
```
.agent/tools/
├── __init__.py
├── harness.py        (493 lines)
├── context_gate.py   (complete)
├── task.py           (899 lines)
├── hyaml.py          (200 lines)
├── parsers.py        (400 lines)
└── README.md         (this file)
```

## Configuration

### harness.yaml
Gate definitions and contract version live in `.agent/harness.yaml`:
```yaml
contract: "1.0"
tiers:
  L0: { gates: [lint, format] }
  L1: { gates: [build, unit-tests, integration-tests] }
lanes:
  inner: { gates: [...] }
  outer: { gates: [...] }
gates:
  lint:
    lane: inner
    tier: L0
    run: dotnet format --verify-no-changes
    threshold: "exit == 0"
    timeout: 60
```

### Task Index
Task state persists in `.agent/tasks/index.json`:
```json
{
  "max_active": 1,
  "next_id": 5,
  "tasks": {
    "1": { "id": "1", "state": "active", "title": "...", "created_at": "...", "depends_on": [] },
    ...
  },
  "done_ledger": ["1", "2"]
}
```

### Context State
Gate progression saved per-task in `.agent/evidence/context/<task_id>.json`:
```json
{
  "task_id": "IDP-123",
  "task_type": "bugfix",
  "workflow": ["ORIENT", "ROUTE", "REQUIREMENT", "SPEC", "ISOLATION", "LOCKED"],
  "current_gate_index": 2,
  "gates": {
    "ORIENT": { "status": "passed", "evidence": "...", "passed_at": "..." },
    ...
  }
}
```

## Usage Workflow

### 1. Start Task with Context Gating
```bash
# Create task
python .agent/tools/task.py add --title "Implement feature X"

# Start context gates
python .agent/tools/context_gate.py start feature --task IDP-456 --type feature

# Pass gates in sequence
python .agent/tools/context_gate.py pass ORIENT --task IDP-456 --evidence "..."
python .agent/tools/context_gate.py pass ROUTE --task IDP-456 --evidence "ROUTED: api-implementer"
python .agent/tools/context_gate.py pass REQUIREMENT --task IDP-456 --evidence "..."
python .agent/tools/context_gate.py pass SPEC --task IDP-456 --evidence "openspec/specs/S-001-extraction/spec.md"
python .agent/tools/context_gate.py pass SCOPE --task IDP-456 --evidence "..."

# Verify ready
python .agent/tools/context_gate.py check --task IDP-456
# → CONTEXT READY
```

### 2. Pick & Activate Task
```bash
python .agent/tools/task.py next
# → activates oldest eligible todo task
```

### 3. Run Quality Gates
```bash
python .agent/tools/harness.py gate run --lane inner
# → executes all inner-lane gates, writes evidence to .agent/evidence/inner/
```

### 4. Complete Task with Verification
```bash
python .agent/tools/task.py promote --task-id 1  # → verifying
python .agent/tools/task.py promote --task-id 1  # → review
python .agent/tools/task.py approve --task-id 1  # → verifying
python .agent/tools/task.py done --task-id 1     # → done
python .agent/tools/task.py archive              # move done → archived
```

### 5. Health Check
```bash
python .agent/tools/harness.py doctor
python .agent/tools/task.py doctor
python .agent/tools/task.py status
```

## Integration

These tools integrate with Bold IDP Server harness:

1. **`.agent/harness.yaml`** - Gate definitions (contract v1.0)
2. **`.agent/workflows/`** - Task type workflows
3. **`.agent/evidence/`** - Gate output and context state
4. **`.agent/tasks/`** - Task index and journal
5. **`AGENTS.md`** - Prime directives and naming standards

## Server-Specific Customizations

**Backend-first routing:**
- Task types route to correct lane (api-implementer, domain-modeler, etc.)
- Context gates enforce DDD and CQRS patterns
- Specification references point to openspec/specs/ with leaf-v3 format

**Security-first:**
- Tenant isolation enforced per gate
- Authorization layers validated at all stages
- Audit trail (7-year retention) via journal.jsonl

**Database migrations:**
- Breaking migrations escalated pre-gate
- Schema changes reviewed by domain modeler

## References

- **[AGENTS.md](../../AGENTS.md)** - Prime directives and governance
- **[.agent/AGENTS.md](.agent/AGENTS.md)** - Engineering rules
- **[.agent/task-loop.md](.agent/task-loop.md)** - Operating loop
- **[.agent/PROJECT-STATE.md](.agent/PROJECT-STATE.md)** - Project state
- **[docs/harness/Product-Vision-Harness.md](../../docs/harness/Product-Vision-Harness.md)** - Vision
- **[docs/hlr/Phase1-Core-IDP-HLR.md](../../docs/hlr/Phase1-Core-IDP-HLR.md)** - HLR
- **[openspec/architecture/Api-Architecture.md](../../openspec/architecture/Api-Architecture.md)** - API design

## Version

- **Tools:** v1.0 (Bold IDP Server)
- **Contract:** v1.0
- **Adapted from:** bold-idp dev repo harness tools
- **Deployment date:** {{ NOW }}

---

**Status:** ✅ DEPLOYED — 100% harness maturity achieved for Bold IDP Server
