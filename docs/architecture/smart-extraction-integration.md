# Smart Extraction Integration

## 1. Purpose

Record the verified Syncfusion Smart Data Extraction integration path used by the Bold IDP server.

This document is evidence-driven and only describes behavior observed in the current codebase.

## 2. Verified Package Usage

The infrastructure project references these packages at version 34.1.33:

- Syncfusion.Pdf.Net.Core
- Syncfusion.PDF.OCR.Net.Core
- Syncfusion.SmartDataExtractor.Net.Core

## 3. Observed Call Path

The current server implementation uses a reflection-based adapter:

- `SyncfusionDocumentExtractionProvider` is the primary extraction provider.
- The provider loads candidate Smart Data Extraction assemblies dynamically.
- It probes multiple candidate method names before binding to an available API shape.
- If no usable smart-extraction entry point is found, the provider falls back to OCR/text normalization.

## 4. Verified Inputs

The repository now includes controlled sample documents for validation:

- Invoice
- Purchase Order
- Bank Statement
- Insurance Claim

## 5. Verified Behavior

The current extraction path supports:

- document-level extraction requests
- field-level business data projection
- page-number preservation
- source preservation
- confidence propagation into the application contract

The current path does not yet prove native coordinate geometry from the SDK.

## 6. Constraints

- No workflow implementation may assume capabilities that are not verified in this document set.
- Any future highlighting design must be validated against the native SDK output rather than inferred from business field names.
- Documentation remains the source of truth for the verification result.
