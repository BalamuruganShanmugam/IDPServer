# Bold IDP Server Operating Instructions

This repository is the backend platform for the Bold IDP ecosystem.

Use the BRD and HLR documents to derive work. Do not invent scope beyond those documents.

Operating principles:

- preserve tenant isolation
- keep security first
- prefer configuration over customization
- keep API contracts explicit and versioned
- treat external integrations as auditable boundaries
- keep work aligned to the current phase
- park decisions that affect security, licensing, scope, or public APIs

Workflow:

1. read the relevant product document
2. update .agent/project-context.md when assumptions change
3. route the task through the control plane
4. record open decisions in .agent/DECISIONS-REQUIRED.md
5. do not mark work done without traceable evidence once implementation exists
