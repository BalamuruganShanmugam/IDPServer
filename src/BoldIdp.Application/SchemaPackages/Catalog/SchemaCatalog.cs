using BoldIdp.Domain.SchemaPackages;
using MediatR;

namespace BoldIdp.Application.SchemaPackages.Catalog;

/// <summary>Package actions the server allows for the caller. The server is the governance authority; clients must not compute these.</summary>
public static class SchemaPackageActions
{
    public const string View = "View";
    public const string Edit = "Edit";
    public const string Duplicate = "Duplicate";
    public const string Export = "Export";
    /// <summary>Delete is a soft delete: the package is archived, never removed.</summary>
    public const string Delete = "Delete";
    public const string Restore = "Restore";
    public const string Enable = "Enable";
    public const string Disable = "Disable";
    public const string Reset = "Reset";
}

public sealed record SchemaPackageSummaryDto(
    string Id,
    string DocumentType,
    string SchemaName,
    string PackagePath,
    string Source,
    string Status,
    string PackageVersion,
    string SchemaVersion,
    int FieldCount,
    int RuleCount,
    bool CanEdit,
    IReadOnlyList<string> AllowedActions,
    string Description,
    string Category,
    string BusinessArea,
    IReadOnlyList<string> Tags,
    string? SourcePackageId,
    DateTimeOffset? DuplicationDate,
    bool SupportsConfigurableExport,
    string? Owner = null);

public sealed record SchemaPackageArchiveDto(DateTimeOffset ArchivedAt, string ArchivedBy, string? Reason);

public sealed record SchemaPackageDetailDto(
    SchemaPackageSummaryDto Summary,
    DateTimeOffset CreatedDate,
    DateTimeOffset ModifiedDate,
    SchemaPackageArchiveDto? Archive,
    string CreatedBy,
    string UpdatedBy,
    SchemaDefinition Schema,
    ClassifierDefinition Classifier,
    SchemaDocumentation Documentation,
    IReadOnlyList<MappingDefinition> Mappings,
    IReadOnlyList<TestDefinition> Tests,
    IReadOnlyList<TestAssetFileDefinition> TestAssetFiles,
    IReadOnlyList<ValidationRuleDefinition> ValidationRules,
    string? SourcePackageId,
    DateTimeOffset? DuplicationDate,
    ReviewSettingsDefinition? ReviewSettings = null,
    SchemaDesignerConfigurationDto? Designer = null);

public sealed record SchemaCatalogResponse(IReadOnlyList<SchemaPackageSummaryDto> Items, int TotalCount);

public sealed record GetSchemaCatalogQuery(bool CanManage, bool IncludeArchived = false) : IRequest<SchemaCatalogResponse>;

public sealed record GetSchemaPackageQuery(string PackageId, bool CanManage) : IRequest<SchemaPackageDetailDto?>;

/// <summary>Maps packages to DTOs. Counts and governance come from the package itself; nothing is static.</summary>
public static class SchemaPackageMapper
{
    public const string Archived = "Archived";

    /// <summary>Rule count = classifier keywords + regex patterns + confidence rules.</summary>
    public static int RuleCount(SchemaPackage p) =>
        p.Classifier.Keywords.Count + p.Classifier.RegexPatterns.Count + p.Classifier.ConfidenceRules.Count;

    /// <summary>
    /// Archived packages can only be viewed, exported or restored. For an active package, Schema.Manage grants Edit
    /// (in place of View), Duplicate and enable/disable; Delete is offered for non-system packages only.
    /// </summary>
    public static IReadOnlyList<string> AllowedActions(SchemaPackageRecord r, bool canManage)
    {
        var p = r.Package;
        if (!canManage) return [SchemaPackageActions.View, SchemaPackageActions.Export];

        if (r.IsArchived)
            return [SchemaPackageActions.View, SchemaPackageActions.Export, SchemaPackageActions.Restore];

        var actions = new List<string>
        {
            SchemaPackageActions.Edit,
            SchemaPackageActions.Export,
            SchemaPackageActions.Duplicate,
            p.Enabled ? SchemaPackageActions.Disable : SchemaPackageActions.Enable
        };
        if (p.SchemaSource != SchemaSource.System) actions.Add(SchemaPackageActions.Delete);
        else actions.Add(SchemaPackageActions.Reset);
        return actions;
    }

    public static SchemaPackageSummaryDto ToSummary(SchemaPackageRecord r, bool canManage)
    {
        var p = r.Package;
        return new(
            p.PackageId.Value,
            p.DocumentType,
            p.SchemaName,
            $"packages/{p.PackageId.Value}",
            p.SchemaSource.ToString(),
            r.IsArchived ? Archived : p.Enabled ? "Enabled" : "Disabled",
            p.PackageVersion.Value,
            p.SchemaVersion.Value,
            p.Schema.Fields.Count,
            RuleCount(p),
            canManage && !r.IsArchived,
            AllowedActions(r, canManage),
            p.Metadata.Description,
            p.Metadata.Category,
            p.Metadata.BusinessArea,
            p.Metadata.Tags,
            p.Metadata.SourcePackageId?.Value,
            p.Metadata.DuplicationDate,
            true,
            p.Metadata.Owner);
    }

    public static SchemaPackageDetailDto ToDetail(SchemaPackageRecord r, bool canManage)
    {
        var p = r.Package;
        return new(
            ToSummary(r, canManage), p.CreatedDate, p.UpdatedDate,
            r.Archive is null ? null : new SchemaPackageArchiveDto(r.Archive.ArchivedAt, r.Archive.ArchivedBy, r.Archive.Reason),
            p.Metadata.CreatedBy,
            p.Metadata.UpdatedBy,
            p.Schema, p.Classifier, p.Documentation, p.Mappings, p.Tests, p.TestAssetFiles, p.ValidationRules,
            p.Metadata.SourcePackageId?.Value,
            p.Metadata.DuplicationDate,
            p.ReviewSettings,
            SchemaDesignerConfigurationMapper.ToDto(p));
    }
}

public sealed class GetSchemaCatalogQueryHandler : IRequestHandler<GetSchemaCatalogQuery, SchemaCatalogResponse>
{
    private readonly ISchemaPackageRepository _packages;

    public GetSchemaCatalogQueryHandler(ISchemaPackageRepository packages) => _packages = packages;

    public async Task<SchemaCatalogResponse> Handle(GetSchemaCatalogQuery request, CancellationToken cancellationToken)
    {
        var items = (await _packages.ListAsync(request.IncludeArchived, cancellationToken))
            .OrderBy(r => r.Package.DocumentType, StringComparer.OrdinalIgnoreCase)
            .ThenBy(r => r.Package.PackageId.Value, StringComparer.Ordinal)
            .Select(r => SchemaPackageMapper.ToSummary(r, request.CanManage))
            .ToList();
        return new SchemaCatalogResponse(items, items.Count);
    }
}

public sealed class GetSchemaPackageQueryHandler : IRequestHandler<GetSchemaPackageQuery, SchemaPackageDetailDto?>
{
    private readonly ISchemaPackageRepository _packages;

    public GetSchemaPackageQueryHandler(ISchemaPackageRepository packages) => _packages = packages;

    public async Task<SchemaPackageDetailDto?> Handle(GetSchemaPackageQuery request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.PackageId)) return null;
        var record = await _packages.GetAsync(new PackageId(request.PackageId), cancellationToken);
        return record is null ? null : SchemaPackageMapper.ToDetail(record, request.CanManage);
    }
}
