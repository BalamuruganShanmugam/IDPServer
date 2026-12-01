# Dashboard API POC DRS

## 1. Purpose

Define the POC-level contract for returning mock dashboard counts and recent documents.

## 2. API

- GET /api/v1/dashboard

## 3. Mock Response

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

## 4. Behavioral Notes

- this endpoint is mock-only for the POC
- it must support client visualization without persistence requirements
- it should remain simple, deterministic, and seeded for client visualization
