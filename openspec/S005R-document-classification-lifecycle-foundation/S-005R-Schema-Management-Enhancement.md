# S-005R Enterprise IDP Solution
# Schema Management Enhancement Specification
## New Schema, Package Authoring, Duplicate, Export and Package Management
### Status: Approved for Implementation
### Implementation Strategy: Enhance Existing Implementation
### UI Framework: Syncfusion React Components
### Architecture: Existing Client + Existing Server Enhancement

---

# 1. Executive Summary

This specification defines the enhancement of the existing Schema Management module.

The objective is NOT to redesign, rebuild, or replace the current Schema Catalog.

The objective is to evolve the current implementation into an enterprise-grade Schema Package Management experience while preserving:

- Existing page structure
- Existing routing
- Existing package management workflows
- Existing services
- Existing APIs where possible

The implementation shall follow patterns commonly used in:

- ABBYY Vantage
- UiPath Document Understanding
- Hyperscience
- Kofax TotalAgility
- Rossum

while remaining aligned with the current product maturity level.

---

# 2. Existing System Enhancement Strategy

## Mandatory Principle

Enhance existing functionality.

Do not rebuild.

---

## Reuse Existing

- Existing Schema Catalog page
- Existing New Schema entry point
- Existing Package Grid
- Existing Designer navigation
- Existing Services
- Existing State Management
- Existing Routes
- Existing Syncfusion React controls

---

## Prohibited

- Create duplicate pages
- Create replacement catalog pages
- Create replacement package designer
- Introduce a new route hierarchy
- Replace Syncfusion controls
- Use mock services
- Create parallel implementations

---

# 3. Current Catalog Layout

Current layout shall remain.

```text
Schema Catalog

[ New Schema ] [ Import Package ]

------------------------------------------------

Schema Packages

Document Type
Source
Version
Fields
Rules
Enabled
Actions
```

Current layout is considered acceptable and shall be enhanced rather than redesigned.

---

# 4. UI Technology Standard

Mandatory UI framework:

```text
Syncfusion React Components
```

---

## Approved Components

### Package Grid

```tsx
<GridComponent />
```

---

### Dialogs

```tsx
<DialogComponent />
```

---

### Designer Tabs

```tsx
<TabComponent />
```

---

### Dropdowns

```tsx
<DropDownListComponent />
```

---

### Upload

```tsx
<UploaderComponent />
```

---

### Text Input

```tsx
<TextBoxComponent />
```

---

### Multi Select

```tsx
<MultiSelectComponent />
```

---

### Toolbar

```tsx
<ToolbarComponent />
```

---

# 5. Schema Catalog Page

## Header

```text
Schema Catalog

Manage schema packages used by document processing.

[ New Schema ]
[ Import Package ]
```

---

## Package Grid

Columns remain:

| Column | Purpose |
|----------|----------|
| Document Type | Package Name |
| Source | Package Source |
| Version | Package Version |
| Fields | Total Fields |
| Rules | Total Business Rules |
| Enabled | Active Status |
| Actions | Package Actions |

---

# 6. Source Column

The source differentiates package ownership.

Examples:

```text
Prebuilt
```

Meaning:

```text
System Package
```

Examples:

```text
Bank Statement

Invoice

Receipt

Passport

Purchase Order
```

---

Future support:

```text
Custom
Imported
```

---

# 7. Enabled Column

Current enabled toggle remains.

This is sufficient for current product maturity.

---

## Enterprise Decision

The following lifecycle statuses are deferred:

```text
Draft
ReadyForReview
Approved
Published
Archived
```

Reason:

Governance workflow does not currently exist.

Therefore:

```text
Enabled
Disabled
```

is sufficient.

---

# 8. New Schema Button Behavior

Current button behavior shall change.

Current:

```text
New Schema
    ↓
Create Package
```

New:

```text
New Schema
    ↓
Create Schema Package Dialog
```

---

# 9. Create Schema Package Dialog

## Dialog Control

```tsx
<DialogComponent />
```

---

## Size

```text
Width: 900-1000px

Height: 650-700px
```

---

# 10. Creation Modes

Only two creation modes are required.

---

## Mode 1

```text
Blank Schema
```

---

## Mode 2

```text
Duplicate Existing Package
```

---

# 11. Why Template Library Removed

Template Library is not required.

Reason:

Current catalog already contains reusable starter packages.

Examples:

```text
Invoice

Purchase Order

Passport

Receipt

Bank Statement
```

These packages function as templates.

Therefore:

```text
Duplicate Existing Package
```

provides the same business value.

---

# 12. Blank Schema Creation

## UI Card

```text
Blank Schema

Create a new package from scratch.
```

---

## Package Details

Fields:

```text
Package Name *

Description

Document Category *

Business Area *

Tags
```

---

## Validation

Package Name

```text
Required

3-100 Characters

Unique
```

Regex:

```regex
^[A-Za-z0-9 _-]{3,100}$
```

---

## Description

```text
Max 500 Characters
```

---

## Tags

```text
Maximum 20 Tags
```

---

# 13. Blank Schema Server Behavior

Create:

```text
manifest.json

schema.json

classifier.json

mapping.json

validation.json

readme.md

test-assets
```

---

Generated Files

### manifest.json

```json
{
  "packageId": "vendor-contract",
  "packageName": "Vendor Contract",
  "version": "1.0.0",
  "enabled": true
}
```

---

### schema.json

```json
{
  "fields": []
}
```

---

### classifier.json

```json
{
  "rules": []
}
```

---

### mapping.json

```json
{
  "mappings": []
}
```

---

### validation.json

```json
{
  "rules": []
}
```

---

# 14. Navigation After Creation

Immediately navigate to:

```text
Package Designer
```

---

# 15. Package Designer

Designer is the primary package editor.

There is only ONE editing experience.

---

## Enterprise Decision

Remove concept of:

```text
Open Designer
```

---

Reason:

```text
Edit
```

already opens the Designer.

Therefore:

```text
Edit
    ↓
Package Designer
```

---

# 16. Catalog Actions

Final action menu:

```text
Edit

Duplicate

Export

Delete
```

---

# 17. Edit Action

Purpose:

Open Package Designer.

---

Flow

```text
Schema Catalog
        ↓
Edit
        ↓
Package Designer
```

---

Designer Tabs

```text
Schema

Classifier

Mapping

Validation

Test Assets

Documentation
```

---

# 18. Why Open Designer Removed

These actions would be identical.

Current incorrect situation:

```text
Edit

Open Designer
```

Both perform same action.

---

Enterprise recommendation:

```text
Keep Edit

Remove Open Designer
```

---

# 19. Duplicate Action

Purpose:

Create variation of existing package.

This will become the primary package reuse mechanism.

---

Example

```text
Invoice

↓

Invoice USA
```

---

# 20. Duplicate Dialog

Fields:

```text
Package Name *

Description

Copy Schema

Copy Classifier

Copy Mapping

Copy Validation

Copy Documentation

Copy Test Assets
```

---

Defaults

```text
All Selected
```

---

# 21. Duplicate Result

Server creates:

```text
New Package

New Metadata

New Package Id

Copied Artifacts
```

---

# 22. Export Action

Purpose:

Export complete package.

---

Export Format

```text
ZIP
```

---

Contents

```text
manifest.json

schema.json

classifier.json

mapping.json

validation.json

readme.md

test-assets
```

---

Example

```text
invoice-processing.zip
```

---

# 23. Delete Action

Allowed:

```text
Custom Packages
```

---

Disabled:

```text
System Packages
```

---

Example

```text
Invoice

Passport

Receipt

Purchase Order
```

cannot be deleted.

---

# 24. Package Designer UI

Designer Header

```text
Vendor Invoice Processing

Version 1.0

Enabled
```

---

Tabs

```text
Schema

Classifier

Mapping

Validation

Test Assets

Documentation
```

---

# 25. Schema Tab

Initial State

```text
No Fields Configured

[ Add Field ]
```

---

Add Field Dialog

```text
Field Name *

Display Name *

Field Type *

Required

Description
```

---

Supported Types

```text
String

Number

Currency

Date

Boolean

Address

Array

Object

Table
```

---

Example

```json
{
  "id":"invoiceNumber",
  "displayName":"Invoice Number",
  "type":"string"
}
```

---

# 26. Classifier Tab

Initial State

```text
No Classifier Rules

[ Add Rule ]
```

---

Example Rule

```json
{
  "type":"ContainsText",
  "value":"INVOICE"
}
```

---

# 27. Mapping Tab

Initial State

```text
No Mappings

[ Add Mapping ]
```

---

Example

```json
{
  "source":"Invoice No",
  "target":"invoiceNumber"
}
```

---

# 28. Validation Tab

Initial State

```text
No Validation Rules

[ Add Rule ]
```

---

Examples

```text
Invoice Number Required

Invoice Date Required

Total Amount > 0
```

---

# 29. Test Assets Tab

Upload Component

```tsx
<UploaderComponent />
```

---

Supported Types

```text
PDF

PNG

JPEG

TIFF

DOCX
```

---

Grid Columns

```text
File Name

Type

Size

Uploaded Date
```

---

# 30. Documentation Tab

Purpose:

Store package notes and implementation details.

---

Storage

```text
readme.md
```

---

# 31. Package Metadata

Each package shall contain metadata.

---

Model

```json
{
  "packageId":"pkg_invoice",
  "name":"Invoice",
  "description":"Invoice Processing",
  "category":"Invoice",
  "businessArea":"Finance",
  "version":"1.0",
  "enabled":true,
  "fieldCount":11,
  "ruleCount":6
}
```

---

# 32. Validation Framework

Validation is required.

Lifecycle workflow is NOT required.

---

Checks

## Schema

```text
Duplicate Fields

Missing Names

Invalid Types
```

---

## Classifier

```text
At Least One Rule
```

---

## Mapping

```text
Target Exists

Source Exists
```

---

## Validation Rules

```text
Referenced Field Exists
```

---

## Test Assets

```text
Minimum One File
```

Recommended:

```text
Three Files
```

---

# 33. Validation Result Model

```json
{
  "isValid": false,
  "errors": [
    "Duplicate field invoiceNumber"
  ],
  "warnings": [
    "Only one test asset uploaded"
  ]
}
```

---

# 34. Required APIs

## Package APIs

```http
GET    /api/schema-packages

POST   /api/schema-packages

GET    /api/schema-packages/{id}

PUT    /api/schema-packages/{id}

DELETE /api/schema-packages/{id}
```

---

## Duplicate

```http
POST /api/schema-packages/{id}/duplicate
```

---

## Export

```http
GET /api/schema-packages/{id}/export
```

Returns:

```text
ZIP Package
```

---

## Schema

```http
GET /api/schema-packages/{id}/schema

PUT /api/schema-packages/{id}/schema
```

---

## Classifier

```http
GET /api/schema-packages/{id}/classifier

PUT /api/schema-packages/{id}/classifier
```

---

## Mapping

```http
GET /api/schema-packages/{id}/mapping

PUT /api/schema-packages/{id}/mapping
```

---

## Validation

```http
GET /api/schema-packages/{id}/validation

PUT /api/schema-packages/{id}/validation

POST /api/schema-packages/{id}/validate
```

---

## Test Assets

```http
GET /api/schema-packages/{id}/test-assets

POST /api/schema-packages/{id}/test-assets

DELETE /api/schema-packages/{id}/test-assets/{assetId}
```

---

## Documentation

```http
GET /api/schema-packages/{id}/documentation

PUT /api/schema-packages/{id}/documentation
```

---

# 35. Mandatory Enterprise UX

Support:

```text
Dirty State Tracking

Unsaved Changes Warning

Server Validation Messages

Global Error Handling

Auto Save Indicator

Permission-Based Actions
```

---

# 36. AI Implementation Instructions

Before implementation:

```text
Analyze Existing Schema Catalog

Analyze Existing Designer

Analyze Existing Services

Analyze Existing APIs

Analyze Existing Syncfusion React Components
```

---

Must Reuse:

```text
Existing Pages

Existing Routes

Existing Services

Existing State Management
```

---

Must Not Create:

```text
Duplicate Pages

Replacement Catalog

Replacement Designer

Mock APIs

Parallel Services
```

---

# 37. Implementation Order

## Server

WP-S005R-01

```text
Package Metadata
```

WP-S005R-02

```text
Duplicate Package API
```

WP-S005R-03

```text
Export Package API
```

WP-S005R-04

```text
Validation Framework
```

---

## Client

WP-S005R-05

```text
New Schema Dialog
```

WP-S005R-06

```text
Duplicate Dialog
```

WP-S005R-07

```text
Schema Designer Enhancements
```

WP-S005R-08

```text
Classifier Enhancements
```

WP-S005R-09

```text
Mapping Enhancements
```

WP-S005R-10

```text
Validation Experience
```

WP-S005R-11

```text
Test Assets Management
```

WP-S005R-12

```text
Documentation Editor
```

---

# Final Enterprise Principle

```text
Enhance Existing Solution

Use Syncfusion React Controls

Keep Existing Catalog Layout

Edit Opens Designer

Remove Open Designer Action

Keep:
Edit
Duplicate
Export
Delete

Use Duplicate Instead Of Template Library

Keep Enabled/Disabled

Do Not Implement Lifecycle Yet

Implement Validation Framework

Reuse Existing Foundation
```