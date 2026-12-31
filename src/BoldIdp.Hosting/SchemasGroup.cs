using BoldIdp.Application.SchemaPackages;
using BoldIdp.Application.SchemaPackages.Catalog;
using BoldIdp.Domain.SchemaPackages;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace BoldIdp.Hosting;

internal sealed class SchemasGroup(BoldIdpRuntime runtime) : Group(runtime, nameof(IBoldIdpClient.Schemas)), IBoldIdpSchemas
{
    public Task<SchemaCatalogResponse> ListAsync(BoldIdpCaller caller, bool includeArchived = false, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => SendAsync(call, new GetSchemaCatalogQuery(SchemaCaller.From(call.Principal).CanManage, includeArchived)), cancellationToken);

    public Task<SchemaPackageDetailDto> GetAsync(BoldIdpCaller caller, string packageId, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => FindAsync(call, packageId), cancellationToken);

    public Task<ClientValidationDto> GetClientValidationAsync(BoldIdpCaller caller, string packageId, CancellationToken cancellationToken = default) =>
        RunAsync(caller, async call =>
        {
            var package = await FindAsync(call, packageId);
            return ClientValidationTranslator.ToClient(package.ValidationRules, package.ReviewSettings ?? ReviewSettingsDefinition.Default);
        }, cancellationToken);

    public Task<string> GetReadmeAsync(BoldIdpCaller caller, string packageId, CancellationToken cancellationToken = default) =>
        RunAsync(caller, async call => (await FindAsync(call, packageId)).Documentation.ToMarkdown(), cancellationToken);

    public Task<PackageUsage> GetUsageAsync(BoldIdpCaller caller, string packageId, CancellationToken cancellationToken = default) =>
        RunAsync(caller, async call => await call.Services.GetRequiredService<SchemaChangeService>().UsageAsync(packageId, call.CancellationToken) ?? throw NoPackage(), cancellationToken);

    public Task<IReadOnlyList<ReprocessingDocument>> ListReprocessingAsync(BoldIdpCaller caller, string? schemaName = null, CancellationToken cancellationToken = default) =>
        RunAsync<IReadOnlyList<ReprocessingDocument>>(caller, call => call.Services.GetRequiredService<SchemaChangeService>().ReprocessingAsync(string.IsNullOrWhiteSpace(schemaName) ? null : schemaName, call.CancellationToken), cancellationToken);

    public Task<SchemaPackageDetailDto> CreateAsync(BoldIdpCaller caller, CreateBlankPackageRequest request, CancellationToken cancellationToken = default) =>
        RunAsync(caller, async call => Done(await Editor(call).CreateAsync(Given(request), SchemaCaller.From(call.Principal), call.CancellationToken)), cancellationToken);

    public Task<SchemaChangeImpact> PreviewChangeAsync(BoldIdpCaller caller, string packageId, SchemaDefinition schema, IReadOnlyCollection<string>? notRenamed = null, CancellationToken cancellationToken = default) =>
        RunAsync(caller, async call => await call.Services.GetRequiredService<SchemaChangeService>().PreviewAsync(packageId, Given(schema), notRenamed ?? [], call.CancellationToken, SchemaCaller.From(call.Principal).CanManageDestinations) ?? throw NoPackage(), cancellationToken);

    public Task<SavedSchema> SaveAsync(BoldIdpCaller caller, string packageId, PackageArtifactChange change, SaveSchemaOptions options, CancellationToken cancellationToken = default) =>
        RunAsync(caller, async call =>
        {
            var o = Given(options);
            var who = SchemaCaller.From(call.Principal);
            var saved = await Editor(call).SaveAsync(packageId, Recorded(Given(change), who.ActorId), new SchemaSave(o.PackageVersion, o.ConfirmBreakingChanges, o.NotRenamed, o.RenameColumnsIn), who, call.CancellationToken);
            return new SavedSchema(Done(saved.Result), saved.Followed?.DestinationsUpdated ?? 0, saved.Followed?.ColumnRenamesFailed ?? 0, saved.Followed?.DocumentsReprocessing ?? 0);
        }, cancellationToken);

    public Task<SavedSchema> SaveClassifierAsync(BoldIdpCaller caller, string packageId, ClassifierDto classifier, SaveSchemaOptions options, CancellationToken cancellationToken = default) =>
        RunAsync(caller, async call =>
        {
            var (definition, errors) = ClassifierDtoMapper.ToDefinition(Given(classifier));
            if (definition is null) throw Refused(errors);
            var saved = await Editor(call).SaveAsync(packageId, new ClassifierArtifactChange(definition), new SchemaSave(Given(options).PackageVersion, options.ConfirmBreakingChanges), SchemaCaller.From(call.Principal), call.CancellationToken);
            return new SavedSchema(Done(saved.Result), 0, 0, 0);
        }, cancellationToken);

    public Task<SchemaPackageDetailDto> DuplicateAsync(BoldIdpCaller caller, string packageId, string? schemaName = null, string? description = null, CancellationToken cancellationToken = default) =>
        RunAsync(caller, async call => Done(await Editor(call).DuplicateAsync(packageId, new DuplicatePackageRequest(schemaName, description), SchemaCaller.From(call.Principal), call.CancellationToken)), cancellationToken);

    public Task<SchemaPackageDetailDto> DuplicatePartsAsync(BoldIdpCaller caller, string packageId, DuplicatePackageAdvancedRequest request, CancellationToken cancellationToken = default) =>
        RunAsync(caller, async call => Done(await Editor(call).DuplicateAsync(packageId, Given(request), SchemaCaller.From(call.Principal), call.CancellationToken)), cancellationToken);

    public Task<DuplicationTemplateDto> GetDuplicateTemplateAsync(BoldIdpCaller caller, string packageId, CancellationToken cancellationToken = default) =>
        RunAsync(caller, async call => await SendAsync(call, new GetDuplicateTemplateQuery(packageId)) ?? throw NoPackage(), cancellationToken);

    public Task<SchemaPackageDetailDto> EnableAsync(BoldIdpCaller caller, string packageId, CancellationToken cancellationToken = default) =>
        RunAsync(caller, async call => Done(await Editor(call).EnableAsync(packageId, SchemaCaller.From(call.Principal), call.CancellationToken)), cancellationToken);

    public Task<SchemaPackageDetailDto> DisableAsync(BoldIdpCaller caller, string packageId, CancellationToken cancellationToken = default) =>
        RunAsync(caller, async call => Done(await SendAsync(call, new SetPackageEnabledCommand(packageId, false, SchemaCaller.From(call.Principal).CanManage))), cancellationToken);

    public Task<SchemaPackageDetailDto> DeleteAsync(BoldIdpCaller caller, string packageId, string? reason = null, CancellationToken cancellationToken = default) =>
        RunAsync(caller, async call => Done(await Editor(call).ArchiveAsync(packageId, reason, SchemaCaller.From(call.Principal), call.CancellationToken)), cancellationToken);

    public Task<SchemaPackageDetailDto> RestoreAsync(BoldIdpCaller caller, string packageId, CancellationToken cancellationToken = default) =>
        RunAsync(caller, async call => Done(await SendAsync(call, new RestorePackageCommand(packageId, SchemaCaller.From(call.Principal).CanManage))), cancellationToken);

    public Task<SchemaPackageDetailDto> ResetAsync(BoldIdpCaller caller, string packageId, bool confirmBreakingChanges = false, CancellationToken cancellationToken = default) =>
        RunAsync(caller, async call => Done(await SendAsync(call, new ResetPackageCommand(packageId, SchemaCaller.From(call.Principal).CanManage, confirmBreakingChanges))), cancellationToken);

    public Task<ValidatePackageResponse> ValidateAsync(BoldIdpCaller caller, string packageId, CancellationToken cancellationToken = default) =>
        RunAsync(caller, async call => await SendAsync(call, new ValidatePackageQuery(packageId)) ?? throw NoPackage(), cancellationToken);

    public Task<ValidationResult> RunRulesAsync(BoldIdpCaller caller, string packageId, IReadOnlyDictionary<string, string?>? values = null, CancellationToken cancellationToken = default) =>
        RunAsync(caller, async call => await SendAsync(call, new ExecuteSchemaRulesQuery(packageId, new ExecuteSchemaRulesRequest(values), UserName(call))) ?? throw NoPackage(), cancellationToken);

    public Task<RunTestCasesResponse> RunTestsAsync(BoldIdpCaller caller, string packageId, IReadOnlyList<string>? testCaseIds = null, CancellationToken cancellationToken = default) =>
        RunAsync(caller, async call => await SendAsync(call, new RunTestCasesQuery(packageId, new RunTestCasesRequest(testCaseIds), SchemaCaller.From(call.Principal).CanManage)) ?? throw NoPackage(), cancellationToken);

    public Task<RunTestCasesResponse> GetTestResultsAsync(BoldIdpCaller caller, string packageId, CancellationToken cancellationToken = default) =>
        RunAsync(caller, async call => await SendAsync(call, new GetTestResultsQuery(packageId, SchemaCaller.From(call.Principal).CanManage)) ?? throw NoPackage(), cancellationToken);

    public Task<string> PreviewDocumentationAsync(BoldIdpCaller caller, string packageId, IReadOnlyDictionary<string, string>? sections = null, CancellationToken cancellationToken = default) =>
        RunAsync(caller, async call =>
        {
            try
            {
                var preview = await SendAsync(call, new DocumentationPreviewQuery(packageId, new DocumentationPreviewRequest(sections), SchemaCaller.From(call.Principal).CanManage));
                return (preview ?? throw NoPackage()).Html;
            }
            catch (ArgumentException e)
            {
                throw Invalid(nameof(sections), e.Message);
            }
        }, cancellationToken);

    public Task<SchemaFile> ExportAsync(BoldIdpCaller caller, string packageId, ConfigureExportRequest? parts = null, CancellationToken cancellationToken = default) =>
        RunAsync(caller, async call =>
        {
            var zip = await Editor(call).ExportAsync(packageId, parts ?? new ConfigureExportRequest(), call.CancellationToken) ?? throw NoPackage();
            return zip.Errors is null ? new SchemaFile(zip.FileName, zip.Content) : throw Refused(zip.Errors);
        }, cancellationToken);

    public Task<ConfigureExportResponse> EstimateExportAsync(BoldIdpCaller caller, string packageId, ConfigureExportRequest parts, CancellationToken cancellationToken = default) =>
        RunAsync(caller, async call => await SendAsync(call, new ConfigureExportQuery(packageId, Given(parts))) ?? throw NoPackage(), cancellationToken);

    public Task<ValidateExportResponse> ValidateExportAsync(BoldIdpCaller caller, string packageId, ConfigureExportRequest parts, CancellationToken cancellationToken = default) =>
        RunAsync(caller, async call => await SendAsync(call, new ValidateExportQuery(packageId, new ValidateExportRequest(Given(parts)))) ?? throw NoPackage(), cancellationToken);

    public Task<ImportPackageResponse> ImportAsync(BoldIdpCaller caller, Stream zip, CancellationToken cancellationToken = default) =>
        RunAsync(caller, async call =>
        {
            var result = await Editor(call).ImportAsync(await FilesAsync(call, zip), SchemaCaller.From(call.Principal), call.CancellationToken);
            return result.Outcome switch
            {
                ImportOutcome.Imported => result.Response!,
                ImportOutcome.Conflict => throw new BoldIdpConflictException(string.Join(' ', result.Errors)),
                _ => throw Refused(result.Errors)
            };
        }, cancellationToken);

    public Task<ImportValidationResult> ValidateImportAsync(BoldIdpCaller caller, Stream zip, CancellationToken cancellationToken = default) =>
        RunAsync(caller, async call => await SendAsync(call, new ValidateImportQuery(await FilesAsync(call, zip))), cancellationToken);

    public Task<AnalyzeImportResponse> AnalyzeImportAsync(BoldIdpCaller caller, Stream zip, string? fileName = null, CancellationToken cancellationToken = default) =>
        RunAsync(caller, async call => await SendAsync(call, new AnalyzeImportQuery(new AnalyzeImportRequest(await FilesAsync(call, zip), fileName))), cancellationToken);

    public Task<ConfigureImportResponse> ConfigureImportAsync(BoldIdpCaller caller, Stream zip, ConfigureImportRequest parts, CancellationToken cancellationToken = default) =>
        RunAsync(caller, async call => await SendAsync(call, new ConfigureImportQuery(new ConfigureImportPackageRequest(Given(parts), await FilesAsync(call, zip)))), cancellationToken);

    public Task<ImportConflictResponse> FindImportConflictsAsync(BoldIdpCaller caller, Stream zip, ResolveConflictRequest choice, CancellationToken cancellationToken = default) =>
        RunAsync(caller, async call => await SendAsync(call, new ResolveImportConflictsQuery(await FilesAsync(call, zip), Given(choice))), cancellationToken);

    public Task<AdminPackageListResponse> ListForAdministrationAsync(BoldIdpCaller caller, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => SendAsync(call, new GetAdminPackagesQuery()), cancellationToken);

    public Task<AdminPackageDetailDto> GetForAdministrationAsync(BoldIdpCaller caller, string packageId, CancellationToken cancellationToken = default) =>
        RunAsync(caller, async call => await SendAsync(call, new GetAdminPackageQuery(packageId)) ?? throw NoPackage(), cancellationToken);

    public Task<AdminPackageListResponse> ListArchivedAsync(BoldIdpCaller caller, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => SendAsync(call, new GetArchivedAdminPackagesQuery()), cancellationToken);

    public Task<AdminPackageListResponse> ListOfUserAsync(BoldIdpCaller caller, string userId, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => SendAsync(call, new GetUserPackagesQuery(userId)), cancellationToken);

    public Task<BulkOperationResponse> EnableManyAsync(BoldIdpCaller caller, BulkOperationRequest request, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => SendAsync(call, new BulkEnablePackagesCommand(Given(request), SchemaCaller.From(call.Principal).CanManage)), cancellationToken);

    public Task<BulkOperationResponse> DisableManyAsync(BoldIdpCaller caller, BulkOperationRequest request, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => SendAsync(call, new BulkDisablePackagesCommand(Given(request), SchemaCaller.From(call.Principal).CanManage)), cancellationToken);

    public Task<BulkOperationResponse> DeleteManyAsync(BoldIdpCaller caller, BulkOperationRequest request, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => SendAsync(call, new BulkArchivePackagesCommand(Given(request), SchemaCaller.From(call.Principal).ActorId, SchemaCaller.From(call.Principal).CanManage)), cancellationToken);

    public Task<BulkOperationResponse> RestoreManyAsync(BoldIdpCaller caller, BulkOperationRequest request, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => SendAsync(call, new BulkRestorePackagesCommand(Given(request), SchemaCaller.From(call.Principal).CanManage)), cancellationToken);

    public Task PurgeAsync(BoldIdpCaller caller, string packageId, CancellationToken cancellationToken = default) =>
        RunAsync(caller, async call =>
        {
            if (!await SendAsync(call, new PurgeAdminPackageCommand(packageId, SchemaCaller.From(call.Principal).CanManage))) throw NoPackage();
            return true;
        }, cancellationToken);

    public Task<SchemaPackageDetailDto> ChangeOwnerAsync(BoldIdpCaller caller, string packageId, string newOwner, CancellationToken cancellationToken = default) =>
        RunAsync(caller, async call => await SendAsync(call, new TransferPackageOwnershipCommand(packageId, new TransferOwnershipRequest(newOwner, SchemaCaller.From(call.Principal).ActorId, SchemaCaller.From(call.Principal).CanManage))) ?? throw NoPackage(), cancellationToken);

    public Task<SystemStatsDto> GetStatisticsAsync(BoldIdpCaller caller, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => SendAsync(call, new GetSystemStatsQuery()), cancellationToken);

    public Task<SystemHealthDto> GetSystemHealthAsync(BoldIdpCaller caller, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => SendAsync(call, new GetSystemHealthQuery()), cancellationToken);

    public Task<MaintenanceResponse> RunMaintenanceAsync(BoldIdpCaller caller, IReadOnlyList<MaintenanceOperation> operations, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => SendAsync(call, new RunSystemMaintenanceCommand(new MaintenanceRequest(Given(operations)), SchemaCaller.From(call.Principal).CanManage)), cancellationToken);

    private static SchemaPackageEditor Editor(Call call) => call.Services.GetRequiredService<SchemaPackageEditor>();

    private static async Task<SchemaPackageDetailDto> FindAsync(Call call, string packageId) =>
        await SendAsync(call, new GetSchemaPackageQuery(packageId, SchemaCaller.From(call.Principal).CanManage)) ?? throw NoPackage();

    /// <summary>The changes that carry a name or a time get the real ones, as in the server.</summary>
    private static PackageArtifactChange Recorded(PackageArtifactChange change, string actorId) => change switch
    {
        DocumentationArtifactChange c => c with { ActorId = actorId },
        UpdateDocumentationSectionArtifactChange c => SchemaDocumentation.TryParseSection(c.Section, out _)
            ? c with { ActorId = actorId }
            : throw Invalid(nameof(c.Section), $"Unknown documentation section '{c.Section}'."),
        UploadTestAssetFileArtifactChange c => c with { UploadedAt = DateTimeOffset.UtcNow },
        _ => change
    };

    private static SchemaPackageDetailDto Done(SchemaPackageResult result)
    {
        var message = string.Join(' ', result.Errors);
        return result.Outcome switch
        {
            SchemaPackageOutcome.Success => result.Package!,
            SchemaPackageOutcome.NotFound => throw NoPackage(),
            SchemaPackageOutcome.Immutable => throw new BoldIdpForbiddenException(message),
            SchemaPackageOutcome.Archived or SchemaPackageOutcome.Conflict or SchemaPackageOutcome.BreakingChange
                or SchemaPackageOutcome.PreconditionRequired or SchemaPackageOutcome.VersionMismatch => throw new BoldIdpConflictException(message),
            _ => throw Refused(result.Errors)
        };
    }

    /// <summary>The files in the zip, read with the limits of the server's upload.</summary>
    private static async Task<IReadOnlyList<SchemaPackageFile>> FilesAsync(Call call, Stream zip)
    {
        ArgumentNullException.ThrowIfNull(zip);
        var limits = call.Services.GetRequiredService<IOptions<SchemaPackageValidationOptions>>().Value;
        using var copy = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = await zip.ReadAsync(buffer, call.CancellationToken)) > 0)
        {
            if (copy.Length + read > limits.MaxPackageSizeBytes * 2) throw Invalid(nameof(zip), "The archive is too large.");
            copy.Write(buffer, 0, read);
        }

        copy.Position = 0;
        var (files, error) = SchemaPackageZip.Read(copy, limits);
        return files is { Count: > 0 } ? files : throw Invalid(nameof(zip), error ?? "A package file set is required.");
    }

    private static BoldIdpNotFoundException NoPackage() => new("The schema package was not found.");

    private static BoldIdpValidationException Refused(IReadOnlyList<string> errors) =>
        new(string.Join(' ', errors), errors.Select(e => new BoldIdpFieldError("package", e)).ToArray());
}
