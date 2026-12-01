# S-009A Integration Runtime & Export Framework
# Execution Guide

---

# Specification

Primary Specification:

```text
openspec/specs/integration/S-009A-Integration-Runtime-Export-Framework-v2.md
```

This document is the source of truth.

All implementations, validations, reviews, tests, and architecture decisions must comply with this specification.

---

# Sprint 1 Constraints

- Reuse the existing ReviewCompleted event; do not create ReviewCompletedDomainEvent.
- Repository interfaces + InMemory implementations only; no EF Core, DbContext or migrations.
- Single tenant; no TenantId.
- MappingDefinition contracts unchanged.
- Maximum Attempts = 3 (Attempt 1, 2, 3, FailedPermanent).
- Transforms: Direct Mapping, Default Value, Required Field Validation; others -> MappingValidationFailure.

Implementation prompts must report Files Created, Files Modified, Build Result, Test Result, Open Issues. Validation prompts must not modify source code, run dotnet build and dotnet test, and return APPROVED or NOT APPROVED.

---

# Prompt Inventory

Implementation: Phase1-Discovery, Phase2-Foundation, Phase3-Runtime, Phase4-Execution, Phase5-APIs-Monitoring.

Validation: Validate-Phase1 .. Validate-Phase5, Final-Validation.

Order: Phase1 -> Validate-Phase1 -> Phase2 -> Validate-Phase2 -> Phase3 -> Validate-Phase3 -> Phase4 -> Validate-Phase4 -> Phase5 -> Validate-Phase5 -> Final-Validation.

---

# Execution Order

Execute prompts strictly in the following order.

---

## Phase 1 — Discovery

Prompt:

```text
openspec/specs/prompt/integration/S-009A-Phase1-Discovery.md
```

Purpose:

```text
Repository Discovery

Current Architecture Review

Gap Analysis

Dependency Analysis

Risk Identification
```

Expected Result:

```text
Discovery Report

Implementation Strategy

Files To Modify

Files To Create

Persistence Impact Analysis (InMemory, no EF Core)
```

Do NOT proceed until discovery report is reviewed.

---

## Phase 1 Validation

Prompt:

```text
openspec/specs/prompt/integration/S-009A-Validate-Phase1.md
```

Purpose:

```text
Verify discovery completeness.
```

Approval Required:

```text
YES
```

before Phase 2.

---

# Phase 2 — Foundation

Prompt:

```text
openspec/specs/prompt/integration/S-009A-Phase2-Foundation.md
```

Implements:

```text
EPIC-1 Export Runtime Foundation

EPIC-2 Review Completion Integration
```

Expected Deliverables:

```text
ExportStatus

ExportJob

Existing ReviewCompleted Event (reused)

CreateExportJobHandler

InMemory Repositories (no migrations)
```

---

## Build Commands

Run:

```bash
dotnet restore

dotnet build
```

---

## Test Commands

Run:

```bash
dotnet test
```

---

## Validation

Prompt:

```text
openspec/specs/prompt/integration/S-009A-Validate-Phase2.md
```

Approval Required:

```text
YES
```

before Phase 3.

---

# Phase 3 — Runtime

Prompt:

```text
openspec/specs/prompt/integration/S-009A-Phase3-Runtime.md
```

Implements:

```text
EPIC-3 Export Mapping Runtime

EPIC-4 Connector Runtime
```

Expected Deliverables:

```text
IExportMappingResolver

Payload Builder

Payload Snapshot

Payload Hash

IDestinationConnector

REST Connector
```

---

## Build Commands

Run:

```bash
dotnet restore

dotnet build
```

---

## Test Commands

Run:

```bash
dotnet test
```

---

## Validation

Prompt:

```text
openspec/specs/prompt/integration/S-009A-Validate-Phase3.md
```

Approval Required:

```text
YES
```

before Phase 4.

---

# Phase 4 — Execution

Prompt:

```text
openspec/specs/prompt/integration/S-009A-Phase4-Execution.md
```

Implements:

```text
EPIC-5 Delivery Execution

EPIC-6 Scheduler Runtime

EPIC-7 Retry Framework
```

Expected Deliverables:

```text
DeliveryRecord

DeliveryAttempt

Export Scheduler

Retry Engine

Scheduler Recovery

Manual Retry
```

---

## Build Commands

Run:

```bash
dotnet restore

dotnet build
```

---

## Test Commands

Run:

```bash
dotnet test
```

---

## Validation

Prompt:

```text
openspec/specs/prompt/integration/S-009A-Validate-Phase4.md
```

Approval Required:

```text
YES
```

before Phase 5.

---

# Phase 5 — APIs, Audit & Monitoring

Prompt:

```text
openspec/specs/prompt/integration/S-009A-Phase5-APIs-Monitoring.md
```

Implements:

```text
EPIC-8 Audit Framework

EPIC-9 Export APIs

EPIC-10 Monitoring
```

Expected Deliverables:

```text
Export APIs

Export History

Audit Events

ConnectorHealth

Metrics Collection
```

---

## Build Commands

Run:

```bash
dotnet restore

dotnet build
```

---

## Test Commands

Run:

```bash
dotnet test
```

---

## Validation

Prompt:

```text
openspec/specs/prompt/integration/S-009A-Validate-Phase5.md
```

Approval Required:

```text
YES
```

before Final Validation.

---

# Final Validation

Prompt:

```text
openspec/specs/prompt/integration/S-009A-Final-Validation.md
```

Purpose:

```text
Full Specification Audit

Acceptance Criteria Review

Architecture Review

Production Readiness Review

Coverage Assessment
```

---

## Mandatory Commands

Run:

```bash
dotnet restore

dotnet build

dotnet test
```

---

# Optional Quality Commands

If available in repository:

```bash
dotnet format

dotnet test --collect:"XPlat Code Coverage"
```

---

# Recommended Git Workflow

After every successful phase:

```bash
git status

git add .

git commit -m "S-009A Phase X completed"
```

---

# Claude Agent Execution Examples

## Execute Phase 1

```text
Read:

openspec/specs/integration/S-009A-Integration-Runtime-Export-Framework-v2.md

Execute:

openspec/specs/prompt/integration/S-009A-Phase1-Discovery.md
```

---

## Validate Phase 1

```text
Execute:

openspec/specs/prompt/integration/S-009A-Validate-Phase1.md
```

---

## Execute Phase 2

```text
Read:

openspec/specs/integration/S-009A-Integration-Runtime-Export-Framework-v2.md

Execute:

openspec/specs/prompt/integration/S-009A-Phase2-Foundation.md
```

---

## Continue Same Pattern

```text
Implement Phase
 ↓
Build
 ↓
Test
 ↓
Validate
 ↓
Commit
 ↓
Next Phase
```

---

# Release Criteria

Implementation is considered complete only when:

✅ Phase 1 Complete

✅ Phase 2 Complete

✅ Phase 3 Complete

✅ Phase 4 Complete

✅ Phase 5 Complete

✅ Final Validation Passed

✅ Build Successful

✅ Tests Passing

✅ No Critical Risks Remaining

✅ Specification Coverage ≥ 95%

✅ Production Readiness = APPROVED