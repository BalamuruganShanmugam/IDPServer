using System.Security.Claims;
using BoldIdp.Application.EmailIntake;
using BoldIdp.Application.Identity;
using BoldIdp.Domain.SchemaPackages;
using MediatR;

namespace BoldIdp.Application.SchemaPackages.Catalog;

/// <summary>Who changes schemas, and what this person may do.</summary>
/// <param name="ActorId">Written into the packages.</param>
/// <param name="Actor">Written into the record of administrator actions.</param>
/// <param name="CanManage">May change schemas.</param>
/// <param name="CanManageDestinations">May change destinations, and with them the columns of their databases.</param>
public sealed record SchemaCaller(string ActorId, AdminActor Actor, bool CanManage, bool CanManageDestinations)
{
    public static SchemaCaller From(ClaimsPrincipal user)
    {
        var id = user.FindFirstValue(ClaimTypes.NameIdentifier) ?? user.FindFirstValue("sub");
        return new SchemaCaller(
            id ?? "unknown",
            new AdminActor(Guid.TryParse(id, out var g) && g != Guid.Empty ? g : null, user.FindFirstValue(ClaimTypes.Name) ?? "Unknown user"),
            user.HasClaim(SchemaPermissions.ClaimType, SchemaPermissions.Manage),
            user.HasClaim(EmailIntakePermissions.ClaimType, EmailIntakePermissions.Manage));
    }
}

/// <summary>How a change is saved.</summary>
/// <param name="ExpectedVersion">The package version that was edited.</param>
/// <param name="ConfirmBreakingChanges">Accepts removed, renamed or retyped fields.</param>
/// <param name="NotRenamed">Old field paths that are a removal plus a new field rather than a rename.</param>
/// <param name="RenameColumns">Database destinations whose columns are renamed with their fields.</param>
public sealed record SchemaSave(string? ExpectedVersion, bool ConfirmBreakingChanges, IReadOnlyCollection<string>? NotRenamed = null, IReadOnlyCollection<Guid>? RenameColumns = null);

/// <summary>A saved change. <paramref name="Followed"/> is set when fields changed: what else changed with them.</summary>
public sealed record SchemaSaveResult(SchemaPackageResult Result, SchemaChangeOutcome? Followed);

/// <summary>The zip of a package, or why the choice of parts is refused.</summary>
public sealed record SchemaArchive(string FileName, byte[] Content, IReadOnlyList<string>? Errors = null);

/// <summary>Renaming a column changes a destination's database: that needs the permission to manage destinations too.</summary>
public sealed class ColumnRenameNotAllowedException() : Exception("Renaming the columns of a destination needs the permission to manage destinations.");

/// <summary>
/// The changes of schema packages with everything that belongs to them: the record of administrator actions, and the destinations and
/// documents that follow a changed field. Used by the server and by BoldIdp.Hosting, so both do the same.
/// </summary>
public sealed class SchemaPackageEditor
{
    private readonly IMediator _mediator;
    private readonly SchemaChangeService _changes;
    private readonly AdminAuditLog? _audit;

    public SchemaPackageEditor(IMediator mediator, SchemaChangeService changes, AdminAuditLog? audit = null)
    {
        _mediator = mediator;
        _changes = changes;
        _audit = audit;
    }

    public Task<SchemaPackageResult> CreateAsync(CreateBlankPackageRequest request, SchemaCaller caller, CancellationToken ct) =>
        RunAsync(new CreateBlankPackageCommand(request, caller.CanManage), AdminAuditActions.SchemaCreated, null, caller, ct);

    public Task<SchemaPackageResult> DuplicateAsync(string packageId, DuplicatePackageRequest? request, SchemaCaller caller, CancellationToken ct) =>
        RunAsync(new DuplicatePackageCommand(packageId, request, caller.CanManage), AdminAuditActions.SchemaCloned, $"From: {packageId}", caller, ct);

    public Task<SchemaPackageResult> DuplicateAsync(string packageId, DuplicatePackageAdvancedRequest request, SchemaCaller caller, CancellationToken ct) =>
        RunAsync(new DuplicatePackageAdvancedCommand(packageId, request, caller.CanManage), AdminAuditActions.SchemaCloned, $"From: {packageId}", caller, ct);

    public Task<SchemaPackageResult> EnableAsync(string packageId, SchemaCaller caller, CancellationToken ct) =>
        RunAsync(new SetPackageEnabledCommand(packageId, true, caller.CanManage), AdminAuditActions.SchemaPublished, null, caller, ct);

    public Task<SchemaPackageResult> ArchiveAsync(string packageId, string? reason, SchemaCaller caller, CancellationToken ct) =>
        RunAsync(new ArchivePackageCommand(packageId, reason, caller.ActorId, caller.CanManage), AdminAuditActions.SchemaDeleted, null, caller, ct);

    /// <summary>
    /// Saves one change. When a whole schema or package is saved, it is recorded, destination field mappings follow the changed fields,
    /// and the schema's documents under review are processed again.
    /// </summary>
    /// <exception cref="ColumnRenameNotAllowedException">Columns are to be renamed and the caller may not change destinations.</exception>
    public async Task<SchemaSaveResult> SaveAsync(string packageId, PackageArtifactChange change, SchemaSave save, SchemaCaller caller, CancellationToken ct)
    {
        if (save.RenameColumns is { Count: > 0 } && !caller.CanManageDestinations) throw new ColumnRenameNotAllowedException();
        var result = await _mediator.Send(new SaveArtifactCommand(packageId, save.ExpectedVersion, change, caller.CanManage, save.ConfirmBreakingChanges, save.NotRenamed), ct);
        if (result.Outcome != SchemaPackageOutcome.Success || change is not (SchemaArtifactChange or PackageContentChange)) return new SchemaSaveResult(result, null);

        await RecordAsync(AdminAuditActions.SchemaUpdated, result.Package, null, caller, ct);
        if (result.FieldChanges.Count == 0 || result.SchemaName is null) return new SchemaSaveResult(result, null);
        return new SchemaSaveResult(result,
            await _changes.ApplyAsync(result.SchemaName, result.FieldChanges, result.FromSchemaVersion, result.ToSchemaVersion, ct, save.RenameColumns, result.Schema));
    }

    public async Task<ImportPackageResult> ImportAsync(IReadOnlyList<SchemaPackageFile> files, SchemaCaller caller, CancellationToken ct)
    {
        var result = await _mediator.Send(new ImportPackageCommand(files, caller.CanManage), ct);
        if (result.Outcome == ImportOutcome.Imported) await RecordAsync(AdminAuditActions.SchemaCreated, result.Response!.Package, null, caller, ct);
        return result;
    }

    /// <summary>The package as a zip; null when there is no such package.</summary>
    public async Task<SchemaArchive?> ExportAsync(string packageId, ConfigureExportRequest configuration, CancellationToken ct)
    {
        var validation = await _mediator.Send(new ValidateExportQuery(packageId, new ValidateExportRequest(configuration)), ct);
        if (validation is null) return null;
        if (!validation.IsValid) return new SchemaArchive(string.Empty, [], validation.ValidationErrors);

        var export = await _mediator.Send(new ExportPackageQuery(packageId, configuration), ct);
        return export is null ? null : new SchemaArchive(export.FileName, SchemaPackageZip.Write(export.Files, configuration.CompressionLevel));
    }

    private async Task<SchemaPackageResult> RunAsync(IRequest<SchemaPackageResult> command, string action, string? details, SchemaCaller caller, CancellationToken ct)
    {
        var result = await _mediator.Send(command, ct);
        if (result.Outcome == SchemaPackageOutcome.Success) await RecordAsync(action, result.Package, details, caller, ct);
        return result;
    }

    /// <summary>Never throws: the operation already succeeded.</summary>
    private async Task RecordAsync(string action, SchemaPackageDetailDto? package, string? details, SchemaCaller caller, CancellationToken ct)
    {
        if (package is null || _audit is null) return;
        try
        {
            await _audit.WriteAsync(action, caller.Actor, AuditTarget.ForSchema(package.Summary.Id, package.Summary.SchemaName), details, ct);
        }
        catch (Exception)
        {
            // Auditing is best effort for schemas.
        }
    }
}
