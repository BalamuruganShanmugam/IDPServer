# API-GOVERNANCE-REFERENCE.md
## Bold IDP Enterprise API Governance Reference

---

# Purpose

Defines API standards for all Bold IDP .NET 10 APIs.

---

# API Style

Required:

```text
REST

OpenAPI

Swagger

Versioning

ProblemDetails
```

---

# API Versioning

Required:

```text
/api/v1/documents

/api/v1/reviews

/api/v1/schemas
```

---

# XML Documentation

Every public API surface that is part of the external contract must contain XML documentation. This includes controllers, actions, request/response models, public records, public constructors, and public properties.

Required for each public member:

```csharp
/// <summary>
/// Creates a document processing request.
/// </summary>
/// <param name="request">
/// Document request.
/// </param>
/// <returns>
/// Created document.
/// </returns>
```

Required:

```text
Summary

Parameters

Returns
```

Recommended form:

```csharp
/// <summary>
/// Describes the action clearly and in the present tense.
/// </summary>
/// <param name="...">Describe each parameter that appears in the public signature.</param>
/// <returns>Describe the response or observable outcome.</returns>
```

Scaffolding rule:

```text
If a public type is temporary harness scaffolding and not part of the external API contract, prefer making it internal.

If the type must remain public for routing or hosting reasons, document every public member or explicitly mark the file as a documented harness exception in the specification.
```

---

# OpenAPI Requirements

Required:

```csharp
[ProducesResponseType]

[ProducesDefaultResponseType]
```

Example:

```csharp
[ProducesResponseType(
    typeof(DocumentResponse),
    StatusCodes.Status200OK)]
```

---

# Response Standards

Success:

```text
200

201

202

204
```

Failure:

```text
400

401

403

404

409

422

500
```

---

# Error Standards

Required:

```csharp
ProblemDetails
```

Forbidden:

```csharp
return BadRequest(new
{
    Error = "Invalid"
});
```

---

# Validation Standards

Required:

```text
FluentValidation

Request Validation

Business Validation
```

---

# Correlation IDs

Required:

```text
X-Correlation-Id
```

for all requests.

---

# Pagination Standards

Required:

```text
page

pageSize
```

Response:

```text
totalCount

page

pageSize
```

---

# Security Standards

Required:

```text
Bearer Authentication

OAuth2 / Entra ID

Role Authorization

Policy Authorization
```

---

# Endpoint Naming

Preferred:

```text
POST /documents

GET /documents/{id}

POST /reviews/{id}/approve
```

Avoid:

```text
POST /ApproveDocument

GET /GetDocuments
```

---

# Documentation Gate

Every public API contract element must have:

```text
XML Documentation

Swagger Description

Response Types

Request Contract
```

Otherwise:

```text
FAIL
```

---

# Specification Documentation Rule

Any specification that introduces or changes a public API must explicitly state the XML documentation requirement for:

```text
public controllers

public actions

public request models

public response models

public constructors

public public properties
```

If a public type is scaffolding only, the specification must say whether it is:

```text
internalized

documented as an exception
```

---

# API Review Checklist

✅ XML Comments

✅ Swagger Docs

✅ Versioning

✅ Authorization

✅ ProblemDetails

✅ Validation

✅ Correlation IDs

✅ OpenAPI Compliance

✅ Request Contracts

✅ Response Contracts

---

# Success Criteria

✅ OpenAPI Compliant

✅ Well Documented

✅ Consistent Error Handling

✅ Production Ready

✅ Enterprise API Governance Established