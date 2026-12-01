# Bold IDP Server POC Vision

## 1. Objective

Validate the server-side architecture, API contracts, OCR integration pattern, and extraction pattern without implementing production OCR logic.

## 2. POC Outcomes

- validate upload contract behavior
- validate mock document lifecycle and progress handling
- validate OCR response shape
- validate extraction response shape
- validate dashboard metrics support
- validate the client-to-server integration path

## 3. Success Criteria

- the client can upload a document and receive a document identifier
- the client can request the canonical processing status for that document
- the client can retrieve mock OCR data for visualization
- the client can retrieve mock extraction data for visualization
- the client can retrieve dashboard metrics

## 4. Non-Goals

- production OCR orchestration
- production extraction orchestration
- persistent document storage
- workflow engine implementation
- enterprise integration implementation
