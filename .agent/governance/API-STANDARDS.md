# API STANDARDS
## REST API Design, OpenAPI, and ASP.NET Core — Bold IDP Server

---

## API DESIGN PRINCIPLES

### 1. RESTful Resource-Oriented Design

```csharp
// ✅ Resource-oriented
GET    /api/v1/documents
POST   /api/v1/documents
GET    /api/v1/documents/{id}
PATCH  /api/v1/documents/{id}
DELETE /api/v1/documents/{id}

// ❌ RPC-style (avoid)
GET    /api/v1/getDocuments
POST   /api/v1/createDocument
GET    /api/v1/fetchDocumentById
```

### 2. Semantic HTTP Methods

| Method | Meaning | Idempotent | Safe | Use Case |
|--------|---------|------------|------|----------|
| GET | Retrieve | ✅ | ✅ | Query data |
| POST | Create | ❌ | ❌ | Create resource |
| PATCH | Partial Update | ❌ | ❌ | Update fields |
| DELETE | Delete | ✅ | ❌ | Remove resource |
| PUT | Full Replace | ✅ | ❌ | Full update (avoid) |

### 3. HTTP Status Codes

```csharp
// Success responses
200 OK              — Request succeeded, return body
201 Created         — Resource created, include Location header
204 No Content      — Success, no response body (DELETE)
206 Partial Content — Pagination response

// Client errors
400 Bad Request     — Invalid input
401 Unauthorized    — Authentication required
403 Forbidden       — Access denied
404 Not Found       — Resource not found
409 Conflict        — Validation error (e.g., duplicate)
422 Unprocessable   — Semantic validation error

// Server errors
500 Internal Server Error
503 Service Unavailable
```

---

## CONTROLLER STANDARDS

### Basic Controller Structure

```csharp
/// <summary>
/// Endpoints for document management.
/// </summary>
[ApiController]
[Route("api/v{version:apiVersion}/[controller]")]
[ApiVersion("1.0")]
[Authorize]  // Require authorization
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
[ProducesResponseType(StatusCodes.Status403Forbidden)]
public class DocumentsController : ControllerBase
{
    private readonly IMediator _mediator;
    private readonly IViewerContextResolver _contextResolver;
    private readonly IMapper _mapper;
    
    public DocumentsController(
        IMediator mediator,
        IViewerContextResolver contextResolver,
        IMapper mapper)
    {
        _mediator = mediator;
        _contextResolver = contextResolver;
        _mapper = mapper;
    }
    
    // Actions follow...
}
```

### Requirements

- ✅ **Controllers decorated with [ApiController]**
- ✅ **Route versioning: /api/v{version}/**
- ✅ **[ApiVersion("1.0")] on controller**
- ✅ **[Authorize] attribute present**
- ✅ **ProblemDetails for errors in response**
- ✅ **XML documentation on controller**
- ✅ **Inject only IMediator (plus context resolver)**
- ✅ **No business logic in controllers**

---

## ACTION METHODS

### GET (Query) Actions

```csharp
/// <summary>
/// Retrieve all documents for the current tenant with pagination.
/// </summary>
/// <param name="cancellationToken">Cancellation token</param>
/// <returns>Paginated list of documents</returns>
[HttpGet]
[ProducesResponseType(typeof(PaginatedList<DocumentDto>), StatusCodes.Status200OK)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
public async Task<ActionResult<PaginatedList<DocumentDto>>> GetDocuments(
    [FromQuery] int page = 1,
    [FromQuery] int pageSize = 20,
    CancellationToken cancellationToken = default)
{
    var context = _contextResolver.Resolve(User);
    
    var query = new GetDocumentsQuery
    {
        TenantId = context.TenantId,
        UserId = context.UserId,
        Page = page,
        PageSize = pageSize
    };
    
    var result = await _mediator.Send(query, cancellationToken);
    return Ok(result);
}

/// <summary>
/// Retrieve a specific document by ID.
/// </summary>
/// <param name="id">Document ID</param>
/// <param name="cancellationToken">Cancellation token</param>
/// <returns>Document details</returns>
[HttpGet("{id}")]
[ProducesResponseType(typeof(DocumentDto), StatusCodes.Status200OK)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
public async Task<ActionResult<DocumentDto>> GetDocumentDetail(
    string id,
    CancellationToken cancellationToken = default)
{
    var context = _contextResolver.Resolve(User);
    
    var query = new GetDocumentQuery
    {
        DocumentId = id,
        TenantId = context.TenantId,
        UserId = context.UserId
    };
    
    var result = await _mediator.Send(query, cancellationToken);
    
    if (result is null)
        return NotFound(new ProblemDetails
        {
            Title = "Not Found",
            Detail = $"Document {id} not found",
            Status = StatusCodes.Status404NotFound
        });
    
    return Ok(result);
}
```

### Requirements

- ✅ **All GET actions have XML documentation**
- ✅ **Accept cancellationToken parameter**
- ✅ **ProducesResponseType for all possible responses**
- ✅ **Query parameters via [FromQuery]**
- ✅ **Route parameters via [FromRoute]**
- ✅ **Return Ok(result) for success**
- ✅ **Return NotFound() for missing resources**

### POST (Create) Actions

```csharp
/// <summary>
/// Upload a new document.
/// </summary>
/// <param name="model">Upload payload</param>
/// <param name="cancellationToken">Cancellation token</param>
/// <returns>Created document ID and location</returns>
[HttpPost]
[ProducesResponseType(typeof(DocumentCreatedResponse), StatusCodes.Status201Created)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
public async Task<ActionResult<DocumentCreatedResponse>> Upload(
    [FromForm] DocumentUploadModel model,
    CancellationToken cancellationToken = default)
{
    var context = _contextResolver.Resolve(User);
    
    // Validate payload
    if (model.Document.Length == 0)
        return BadRequest(new ProblemDetails
        {
            Title = "Invalid Upload",
            Detail = "Document file is empty",
            Status = StatusCodes.Status400BadRequest
        });
    
    if (model.Document.Length > 100_000_000)
        return BadRequest(new ProblemDetails
        {
            Title = "File Too Large",
            Detail = "Document exceeds 100MB limit",
            Status = StatusCodes.Status400BadRequest
        });
    
    var command = new CreateDocumentCommand
    {
        TenantId = context.TenantId,
        UserId = context.UserId,
        SourceSystem = model.SourceSystem,
        SourceDocumentType = model.SourceDocumentType,
        Content = await model.Document.GetBytesAsync(cancellationToken)
    };
    
    var result = await _mediator.Send(command, cancellationToken);
    
    return CreatedAtAction(
        nameof(GetDocumentDetail),
        new { id = result.Value },
        new DocumentCreatedResponse { DocumentId = result.Value });
}
```

### Requirements

- ✅ **POST returns 201 Created**
- ✅ **CreatedAtAction includes location**
- ✅ **Return response body with resource ID**
- ✅ **Validate input before dispatching command**
- ✅ **Return 400 BadRequest for invalid input**

### PATCH (Update) Actions

```csharp
/// <summary>
/// Override document classification.
/// </summary>
/// <param name="id">Document ID</param>
/// <param name="request">Classification override</param>
/// <param name="cancellationToken">Cancellation token</param>
/// <returns>Updated classification</returns>
[HttpPatch("{id}/classify")]
[ProducesResponseType(typeof(ClassificationDto), StatusCodes.Status200OK)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
public async Task<ActionResult<ClassificationDto>> OverrideClassification(
    string id,
    [FromBody] OverrideClassificationRequest request,
    CancellationToken cancellationToken = default)
{
    var context = _contextResolver.Resolve(User);
    
    var command = new OverrideClassificationCommand
    {
        DocumentId = id,
        TenantId = context.TenantId,
        UserId = context.UserId,
        ClassificationType = request.ClassificationType,
        ConfidenceScore = request.ConfidenceScore
    };
    
    var result = await _mediator.Send(command, cancellationToken);
    
    if (!result.IsSuccess)
        return result.Error switch
        {
            "NotFound" => NotFound(),
            "AccessDenied" => Forbid(),
            _ => UnprocessableEntity(new ProblemDetails
            {
                Title = "Operation Failed",
                Detail = result.Error,
                Status = StatusCodes.Status422UnprocessableEntity
            })
        };
    
    return Ok(result.Value);
}
```

### Requirements

- ✅ **PATCH returns 200 OK (not 201)**
- ✅ **Response body includes updated resource**
- ✅ **Return 404 NotFound for missing resources**
- ✅ **Return 422 UnprocessableEntity for validation errors**

### DELETE Actions

```csharp
/// <summary>
/// Delete a document.
/// </summary>
/// <param name="id">Document ID</param>
/// <param name="cancellationToken">Cancellation token</param>
/// <returns>No content</returns>
[HttpDelete("{id}")]
[ProducesResponseType(StatusCodes.Status204NoContent)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
public async Task<ActionResult> DeleteDocument(
    string id,
    CancellationToken cancellationToken = default)
{
    var context = _contextResolver.Resolve(User);
    
    var command = new DeleteDocumentCommand
    {
        DocumentId = id,
        TenantId = context.TenantId,
        UserId = context.UserId
    };
    
    var result = await _mediator.Send(command, cancellationToken);
    
    if (!result.IsSuccess)
        return NotFound();
    
    return NoContent();  // 204
}
```

### Requirements

- ✅ **DELETE returns 204 No Content**
- ✅ **No response body**
- ✅ **Return 404 NotFound if resource doesn't exist**

---

## REQUEST/RESPONSE CONTRACTS

### Request Models

```csharp
/// <summary>
/// Multipart form payload for document upload.
/// </summary>
public class DocumentUploadModel
{
    /// <summary>Tenant ID (inherited from context)</summary>
    public required string TenantId { get; init; }
    
    /// <summary>User ID (inherited from context)</summary>
    public required string UserId { get; init; }
    
    /// <summary>Binary document file</summary>
    [Required]
    public required IFormFile Document { get; init; }
    
    /// <summary>Source system (e.g., "SAP", "Oracle")</summary>
    [Required]
    [MaxLength(100)]
    public required string SourceSystem { get; init; }
    
    /// <summary>Source document type</summary>
    [MaxLength(100)]
    public string? SourceDocumentType { get; init; }
}

/// <summary>
/// JSON request for classification override.
/// </summary>
public class OverrideClassificationRequest
{
    /// <summary>Classification type</summary>
    [Required]
    public required string ClassificationType { get; init; }
    
    /// <summary>Confidence score (0-100)</summary>
    [Range(0, 100)]
    public int ConfidenceScore { get; init; }
}
```

### Response Models

```csharp
/// <summary>
/// Response payload for created document.
/// </summary>
public class DocumentCreatedResponse
{
    /// <summary>Unique document identifier</summary>
    public string DocumentId { get; set; } = string.Empty;
}

/// <summary>
/// DTO for document information.
/// </summary>
public class DocumentDto
{
    /// <summary>Unique document identifier</summary>
    public string DocumentId { get; set; } = string.Empty;
    
    /// <summary>Source system</summary>
    public string SourceSystem { get; set; } = string.Empty;
    
    /// <summary>Document status</summary>
    public string Status { get; set; } = string.Empty;
    
    /// <summary>Upload timestamp (UTC)</summary>
    public DateTime UploadedAt { get; set; }
    
    /// <summary>Classification (if available)</summary>
    public ClassificationDto? Classification { get; set; }
}

/// <summary>
/// Paginated list response.
/// </summary>
public class PaginatedList<T>
{
    /// <summary>Items in current page</summary>
    public List<T> Items { get; set; } = new();
    
    /// <summary>Total item count</summary>
    public int Total { get; set; }
    
    /// <summary>Current page number (1-based)</summary>
    public int Page { get; set; }
    
    /// <summary>Items per page</summary>
    public int PageSize { get; set; }
    
    /// <summary>Total page count</summary>
    public int TotalPages => (Total + PageSize - 1) / PageSize;
    
    /// <summary>Has next page</summary>
    public bool HasNextPage => Page < TotalPages;
    
    /// <summary>Has previous page</summary>
    public bool HasPreviousPage => Page > 1;
}
```

### Requirements

- ✅ **All models have XML documentation**
- ✅ **All properties have XML summary**
- ✅ **DataAnnotations for validation (Required, Range, etc.)**
- ✅ **Request models clearly named with "Request" or model name**
- ✅ **Response models are DTOs (not entities)**

---

## ERROR HANDLING

### ProblemDetails Standard

```csharp
// RFC 7807 Problem Details
{
    "type": "https://api.boldidp.com/errors/not-found",
    "title": "Not Found",
    "status": 404,
    "detail": "Document xyz123 not found",
    "instance": "/api/v1/documents/xyz123",
    "traceId": "0HPRLQ9Q1NBEC:00000001"
}

// Validation error
{
    "type": "https://api.boldidp.com/errors/validation-error",
    "title": "One or more validation errors occurred",
    "status": 400,
    "errors": {
        "SourceSystem": ["Source system is required"],
        "Document": ["File size exceeds 100MB limit"]
    },
    "traceId": "0HPRLQ9Q1NBEC:00000002"
}
```

### Exception Handler Middleware

```csharp
/// <summary>
/// Middleware for handling exceptions and converting to ProblemDetails.
/// </summary>
public class ExceptionHandlingMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<ExceptionHandlingMiddleware> _logger;
    
    public ExceptionHandlingMiddleware(RequestDelegate next, ILogger<ExceptionHandlingMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }
    
    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await _next(context);
        }
        catch (Exception ex)
        {
            await HandleExceptionAsync(context, ex);
        }
    }
    
    private static Task HandleExceptionAsync(HttpContext context, Exception exception)
    {
        context.Response.ContentType = "application/json";
        
        var response = new ProblemDetails();
        
        switch (exception)
        {
            case ValidationException validationEx:
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                response = new ProblemDetails
                {
                    Status = StatusCodes.Status400BadRequest,
                    Title = "Validation Error",
                    Detail = string.Join(", ", validationEx.Errors.Select(e => e.ErrorMessage)),
                    Type = "https://api.boldidp.com/errors/validation-error"
                };
                break;
            
            case UnauthorizedAccessException:
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                response = new ProblemDetails
                {
                    Status = StatusCodes.Status401Unauthorized,
                    Title = "Unauthorized",
                    Type = "https://api.boldidp.com/errors/unauthorized"
                };
                break;
            
            case KeyNotFoundException:
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                response = new ProblemDetails
                {
                    Status = StatusCodes.Status404NotFound,
                    Title = "Not Found",
                    Type = "https://api.boldidp.com/errors/not-found"
                };
                break;
            
            default:
                context.Response.StatusCode = StatusCodes.Status500InternalServerError;
                response = new ProblemDetails
                {
                    Status = StatusCodes.Status500InternalServerError,
                    Title = "Internal Server Error",
                    Type = "https://api.boldidp.com/errors/server-error"
                };
                break;
        }
        
        response.Instance = context.Request.Path;
        
        return context.Response.WriteAsJsonAsync(response);
    }
}
```

### Requirements

- ✅ **Return RFC 7807 ProblemDetails**
- ✅ **Include title, status, detail, type**
- ✅ **Include traceId for correlation**
- ✅ **Validation errors include field-level details**
- ✅ **Never expose sensitive information**

---

## VERSIONING

### API Versioning Configuration

```csharp
// In Program.cs
builder.Services.AddApiVersioning(options =>
{
    options.DefaultApiVersion = new ApiVersion(1, 0);
    options.AssumeDefaultVersionWhenUnspecified = true;
    options.ReportApiVersions = true;
    options.ApiVersionReader = new UrlSegmentApiVersionReader();
});

builder.Services.AddApiExplorer(options =>
{
    options.GroupNameFormat = "'v'VVV";
    options.SubstituteApiVersionInUrl = true;
});
```

### Version Specification

```csharp
// V1
[ApiVersion("1.0")]
public class DocumentsController : ControllerBase
{
    // v1.0 endpoints
}

// V2 (new version for breaking changes)
[ApiVersion("2.0")]
[Route("api/v{version:apiVersion}/[controller]")]
public class DocumentsControllerV2 : ControllerBase
{
    // v2.0 endpoints (with breaking changes)
}
```

### Requirements

- ✅ **Version in URL path (/api/v1/)**
- ✅ **[ApiVersion] attribute on controller**
- ✅ **New controller class for breaking changes**
- ✅ **Maintain backward compatibility when possible**
- ✅ **Deprecation headers for old versions**

---

## PAGINATION

### Pagination Query Parameters

```csharp
[HttpGet]
public async Task<ActionResult<PaginatedList<DocumentDto>>> GetDocuments(
    [FromQuery] int page = 1,
    [FromQuery] int pageSize = 20,
    [FromQuery] string? sortBy = null,
    CancellationToken cancellationToken = default)
{
    // Validate pagination
    if (page < 1) page = 1;
    if (pageSize < 1) pageSize = 1;
    if (pageSize > 100) pageSize = 100;  // Max 100 items per page
    
    var query = new GetDocumentsQuery
    {
        Page = page,
        PageSize = pageSize,
        SortBy = sortBy
    };
    
    var result = await _mediator.Send(query, cancellationToken);
    return Ok(result);
}
```

### Pagination Response

```csharp
{
    "items": [
        { "documentId": "doc-1", "status": "Uploaded" },
        { "documentId": "doc-2", "status": "Classified" }
    ],
    "total": 150,
    "page": 1,
    "pageSize": 20,
    "totalPages": 8,
    "hasNextPage": true,
    "hasPreviousPage": false
}
```

### Requirements

- ✅ **Default page = 1 (1-based)**
- ✅ **Default pageSize = 20**
- ✅ **Max pageSize = 100**
- ✅ **Total count included**
- ✅ **HasNextPage/HasPreviousPage computed**

---

## SWAGGER/OPENAPI

### OpenAPI Configuration

```csharp
// In Program.cs
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "Bold IDP Server API",
        Version = "v1.0",
        Description = "Document intelligence and processing APIs",
        Contact = new OpenApiContact
        {
            Name = "Bold IDP Team"
        },
        License = new OpenApiLicense
        {
            Name = "Proprietary"
        }
    });
    
    // Include XML comments
    var xmlFile = $"{typeof(Program).Assembly.GetName().Name}.xml";
    var xmlPath = Path.Combine(AppContext.BaseDirectory, xmlFile);
    options.IncludeXmlComments(xmlPath);
    
    // Security scheme
    options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Description = "JWT Bearer token",
        Name = "Authorization",
        In = ParameterLocation.Header,
        Type = SecuritySchemeType.ApiKeyBearer,
        Scheme = "Bearer"
    });
    
    options.AddSecurityRequirement(new OpenApiSecurityRequirement
    {
        {
            new OpenApiSecurityScheme
            {
                Reference = new OpenApiReference
                {
                    Type = ReferenceType.SecurityScheme,
                    Id = "Bearer"
                }
            },
            new string[] { }
        }
    });
});

// Enable Swagger UI
app.UseSwagger();
app.UseSwaggerUI(options =>
{
    options.SwaggerEndpoint("/swagger/v1/swagger.json", "Bold IDP API v1");
});
```

### Requirements

- ✅ **Generate Swagger documentation from XML comments**
- ✅ **ProducesResponseType for all endpoints**
- ✅ **Security scheme (Bearer token)**
- ✅ **Swagger UI accessible at /swagger**
- ✅ **OpenAPI spec at /swagger/v1/swagger.json**

---

## CONTENT NEGOTIATION

### Accept Header Support

```csharp
// Support both JSON and XML responses
[HttpGet("{id}")]
[Produces("application/json", "application/xml")]
public async Task<ActionResult<DocumentDto>> GetDocumentDetail(
    string id,
    CancellationToken cancellationToken = default)
{
    // Implementation returns either JSON or XML based on Accept header
}
```

### Requirements

- ✅ **Support application/json (default)**
- ✅ **Support application/xml (optional)**
- ✅ **Accept header respected**

---

## CACHING HEADERS

### Cache Control

```csharp
// No caching for sensitive data
[HttpGet("{id}")]
[ResponseCache(NoStore = true)]
public async Task<ActionResult<DocumentDto>> GetDocumentDetail(
    string id,
    CancellationToken cancellationToken = default)
{
    // Implementation
}

// Cache static data
[HttpGet("types")]
[ResponseCache(Duration = 3600)]  // 1 hour
public async Task<ActionResult<List<DocumentTypeDto>>> GetDocumentTypes()
{
    // Implementation
}
```

### Requirements

- ✅ **[ResponseCache] attribute on cacheable endpoints**
- ✅ **NoStore for sensitive data**
- ✅ **Duration specified for cache duration**

---

## SECURITY HEADERS

### Security Middleware

```csharp
app.Use(async (context, next) =>
{
    context.Response.Headers.Add("X-Content-Type-Options", "nosniff");
    context.Response.Headers.Add("X-Frame-Options", "DENY");
    context.Response.Headers.Add("X-XSS-Protection", "1; mode=block");
    context.Response.Headers.Add("Strict-Transport-Security", "max-age=31536000");
    
    await next();
});
```

---

## SUMMARY

API standards for Bold IDP Server:

1. **RESTful** — Resource-oriented design with semantic HTTP methods
2. **Controllers** — Minimal, delegating to CQRS handlers
3. **Versioning** — URL-based (/api/v1/) with [ApiVersion] attributes
4. **Errors** — RFC 7807 ProblemDetails
5. **Documentation** — XML comments with Swagger/OpenAPI
6. **Pagination** — Standardized query parameters and response format
7. **Security** — Bearer token authentication, proper headers
8. **Content Negotiation** — JSON/XML support

All code must adhere to these standards for consistency and maintainability.
