---
id: product-bootstrap
kind: workflow
version: 1
appliesTo: [all]
invokes:
  - requirements-analyst
  - spec-writer
  - task-planner
requires:
  - definition-of-done
binding:
  - autonomy-boundary
  - spec-before-code
---

# Product Bootstrap — Bold IDP Server

1. confirm the source documents
2. establish the project context and phase scope
3. identify parked decisions
4. create the initial execution plan
5. prepare the repository for implementation once the stack is chosen
