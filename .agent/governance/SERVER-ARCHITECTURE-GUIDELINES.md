# SERVER ARCHITECTURE GUIDELINES
## Bold IDP Server — Clean Architecture with CQRS, DDD, EF Core, and Event-Driven Patterns

---

## CORE ARCHITECTURAL PRINCIPLES

### 1. Clean Architecture Layering

All server code must follow strict layering with unidirectional dependencies flowing from outer to inner:

```
┌─────────────────────────────────────────────┐
│  API Layer (Controllers, Middleware)        │
├─────────────────────────────────────────────┤
│  Application Layer (Commands, Queries)      │
├─────────────────────────────────────────────┤
│  Domain Layer (Entities, Value Objects)     │
├─────────────────────────────────────────────┤
│  Infrastructure Layer (EF Core, Services)   │
├─────────────────────────────────────────────┤
│  Shared Kernel (Common types)               │
└─────────────────────────────────────────────┘

Dependencies: API → Application → Domain
             ↓           ↓          ↓
          Infrastructure ← ← ← ← ←
```

### 2. Dependency Inversion

- **Never**: Inner layers depend on outer layers
- **Never**: Direct database access outside Infrastructure
- **Always**: Inject abstractions, not implementations
- **Always**: Use interfaces for cross-layer communication

### 3. Single Responsibility

- Each module handles one business capability
- Each class has one reason to change
- Domain classes encode business rules only

---

## CQRS PATTERN REQUIREMENTS

### Command Handler Structure

```csharp
public class CreateDocumentCommand : IRequest<DocumentId>
{
    public required string TenantId { get; init; }
    public required string SourceSystem { get; init; }
    public required byte[] Content { get; init; }
}

public class CreateDocumentCommandHandler : IRequestHandler<CreateDocumentCommand, DocumentId>
{
    private readonly IDocumentRepository _repository;
    private readonly IDomainEventDispatcher _dispatcher;
    
    public async Task<DocumentId> Handle(CreateDocumentCommand request, CancellationToken cancellationToken)
    {
        // 1. Validate command
        // 2. Load aggregates
        // 3. Invoke domain logic
        // 4. Persist changes (EF Core SaveChangesAsync)
        // 5. Dispatch domain events (for eventual consistency)
        // 6. Return result
    }
}
```

### Query Handler Structure

```csharp
public class GetDocumentQuery : IRequest<DocumentDto>
{
    public required string DocumentId { get; init; }
}

public class GetDocumentQueryHandler : IRequestHandler<GetDocumentQuery, DocumentDto>
{
    private readonly IReadRepository<Document> _repository;
    
    public async Task<DocumentDto> Handle(GetDocumentQuery request, CancellationToken cancellationToken)
    {
        // 1. Query read model (no side effects)
        // 2. Project to DTO
        // 3. Return immediately
    }
}
```

### Requirements

- ✅ **All Commands return IRequest<TResult>**
- ✅ **All Queries return IRequest<TDto>**
- ✅ **Handlers are registered as transient**
- ✅ **Validation occurs in command validators (using FluentValidation)**
- ✅ **Queries never modify state**
- ✅ **Separation of read/write models where beneficial**

---

## DOMAIN-DRIVEN DESIGN REQUIREMENTS

### Entity Definition

```csharp
public class Document : AggregateRoot
{
    // Constructor enforces invariants
    private Document() { } // EF Core only
    
    public DocumentId Id { get; private set; }
    public TenantId TenantId { get; private set; }
    public DocumentMetadata Metadata { get; private set; }
    public DocumentStatus Status { get; private set; }
    
    // Factory method
    public static Document Create(
        DocumentId id,
        TenantId tenantId,
        DocumentMetadata metadata)
    {
        var document = new Document
        {
            Id = id,
            TenantId = tenantId,
            Metadata = metadata,
            Status = DocumentStatus.Uploaded
        };
        
        document.AddDomainEvent(new DocumentUploadedEvent(id));
        return document;
    }
    
    // Business operation
    public void ClassifyAs(DocumentType type, Confidence confidence)
    {
        if (Status != DocumentStatus.Uploaded)
            throw new InvalidOperationException("Cannot classify non-uploaded document");
        
        Metadata = Metadata.WithClassification(type, confidence);
        AddDomainEvent(new DocumentClassifiedEvent(Id, type));
    }
}
```

### Value Object Definition

```csharp
public class DocumentMetadata : ValueObject
{
    public string SourceSystem { get; }
    public string SourceDocumentType { get; }
    public DateTime CreatedAt { get; }
    
    private DocumentMetadata() { } // EF Core only
    
    public DocumentMetadata(string sourceSystem, string sourceDocumentType)
    {
        if (string.IsNullOrWhiteSpace(sourceSystem))
            throw new ArgumentException("Source system required");
        
        SourceSystem = sourceSystem;
        SourceDocumentType = sourceDocumentType;
        CreatedAt = DateTime.UtcNow;
    }
    
    public DocumentMetadata WithClassification(DocumentType type, Confidence confidence)
    {
        return new DocumentMetadata(SourceSystem, SourceDocumentType)
        {
            Type = type,
            Confidence = confidence
        };
    }
    
    protected override IEnumerable<object> GetEqualityComponents()
    {
        yield return SourceSystem;
        yield return SourceDocumentType;
        yield return CreatedAt;
    }
}
```

### Requirements

- ✅ **Aggregates enforce invariants in methods**
- ✅ **Value objects are immutable**
- ✅ **Business logic lives in aggregates, not services**
- ✅ **Domain events capture state changes**
- ✅ **Repositories only accessed from aggregates**
- ✅ **No public setters on aggregate properties**

---

## ENTITY FRAMEWORK CORE REQUIREMENTS

### DbContext Configuration

```csharp
public class IpdDbContext : DbContext
{
    public IpdDbContext(DbContextOptions<IpdDbContext> options) : base(options) { }
    
    public DbSet<Document> Documents { get; set; }
    public DbSet<DocumentClassification> Classifications { get; set; }
    
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        
        // Configure aggregates
        modelBuilder.ApplyConfiguration(new DocumentConfiguration());
        
        // Enable tenant filtering
        modelBuilder.Entity<Document>().HasQueryFilter(d => d.TenantId == _currentTenantId);
    }
    
    public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        // 1. Generate domain events before save
        var events = ExtractDomainEvents();
        
        // 2. Persist changes
        var result = await base.SaveChangesAsync(cancellationToken);
        
        // 3. Publish domain events (for outbox pattern)
        await _outboxService.RecordEvents(events, cancellationToken);
        
        return result;
    }
}
```

### Aggregate Configuration

```csharp
public class DocumentConfiguration : IEntityTypeConfiguration<Document>
{
    public void Configure(EntityTypeBuilder<Document> builder)
    {
        // Primary key
        builder.HasKey(d => d.Id);
        builder.Property(d => d.Id).HasConversion(x => x.Value, v => new DocumentId(v));
        
        // Tenant filtering (multi-tenancy)
        builder.HasQueryFilter(d => d.TenantId == EF.Property<string>("TenantId"));
        
        // Value objects
        builder.OwnsOne(d => d.Metadata, mb =>
        {
            mb.Property(m => m.SourceSystem).HasMaxLength(100);
            mb.Property(m => m.SourceDocumentType).HasMaxLength(100);
        });
        
        // Navigation properties
        builder.HasMany(d => d.Classifications)
               .WithOne()
               .HasForeignKey(c => c.DocumentId)
               .OnDelete(DeleteBehavior.Cascade);
        
        // Indexing for performance
        builder.HasIndex(d => d.TenantId);
        builder.HasIndex(d => d.Status);
    }
}
```

### Requirements

- ✅ **Lazy loading disabled (explicit loading with .Include())**
- ✅ **All queries async (never .ToList(), use .ToListAsync())**
- ✅ **Cancellation tokens on all async operations**
- ✅ **Tenant filtering configured in DbContext**
- ✅ **Shadow properties for multi-tenancy**
- ✅ **Owned types for value objects**
- ✅ **Migrations tracked in version control**
- ✅ **Aggregate roots only accessible through repositories**

---

## EVENT-DRIVEN ARCHITECTURE REQUIREMENTS

### Domain Events

```csharp
public abstract class DomainEvent
{
    public Guid EventId { get; protected set; } = Guid.NewGuid();
    public DateTime Timestamp { get; protected set; } = DateTime.UtcNow;
    public string AggregateId { get; protected set; }
}

public class DocumentUploadedEvent : DomainEvent
{
    public DocumentId DocumentId { get; init; }
    public string SourceSystem { get; init; }
    public DateTime UploadedAt { get; init; } = DateTime.UtcNow;
}

public class DocumentClassifiedEvent : DomainEvent
{
    public DocumentId DocumentId { get; init; }
    public DocumentType ClassificationType { get; init; }
    public Confidence Confidence { get; init; }
}
```

### Outbox Pattern Implementation

```csharp
public class OutboxItem
{
    public Guid Id { get; set; }
    public string AggregateId { get; set; }
    public string EventType { get; set; }
    public string EventData { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? PublishedAt { get; set; }
}

public class RecordDomainEventsService
{
    public async Task RecordEventsAsync(List<DomainEvent> events, IpdDbContext context)
    {
        foreach (var @event in events)
        {
            var outboxItem = new OutboxItem
            {
                AggregateId = @event.AggregateId,
                EventType = @event.GetType().Name,
                EventData = JsonConvert.SerializeObject(@event),
                CreatedAt = @event.Timestamp,
                PublishedAt = null  // Published by background job
            };
            
            context.OutboxItems.Add(outboxItem);
        }
        
        await context.SaveChangesAsync();
    }
}
```

### Background Job for Event Publishing

```csharp
public class PublishOutboxEventsJob
{
    private readonly IpdDbContext _context;
    private readonly IServiceProvider _serviceProvider;
    
    [Queue("events")]
    public async Task Execute()
    {
        var unpublishedEvents = await _context.OutboxItems
            .Where(x => x.PublishedAt == null)
            .ToListAsync();
        
        foreach (var item in unpublishedEvents)
        {
            var @event = JsonConvert.DeserializeObject(item.EventData);
            var handlerType = Type.GetType(item.EventType);
            var handler = _serviceProvider.GetService(handlerType);
            
            // Invoke handler
            await (dynamic)handler.Handle(@event, CancellationToken.None);
            
            item.PublishedAt = DateTime.UtcNow;
        }
        
        await _context.SaveChangesAsync();
    }
}
```

### Requirements

- ✅ **Domain events defined in Domain layer**
- ✅ **Events published through outbox pattern**
- ✅ **Background job processes outbox asynchronously**
- ✅ **Event handlers are stateless**
- ✅ **Events immutable after creation**
- ✅ **Event sourcing optional (outbox sufficient for IDP)**

---

## MULTI-TENANCY REQUIREMENTS

### Tenant Context Propagation

```csharp
public class ViewerContext
{
    public string TenantId { get; set; }
    public string UserId { get; set; }
    public string[] Roles { get; set; }
    // ... permission flags
}

public class TenantIdAccessor
{
    private readonly IHttpContextAccessor _httpContextAccessor;
    
    public string GetTenantId()
    {
        var tenantId = _httpContextAccessor.HttpContext?
            .Items.TryGetValue("TenantId", out var value)
            ? value as string
            : null;
        
        return tenantId ?? throw new UnauthorizedAccessException("Tenant not resolved");
    }
}
```

### Requirements

- ✅ **Tenant ID extracted from claims/header on every request**
- ✅ **Tenant ID propagated to EF Core query filter**
- ✅ **Tenant ID included in all command contexts**
- ✅ **Cross-tenant access impossible (enforced by filters)**
- ✅ **Tenant ID logged in all audit trails**

---

## API LAYER REQUIREMENTS

### Controller Requirements

```csharp
[ApiController]
[Route("api/v{version:apiVersion}/[controller]")]
[ApiVersion("1.0")]
public class DocumentsController : ControllerBase
{
    private readonly IMediator _mediator;
    private readonly IViewerContextResolver _contextResolver;
    
    public DocumentsController(IMediator mediator, IViewerContextResolver contextResolver)
    {
        _mediator = mediator;
        _contextResolver = contextResolver;
    }
    
    /// <summary>
    /// Retrieve all documents for the current tenant.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token</param>
    /// <returns>List of documents</returns>
    [HttpGet]
    [ProducesResponseType(typeof(PaginatedList<DocumentDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<PaginatedList<DocumentDto>>> GetDocuments(CancellationToken cancellationToken)
    {
        var context = _contextResolver.Resolve(User);
        var query = new GetDocumentsQuery { TenantId = context.TenantId };
        var result = await _mediator.Send(query, cancellationToken);
        return Ok(result);
    }
    
    /// <summary>
    /// Upload a new document.
    /// </summary>
    /// <param name="model">Upload payload</param>
    /// <param name="cancellationToken">Cancellation token</param>
    /// <returns>Created document ID</returns>
    [HttpPost]
    [ProducesResponseType(typeof(DocumentIdResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<DocumentIdResponse>> Upload(
        [FromForm] DocumentUploadModel model,
        CancellationToken cancellationToken)
    {
        var context = _contextResolver.Resolve(User);
        var command = new CreateDocumentCommand 
        { 
            TenantId = context.TenantId,
            SourceSystem = model.SourceSystem,
            Content = await model.Document.GetBytesAsync(cancellationToken)
        };
        var result = await _mediator.Send(command, cancellationToken);
        return CreatedAtAction(nameof(GetDocumentDetail), new { id = result }, new { documentId = result });
    }
}
```

### Requirements

- ✅ **All actions are async**
- ✅ **All actions accept CancellationToken**
- ✅ **All actions have XML documentation**
- ✅ **All actions have ProducesResponseType attributes**
- ✅ **Controllers inject only IMediator and IViewerContextResolver**
- ✅ **No business logic in controllers**
- ✅ **All responses follow standard contract format**

---

## AUTHORIZATION AND SECURITY

### Permission Requirements

- ✅ **All endpoints require Authorization attribute**
- ✅ **Tenant filtering prevents cross-tenant access**
- ✅ **Role-based access control (RBAC) in handler layer**
- ✅ **Resource-level access checks in handlers**
- ✅ **No PII in logs or error messages**

---

## TESTING REQUIREMENTS

### Unit Tests

```csharp
[TestClass]
public class CreateDocumentCommandHandlerTests
{
    private readonly CreateDocumentCommandHandler _handler;
    private readonly Mock<IDocumentRepository> _repositoryMock;
    
    [TestMethod]
    public async Task Handle_WithValidCommand_CreatesDocument()
    {
        // Arrange
        var command = new CreateDocumentCommand 
        { 
            TenantId = "tenant-1",
            SourceSystem = "SAP",
            Content = new byte[] { 1, 2, 3 }
        };
        
        // Act
        var result = await _handler.Handle(command, CancellationToken.None);
        
        // Assert
        Assert.IsNotNull(result);
        _repositoryMock.Verify(r => r.AddAsync(It.IsAny<Document>(), CancellationToken.None), Times.Once);
    }
}
```

### Integration Tests

```csharp
[TestClass]
public class DocumentUploadIntegrationTests : IAsyncLifetime
{
    private readonly TestDatabase _database;
    
    [TestMethod]
    public async Task Upload_CreatesDocumentAndRecordsOutboxEvent()
    {
        // Arrange
        var command = new CreateDocumentCommand { /* ... */ };
        
        // Act
        var result = await _mediator.Send(command);
        
        // Assert
        var document = await _database.Documents.FindAsync(result);
        Assert.IsNotNull(document);
        
        var outboxItem = await _database.OutboxItems.FirstOrDefaultAsync(x => x.AggregateId == result.Value);
        Assert.IsNotNull(outboxItem);
    }
}
```

### Requirements

- ✅ **100% test coverage for all business logic**
- ✅ **All domain events tested**
- ✅ **CQRS handlers individually testable**
- ✅ **Integration tests with real database**
- ✅ **No mocking of domain objects**

---

## NAMING CONVENTIONS

| Item | Convention | Example |
|------|-----------|---------|
| Aggregates | Noun (singular) | Document, Invoice |
| Commands | Verb + Noun + "Command" | CreateDocumentCommand |
| Queries | "Get" + Noun + "Query" | GetDocumentsQuery |
| Events | Noun + Verb (past tense) + "Event" | DocumentUploadedEvent |
| Services | Interface starting with I | IDocumentClassificationService |
| Repositories | Interface with aggregate name | IDocumentRepository |
| Handlers | Entity + Handler + Action | CreateDocumentCommandHandler |
| DTOs | Class name + "Dto" | DocumentDto |
| Requests | Class name + "Request" (or no suffix) | CreateDocumentRequest |
| Responses | Class name + "Response" | DocumentIdResponse |

---

## CODE REVIEW GATES

### Architecture Gate — Must Pass

- ✅ No inner layer depends on outer layer
- ✅ All domain logic in Domain layer
- ✅ All CQRS handlers delegate to domain
- ✅ All EF Core logic isolated to Infrastructure
- ✅ No circular dependencies

### CQRS Gate — Must Pass

- ✅ Commands and queries properly segregated
- ✅ Queries return DTOs, not entities
- ✅ Command handlers modify state
- ✅ Query handlers never modify state
- ✅ Validation in validators, not handlers

### DDD Gate — Must Pass

- ✅ Business rules in aggregates
- ✅ Aggregates enforce invariants
- ✅ Value objects immutable
- ✅ Domain events record changes
- ✅ No anemic domain models

### EF Core Gate — Must Pass

- ✅ All queries async
- ✅ Cancellation tokens on all async methods
- ✅ No lazy loading
- ✅ No sync-over-async
- ✅ Tenant filtering in query filters

### Event-Driven Gate — Must Pass

- ✅ Domain events for all state changes
- ✅ Events recorded in outbox
- ✅ Background job publishes events
- ✅ Event handlers stateless
- ✅ No synchronous event handling

---

## SUMMARY

All server code must adhere to these guidelines:

1. **Clean Architecture** — Strict layering with unidirectional dependencies
2. **CQRS** — Segregated commands and queries via MediatR
3. **DDD** — Domain-driven design with aggregates, value objects, domain events
4. **EF Core** — Async-only data access with query filters for multi-tenancy
5. **Event-Driven** — Outbox pattern with background job event publishing
6. **API** — XML-documented controllers with OpenAPI compliance
7. **Security** — Tenant filtering and role-based access control
8. **Testing** — Comprehensive unit and integration testing

These guidelines are **mandatory** for all new features and architecture validation gates.
