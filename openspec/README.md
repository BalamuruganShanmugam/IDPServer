# Bold IDP Server OpenSpec

This folder is the specification area for Bold IDP Server.

## Start here

1. `openspec/specs/INDEX.md`: pick the one leaf spec for the task.
2. `openspec/architecture/Server-Code-Map.md`: when only a file, route or symptom is known.
3. `openspec/architecture/Server-Known-Gaps.md`: defects already found.
4. `openspec/architecture/Server-Api-Map.md`: every route and permission.
5. SV-FOUNDATION (`openspec/specs/platform/server-foundation/spec.md`): read it with any leaf that touches shared code.

For current behaviour the leaf specs win over every other document here. `poc/`, `phase0/`, `phase1/`, `catalogs/`, `prompts/`, the other files in `architecture/`, the step documents under `architecture/asynchronous-processing/`, and `S005R-document-classification-lifecycle-foundation/` are planning and history. `.reference/` is copied demo code.

## Mapping from current harness documents

| Current harness document | OpenSpec location | Purpose |
|---|---|---|
| docs/harness/Product-Vision-Harness.md | openspec/vision/Product-Vision.md | Product vision and strategic direction |
| docs/harness/Phase-0-Platform-Foundation-Harness.md | openspec/phase0/Phase-0-Platform-Foundation.md | Platform foundation specification |
| docs/harness/Phase-1-Core-IDP-Harness.md | openspec/phase1/Phase-1-Core-IDP.md | Core IDP release specification |
| POC execution plan | openspec/poc/POC-Vision.md | Server POC vision and validation scope |
| Backend architecture guidance | openspec/architecture/Architecture-Principles.md | Service architecture baseline |
| Backend development rules | openspec/standards/Development-Standards.md | Engineering standards |
| Reference adoption plan | openspec/architecture/Document-Processing-Adoption-Plan.md | Syncfusion-based upload and extraction adaptation plan |

## Folder intent

- keep product and architecture specifications in one place
- keep implementation code in src/
- keep harness and control-plane files in .agent/
- use the OpenSpec folder as the human-readable specification source of truth
- treat the POC folder as the immediate delivery slice for server validation
- keep API, coding, and structure standards separate and versionable

## Recommended structure

- openspec/architecture/Architecture-Principles.md
- openspec/architecture/Server-Solution-Architecture.md
- openspec/architecture/Api-Architecture.md
- openspec/architecture/Application-Architecture.md
- openspec/architecture/Infrastructure-Architecture.md
- openspec/architecture/POC-Architecture.md
- openspec/architecture/Server-Project-Structure.md
- openspec/architecture/Document-Processing-Adoption-Plan.md
- openspec/catalogs/POC-Module-Catalog.md
- openspec/standards/Development-Standards.md
- openspec/standards/Coding-Standards.md
- openspec/standards/Server-Coding-Standards.md
- openspec/standards/API-Standards.md
- openspec/standards/AI-Generation-Rules.md
- openspec/vision/Product-Vision.md
- openspec/poc/POC-Vision.md
- openspec/poc/POC-Scope.md
- openspec/poc/POC-Mock-Data-Contract.md
- openspec/poc/Upload-API-POC-DRS.md
- openspec/poc/Processing-Status-POC-DRS.md
- openspec/poc/OCR-Processing-POC-DRS.md
- openspec/poc/Extraction-Processing-POC-DRS.md
- openspec/poc/Dashboard-API-POC-DRS.md
- openspec/prompts/server/README.md
- openspec/phase0/Phase-0-Platform-Foundation.md
- openspec/phase1/Phase-1-Core-IDP.md
