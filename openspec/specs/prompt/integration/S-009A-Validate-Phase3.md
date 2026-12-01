# S-009A Phase 3 Validation
# Runtime Validation

Specification:

../../integration/S-009A-Integration-Runtime-Export-Framework-v2.md

---

# OBJECTIVE

Validate Export Mapping Runtime and Connector Runtime.

Validation only.

---

# VERIFY

## Mapping Resolver

Verify:

```text
IExportMappingResolver

Mapping Resolution

Version Resolution

Validation
```

exists.

---

## Mapping Validation

Verify:

### Blocking

```text
Required Destination Field Missing

Destination Missing

Invalid Transformation

Unsupported transform -> MappingValidationFailure
```

### Warning

```text
Unused Fields

Optional Fields Missing
```

---

## Payload Builder

Verify:

```text
IPayloadBuilder
```

exists.

Verify:

```text
PayloadSnapshot

PayloadHash
```

generated.

---

## Payload Snapshot Rule

Confirm:

```text
Final Outbound Payload Stored
```

and NOT:

```text
Extraction Data
```

---

## Connector Framework

Verify:

```text
IDestinationConnector
```

exists.

---

## REST Connector

Verify:

```text
POST

PUT

Bearer Auth

Basic Auth

Headers

JSON
```

supported.

---

## Transform Scope

Verify supported:

```text
Direct Mapping
Default Value Assignment
Required Field Validation
```

Verify unsupported transforms (Lookup Transform, Custom Transform, Advanced Conditional Expressions) generate:

```text
MappingValidationFailure
```

Verify via tests that each unsupported transform is rejected.

---

## MappingDefinition Compatibility

Verify:

- Existing MappingDefinition contracts unchanged
- No schema package serialization changes
- Runtime consumes existing MappingDefinition structures

---

## CorrelationId

Verify CorrelationId is carried into payload build and connector execution.

---

## Persistence

Verify no EF Core, DbContext or migrations introduced; InMemory repositories used.

---

# BUILD

Run:

```bash
dotnet build
```

---

# TESTS

Run:

```bash
dotnet test
```

---

# OUTPUT

Provide:

## Runtime Coverage

## Connector Coverage

## Build Result

## Test Result

## Design Compliance

## Approved For Phase 4

YES / NO

---

# VALIDATION RULES

- Do not modify source code.
- Run `dotnet build`.
- Run `dotnet test`.
- Return `APPROVED` or `NOT APPROVED` with supporting findings.
