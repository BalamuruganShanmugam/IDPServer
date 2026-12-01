# Bold IDP Server POC Mock Data Contract

## 1. Purpose

Define the standard mock response contracts used by the server POC.

## 2. Mock Principles

- responses must be deterministic for the same document id during the POC
- responses must be easy for the client to visualize
- response shapes must be stable across refreshes
- response values are illustrative and not production truth

## 3. Mock Status Model

Allowed values:

- DocumentStatus: Uploaded, Processing, ReviewRequired, Completed, Failed
- CurrentStage: Registered, Queued, OCRProcessing, OCRCompleted, ClassificationProcessing, ClassificationCompleted, ExtractionProcessing, ExtractionCompleted, ValidationRequired, Approved, Completed, Failed

## 4. Mock Documents List Payload

```json
[
  {
    "documentId": "11111111-1111-1111-1111-111111111111",
    "tenantId": "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa",
    "documentName": "Sample-Insurance-Claim.pdf",
    "documentType": "Insurance Claim",
    "documentStatus": "Completed",
    "currentStage": "Completed",
    "progress": 100,
    "confidence": 0.98,
    "createdBy": "system",
    "uploadedAtUtc": "2026-10-14T00:00:00Z"
  }
]
```

## 5. Mock OCR Payload

```json
{
  "documentId": "11111111-1111-1111-1111-111111111111",
  "providerName": "SyncfusionOcrProvider",
  "rawText": "Claim number: CLM-2026-0001\nPolicy number: POL-778899\nLoss date: 2026-10-01",
  "confidenceScore": 0.99,
  "processedAtUtc": "2026-10-14T00:00:00Z"
}
```

## 6. Mock Extraction Payload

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

## 7. Mock Dashboard Payload

```json
{
  "totalDocuments": 5,
  "uploadedDocuments": 1,
  "processingDocuments": 1,
  "reviewRequiredDocuments": 1,
  "completedDocuments": 2,
  "failedDocuments": 0,
  "recentDocuments": [
    {
      "documentId": "11111111-1111-1111-1111-111111111111",
      "tenantId": "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa",
      "documentName": "Sample-Insurance-Claim.pdf",
      "documentType": "Insurance Claim",
      "documentStatus": "Completed",
      "currentStage": "Completed",
      "progress": 100,
      "confidence": 0.98,
      "createdBy": "system",
      "uploadedAtUtc": "2026-10-14T00:00:00Z"
    }
  ]
}
```
