# Document Viewer Design

## 1. Purpose

Define the server-side design for the document viewer module used by WP-011.

The design prioritizes secure content retrieval, metadata projection, lifecycle reuse, and auditability.

## 2. Design Goals

- reuse the canonical lifecycle model
- expose raw document content through the API layer
- provide viewer metadata without duplication of repository concerns
- derive highlights from extraction data
- keep the workspace contract stable for client integration

## 3. API Surfaces

### 3.1 Content Surface

The content endpoint streams or returns the persisted file payload.

It is intended for inline viewing and download scenarios.

### 3.2 Metadata Surface

The metadata endpoint projects tenant, lifecycle, size, and access details.

### 3.3 Workspace Surface

The workspace endpoint combines metadata with highlight data and viewer actions.

## 4. Repository Integration

Document content is stored on the document aggregate as bytes and projected through the viewer handlers.

Viewer operations must update audit history and timestamps without mutating lifecycle state.

## 5. Lifecycle Integration

The viewer does not create a new stage.

It consumes the existing lifecycle state and exposes it for rendering and navigation.

## 6. Traceability

This design is referenced by:

- [WP-011 Document Viewer](../work-packages/WP-011-document-viewer.md)
- [Document Lifecycle Model v1.0](document-lifecycle-model.md)
- [Document Lifecycle Traceability Matrix](traceability-matrix.md)
