# S-011 Outbound Destinations and Environment Variables Specification

## Bold IDP - Integrations Module: Outbound Export Destinations & Secret Store

---

# Specification Metadata

| Property | Value |
|---|---|
| Specification ID | S-011 |
| Domain | Integrations (Outbound Destinations & Environment Variables) |
| Repositories | `bold-idp-server` (Backend / API) & `bold-idp` (Client / UI) |
| Status | DRAFT / SPEC APPROVED |
| Version | 1.0 |
| Depends On | `docs/requirements/Destinations-and-Environment-Variables-Requirements.md`, `docs/requirements/Integrations-Requirements.md`, S-009A |
| Reference Prototype | `openspec/reference_design/Bold IDP.html` (Integrations -> Destinations & Environment variables) |

---

## 1. Executive Summary & Purpose

This specification establishes the architectural, technical, API, data persistence, and UI implementation specifications for:
1. **Outbound Destinations (`dst` tab):** The configuration, validation, credential resolution, test connectivity, and delivery dispatch for outbound systems:
   - **REST API** (JSON/XML serialization, payload preview, sample dispatch, no field mapping)
   - **Database** (Unified connector for SQL Server & PostgreSQL with Step 1 Connection and Step 2 Table mode: Create New Table without exposing DDL vs. Existing Table with Auto Column Discovery and Column Mapping)
   - **SFTP** (JSON, XML, CSV, Excel formats, dynamic file naming pattern evaluation, companion Original PDF delivery toggle, and sample file transfer dispatch)
2. **Environment Variables (`env` tab):** Write-only, AES-GCM encrypted secret storage for tokens, database passwords, API keys, and private SSH keys, complete with masked fingerprints and referential integrity protection against deletion while referenced by active connectors (`env:VAR_NAME`).
3. **Wizard Step-by-Step UI Flow:** Linear modal navigation (`Next →`, `← Back`, `Save`, `Cancel`) with step-transition validation across all destination configuration dialogs.

---

## 2. Architecture & Domain Model

### 2.1 Domain Entities & Value Objects (`BoldIdp.Domain.Integrations`)

```text
                               ┌────────────────────────────────┐
                               │     EnvironmentVariable        │
                               ├────────────────────────────────┤
                               │ Id: Guid                       │
                               │ TenantId: string               │
                               │ Name: string (unique per tenant│
                               │ EncryptedValue: byte[]         │
                               │ Description: string            │
                               │ UpdatedAtUtc: DateTime         │
                               └───────────────▲────────────────┘
                                               │ referenced by
                                               │ "env:NAME"
┌──────────────────────────────────────────────┴─────────────────────────────┐
│                       IntegrationDestination (Aggregate Root)              │
├────────────────────────────────────────────────────────────────────────────┤
│ Id: Guid                                                                   │
│ TenantId: string                                                           │
│ Name: string                                                               │
│ Type: DestinationType (RestApi | Database | Sftp)                          │
│ IsPaused: bool                                                             │
│ Status: ConnectionStatus (Active | Paused | Degraded | Error)              │
│ Configuration: DestinationConfig (abstract / polymorphic JSON)             │
│ CreatedAtUtc: DateTime                                                     │
│ UpdatedAtUtc: DateTime                                                     │
│ LastDeliveredAtUtc: DateTime?                                              │
└──────────────────────────────────────┬─────────────────────────────────────┘
                                       │ executes
                                       ▼
┌────────────────────────────────────────────────────────────────────────────┐
│                       IntegrationDeliveryAttempt                           │
├────────────────────────────────────────────────────────────────────────────┤
│ Id: Guid                                                                   │
│ TenantId: string                                                           │
│ DestinationId: Guid                                                        │
│ DocumentId: Guid                                                           │
│ AttemptNumber: int                                                         │
│ Status: DeliveryStatus (Success | Failed | DeadLettered)                   │
│ HttpStatusCode / ErrorCode: string                                         │
│ LatencyMs: long                                                            │
│ ErrorMessage: string?                                                      │
│ AttemptedAtUtc: DateTime                                                   │
└────────────────────────────────────────────────────────────────────────────┘
```

### 2.2 Polymorphic Configuration Payloads

#### 2.2.1 REST API Configuration (`RestApiDestinationConfig`)
```csharp
public class RestApiDestinationConfig : DestinationConfig
{
    public string Url { get; set; } = string.Empty;
    public string Method { get; set; } = "POST"; // POST | PUT | PATCH
    public string Format { get; set; } = "JSON"; // JSON | XML
    public string AuthType { get; set; } = "None"; // None | Bearer Token | Basic Auth | API Key
    public string? SecretRef { get; set; } // e.g. "env:ERP_TOKEN"
    public string? HeadersJson { get; set; } // Key-value JSON string
    public string Schema { get; set; } = "Invoice";
}
```

#### 2.2.2 Database Configuration (`DatabaseDestinationConfig`)
```csharp
public class DatabaseDestinationConfig : DestinationConfig
{
    public string DbType { get; set; } = "SQL Server"; // "SQL Server" | "PostgreSQL"
    public string Server { get; set; } = string.Empty;
    public string Database { get; set; } = string.Empty;
    public string AuthType { get; set; } = "Password";
    public string User { get; set; } = string.Empty;
    public string SecretRef { get; set; } = string.Empty; // "env:VAR"
    public string Schema { get; set; } = "dbo"; // "dbo" or "public"
    public string Table { get; set; } = string.Empty;
    public string Mode { get; set; } = "create"; // "create" | "existing"
    public List<DatabaseColumnMapping> ColumnMappings { get; set; } = new();
}

public class DatabaseColumnMapping
{
    public string SourceField { get; set; } = string.Empty;
    public string TargetColumn { get; set; } = string.Empty;
    public string DataType { get; set; } = string.Empty;
    public bool IsPrimaryKey { get; set; }
}
```

#### 2.2.2.1 Child Tables (ABBYY FlexiCapture database export model)
The export payload is shaped like the schema (S005R FR-7D.5). The main table receives the document's single values; each schema table, group and multiple-items field is exported to its own table, one row per table row, group item or value, linked to the main row by the document key: the value of `linkField` written to the child table's key column.
- Configuration: `childTables` in each schema mapping, a JSON object keyed by the schema path of the source (`LineItems`, `PoNumbers`, `Accounts`, `Accounts.Transactions`), each `{ table, keyColumn, columnMap: { schemaColumn: dbColumn }, formats: { schemaColumn: format }, itemColumn? }`. An empty `table` or no mapped column skips the source; an empty `keyColumn` becomes `DocumentKey`.
- Nesting (ABBYY): `itemColumn` links nested rows to their parent item. For a repeating group it receives each row's item number; for a table or list inside a repeating group it receives the number of the group item the row belongs to. The client defaults it to `<Group>Item` for both, so the rows join.
- Rows are read from the structured payload by schema path; a source inside a repeating group collects the rows of every item.
- All tables are created when missing and written in one transaction; with Create missing columns, columns are added to child tables too. Formats work as for the main table.
- Not included: stored procedures, image export and other ABBYY export options.

#### 2.2.3 SFTP Configuration (`SftpDestinationConfig`)
```csharp
public class SftpDestinationConfig : DestinationConfig
{
    public string Host { get; set; } = string.Empty;
    public int Port { get; set; } = 22;
    public string AuthType { get; set; } = "SSH Key"; // "SSH Key" | "Password" | "SSH Key + Passphrase"
    public string Username { get; set; } = string.Empty;
    public string SecretRef { get; set; } = string.Empty; // "env:VAR"
    public string DestDir { get; set; } = string.Empty;
    public string Format { get; set; } = "JSON"; // "JSON" | "XML" | "CSV" | "Excel"
    public string NamingPattern { get; set; } = "{docType}_{id}_{date:yyyyMMdd_HHmmss}.{ext}";
    public bool IncludeOriginalPdf { get; set; } = false;
}
```

---

## 3. Secret Resolution & Security Subsystem

### 3.1 Encryption at Rest (`ISecretEncryptionService`)
- Encrypted using **AES-256-GCM** with tenant-specific authenticated data (`AAD = TenantId`).
- Encryption keys managed through platform key vault / configuration key.
- Values stored in database as nonce (12 bytes) + tag (16 bytes) + ciphertext.

### 3.2 Secret Resolution (`ISecretResolver`)
```csharp
public interface ISecretResolver
{
    Task<string> ResolveSecretAsync(string tenantId, string secretReference, CancellationToken cancellationToken = default);
}
```
- A connector field referencing `env:VAR_NAME` extracts `VAR_NAME` and queries the tenant's secret repository.
- If `VAR_NAME` does not exist or has an empty value, the test connection or delivery job fails with `SecretResolutionException` without exposing raw logs or connection strings.
- Plaintext secrets reside in memory strictly within scoped execution boundaries and are zeroed or disposed promptly.

### 3.3 Deletion Guard (Referential Integrity)
- When a user requests deletion of an environment variable (`DELETE /api/v1/integrations/variables/{name}`), the system queries all configured source and destination connector entities for references matching `env:{name}`.
- If any active references exist, the API returns `409 Conflict` with error code `VARIABLE_IN_USE` and a payload detailing the referencing connector names.

---

## 4. API Endpoints Specification

### 4.1 Outbound Destinations Endpoints (`/api/v1/integrations/destinations`)

| Method | Endpoint | Description |
|---|---|---|
| `GET` | `/api/v1/integrations/destinations` | List all outbound destinations for current tenant |
| `POST` | `/api/v1/integrations/destinations` | Create a new destination |
| `GET` | `/api/v1/integrations/destinations/{id}` | Get destination details by ID |
| `PUT` | `/api/v1/integrations/destinations/{id}` | Update destination configuration |
| `DELETE` | `/api/v1/integrations/destinations/{id}` | Delete destination (removes delivery routes) |
| `PATCH` | `/api/v1/integrations/destinations/{id}/state` | Toggle pause/resume (`{ "paused": true | false }`) |
| `POST` | `/api/v1/integrations/destinations/test` | Test connection for an ad-hoc or existing config |
| `POST` | `/api/v1/integrations/destinations/{id}/sample` | Dispatch sample payload or file transfer |
| `POST` | `/api/v1/integrations/destinations/database/discover-columns` | Query database schema catalog for column definitions |

#### Sample Request: Auto Column Discovery (`POST .../database/discover-columns`)
```json
{
  "dbType": "SQL Server",
  "server": "tcp:sql-finance.database.windows.net,1433",
  "database": "FinanceDW",
  "authType": "SQL Authentication",
  "user": "idp_writer",
  "secretRef": "env:ERP_TOKEN",
  "schema": "dbo",
  "table": "StagedInvoices"
}
```
#### Sample Response: Auto Column Discovery
```json
{
  "columns": [
    { "targetColumn": "inv_number", "dataType": "NVARCHAR(50)", "isPrimaryKey": true, "suggestedSource": "invoiceNumber" },
    { "targetColumn": "inv_date", "dataType": "DATE", "isPrimaryKey": false, "suggestedSource": "invoiceDate" },
    { "targetColumn": "vendor_name", "dataType": "NVARCHAR(150)", "isPrimaryKey": false, "suggestedSource": "vendorName" },
    { "targetColumn": "net_amount", "dataType": "DECIMAL(18,2)", "isPrimaryKey": false, "suggestedSource": "netAmount" },
    { "targetColumn": "tax_amount", "dataType": "DECIMAL(18,2)", "isPrimaryKey": false, "suggestedSource": "taxAmount" },
    { "targetColumn": "total_amount", "dataType": "DECIMAL(18,2)", "isPrimaryKey": false, "suggestedSource": "totalAmount" },
    { "targetColumn": "currency_code", "dataType": "VARCHAR(3)", "isPrimaryKey": false, "suggestedSource": "currency" }
  ]
}
```

### 4.2 Environment Variables Endpoints (`/api/v1/integrations/variables`)

| Method | Endpoint | Description |
|---|---|---|
| `GET` | `/api/v1/integrations/variables` | List variables (names, description, updated date; values masked as `••••••••`) |
| `POST` | `/api/v1/integrations/variables` | Create new secret variable (write-only value) |
| `PUT` | `/api/v1/integrations/variables/{name}` | Update description or rotate secret value |
| `DELETE` | `/api/v1/integrations/variables/{name}` | Delete variable (guarded against active references) |

#### Sample Error Response: Variable In Use (409 Conflict)
```json
{
  "error": "VARIABLE_IN_USE",
  "message": "Cannot delete variable 'ERP_TOKEN'. It is referenced by 2 active destination(s).",
  "referencingConnectors": [
    { "id": "dst_rest", "name": "Core ERP REST Endpoint", "type": "REST API" },
    { "id": "dst_db", "name": "Finance Warehouse", "type": "Database" }
  ]
}
```

---

## 5. UI/UX Interaction & Client Specification

### 5.1 Destinations Tab Grid (`dst`)
- Layout matches Sources tab: standard `.tw` table with columns `Name`, `Type`, `Status`, and row actions.
- Toolbar provides three primary buttons:
  - `Add REST API` (sets modal type to REST API)
  - `Add Database` (sets modal type to Database)
  - `Add SFTP` (sets modal type to SFTP)
- No provider dropdown in modal header (provider type is fixed based on initial creation button).
- Row actions:
  - `Edit`: Opens step-by-step modal populated with saved configuration.
  - `Pause` / `Resume`: Calls `PATCH .../state` to toggle execution without deleting configuration. Pill reflects `Active` (`.p-ok`) or `Paused` (`.p-n`).
  - `Delete`: Opens named confirmation dialog before invoking `DELETE`.

### 5.2 Wizard Step-by-Step Navigation Model
All destination configuration dialogs follow a strict sequential wizard flow:
```text
Step 1 (Settings / Connection)
  ├── Actions: [Cancel] ───────────► [Next →] (validates Step 1)
  ▼
Step 2 (Preview / Table / Format)
  ├── Actions: [Cancel] [← Back] ──► [Next →] (if 3 steps) OR [Save] (if 2 steps)
  ▼
Step 3 (Preview & Test Send - SFTP only)
  └── Actions: [Cancel] [← Back] ──► [Save]
```
- Step navigation buttons (`[data-stab]`) cannot skip forward over unvalidated required fields.
- Backward navigation (`← Back` or clicking earlier step tabs) is unconstrained and preserves user input.

### 5.3 Destination Details by Type

#### 5.3.1 REST API
1. **Step 1: Connection & Format**
   - Inputs: Destination Name, Endpoint URL, HTTP Method (`POST`, `PUT`, `PATCH`), Format (`JSON` or `XML`), Auth Type, Secret Reference (`env:VAR`), Custom Headers (JSON textarea).
2. **Step 2: Payload Preview & Sample**
   - Live payload preview formatted as JSON envelope (document metadata, confidence scores per field, line items) or XML schema.
   - Action: `Send Sample Payload` simulating live HTTP transmission and rendering simulated HTTP 200 response with latency.

#### 5.3.2 Database
1. **Step 1: Connection**
   - Database Provider Select: `SQL Server` or `PostgreSQL` (switching resets server/port defaults).
   - Inputs: Destination Name, Server/Host URL, Database Name, Auth Method, Username, Secret Reference (`env:VAR`).
   - Notice: `Schema` and `Table` inputs are strictly excluded from Step 1.
2. **Step 2: Table**
   - Table Mode: Radio choices for `Create New Table` and `Use Existing Table`.
   - Inputs: Schema Name (`dbo` or `public`), Target Table Name.
   - When `Create New Table`: DDL query block is hidden; renders friendly notice: *"The table is created on first delivery."*
   - When `Use Existing Table`: Displays `Auto Column Discovery` button, `+ Add Column` button, and column mapping grid (`Extracted Field`, `Database Column`, `Data Type`, `Primary Key (PK)`, `Delete`).
   - Tables, Groups and Repeating Fields (2.2.2.1): one section per schema table, group and multiple-items field with Table, Key Column, Item Number Column (repeating groups and the sources inside them) and a column per field (Format per column for existing tables), plus one Key Value (document field) select. There is no separate Line Items Table section.

#### 5.3.3 SFTP
1. **Step 1: Connection**
   - Inputs: Destination Name, SFTP Host, SSH Port (default 22), Auth Method, SSH Username, SSH Key/Password Secret (`env:VAR`), Target Remote Directory.
2. **Step 2: File Format & Naming**
   - Format Selection: `JSON`, `XML`, `CSV`, `Excel`.
   - File Naming Pattern: Expression input with tokens `{docType}`, `{id}`, `{date:yyyyMMdd_HHmmss}`, `{ext}`, `{vendor}` with live evaluated preview string.
   - Original PDF Delivery: Single checkbox toggle: *"Send the original PDF along with the data file"*. Reuses naming pattern with `.pdf` extension.
3. **Step 3: File Preview & Test Send**
   - Target remote path display.
   - Live format preview box (JSON, XML, CSV, or Excel sheet structure).
   - Action: `Send Sample File` simulating SSH-2 handshake and SFTP file transfer.

---

## 6. Delivery Runtime Engine (`S-011-RUNTIME`)

### 6.1 Trigger Seam
Delivery processing hooks directly into document state transition:
```csharp
if (document.Status == DocumentStatus.Completed && document.ReviewStatus == ReviewStatus.Approved)
{
    await _exportDispatcher.EnqueueOutboundDeliveriesAsync(document.TenantId, document.Id);
}
```

### 6.2 Idempotency & Delivery Guarantees
- Outbound REST payloads transmit header: `Idempotency-Key: bold-idp-{documentId}-{attemptNumber}`.
- Database writes execute inside a transaction using an upsert strategy (`MERGE` in SQL Server, `ON CONFLICT DO UPDATE` in PostgreSQL) keyed on designated primary key columns.
- SFTP uploads write to a temporary file (`{filename}.tmp`) and atomically rename upon completion.

---

## 7. Verification & Acceptance Criteria Matrix

| ID | Criteria | Verification Method |
|---|---|---|
| **AC-01** | Destinations outer view displays table with Name, Type, Status, and Actions (Edit, Pause/Resume, Delete). | Visual & automated UI check |
| **AC-02** | Toolbar contains distinct creation buttons for REST API, Database, and SFTP. | Visual & automated UI check |
| **AC-03** | Clicking Pause changes destination status to Paused and toggles button label to Resume without deleting record. | Automated unit/integration test |
| **AC-04** | Modals follow sequential wizard navigation (`Cancel`, `Next →`, `← Back`, `Save`); final step shows `Save`. | Automated UI interaction test |
| **AC-05** | REST API destination preview renders document envelope with metadata, field confidences, and line items without field mapping tab. | Automated payload format test |
| **AC-06** | Database modal allows switching between SQL Server and PostgreSQL inside Step 1; Step 1 omits schema/table inputs. | DOM inspection test |
| **AC-07** | Database Step 2 provides Create New Table (hides raw DDL) and Existing Table with Auto Column Discovery and column mapping. | UI interaction test |
| **AC-08** | SFTP modal provides JSON, XML, CSV, and Excel formats; Original PDF is a companion toggle, not a standalone format. | UI interaction test |
| **AC-09** | SFTP naming pattern evaluates variables `{docType}`, `{id}`, `{date:yyyyMMdd_HHmmss}`, `{ext}` in real-time. | String evaluation unit test |
| **AC-10** | Environment variables store secrets encrypted at rest; read operations return masked values (`••••••••`). A secret typed into a destination itself is stored in plain text (accepted risk, see `spec.md`). | Server security test |
| **AC-11** | Deletion of an environment variable referenced by any destination (`env:VAR`) is rejected with HTTP 409 Conflict naming the connectors. | API integration test |
| **AC-12** | Test connection actions verify host/credentials with simulated/live handshake feedback. | UI & API integration test |
| **AC-13** | Outbound export initiates automatically upon document approval and completion without human intervention. | End-to-end integration test |

# Implementation Log

| Task | Date | Change | Gates |
|---|---|---|---|
| IDP-1002 | 2026-12-01 | 2.2.2.1 child tables: `childTables` per schema mapping; one child table per schema table, group and multiple-items field; `InsertAsync` takes a list of child tables; create-mode main table skips child values; legacy line-items settings still delivered; delivery tests | `DestinationDeliveryTests` (17) PASS in an offline harness. Full solution build, `dotnet test` and the dispatcher's live SQL tests NOT RUN (NuGet unreachable in the authoring sandbox) |
| IDP-1006 | 2026-12-01 | 2.2.2.1: child tables read from the structured payload; `itemColumn` links nested rows to their parent item; legacy single line-items table (`lineItemsTable`, `lineItemsKey`, `lineItemsMap`, `lineItemsFormats`) removed; REST/SFTP send the nested payload | See S005R FR-7D.5 log row |
| 0001 | 2026-12-23 | Environment variables belong to the organisation of the signed-in user (`ITenantProvider`). The `X-Tenant-Id` request header no longer chooses an organisation for variables or for destination tests. `env:NAME` works for the AI key. Destinations, sources and exports, stored under the fixed integrations ID, use the organisation's variables. Migration `EnvironmentVariablesOfTheOrganisation` (PostgreSQL, SQL Server) moves saved variables; none is lost | `EnvironmentVariableTenantApiTests`, `EnvironmentVariableUpgradeTests` (both databases), `SecretResolverTests` PASS |
