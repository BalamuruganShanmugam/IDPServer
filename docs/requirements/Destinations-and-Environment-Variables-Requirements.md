# Requirements: Outbound Destinations and Environment Variables

**Document ID:** REQ-INTEGRATIONS-DEST-ENV-001  
**Status:** Approved for Implementation  
**Target Systems:** Bold IDP Server (`bold-idp-server`, ASP.NET Core) and Bold IDP Client (`bold-idp`, React / TypeScript)  
**Reference Design:** `openspec/reference_design/Bold IDP.html` (`S.view = "integrations"`, tabs: `dst` and `env`)

---

## 1. Overview and Purpose

This document defines the functional, technical, data, API, and UI requirements for two tabs within the Bold IDP Integrations module:

1. **Destinations tab (`dst`):** Delivery of approved document extraction results to outbound endpoints (REST API, Database, and SFTP).
2. **Environment variables tab (`env`):** Secure storage, rotation, and referencing of encrypted secrets (tokens, connection strings, API keys, and passwords).

The requirements reflect the verified prototype design.

---

## 2. Global Architectural Principles

1. **Tenant Isolation:** Every destination and environment variable belongs to exactly one tenant (`TenantId`). Data cannot cross tenant boundaries.
2. **Secrets Decoupling:** Credentials, passwords, API tokens, and SSH keys are stored exclusively as write-only secrets via Environment Variables. Connectors reference secrets by variable name (`env:VARIABLE_NAME`).
3. **Execution Gate:** Outbound dispatch triggers automatically when a document reaches `Status = Completed` and `ReviewStatus = Approved`.
4. **Resilience and Retries:** Delivery runs asynchronously through a background queue with retry tracking and audit logging.

---

## 3. Destinations Tab Requirements

### 3.1 Overview and Outside View

The Destinations view uses a clean table pattern identical to the Sources view.

#### Outer View Layout
- **Toolbar:** Contains three primary creation actions:
  - `Add REST API`
  - `Add Database`
  - `Add SFTP`
- **Table Columns:**
  - `Name`: Display name of the destination.
  - `Type`: Destination category (`REST API`, `Database`, or `SFTP`).
  - `Status`: Operational status pill (`Active` with green indicator `p-ok`, or `Paused` with neutral indicator `p-n`).
  - `Actions`: Action buttons per row:
    - `Edit`: Opens the configuration modal.
    - `Pause` / `Resume`: Toggles outbound delivery without deleting the configuration.
    - `Delete`: Opens a confirmation dialog to remove the destination.

#### Outer View Behavior
- Outer views must not display redundant configuration details, server hostnames, or feature chips.
- Deletion requires explicit user confirmation naming the destination.

---

### 3.2 Modal Wizard Navigation Pattern

Every destination dialog uses a step-by-step wizard flow:

- **Navigation Bar:** Displays sequential numbered tabs. Users can click completed or accessible steps.
- **Top Actions:** Header includes destination title, a `Test Connection` button, and a close icon (`✕`).
- **Footer Buttons:**
  - **First Step:** Displays `Cancel` on the left and `Next →` (primary) on the right. No `Save` button is present.
  - **Intermediate Steps:** Displays `Cancel` on the left, `← Back` (secondary) on the right, and `Next →` (primary).
  - **Final Step:** Displays `Cancel` on the left, `← Back` (secondary) on the right, and `Save` (primary).
- **Validation Gates:** Clicking `Next →` validates required inputs for the active step before advancing.

---

### 3.3 Destination 1: REST API

Delivers extraction payloads over HTTP to an external REST endpoint.

#### Step 1: Connection & Format
- **Destination Name:** Required text field.
- **Endpoint URL:** Target HTTP/HTTPS URL (must begin with `http://` or `https://`).
- **HTTP Method:** Dropdown selection (`POST`, `PUT`, `PATCH`). Default: `POST`.
- **Payload Format:** Radio group (`JSON` or `XML`). Default: `JSON`.
- **Authentication Method:**
  - `None / Public`
  - `Bearer Token`
  - `Basic Auth`
  - `API Key Header`
- **Secret Selection:** Reference dropdown listing environment variables (`env:VARIABLE_NAME`).
- **Custom Headers:** Multi-line text area containing JSON key-value pairs (e.g., `{"X-Client-Id": "bold-prod"}`).

#### Step 2: Payload Preview & Sample
- **Payload Preview Box:** Read-only formatted display of the outbound document payload matching the selected format (`JSON` or `XML`).
- **JSON Payload Contract:** Uses a structured envelope containing document metadata, extraction fields with confidence scores, and line items:
  ```json
  {
    "event": "document.exported",
    "timestamp": "2026-11-30T10:01:52.680Z",
    "document": {
      "id": "doc_7f3a91",
      "fileName": "Invoice_0912.pdf",
      "type": "Invoice",
      "status": "Approved",
      "pages": 2
    },
    "extraction": {
      "fields": {
        "invoiceNumber": { "value": "INV-2024", "confidence": 98.5 },
        "invoiceDate": { "value": "2026-09-12", "confidence": 99.0 },
        "dueDate": { "value": "2026-10-12", "confidence": 94.0 },
        "vendorName": { "value": "Northwind Traders", "confidence": 97.2 },
        "poNumber": { "value": "PO-88231", "confidence": 91.0 },
        "currency": { "value": "USD", "confidence": 99.5 },
        "netAmount": { "value": 950.00, "confidence": 96.0 },
        "taxAmount": { "value": 300.00, "confidence": 95.0 },
        "totalAmount": { "value": 1250.00, "confidence": 98.0 }
      },
      "lineItems": [
        { "description": "Consulting hours", "quantity": 20, "unitPrice": 25.00, "amount": 500.00 },
        { "description": "Cloud Hosting", "quantity": 1, "unitPrice": 300.00, "amount": 300.00 },
        { "description": "Support plan", "quantity": 1, "unitPrice": 150.00, "amount": 150.00 }
      ]
    }
  }
  ```
- **XML Payload Contract:** Generates a `<DocumentExport>` document with `<Metadata>`, `<Fields>`, and `<LineItems>`.
- **Field Mapping Excluded:** REST API does not include custom field transformation mapping; payloads follow the standardized document envelope.
- **Actions:**
  - `Test Connection`: Pings endpoint and validates HTTP reachability.
  - `Send Sample Payload`: Dispatches the live preview payload to the target URL and renders the HTTP status code, latency, and response body.

---

### 3.4 Destination 2: Database (SQL Server & PostgreSQL)

Delivers extraction records into relational databases. A single `Database` connector supports both SQL Server and PostgreSQL.

#### Step 1: Connection
- **Destination Name:** Required text field.
- **Database Type:** Dropdown selector (`SQL Server` or `PostgreSQL`).
  - Switching database type updates default port, placeholder host, and auth options.
- **Server / Host URL:** Server hostname and port (e.g., `tcp:sql-server.database.windows.net,1433` or `pg-host.internal:5432`).
- **Database Name:** Target database name.
- **Authentication Method:**
  - For SQL Server: `SQL Authentication`, `Entra ID / Azure AD`, `Windows Integrated`.
  - For PostgreSQL: `Password / Secret`, `IAM / Managed Identity`, `SSL Client Cert`.
- **Username:** Database user account.
- **Secret / Password:** Reference dropdown selecting `env:VARIABLE_NAME`.
- **Scope Boundary:** Table name and Schema inputs do not appear on Step 1.

#### Step 2: Table
- **Table Mode:** Radio selection:
  - `Create New Table`: IDP provisions the table automatically on first delivery.
  - `Use Existing Table`: IDP maps extracted fields to pre-existing database columns.
- **Schema Name:** Target schema (defaults to `dbo` for SQL Server, `public` for PostgreSQL).
- **Table Name:** Required target table name.
- **Create New Table View:**
  - Does not display raw SQL DDL queries in the interface.
  - Displays user guidance note: *"The table is created on first delivery."*
- **Use Existing Table View:**
  - **Auto Column Discovery:** Button queries the database catalog (`INFORMATION_SCHEMA.COLUMNS`) using the connection credentials from Step 1 and synchronizes column names and types into the mapping grid.
  - **Column Mapping Grid:**
    - `Extracted Field`: Dropdown of IDP document fields (`invoiceNumber`, `invoiceDate`, `vendorName`, etc.).
    - `Database Column`: Target database column name.
    - `Data Type`: SQL data type (e.g., `NVARCHAR(50)`, `DATE`, `DECIMAL(18,2)`).
    - `PK`: Checkbox indicating primary key column.
    - `Delete (✕)`: Removes column mapping row.
    - `+ Add Column`: Appends a new mapping row.
- **Actions:**
  - `Test Connection`: Validates database connectivity, credentials, and schema permissions.

---

### 3.5 Destination 3: SFTP

Delivers extracted data files and document attachments to remote servers using SFTP (SSH File Transfer Protocol).

#### Step 1: Connection
- **Destination Name:** Required text field.
- **SFTP Host / Server:** Hostname or IP address.
- **SSH Port:** Numeric port. Default: `22`.
- **Authentication Method:** Dropdown (`SSH Key`, `Password`, `SSH Key + Passphrase`).
- **SSH Username:** Account username.
- **SSH Key / Password Secret:** Reference dropdown selecting `env:VARIABLE_NAME`.
- **Target Remote Directory:** Absolute directory path on the remote server (e.g., `/outgoing/processed_invoices`).

#### Step 2: File Format & Naming
- **File Format:** Radio selection of data export format:
  - `JSON`
  - `XML`
  - `CSV`
  - `Excel` (.xlsx workbook structure)
- **File Naming Pattern:** Expression string defining the target filename.
  - Supported tokens: `{docType}`, `{id}`, `{date:yyyyMMdd_HHmmss}`, `{ext}`, `{vendor}`.
  - Default: `{docType}_{id}_{date:yyyyMMdd_HHmmss}.{ext}`.
- **Evaluated Example:** Live preview showing dynamic token resolution (e.g., `Invoice_INV-2024_20261130_113948.json`).
- **Original PDF Delivery:**
  - Checkbox toggle: *"Send the original PDF along with the data file"*.
  - When enabled, the original unmodified PDF is delivered alongside the structured data file using the resolved naming pattern with a `.pdf` extension.
  - Original PDF does not exist as an independent data format.

#### Step 3: File Preview & Test Send
- **File Preview Box:** Formatted preview of the generated export content matching the selected format (JSON payload, XML markup, CSV tabular text, or Excel workbook sheet preview).
- **Target Remote File:** Displays full destination path: `<Target Directory>/<Resolved File Name>`.
- **Actions:**
  - `Test Connection`: Establishes SSH-2 handshake, verifies host key, and tests write access to the target directory.
  - `Send Sample File`: Transfers a sample export file (and original PDF if enabled) to the remote directory, displaying byte count, latency, and transfer response code (`226 Transfer complete`).

---

## 4. Environment Variables Tab Requirements

### 4.1 Overview and Table View
The Environment variables tab manages encrypted operational secrets referenced by integrations without exposing cleartext credentials.

#### Table Columns
- **Name:** Variable identifier (e.g., `ERP_TOKEN`, `FINANCE_DB_SECRET`). Must be alphanumeric uppercase with underscores.
- **Type:** Value type badge. Default: `secret`.
- **Value:** Masked placeholder (`••••••••`). Plaintext secrets are never rendered in the client after initial entry.
- **Description:** Purpose or system documentation (e.g., "SAP production export token").
- **Actions:**
  - `Edit`: Opens dialog to update description or rotate the secret value.
  - `Delete`: Removes the variable.

#### Toolbar
- `Create variable` button.
- Descriptive notice: *"Secrets are encrypted. Saved values cannot be read back."*

---

### 4.2 Create and Edit Dialogs

#### Create Variable Modal
- **Name:** Alphanumeric variable name. Validates for uniqueness within tenant.
- **Value (secret):** Password input field. Cannot be empty.
- **Description:** Optional summary string.
- **Actions:** `Cancel` and `Save`.

#### Edit Variable Modal
- **Name:** Variable name (read-only or editable if not referenced).
- **Value (secret):** Input field with placeholder *"Enter the value again to rotate"*. Leaving blank preserves existing encrypted value.
- **Description:** Updated description text.

---

### 4.3 Referential Integrity and Deletion Guard
- When deleting an environment variable, the system queries active source and destination configurations.
- If the variable is referenced by any connector (e.g., `cfg.token = "env:ERP_TOKEN"` or `cfg.secret = "env:ERP_TOKEN"`), deletion is rejected with a message identifying the referencing connectors.
- Unreferenced variables require a confirmation step before permanent removal.

---

## 5. Data Models and Contracts

### 5.1 Destination Configuration Schema (JSON)

#### REST API Configuration
```json
{
  "id": "dst_rest_01",
  "tenantId": "syncfusion-tenant",
  "type": "REST API",
  "name": "Core ERP REST Endpoint",
  "paused": false,
  "cfg": {
    "url": "https://api.contoso-erp.com/v1/invoices/ingest",
    "method": "POST",
    "format": "JSON",
    "authType": "Bearer Token",
    "token": "env:ERP_TOKEN",
    "headers": "{\n  \"X-Client-Id\": \"bold-idp-prod\"\n}",
    "schema": "Invoice"
  }
}
```

#### Database Configuration
```json
{
  "id": "dst_db_01",
  "tenantId": "syncfusion-tenant",
  "type": "Database",
  "name": "Finance Warehouse",
  "paused": false,
  "cfg": {
    "dbType": "SQL Server",
    "mode": "existing",
    "server": "tcp:sql-finance.database.windows.net,1433",
    "database": "FinanceDW",
    "authType": "SQL Authentication",
    "user": "idp_writer",
    "secret": "env:FINANCE_DB_SECRET",
    "schema": "dbo",
    "table": "StagedInvoices",
    "colMap": [
      { "source": "invoiceNumber", "target": "inv_number", "type": "NVARCHAR(50)", "pk": true },
      { "source": "invoiceDate", "target": "inv_date", "type": "DATE", "pk": false },
      { "source": "vendorName", "target": "vendor_name", "type": "NVARCHAR(150)", "pk": false },
      { "source": "netAmount", "target": "net_amount", "type": "DECIMAL(18,2)", "pk": false },
      { "source": "taxAmount", "target": "tax_amount", "type": "DECIMAL(18,2)", "pk": false },
      { "source": "totalAmount", "target": "total_amount", "type": "DECIMAL(18,2)", "pk": false },
      { "source": "currency", "target": "currency_code", "type": "VARCHAR(3)", "pk": false }
    ]
  }
}
```

#### SFTP Configuration
```json
{
  "id": "dst_sftp_01",
  "tenantId": "syncfusion-tenant",
  "type": "SFTP",
  "name": "Enterprise SFTP Gateway",
  "paused": false,
  "cfg": {
    "host": "sftp.partner-network.com",
    "port": 22,
    "authType": "SSH Key",
    "username": "bold_idp_transfer",
    "keySecret": "env:SFTP_KEY",
    "destDir": "/outgoing/invoices",
    "format": "JSON",
    "namingPattern": "{docType}_{id}_{date:yyyyMMdd_HHmmss}.{ext}",
    "includeOriginalPdf": true
  }
}
```

### 5.2 Environment Variable Entity Schema (JSON)
```json
{
  "id": "var_01",
  "tenantId": "syncfusion-tenant",
  "name": "ERP_TOKEN",
  "type": "secret",
  "description": "SAP export bearer token",
  "updatedAt": "2026-09-12T08:10:00Z"
}
```

---

## 6. API Route Contracts

### 6.1 Destinations API (`/api/v1/integrations/destinations`)

| Method | Route | Description |
|---|---|---|
| `GET` | `/api/v1/integrations/destinations` | Lists all destinations for the current tenant. |
| `POST` | `/api/v1/integrations/destinations` | Creates a new destination configuration. |
| `GET` | `/api/v1/integrations/destinations/{id}` | Retrieves a single destination by ID. |
| `PUT` | `/api/v1/integrations/destinations/{id}` | Updates destination settings. |
| `DELETE` | `/api/v1/integrations/destinations/{id}` | Deletes a destination configuration. |
| `POST` | `/api/v1/integrations/destinations/{id}/pause` | Sets destination `paused: true`. |
| `POST` | `/api/v1/integrations/destinations/{id}/resume` | Sets destination `paused: false`. |
| `POST` | `/api/v1/integrations/destinations/test` | Runs a test connection with given configuration. |
| `POST` | `/api/v1/integrations/destinations/sample` | Sends a sample payload/file to verify delivery. |
| `POST` | `/api/v1/integrations/destinations/discover-columns` | Queries database schema catalog and returns column metadata. |

### 6.2 Environment Variables API (`/api/v1/integrations/variables`)

| Method | Route | Description |
|---|---|---|
| `GET` | `/api/v1/integrations/variables` | Lists all variables for the current tenant (values masked). |
| `POST` | `/api/v1/integrations/variables` | Creates an encrypted variable. |
| `PUT` | `/api/v1/integrations/variables/{name}` | Rotates variable secret value or updates description. |
| `DELETE` | `/api/v1/integrations/variables/{name}` | Deletes variable (fails if referenced by any connector). |
| `GET` | `/api/v1/integrations/variables/{name}/references` | Lists connector IDs currently referencing this variable. |

---

## 7. Verification and Acceptance Criteria

| ID | Criteria | Verification Method |
|---|---|---|
| AC-01 | Destinations list shows `Name`, `Type`, `Status`, and row actions `Edit`, `Pause`/`Resume`, `Delete`. | UI snapshot inspection. |
| AC-02 | Clicking `Pause` updates destination state to paused and displays `Paused` pill without deleting the destination. | Integration test & event verification. |
| AC-03 | Outer list does not render redundant endpoint details, hostnames, or feature tags. | UI visual check. |
| AC-04 | Database destination presents unified `Database` type externally; provider (`SQL Server` / `PostgreSQL`) is selected inside dialog. | Modal launch test. |
| AC-05 | Database Step 1 includes only host, port, database, credentials, and auth type; `Schema` and `Table` inputs appear only on Step 2. | Form schema check. |
| AC-06 | Selecting `Create New Table` hides SQL DDL statements and displays confirmation text. | UI conditional render test. |
| AC-07 | Selecting `Use Existing Table` provides `Auto Column Discovery` and interactive column mapping. | Catalog query mock test. |
| AC-08 | REST API destination uses two-step wizard without field transformation mapping. | Modal flow inspection. |
| AC-09 | REST API payload preview matches the standardized document envelope schema with per-field confidence scores. | JSON schema validator. |
| AC-10 | SFTP format options are `JSON`, `XML`, `CSV`, and `Excel`. Original PDF delivery is a toggle that attaches the file alongside the export data. | File export verification. |
| AC-11 | Dialogs use wizard navigation: initial steps display `Next →`; final step displays `Save`; intermediate steps display `← Back`. | Wizard interaction check. |
| AC-12 | Environment variables table displays masked secret values (`••••••••`). Plaintext secrets are never accessible via API read calls. | REST API inspection. |
| AC-13 | Deleting an environment variable currently referenced by a destination or source is blocked with an error identifying the referencing connector. | API error response check. |
