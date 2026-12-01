# Extraction Storage Model

## 1. Purpose

Describe the persisted storage model for extraction sessions, fields, metadata, and audit-ready review consumption.

## 2. Aggregate Model

The authoritative aggregate is the extraction session.

Core entities:

- DocumentExtraction
- DocumentExtractionField

## 3. Entity Relationships

- One document has many extraction sessions over time.
- One extraction session has many fields.
- One field belongs to one extraction session.

## 4. Persistence Flow

1. A document is uploaded or processed.
2. The extraction engine produces a payload.
3. The payload is persisted as an extraction session.
4. Fields and metadata are persisted with the session.
5. Viewer and workflow APIs read the persisted data.

## 5. Storage Ownership

- The extraction store owns the authoritative extraction record.
- Document records may retain a denormalized snapshot for compatibility.
- Query paths must not re-run extraction.
