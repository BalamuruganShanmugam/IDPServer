using BoldIdp.Domain;
using BoldIdp.Application.Identity;
using BoldIdp.Domain.Exports;
using BoldIdp.Domain.Identity;
using BoldIdp.Domain.Integrations;
using BoldIdp.Domain.Processing;
using BoldIdp.Domain.Reviews;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Microsoft.EntityFrameworkCore.Design;

namespace BoldIdp.Infrastructure.Persistence;

/// <summary>Database engines Bold IDP can use for its own data.</summary>
public enum DatabaseProvider
{
    InMemory = 0,
    PostgreSql = 1,
    SqlServer = 2
}

public static class DatabaseProviderResolver
{
    /// <summary>Maps accepted spellings to a provider; unknown values stop the application with a clear message.</summary>
    public static DatabaseProvider Resolve(DatabaseOptions options)
    {
        var value = (options.Provider ?? string.Empty).Replace("-", string.Empty).Replace("_", string.Empty).Replace(" ", string.Empty).Trim().ToLowerInvariant();
        return value switch
        {
            "" => options.UsePostgreSql ? DatabaseProvider.PostgreSql : DatabaseProvider.InMemory,
            "inmemory" or "memory" or "none" => DatabaseProvider.InMemory,
            "postgresql" or "postgres" or "npgsql" or "pgsql" => DatabaseProvider.PostgreSql,
            "sqlserver" or "mssql" or "azuresql" => DatabaseProvider.SqlServer,
            _ => throw new InvalidOperationException(
                $"Database:Provider '{options.Provider}' is not supported. Use InMemory, PostgreSql or SqlServer.")
        };
    }
}

/// <summary>
/// One persisted aggregate (a document, review, schema package, integration source…). Bold IDP owns this schema;
/// <see cref="Payload"/> holds the aggregate as JSON, so new domain fields never need a database migration.
/// </summary>
public sealed class PersistedEntity
{
    /// <summary>Aggregate kind, for example <c>document-context</c> or <c>review</c>.</summary>
    public string Kind { get; set; } = string.Empty;

    /// <summary>Aggregate identifier within its kind.</summary>
    public string Id { get; set; } = string.Empty;

    public Guid? TenantId { get; set; }

    public DateTimeOffset UpdatedAtUtc { get; set; }

    public string Payload { get; set; } = string.Empty;

    /// <summary>SHA-256 of <see cref="Payload"/>; unchanged aggregates are never rewritten.</summary>
    public string PayloadHash { get; set; } = string.Empty;
}

/// <summary>
/// The version of the stored JSON format written by this build. Every payload row carries it (<c>payload_version</c>), so a later
/// release that changes a stored shape in a way old rows cannot be read can upgrade rows by version instead of guessing.
/// Raise it only together with an upgrade step for rows of the older version.
/// </summary>
public static class PayloadFormat
{
    public const int Current = 1;
}

internal sealed class UtcDateTimeOffsetConverter() : ValueConverter<DateTimeOffset, DateTimeOffset>(v => v.ToUniversalTime(), v => v);

internal sealed class UtcNullableDateTimeOffsetConverter() : ValueConverter<DateTimeOffset?, DateTimeOffset?>(v => v == null ? v : v.Value.ToUniversalTime(), v => v);

internal sealed class UtcDateTimeConverter() : ValueConverter<DateTime, DateTime>(
    v => v.Kind == DateTimeKind.Utc ? v : v.Kind == DateTimeKind.Local ? v.ToUniversalTime() : DateTime.SpecifyKind(v, DateTimeKind.Utc),
    v => DateTime.SpecifyKind(v, DateTimeKind.Utc));

internal sealed class UtcNullableDateTimeConverter() : ValueConverter<DateTime?, DateTime?>(
    v => v == null ? v : v.Value.Kind == DateTimeKind.Utc ? v : v.Value.Kind == DateTimeKind.Local ? v.Value.ToUniversalTime() : DateTime.SpecifyKind(v.Value, DateTimeKind.Utc),
    v => v == null ? v : DateTime.SpecifyKind(v.Value, DateTimeKind.Utc));

/// <summary>
/// Review events waiting for a consumer (the outbox). A consumer claims a row with a lease; if it crashes the lease runs out and
/// another instance picks the event up again, so an event is never lost and never stuck on one instance.
/// </summary>
public sealed class ReviewEventOutboxRow
{
    public long Sequence { get; set; }
    public Guid Id { get; set; }
    public Guid ReviewId { get; set; }
    public Guid TenantId { get; set; }
    public string EventType { get; set; } = string.Empty;
    /// <summary>Format version of <c>payload</c> (see <see cref="PayloadFormat"/>).</summary>
    public int PayloadVersion { get; set; } = PayloadFormat.Current;
    public string Payload { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; }
    /// <summary>Null while waiting; otherwise the time the consumer's claim runs out.</summary>
    public DateTime? ClaimedUntilUtc { get; set; }
    public Guid? ClaimedBy { get; set; }
    public DateTime? ProcessedAtUtc { get; set; }
}

/// <summary>An event that was audited but could not be published; the retry worker republishes it. Every field is a column; only the event itself is JSON.</summary>
public sealed class FailedReviewEventRow
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid ReviewId { get; set; }
    public string EventType { get; set; } = string.Empty;
    public string EventJson { get; set; } = string.Empty;
    public string CorrelationId { get; set; } = string.Empty;
    public string Error { get; set; } = string.Empty;
    public string ErrorType { get; set; } = string.Empty;
    public bool Transient { get; set; }
    public int Attempts { get; set; }
    public int State { get; set; }
    public DateTime FailedAtUtc { get; set; }
}

/// <summary>An event that exhausted its retries or failed permanently. Every field is a column; only the event itself is JSON.</summary>
public sealed class ReviewDeadLetterRow
{
    public long Sequence { get; set; }
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid ReviewId { get; set; }
    public string EventType { get; set; } = string.Empty;
    public string EventJson { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;
    public string ErrorType { get; set; } = string.Empty;
    public string LastError { get; set; } = string.Empty;
    public int Attempts { get; set; }
    public DateTime DeadLetteredAtUtc { get; set; }
}

/// <summary>A message that was already imported (its dedupe key), so a restart or another instance never imports it twice.</summary>
public sealed class EmailIntakeHandledRow
{
    public Guid SourceId { get; set; }
    public string DedupeKey { get; set; } = string.Empty;
    public DateTime HandledAtUtc { get; set; }
}

/// <summary>Coordination row for an email source: a run lease (one run at a time across instances) and a "run now" request flag.</summary>
public sealed class EmailIntakeStateRow
{
    public Guid SourceId { get; set; }
    public Guid? RunHolder { get; set; }
    public DateTime? RunUntilUtc { get; set; }
    public bool RunRequested { get; set; }
}

/// <summary>
/// Cross-instance execution lock for one export job. A holder that crashes stops renewing, so the lock expires and another
/// instance can take over instead of the job being stuck forever.
/// </summary>
public sealed class ExportExecutionLockRow
{
    public Guid ExportJobId { get; set; }
    public Guid HolderId { get; set; }
    public DateTime ExpiresAtUtc { get; set; }
}

/// <summary>S-009E: one REST API source. Payload is the JSON of ApiSourceSnapshot; TenantId, PublicId and Name are copied out for lookups.</summary>
public sealed class ApiSourceRow
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string PublicId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Payload { get; set; } = string.Empty;
    public DateTime UpdatedAtUtc { get; set; }
}

/// <summary>S-009E: one inbound request (Activity tab, counters, status lookups, monthly page total). Kept 90 days.</summary>
public sealed class ApiRequestRow
{
    public long Sequence { get; set; }
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid SourceId { get; set; }
    public DateTime OccurredAtUtc { get; set; }
    public string ResultCode { get; set; } = string.Empty;
    public int HttpStatus { get; set; }
    public string? FileName { get; set; }
    public string? ExternalReference { get; set; }
    public Guid? DocumentId { get; set; }
    public int Pages { get; set; }
    public string CallerIp { get; set; } = string.Empty;
}

/// <summary>S-009E: Idempotency-Key memory, 7 days.</summary>
public sealed class ApiIdempotencyRow
{
    public Guid SourceId { get; set; }
    public string IdempotencyKey { get; set; } = string.Empty;
    public string FileSha256 { get; set; } = string.Empty;
    public Guid DocumentId { get; set; }
    public string ResponseJson { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; }
}

/// <summary>Small named values the application keeps between restarts (for example the last schema maintenance time).</summary>
public sealed class SystemStateRow
{
    public string Key { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
    public DateTime UpdatedAtUtc { get; set; }
}

/// <summary>A schema package (system or customer) with its archive state.</summary>
public sealed class SchemaPackageRow
{
    public string PackageId { get; set; } = string.Empty;
    public string SchemaName { get; set; } = string.Empty;
    public bool IsArchived { get; set; }
    /// <summary>Lower-cased schema name while the package is active, null once archived. Unique, so two active packages never share a name.</summary>
    public string? ActiveName { get; set; }
    /// <summary>Format version of <c>payload</c> (see <see cref="PayloadFormat"/>).</summary>
    public int PayloadVersion { get; set; } = PayloadFormat.Current;
    public string Payload { get; set; } = string.Empty;
    public string PayloadHash { get; set; } = string.Empty;
}

/// <summary>Append-only review audit entry: every field is a column; only the free-form metadata (name/value pairs) is JSON.</summary>
public sealed class ReviewAuditRow
{
    public long Sequence { get; set; }
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid ReviewId { get; set; }
    public string EventType { get; set; } = string.Empty;
    public Guid? UserId { get; set; }
    public Guid? FieldId { get; set; }
    public DateTime OccurredAt { get; set; }
    public string? Signature { get; set; }
    public string? SignatureKeyId { get; set; }
    /// <summary>The metadata dictionary as a JSON object of text values.</summary>
    public string MetadataJson { get; set; } = "{}";
}

/// <summary>One admin audit event (<see cref="AdminAuditEvent"/>) plus the database sequence that orders events written in the same instant.</summary>
public sealed class AdminAuditEventRow
{
    public long Sequence { get; set; }
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public DateTimeOffset OccurredOn { get; set; }
    public string Category { get; set; } = string.Empty;
    public string Action { get; set; } = string.Empty;
    public Guid? ActorUserId { get; set; }
    public string ActorName { get; set; } = string.Empty;
    public string TargetType { get; set; } = string.Empty;
    public string? TargetId { get; set; }
    public string TargetName { get; set; } = string.Empty;
    public string? Details { get; set; }
}

/// <summary>
/// The Bold IDP model (code first). The schema is created and upgraded by EF Core migrations; each database engine has
/// its own derived context so that each keeps its own migration set:
/// <see cref="PostgreSqlBoldIdpDbContext"/> (Persistence/Migrations/PostgreSql) and
/// <see cref="SqlServerBoldIdpDbContext"/> (Persistence/Migrations/SqlServer).
/// </summary>
public abstract class BoldIdpDbContext : DbContext
{
    public const string EntitiesTable = "bold_entities";

    protected BoldIdpDbContext(DbContextOptions options)
        : base(options)
    {
    }

    public DbSet<PersistedEntity> Entities => Set<PersistedEntity>();

    public DbSet<DocumentContext> Documents => Set<DocumentContext>();

    public DbSet<BoldIdp.Domain.Documents.Document> DocumentRecords => Set<BoldIdp.Domain.Documents.Document>();

    public DbSet<Review> Reviews => Set<Review>();

    public DbSet<DocumentProcessingJob> ProcessingJobs => Set<DocumentProcessingJob>();

    public DbSet<SystemStateRow> SystemState => Set<SystemStateRow>();

    public DbSet<SchemaPackageRow> SchemaPackages => Set<SchemaPackageRow>();

    public DbSet<ReviewAuditRow> ReviewAudits => Set<ReviewAuditRow>();

    public DbSet<DocumentExtraction> DocumentExtractions => Set<DocumentExtraction>();

    public DbSet<IntegrationSource> IntegrationSources => Set<IntegrationSource>();

    public DbSet<IntegrationDestination> IntegrationDestinations => Set<IntegrationDestination>();

    public DbSet<EnvironmentVariable> EnvironmentVariables => Set<EnvironmentVariable>();

    public DbSet<ExportJob> ExportJobs => Set<ExportJob>();

    public DbSet<DeliveryRecord> DeliveryRecords => Set<DeliveryRecord>();

    public DbSet<DeliveryAttempt> DeliveryAttempts => Set<DeliveryAttempt>();

    public DbSet<ExportEvent> ExportEvents => Set<ExportEvent>();

    public DbSet<ExportExecutionLockRow> ExportExecutionLocks => Set<ExportExecutionLockRow>();

    public DbSet<ReviewEventOutboxRow> ReviewEventOutbox => Set<ReviewEventOutboxRow>();

    public DbSet<FailedReviewEventRow> FailedReviewEvents => Set<FailedReviewEventRow>();

    public DbSet<ReviewDeadLetterRow> ReviewDeadLetters => Set<ReviewDeadLetterRow>();

    public DbSet<IntegrationSyncJob> EmailIntakeRuns => Set<IntegrationSyncJob>();

    public DbSet<EmailIntakeHandledRow> EmailIntakeHandled => Set<EmailIntakeHandledRow>();

    public DbSet<EmailIntakeStateRow> EmailIntakeStates => Set<EmailIntakeStateRow>();
    public DbSet<ApiSourceRow> ApiSources => Set<ApiSourceRow>();

    public DbSet<ApiRequestRow> ApiRequests => Set<ApiRequestRow>();

    public DbSet<ApiIdempotencyRow> ApiIdempotency => Set<ApiIdempotencyRow>();

    public DbSet<TenantUser> Users => Set<TenantUser>();

    public DbSet<AuthSession> AuthSessions => Set<AuthSession>();

    public DbSet<AdminAuditEventRow> AdminAuditEvents => Set<AdminAuditEventRow>();

    /// <summary>
    /// Domain objects whose every property is a plain value are stored with one real column per property and no JSON: EF Core maps the
    /// domain class itself. A property that only the class changes (private setter) is still a column.
    /// </summary>
    private static void ConfigureFlatTables(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<DocumentProcessingJob>(e =>
        {
            e.ToTable("bold_processing_jobs");
            e.HasKey(x => x.JobId).HasName("pk_bold_processing_jobs");
            e.Property(x => x.JobId).HasColumnName("id").ValueGeneratedNever();
            e.Property(x => x.DocumentId).HasColumnName("document_id");
            e.Property(x => x.Status).HasColumnName("status").HasMaxLength(64).IsRequired();
            e.Property(x => x.CurrentStage).HasColumnName("current_stage").HasMaxLength(64).IsRequired();
            e.Property(x => x.Progress).HasColumnName("progress");
            e.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc");
            e.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc");
            // Queue lease: shadow columns, never part of the domain object.
            e.Property<DateTime?>("ClaimedUntilUtc").HasColumnName("claimed_until_utc");
            e.Property<Guid?>("ClaimedBy").HasColumnName("claimed_by");
            e.HasIndex(x => x.Status).HasDatabaseName("ix_bold_processing_jobs_status");
            e.HasIndex("Status", "ClaimedUntilUtc", "CreatedAtUtc").HasDatabaseName("ix_bold_processing_jobs_claim");
        });

        modelBuilder.Entity<BoldIdp.Domain.Documents.Document>(e =>
        {
            e.ToTable("bold_document_records");
            e.HasKey(x => x.Id).HasName("pk_bold_document_records");
            e.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(x => x.FileName).HasColumnName("file_name").HasMaxLength(500).IsRequired();
            e.Property(x => x.StoragePath).HasColumnName("storage_path").HasMaxLength(1000).IsRequired();
            e.Property(x => x.ContentType).HasColumnName("content_type").HasMaxLength(200).IsRequired();
            e.Property(x => x.FileSize).HasColumnName("file_size");
            e.Property(x => x.Status).HasColumnName("status").HasMaxLength(64).IsRequired();
            e.Property(x => x.CurrentStage).HasColumnName("current_stage").HasMaxLength(64).IsRequired();
            e.Property(x => x.Progress).HasColumnName("progress");
            e.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc");
            e.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc");
            e.HasIndex(x => x.CreatedAtUtc).HasDatabaseName("ix_bold_document_records_created");
        });

        modelBuilder.Entity<IntegrationSource>(e =>
        {
            e.ToTable("bold_integration_sources");
            e.HasKey(x => x.Id).HasName("pk_bold_integration_sources");
            e.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.Name).HasColumnName("name").HasMaxLength(200).IsRequired();
            e.Property(x => x.SourceType).HasColumnName("source_type");
            e.Property(x => x.Status).HasColumnName("status");
            e.Property(x => x.AuthMethod).HasColumnName("auth_method");
            e.Property(x => x.CredentialRef).HasColumnName("credential_ref");
            e.Property(x => x.CredentialPath).HasColumnName("credential_path").HasMaxLength(1000).IsRequired();
            e.Property(x => x.ConfigurationJson).HasColumnName("configuration_json").IsRequired();
            e.Property(x => x.LastTestResult).HasColumnName("last_test_result");
            e.Property(x => x.LastTestedAtUtc).HasColumnName("last_tested_at_utc");
            e.Property(x => x.LastSyncAtUtc).HasColumnName("last_sync_at_utc");
            e.Property(x => x.TotalDocumentsIngested).HasColumnName("total_documents_ingested");
            e.Property(x => x.Notes).HasColumnName("notes").IsRequired();
            e.Property(x => x.IsEnabled).HasColumnName("is_enabled");
            e.Property(x => x.CreatedBy).HasColumnName("created_by").HasMaxLength(200).IsRequired();
            e.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc");
            e.Property(x => x.UpdatedBy).HasColumnName("updated_by").HasMaxLength(200).IsRequired();
            e.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc");
            e.Property(x => x.Version).HasColumnName("version").IsConcurrencyToken();
            e.Ignore(x => x.SyncJobs);
            e.HasIndex(x => new { x.TenantId, x.CreatedAtUtc }).HasDatabaseName("ix_bold_integration_sources_tenant");
        });

        modelBuilder.Entity<IntegrationDestination>(e =>
        {
            e.ToTable("bold_integration_destinations");
            e.HasKey(x => x.Id).HasName("pk_bold_integration_destinations");
            e.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.Name).HasColumnName("name").HasMaxLength(200).IsRequired();
            e.Property(x => x.DestinationType).HasColumnName("destination_type");
            e.Property(x => x.Status).HasColumnName("status");
            e.Property(x => x.AuthMethod).HasColumnName("auth_method");
            e.Property(x => x.CredentialRef).HasColumnName("credential_ref");
            e.Property(x => x.CredentialPath).HasColumnName("credential_path").HasMaxLength(1000).IsRequired();
            e.Property(x => x.ConfigurationJson).HasColumnName("configuration_json").IsRequired();
            e.Property(x => x.DeliveryMode).HasColumnName("delivery_mode");
            e.Property(x => x.LastTestResult).HasColumnName("last_test_result");
            e.Property(x => x.LastTestedAtUtc).HasColumnName("last_tested_at_utc");
            e.Property(x => x.LastDeliveryAtUtc).HasColumnName("last_delivery_at_utc");
            e.Property(x => x.TotalDocumentsDelivered).HasColumnName("total_documents_delivered");
            e.Property(x => x.TotalDeliveryFailures).HasColumnName("total_delivery_failures");
            e.Property(x => x.Notes).HasColumnName("notes").IsRequired();
            e.Property(x => x.IsEnabled).HasColumnName("is_enabled");
            e.Property(x => x.CreatedBy).HasColumnName("created_by").HasMaxLength(200).IsRequired();
            e.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc");
            e.Property(x => x.UpdatedBy).HasColumnName("updated_by").HasMaxLength(200).IsRequired();
            e.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc");
            e.Property(x => x.Version).HasColumnName("version").IsConcurrencyToken();
            e.Ignore(x => x.DeliveryJobs);
            e.HasIndex(x => new { x.TenantId, x.CreatedAtUtc }).HasDatabaseName("ix_bold_integration_destinations_tenant");
        });

        modelBuilder.Entity<EnvironmentVariable>(e =>
        {
            e.ToTable("bold_environment_variables");
            e.HasKey(x => x.Id).HasName("pk_bold_environment_variables");
            e.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.Name).HasColumnName("name").HasMaxLength(128).IsRequired();
            e.Property(x => x.EncryptedValue).HasColumnName("encrypted_value").IsRequired();
            e.Property(x => x.Description).HasColumnName("description").HasMaxLength(500).IsRequired();
            e.Property(x => x.CreatedBy).HasColumnName("created_by").HasMaxLength(200).IsRequired();
            e.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc");
            e.Property(x => x.UpdatedBy).HasColumnName("updated_by").HasMaxLength(200).IsRequired();
            e.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc");
            e.HasIndex(x => new { x.TenantId, x.Name }).IsUnique().HasDatabaseName("ix_bold_environment_variables_tenant_name");
        });

        modelBuilder.Entity<IntegrationSyncJob>(e =>
        {
            e.ToTable("bold_email_intake_runs");
            e.HasKey(x => x.Id).HasName("pk_bold_email_intake_runs");
            e.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.IntegrationSourceId).HasColumnName("source_id");
            e.Property(x => x.SyncTrigger).HasColumnName("sync_trigger").HasMaxLength(64).IsRequired();
            e.Property(x => x.Status).HasColumnName("status").HasMaxLength(64).IsRequired();
            e.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc");
            e.Property(x => x.StartedAtUtc).HasColumnName("started_at_utc");
            e.Property(x => x.CompletedAtUtc).HasColumnName("completed_at_utc");
            e.Property(x => x.DocumentsProcessed).HasColumnName("documents_processed");
            e.Property(x => x.DocumentsSucceeded).HasColumnName("documents_succeeded");
            e.Property(x => x.DocumentsFailed).HasColumnName("documents_failed");
            e.Property(x => x.DocumentsSkipped).HasColumnName("documents_skipped");
            e.Property(x => x.ErrorMessage).HasColumnName("error_message");
            e.Property(x => x.ErrorStackTrace).HasColumnName("error_stack_trace");
            e.Property(x => x.MetadataJson).HasColumnName("metadata_json").IsRequired();
            e.Property(x => x.ItemResultsJson).HasColumnName("item_results_json");
            e.Property(x => x.Version).HasColumnName("version");
            e.Ignore(x => x.IntegrationSource);
            e.Property<long>("Sequence").HasColumnName("sequence").ValueGeneratedOnAdd();
            e.HasIndex("Sequence").IsUnique().HasDatabaseName("ux_bold_email_intake_runs_sequence");
            e.HasIndex(x => x.IntegrationSourceId).HasDatabaseName("ix_bold_email_intake_runs_source");
        });

        modelBuilder.Entity<ExportJob>(e =>
        {
            e.ToTable("bold_export_jobs");
            e.HasKey(x => x.Id).HasName("pk_bold_export_jobs");
            e.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(x => x.DocumentId).HasColumnName("document_id");
            e.Property(x => x.SchemaId).HasColumnName("schema_id").HasMaxLength(300).IsRequired();
            e.Property(x => x.ExportMappingId).HasColumnName("export_mapping_id").HasMaxLength(300).IsRequired();
            e.Property(x => x.ExportMappingVersion).HasColumnName("export_mapping_version").HasMaxLength(64).IsRequired();
            e.Property(x => x.DestinationId).HasColumnName("destination_id").HasMaxLength(300).IsRequired();
            e.Property(x => x.CorrelationId).HasColumnName("correlation_id").HasMaxLength(200).IsRequired();
            e.Property(x => x.Status).HasColumnName("status");
            e.Property(x => x.Attempts).HasColumnName("attempts");
            e.Property(x => x.PayloadSnapshot).HasColumnName("payload_snapshot").IsRequired();
            e.Property(x => x.PayloadHash).HasColumnName("payload_hash").HasMaxLength(128).IsRequired();
            e.Property(x => x.MappingSnapshot).HasColumnName("mapping_snapshot");
            e.Property(x => x.FailureReason).HasColumnName("failure_reason");
            e.Property(x => x.CreatedBy).HasColumnName("created_by").HasMaxLength(200).IsRequired();
            e.Property(x => x.CreatedOn).HasColumnName("created_on");
            e.Property(x => x.UpdatedOn).HasColumnName("updated_on");
            e.Property(x => x.LastAttemptOn).HasColumnName("last_attempt_on");
            e.Property(x => x.ManualRetryPending).HasColumnName("manual_retry_pending");
            e.HasIndex(x => new { x.Status, x.CreatedOn }).HasDatabaseName("ix_bold_export_jobs_status_created");
            e.HasIndex(x => x.DocumentId).HasDatabaseName("ix_bold_export_jobs_document");
            // One export per document and destination. A failure that belongs to no destination is always recorded.
            e.HasIndex(x => new { x.DocumentId, x.DestinationId }).IsUnique().HasFilter("destination_id <> ''").HasDatabaseName("ux_bold_export_jobs_document_destination");
        });

        modelBuilder.Entity<DeliveryRecord>(e =>
        {
            e.ToTable("bold_delivery_records");
            e.HasKey(x => x.Id).HasName("pk_bold_delivery_records");
            e.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(x => x.ExportJobId).HasColumnName("export_job_id");
            e.Property(x => x.DestinationId).HasColumnName("destination_id").HasMaxLength(300).IsRequired();
            e.Property(x => x.Attempt).HasColumnName("attempt");
            e.Property(x => x.CorrelationId).HasColumnName("correlation_id").HasMaxLength(200).IsRequired();
            e.Property(x => x.Status).HasColumnName("status");
            e.Property(x => x.StartedAt).HasColumnName("started_at");
            e.Property(x => x.CompletedAt).HasColumnName("completed_at");
            e.Property(x => x.Duration).HasColumnName("duration_ticks").HasConversion<long>(v => v.Ticks, v => TimeSpan.FromTicks(v));
            e.Property(x => x.FailureCode).HasColumnName("failure_code").HasMaxLength(200);
            e.Property(x => x.ErrorMessage).HasColumnName("error_message");
            e.Property(x => x.IsFinalFailure).HasColumnName("is_final_failure");
            e.HasIndex(x => new { x.ExportJobId, x.Attempt }).HasDatabaseName("ix_bold_delivery_records_job");
        });

        modelBuilder.Entity<DeliveryAttempt>(e =>
        {
            e.ToTable("bold_delivery_attempts");
            e.HasKey(x => x.Id).HasName("pk_bold_delivery_attempts");
            e.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(x => x.ExportJobId).HasColumnName("export_job_id");
            e.Property(x => x.DeliveryRecordId).HasColumnName("delivery_record_id");
            e.Property(x => x.AttemptNumber).HasColumnName("attempt_number");
            e.Property(x => x.CorrelationId).HasColumnName("correlation_id").HasMaxLength(200).IsRequired();
            e.Property(x => x.StartedAt).HasColumnName("started_at");
            e.Property(x => x.CompletedAt).HasColumnName("completed_at");
            e.Property(x => x.Duration).HasColumnName("duration_ticks").HasConversion<long>(v => v.Ticks, v => TimeSpan.FromTicks(v));
            e.Property(x => x.RequestPayload).HasColumnName("request_payload").IsRequired();
            e.Property(x => x.ResponsePayload).HasColumnName("response_payload").IsRequired();
            e.Property(x => x.ResponseCode).HasColumnName("response_code").HasMaxLength(64).IsRequired();
            e.Property(x => x.Result).HasColumnName("result").HasMaxLength(64).IsRequired();
            e.Property(x => x.FailureReason).HasColumnName("failure_reason");
            e.Property<long>("Sequence").HasColumnName("sequence").ValueGeneratedOnAdd();
            e.HasIndex("Sequence").IsUnique().HasDatabaseName("ux_bold_delivery_attempts_sequence");
            e.HasIndex(x => new { x.ExportJobId, x.StartedAt }).HasDatabaseName("ix_bold_delivery_attempts_job");
        });

        modelBuilder.Entity<ExportEvent>(e =>
        {
            e.ToTable("bold_export_events");
            e.HasKey(x => x.Id).HasName("pk_bold_export_events");
            e.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(x => x.ExportJobId).HasColumnName("export_job_id");
            e.Property(x => x.EventType).HasColumnName("event_type").HasMaxLength(100).IsRequired();
            e.Property(x => x.CorrelationId).HasColumnName("correlation_id").HasMaxLength(200).IsRequired();
            e.Property(x => x.OccurredAt).HasColumnName("occurred_at");
            e.Property(x => x.Detail).HasColumnName("detail");
            e.Property<long>("Sequence").HasColumnName("sequence").ValueGeneratedOnAdd();
            e.HasIndex("Sequence").IsUnique().HasDatabaseName("ux_bold_export_events_sequence");
            e.HasIndex(x => x.ExportJobId).HasDatabaseName("ix_bold_export_events_job");
        });

        modelBuilder.Entity<DocumentExtraction>(e =>
        {
            e.ToTable("bold_document_extractions");
            e.HasKey(x => x.Id).HasName("pk_bold_document_extractions");
            e.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(x => x.DocumentId).HasColumnName("document_id");
            e.Property(x => x.DocumentType).HasColumnName("document_type").HasMaxLength(300).IsRequired();
            e.Property(x => x.ExtractionEngine).HasColumnName("extraction_engine").HasMaxLength(200).IsRequired();
            e.Property(x => x.ExtractionVersion).HasColumnName("extraction_version").HasMaxLength(100).IsRequired();
            e.Property(x => x.OverallConfidence).HasColumnName("overall_confidence");
            e.Property(x => x.ExtractedAtUtc).HasColumnName("extracted_at_utc");
            e.Property(x => x.NativeMetadata).HasColumnName("native_metadata");
            e.Property(x => x.RawPayload).HasColumnName("raw_payload");
            e.OwnsOne(x => x.ResultMetadata, m =>
            {
                m.Property(p => p.Source).HasColumnName("result_source");
                m.Property(p => p.IsFallback).HasColumnName("result_is_fallback");
                m.Property(p => p.FailureReason).HasColumnName("result_failure_reason");
                m.Property(p => p.ErrorType).HasColumnName("result_error_type").HasMaxLength(200);
                m.Property(p => p.StackTraceId).HasColumnName("result_stack_trace_id").HasMaxLength(200);
            });
            e.HasMany(x => x.Fields).WithOne().HasForeignKey(f => f.ExtractionId).OnDelete(DeleteBehavior.Cascade);
            e.Navigation(x => x.Fields).AutoInclude();
            e.HasIndex(x => new { x.DocumentId, x.ExtractedAtUtc }).HasDatabaseName("ix_bold_document_extractions_document");
        });

        modelBuilder.Entity<DocumentExtractionField>(e =>
        {
            e.ToTable("bold_document_extraction_fields");
            // REQ-3: the document label travels with the review's JSON; the extraction table needs no new column.
            e.Ignore(x => x.SourceLabel);
            e.HasKey(x => x.Id).HasName("pk_bold_document_extraction_fields");
            e.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(x => x.ExtractionId).HasColumnName("extraction_id");
            e.Property(x => x.FieldName).HasColumnName("field_name").HasMaxLength(500).IsRequired();
            e.Property(x => x.FieldValue).HasColumnName("field_value").IsRequired();
            e.Property(x => x.Confidence).HasColumnName("confidence");
            e.Property(x => x.PageNumber).HasColumnName("page_number");
            e.Property(x => x.Source).HasColumnName("source").HasMaxLength(200).IsRequired();
            e.Property(x => x.ValidationStatus).HasColumnName("validation_status").HasMaxLength(100).IsRequired();
            e.Property(x => x.LocationMetadata).HasColumnName("location_metadata");
            e.Property(x => x.ConfidenceSource).HasColumnName("confidence_source").HasMaxLength(200);
            // The order of the fields, which decides the row of a table value. Null for rows stored before this column existed.
            e.Property(x => x.Position).HasColumnName("field_order");
            e.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc");
            e.HasIndex(x => x.ExtractionId).HasDatabaseName("ix_bold_document_extraction_fields_extraction");
        });

        // ---- Review: every plain value is a column; the lists and drafts are JSON; the lock is three columns ----
        modelBuilder.Entity<Review>(e =>
        {
            e.ToTable("bold_reviews");
            e.HasKey(x => x.Id).HasName("pk_bold_reviews");
            e.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.DocumentId).HasColumnName("document_id");
            e.Property(x => x.ExtractionId).HasColumnName("extraction_id");
            e.Property(x => x.DocumentName).HasColumnName("document_name").HasMaxLength(500).IsRequired();
            e.Property(x => x.DocumentType).HasColumnName("document_type").HasMaxLength(300).IsRequired();
            e.Property(x => x.SchemaName).HasColumnName("schema_name").HasMaxLength(300);
            e.Property(x => x.SchemaVersion).HasColumnName("schema_version").HasMaxLength(100);
            e.Property(x => x.ReviewStatus).HasColumnName("review_status");
            e.Property(x => x.ReviewReason).HasColumnName("review_reason");
            e.Property(x => x.IssueCount).HasColumnName("issue_count");
            e.Property(x => x.OverallConfidence).HasColumnName("overall_confidence");
            e.Property(x => x.AssignedTo).HasColumnName("assigned_to");
            e.Property(x => x.AssignedAt).HasColumnName("assigned_at");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.Property(x => x.UpdatedAt).HasColumnName("updated_at");
            e.Property(x => x.StartedAt).HasColumnName("started_at");
            e.Property(x => x.CompletedAt).HasColumnName("completed_at");
            e.Property(x => x.CompletedBy).HasColumnName("completed_by");
            e.Property(x => x.RejectionReason).HasColumnName("rejection_reason");
            e.Property(x => x.ApprovedBy).HasColumnName("approved_by");
            e.Property(x => x.ApprovedAt).HasColumnName("approved_at");
            e.Property(x => x.ApprovalComments).HasColumnName("approval_comments");
            e.Property(x => x.RejectedBy).HasColumnName("rejected_by");
            e.Property(x => x.RejectedAt).HasColumnName("rejected_at");
            e.Property(x => x.RejectionComments).HasColumnName("rejection_comments");
            e.Property(x => x.Notes).HasColumnName("notes");
            e.Property(x => x.RowVersion).HasColumnName("row_version");

            // The aggregate's change counter. An update only succeeds while it still equals the value the review was loaded with,
            // so two servers that load the same review can never overwrite each other.
            e.Property<long>("_version").HasField("_version").HasColumnName("version").IsConcurrencyToken();

            // Lists and drafts: one JSON column each.
            e.Property<List<ReviewReason>>("_reasons").HasField("_reasons").HasColumnName("reasons_json").IsRequired()
                .HasConversion(JsonColumn.Converter<List<ReviewReason>>(), JsonColumn.Comparer<List<ReviewReason>>());
            e.Property<List<DocumentExtractionField>>("_originalFields").HasField("_originalFields").HasColumnName("original_fields_json").IsRequired()
                .HasConversion(JsonColumn.Converter<List<DocumentExtractionField>>(), JsonColumn.Comparer<List<DocumentExtractionField>>());
#pragma warning disable CS8620 // EF converters for nullable properties are declared non-nullable.
            e.Property(x => x.DraftData).HasColumnName("draft_json")
                .HasConversion(new ReviewDraftConverter(), new ReviewDraftComparer());
            e.Property(x => x.ApprovedData).HasColumnName("approved_json")
                .HasConversion(new ReviewApprovedConverter(), new ReviewApprovedComparer());
#pragma warning restore CS8620

            // Query helpers kept beside the domain values: set by the repository, never part of the domain object.
            e.Property<Guid?>("ActiveExtractionId").HasColumnName("active_extraction_id");
            e.Property<string>("ReasonList").HasColumnName("reason_list").HasMaxLength(100).IsRequired();

            e.ComplexProperty(x => x.Lock, c =>
            {
                c.Property(l => l.LockedBy).HasColumnName("lock_locked_by");
                c.Property(l => l.AcquiredAt).HasColumnName("lock_acquired_at");
                c.Property(l => l.ExpiresAt).HasColumnName("lock_expires_at");
                c.Property(l => l.SessionId).HasColumnName("lock_session_id");
                c.Property(l => l.Generation).HasColumnName("lock_generation");
                c.Property(l => l.LastActivityAt).HasColumnName("lock_last_activity_at");
            });

            // Counter behind the lock generation: +1 on every grant, kept after the lock is released so an old session can be told apart from a new one.
            e.Property(x => x.LockGeneration).HasColumnName("lock_generation_counter").HasDefaultValue(0L);
            e.Property(x => x.LastReleaseReason).HasColumnName("last_release_reason").HasMaxLength(20);

            e.Ignore(x => x.Reasons);
            e.Ignore(x => x.OriginalFields);
            e.Ignore(x => x.DomainEvents);
            e.Ignore(x => x.IsTerminal);

            e.HasIndex(x => new { x.TenantId, x.ReviewStatus, x.UpdatedAt }).HasDatabaseName("ix_bold_reviews_tenant_status_updated");
            e.HasIndex(x => new { x.TenantId, x.DocumentId }).HasDatabaseName("ix_bold_reviews_tenant_document");
            e.HasIndex("TenantId", "ActiveExtractionId").IsUnique().HasFilter("active_extraction_id IS NOT NULL").HasDatabaseName("ux_bold_reviews_active_extraction");
        });

        // ---- Document: every plain value is a column; the results, lists and trail are JSON ----
        modelBuilder.Entity<DocumentContext>(e =>
        {
            e.ToTable("bold_documents");
            e.HasKey(x => x.Id).HasName("pk_bold_documents");
            e.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.UserId).HasColumnName("user_id");
            e.Property(x => x.OriginalFileName).HasColumnName("original_file_name").HasMaxLength(500).IsRequired();
            e.Property(x => x.FileName).HasColumnName("file_name").HasMaxLength(500).IsRequired();
            e.Property(x => x.DisplayFileName).HasColumnName("display_file_name").HasMaxLength(500).IsRequired();
            e.Property(x => x.ContentType).HasColumnName("content_type").HasMaxLength(200).IsRequired();
            e.Property(x => x.ContentLength).HasColumnName("content_length");
            e.Property(x => x.StoragePath).HasColumnName("storage_path").HasMaxLength(1000).IsRequired();
            e.Property(x => x.FileSize).HasColumnName("file_size");
            e.Property(x => x.FileHash).HasColumnName("file_hash").HasMaxLength(200).IsRequired();
            e.Property(x => x.UploadedAt).HasColumnName("uploaded_at");
            e.Property(x => x.SourceSystem).HasColumnName("source_system").HasMaxLength(200);
            e.Property(x => x.SourceDocumentType).HasColumnName("source_document_type").HasMaxLength(200);
            e.Property(x => x.CreatedBy).HasColumnName("created_by").HasMaxLength(200).IsRequired();
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.Property(x => x.Version).HasColumnName("version");
            e.Property(x => x.CurrentStage).HasColumnName("current_stage");
            e.Property(x => x.Status).HasColumnName("status").HasMaxLength(64).HasConversion<string>();
            e.Property(x => x.Progress).HasColumnName("progress");
            e.Property(x => x.UploadedAtUtc).HasColumnName("uploaded_at_utc");
            e.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc");
            e.Property(x => x.CorrelationId).HasColumnName("correlation_id").HasMaxLength(200);
            e.Property(x => x.DocumentType).HasColumnName("document_type").HasMaxLength(300);
            e.Property(x => x.ClassificationConfidence).HasColumnName("classification_confidence");
            e.Property(x => x.ClassificationSource).HasColumnName("classification_source").HasMaxLength(200);
            e.Property(x => x.ClassificationTimestamp).HasColumnName("classification_timestamp");
            e.Property(x => x.MatchedSchema).HasColumnName("matched_schema").HasMaxLength(300);
            e.Property(x => x.SchemaName).HasColumnName("schema_name").HasMaxLength(300);
            e.Property(x => x.SchemaVersion).HasColumnName("schema_version").HasMaxLength(100);
            e.Property(x => x.SchemaSource).HasColumnName("schema_source").HasMaxLength(200);
            e.Property(x => x.ReviewComments).HasColumnName("review_comments");
            e.Property(x => x.RejectionReason).HasColumnName("rejection_reason");
            e.Property(x => x.ReviewStartedAtUtc).HasColumnName("review_started_at_utc");
            e.Property(x => x.ReviewSavedAtUtc).HasColumnName("review_saved_at_utc");
            e.Property(x => x.ReviewCompletedAtUtc).HasColumnName("review_completed_at_utc");

#pragma warning disable CS8620 // EF converters for nullable properties are declared non-nullable.
            e.Property(x => x.OcrResult).HasColumnName("ocr_result_json").HasConversion(JsonColumn.Converter<OcrResult>(), JsonColumn.Comparer<OcrResult>());
            e.Property(x => x.ExtractionResult).HasColumnName("extraction_result_json").HasConversion(JsonColumn.Converter<ExtractionResult>(), JsonColumn.Comparer<ExtractionResult>());
            e.Property(x => x.ClassificationResult).HasColumnName("classification_result_json").HasConversion(JsonColumn.Converter<ClassificationResult>(), JsonColumn.Comparer<ClassificationResult>());
            e.Property(x => x.ReviewAssignment).HasColumnName("review_assignment_json").HasConversion(JsonColumn.Converter<DocumentReviewAssignment>(), JsonColumn.Comparer<DocumentReviewAssignment>());
#pragma warning restore CS8620
            e.Property(x => x.ReviewFields).HasColumnName("review_fields_json").IsRequired().HasConversion(JsonColumn.Converter<List<ReviewField>>(), JsonColumn.Comparer<List<ReviewField>>());
            e.Property(x => x.AuditTrail).HasColumnName("audit_trail_json").IsRequired()
                .HasConversion(JsonColumn.Converter<IReadOnlyCollection<AuditEntry>>(typeof(List<AuditEntry>)), JsonColumn.Comparer<IReadOnlyCollection<AuditEntry>>(typeof(List<AuditEntry>)));

            e.Ignore(x => x.ContentBytes);
            e.Ignore(x => x.DocumentStatus);

            e.HasIndex(x => new { x.TenantId, x.UploadedAtUtc }).HasDatabaseName("ix_bold_documents_tenant_uploaded");
            e.HasIndex(x => x.Status).HasDatabaseName("ix_bold_documents_status");
            // Monitor and Analytics (ST-011): pipeline/queue counts and per-period aggregates.
            e.HasIndex(x => new { x.TenantId, x.Status, x.CurrentStage }).HasDatabaseName("ix_bold_documents_tenant_status_stage");
            e.HasIndex(x => new { x.TenantId, x.CreatedAt }).HasDatabaseName("ix_bold_documents_tenant_created");
        });
    }

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // Every date is stored as UTC. PostgreSQL refuses a DateTimeOffset with an offset and a DateTime that is not marked UTC.
        configurationBuilder.Properties<DateTimeOffset>().HaveConversion<UtcDateTimeOffsetConverter>();
        configurationBuilder.Properties<DateTimeOffset?>().HaveConversion<UtcNullableDateTimeOffsetConverter>();
        configurationBuilder.Properties<DateTime>().HaveConversion<UtcDateTimeConverter>();
        configurationBuilder.Properties<DateTime?>().HaveConversion<UtcNullableDateTimeConverter>();
        configurationBuilder.Properties<decimal>().HavePrecision(18, 4);
        configurationBuilder.Properties<decimal?>().HavePrecision(18, 4);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ConfigureFlatTables(modelBuilder);

        var entity = modelBuilder.Entity<PersistedEntity>();
        entity.ToTable(EntitiesTable);
        entity.HasKey(x => new { x.Kind, x.Id }).HasName("pk_bold_entities");
        entity.Property(x => x.Kind).HasColumnName("kind").HasMaxLength(64).IsRequired();
        entity.Property(x => x.Id).HasColumnName("id").HasMaxLength(200).IsRequired();
        entity.Property(x => x.TenantId).HasColumnName("tenant_id");
        entity.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc").IsRequired();
        entity.Property(x => x.Payload).HasColumnName("payload").IsRequired();
        entity.Property(x => x.PayloadHash).HasColumnName("payload_hash").HasMaxLength(64).IsRequired();
        entity.HasIndex(x => new { x.Kind, x.TenantId }).HasDatabaseName("ix_bold_entities_kind_tenant");



        var systemState = modelBuilder.Entity<SystemStateRow>();
        systemState.ToTable("bold_system_state");
        systemState.HasKey(x => x.Key).HasName("pk_bold_system_state");
        systemState.Property(x => x.Key).HasColumnName("key").HasMaxLength(200);
        systemState.Property(x => x.Value).HasColumnName("value").IsRequired();
        systemState.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc");

        var package = modelBuilder.Entity<SchemaPackageRow>();
        package.ToTable("bold_schema_packages");
        package.HasKey(x => x.PackageId).HasName("pk_bold_schema_packages");
        package.Property(x => x.PackageId).HasColumnName("package_id").HasMaxLength(200);
        package.Property(x => x.SchemaName).HasColumnName("schema_name").HasMaxLength(300).IsRequired();
        package.Property(x => x.IsArchived).HasColumnName("is_archived");
        package.Property(x => x.ActiveName).HasColumnName("active_name").HasMaxLength(300);
        package.Property(x => x.Payload).HasColumnName("payload").IsRequired();
        package.Property(x => x.PayloadVersion).HasColumnName("payload_version").HasDefaultValue(PayloadFormat.Current);
        package.Property(x => x.PayloadHash).HasColumnName("payload_hash").HasMaxLength(64).IsRequired().IsConcurrencyToken();
        package.HasIndex(x => new { x.IsArchived, x.SchemaName }).HasDatabaseName("ix_bold_schema_packages_archived_name");
        package.HasIndex(x => x.ActiveName).IsUnique().HasFilter("active_name IS NOT NULL").HasDatabaseName("ux_bold_schema_packages_active_name");





        var exportLock = modelBuilder.Entity<ExportExecutionLockRow>();
        exportLock.ToTable("bold_export_execution_locks");
        exportLock.HasKey(x => x.ExportJobId).HasName("pk_bold_export_execution_locks");
        exportLock.Property(x => x.ExportJobId).HasColumnName("export_job_id").ValueGeneratedNever();
        exportLock.Property(x => x.HolderId).HasColumnName("holder_id");
        exportLock.Property(x => x.ExpiresAtUtc).HasColumnName("expires_at_utc");

        var outbox = modelBuilder.Entity<ReviewEventOutboxRow>();
        outbox.ToTable("bold_review_event_outbox");
        outbox.HasKey(x => x.Sequence).HasName("pk_bold_review_event_outbox");
        outbox.Property(x => x.Sequence).HasColumnName("sequence").ValueGeneratedOnAdd();
        outbox.Property(x => x.Id).HasColumnName("id");
        outbox.Property(x => x.ReviewId).HasColumnName("review_id");
        outbox.Property(x => x.TenantId).HasColumnName("tenant_id");
        outbox.Property(x => x.EventType).HasColumnName("event_type").HasMaxLength(100).IsRequired();
        outbox.Property(x => x.Payload).HasColumnName("payload").IsRequired();
        outbox.Property(x => x.PayloadVersion).HasColumnName("payload_version").HasDefaultValue(PayloadFormat.Current);
        outbox.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc");
        outbox.Property(x => x.ClaimedUntilUtc).HasColumnName("claimed_until_utc");
        outbox.Property(x => x.ClaimedBy).HasColumnName("claimed_by");
        outbox.Property(x => x.ProcessedAtUtc).HasColumnName("processed_at_utc");
        outbox.HasIndex(x => x.Id).IsUnique().HasDatabaseName("ux_bold_review_event_outbox_id");
        outbox.HasIndex(x => new { x.ProcessedAtUtc, x.ClaimedUntilUtc, x.Sequence }).HasDatabaseName("ix_bold_review_event_outbox_pending");

        var failedEvent = modelBuilder.Entity<FailedReviewEventRow>();
        failedEvent.ToTable("bold_failed_review_events");
        failedEvent.HasKey(x => x.Id).HasName("pk_bold_failed_review_events");
        failedEvent.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        failedEvent.Property(x => x.TenantId).HasColumnName("tenant_id");
        failedEvent.Property(x => x.ReviewId).HasColumnName("review_id");
        failedEvent.Property(x => x.EventType).HasColumnName("event_type").HasMaxLength(100).IsRequired();
        failedEvent.Property(x => x.EventJson).HasColumnName("event_json").IsRequired();
        failedEvent.Property(x => x.CorrelationId).HasColumnName("correlation_id").HasMaxLength(200).IsRequired();
        failedEvent.Property(x => x.Error).HasColumnName("error").IsRequired();
        failedEvent.Property(x => x.ErrorType).HasColumnName("error_type").HasMaxLength(200).IsRequired();
        failedEvent.Property(x => x.Transient).HasColumnName("transient");
        failedEvent.Property(x => x.Attempts).HasColumnName("attempts");
        failedEvent.Property(x => x.State).HasColumnName("state");
        failedEvent.Property(x => x.FailedAtUtc).HasColumnName("failed_at_utc");
        failedEvent.HasIndex(x => new { x.State, x.FailedAtUtc }).HasDatabaseName("ix_bold_failed_review_events_state");
        failedEvent.HasIndex(x => new { x.TenantId, x.ReviewId }).HasDatabaseName("ix_bold_failed_review_events_tenant_review");

        var deadLetter = modelBuilder.Entity<ReviewDeadLetterRow>();
        deadLetter.ToTable("bold_review_dead_letters");
        deadLetter.HasKey(x => x.Sequence).HasName("pk_bold_review_dead_letters");
        deadLetter.Property(x => x.Sequence).HasColumnName("sequence").ValueGeneratedOnAdd();
        deadLetter.Property(x => x.Id).HasColumnName("id");
        deadLetter.Property(x => x.TenantId).HasColumnName("tenant_id");
        deadLetter.Property(x => x.ReviewId).HasColumnName("review_id");
        deadLetter.Property(x => x.EventType).HasColumnName("event_type").HasMaxLength(100).IsRequired();
        deadLetter.Property(x => x.EventJson).HasColumnName("event_json").IsRequired();
        deadLetter.Property(x => x.Reason).HasColumnName("reason").HasMaxLength(200).IsRequired();
        deadLetter.Property(x => x.ErrorType).HasColumnName("error_type").HasMaxLength(200).IsRequired();
        deadLetter.Property(x => x.LastError).HasColumnName("last_error").IsRequired();
        deadLetter.Property(x => x.Attempts).HasColumnName("attempts");
        deadLetter.Property(x => x.DeadLetteredAtUtc).HasColumnName("dead_lettered_at_utc");
        deadLetter.HasIndex(x => x.Id).IsUnique().HasDatabaseName("ux_bold_review_dead_letters_id");
        deadLetter.HasIndex(x => new { x.TenantId, x.ReviewId }).HasDatabaseName("ix_bold_review_dead_letters_tenant_review");

        var emailHandled = modelBuilder.Entity<EmailIntakeHandledRow>();
        emailHandled.ToTable("bold_email_intake_handled");
        emailHandled.HasKey(x => new { x.SourceId, x.DedupeKey }).HasName("pk_bold_email_intake_handled");
        emailHandled.Property(x => x.SourceId).HasColumnName("source_id");
        emailHandled.Property(x => x.DedupeKey).HasColumnName("dedupe_key").HasMaxLength(400);
        emailHandled.Property(x => x.HandledAtUtc).HasColumnName("handled_at_utc");

        var emailState = modelBuilder.Entity<EmailIntakeStateRow>();
        emailState.ToTable("bold_email_intake_state");
        emailState.HasKey(x => x.SourceId).HasName("pk_bold_email_intake_state");
        emailState.Property(x => x.SourceId).HasColumnName("source_id").ValueGeneratedNever();
        emailState.Property(x => x.RunHolder).HasColumnName("run_holder");
        emailState.Property(x => x.RunUntilUtc).HasColumnName("run_until_utc");
        emailState.Property(x => x.RunRequested).HasColumnName("run_requested");
        var apiSource = modelBuilder.Entity<ApiSourceRow>();
        apiSource.ToTable("bold_api_sources");
        apiSource.HasKey(x => x.Id).HasName("pk_bold_api_sources");
        apiSource.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        apiSource.Property(x => x.TenantId).HasColumnName("tenant_id");
        apiSource.Property(x => x.PublicId).HasColumnName("public_id").HasMaxLength(40).IsRequired();
        apiSource.Property(x => x.Name).HasColumnName("name").HasMaxLength(100).IsRequired();
        apiSource.Property(x => x.Payload).HasColumnName("payload").IsRequired();
        apiSource.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc");
        apiSource.HasIndex(x => x.PublicId).IsUnique().HasDatabaseName("ix_bold_api_sources_public_id");
        apiSource.HasIndex(x => x.TenantId).HasDatabaseName("ix_bold_api_sources_tenant_id");

        var apiRequest = modelBuilder.Entity<ApiRequestRow>();
        apiRequest.ToTable("bold_api_requests");
        apiRequest.HasKey(x => x.Sequence).HasName("pk_bold_api_requests");
        apiRequest.Property(x => x.Sequence).HasColumnName("sequence").ValueGeneratedOnAdd();
        apiRequest.Property(x => x.Id).HasColumnName("id");
        apiRequest.Property(x => x.TenantId).HasColumnName("tenant_id");
        apiRequest.Property(x => x.SourceId).HasColumnName("source_id");
        apiRequest.Property(x => x.OccurredAtUtc).HasColumnName("occurred_at_utc");
        apiRequest.Property(x => x.ResultCode).HasColumnName("result_code").HasMaxLength(50).IsRequired();
        apiRequest.Property(x => x.HttpStatus).HasColumnName("http_status");
        apiRequest.Property(x => x.FileName).HasColumnName("file_name").HasMaxLength(260);
        apiRequest.Property(x => x.ExternalReference).HasColumnName("external_reference").HasMaxLength(200);
        apiRequest.Property(x => x.DocumentId).HasColumnName("document_id");
        apiRequest.Property(x => x.Pages).HasColumnName("pages");
        apiRequest.Property(x => x.CallerIp).HasColumnName("caller_ip").HasMaxLength(64).IsRequired();
        apiRequest.HasIndex(x => new { x.SourceId, x.OccurredAtUtc }).HasDatabaseName("ix_bold_api_requests_source_time");
        apiRequest.HasIndex(x => new { x.SourceId, x.DocumentId }).HasDatabaseName("ix_bold_api_requests_source_document");
        apiRequest.HasIndex(x => new { x.TenantId, x.OccurredAtUtc }).HasDatabaseName("ix_bold_api_requests_tenant_time");

        var apiIdempotency = modelBuilder.Entity<ApiIdempotencyRow>();
        apiIdempotency.ToTable("bold_api_idempotency");
        apiIdempotency.HasKey(x => new { x.SourceId, x.IdempotencyKey }).HasName("pk_bold_api_idempotency");
        apiIdempotency.Property(x => x.SourceId).HasColumnName("source_id");
        apiIdempotency.Property(x => x.IdempotencyKey).HasColumnName("idempotency_key").HasMaxLength(100);
        apiIdempotency.Property(x => x.FileSha256).HasColumnName("file_sha256").HasMaxLength(64).IsRequired();
        apiIdempotency.Property(x => x.DocumentId).HasColumnName("document_id");
        apiIdempotency.Property(x => x.ResponseJson).HasColumnName("response_json").IsRequired();
        apiIdempotency.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc");

        var audit = modelBuilder.Entity<ReviewAuditRow>();
        audit.ToTable("bold_review_audits");
        audit.HasKey(x => x.Sequence).HasName("pk_bold_review_audits");
        audit.Property(x => x.Sequence).HasColumnName("sequence").ValueGeneratedOnAdd();
        audit.Property(x => x.Id).HasColumnName("id");
        audit.Property(x => x.TenantId).HasColumnName("tenant_id");
        audit.Property(x => x.ReviewId).HasColumnName("review_id");
        audit.Property(x => x.EventType).HasColumnName("event_type").HasMaxLength(200).IsRequired();
        audit.Property(x => x.UserId).HasColumnName("user_id");
        audit.Property(x => x.FieldId).HasColumnName("field_id");
        audit.Property(x => x.OccurredAt).HasColumnName("occurred_at");
        audit.Property(x => x.Signature).HasColumnName("signature");
        audit.Property(x => x.SignatureKeyId).HasColumnName("signature_key_id").HasMaxLength(200);
        audit.Property(x => x.MetadataJson).HasColumnName("metadata_json").IsRequired();
        audit.HasIndex(x => x.Id).IsUnique().HasDatabaseName("ux_bold_review_audits_id");
        audit.HasIndex(x => new { x.TenantId, x.ReviewId, x.OccurredAt }).HasDatabaseName("ix_bold_review_audits_tenant_review");

        ConfigureIdentityTables(modelBuilder);
    }

    /// <summary>Users, sign-in sessions and admin audit events. A user's role assignments are a nested list, so they are JSON.</summary>
    private void ConfigureIdentityTables(ModelBuilder modelBuilder)
    {
        var user = modelBuilder.Entity<TenantUser>();
        user.ToTable("bold_users");
        user.HasKey(x => x.Id).HasName("pk_bold_users");
        user.Ignore(x => x.IsActiveTenantAdmin);
        user.Ignore(x => x.CanSignIn);
        user.Ignore(x => x.CanResetPassword);
        user.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        user.Property(x => x.TenantId).HasColumnName("tenant_id");
        user.Property(x => x.Name).HasColumnName("name").HasMaxLength(200).IsRequired();
        user.Property(x => x.Email).HasColumnName("email").HasMaxLength(320).IsRequired();
        user.Property(x => x.NormalizedEmail).HasColumnName("normalized_email").HasMaxLength(320).IsRequired();
        user.Property(x => x.Status).HasColumnName("status").HasMaxLength(32).HasConversion<string>();
        user.Property(x => x.Roles).HasColumnName("roles_json").IsRequired()
            .HasConversion(JsonColumn.Converter<IReadOnlyList<RoleAssignment>>(typeof(List<RoleAssignment>)), JsonColumn.Comparer<IReadOnlyList<RoleAssignment>>(typeof(List<RoleAssignment>)));
        user.Property(x => x.PasswordHash).HasColumnName("password_hash").HasMaxLength(512);
        user.Property(x => x.InvitationTokenHash).HasColumnName("invitation_token_hash").HasMaxLength(128);
        user.Property(x => x.InvitationExpiresOn).HasColumnName("invitation_expires_on");
        user.Property(x => x.InvitedOn).HasColumnName("invited_on");
        user.Property(x => x.PasswordResetTokenHash).HasColumnName("password_reset_token_hash").HasMaxLength(128);
        user.Property(x => x.PasswordResetExpiresOn).HasColumnName("password_reset_expires_on");
        user.Property(x => x.PasswordResetIssuedOn).HasColumnName("password_reset_issued_on");
        user.Property(x => x.AcceptedOn).HasColumnName("accepted_on");
        user.Property(x => x.LastLoginOn).HasColumnName("last_login_on");
        user.Property(x => x.CreatedOn).HasColumnName("created_on");
        user.Property(x => x.UpdatedOn).HasColumnName("updated_on");
        user.Property(x => x.IsDeleted).HasColumnName("is_deleted");
        user.Property(x => x.DeletedOn).HasColumnName("deleted_on");
        // One live user per email in a tenant; deleted users keep their row and free the email.
        user.HasIndex(x => new { x.TenantId, x.NormalizedEmail }).IsUnique()
            .HasFilter(Database.IsSqlServer() ? "is_deleted = 0" : "is_deleted = false").HasDatabaseName("ux_bold_users_tenant_email");
        user.HasIndex(x => x.InvitationTokenHash).HasDatabaseName("ix_bold_users_invitation_token_hash");
        user.HasIndex(x => x.PasswordResetTokenHash).HasDatabaseName("ix_bold_users_password_reset_token_hash");

        var session = modelBuilder.Entity<AuthSession>();
        session.ToTable("bold_auth_sessions");
        session.HasKey(x => x.Id).HasName("pk_bold_auth_sessions");
        session.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        session.Property(x => x.TenantId).HasColumnName("tenant_id");
        session.Property(x => x.UserId).HasColumnName("user_id");
        session.Property(x => x.TokenHash).HasColumnName("token_hash").HasMaxLength(128).IsRequired();
        session.Property(x => x.CreatedOn).HasColumnName("created_on");
        session.Property(x => x.ExpiresOn).HasColumnName("expires_on");
        session.Property(x => x.Revoked).HasColumnName("revoked");
        session.HasIndex(x => x.TokenHash).IsUnique().HasDatabaseName("ux_bold_auth_sessions_token_hash");
        session.HasIndex(x => x.UserId).HasDatabaseName("ix_bold_auth_sessions_user_id");

        var adminAudit = modelBuilder.Entity<AdminAuditEventRow>();
        adminAudit.ToTable("bold_admin_audit_events");
        adminAudit.HasKey(x => x.Sequence).HasName("pk_bold_admin_audit_events");
        adminAudit.Property(x => x.Sequence).HasColumnName("sequence").ValueGeneratedOnAdd();
        adminAudit.Property(x => x.Id).HasColumnName("id");
        adminAudit.Property(x => x.TenantId).HasColumnName("tenant_id");
        adminAudit.Property(x => x.OccurredOn).HasColumnName("occurred_on");
        adminAudit.Property(x => x.Category).HasColumnName("category").HasMaxLength(32).IsRequired();
        adminAudit.Property(x => x.Action).HasColumnName("action").HasMaxLength(200).IsRequired();
        adminAudit.Property(x => x.ActorUserId).HasColumnName("actor_user_id");
        adminAudit.Property(x => x.ActorName).HasColumnName("actor_name").HasMaxLength(200).IsRequired();
        adminAudit.Property(x => x.TargetType).HasColumnName("target_type").HasMaxLength(64).IsRequired();
        adminAudit.Property(x => x.TargetId).HasColumnName("target_id").HasMaxLength(200);
        adminAudit.Property(x => x.TargetName).HasColumnName("target_name").HasMaxLength(500).IsRequired();
        adminAudit.Property(x => x.Details).HasColumnName("details");
        adminAudit.HasIndex(x => x.Id).IsUnique().HasDatabaseName("ux_bold_admin_audit_events_id");
        adminAudit.HasIndex(x => new { x.TenantId, x.OccurredOn }).HasDatabaseName("ix_bold_admin_audit_events_tenant_occurred");

    }
}

/// <summary>The Bold IDP model on PostgreSQL. Migrations: <c>Persistence/Migrations/PostgreSql</c>.</summary>
public sealed class PostgreSqlBoldIdpDbContext : BoldIdpDbContext
{
    public PostgreSqlBoldIdpDbContext(DbContextOptions<PostgreSqlBoldIdpDbContext> options)
        : base(options)
    {
    }
}

/// <summary>The Bold IDP model on SQL Server / Azure SQL. Migrations: <c>Persistence/Migrations/SqlServer</c>.</summary>
public sealed class SqlServerBoldIdpDbContext : BoldIdpDbContext
{
    public SqlServerBoldIdpDbContext(DbContextOptions<SqlServerBoldIdpDbContext> options)
        : base(options)
    {
    }
}

/// <summary>Lets the persistence code ask for "the Bold IDP context" without knowing which engine is configured.</summary>
internal sealed class BoldIdpDbContextFactory<TContext> : IDbContextFactory<BoldIdpDbContext>
    where TContext : BoldIdpDbContext
{
    private readonly IDbContextFactory<TContext> _inner;

    public BoldIdpDbContextFactory(IDbContextFactory<TContext> inner) => _inner = inner;

    public BoldIdpDbContext CreateDbContext() => _inner.CreateDbContext();

    public async Task<BoldIdpDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
        await _inner.CreateDbContextAsync(cancellationToken);
}

/// <summary>
/// Used only by the <c>dotnet ef</c> tools (adding migrations, writing SQL scripts). No database connection is needed
/// for that; pass <c>-- --connection "..."</c> to use a real one (for example with <c>dotnet ef database update</c>).
/// </summary>
public sealed class PostgreSqlBoldIdpDbContextDesignTimeFactory : IDesignTimeDbContextFactory<PostgreSqlBoldIdpDbContext>
{
    public PostgreSqlBoldIdpDbContext CreateDbContext(string[] args)
    {
        var connection = DesignTimeArguments.Connection(args, "Host=localhost;Port=5432;Database=boldidp;Username=postgres;Password=postgres");
        var options = new DbContextOptionsBuilder<PostgreSqlBoldIdpDbContext>().UseNpgsql(connection).Options;
        return new PostgreSqlBoldIdpDbContext(options);
    }
}

/// <inheritdoc cref="PostgreSqlBoldIdpDbContextDesignTimeFactory"/>
public sealed class SqlServerBoldIdpDbContextDesignTimeFactory : IDesignTimeDbContextFactory<SqlServerBoldIdpDbContext>
{
    public SqlServerBoldIdpDbContext CreateDbContext(string[] args)
    {
        var connection = DesignTimeArguments.Connection(args, "Server=localhost,1433;Database=boldidp;Integrated Security=True;TrustServerCertificate=True");
        var options = new DbContextOptionsBuilder<SqlServerBoldIdpDbContext>().UseSqlServer(connection).Options;
        return new SqlServerBoldIdpDbContext(options);
    }
}

internal static class DesignTimeArguments
{
    public static string Connection(string[] args, string fallback)
    {
        for (var index = 0; index < args.Length - 1; index++)
        {
            if (string.Equals(args[index], "--connection", StringComparison.OrdinalIgnoreCase))
            {
                return args[index + 1];
            }
        }

        return Environment.GetEnvironmentVariable("BOLDIDP_DESIGN_CONNECTION") ?? fallback;
    }
}
