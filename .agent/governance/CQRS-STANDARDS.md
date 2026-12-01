# CQRS STANDARDS
## Command Query Responsibility Segregation — Bold IDP Server Implementation Guide

---

## OVERVIEW

Command Query Responsibility Segregation (CQRS) separates read and write operations into distinct models:

- **Commands**: Operations that modify state (Create, Update, Delete)
- **Queries**: Operations that retrieve data without side effects
- **MediatR**: Central dispatcher for routing commands/queries to handlers

---

## COMMAND STANDARDS

### Command Definition

Every command must:

1. **Inherit IRequest<TResult>** (from MediatR)
2. **Be immutable** (use `init` for properties)
3. **Validate inputs** (via FluentValidation validator)
4. **Include context** (TenantId, UserId from ViewerContext)
5. **Document operation** (XML summary)

### Command Template

```csharp
/// <summary>
/// Creates a new document in the repository.
/// </summary>
public class CreateDocumentCommand : IRequest<DocumentId>
{
    /// <summary>Tenant ID from resolved context</summary>
    public required string TenantId { get; init; }
    
    /// <summary>User ID from resolved context</summary>
    public required string UserId { get; init; }
    
    /// <summary>Document source system</summary>
    public required string SourceSystem { get; init; }
    
    /// <summary>Document binary content</summary>
    public required byte[] Content { get; init; }
}
```

### Command Validator Pattern

```csharp
public class CreateDocumentCommandValidator : AbstractValidator<CreateDocumentCommand>
{
    private readonly IDocumentRepository _repository;
    
    public CreateDocumentCommandValidator(IDocumentRepository repository)
    {
        _repository = repository;
        
        RuleFor(x => x.TenantId)
            .NotEmpty().WithMessage("Tenant ID required");
        
        RuleFor(x => x.UserId)
            .NotEmpty().WithMessage("User ID required");
        
        RuleFor(x => x.SourceSystem)
            .NotEmpty().WithMessage("Source system required")
            .MaximumLength(100).WithMessage("Source system max 100 characters");
        
        RuleFor(x => x.Content)
            .NotEmpty().WithMessage("Content required")
            .Must(c => c.Length <= 100_000_000).WithMessage("Content max 100MB");
    }
}
```

### Command Handler Structure

```csharp
/// <summary>
/// Handler for creating documents.
/// </summary>
public class CreateDocumentCommandHandler : IRequestHandler<CreateDocumentCommand, DocumentId>
{
    private readonly IDocumentRepository _repository;
    private readonly IDomainEventRecorder _eventRecorder;
    private readonly IpdDbContext _context;
    
    public CreateDocumentCommandHandler(
        IDocumentRepository repository,
        IDomainEventRecorder eventRecorder,
        IpdDbContext context)
    {
        _repository = repository;
        _eventRecorder = eventRecorder;
        _context = context;
    }
    
    public async Task<DocumentId> Handle(
        CreateDocumentCommand request,
        CancellationToken cancellationToken)
    {
        // 1. Resolve domain model
        var documentId = DocumentId.Create(Guid.NewGuid());
        var metadata = new DocumentMetadata(request.SourceSystem, request.Content.Length);
        
        // 2. Invoke domain logic (factory method)
        var document = Document.Create(
            documentId,
            TenantId.Parse(request.TenantId),
            UserId.Parse(request.UserId),
            metadata);
        
        // 3. Persist (repository)
        await _repository.AddAsync(document, cancellationToken);
        
        // 4. Save changes (EF Core + domain events)
        await _context.SaveChangesAsync(cancellationToken);
        
        // 5. Record outbox (for eventual consistency)
        var domainEvents = document.DomainEvents;
        await _eventRecorder.RecordAsync(domainEvents, cancellationToken);
        
        // 6. Return aggregate ID
        return documentId;
    }
}
```

### Requirements

- ✅ **All commands end with "Command" suffix**
- ✅ **All commands are immutable (init-only)**
- ✅ **All commands have validators**
- ✅ **All command handlers inherit IRequestHandler**
- ✅ **Handlers registered as Transient**
- ✅ **Handlers call repository (never direct EF Core)**
- ✅ **Handlers persist exactly once via SaveChangesAsync**
- ✅ **Handlers record domain events**
- ✅ **No business logic in handlers (delegated to aggregates)**

---

## QUERY STANDARDS

### Query Definition

Every query must:

1. **Inherit IRequest<TDto>** (not entity, but DTO)
2. **Be immutable** (use `init` for properties)
3. **Accept tenant/user context** (for authorization)
4. **Document retrieval** (XML summary)
5. **Be read-only** (no side effects)

### Query Template

```csharp
/// <summary>
/// Retrieves all documents for the current tenant.
/// </summary>
public class GetDocumentsQuery : IRequest<PaginatedList<DocumentDto>>
{
    /// <summary>Tenant ID from context</summary>
    public required string TenantId { get; init; }
    
    /// <summary>User ID for authorization</summary>
    public required string UserId { get; init; }
    
    /// <summary>Page number (1-based)</summary>
    public int Page { get; init; } = 1;
    
    /// <summary>Page size</summary>
    public int PageSize { get; init; } = 20;
    
    /// <summary>Sort column</summary>
    public string? SortBy { get; init; }
}
```

### Query Handler Structure

```csharp
/// <summary>
/// Handler for retrieving documents.
/// </summary>
public class GetDocumentsQueryHandler : IRequestHandler<GetDocumentsQuery, PaginatedList<DocumentDto>>
{
    private readonly IReadRepository<Document> _repository;
    private readonly IMapper _mapper;
    
    public GetDocumentsQueryHandler(
        IReadRepository<Document> repository,
        IMapper mapper)
    {
        _repository = repository;
        _mapper = mapper;
    }
    
    public async Task<PaginatedList<DocumentDto>> Handle(
        GetDocumentsQuery request,
        CancellationToken cancellationToken)
    {
        // 1. Check authorization (thread-safe per tenant)
        // Authorization handled by controller attribute or query filter
        
        // 2. Build query (lazy evaluation)
        var query = _repository.AsQueryable()
            .Where(d => d.TenantId == TenantId.Parse(request.TenantId));
        
        // 3. Apply sorting
        if (!string.IsNullOrEmpty(request.SortBy))
        {
            query = request.SortBy.ToLower() switch
            {
                "name" => query.OrderBy(d => d.Metadata.Name),
                "date" => query.OrderByDescending(d => d.CreatedAt),
                _ => query.OrderByDescending(d => d.CreatedAt)
            };
        }
        else
        {
            query = query.OrderByDescending(d => d.CreatedAt);
        }
        
        // 4. Apply pagination
        var total = await query.CountAsync(cancellationToken);
        var items = await query
            .Skip((request.Page - 1) * request.PageSize)
            .Take(request.PageSize)
            .ToListAsync(cancellationToken);
        
        // 5. Project to DTO
        var dtos = _mapper.Map<List<DocumentDto>>(items);
        
        // 6. Return paginated result (no entity references)
        return new PaginatedList<DocumentDto>(
            dtos,
            total,
            request.Page,
            request.PageSize);
    }
}
```

### Requirements

- ✅ **All queries end with "Query" suffix**
- ✅ **All queries are immutable (init-only)**
- ✅ **All query handlers inherit IRequestHandler<TQuery, TDto>**
- ✅ **Handlers never modify state**
- ✅ **Handlers return DTOs (not entities)**
- ✅ **Handlers are read-only (use IReadRepository if available)**
- ✅ **All async operations use await**
- ✅ **Cancellation tokens propagated**
- ✅ **No business logic in queries**

---

## DTO STANDARDS

### DTO Requirements

DTOs are data contracts for API responses:

```csharp
/// <summary>
/// Document response DTO.
/// </summary>
public class DocumentDto
{
    /// <summary>Unique document identifier</summary>
    public string DocumentId { get; set; } = string.Empty;
    
    /// <summary>Source system of origin</summary>
    public string SourceSystem { get; set; } = string.Empty;
    
    /// <summary>Document status</summary>
    public string Status { get; set; } = string.Empty;
    
    /// <summary>Upload timestamp</summary>
    public DateTime UploadedAt { get; set; }
    
    /// <summary>Classification type (if available)</summary>
    public string? ClassificationType { get; set; }
    
    /// <summary>Extraction results (if available)</summary>
    public ExtractionResultDto? Extraction { get; set; }
}
```

### DTO Mapping (AutoMapper)

```csharp
public class DocumentMappingProfile : Profile
{
    public DocumentMappingProfile()
    {
        CreateMap<Document, DocumentDto>()
            .ForMember(d => d.DocumentId, opt => opt.MapFrom(s => s.Id.Value))
            .ForMember(d => d.SourceSystem, opt => opt.MapFrom(s => s.Metadata.SourceSystem))
            .ForMember(d => d.Status, opt => opt.MapFrom(s => s.Status.ToString()));
    }
}
```

### Requirements

- ✅ **All DTOs have XML documentation**
- ✅ **DTOs expose only serializable properties**
- ✅ **DTOs never expose domain entities directly**
- ✅ **DTOs have default constructors**
- ✅ **Mapping rules centralized in profiles**

---

## PAGINATION STANDARDS

### PaginatedList Contract

```csharp
/// <summary>
/// Paginated list response.
/// </summary>
public class PaginatedList<T>
{
    /// <summary>Items in current page</summary>
    public List<T> Items { get; set; }
    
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

- ✅ **Page numbers are 1-based**
- ✅ **PageSize enforced (min 1, max 100)**
- ✅ **Total count included in all list responses**
- ✅ **HasNextPage/HasPreviousPage computed**

---

## MEDIATOR REGISTRATION

### Program.cs Configuration

```csharp
var builder = WebApplicationBuilder.CreateBuilder(args);

// Register MediatR with handlers
builder.Services.AddMediatR(cfg =>
{
    cfg.RegisterServicesFromAssembly(typeof(CreateDocumentCommand).Assembly);
    cfg.AddOpenBehavior(typeof(ValidationBehavior<,>));
    cfg.AddOpenBehavior(typeof(LoggingBehavior<,>));
});

// Register FluentValidation
builder.Services.AddValidatorsFromAssemblyContaining<CreateDocumentCommandValidator>();

// Register AutoMapper
builder.Services.AddAutoMapper(typeof(DocumentMappingProfile).Assembly);
```

### Behaviors (Pipelines)

```csharp
/// <summary>
/// MediatR behavior for validation.
/// </summary>
public class ValidationBehavior<TRequest, TResponse> : IPipelineBehavior<TRequest, TResponse>
    where TRequest : IRequest<TResponse>
{
    private readonly IEnumerable<IValidator<TRequest>> _validators;
    
    public ValidationBehavior(IEnumerable<IValidator<TRequest>> validators)
    {
        _validators = validators;
    }
    
    public async Task<TResponse> Handle(
        TRequest request,
        RequestHandlerDelegate<TResponse> next,
        CancellationToken cancellationToken)
    {
        var context = new ValidationContext<TRequest>(request);
        var failures = new List<ValidationFailure>();
        
        foreach (var validator in _validators)
        {
            var result = await validator.ValidateAsync(context, cancellationToken);
            failures.AddRange(result.Errors);
        }
        
        if (failures.Count > 0)
            throw new ValidationException(failures);
        
        return await next();
    }
}

/// <summary>
/// MediatR behavior for logging.
/// </summary>
public class LoggingBehavior<TRequest, TResponse> : IPipelineBehavior<TRequest, TResponse>
    where TRequest : IRequest<TResponse>
{
    private readonly ILogger<LoggingBehavior<TRequest, TResponse>> _logger;
    
    public LoggingBehavior(ILogger<LoggingBehavior<TRequest, TResponse>> logger)
    {
        _logger = logger;
    }
    
    public async Task<TResponse> Handle(
        TRequest request,
        RequestHandlerDelegate<TResponse> next,
        CancellationToken cancellationToken)
    {
        _logger.LogInformation("Handling {RequestType}", typeof(TRequest).Name);
        
        try
        {
            var response = await next();
            _logger.LogInformation("Handled {RequestType} successfully", typeof(TRequest).Name);
            return response;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error handling {RequestType}", typeof(TRequest).Name);
            throw;
        }
    }
}
```

---

## VALIDATION PIPELINE

### Validation Flow

```
1. Controller receives request
   ↓
2. MediatR dispatches to handler
   ↓
3. ValidationBehavior intercepts
   ↓
4. FluentValidation validators run
   ↓
5. If invalid → ValidationException raised
   ↓
6. If valid → Handler executes
   ↓
7. Handler delegates to aggregate
   ↓
8. Aggregate enforces business invariants
   ↓
9. Changes persisted via SaveChangesAsync
   ↓
10. Domain events recorded to outbox
   ↓
11. Result returned to controller
```

### Requirements

- ✅ **All validation happens before handler**
- ✅ **Validators registered for all commands**
- ✅ **Invalid commands rejected with 400 BadRequest**
- ✅ **Validation errors include field names and messages**

---

## TESTING PATTERNS

### Command Handler Test

```csharp
[TestClass]
public class CreateDocumentCommandHandlerTests
{
    private readonly IMediator _mediator;
    private readonly IDocumentRepository _repository;
    private readonly IpdDbContext _context;
    
    [TestMethod]
    public async Task Handle_WithValidCommand_CreatesDocumentAndRecordsEvent()
    {
        // Arrange
        var command = new CreateDocumentCommand
        {
            TenantId = "tenant-1",
            UserId = "user-1",
            SourceSystem = "SAP",
            Content = new byte[] { 1, 2, 3 }
        };
        
        // Act
        var result = await _mediator.Send(command);
        
        // Assert
        Assert.IsNotNull(result);
        
        var document = await _repository.GetByIdAsync(result);
        Assert.IsNotNull(document);
        Assert.AreEqual("SAP", document.Metadata.SourceSystem);
        
        var events = await _context.OutboxItems
            .Where(x => x.AggregateId == result.Value)
            .ToListAsync();
        Assert.IsTrue(events.Count > 0);
    }
}
```

### Query Handler Test

```csharp
[TestClass]
public class GetDocumentsQueryHandlerTests
{
    private readonly IMediator _mediator;
    
    [TestMethod]
    public async Task Handle_WithValidQuery_ReturnsPagedDocuments()
    {
        // Arrange
        // Seed database with test documents
        
        var query = new GetDocumentsQuery
        {
            TenantId = "tenant-1",
            UserId = "user-1",
            Page = 1,
            PageSize = 10
        };
        
        // Act
        var result = await _mediator.Send(query);
        
        // Assert
        Assert.IsNotNull(result.Items);
        Assert.IsTrue(result.TotalPages > 0);
    }
}
```

---

## COMMON PATTERNS

### Conditional Logic in Command

```csharp
public async Task<Result<DocumentId>> Handle(
    ClassifyDocumentCommand request,
    CancellationToken cancellationToken)
{
    // Load aggregate
    var document = await _repository.GetByIdAsync(
        DocumentId.Parse(request.DocumentId),
        cancellationToken);
    
    if (document is null)
        return Result<DocumentId>.Failure("Document not found");
    
    // Check authorization
    if (document.TenantId.Value != request.TenantId)
        return Result<DocumentId>.Failure("Access denied");
    
    // Invoke domain logic
    document.ClassifyAs(
        DocumentType.Parse(request.ClassificationType),
        Confidence.Parse(request.ConfidenceScore));
    
    // Persist
    await _context.SaveChangesAsync(cancellationToken);
    
    return Result<DocumentId>.Success(document.Id);
}
```

### Batch Operations

```csharp
public async Task<Result<List<DocumentId>>> Handle(
    ClassifyMultipleDocumentsCommand request,
    CancellationToken cancellationToken)
{
    var results = new List<DocumentId>();
    
    foreach (var documentId in request.DocumentIds)
    {
        var command = new ClassifyDocumentCommand
        {
            DocumentId = documentId,
            ClassificationType = request.ClassificationType,
            // ...
        };
        
        var result = await _mediator.Send(command, cancellationToken);
        if (result.IsSuccess)
            results.Add(result.Value);
    }
    
    return Result<List<DocumentId>>.Success(results);
}
```

---

## ERROR HANDLING

### Result<T> Pattern

```csharp
public abstract record Result
{
    public bool IsSuccess { get; protected set; }
    public string Error { get; protected set; } = string.Empty;
    
    public static Result Success() => new SuccessResult();
    public static Result Failure(string error) => new FailureResult(error);
}

public record Result<T> : Result
{
    public T? Value { get; set; }
    
    public static Result<T> Success(T value) => new SuccessResult<T> { Value = value };
    public static Result<T> Failure(string error) => new FailureResult<T> { Error = error };
}
```

### Exception Handling in Handlers

```csharp
public async Task<Result<DocumentId>> Handle(
    CreateDocumentCommand request,
    CancellationToken cancellationToken)
{
    try
    {
        // ... logic
        return Result<DocumentId>.Success(documentId);
    }
    catch (ValidationException ex)
    {
        return Result<DocumentId>.Failure($"Validation error: {ex.Message}");
    }
    catch (DbUpdateException ex)
    {
        _logger.LogError(ex, "Database error");
        return Result<DocumentId>.Failure("Persistence error occurred");
    }
    catch (Exception ex)
    {
        _logger.LogError(ex, "Unexpected error");
        throw;
    }
}
```

---

## SUMMARY

CQRS implementation in Bold IDP Server follows these standards:

1. **Commands** — Modify state, have validators, registered as Transient
2. **Queries** — Retrieve data, return DTOs, read-only
3. **MediatR** — Central dispatcher with behaviors (validation, logging)
4. **DTOs** — Data contracts for API responses
5. **Pagination** — Standardized PaginatedList<T> with metadata
6. **Validation** — Pipeline-based validation via FluentValidation
7. **Testing** — Handler-level unit tests with test database

All code must adhere to these standards for consistency and maintainability.
