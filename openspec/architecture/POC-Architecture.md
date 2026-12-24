# Bold IDP Server POC Architecture

> Historical. Written for the proof of concept. Current routes: `Server-Api-Map.md`. Current behaviour: the leaf specs in `openspec/specs/INDEX.md`.

## 1. Purpose

Define the minimal backend architecture to validate the server-side POC flow.

## 2. Architecture Objective

Validate API contract shape, service layering, and client integration patterns without implementing production OCR or extraction logic.

## 3. Flow

Client

↓

Documents List API

↓

Upload API

↓

Document Service

↓

Mock OCR Service

↓

Mock Extraction Service

↓

Result APIs

## 4. Architectural Rules

- the Documents List API must return seeded and uploaded document summaries
- the Upload API must return a document identifier and ingestion state only
- the Processing Status API must reflect deterministic mock lifecycle states
- the OCR and Extraction APIs must return stable mock responses
- the Dashboard API must provide aggregate counts suitable for client visualization
- the POC must reuse the shared document lifecycle model rather than inventing a second status vocabulary
- production storage, queueing, and OCR logic are out of scope for the POC
- the implementation reference should follow .NET 10 minimal API patterns when code is introduced

## 5. POC Boundary

The architecture is designed to prove the contract and integration path only. It must not become the production processing design.
