# OCR Processing API POC DRS

## 1. Purpose

Define the POC-level contract for returning mock OCR output.

## 2. API

- GET /api/v1/documents/{id}/ocr

## 3. Mock Response

```json
{
  "documentId": "11111111-1111-1111-1111-111111111111",
  "providerName": "SyncfusionOcrProvider",
  "rawText": "Claim number: CLM-2026-0001\nPolicy number: POL-778899\nLoss date: 2026-10-01",
  "confidenceScore": 0.99,
  "processedAtUtc": "2026-10-14T00:00:00Z"
}
```

## 4. Behavioral Notes

- this endpoint is mock-only for the POC
- it must not imply production OCR provider behavior
- it returns the provider, raw text, confidence, and processed timestamp envelope
- the response should be stable enough for client visualization work
