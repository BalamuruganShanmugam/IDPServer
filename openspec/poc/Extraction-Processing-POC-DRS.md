# Extraction Processing API POC DRS

## 1. Purpose

Define the POC-level contract for returning mock extracted fields.

## 2. API

- GET /api/v1/documents/{id}/extraction

## 3. Mock Response

```json
{
  "documentId": "11111111-1111-1111-1111-111111111111",
  "providerName": "SyncfusionDocumentExtractionProvider",
  "fields": [
    {
      "name": "ClaimNumber",
      "value": "CLM-2026-0001",
      "confidence": 0.98,
      "pageNumber": 1,
      "source": "Syncfusion"
    }
  ],
  "rawJson": "{\"claimNumber\":\"CLM-2026-0001\"}",
  "processedAtUtc": "2026-10-14T00:00:00Z"
}
```

## 4. Behavioral Notes

- this endpoint is mock-only for the POC
- it must not imply production extraction model behavior
- it returns normalized field rows and optional raw JSON metadata
- the response should be stable enough for client visualization work
