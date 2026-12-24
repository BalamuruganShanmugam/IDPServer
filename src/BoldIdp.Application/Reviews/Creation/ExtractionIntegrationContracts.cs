using BoldIdp.Application.Reviews.Contracts;
using BoldIdp.Contracts.Common;
using BoldIdp.Contracts.Documents;
using MediatR;

namespace BoldIdp.Application.Reviews.Creation;

/// <summary>Extraction-completed integration contract (S-004R §1.6). Owned by S-002R; consumed by the review module.</summary>
public sealed record ExtractionCompletedEvent(
    Guid TenantId,
    Guid DocumentId,
    Guid ExtractionId,
    string DocumentType,
    string? SchemaName,
    string? SchemaVersion,
    decimal ClassificationConfidence,
    IReadOnlyCollection<ExtractedFieldDto> Fields,
    IReadOnlyCollection<ValidationErrorDto> ValidationErrors,
    bool ManualReviewRequired,
    DateTime CompletedAtUtc,
    bool SchemaUncertain = false);

/// <summary>In-process (Phase 1) transport envelope; the event contract itself stays transport-agnostic.</summary>
public sealed record ExtractionCompletedNotification(ExtractionCompletedEvent Event) : INotification;

/// <summary>Extraction schema contract (S-004R §1.7). Owned by S-002R.</summary>
public interface IExtractionSchemaService
{
    Task<ExtractionSchema?> GetSchemaAsync(string documentType, CancellationToken cancellationToken);
}

public sealed class ExtractionSchema
{
    public string DocumentType { get; init; } = string.Empty;

    public IReadOnlyCollection<FieldDefinition> Fields { get; init; } = Array.Empty<FieldDefinition>();
}

public sealed class FieldDefinition
{
    public string Name { get; init; } = string.Empty;

    public bool Required { get; init; }

    public decimal ConfidenceThreshold { get; init; }
}

/// <summary>Tenant review thresholds (S-004R §1.8).</summary>
public interface ITenantReviewConfigurationProvider
{
    Task<ReviewThresholds> GetAsync(Guid tenantId, CancellationToken cancellationToken);
}

public sealed class ReviewThresholds
{
    public decimal FieldConfidenceThreshold { get; init; } = AutoApprovalEvaluator.DefaultThreshold;

    public decimal ClassificationThreshold { get; init; } = 0.80m;

    public decimal OverallConfidenceThreshold { get; init; } = 0.85m;
}
