# Bold IDP
# API Mock Contract List
# Server-Side Sample Request and Response Payloads

Version: 1.0  
Status: Draft Baseline  
Repository: bold-idp  
Purpose: Define the server-side mock contract list for the client API surface so a sample backend repo can return compatible mock data.

---

# 1. Purpose

This document describes the request and response payloads expected by the Bold IDP client service layer.

A sample server implementation may use these contracts to return mock data without changing the client code.

For the current sample backend, the non-upload routes are served as mock responses, while upload continues through the document upload pipeline.

---

# 2. Contract Rules

- All JSON APIs shall use the versioned prefix /api/v1.
- All request and response examples are sample payloads for a mock server implementation.
- The client may send additional headers such as Authorization, Accept, and Content-Type.
- The server may return extra metadata fields, but the core fields shown here should remain compatible with the client.
- Upload requests shall accept multipart/form-data.
- List endpoints may return either a raw array or an envelope object with an items property.

---

# 3. Authentication Contracts

## 3.1 Login

### Request

POST /api/v1/auth/login

```json
{
  "email": "john@bold-idp.local",
  "password": "demo1234"
}
```

### Response

```json
{
  "user": {
    "userId": "1",
    "userName": "John",
    "email": "john@bold-idp.local",
    "role": "TenantAdmin",
    "tenantId": "demo",
    "tenantName": "Mock tenant"
  },
  "tenant": {
    "tenantId": "demo",
    "tenantName": "Mock tenant"
  }
}
```

## 3.2 Logout

### Request

POST /api/v1/auth/logout

```json
{}
```

### Response

```json
{
  "success": true,
  "message": "Signed out successfully."
}
```

## 3.3 Session Restore

### Request

GET /api/v1/auth/session

```json
{}
```

### Response

```json
{
  "user": {
    "userId": "1",
    "userName": "John",
    "email": "john@bold-idp.local",
    "role": "TenantAdmin",
    "tenantId": "demo",
    "tenantName": "Mock tenant"
  },
  "tenant": {
    "tenantId": "demo",
    "tenantName": "Mock tenant"
  }
}
```

## 3.4 Forgot Password

### Request

POST /api/v1/auth/forgot-password

```json
{
  "email": "john@bold-idp.local"
}
```

### Response

```json
{
  "message": "If the account exists, reset instructions were sent.",
  "deliveryChannel": "email"
}
```

## 3.5 Reset Password

### Request

POST /api/v1/auth/reset-password

```json
{
  "token": "reset-token-123",
  "password": "new-password-123"
}
```

### Response

```json
{
  "message": "Password reset successfully."
}
```

---

# 4. Tenant Contracts

## 4.1 Current Tenant

### Request

GET /api/v1/tenants/current

```json
{}
```

### Response

```json
{
  "tenantId": "demo",
  "tenantName": "Mock tenant",
  "tenantCode": "MOCK",
  "status": "Active",
  "region": "local",
  "modules": ["documents", "upload", "processing", "review"]
}
```

## 4.2 Tenant Detail

### Request

GET /api/v1/tenants/{tenantId}

Example: GET /api/v1/tenants/demo

```json
{}
```

### Response

```json
{
  "tenantId": "demo",
  "tenantName": "Mock tenant",
  "tenantCode": "MOCK",
  "status": "Active",
  "region": "local",
  "createdAt": "2026-10-14T08:00:00Z"
}
```

## 4.3 Tenant Dashboard

### Request

GET /api/v1/tenants/dashboard

```json
{}
```

### Response

```json
{
  "tenantId": "demo",
  "documentCount": 1248,
  "activeUsers": 12,
  "pendingReviews": 7,
  "lastUpdated": "2026-10-14T08:15:00Z"
}
```

---

# 5. Document Contracts

## 5.1 Repository List

### Request

GET /api/v1/documents

```json
{}
```

### Response

```json
{
  "items": [
    {
      "documentId": "INV001",
      "fileName": "invoice-1001.pdf",
      "fileSignature": "demo|invoice-1001.pdf|45821|application/pdf|1728892800000",
      "status": "Completed",
      "confidence": 96,
      "source": "web",
      "receivedAt": "2026-10-14T08:10:00Z",
      "uploadedBy": "John",
      "tenantId": "demo"
    },
    {
      "documentId": "REC002",
      "fileName": "receipt-225.pdf",
      "fileSignature": "demo|receipt-225.pdf|22111|application/pdf|1728892900000",
      "status": "Queued",
      "confidence": 87,
      "source": "drag-and-drop",
      "receivedAt": "2026-10-14T08:11:00Z",
      "uploadedBy": "John",
      "tenantId": "demo"
    }
  ]
}
```

## 5.2 Upload Document

### Request

POST /api/v1/documents/upload

Content-Type: multipart/form-data

Form fields:

- file
- fileName
- fileType
- fileSize
- tenantId
- sourceChannel
- notes
- documentTypeHint

### Response

```json
{
  "uploadId": "upl_1728893000000_invoice_1001_pdf",
  "documentId": "INV001",
  "status": "completed",
  "message": "Document uploaded successfully.",
  "document": {
    "documentId": "INV001",
    "fileName": "invoice-1001.pdf",
    "fileSignature": "demo|invoice-1001.pdf|45821|application/pdf|1728893000000",
    "status": "Queued",
    "confidence": 91,
    "source": "web",
    "receivedAt": "2026-10-14T08:20:00Z",
    "uploadedBy": "John",
    "tenantId": "demo"
  }
}
```

## 5.3 Document Detail

### Request

GET /api/v1/documents/{documentId}

Example: GET /api/v1/documents/INV001

```json
{}
```

### Response

```json
{
  "documentId": "INV001",
  "fileName": "invoice-1001.pdf",
  "fileSignature": "demo|invoice-1001.pdf|45821|application/pdf|1728892800000",
  "status": "Completed",
  "confidence": 96,
  "source": "web",
  "receivedAt": "2026-10-14T08:10:00Z",
  "uploadedBy": "John",
  "tenantId": "demo"
}
```

## 5.4 Repository View

### Request

GET /api/v1/documents/repository

```json
{}
```

### Response

```json
{
  "items": [
    {
      "documentId": "INV001",
      "fileName": "invoice-1001.pdf",
      "status": "Completed",
      "confidence": 96
    }
  ],
  "totalCount": 1,
  "lastUpdated": "2026-10-14T08:20:00Z"
}
```

## 5.5 Recent Documents

### Request

GET /api/v1/documents/recent

```json
{}
```

### Response

```json
{
  "items": [
    {
      "documentId": "INV001",
      "fileName": "invoice-1001.pdf",
      "status": "Completed",
      "confidence": 96
    }
  ]
}
```

---

# 6. Processing Contracts

## 6.1 OCR View

### Request

GET /api/v1/processing/ocr

```json
{}
```

### Response

```json
{
  "documentId": "INV001",
  "status": "Completed",
  "confidence": 95,
  "rawText": "Northwind Traders\nInvoice INV-1001\nTotal USD 4500.00"
}
```

## 6.2 Extraction View

### Request

GET /api/v1/processing/extraction

```json
{}
```

### Response

```json
{
  "documentId": "INV001",
  "vendorName": "Northwind",
  "invoiceNumber": "INV-1001",
  "invoiceDate": "2026-10-11",
  "currency": "USD",
  "tax": 450,
  "totalAmount": 4500,
  "confidence": 96
}
```

## 6.3 Processing Stages

### Request

GET /api/v1/processing/stages

```json
{}
```

### Response

```json
{
  "items": [
    "Uploaded",
    "Queued",
    "OCR Processing",
    "Extraction Processing",
    "Completed"
  ]
}
```

---

# 7. Review Contracts

## 7.1 Review Queue

### Request

GET /api/v1/review/queue

```json
{}
```

### Response

```json
{
  "items": [
    {
      "documentId": "INV001",
      "fileName": "invoice-1001.pdf",
      "status": "Queued",
      "confidence": 87,
      "reviewState": "Pending"
    }
  ]
}
```

## 7.2 Review Workbench

### Request

GET /api/v1/review/workbench

```json
{}
```

### Response

```json
{
  "documentId": "INV001",
  "reviewState": "Pending",
  "assignee": "John",
  "comments": []
}
```

## 7.3 Review Approvals

### Request

POST /api/v1/review/approvals

```json
{
  "documentId": "INV001",
  "decision": "approve",
  "comments": "Looks correct."
}
```

### Response

```json
{
  "success": true,
  "documentId": "INV001",
  "reviewState": "Approved",
  "message": "Review completed successfully."
}
```

---

# 8. Analytics and Admin Contracts

## 8.1 Analytics Summary

Real endpoint since S-011 (server ST-011); `Analytics.Read` required. Rates are 0-100 with one decimal, or `null` when the period has no data.

### Request

GET /api/v1/analytics/summary?range=7d

### Response

```json
{
  "range": "7d",
  "documentsToday": 1248,
  "documentsYesterday": 1112,
  "stpRate": 71.0,
  "stpRatePrevious": 68.4,
  "waitingForReview": 7,
  "estimatedReviewMinutes": 21,
  "averageTimeToCompleteSeconds": 160.0,
  "averageTimeToCompleteSecondsPrevious": 172.5,
  "classifierAccuracy": 97.0,
  "fieldAccuracy": 93.0,
  "documentsWithoutCorrections": 64.0,
  "generatedAt": "2026-11-26T12:00:00Z"
}
```

## 8.2 Analytics Time Series (replaces `analytics/trends`)

### Request

GET /api/v1/analytics/timeseries?metric=documents&range=7d&interval=day

### Response

```json
{
  "metric": "documents",
  "range": "7d",
  "interval": "day",
  "points": [{ "bucket": "2026-11-20T00:00:00Z", "value": 820 }, { "bucket": "2026-11-26T00:00:00Z", "value": 1248 }]
}
```

Every bucket is present (0 when empty). Also `GET /api/v1/analytics/corrections?range=7d&top=5` →
`[{ "fieldName", "displayName", "correctedCount", "reviewCount", "share" }]` and `GET /api/v1/analytics/sources?range=7d` →
`[{ "source", "count", "share" }]`. Monitor: `GET /api/v1/monitor/pipeline`, `/monitor/overview`, `/monitor/errors` (`format=csv`).
Invalid values return 422 ProblemDetails; a caller without `Analytics.Read` gets 403 ProblemDetails.

## 8.3 Admin Summary

### Request

GET /api/v1/admin/summary

```json
{}
```

### Response

```json
{
  "activeTenants": 42,
  "activeUsers": 128,
  "systemStatus": "Healthy",
  "lastChecked": "2026-10-14T08:30:00Z"
}
```

## 8.4 Admin Health

### Request

GET /api/v1/admin/health

```json
{}
```

### Response

```json
{
  "status": "Healthy",
  "services": [
    { "name": "auth", "status": "Healthy" },
    { "name": "documents", "status": "Healthy" },
    { "name": "processing", "status": "Healthy" }
  ]
}
```

---

# 9. Common Error Contract

### Response

```json
{
  "error": "Validation failed",
  "message": "Unsupported file type.",
  "code": "VALIDATION_ERROR",
  "retryable": false
}
```

### Example unauthorized response

```json
{
  "error": "Unauthorized",
  "message": "Please sign in again.",
  "code": "AUTH_UNAUTHORIZED",
  "retryable": false
}
```

---

# 10. Implementation Notes for Sample Server

- Login may accept the mock credentials john@bold-idp.local / demo1234.
- Upload should preserve the file metadata and return a unique uploadId.
- Duplicate upload detection may be simulated by fileSignature or file name plus tenantId.
- Repository endpoints should return the same document shape used by the client mock store.
- Processing, review, analytics, and admin endpoints may return static mock JSON until the real backend exists.

---

# 11. Related Specifications

- openspec/architecture/Api-Integration-Map.md
- openspec/workpackages/phase1/WP-102-Upload-Module.md
- openspec/catalogs/Phase-1-Module-Catalog.md
