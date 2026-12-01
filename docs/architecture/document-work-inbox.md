# Document Work Inbox Architecture

## 1. Purpose

Describe the enterprise inbox architecture that replaces the legacy repository-centric view.

The inbox is the first operational surface for document triage, assignment awareness, and review handoff.

## 2. Architectural Goals

- present documents as actionable work items
- expose business status instead of technical processing state
- surface assignment, source, confidence, and review requirements in one place
- keep the inbox as the primary entry point into the review workspace
- preserve tenant isolation and auditable access

## 3. Primary API Surface

### 3.1 Inbox Listing

GET /api/v1/documents

The endpoint returns a collection of inbox items suitable for the document repository grid.

### 3.2 Dashboard Summary

GET /api/v1/documents/dashboard-summary

The endpoint returns aggregate counts for inbox management and operational reporting.

### 3.3 Review Workspace Entry

GET /api/v1/documents/{documentId}/review-workspace

The endpoint opens a composite workspace containing the document, lifecycle, classification, extraction, review, and viewer projections.

## 4. Inbox Responsibilities

The inbox is responsible for:

- listing documents in work order
- applying business status mapping
- surfacing assignment and priority
- showing source and received timestamps
- identifying review candidates
- exposing smart extraction verification metadata

The inbox is not responsible for re-defining lifecycle rules.

## 5. Composition Rules

Inbox items are projections from the document aggregate and workflow services.

Required composition inputs:

- document identity and naming
- business type and schema
- lifecycle status and stage
- assignment state
- source tracking
- confidence and extraction metadata
- review requirement flags

## 6. Security and Boundary Rules

- inbox results must be tenant-scoped
- all work item reads must pass document access validation
- review workspace access must be authorized separately from list access
- repository operations must be auditable

## 7. Traceability

This architecture is referenced by:

- [WP-006 Enterprise Work Inbox Redesign](../work-packages/WP-006-document-repository.md)
- [Repository Status Mapping](repository-status-mapping.md)
- [Review Workspace Integration](review-workspace-integration.md)
- [Document Assignment Model](document-assignment-model.md)
- [Document Lifecycle Model v1.0](document-lifecycle-model.md)