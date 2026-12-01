# Bold IDP Server Project Context

## Project summary

Bold IDP Server is an enterprise backend platform for multi-tenant intelligent document processing.

The documented product scope covers:

- platform foundation and security services
- tenant management and governance
- identity, user, role, and organization services
- document ingestion and repository services
- OCR, classification, extraction, and validation orchestration
- human review, approval, and workflow APIs
- enterprise integrations and reporting
- future AI-ready backend extension points

## Immediate delivery focus

The current delivery focus is the enterprise document work inbox and review workspace backbone, with S-001 smart extraction verification and S-002 extraction persistence as hard gates before any highlight-rich review implementation, including:

- repository / inbox listing
- status
- classification viewer
- extraction viewer
- review workspace aggregation
- assignment support
- dashboard summary support
- smart extraction verification
- extraction persistence
- extraction response contract hardening

The upload endpoint should accept multipart document files and return normalized processing details to the client without any UI layer.

The repository must function as the primary entry point into the review workspace while remaining lifecycle-aligned.

The extraction viewer must remain API-driven, lifecycle-aligned, and ready for review routing and verification metadata.

## Specification sources

The canonical human-readable specification area is the top-level openspec/ folder.

### openspec mapping

- openspec/architecture/Architecture-Principles.md
- openspec/architecture/Server-Solution-Architecture.md
- openspec/architecture/Api-Architecture.md
- openspec/architecture/Application-Architecture.md
- openspec/architecture/Infrastructure-Architecture.md
- openspec/architecture/POC-Architecture.md
- openspec/architecture/Server-Project-Structure.md
- openspec/architecture/Document-Processing-Adoption-Plan.md
- openspec/standards/Development-Standards.md
- openspec/standards/Coding-Standards.md
- openspec/standards/Server-Coding-Standards.md
- openspec/standards/API-Standards.md
- openspec/standards/AI-Generation-Rules.md
- openspec/vision/Product-Vision.md
- openspec/catalogs/POC-Module-Catalog.md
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

The harness documents in docs/harness/ are the control-plane and delivery baseline references.

## Architecture map

### Foundation layer

- authentication and identity
- SSO
- user management
- role-based access control
- tenant management
- organization management
- audit and compliance
- notifications
- administration APIs
- configuration center

### Processing layer

- ingestion
- repository
- mock processing orchestration
- OCR response simulation
- extraction response simulation
- status routing

### Integration layer

- REST APIs
- SAP
- Microsoft Dynamics 365
- Salesforce
- SharePoint
- database export targets

### Insight layer

- dashboards
- operational reporting
- compliance reporting
- SLA and throughput visibility

### AI readiness layer

- orchestration hooks for model-assisted services
- summarization endpoints
- conversational retrieval support
- contract intelligence extensions
- future copilots and agents

## Boundaries

- tenant data must remain isolated
- security controls may not be weakened without human approval
- scope expansions beyond the BRD / HLR belong in .agent/DECISIONS-REQUIRED.md
- product documents are the source of truth until implementation manifests exist

## Risk-gated paths

- authentication and identity
- SSO and MFA
- tenant and organization management
- RBAC and permission changes
- audit logging and retention
- integrations and exports
- workflow routing and approval logic
- security configuration and policies
- any public API or contract surface
- model, prompt, or agent orchestration surfaces
- POC response contracts and status semantics

## Knowledge sources

- docs/brd/Business-Requirements.md
- docs/hlr/Phase0-Platform-Foundation-HLR.md
- docs/hlr/Phase1-Core-IDP-HLR.md
- docs/harness/Product-Vision-Harness.md
- docs/harness/Phase-0-Platform-Foundation-Harness.md
- docs/harness/Phase-1-Core-IDP-Harness.md
- openspec/catalogs/POC-Module-Catalog.md
- openspec/architecture/POC-Architecture.md
- openspec/architecture/Server-Project-Structure.md
- openspec/poc/POC-Vision.md
- openspec/poc/POC-Scope.md
- openspec/poc/POC-Mock-Data-Contract.md
- openspec/poc/Upload-API-POC-DRS.md
- openspec/poc/Processing-Status-POC-DRS.md
- openspec/poc/OCR-Processing-POC-DRS.md
- openspec/poc/Extraction-Processing-POC-DRS.md
- openspec/poc/Dashboard-API-POC-DRS.md
- openspec/architecture/Architecture-Principles.md
- openspec/architecture/Server-Solution-Architecture.md
- openspec/architecture/Api-Architecture.md
- openspec/architecture/Application-Architecture.md
- openspec/architecture/Infrastructure-Architecture.md
- openspec/architecture/Document-Processing-Adoption-Plan.md
- openspec/standards/Development-Standards.md
- openspec/standards/Coding-Standards.md
- openspec/standards/Server-Coding-Standards.md
- openspec/standards/API-Standards.md
- openspec/standards/AI-Generation-Rules.md
- openspec/vision/Product-Vision.md
- openspec/phase0/Phase-0-Platform-Foundation.md
- openspec/phase1/Phase-1-Core-IDP.md

## Skill slots

- requirement decomposition
- architecture alignment
- phase planning
- security review preparation
- release readiness preparation
- future implementation scaffolding
- repository structure governance

## Testing approach

At bootstrap, verification is document-centric:

- traceability from BRD to HLR to harness docs
- consistency of phase scope
- consistency of risks and approval points

When implementation arrives, the first evidence gates should be build, test, diff coverage, API contract validation, and security scanning.

## Known debt

- no implementation manifests are present yet
- no generated lock file has been created yet
- no executable gates are configured yet
- stack selection remains tentative until implementation files exist
