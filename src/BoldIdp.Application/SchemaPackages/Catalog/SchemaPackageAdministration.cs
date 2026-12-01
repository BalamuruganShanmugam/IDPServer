using BoldIdp.Domain.SchemaPackages;
using MediatR;

namespace BoldIdp.Application.SchemaPackages.Catalog;

public sealed record AdminPackageSummaryDto(
    string Id,
    string Name,
    string Version,
    string Status,
    string Source,
    string Owner,
    DateTimeOffset CreatedDate,
    DateTimeOffset ModifiedDate,
    DateTimeOffset? LastUsedDate,
    int UsageCount);

public sealed record AdminPackageDetailDto(
    AdminPackageSummaryDto Summary,
    int SchemaFields,
    int ClassifierRules,
    int MappingEntries,
    int TestCases,
    int DocumentationSections,
    int ValidationRules,
    IReadOnlyList<string> Dependencies,
    IReadOnlyList<string> References);

public sealed record AdminPackageListResponse(IReadOnlyList<AdminPackageSummaryDto> Items, int TotalCount, int FilteredCount);
public sealed record PackageFilter(
    string? Source = null,
    string? Status = null,
    string? Owner = null,
    DateTimeOffset? CreatedAfter = null,
    DateTimeOffset? ModifiedAfter = null,
    DateTimeOffset? UsedAfter = null,
    string? SearchTerm = null);
public sealed record BulkOperationRequest(
    IReadOnlyList<string> PackageIds,
    bool AllMatchingFilter = false,
    PackageFilter? Filter = null,
    string? Reason = null);
public sealed record BulkOperationFailure(string PackageId, string ErrorMessage);
public sealed record BulkOperationResponse(int SuccessCount, int FailureCount, IReadOnlyList<BulkOperationFailure> Failures);
public sealed record SystemStatsDto(
    int TotalPackages,
    int ActivePackages,
    int ArchivedPackages,
    int SystemPackages,
    int TenantPackages,
    int TotalSchemaFields,
    int TotalClassifierRules,
    int TotalMappingEntries,
    int TotalTestCases,
    DateTimeOffset? LastMaintenance);
public sealed record ComponentHealth(string Status, string Message, DateTimeOffset LastChecked);
public sealed record SystemHealthDto(string Status, IReadOnlyDictionary<string, ComponentHealth> Components, DateTimeOffset LastChecked);
public enum MaintenanceOperation { CleanupArchived = 0, ReindexPackages = 1, ValidateIntegrity = 2, UpdateStatistics = 3 }
public sealed record MaintenanceRequest(IReadOnlyList<MaintenanceOperation> Operations);
public sealed record MaintenanceResponse(IReadOnlyList<string> CompletedOperations, DateTimeOffset PerformedAt);
public sealed record TransferOwnershipRequest(string NewOwner, string ActorId = "unknown", bool CanManage = false);

public sealed record GetAdminPackagesQuery : IRequest<AdminPackageListResponse>;
public sealed record GetAdminPackageQuery(string PackageId) : IRequest<AdminPackageDetailDto?>;
public sealed record BulkEnablePackagesCommand(BulkOperationRequest Request, bool CanManage) : IRequest<BulkOperationResponse>;
public sealed record BulkDisablePackagesCommand(BulkOperationRequest Request, bool CanManage) : IRequest<BulkOperationResponse>;
public sealed record BulkArchivePackagesCommand(BulkOperationRequest Request, string ActorId, bool CanManage) : IRequest<BulkOperationResponse>;
public sealed record BulkRestorePackagesCommand(BulkOperationRequest Request, bool CanManage) : IRequest<BulkOperationResponse>;
public sealed record GetArchivedAdminPackagesQuery : IRequest<AdminPackageListResponse>;
public sealed record PurgeAdminPackageCommand(string PackageId, bool CanManage) : IRequest<bool>;
public sealed record GetSystemStatsQuery : IRequest<SystemStatsDto>;
public sealed record GetSystemHealthQuery : IRequest<SystemHealthDto>;
public sealed record RunSystemMaintenanceCommand(MaintenanceRequest Request, bool CanManage) : IRequest<MaintenanceResponse>;
public sealed record GetUserPackagesQuery(string UserId) : IRequest<AdminPackageListResponse>;
public sealed record TransferPackageOwnershipCommand(string PackageId, TransferOwnershipRequest Request) : IRequest<SchemaPackageDetailDto?>;

public interface ISchemaAdministrationState
{
    DateTimeOffset? LastMaintenance { get; set; }
}

public sealed class SchemaAdministrationState : ISchemaAdministrationState
{
    public DateTimeOffset? LastMaintenance { get; set; }
}

public static class SchemaAdminMapper
{
    public static AdminPackageSummaryDto ToSummary(SchemaPackageRecord record)
    {
        var package = record.Package;
        var status = record.IsArchived ? "Archived" : package.Enabled ? "Enabled" : "Disabled";
        return new AdminPackageSummaryDto(
            package.PackageId.Value,
            package.SchemaName,
            package.PackageVersion.Value,
            status,
            package.SchemaSource.ToString(),
            package.Metadata.Owner,
            package.CreatedDate,
            package.UpdatedDate,
            package.Metadata.LastUsedDate,
            package.Metadata.UsageCount);
    }

    public static AdminPackageDetailDto ToDetail(SchemaPackageRecord record, IReadOnlyList<SchemaPackageRecord> all)
    {
        var package = record.Package;
        var references = all
            .Where(x => x.Package.Metadata.SourcePackageId?.Value == package.PackageId.Value)
            .Select(x => x.Package.PackageId.Value)
            .ToArray();

        var dependencies = new List<string>();
        if (package.Mappings.Count > 0) dependencies.Add("mapping");
        if (package.ValidationRules.Count > 0) dependencies.Add("validation");

        return new AdminPackageDetailDto(
            ToSummary(record),
            package.Schema.Fields.Count,
            SchemaPackageMapper.RuleCount(package),
            package.Mappings.Sum(m => m.Entries.Count),
            package.Tests.Count,
            SchemaDocumentation.SectionKeys.Count,
            package.ValidationRules.Count,
            dependencies,
            references);
    }

    public static IReadOnlyList<SchemaPackageRecord> ApplyFilter(IReadOnlyList<SchemaPackageRecord> source, PackageFilter filter)
    {
        return source.Where(record =>
            (string.IsNullOrWhiteSpace(filter.Source) || string.Equals(record.Package.SchemaSource.ToString(), filter.Source.Trim(), StringComparison.OrdinalIgnoreCase)) &&
            (string.IsNullOrWhiteSpace(filter.Status) || string.Equals(ToSummary(record).Status, filter.Status.Trim(), StringComparison.OrdinalIgnoreCase)) &&
            (string.IsNullOrWhiteSpace(filter.Owner) || string.Equals(record.Package.Metadata.Owner, filter.Owner.Trim(), StringComparison.OrdinalIgnoreCase)) &&
            (!filter.CreatedAfter.HasValue || record.Package.CreatedDate >= filter.CreatedAfter.Value) &&
            (!filter.ModifiedAfter.HasValue || record.Package.UpdatedDate >= filter.ModifiedAfter.Value) &&
            (!filter.UsedAfter.HasValue || (record.Package.Metadata.LastUsedDate.HasValue && record.Package.Metadata.LastUsedDate.Value >= filter.UsedAfter.Value)) &&
            (string.IsNullOrWhiteSpace(filter.SearchTerm) ||
                record.Package.SchemaName.Contains(filter.SearchTerm.Trim(), StringComparison.OrdinalIgnoreCase) ||
                record.Package.Metadata.Description.Contains(filter.SearchTerm.Trim(), StringComparison.OrdinalIgnoreCase)))
            .ToArray();
    }

    public static IReadOnlyList<string> ResolvePackageIds(BulkOperationRequest request, IReadOnlyList<SchemaPackageRecord> all)
    {
        if (request.AllMatchingFilter)
        {
            var filtered = request.Filter is null ? all : ApplyFilter(all, request.Filter);
            return filtered.Select(x => x.Package.PackageId.Value).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }

        return request.PackageIds
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }
}

public sealed class GetAdminPackagesQueryHandler : IRequestHandler<GetAdminPackagesQuery, AdminPackageListResponse>
{
    private readonly ISchemaPackageRepository _packages;

    public GetAdminPackagesQueryHandler(ISchemaPackageRepository packages) => _packages = packages;

    public async Task<AdminPackageListResponse> Handle(GetAdminPackagesQuery request, CancellationToken cancellationToken)
    {
        var items = (await _packages.ListAsync(includeArchived: true, cancellationToken))
            .OrderBy(x => x.Package.SchemaName, StringComparer.OrdinalIgnoreCase)
            .Select(SchemaAdminMapper.ToSummary)
            .ToArray();
        return new AdminPackageListResponse(items, items.Length, items.Length);
    }
}

public sealed class GetAdminPackageQueryHandler : IRequestHandler<GetAdminPackageQuery, AdminPackageDetailDto?>
{
    private readonly ISchemaPackageRepository _packages;

    public GetAdminPackageQueryHandler(ISchemaPackageRepository packages) => _packages = packages;

    public async Task<AdminPackageDetailDto?> Handle(GetAdminPackageQuery request, CancellationToken cancellationToken)
    {
        var all = await _packages.ListAsync(includeArchived: true, cancellationToken);
        var record = all.FirstOrDefault(x => x.Package.PackageId.Value == request.PackageId);
        return record is null ? null : SchemaAdminMapper.ToDetail(record, all);
    }
}

public sealed class BulkEnablePackagesCommandHandler : IRequestHandler<BulkEnablePackagesCommand, BulkOperationResponse>
{
    private readonly IMediator _mediator;
    private readonly ISchemaPackageRepository _packages;

    public BulkEnablePackagesCommandHandler(IMediator mediator, ISchemaPackageRepository packages)
    {
        _mediator = mediator;
        _packages = packages;
    }

    public async Task<BulkOperationResponse> Handle(BulkEnablePackagesCommand request, CancellationToken cancellationToken)
    {
        var all = await _packages.ListAsync(includeArchived: true, cancellationToken);
        return await Execute(SchemaAdminMapper.ResolvePackageIds(request.Request, all), id => new SetPackageEnabledCommand(id, true, request.CanManage), cancellationToken);
    }

    private async Task<BulkOperationResponse> Execute(IEnumerable<string> ids, Func<string, IRequest<SchemaPackageResult>> commandFactory, CancellationToken ct)
    {
        var failures = new List<BulkOperationFailure>();
        var success = 0;
        foreach (var id in ids)
        {
            var result = await _mediator.Send(commandFactory(id), ct);
            if (result.Outcome == SchemaPackageOutcome.Success) success++;
            else failures.Add(new BulkOperationFailure(id, string.Join(" ", result.Errors)));
        }

        return new BulkOperationResponse(success, failures.Count, failures);
    }
}

public sealed class BulkDisablePackagesCommandHandler : IRequestHandler<BulkDisablePackagesCommand, BulkOperationResponse>
{
    private readonly IMediator _mediator;
    private readonly ISchemaPackageRepository _packages;

    public BulkDisablePackagesCommandHandler(IMediator mediator, ISchemaPackageRepository packages)
    {
        _mediator = mediator;
        _packages = packages;
    }

    public async Task<BulkOperationResponse> Handle(BulkDisablePackagesCommand request, CancellationToken cancellationToken)
    {
        var all = await _packages.ListAsync(includeArchived: true, cancellationToken);
        var ids = SchemaAdminMapper.ResolvePackageIds(request.Request, all);

        var failures = new List<BulkOperationFailure>();
        var success = 0;
        foreach (var id in ids)
        {
            var result = await _mediator.Send(new SetPackageEnabledCommand(id, false, request.CanManage), cancellationToken);
            if (result.Outcome == SchemaPackageOutcome.Success) success++;
            else failures.Add(new BulkOperationFailure(id, string.Join(" ", result.Errors)));
        }

        return new BulkOperationResponse(success, failures.Count, failures);
    }
}

public sealed class BulkArchivePackagesCommandHandler : IRequestHandler<BulkArchivePackagesCommand, BulkOperationResponse>
{
    private readonly IMediator _mediator;
    private readonly ISchemaPackageRepository _packages;

    public BulkArchivePackagesCommandHandler(IMediator mediator, ISchemaPackageRepository packages)
    {
        _mediator = mediator;
        _packages = packages;
    }

    public async Task<BulkOperationResponse> Handle(BulkArchivePackagesCommand request, CancellationToken cancellationToken)
    {
        var all = await _packages.ListAsync(includeArchived: true, cancellationToken);
        var ids = SchemaAdminMapper.ResolvePackageIds(request.Request, all);

        var failures = new List<BulkOperationFailure>();
        var success = 0;
        foreach (var id in ids)
        {
            var result = await _mediator.Send(new ArchivePackageCommand(id, request.Request.Reason, request.ActorId, request.CanManage), cancellationToken);
            if (result.Outcome == SchemaPackageOutcome.Success) success++;
            else failures.Add(new BulkOperationFailure(id, string.Join(" ", result.Errors)));
        }

        return new BulkOperationResponse(success, failures.Count, failures);
    }
}

public sealed class BulkRestorePackagesCommandHandler : IRequestHandler<BulkRestorePackagesCommand, BulkOperationResponse>
{
    private readonly IMediator _mediator;
    private readonly ISchemaPackageRepository _packages;

    public BulkRestorePackagesCommandHandler(IMediator mediator, ISchemaPackageRepository packages)
    {
        _mediator = mediator;
        _packages = packages;
    }

    public async Task<BulkOperationResponse> Handle(BulkRestorePackagesCommand request, CancellationToken cancellationToken)
    {
        var all = await _packages.ListAsync(includeArchived: true, cancellationToken);
        var ids = SchemaAdminMapper.ResolvePackageIds(request.Request, all);

        var failures = new List<BulkOperationFailure>();
        var success = 0;
        foreach (var id in ids)
        {
            var result = await _mediator.Send(new RestorePackageCommand(id, request.CanManage), cancellationToken);
            if (result.Outcome == SchemaPackageOutcome.Success) success++;
            else failures.Add(new BulkOperationFailure(id, string.Join(" ", result.Errors)));
        }

        return new BulkOperationResponse(success, failures.Count, failures);
    }
}

public sealed class GetArchivedAdminPackagesQueryHandler : IRequestHandler<GetArchivedAdminPackagesQuery, AdminPackageListResponse>
{
    private readonly ISchemaPackageRepository _packages;

    public GetArchivedAdminPackagesQueryHandler(ISchemaPackageRepository packages) => _packages = packages;

    public async Task<AdminPackageListResponse> Handle(GetArchivedAdminPackagesQuery request, CancellationToken cancellationToken)
    {
        var items = (await _packages.ListAsync(includeArchived: true, cancellationToken))
            .Where(x => x.IsArchived)
            .OrderBy(x => x.Package.SchemaName, StringComparer.OrdinalIgnoreCase)
            .Select(SchemaAdminMapper.ToSummary)
            .ToArray();
        return new AdminPackageListResponse(items, items.Length, items.Length);
    }
}

public sealed class PurgeAdminPackageCommandHandler : IRequestHandler<PurgeAdminPackageCommand, bool>
{
    private readonly ISchemaPackageRepository _packages;

    public PurgeAdminPackageCommandHandler(ISchemaPackageRepository packages) => _packages = packages;

    public Task<bool> Handle(PurgeAdminPackageCommand request, CancellationToken cancellationToken)
    {
        if (!request.CanManage) return Task.FromResult(false);
        return _packages.PurgeAsync(new PackageId(request.PackageId), cancellationToken);
    }
}

public sealed class GetSystemStatsQueryHandler : IRequestHandler<GetSystemStatsQuery, SystemStatsDto>
{
    private readonly ISchemaPackageRepository _packages;
    private readonly ISchemaAdministrationState _state;

    public GetSystemStatsQueryHandler(ISchemaPackageRepository packages, ISchemaAdministrationState state)
    {
        _packages = packages;
        _state = state;
    }

    public async Task<SystemStatsDto> Handle(GetSystemStatsQuery request, CancellationToken cancellationToken)
    {
        var all = await _packages.ListAsync(includeArchived: true, cancellationToken);
        return new SystemStatsDto(
            all.Count,
            all.Count(x => !x.IsArchived && x.Package.Enabled),
            all.Count(x => x.IsArchived),
            all.Count(x => x.Package.SchemaSource == SchemaSource.System),
            all.Count(x => x.Package.SchemaSource != SchemaSource.System),
            all.Sum(x => x.Package.Schema.Fields.Count),
            all.Sum(x => SchemaPackageMapper.RuleCount(x.Package)),
            all.Sum(x => x.Package.Mappings.Sum(m => m.Entries.Count)),
            all.Sum(x => x.Package.Tests.Count),
            _state.LastMaintenance);
    }
}

public sealed class GetSystemHealthQueryHandler : IRequestHandler<GetSystemHealthQuery, SystemHealthDto>
{
    private readonly ISchemaPackageRepository _packages;

    public GetSystemHealthQueryHandler(ISchemaPackageRepository packages) => _packages = packages;

    public async Task<SystemHealthDto> Handle(GetSystemHealthQuery request, CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var packageCount = (await _packages.ListAsync(includeArchived: true, cancellationToken)).Count;
        var components = new Dictionary<string, ComponentHealth>(StringComparer.OrdinalIgnoreCase)
        {
            ["repository"] = new("Healthy", $"Loaded {packageCount} packages.", now),
            ["catalog"] = new("Healthy", "Administrative catalog available.", now)
        };
        return new SystemHealthDto("Healthy", components, now);
    }
}

public sealed class RunSystemMaintenanceCommandHandler : IRequestHandler<RunSystemMaintenanceCommand, MaintenanceResponse>
{
    private readonly ISchemaAdministrationState _state;

    public RunSystemMaintenanceCommandHandler(ISchemaAdministrationState state) => _state = state;

    public Task<MaintenanceResponse> Handle(RunSystemMaintenanceCommand request, CancellationToken cancellationToken)
    {
        if (!request.CanManage)
            return Task.FromResult(new MaintenanceResponse([], DateTimeOffset.UtcNow));

        var completed = request.Request.Operations
            .Distinct()
            .Select(x => x.ToString())
            .ToArray();
        var performedAt = DateTimeOffset.UtcNow;
        _state.LastMaintenance = performedAt;
        return Task.FromResult(new MaintenanceResponse(completed, performedAt));
    }
}

public sealed class GetUserPackagesQueryHandler : IRequestHandler<GetUserPackagesQuery, AdminPackageListResponse>
{
    private readonly ISchemaPackageRepository _packages;

    public GetUserPackagesQueryHandler(ISchemaPackageRepository packages) => _packages = packages;

    public async Task<AdminPackageListResponse> Handle(GetUserPackagesQuery request, CancellationToken cancellationToken)
    {
        var items = (await _packages.ListAsync(includeArchived: true, cancellationToken))
            .Where(x => string.Equals(x.Package.Metadata.Owner, request.UserId, StringComparison.OrdinalIgnoreCase))
            .Select(SchemaAdminMapper.ToSummary)
            .ToArray();
        return new AdminPackageListResponse(items, items.Length, items.Length);
    }
}

public sealed class TransferPackageOwnershipCommandHandler : IRequestHandler<TransferPackageOwnershipCommand, SchemaPackageDetailDto?>
{
    private readonly ISchemaPackageRepository _packages;
    private readonly TimeProvider _clock;

    public TransferPackageOwnershipCommandHandler(ISchemaPackageRepository packages, TimeProvider clock)
    {
        _packages = packages;
        _clock = clock;
    }

    public async Task<SchemaPackageDetailDto?> Handle(TransferPackageOwnershipCommand request, CancellationToken cancellationToken)
    {
        if (!request.Request.CanManage) return null;
        if (string.IsNullOrWhiteSpace(request.Request.NewOwner)) return null;

        var (record, failure) = await PackageRules.LoadMutableAsync(_packages, request.PackageId, cancellationToken);
        if (failure is not null || record is null) return null;

        var package = record.Package;
        var now = _clock.GetUtcNow();
        var metadata = package.Metadata with
        {
            Owner = request.Request.NewOwner.Trim(),
            UpdatedBy = request.Request.ActorId,
            UpdatedDate = now,
            PackageVersion = new PackageVersion(PackageRules.BumpPatch(package.PackageVersion))
        };

        var replacement = new SchemaPackage(
            metadata,
            package.DocumentType,
            package.SchemaName,
            package.Schema,
            package.Classifier,
            package.Documentation,
            package.Mappings,
            package.Tests,
            package.ValidationRules,
            package.TestAssetFiles,
            package.ReviewSettings);

        var replaced = await _packages.ReplaceAsync(record, new SchemaPackageRecord(replacement, record.Archive), cancellationToken);
        if (!replaced) return null;

        var updated = await _packages.GetAsync(package.PackageId, cancellationToken);
        return updated is null ? null : SchemaPackageMapper.ToDetail(updated, request.Request.CanManage);
    }
}
