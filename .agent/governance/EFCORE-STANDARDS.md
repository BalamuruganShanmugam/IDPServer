# EFCORE STANDARDS
## Entity Framework Core Data Access Patterns — Bold IDP Server

---

## CORE PRINCIPLES

### 1. Async-Only Access

**NEVER use synchronous data access:**

```csharp
// ❌ WRONG — Synchronous
var documents = context.Documents.ToList();  // FORBIDDEN

// ✅ CORRECT — Asynchronous
var documents = await context.Documents.ToListAsync();
```

**Why**: ASP.NET Core is async by design. Sync-over-async causes thread pool starvation.

### 2. No Lazy Loading

**NEVER enable lazy loading:**

```csharp
// ❌ WRONG — Lazy loading (implicit)
var document = await context.Documents.FirstOrDefaultAsync();
var classifications = document.Classifications;  // Triggers query!

// ✅ CORRECT — Explicit loading
var document = await context.Documents
    .Include(d => d.Classifications)
    .FirstOrDefaultAsync();
```

**Why**: Lazy loading causes N+1 queries and unpredictable performance.

### 3. Cancellation Tokens

**ALL async operations require CancellationToken:**

```csharp
// ❌ WRONG — No cancellation token
await context.SaveChangesAsync();

// ✅ CORRECT — With cancellation token
await context.SaveChangesAsync(cancellationToken);
```

**Why**: Enables graceful shutdown and request timeout handling.

### 4. Query Filtering

**All multi-tenant queries filtered at DbContext level:**

```csharp
// DbContext configuration
protected override void OnModelCreating(ModelBuilder modelBuilder)
{
    modelBuilder.Entity<Document>()
        .HasQueryFilter(d => d.TenantId == _currentTenantId);
}

// Query always filtered (implicit)
var documents = await context.Documents.ToListAsync();  // Auto-filtered
```

**Why**: Prevents accidental cross-tenant access.

---

## DBCONTEXT CONFIGURATION

### DbContext Class

```csharp
/// <summary>
/// Bold IDP database context with domain-driven configuration.
/// </summary>
public class IpdDbContext : DbContext
{
    private readonly string _currentTenantId;
    private readonly IMediator _mediator;
    
    public IpdDbContext(
        DbContextOptions<IpdDbContext> options,
        ITenantIdAccessor tenantAccessor,
        IMediator mediator)
        : base(options)
    {
        _currentTenantId = tenantAccessor.GetTenantId();
        _mediator = mediator;
    }
    
    // Aggregates
    public DbSet<Document> Documents { get; set; } = null!;
    public DbSet<DocumentClassification> Classifications { get; set; } = null!;
    public DbSet<ExtractionResult> ExtractionResults { get; set; } = null!;
    
    // Outbox (for event publishing)
    public DbSet<OutboxItem> OutboxItems { get; set; } = null!;
    
    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        // Disable lazy loading
        optionsBuilder.UseLazyLoadingProxies(false);
        
        // Enable query tracking (disable where appropriate)
        optionsBuilder.UseQueryTrackingBehavior(QueryTrackingBehavior.TrackAll);
    }
    
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        
        // Multi-tenant filtering
        modelBuilder.Entity<Document>()
            .HasQueryFilter(d => d.TenantId == _currentTenantId);
        
        modelBuilder.Entity<ExtractionResult>()
            .HasQueryFilter(e => e.TenantId == _currentTenantId);
        
        // Apply all configurations
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(IpdDbContext).Assembly);
    }
    
    public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        // Extract domain events before saving
        var events = ExtractDomainEvents();
        
        // Persist changes
        var result = await base.SaveChangesAsync(cancellationToken);
        
        // Record events in outbox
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
        foreach (var @event in events)
        {
            var outboxItem = new OutboxItem
            {
                AggregateId = @event.AggregateId,
                EventType = @event.GetType().FullName ?? string.Empty,
                EventData = JsonConvert.SerializeObject(@event),
                CreatedAt = @event.Timestamp
            };
            
            OutboxItems.Add(outboxItem);
        }
        
        await base.SaveChangesAsync(cancellationToken);
    }
}
```

### Requirements

- ✅ **DbContext accepts options via DI**
- ✅ **TenantId accessor via constructor injection**
- ✅ **Query filters configured for all multi-tenant entities**
- ✅ **Lazy loading explicitly disabled**
- ✅ **SaveChangesAsync override for domain events**
- ✅ **OutboxItems persisted with event data**

---

## ENTITY CONFIGURATION

### IEntityTypeConfiguration Pattern

```csharp
/// <summary>
/// Configuration for Document aggregate.
/// </summary>
public class DocumentConfiguration : IEntityTypeConfiguration<Document>
{
    public void Configure(EntityTypeBuilder<Document> builder)
    {
        // Primary key
        builder.HasKey(d => d.Id);
        builder.Property(d => d.Id)
            .HasConversion(
                x => x.Value,
                v => new DocumentId(v))
            .HasMaxLength(36);
        
        // Required properties
        builder.Property(d => d.TenantId)
            .HasConversion(
                x => x.Value,
                v => new TenantId(v))
            .IsRequired()
            .HasMaxLength(100);
        
        builder.Property(d => d.UserId)
            .HasConversion(
                x => x.Value,
                v => new UserId(v))
            .IsRequired()
            .HasMaxLength(100);
        
        // Value object configuration
        builder.OwnsOne(d => d.Metadata, mb =>
        {
            mb.Property(m => m.SourceSystem)
                .HasMaxLength(100)
                .IsRequired();
            
            mb.Property(m => m.SourceDocumentType)
                .HasMaxLength(100);
            
            mb.Property(m => m.ContentSize)
                .IsRequired();
            
            mb.Property(m => m.CreatedAt)
                .IsRequired();
        });
        
        // Navigation properties
        builder.HasMany(d => d.Classifications)
               .WithOne(c => c.Document)
               .HasForeignKey(c => c.DocumentId)
               .OnDelete(DeleteBehavior.Cascade);
        
        builder.HasMany(d => d.ExtractionResults)
               .WithOne(e => e.Document)
               .HasForeignKey(e => e.DocumentId)
               .OnDelete(DeleteBehavior.Cascade);
        
        // Indexes for query performance
        builder.HasIndex(d => d.TenantId)
               .HasName("IX_Document_TenantId");
        
        builder.HasIndex(d => new { d.TenantId, d.Status })
               .HasName("IX_Document_TenantId_Status");
        
        builder.HasIndex(d => new { d.TenantId, d.CreatedAt })
               .HasName("IX_Document_TenantId_CreatedAt")
               .IsDescending(false, true);
        
        // Table configuration
        builder.ToTable("Documents", "dbo");
        builder.HasComment("Document aggregate root");
    }
}
```

### Value Object Configuration

```csharp
public class DocumentMetadataConfiguration : IEntityTypeConfiguration<DocumentMetadata>
{
    public void Configure(EntityTypeBuilder<DocumentMetadata> builder)
    {
        builder.OwnsOne(d => d.Metadata, mb =>
        {
            mb.Property(m => m.SourceSystem)
                .HasColumnName("SourceSystem")
                .IsRequired();
            
            mb.Property(m => m.SourceDocumentType)
                .HasColumnName("SourceDocumentType");
            
            mb.Property(m => m.ContentSize)
                .HasColumnName("ContentSize");
            
            mb.Property(m => m.CreatedAt)
                .HasColumnName("MetadataCreatedAt");
        });
    }
}
```

### Requirements

- ✅ **Use IEntityTypeConfiguration pattern**
- ✅ **All properties configured explicitly**
- ✅ **Value objects configured as owned types**
- ✅ **Foreign keys with OnDelete behavior specified**
- ✅ **Indexes for common query patterns**
- ✅ **Column names explicit**
- ✅ **Comments for complex configurations**

---

## QUERY PATTERNS

### Basic Query

```csharp
// Single item by ID
var document = await context.Documents
    .Include(d => d.Classifications)
    .FirstOrDefaultAsync(d => d.Id == documentId, cancellationToken);

// Check exists
var exists = await context.Documents
    .AnyAsync(d => d.Id == documentId, cancellationToken);
```

### Filtering

```csharp
// Multiple filters
var documents = await context.Documents
    .Where(d => d.Status == DocumentStatus.Uploaded)
    .Where(d => d.CreatedAt >= DateTime.UtcNow.AddDays(-30))
    .ToListAsync(cancellationToken);

// Complex predicate
var query = context.Documents.AsQueryable();

if (!string.IsNullOrEmpty(sourceSystem))
    query = query.Where(d => d.Metadata.SourceSystem == sourceSystem);

if (status.HasValue)
    query = query.Where(d => d.Status == status);

var results = await query.ToListAsync(cancellationToken);
```

### Pagination

```csharp
var page = 1;
var pageSize = 20;

var total = await context.Documents.CountAsync(cancellationToken);

var items = await context.Documents
    .OrderByDescending(d => d.CreatedAt)
    .Skip((page - 1) * pageSize)
    .Take(pageSize)
    .ToListAsync(cancellationToken);

var result = new PaginatedList<Document>(items, total, page, pageSize);
```

### Projection

```csharp
// Project to DTO (runs at database level)
var documentDtos = await context.Documents
    .Select(d => new DocumentDto
    {
        DocumentId = d.Id.Value,
        SourceSystem = d.Metadata.SourceSystem,
        Status = d.Status.ToString(),
        UploadedAt = d.CreatedAt
    })
    .ToListAsync(cancellationToken);
```

### Aggregations

```csharp
// Count by status
var statusCounts = await context.Documents
    .GroupBy(d => d.Status)
    .Select(g => new { Status = g.Key, Count = g.Count() })
    .ToListAsync(cancellationToken);

// Summary statistics
var stats = await context.Documents
    .GroupBy(d => d.TenantId)
    .Select(g => new {
        TenantId = g.Key.Value,
        DocumentCount = g.Count(),
        AverageSize = g.Average(d => d.Metadata.ContentSize),
        LatestUpload = g.Max(d => d.CreatedAt)
    })
    .ToListAsync(cancellationToken);
```

### Requirements

- ✅ **All queries are async**
- ✅ **Cancellation tokens passed**
- ✅ **Include() for navigation properties**
- ✅ **Select() for projections**
- ✅ **No .ToList() then .Where() (deferred execution)**
- ✅ **No N+1 queries**

---

## PERSISTENCE PATTERNS

### Add Aggregate

```csharp
public async Task AddAsync(Document document, CancellationToken cancellationToken)
{
    // Add to context
    await context.Documents.AddAsync(document, cancellationToken);
    
    // SaveChangesAsync called by handler
    // (not here, to support batching)
}
```

### Update Aggregate

```csharp
public async Task UpdateAsync(Document document, CancellationToken cancellationToken)
{
    // Load current version
    var existing = await context.Documents
        .FirstOrDefaultAsync(d => d.Id == document.Id, cancellationToken);
    
    if (existing is null)
        throw new InvalidOperationException("Document not found");
    
    // Update changed properties
    context.Entry(existing).CurrentValues.SetValues(document);
    
    // SaveChangesAsync called by handler
}
```

### Delete Aggregate

```csharp
public async Task DeleteAsync(DocumentId id, CancellationToken cancellationToken)
{
    var document = await context.Documents
        .FirstOrDefaultAsync(d => d.Id == id, cancellationToken);
    
    if (document is not null)
        context.Documents.Remove(document);
    
    // SaveChangesAsync called by handler
}
```

### Requirements

- ✅ **Repository methods don't call SaveChangesAsync**
- ✅ **Handler orchestrates SaveChangesAsync**
- ✅ **Changes tracked by ChangeTracker**
- ✅ **No partial updates (load full aggregate)**

---

## CHANGE TRACKING

### Tracking Options

```csharp
// Tracked (default) - for write operations
var document = await context.Documents
    .FirstOrDefaultAsync(d => d.Id == id, cancellationToken);
// Changes tracked automatically

// No tracking - for read-only queries
var documents = await context.Documents
    .AsNoTracking()
    .ToListAsync(cancellationToken);
// No ChangeTracker overhead

// No tracking, but convert back to tracked
var dto = await context.Documents
    .AsNoTracking()
    .Select(d => new DocumentDto { /* ... */ })
    .ToListAsync(cancellationToken);

// Convert tracked back to no-tracking
context.ChangeTracker.Clear();
```

### Requirements

- ✅ **Tracked queries for write operations**
- ✅ **AsNoTracking() for read-only queries (performance)**
- ✅ **Clear ChangeTracker when switching contexts**

---

## MIGRATIONS

### Creating Migrations

```powershell
# Generate migration
dotnet ef migrations add AddDocumentTable --project src/BoldIdp.Infrastructure

# Apply migrations
dotnet ef database update --project src/BoldIdp.Infrastructure

# Remove last migration
dotnet ef migrations remove
```

### Migration Pattern

```csharp
public partial class AddDocumentTable : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "Documents",
            schema: "dbo",
            columns: table => new
            {
                Id = table.Column<string>(type: "nvarchar(36)", nullable: false),
                TenantId = table.Column<string>(type: "nvarchar(100)", nullable: false),
                UserId = table.Column<string>(type: "nvarchar(100)", nullable: false),
                Status = table.Column<string>(type: "nvarchar(50)", nullable: false),
                SourceSystem = table.Column<string>(type: "nvarchar(100)", nullable: false),
                ContentSize = table.Column<long>(nullable: false),
                CreatedAt = table.Column<DateTime>(nullable: false),
                UpdatedAt = table.Column<DateTime>(nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Documents", x => x.Id);
            });
        
        migrationBuilder.CreateIndex(
            name: "IX_Document_TenantId",
            table: "Documents",
            column: "TenantId");
    }
    
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "Documents",
            schema: "dbo");
    }
}
```

### Requirements

- ✅ **Migrations tracked in version control**
- ✅ **Migrations idempotent**
- ✅ **Descriptive migration names**
- ✅ **Schema specified explicitly**
- ✅ **Down() method implemented**

---

## PERFORMANCE OPTIMIZATION

### Indexing Strategy

```csharp
// Frequently filtered columns
builder.HasIndex(d => d.TenantId);
builder.HasIndex(d => d.Status);

// Composite indexes for common queries
builder.HasIndex(d => new { d.TenantId, d.Status });
builder.HasIndex(d => new { d.TenantId, d.CreatedAt })
       .IsDescending(false, true);  // DESC on CreatedAt
```

### Query Optimization

```csharp
// ❌ WRONG — Fetches all, filters in memory
var recent = context.Documents
    .ToList()
    .Where(d => d.CreatedAt > DateTime.UtcNow.AddDays(-7))
    .ToList();

// ✅ CORRECT — Filters at database
var recent = await context.Documents
    .Where(d => d.CreatedAt > DateTime.UtcNow.AddDays(-7))
    .ToListAsync(cancellationToken);
```

### Connection Pooling

```csharp
// In Program.cs
builder.Services.AddDbContext<IpdDbContext>(options =>
{
    options.UseSqlServer(
        connectionString,
        sqlOptions =>
        {
            sqlOptions.EnableRetryOnFailure(
                maxRetryCount: 3,
                maxRetryDelaySeconds: 30,
                errorNumbersToAdd: null);
        });
});
```

---

## TESTING PATTERNS

### Integration Test with Real Database

```csharp
[TestClass]
public class DocumentRepositoryIntegrationTests : IAsyncLifetime
{
    private readonly TestDatabase _testDb;
    
    public async Task InitializeAsync()
    {
        _testDb = new TestDatabase();
        await _testDb.InitializeAsync();
    }
    
    [TestMethod]
    public async Task AddAsync_CreatesDocument()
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
        var loaded = await _testDb.Documents
            .FirstOrDefaultAsync(d => d.Id == document.Id);
        Assert.IsNotNull(loaded);
        Assert.AreEqual("SAP", loaded.Metadata.SourceSystem);
    }
}
```

### Requirements

- ✅ **Test database per test class**
- ✅ **Real EF Core context (not mocked)**
- ✅ **Async test patterns**
- ✅ **Setup/Cleanup (IAsyncLifetime)**

---

## SUMMARY

EF Core standards for Bold IDP Server:

1. **Async-Only** — All data access async, no sync-over-async
2. **No Lazy Loading** — Explicit .Include() required
3. **Cancellation Tokens** — All async methods accept CT
4. **Query Filtering** — Multi-tenant filtering at DbContext level
5. **Repositories** — Only accessed from handlers
6. **Configuration** — IEntityTypeConfiguration pattern
7. **Migrations** — Version controlled, idempotent
8. **Performance** — Indexes for query patterns, projections for DTOs
9. **Testing** — Real database integration tests

All code must adhere to these standards for consistency and maintainability.
