using BoldIdp.Application.SchemaPackages;
using BoldIdp.Application.SchemaPackages.Catalog;
using BoldIdp.Domain.SchemaPackages;

namespace BoldIdp.Hosting;

/// <summary>Schemas say which fields a type of document has, how it is recognised and which rules its values must follow. A schema package holds the schema with everything that belongs to it.</summary>
public interface IBoldIdpSchemas
{
    /// <summary>All packages, with what the caller may do with each. Permission: Schema.Read.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="includeArchived">Also the deleted ones, which can still be restored.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    Task<SchemaCatalogResponse> ListAsync(BoldIdpCaller caller, bool includeArchived = false, CancellationToken cancellationToken = default);

    /// <summary>One package with all its parts: fields, rules, classifier, mappings, checks, tests and documentation. Its PackageVersion is needed to save a change. Permission: Schema.Read.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="packageId">The package.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such package.</exception>
    Task<SchemaPackageDetailDto> GetAsync(BoldIdpCaller caller, string packageId, CancellationToken cancellationToken = default);

    /// <summary>The checks of the values in a simple form for a web page: for each field whether it is required, and one rule. Checks that do not fit are left out here, and kept when it is saved. Permission: Schema.Read.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="packageId">The package.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such package.</exception>
    Task<ClientValidationDto> GetClientValidationAsync(BoldIdpCaller caller, string packageId, CancellationToken cancellationToken = default);

    /// <summary>The documentation of the package as one Markdown text. Permission: Schema.Read.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="packageId">The package.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such package.</exception>
    Task<string> GetReadmeAsync(BoldIdpCaller caller, string packageId, CancellationToken cancellationToken = default);

    /// <summary>How many documents use the package now. Show it before the package is disabled or deleted. Permission: Schema.Read.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="packageId">The package.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such package.</exception>
    Task<PackageUsage> GetUsageAsync(BoldIdpCaller caller, string packageId, CancellationToken cancellationToken = default);

    /// <summary>The documents that are processed again after a schema changed, and are not finished yet. Permission: Schema.Read.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="schemaName">Only documents of this schema.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    Task<IReadOnlyList<ReprocessingDocument>> ListReprocessingAsync(BoldIdpCaller caller, string? schemaName = null, CancellationToken cancellationToken = default);

    /// <summary>Makes a new, empty package. It is disabled until <see cref="EnableAsync"/>. Permission: Schema.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="request">The name and the kind of document.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpValidationException">A value is wrong or missing.</exception>
    /// <exception cref="BoldIdpConflictException">The name is taken.</exception>
    Task<SchemaPackageDetailDto> CreateAsync(BoldIdpCaller caller, CreateBlankPackageRequest request, CancellationToken cancellationToken = default);

    /// <summary>What saving a changed schema would do, without saving it: which fields change, which destinations follow, and how many documents are processed again. Permission: Schema.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="packageId">The package.</param>
    /// <param name="schema">The changed schema.</param>
    /// <param name="notRenamed">Old field names that were removed, when Bold IDP would take them for a renamed field.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such package.</exception>
    Task<SchemaChangeImpact> PreviewChangeAsync(BoldIdpCaller caller, string packageId, SchemaDefinition schema, IReadOnlyCollection<string>? notRenamed = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Saves one change of a package. The type of <paramref name="change"/> says what changes, for example
    /// <c>new AddSchemaFieldArtifactChange(new AddSchemaFieldRequest(field))</c> for one field,
    /// <c>new SchemaArtifactChange(schema)</c> for the whole schema, or <c>new PackageContentChange(content)</c> for everything at once.
    /// The same exists for classifier, mapping, validation, test case and documentation changes.
    /// When a whole schema or package is saved with other fields, its destinations and the documents under review follow. Permission: Schema.Manage.
    /// </summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="packageId">The package.</param>
    /// <param name="change">What changes. The caller is recorded, whatever name is in the change.</param>
    /// <param name="options">The version that was edited, and what the user confirmed.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such package.</exception>
    /// <exception cref="BoldIdpValidationException">A value is wrong or missing.</exception>
    /// <exception cref="BoldIdpConflictException">The version is old or missing, the state of the package does not allow it, or the change must be confirmed.</exception>
    /// <exception cref="BoldIdpForbiddenException">The package is built in and cannot be changed, or columns are to be renamed and the caller may not change destinations.</exception>
    Task<SavedSchema> SaveAsync(BoldIdpCaller caller, string packageId, PackageArtifactChange change, SaveSchemaOptions options, CancellationToken cancellationToken = default);

    /// <summary>Saves how documents of this type are recognised, in the form a web page edits. Permission: Schema.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="packageId">The package.</param>
    /// <param name="classifier">The keywords, patterns and rules.</param>
    /// <param name="options">The version that was edited.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such package.</exception>
    /// <exception cref="BoldIdpValidationException">A value is wrong or missing.</exception>
    /// <exception cref="BoldIdpConflictException">The version is old or missing, the state of the package does not allow it, or the change must be confirmed.</exception>
    /// <exception cref="BoldIdpForbiddenException">The package is built in and cannot be changed.</exception>
    Task<SavedSchema> SaveClassifierAsync(BoldIdpCaller caller, string packageId, ClassifierDto classifier, SaveSchemaOptions options, CancellationToken cancellationToken = default);

    /// <summary>Copies a package. The copy is disabled until <see cref="EnableAsync"/>. Permission: Schema.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="packageId">The package.</param>
    /// <param name="schemaName">The name of the copy.</param>
    /// <param name="description">What it is for.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such package.</exception>
    /// <exception cref="BoldIdpValidationException">A value is wrong or missing.</exception>
    /// <exception cref="BoldIdpConflictException">The name is taken.</exception>
    Task<SchemaPackageDetailDto> DuplicateAsync(BoldIdpCaller caller, string packageId, string? schemaName = null, string? description = null, CancellationToken cancellationToken = default);

    /// <summary>Copies only the chosen parts of a package. Permission: Schema.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="packageId">The package.</param>
    /// <param name="request">The new name, and which parts to copy.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such package.</exception>
    /// <exception cref="BoldIdpValidationException">A value is wrong or missing.</exception>
    /// <exception cref="BoldIdpConflictException">The name is taken.</exception>
    Task<SchemaPackageDetailDto> DuplicatePartsAsync(BoldIdpCaller caller, string packageId, DuplicatePackageAdvancedRequest request, CancellationToken cancellationToken = default);

    /// <summary>A suggested name and choice of parts for a copy. Permission: Schema.Read.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="packageId">The package.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such package.</exception>
    Task<DuplicationTemplateDto> GetDuplicateTemplateAsync(BoldIdpCaller caller, string packageId, CancellationToken cancellationToken = default);

    /// <summary>Uses the package for new documents. It is checked first. Permission: Schema.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="packageId">The package.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such package.</exception>
    /// <exception cref="BoldIdpValidationException">The package is not complete. The errors say why.</exception>
    /// <exception cref="BoldIdpConflictException">The package is deleted.</exception>
    Task<SchemaPackageDetailDto> EnableAsync(BoldIdpCaller caller, string packageId, CancellationToken cancellationToken = default);

    /// <summary>Stops using the package for new documents. Documents that already use it are finished. Permission: Schema.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="packageId">The package.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such package.</exception>
    /// <exception cref="BoldIdpConflictException">The state of the package does not allow it.</exception>
    Task<SchemaPackageDetailDto> DisableAsync(BoldIdpCaller caller, string packageId, CancellationToken cancellationToken = default);

    /// <summary>Deletes a disabled package. It can be restored with <see cref="RestoreAsync"/>. Permission: Schema.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="packageId">The package.</param>
    /// <param name="reason">Why. It is written into the package.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such package.</exception>
    /// <exception cref="BoldIdpConflictException">The package is still enabled.</exception>
    /// <exception cref="BoldIdpForbiddenException">The package is built in and cannot be changed.</exception>
    Task<SchemaPackageDetailDto> DeleteAsync(BoldIdpCaller caller, string packageId, string? reason = null, CancellationToken cancellationToken = default);

    /// <summary>Brings a deleted package back. It is disabled then. Permission: Schema.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="packageId">The package.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such package.</exception>
    /// <exception cref="BoldIdpConflictException">The package is not deleted, or its name is taken.</exception>
    Task<SchemaPackageDetailDto> RestoreAsync(BoldIdpCaller caller, string packageId, CancellationToken cancellationToken = default);

    /// <summary>Puts a built-in package back to how it was delivered. Permission: Schema.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="packageId">The package.</param>
    /// <param name="confirmBreakingChanges">True when the user accepts that fields are removed or changed.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such package.</exception>
    /// <exception cref="BoldIdpValidationException">A value is wrong or missing.</exception>
    /// <exception cref="BoldIdpConflictException">The version is old or missing, the state of the package does not allow it, or the change must be confirmed.</exception>
    Task<SchemaPackageDetailDto> ResetAsync(BoldIdpCaller caller, string packageId, bool confirmBreakingChanges = false, CancellationToken cancellationToken = default);

    /// <summary>Checks a package without changing it. Permission: Schema.Read.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="packageId">The package.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such package.</exception>
    Task<ValidatePackageResponse> ValidateAsync(BoldIdpCaller caller, string packageId, CancellationToken cancellationToken = default);

    /// <summary>Tries the rules of a schema with given values. Permission: Schema.Read.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="packageId">The package.</param>
    /// <param name="values">The value of each field.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such package.</exception>
    Task<ValidationResult> RunRulesAsync(BoldIdpCaller caller, string packageId, IReadOnlyDictionary<string, string?>? values = null, CancellationToken cancellationToken = default);

    /// <summary>Runs the test cases of a package. Permission: Schema.Read.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="packageId">The package.</param>
    /// <param name="testCaseIds">Only these. Leave it out for all.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such package.</exception>
    Task<RunTestCasesResponse> RunTestsAsync(BoldIdpCaller caller, string packageId, IReadOnlyList<string>? testCaseIds = null, CancellationToken cancellationToken = default);

    /// <summary>The results of the last test run. Permission: Schema.Read.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="packageId">The package.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such package, or its tests never ran.</exception>
    Task<RunTestCasesResponse> GetTestResultsAsync(BoldIdpCaller caller, string packageId, CancellationToken cancellationToken = default);

    /// <summary>The documentation as safe HTML, before it is saved. Permission: Schema.Read.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="packageId">The package.</param>
    /// <param name="sections">The changed sections by name. The others are the saved ones.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such package.</exception>
    /// <exception cref="BoldIdpValidationException">A section is unknown.</exception>
    Task<string> PreviewDocumentationAsync(BoldIdpCaller caller, string packageId, IReadOnlyDictionary<string, string>? sections = null, CancellationToken cancellationToken = default);

    /// <summary>The package as a zip file, for a backup or for another Bold IDP. Permission: Schema.Read.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="packageId">The package.</param>
    /// <param name="parts">Which parts. Leave it out for all.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such package.</exception>
    /// <exception cref="BoldIdpValidationException">This choice of parts is not possible.</exception>
    Task<SchemaFile> ExportAsync(BoldIdpCaller caller, string packageId, ConfigureExportRequest? parts = null, CancellationToken cancellationToken = default);

    /// <summary>What a zip file with these parts would hold, and about how large it is. Permission: Schema.Read.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="packageId">The package.</param>
    /// <param name="parts">Which parts.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such package.</exception>
    Task<ConfigureExportResponse> EstimateExportAsync(BoldIdpCaller caller, string packageId, ConfigureExportRequest parts, CancellationToken cancellationToken = default);

    /// <summary>Whether a zip file with these parts can be made. Permission: Schema.Read.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="packageId">The package.</param>
    /// <param name="parts">Which parts.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such package.</exception>
    Task<ValidateExportResponse> ValidateExportAsync(BoldIdpCaller caller, string packageId, ConfigureExportRequest parts, CancellationToken cancellationToken = default);

    /// <summary>Adds the package in a zip file. It is checked first, and disabled until <see cref="EnableAsync"/>. A name that is used already gets "Copy" added. Permission: Schema.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="zip">The zip file, from <see cref="ExportAsync"/>.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpValidationException">The file or the package in it is wrong. The errors say why.</exception>
    Task<ImportPackageResponse> ImportAsync(BoldIdpCaller caller, Stream zip, CancellationToken cancellationToken = default);

    /// <summary>Checks a zip file without adding the package. Permission: Schema.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="zip">The zip file, from <see cref="ExportAsync"/>.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpValidationException">The file is not a zip, or it is too large.</exception>
    Task<ImportValidationResult> ValidateImportAsync(BoldIdpCaller caller, Stream zip, CancellationToken cancellationToken = default);

    /// <summary>What is in a zip file. Permission: Schema.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="zip">The zip file, from <see cref="ExportAsync"/>.</param>
    /// <param name="fileName">The name of the file.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpValidationException">The file is not a zip, or it is too large.</exception>
    Task<AnalyzeImportResponse> AnalyzeImportAsync(BoldIdpCaller caller, Stream zip, string? fileName = null, CancellationToken cancellationToken = default);

    /// <summary>What adding only some parts of a zip file would do. Permission: Schema.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="zip">The zip file, from <see cref="ExportAsync"/>.</param>
    /// <param name="parts">Which parts.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpValidationException">The file is not a zip, or it is too large.</exception>
    Task<ConfigureImportResponse> ConfigureImportAsync(BoldIdpCaller caller, Stream zip, ConfigureImportRequest parts, CancellationToken cancellationToken = default);

    /// <summary>Which packages a zip file would clash with, and what can be done. Permission: Schema.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="zip">The zip file, from <see cref="ExportAsync"/>.</param>
    /// <param name="choice">The kind of clash, and how it is to be solved.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpValidationException">The file is not a zip, or it is too large.</exception>
    Task<ImportConflictResponse> FindImportConflictsAsync(BoldIdpCaller caller, Stream zip, ResolveConflictRequest choice, CancellationToken cancellationToken = default);

    /// <summary>All packages with their owner and size. Permission: Schema.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    Task<AdminPackageListResponse> ListForAdministrationAsync(BoldIdpCaller caller, CancellationToken cancellationToken = default);

    /// <summary>One package with its owner and size. Permission: Schema.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="packageId">The package.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such package.</exception>
    Task<AdminPackageDetailDto> GetForAdministrationAsync(BoldIdpCaller caller, string packageId, CancellationToken cancellationToken = default);

    /// <summary>The deleted packages, which can still be restored. Permission: Schema.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    Task<AdminPackageListResponse> ListArchivedAsync(BoldIdpCaller caller, CancellationToken cancellationToken = default);

    /// <summary>The packages of one owner. Permission: Schema.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="userId">The owner.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    Task<AdminPackageListResponse> ListOfUserAsync(BoldIdpCaller caller, string userId, CancellationToken cancellationToken = default);

    /// <summary>Enables many packages. Those that fail are listed with the reason. Permission: Schema.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="request">The packages.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    Task<BulkOperationResponse> EnableManyAsync(BoldIdpCaller caller, BulkOperationRequest request, CancellationToken cancellationToken = default);

    /// <summary>Disables many packages. Those that fail are listed with the reason. Permission: Schema.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="request">The packages.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    Task<BulkOperationResponse> DisableManyAsync(BoldIdpCaller caller, BulkOperationRequest request, CancellationToken cancellationToken = default);

    /// <summary>Deletes many packages. They can be restored. Those that fail are listed with the reason. Permission: Schema.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="request">The packages.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    Task<BulkOperationResponse> DeleteManyAsync(BoldIdpCaller caller, BulkOperationRequest request, CancellationToken cancellationToken = default);

    /// <summary>Brings many deleted packages back. Those that fail are listed with the reason. Permission: Schema.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="request">The packages.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    Task<BulkOperationResponse> RestoreManyAsync(BoldIdpCaller caller, BulkOperationRequest request, CancellationToken cancellationToken = default);

    /// <summary>Removes a deleted package for good. This cannot be undone. Permission: Schema.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="packageId">The package.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such package, or it is not deleted.</exception>
    Task PurgeAsync(BoldIdpCaller caller, string packageId, CancellationToken cancellationToken = default);

    /// <summary>Gives a package to another owner. Permission: Schema.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="packageId">The package.</param>
    /// <param name="newOwner">The new owner.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such package.</exception>
    Task<SchemaPackageDetailDto> ChangeOwnerAsync(BoldIdpCaller caller, string packageId, string newOwner, CancellationToken cancellationToken = default);

    /// <summary>How many packages, fields, rules and tests there are. Permission: Schema.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    Task<SystemStatsDto> GetStatisticsAsync(BoldIdpCaller caller, CancellationToken cancellationToken = default);

    /// <summary>Whether the packages are in order. Permission: Schema.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    Task<SystemHealthDto> GetSystemHealthAsync(BoldIdpCaller caller, CancellationToken cancellationToken = default);

    /// <summary>Tidies up the packages. Permission: Schema.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="operations">What to do. <c>CleanupArchived</c> removes deleted packages for good.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    Task<MaintenanceResponse> RunMaintenanceAsync(BoldIdpCaller caller, IReadOnlyList<MaintenanceOperation> operations, CancellationToken cancellationToken = default);
}

/// <summary>How a change of a schema package is saved.</summary>
public sealed record SaveSchemaOptions
{
    /// <summary>The PackageVersion that was edited. When someone else saved in between, or without it, the change is refused.</summary>
    public string? PackageVersion { get; init; }

    /// <summary>True when the user accepts that fields are removed, renamed or get another type. See <see cref="IBoldIdpSchemas.PreviewChangeAsync"/>.</summary>
    public bool ConfirmBreakingChanges { get; init; }

    /// <summary>Old field names that were removed, when Bold IDP would take them for a renamed field. Only for a whole schema or package.</summary>
    public IReadOnlyCollection<string>? NotRenamed { get; init; }

    /// <summary>Database destinations whose columns get the new field names. Also needs Integrations.Manage. Only for a whole schema or package.</summary>
    public IReadOnlyCollection<Guid>? RenameColumnsIn { get; init; }
}

/// <summary>A saved package, and what changed with it.</summary>
/// <param name="Package">The package with its new PackageVersion.</param>
/// <param name="DestinationsUpdated">How many destinations now use the changed fields.</param>
/// <param name="ColumnsNotRenamed">How many database columns could not be renamed.</param>
/// <param name="DocumentsReprocessing">How many documents are processed again.</param>
public sealed record SavedSchema(SchemaPackageDetailDto Package, int DestinationsUpdated, int ColumnsNotRenamed, int DocumentsReprocessing);

/// <summary>A schema package as a file.</summary>
/// <param name="FileName">A suggested name.</param>
/// <param name="Content">The zip file.</param>
public sealed record SchemaFile(string FileName, byte[] Content);
