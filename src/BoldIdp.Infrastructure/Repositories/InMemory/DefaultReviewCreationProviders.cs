using BoldIdp.Application.Reviews;
using BoldIdp.Application.Reviews.Authorization;
using BoldIdp.Application.Reviews.Creation;

namespace BoldIdp.Infrastructure.Repositories.InMemory;

/// <summary>Phase 1 placeholder until S-002R publishes schemas: no schema, hence no required fields.</summary>
public sealed class PlaceholderExtractionSchemaService : IExtractionSchemaService, IPlaceholderReviewDependency
{
    public string Name => "PlaceholderExtractionSchemaService";

    public string Description => "Placeholder Extraction Schema Service Active: review creation is operating with non-production schema definitions (no required fields).";

    public Task<ExtractionSchema?> GetSchemaAsync(string documentType, CancellationToken cancellationToken) =>
        Task.FromResult<ExtractionSchema?>(null);
}

/// <summary>Phase 1 placeholder: the spec default thresholds (S-004R 1.8) for every tenant.</summary>
public sealed class DefaultTenantReviewConfigurationProvider : ITenantReviewConfigurationProvider, IPlaceholderReviewDependency
{
    public string Name => "DefaultTenantReviewConfigurationProvider";

    public string Description => "Default tenant review thresholds (0.80/0.85/0.80) apply to every tenant; no tenant configuration source is connected.";

    public Task<ReviewThresholds> GetAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult(new ReviewThresholds());
}

/// <summary>Phase 1 placeholder: no user/role store exists, so every user is treated as a Reviewer of its tenant.</summary>
public sealed class PlaceholderReviewerRoleLookup : IReviewerRoleLookup, IPlaceholderReviewDependency
{
    public string Name => "PlaceholderReviewerRoleLookup";

    public string Description => "Every user is accepted as a Reviewer; no user/role management source is connected.";

    public Task<bool> IsReviewerAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken = default) =>
        Task.FromResult(true);
}
