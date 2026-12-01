---
id: task-loop
kind: workflow
version: 1
appliesTo: [all]
invokes:
  - requirements-analyst
  - spec-writer
  - task-planner
  - implementer
  - test-engineer
  - reviewer
requires:
  - definition-of-done
binding:
  - autonomy-boundary
  - no-weakening
  - spec-before-code
---

# Task Loop — Bold IDP Server

1. read the current product documents and project context
2. identify the work item and its phase
3. record assumptions and open decisions if needed
4. plan the task sequence
5. implement the task only if a source of truth exists
6. add or update verification once implementation exists
7. review the diff against the phase scope and risk boundary
8. mark the task done only when the checklist and evidence are satisfied
