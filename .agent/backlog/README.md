````markdown
# Enterprise Backlog Framework

The backlog captures **non-blocking** gaps found during validation so delivery can complete without losing them.

| File | Purpose |
|---|---|
| `BACKLOG.md` | Master registry of all backlog items |
| `BACKLOG-GUIDELINES.md` | Governance: creation rules, IDs, lifecycle, traceability |
| `TEMPLATE-BACKLOG-ITEM.md` | Template for each item artifact |
| `items/<ID>.md` | One artifact per item (created on registration) |

Related: `.agent/workflows/backlog-workflow.md`, `.agent/workflows/validation-workflow.md` (Backlog Registration), `.agent/evidence/backlog/` (reports).

## Executing a backlog item

```text
Workflow: Backlog
Backlog Item: T-XXXX-HF-001
Task: Implement Feature Enhancement
Execution Mode: Autonomous
```

The workflow-orchestrator routes it like a Feature (api-implementer / implementer), then updates the registry status.

````
