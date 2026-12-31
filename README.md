# Bold IDP Server

Bold IDP Server is the backend service platform for Bold IDP. It provides the APIs, orchestration services, integrations, and governance controls that support enterprise intelligent document processing workloads.

## Start here

1. AGENTS.md
2. .agent/instructions.md
3. .agent/project-context.md
4. docs/harness/Product-Vision-Harness.md
5. docs/harness/Phase-0-Platform-Foundation-Harness.md
6. docs/harness/Phase-1-Core-IDP-Harness.md
7. openspec/poc/POC-Vision.md

## Use Bold IDP inside another .NET app

- docs/guides/Hosting-Library-Guide.md
- samples/BoldIdp.Hosting.Sample/README.md

## Specification source of truth

- docs/brd/Business-Requirements.md
- docs/hlr/Phase0-Platform-Foundation-HLR.md
- docs/hlr/Phase1-Core-IDP-HLR.md
- openspec/README.md
- openspec/poc/POC-Vision.md
- openspec/poc/POC-Scope.md
- openspec/poc/POC-Mock-Data-Contract.md

## Immediate POC focus

- upload
- mock processing
- OCR response
- extraction response
- client visualization support

## Target client-server flow

Client

↓

Real API Call

↓

Server

↓

Mock Response

↓

Client document flow

## Current server contract direction

- POST /api/v1/documents/upload returns the upload acknowledgement with ingestion status
- GET /api/v1/documents returns the document repository list
- GET /api/v1/documents/{id} returns the document root record
- GET /api/v1/documents/{id}/status returns the canonical document lifecycle payload with document status, current stage, and progress

## Platform summary

The server is designed as a cloud-native backend with explicit service boundaries for identity, tenancy, processing orchestration, workflow state, integrations, reporting, and future AI-ready extension points.

Each customer has a separate installation. Several customers sharing one installation is not part of the initial release, so nothing
separates the data of two customers inside one installation.

## Core responsibilities

### Foundation services

- authentication and identity
- single sign-on
- user management
- role and permission management
- tenant management
- organization management
- audit services
- notification services
- configuration services

### Processing services

- document ingestion
- OCR orchestration
- classification orchestration
- extraction orchestration
- validation orchestration
- review and approval support
- workflow orchestration
- reporting services

### Enterprise integrations

- SAP
- Microsoft Dynamics 365
- Salesforce
- SharePoint
- REST APIs
- database connectors

## Solution architecture

```text
bold-idp-server
│
├── Identity Service
├── Tenant Service
├── User Service
├── Organization Service
├── Configuration Service
├── Audit Service
├── Notification Service
├── Ingestion Service
├── OCR Orchestration Service
├── Classification Service
├── Extraction Service
├── Validation Service
├── Review Service
├── Workflow Service
├── Integration Service
├── Analytics Service
└── Reporting Service
```

## Platform capabilities

### Security

- one installation per customer: each has its own server, web app, database and document storage
- RBAC enforcement
- API authorization
- audit logging
- encryption at rest
- encryption in transit

### Scalability

- horizontal scaling
- service isolation
- container ready
- cloud native deployment

### Reliability

- retry processing
- failure recovery
- health monitoring
- structured logging and diagnostics

## API features

- RESTful APIs
- OpenAPI documentation
- OAuth 2.0 support
- JWT authentication
- API versioning
- rate limiting

## Performance targets

- 10,000+ documents per day
- 500+ concurrent users
- 99.5% availability
- enterprise-scale processing

## Roadmap alignment

### Phase 0

- identity platform
- tenant platform
- administrative services
- audit framework

### Phase 1

- IDP processing engine
- workflow platform
- integrations
- analytics and reporting

### Future phases

- AI agent framework
- intelligent routing
- contract intelligence
- industry accelerators

## Related repository

- bold-idp

## License

Copyright © Syncfusion Inc.
All rights reserved.

## Docker

The API image is built from `Dockerfile`. The database (PostgreSQL, SQL Server or in-memory) and file storage (Local, S3, Azure Blob, Google Cloud Storage) are chosen by configuration (`Database__Provider`, `Storage__Provider`). See `deploy/DEPLOYMENT.md` and `deploy/docker-compose.yml` in the deployment package.

## Database migrations (EF Core, code first)

The schema is defined in C# (`src/BoldIdp.Infrastructure/Persistence/BoldIdpDbContext.cs`) and created by EF Core migrations,
one set per engine. The application applies them at start-up; customers never run `dotnet ef`.

```bash
dotnet tool install --global dotnet-ef --version "10.*"      # once per machine
./scripts/db/ef-migrations.sh add InitialCreate            # or: ./scripts/db/ef-migrations.ps1 add InitialCreate
./scripts/db/ef-migrations.sh script                       # release SQL for DBA-controlled sites -> artifacts/sql/
```

Change the model, add a migration with a descriptive name (`add AddUserTables`), commit the generated files, and ship them in the
next release. `PersistenceModelTests` fails when the model and the migrations disagree.

## Tests and code coverage

### Where the tests are

All tests are in the `tests` folder, in three projects:

| Project | What it tests |
|---|---|
| `tests/BoldIdp.UnitTests` | Single classes in isolation: extraction, classification, schema matching, reviews, intake, exports. Area subfolders: `Reviews/`, `Identity/`, `Exports/`, `Monitoring/`, `ApiIntake/`, `EmailIntake/`, `Persistence/`, `FolderIntake/`, `SftpIntake/`. |
| `tests/BoldIdp.IntegrationTests` | Parts working together through the API (requests, database, processing). |
| `tests/BoldIdp.ArchitectureTests` | Project rules, such as which layer may reference which. |

Sample data extractor outputs used by the extraction tests are in `tests/BoldIdp.UnitTests/Fixtures/Extraction/`.

### Run the tests

```bash
dotnet test                                  # all three projects
dotnet test tests/BoldIdp.UnitTests          # unit tests only
```

### Code coverage

No extra package is needed: `Microsoft.NET.Test.Sdk` includes Microsoft's coverage collector.

```bash
# 1. Run the tests and collect coverage (writes TestResults/**/*.cobertura.xml)
dotnet test --collect:"Code Coverage;Format=cobertura" --results-directory ./TestResults

# 2. Install the report tool (once per machine)
dotnet tool install -g dotnet-reportgenerator-globaltool

# 3. Build the HTML report, for BoldIdp code only (no test projects, third-party libraries or compiler-generated classes)
reportgenerator -reports:"TestResults/**/*.cobertura.xml" -targetdir:"coverage-report" -reporttypes:"HtmlSummary;Html" -assemblyfilters:"+BoldIdp.*;-*Tests" -classfilters:"-*<*"
```

Open `coverage-report/summary.html` (one page, opens quickly) or `coverage-report/index.html` (line-by-line view) in a browser.

- Without the filters the report holds thousands of classes and the browser may not finish loading it.
- Messages that a `RegexGenerator.g.cs` file "does not exist (any more)" are harmless: these generated files are not kept on disk, so their source cannot be shown.
- `TestResults/` and `coverage-report/` are generated output; do not commit them.
