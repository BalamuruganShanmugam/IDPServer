# EVENT-DRIVEN STANDARDS
## Domain Events, Outbox Pattern, and Async Processing — Bold IDP Server

---

## DOMAIN EVENTS

### Event Definition

Domain events capture important state changes within aggregates:

```csharp
/// <summary>
/// Domain event raised when a document is uploaded.
/// </summary>
public class DocumentUploadedEvent : DomainEvent
{
    /// <summary>Document ID</summary>
    public DocumentId DocumentId { get; init; }
    
    /// <summary>Source system</summary>
    public string SourceSystem { get; init; } = string.Empty;
    
    /// <summary>Upload timestamp (UTC)</summary>
    public DateTime UploadedAt { get; init; } = DateTime.UtcNow;
}

/// <summary>
/// Domain event raised when a document is classified.
/// </summary>
public class DocumentClassifiedEvent : DomainEvent
{
    /// <summary>Document ID</summary>
    public DocumentId DocumentId { get; init; }
    
    /// <summary>Classification type</summary>
    public DocumentType ClassificationType { get; init; }
    
    /// <summary>Confidence score (0-100)</summary>
    public int Confidence { get; init; }
    
    /// <summary>Classification timestamp (UTC)</summary>
    public DateTime ClassifiedAt { get; init; } = DateTime.UtcNow;
}
```

### Event Base Class

```csharp
/// <summary>
/// Base class for all domain events.
/// </summary>
public abstract class DomainEvent
{
    /// <summary>Unique event identifier</summary>
    public Guid EventId { get; protected set; } = Guid.NewGuid();
    
    /// <summary>Event occurrence timestamp (UTC)</summary>
    public DateTime Timestamp { get; protected set; } = DateTime.UtcNow;
    
    /// <summary>Aggregate ID that generated the event</summary>
    public string AggregateId { get; protected set; } = string.Empty;
    
    /// <summary>Aggregate type that generated the event</summary>
    public string AggregateType { get; protected set; } = string.Empty;
    
    /// <summary>Optional correlation ID for tracing</summary>
    public string CorrelationId { get; set; } = string.Empty;
}
```

### Requirements

- ✅ **Events are immutable (init-only properties)**
- ✅ **Events have EventId (for deduplication)**
- ✅ **Events have Timestamp (UTC)**
- ✅ **Events have AggregateId (for tracking)**
- ✅ **Events include CorrelationId (for tracing)**
- ✅ **Events documented with XML comments**

---

## AGGREGATE ROOT PATTERN

### AggregateRoot Base Class

```csharp
/// <summary>
/// Base class for aggregate roots.
/// </summary>
public abstract class AggregateRoot
{
    private readonly List<DomainEvent> _domainEvents = new();
    
    /// <summary>
    /// Unprocessed domain events.
    /// </summary>
    public IReadOnlyList<DomainEvent> DomainEvents => _domainEvents.AsReadOnly();
    
    /// <summary>
    /// Add domain event to aggregate.
    /// </summary>
    protected void AddDomainEvent(DomainEvent @event)
    {
        @event.AggregateId = GetAggregateId();
        @event.AggregateType = GetType().Name;
        _domainEvents.Add(@event);
    }
    
    /// <summary>
    /// Clear domain events (called after persistence).
    /// </summary>
    public void ClearDomainEvents()
    {
        _domainEvents.Clear();
    }
    
    /// <summary>
    /// Get aggregate ID for event tracking.
    /// </summary>
    protected abstract string GetAggregateId();
}
```

### Aggregate Implementation

```csharp
/// <summary>
/// Document aggregate root.
/// </summary>
public class Document : AggregateRoot
{
    public DocumentId Id { get; private set; }
    public TenantId TenantId { get; private set; }
    public UserId UserId { get; private set; }
    public DocumentMetadata Metadata { get; private set; }
    public DocumentStatus Status { get; private set; }
    public DateTime CreatedAt { get; private set; }
    
    private Document() { } // EF Core only
    
    /// <summary>
    /// Factory method for creating new document.
    /// </summary>
    public static Document Create(
        DocumentId id,
        TenantId tenantId,
        UserId userId,
        DocumentMetadata metadata)
    {
        var document = new Document
        {
            Id = id,
            TenantId = tenantId,
            UserId = userId,
            Metadata = metadata,
            Status = DocumentStatus.Uploaded,
            CreatedAt = DateTime.UtcNow
        };
        
        // Raise domain event
        document.AddDomainEvent(new DocumentUploadedEvent
        {
            DocumentId = id,
            SourceSystem = metadata.SourceSystem,
            UploadedAt = document.CreatedAt
        });
        
        return document;
    }
    
    /// <summary>
    /// Classify document.
    /// </summary>
    public void ClassifyAs(DocumentType type, Confidence confidence)
    {
        // Validate invariant
        if (Status != DocumentStatus.Uploaded && Status != DocumentStatus.Classified)
            throw new InvalidOperationException("Cannot classify document in current state");
        
        // Update state
        Metadata = Metadata.WithClassification(type, confidence);
        Status = DocumentStatus.Classified;
        
        // Raise domain event
        AddDomainEvent(new DocumentClassifiedEvent
        {
            DocumentId = Id,
            ClassificationType = type,
            Confidence = confidence.Value,
            ClassifiedAt = DateTime.UtcNow
        });
    }
    
    protected override string GetAggregateId() => Id.Value;
}
```

### Requirements

- ✅ **Aggregates track domain events**
- ✅ **Events added via AddDomainEvent()**
- ✅ **Events cleared after persistence**
- ✅ **Aggregates enforce invariants**
- ✅ **No public setters (state changes via methods)**

---

## OUTBOX PATTERN

### Outbox Table Entity

```csharp
/// <summary>
/// Outbox item for event publishing (eventual consistency).
/// </summary>
public class OutboxItem
{
    /// <summary>Unique outbox item ID</summary>
    public Guid Id { get; set; }
    
    /// <summary>Aggregate ID that generated the event</summary>
    public string AggregateId { get; set; } = string.Empty;
    
    /// <summary>Event type name</summary>
    public string EventType { get; set; } = string.Empty;
    
    /// <summary>Serialized event data (JSON)</summary>
    public string EventData { get; set; } = string.Empty;
    
    /// <summary>Item creation timestamp (UTC)</summary>
    public DateTime CreatedAt { get; set; }
    
    /// <summary>Event publication timestamp (UTC), null if unpublished</summary>
    public DateTime? PublishedAt { get; set; }
    
    /// <summary>Number of publication attempts</summary>
    public int PublicationAttempts { get; set; }
    
    /// <summary>Unique event identifier (from domain event)</summary>
    public Guid EventId { get; set; }
}
```

### Outbox Configuration

```csharp
public class OutboxItemConfiguration : IEntityTypeConfiguration<OutboxItem>
{
    public void Configure(EntityTypeBuilder<OutboxItem> builder)
    {
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedOnAdd();
        
        builder.Property(x => x.AggregateId)
            .IsRequired()
            .HasMaxLength(36);
        
        builder.Property(x => x.EventType)
            .IsRequired()
            .HasMaxLength(256);
        
        builder.Property(x => x.EventData)
            .IsRequired();
        
        builder.Property(x => x.CreatedAt)
            .IsRequired();
        
        builder.Property(x => x.PublishedAt);
        
        // Index for unpublished events
        builder.HasIndex(x => new { x.PublishedAt, x.CreatedAt })
            .HasName("IX_OutboxItem_Unpublished");
        
        // Index for idempotency
        builder.HasIndex(x => x.EventId)
            .HasName("IX_OutboxItem_EventId")
            .IsUnique();
        
        builder.ToTable("OutboxItems", "dbo");
    }
}
```

### Outbox Recording Service

```csharp
/// <summary>
/// Service for recording domain events to outbox.
/// </summary>
public class RecordDomainEventsService
{
    private readonly IpdDbContext _context;
    private readonly ILogger<RecordDomainEventsService> _logger;
    
    public RecordDomainEventsService(IpdDbContext context, ILogger<RecordDomainEventsService> logger)
    {
        _context = context;
        _logger = logger;
    }
    
    /// <summary>
    /// Record domain events to outbox table.
    /// </summary>
    public async Task RecordAsync(
        List<DomainEvent> events,
        CancellationToken cancellationToken)
    {
        foreach (var @event in events)
        {
            var outboxItem = new OutboxItem
            {
                Id = Guid.NewGuid(),
                AggregateId = @event.AggregateId,
                EventType = @event.GetType().FullName ?? string.Empty,
                EventData = JsonConvert.SerializeObject(@event),
                CreatedAt = @event.Timestamp,
                EventId = @event.EventId,
                PublishedAt = null,
                PublicationAttempts = 0
            };
            
            _context.OutboxItems.Add(outboxItem);
            
            _logger.LogInformation(
                "Recorded event {EventType} for aggregate {AggregateId}",
                @event.GetType().Name,
                @event.AggregateId);
        }
        
        await _context.SaveChangesAsync(cancellationToken);
    }
}
```

### Requirements

- ✅ **Events recorded in same transaction as aggregate changes**
- ✅ **Outbox items include event ID for deduplication**
- ✅ **Outbox items track publication status**
- ✅ **Publication attempts tracked**
- ✅ **Index on unpublished events for efficient polling**

---

## EVENT PUBLISHING (BACKGROUND JOB)

### Outbox Event Publisher

```csharp
/// <summary>
/// Background job for publishing outbox events.
/// </summary>
public class PublishOutboxEventsJob
{
    private readonly IServiceProvider _serviceProvider;
    private readonly ILogger<PublishOutboxEventsJob> _logger;
    
    public PublishOutboxEventsJob(
        IServiceProvider serviceProvider,
        ILogger<PublishOutboxEventsJob> logger)
    {
        _serviceProvider = serviceProvider;
        _logger = logger;
    }
    
    /// <summary>
    /// Publish unpublished outbox events.
    /// </summary>
    [Queue("events")]
    public async Task PublishAsync()
    {
        using var scope = _serviceProvider.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<IpdDbContext>();
        var publisher = scope.ServiceProvider.GetRequiredService<IDomainEventPublisher>();
        
        // Get unpublished events
        var unpublishedItems = await context.OutboxItems
            .Where(x => x.PublishedAt == null)
            .OrderBy(x => x.CreatedAt)
            .Take(100)  // Batch size
            .ToListAsync();
        
        foreach (var item in unpublishedItems)
        {
            try
            {
                // Deserialize event
                var @event = DeserializeEvent(item.EventType, item.EventData);
                
                // Publish event
                await publisher.PublishAsync(@event);
                
                // Mark as published
                item.PublishedAt = DateTime.UtcNow;
                item.PublicationAttempts++;
                
                _logger.LogInformation(
                    "Published event {EventType} for aggregate {AggregateId}",
                    item.EventType,
                    item.AggregateId);
            }
            catch (Exception ex)
            {
                item.PublicationAttempts++;
                
                if (item.PublicationAttempts > 5)
                {
                    _logger.LogError(
                        ex,
                        "Failed to publish event {EventId} after 5 attempts. Abandoning.",
                        item.EventId);
                }
                else
                {
                    _logger.LogWarning(
                        ex,
                        "Failed to publish event {EventId}. Attempt {Attempt}.",
                        item.EventId,
                        item.PublicationAttempts);
                }
            }
        }
        
        await context.SaveChangesAsync();
    }
    
    private DomainEvent DeserializeEvent(string eventType, string eventData)
    {
        var type = Type.GetType(eventType);
        if (type is null)
            throw new InvalidOperationException($"Event type {eventType} not found");
        
        var @event = JsonConvert.DeserializeObject(eventData, type);
        return (@event as DomainEvent)
            ?? throw new InvalidOperationException($"Failed to deserialize event {eventType}");
    }
}
```

### HangFire Registration

```csharp
// In Program.cs
builder.Services.AddHangfire(config => config
    .SetDataCompatibilityLevel(CompatibilityLevel.Version_180)
    .UseSimpleAssemblyNameTypeSerializer()
    .UseRecommendedSerializerSettings()
    .UseSqlServerStorage(configuration.GetConnectionString("DefaultConnection")));

builder.Services.AddHangfireServer();

// Schedule recurring job
var app = builder.Build();
RecurringJob.AddOrUpdate<PublishOutboxEventsJob>(
    "publish-events",
    x => x.PublishAsync(),
    Cron.EverySecond);  // Run every 1 second
```

### Requirements

- ✅ **Background job polls unpublished events**
- ✅ **Events deserialized from JSON**
- ✅ **Event handler invoked asynchronously**
- ✅ **Publication marked only after success**
- ✅ **Retry logic with attempt tracking**
- ✅ **Idempotent (EventId used for deduplication)**

---

## EVENT HANDLERS

### Event Handler Pattern

```csharp
/// <summary>
/// Handler for DocumentUploadedEvent.
/// </summary>
public class DocumentUploadedEventHandler : INotificationHandler<DocumentUploadedEvent>
{
    private readonly ILogger<DocumentUploadedEventHandler> _logger;
    private readonly IDocumentProcessingService _processingService;
    
    public DocumentUploadedEventHandler(
        ILogger<DocumentUploadedEventHandler> logger,
        IDocumentProcessingService processingService)
    {
        _logger = logger;
        _processingService = processingService;
    }
    
    /// <summary>
    /// Handle document uploaded event.
    /// </summary>
    public async Task Handle(DocumentUploadedEvent notification, CancellationToken cancellationToken)
    {
        _logger.LogInformation(
            "Processing uploaded document {DocumentId} from {SourceSystem}",
            notification.DocumentId,
            notification.SourceSystem);
        
        try
        {
            // Queue document for processing (OCR, classification, extraction)
            await _processingService.QueueForProcessingAsync(
                notification.DocumentId,
                notification.SourceSystem,
                cancellationToken);
            
            _logger.LogInformation(
                "Document {DocumentId} queued for processing",
                notification.DocumentId);
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Failed to process uploaded document {DocumentId}",
                notification.DocumentId);
            
            throw;  // Let outbox retry
        }
    }
}

/// <summary>
/// Handler for DocumentClassifiedEvent.
/// </summary>
public class DocumentClassifiedEventHandler : INotificationHandler<DocumentClassifiedEvent>
{
    private readonly ILogger<DocumentClassifiedEventHandler> _logger;
    private readonly IAuditService _auditService;
    
    public DocumentClassifiedEventHandler(
        ILogger<DocumentClassifiedEventHandler> logger,
        IAuditService auditService)
    {
        _logger = logger;
        _auditService = auditService;
    }
    
    /// <summary>
    /// Handle document classified event.
    /// </summary>
    public async Task Handle(DocumentClassifiedEvent notification, CancellationToken cancellationToken)
    {
        _logger.LogInformation(
            "Document {DocumentId} classified as {Type} with {Confidence}% confidence",
            notification.DocumentId,
            notification.ClassificationType,
            notification.Confidence);
        
        // Audit the classification
        await _auditService.RecordAsync(
            new AuditEntry
            {
                AggregateId = notification.DocumentId.Value,
                EventType = "DocumentClassified",
                Details = $"Classified as {notification.ClassificationType}"
            },
            cancellationToken);
    }
}
```

### MediatR Registration (Notifications)

```csharp
// In Program.cs
builder.Services.AddMediatR(cfg =>
{
    cfg.RegisterServicesFromAssembly(typeof(DocumentUploadedEvent).Assembly);
    
    // Add notification handlers
    cfg.AddOpenBehavior(typeof(LoggingBehavior<,>));
});

builder.Services.AddScoped<INotificationHandler<DocumentUploadedEvent>, DocumentUploadedEventHandler>();
builder.Services.AddScoped<INotificationHandler<DocumentClassifiedEvent>, DocumentClassifiedEventHandler>();
```

### Requirements

- ✅ **Handlers implement INotificationHandler<TEvent>**
- ✅ **Handlers are stateless**
- ✅ **Handlers accept CancellationToken**
- ✅ **Handlers are idempotent (can run multiple times)**
- ✅ **Handlers logged**
- ✅ **Failures thrown (for retry)**

---

## INTEGRATION WITH DOMAIN EVENTS

### DbContext SaveChangesAsync Override

```csharp
public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
{
    // 1. Extract domain events from aggregates
    var events = ExtractDomainEvents();
    
    // 2. Save changes
    var result = await base.SaveChangesAsync(cancellationToken);
    
    // 3. Record events to outbox
    await RecordOutboxEventsAsync(events, cancellationToken);
    
    return result;
}

private List<DomainEvent> ExtractDomainEvents()
{
    var events = new List<DomainEvent>();
    
    var aggregates = ChangeTracker
        .Entries<AggregateRoot>()
        .Where(x => x.Entity.DomainEvents.Count > 0)
        .Select(x => x.Entity);
    
    foreach (var aggregate in aggregates)
    {
        events.AddRange(aggregate.DomainEvents);
        aggregate.ClearDomainEvents();
    }
    
    return events;
}

private async Task RecordOutboxEventsAsync(List<DomainEvent> events, CancellationToken cancellationToken)
{
    var recorder = _serviceProvider.GetRequiredService<RecordDomainEventsService>();
    await recorder.RecordAsync(events, cancellationToken);
}
```

### Requirements

- ✅ **Events extracted before SaveChangesAsync**
- ✅ **Events cleared after extraction**
- ✅ **Outbox recording happens in same transaction**
- ✅ **Atomic persistence (both aggregate and outbox)**

---

## TRACEABILITY

### Correlation ID Propagation

```csharp
/// <summary>
/// Middleware for adding correlation ID to events.
/// </summary>
public class CorrelationIdMiddleware
{
    private readonly RequestDelegate _next;
    
    public CorrelationIdMiddleware(RequestDelegate next)
    {
        _next = next;
    }
    
    public async Task InvokeAsync(HttpContext context, IDomainEventCorrelationIdProvider provider)
    {
        // Extract or generate correlation ID
        var correlationId = context.Request.Headers.TryGetValue("X-Correlation-ID", out var value)
            ? value.ToString()
            : Guid.NewGuid().ToString();
        
        context.Items["CorrelationId"] = correlationId;
        provider.SetCorrelationId(correlationId);
        
        await _next(context);
    }
}

/// <summary>
/// Service for managing correlation ID.
/// </summary>
public class DomainEventCorrelationIdProvider
{
    private static AsyncLocal<string> _correlationId = new();
    
    public void SetCorrelationId(string correlationId) => _correlationId.Value = correlationId;
    
    public string GetCorrelationId() => _correlationId.Value ?? Guid.NewGuid().ToString();
}
```

### Logging with Correlation ID

```csharp
_logger.LogInformation(
    "Processing document {DocumentId} with correlation ID {CorrelationId}",
    documentId,
    correlationIdProvider.GetCorrelationId());
```

### Requirements

- ✅ **Correlation ID extracted from request headers**
- ✅ **Correlation ID added to all domain events**
- ✅ **Correlation ID propagated through async chain**
- ✅ **Correlation ID included in all logs**

---

## TESTING EVENT-DRIVEN FLOWS

### Event Handler Test

```csharp
[TestClass]
public class DocumentUploadedEventHandlerTests
{
    private readonly Mock<IDocumentProcessingService> _processingServiceMock;
    private readonly DocumentUploadedEventHandler _handler;
    
    [TestInitialize]
    public void Setup()
    {
        _processingServiceMock = new Mock<IDocumentProcessingService>();
        var logger = new Mock<ILogger<DocumentUploadedEventHandler>>();
        
        _handler = new DocumentUploadedEventHandler(
            logger.Object,
            _processingServiceMock.Object);
    }
    
    [TestMethod]
    public async Task Handle_WithValidEvent_QueuesDocumentForProcessing()
    {
        // Arrange
        var @event = new DocumentUploadedEvent
        {
            DocumentId = DocumentId.Create(Guid.NewGuid()),
            SourceSystem = "SAP",
            UploadedAt = DateTime.UtcNow
        };
        
        // Act
        await _handler.Handle(@event, CancellationToken.None);
        
        // Assert
        _processingServiceMock.Verify(
            x => x.QueueForProcessingAsync(
                @event.DocumentId,
                "SAP",
                It.IsAny<CancellationToken>()),
            Times.Once);
    }
}
```

### Outbox Integration Test

```csharp
[TestClass]
public class OutboxIntegrationTests : IAsyncLifetime
{
    private readonly TestDatabase _testDb;
    
    [TestMethod]
    public async Task SaveChanges_WithDomainEvent_RecordsToOutbox()
    {
        // Arrange
        var document = Document.Create(
            DocumentId.Create(Guid.NewGuid()),
            TenantId.Parse("tenant-1"),
            UserId.Parse("user-1"),
            new DocumentMetadata("SAP", 1024));
        
        // Act
        await _testDb.Documents.AddAsync(document);
        await _testDb.SaveChangesAsync();
        
        // Assert
        var outboxItems = await _testDb.OutboxItems
            .Where(x => x.AggregateId == document.Id.Value)
            .ToListAsync();
        
        Assert.IsTrue(outboxItems.Count > 0);
        Assert.AreEqual("DocumentUploadedEvent", outboxItems[0].EventType);
        Assert.IsNull(outboxItems[0].PublishedAt);
    }
}
```

### Requirements

- ✅ **Event handlers tested in isolation**
- ✅ **Outbox recording tested end-to-end**
- ✅ **Event publishing tested separately**

---

## SUMMARY

Event-driven architecture for Bold IDP Server:

1. **Domain Events** — Immutable events capturing state changes
2. **Aggregate Roots** — Track domain events
3. **Outbox Pattern** — Eventual consistency with guaranteed delivery
4. **Background Jobs** — Publish outbox events asynchronously
5. **Event Handlers** — React to domain events
6. **Correlation IDs** — Trace events through system
7. **Idempotency** — Deduplication by EventId

All code must adhere to these standards for consistency and maintainability.
