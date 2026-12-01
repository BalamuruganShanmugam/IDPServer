# Extraction Engine Capability Assessment

## 1. Purpose

Assess what the current extraction engine can and cannot be treated as supporting in the Bold IDP platform.

## 2. Assessment Summary

The current implementation is capable of producing structured extraction output for the verified sample set, but the platform should distinguish between native SDK support and derived server-side metadata.

## 3. Capability Matrix

| Capability | Status | Notes |
| --- | --- | --- |
| Smart extraction invocation | Verified | The provider loads Syncfusion smart-extraction assemblies via reflection. |
| OCR fallback | Verified | The provider can normalize OCR/text output when smart extraction is unavailable. |
| Business fields | Verified | The response contract carries field name, value, confidence, page number, and source. |
| Confidence score | Verified | Confidence is surfaced into the API contract and normalized by mapping code. |
| Page metadata | Verified | Page number is preserved in the extraction response. |
| Source metadata | Verified | Source is preserved in the extraction response. |
| Native bounding geometry | Not verified | The current contract includes a bounding-box reference, but the codebase has not proven native SDK coordinates. |
| Field highlighting geometry | Not verified | Highlighting cannot be assumed until geometry is validated. |

## 4. Document-Type Evidence

The current evidence set includes:

- Invoice
- Purchase Order
- Bank Statement
- Insurance Claim

These documents are suitable for regression checks, but they are not a substitute for native SDK capability documentation.

## 5. Implementation Guidance

- Treat the smart extraction call path as verified.
- Treat geometry-based highlighting as unverified until native coordinates are captured.
- Treat the extraction viewer as API-driven and not SDK-coupled.
