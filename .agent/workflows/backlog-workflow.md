````markdown
# BACKLOG WORKFLOW
## Bold IDP Backlog Registration and Execution

---

# Purpose

Registers non-blocking validation gaps as backlog items, and executes registered items.

---

# Workflow

```text
reviewer
↓
spec-writer
↓
workflow-orchestrator
```

---

# Mode A - Registration

Triggered by the Validation workflow, the Harness rules, or manually.

1. **reviewer** analyzes validation gaps (Implemented vs Specification).
2. **reviewer** classifies each as Blocker or Non-Blocker per `.agent/backlog/BACKLOG-GUIDELINES.md`. Blockers are not backlogged; they fail the originating workflow.
3. **spec-writer** creates one artifact per non-blocker from `TEMPLATE-BACKLOG-ITEM.md`, ID `<Spec>-HF-<NNN>`, in `.agent/backlog/items/`.
4. **workflow-orchestrator** registers each item in `BACKLOG.md` (replacing "No backlog items registered." on first entry) and writes a registration report to `.agent/evidence/backlog/`.
5. **workflow-orchestrator** generates the backlog report.

Output:

```text
BACKLOG REGISTERED
```

---

# Mode B - Execution

Input:

```text
Workflow: Backlog
Backlog Item: <ID>
Task: <title>
Execution Mode: Autonomous
```

1. Load the item; confirm status is Open or Planned.
2. Set status In Progress (item and registry).
3. Route exactly like the Feature Workflow: Context Gate (`python .agent/tools/harness.py context start feature`), task-planner, api-implementer / implementer, test-engineer, reviewer, security-auditor.
4. On completion set status Completed, update `Last Updated`, add evidence.

---

# Rules

- Never weaken or bypass any gate to register or complete an item.
- Never register blockers.
- Never silently drop a gap.

---

# Success Criteria

✅ Gaps classified

✅ Items created and registered

✅ Evidence generated

✅ Registry consistent with item files

````
