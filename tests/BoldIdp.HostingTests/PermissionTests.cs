using System.Reflection;
using BoldIdp.Application.Abstractions;
using BoldIdp.Application.Ai;
using BoldIdp.Application.ApiIntake;
using BoldIdp.Application.Contracts.Integrations;
using BoldIdp.Application.EmailIntake;
using BoldIdp.Application.FolderIntake;
using BoldIdp.Application.Identity;
using BoldIdp.Application.SchemaPackages.Catalog;
using BoldIdp.Application.SftpIntake;
using BoldIdp.Domain.Identity;
using BoldIdp.Domain.SchemaPackages;
using BoldIdp.Hosting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static BoldIdp.HostingTests.Steps;

namespace BoldIdp.HostingTests;

/// <summary>Every library method asks for the permission of its server route, and really checks it (SV-HOSTING AC-4, AC-7).</summary>
public sealed class PermissionTests(ServerFixture server) : IClassFixture<ServerFixture>
{
    private static readonly byte[] NotAPdf = "not a pdf"u8.ToArray();

    private static readonly AdHocDestinationRequest UnknownType = new() { DestinationType = "Fax", ConfigurationJson = "{}" };

    private static readonly SaveAiSettingsRequest NoAi = new(false, "NoSuchProvider", null, null, null, null);

    /// <summary>An account type that is refused before anything leaves the computer.</summary>
    private static readonly OneDriveFetchOptions OneDrive = new()
    {
        DirectoryTenantId = "",
        ClientId = "",
        CredentialPath = "",
        DriveId = "",
        AccountType = "Personal"
    };

    /// <summary>Methods that need a caller but only work when Bold IDP signs users in. UserTests calls them.</summary>
    private static readonly string[] OwnUsersOnly = ["Auth.", "Users."];

    /// <summary>One call of every method that needs a permission or a signed-in caller, on items that do not exist.</summary>
    private static readonly Dictionary<string, Func<IBoldIdpClient, BoldIdpCaller, Task>> Calls = new()
    {
        ["Documents.UploadAsync"] = (idp, c) => idp.Documents.UploadAsync(c, "a.txt", "text/plain", NotAPdf),
        ["Documents.GetStatusAsync"] = (idp, c) => idp.Documents.GetStatusAsync(c, Guid.NewGuid()),
        ["Documents.GetFieldsAsync"] = (idp, c) => idp.Documents.GetFieldsAsync(c, Guid.NewGuid()),
        ["Documents.ExportDataAsync"] = (idp, c) => idp.Documents.ExportDataAsync(c, Guid.NewGuid(), "json"),
        ["Documents.ListAsync"] = (idp, c) => idp.Documents.ListAsync(c),
        ["Documents.GetAsync"] = (idp, c) => idp.Documents.GetAsync(c, Guid.NewGuid()),
        ["Documents.GetRepositoryAsync"] = (idp, c) => idp.Documents.GetRepositoryAsync(c),
        ["Documents.GetHomeAsync"] = (idp, c) => idp.Documents.GetHomeAsync(c),
        ["Documents.GetConfidencesAsync"] = (idp, c) => idp.Documents.GetConfidencesAsync(c, [Guid.NewGuid()]),
        ["Documents.GetRecentAsync"] = (idp, c) => idp.Documents.GetRecentAsync(c),
        ["Documents.GetClassificationAsync"] = (idp, c) => idp.Documents.GetClassificationAsync(c, Guid.NewGuid()),
        ["Documents.ChangeTypeAsync"] = (idp, c) => idp.Documents.ChangeTypeAsync(c, Guid.NewGuid(), "Invoice", "wrong type"),
        ["Documents.GetOcrTextAsync"] = (idp, c) => idp.Documents.GetOcrTextAsync(c, Guid.NewGuid()),
        ["Documents.GetContentInfoAsync"] = (idp, c) => idp.Documents.GetContentInfoAsync(c, Guid.NewGuid()),
        ["Documents.OpenFileAsync"] = (idp, c) => idp.Documents.OpenFileAsync(c, Guid.NewGuid()),
        ["Documents.GetDetailsAsync"] = (idp, c) => idp.Documents.GetDetailsAsync(c, Guid.NewGuid()),
        ["Documents.GetSummaryAsync"] = (idp, c) => idp.Documents.GetSummaryAsync(c, Guid.NewGuid()),
        ["Documents.GetFieldListAsync"] = (idp, c) => idp.Documents.GetFieldListAsync(c, Guid.NewGuid()),
        ["Documents.GetHistoryAsync"] = (idp, c) => idp.Documents.GetHistoryAsync(c, Guid.NewGuid()),
        ["Documents.ExportHistoryAsync"] = (idp, c) => idp.Documents.ExportHistoryAsync(c, Guid.NewGuid(), "csv"),
        ["Documents.ReprocessAsync"] = (idp, c) => idp.Documents.ReprocessAsync(c, Guid.NewGuid()),
        ["Documents.ReprocessManyAsync"] = (idp, c) => idp.Documents.ReprocessManyAsync(c, [Guid.NewGuid()]),
        ["Documents.ReprocessGroupAsync"] = (idp, c) => idp.Documents.ReprocessGroupAsync(c, "failed"),
        ["Documents.CountReprocessGroupAsync"] = (idp, c) => idp.Documents.CountReprocessGroupAsync(c, "failed"),
        ["Documents.DeleteAsync"] = (idp, c) => idp.Documents.DeleteAsync(c, Guid.NewGuid()),
        ["Documents.DeleteManyAsync"] = (idp, c) => idp.Documents.DeleteManyAsync(c, [Guid.NewGuid()]),
        ["Documents.GetViewerMetadataAsync"] = (idp, c) => idp.Documents.GetViewerMetadataAsync(c, Guid.NewGuid()),
        ["Documents.GetViewerWorkspaceAsync"] = (idp, c) => idp.Documents.GetViewerWorkspaceAsync(c, Guid.NewGuid()),
        ["Documents.GetReviewWorkspaceAsync"] = (idp, c) => idp.Documents.GetReviewWorkspaceAsync(c, Guid.NewGuid()),
        ["Documents.GetDashboardSummaryAsync"] = (idp, c) => idp.Documents.GetDashboardSummaryAsync(c),
        ["Documents.GetDashboardAsync"] = (idp, c) => idp.Documents.GetDashboardAsync(c),
        ["Documents.GetJobProgressAsync"] = (idp, c) => idp.Documents.GetJobProgressAsync(c, Guid.NewGuid()),
        ["Reviews.ListAsync"] = (idp, c) => idp.Reviews.ListAsync(c),
        ["Reviews.GetAsync"] = (idp, c) => idp.Reviews.GetAsync(c, Guid.NewGuid()),
        ["Reviews.LockAsync"] = (idp, c) => idp.Reviews.LockAsync(c, Guid.NewGuid()),
        ["Reviews.KeepLockAsync"] = (idp, c) => idp.Reviews.KeepLockAsync(c, Guid.NewGuid(), Guid.NewGuid(), 1),
        ["Reviews.UnlockAsync"] = (idp, c) => idp.Reviews.UnlockAsync(c, Guid.NewGuid(), Guid.NewGuid()),
        ["Reviews.SaveDraftAsync"] = (idp, c) => idp.Reviews.SaveDraftAsync(c, Guid.NewGuid(), new SaveReviewDraft { RowVersion = "AAAAAAAAAAE=" }),
        ["Reviews.ApproveAsync"] = (idp, c) => idp.Reviews.ApproveAsync(c, Guid.NewGuid(), new ApproveReview { RowVersion = "AAAAAAAAAAE=" }),
        ["Reviews.GetStatsAsync"] = (idp, c) => idp.Reviews.GetStatsAsync(c),
        ["Reviews.GetAuditAsync"] = (idp, c) => idp.Reviews.GetAuditAsync(c, Guid.NewGuid()),
        ["Reviews.GetHistoryAsync"] = (idp, c) => idp.Reviews.GetHistoryAsync(c, Guid.NewGuid()),
        ["Reviews.ExportAuditAsync"] = (idp, c) => idp.Reviews.ExportAuditAsync(c, Guid.NewGuid(), "csv"),
        ["Reviews.ValidateAsync"] = (idp, c) => idp.Reviews.ValidateAsync(c, Guid.NewGuid(), []),
        ["Reviews.ChooseSchemaAsync"] = (idp, c) => idp.Reviews.ChooseSchemaAsync(c, Guid.NewGuid(), new ChooseReviewSchema { SchemaName = "Invoice", RowVersion = "AAAAAAAAAAE=" }),
        ["Reviews.RejectAsync"] = (idp, c) => idp.Reviews.RejectAsync(c, Guid.NewGuid(), new RejectReview { Reason = "Duplicate", RowVersion = "AAAAAAAAAAE=" }),
        ["Reviews.ListReviewersAsync"] = (idp, c) => idp.Reviews.ListReviewersAsync(c),
        ["Reviews.AssignAsync"] = (idp, c) => idp.Reviews.AssignAsync(c, Guid.NewGuid(), Guid.NewGuid(), "AAAAAAAAAAE="),
        ["Reviews.ReassignAsync"] = (idp, c) => idp.Reviews.ReassignAsync(c, Guid.NewGuid(), Guid.NewGuid(), "on holiday", "AAAAAAAAAAE="),
        ["Exports.ListAsync"] = (idp, c) => idp.Exports.ListAsync(c),
        ["Exports.GetAsync"] = (idp, c) => idp.Exports.GetAsync(c, Guid.NewGuid()),
        ["Exports.GetHistoryAsync"] = (idp, c) => idp.Exports.GetHistoryAsync(c, Guid.NewGuid()),
        ["Exports.GetAttemptsAsync"] = (idp, c) => idp.Exports.GetAttemptsAsync(c, Guid.NewGuid()),
        ["Exports.GetDocumentStatusAsync"] = (idp, c) => idp.Exports.GetDocumentStatusAsync(c, Guid.NewGuid()),
        ["Exports.GetMonitoringAsync"] = (idp, c) => idp.Exports.GetMonitoringAsync(c),
        ["Exports.ExportDocumentAsync"] = (idp, c) => idp.Exports.ExportDocumentAsync(c, Guid.NewGuid()),
        ["Exports.RetryAsync"] = (idp, c) => idp.Exports.RetryAsync(c, Guid.NewGuid()),
        ["Destinations.ListAsync"] = (idp, c) => idp.Destinations.ListAsync(c),
        ["Destinations.ListByTypeAsync"] = (idp, c) => idp.Destinations.ListByTypeAsync(c, "SFTP"),
        ["Destinations.GetAsync"] = (idp, c) => idp.Destinations.GetAsync(c, Guid.NewGuid()),
        ["Destinations.CreateAsync"] = (idp, c) => idp.Destinations.CreateAsync(c, NewDestination("")),
        ["Destinations.UpdateAsync"] = (idp, c) => idp.Destinations.UpdateAsync(c, Guid.NewGuid(), new UpdateIntegrationDestinationRequest { Version = 1 }),
        ["Destinations.CountWaitingExportsAsync"] = (idp, c) => idp.Destinations.CountWaitingExportsAsync(c, Guid.NewGuid()),
        ["Destinations.DeleteAsync"] = (idp, c) => idp.Destinations.DeleteAsync(c, Guid.NewGuid()),
        ["Destinations.TestAsync"] = (idp, c) => idp.Destinations.TestAsync(c, Guid.NewGuid()),
        ["Destinations.TestUnsavedAsync"] = (idp, c) => idp.Destinations.TestUnsavedAsync(c, UnknownType),
        ["Destinations.SendSampleAsync"] = (idp, c) => idp.Destinations.SendSampleAsync(c, UnknownType),
        ["Destinations.ListPreviewDocumentsAsync"] = (idp, c) => idp.Destinations.ListPreviewDocumentsAsync(c),
        ["Destinations.GetPreviewValuesAsync"] = (idp, c) => idp.Destinations.GetPreviewValuesAsync(c, Guid.NewGuid()),
        ["Destinations.DiscoverColumnsAsync"] = (idp, c) => idp.Destinations.DiscoverColumnsAsync(c, UnknownType),
        ["Destinations.ListTablesAsync"] = (idp, c) => idp.Destinations.ListTablesAsync(c, UnknownType),
        ["Destinations.InspectTablesAsync"] = (idp, c) => idp.Destinations.InspectTablesAsync(c, UnknownType),
        ["Destinations.ListInboxAsync"] = (idp, c) => idp.Destinations.ListInboxAsync(c, Guid.NewGuid()),
        ["Destinations.DeliverAsync"] = (idp, c) => idp.Destinations.DeliverAsync(c, Guid.NewGuid(), [Guid.NewGuid()]),
        ["Destinations.ListTypesAsync"] = (idp, c) => idp.Destinations.ListTypesAsync(c),
        ["Destinations.ListDeliveryModesAsync"] = (idp, c) => idp.Destinations.ListDeliveryModesAsync(c),
        ["EnvironmentVariables.ListAsync"] = (idp, c) => idp.EnvironmentVariables.ListAsync(c),
        ["EnvironmentVariables.SaveAsync"] = (idp, c) => idp.EnvironmentVariables.SaveAsync(c, "not valid", "x"),
        ["EnvironmentVariables.UpdateAsync"] = (idp, c) => idp.EnvironmentVariables.UpdateAsync(c, Guid.NewGuid(), "x"),
        ["EnvironmentVariables.DeleteAsync"] = (idp, c) => idp.EnvironmentVariables.DeleteAsync(c, Guid.NewGuid()),
        ["EmailSources.GetSettingsAsync"] = (idp, c) => idp.EmailSources.GetSettingsAsync(c),
        ["EmailSources.StartSignInAsync"] = (idp, c) => idp.EmailSources.StartSignInAsync(c, "microsoft", "https://app.example.test"),
        ["EmailSources.GetSignInResultAsync"] = (idp, c) => idp.EmailSources.GetSignInResultAsync(c, "unknown"),
        ["EmailSources.ListAsync"] = (idp, c) => idp.EmailSources.ListAsync(c),
        ["EmailSources.GetAsync"] = (idp, c) => idp.EmailSources.GetAsync(c, Guid.NewGuid()),
        ["EmailSources.CreateAsync"] = (idp, c) => idp.EmailSources.CreateAsync(c, new()),
        ["EmailSources.UpdateAsync"] = (idp, c) => idp.EmailSources.UpdateAsync(c, Guid.NewGuid(), new()),
        ["EmailSources.DeleteAsync"] = (idp, c) => idp.EmailSources.DeleteAsync(c, Guid.NewGuid()),
        ["EmailSources.PauseAsync"] = (idp, c) => idp.EmailSources.PauseAsync(c, Guid.NewGuid()),
        ["EmailSources.ResumeAsync"] = (idp, c) => idp.EmailSources.ResumeAsync(c, Guid.NewGuid()),
        ["EmailSources.CheckNowAsync"] = (idp, c) => idp.EmailSources.CheckNowAsync(c, Guid.NewGuid()),
        ["EmailSources.ReconnectAsync"] = (idp, c) => idp.EmailSources.ReconnectAsync(c, Guid.NewGuid()),
        ["EmailSources.TestAsync"] = (idp, c) => idp.EmailSources.TestAsync(c, new()),
        ["EmailSources.ListFoldersAsync"] = (idp, c) => idp.EmailSources.ListFoldersAsync(c, "Fax"),
        ["EmailSources.ListActivityAsync"] = (idp, c) => idp.EmailSources.ListActivityAsync(c),
        ["SftpSources.GetSettingsAsync"] = (idp, c) => idp.SftpSources.GetSettingsAsync(c),
        ["SftpSources.ListAsync"] = (idp, c) => idp.SftpSources.ListAsync(c),
        ["SftpSources.GetAsync"] = (idp, c) => idp.SftpSources.GetAsync(c, Guid.NewGuid()),
        ["SftpSources.CreateAsync"] = (idp, c) => idp.SftpSources.CreateAsync(c, new()),
        ["SftpSources.UpdateAsync"] = (idp, c) => idp.SftpSources.UpdateAsync(c, Guid.NewGuid(), new()),
        ["SftpSources.DeleteAsync"] = (idp, c) => idp.SftpSources.DeleteAsync(c, Guid.NewGuid()),
        ["SftpSources.PauseAsync"] = (idp, c) => idp.SftpSources.PauseAsync(c, Guid.NewGuid()),
        ["SftpSources.ResumeAsync"] = (idp, c) => idp.SftpSources.ResumeAsync(c, Guid.NewGuid()),
        ["SftpSources.CheckNowAsync"] = (idp, c) => idp.SftpSources.CheckNowAsync(c, Guid.NewGuid()),
        ["SftpSources.TestAsync"] = (idp, c) => idp.SftpSources.TestAsync(c, new()),
        ["FolderSources.GetSettingsAsync"] = (idp, c) => idp.FolderSources.GetSettingsAsync(c),
        ["FolderSources.ListAsync"] = (idp, c) => idp.FolderSources.ListAsync(c),
        ["FolderSources.GetAsync"] = (idp, c) => idp.FolderSources.GetAsync(c, Guid.NewGuid()),
        ["FolderSources.CreateAsync"] = (idp, c) => idp.FolderSources.CreateAsync(c, new()),
        ["FolderSources.UpdateAsync"] = (idp, c) => idp.FolderSources.UpdateAsync(c, Guid.NewGuid(), new()),
        ["FolderSources.DeleteAsync"] = (idp, c) => idp.FolderSources.DeleteAsync(c, Guid.NewGuid()),
        ["FolderSources.PauseAsync"] = (idp, c) => idp.FolderSources.PauseAsync(c, Guid.NewGuid()),
        ["FolderSources.ResumeAsync"] = (idp, c) => idp.FolderSources.ResumeAsync(c, Guid.NewGuid()),
        ["FolderSources.CheckNowAsync"] = (idp, c) => idp.FolderSources.CheckNowAsync(c, Guid.NewGuid()),
        ["FolderSources.TestAsync"] = (idp, c) => idp.FolderSources.TestAsync(c, new()),
        ["FolderSources.BrowseAsync"] = (idp, c) => idp.FolderSources.BrowseAsync(c),
        ["ApiSources.GetSettingsAsync"] = (idp, c) => idp.ApiSources.GetSettingsAsync(c),
        ["ApiSources.ListAsync"] = (idp, c) => idp.ApiSources.ListAsync(c),
        ["ApiSources.GetAsync"] = (idp, c) => idp.ApiSources.GetAsync(c, Guid.NewGuid()),
        ["ApiSources.ListRequestsAsync"] = (idp, c) => idp.ApiSources.ListRequestsAsync(c, Guid.NewGuid()),
        ["ApiSources.CreateAsync"] = (idp, c) => idp.ApiSources.CreateAsync(c, new()),
        ["ApiSources.UpdateAsync"] = (idp, c) => idp.ApiSources.UpdateAsync(c, Guid.NewGuid(), new()),
        ["ApiSources.EnableSigningAsync"] = (idp, c) => idp.ApiSources.EnableSigningAsync(c, Guid.NewGuid()),
        ["ApiSources.DisableSigningAsync"] = (idp, c) => idp.ApiSources.DisableSigningAsync(c, Guid.NewGuid()),
        ["ApiSources.RegenerateKeyAsync"] = (idp, c) => idp.ApiSources.RegenerateKeyAsync(c, Guid.NewGuid(), new()),
        ["ApiSources.RevokePreviousKeyAsync"] = (idp, c) => idp.ApiSources.RevokePreviousKeyAsync(c, Guid.NewGuid()),
        ["ApiSources.RegenerateSigningSecretAsync"] = (idp, c) => idp.ApiSources.RegenerateSigningSecretAsync(c, Guid.NewGuid(), new()),
        ["ApiSources.RevokePreviousSigningSecretAsync"] = (idp, c) => idp.ApiSources.RevokePreviousSigningSecretAsync(c, Guid.NewGuid()),
        ["ApiSources.EnableAsync"] = (idp, c) => idp.ApiSources.EnableAsync(c, Guid.NewGuid()),
        ["ApiSources.DisableAsync"] = (idp, c) => idp.ApiSources.DisableAsync(c, Guid.NewGuid()),
        ["ApiSources.DeleteAsync"] = (idp, c) => idp.ApiSources.DeleteAsync(c, Guid.NewGuid()),
        ["OtherSources.ListAsync"] = (idp, c) => idp.OtherSources.ListAsync(c),
        ["OtherSources.ListByTypeAsync"] = (idp, c) => idp.OtherSources.ListByTypeAsync(c, "SharePoint"),
        ["OtherSources.GetAsync"] = (idp, c) => idp.OtherSources.GetAsync(c, Guid.NewGuid()),
        ["OtherSources.CreateAsync"] = (idp, c) => idp.OtherSources.CreateAsync(c, NewSource("")),
        ["OtherSources.UpdateAsync"] = (idp, c) => idp.OtherSources.UpdateAsync(c, Guid.NewGuid(), new UpdateIntegrationSourceRequest { Version = 1 }),
        ["OtherSources.DeleteAsync"] = (idp, c) => idp.OtherSources.DeleteAsync(c, Guid.NewGuid()),
        ["OtherSources.TestAsync"] = (idp, c) => idp.OtherSources.TestAsync(c, Guid.NewGuid()),
        ["OtherSources.ListTypesAsync"] = (idp, c) => idp.OtherSources.ListTypesAsync(c),
        ["OtherSources.ListSignInMethodsAsync"] = (idp, c) => idp.OtherSources.ListSignInMethodsAsync(c),
        ["OtherSources.TestMailboxAsync"] = (idp, c) => idp.OtherSources.TestMailboxAsync(c, new EmailSourceConfig()),
        ["OtherSources.ListMailboxFoldersAsync"] = (idp, c) => idp.OtherSources.ListMailboxFoldersAsync(c, new EmailSourceConfig()),
        ["OtherSources.ActivateEmailAsync"] = (idp, c) => idp.OtherSources.ActivateEmailAsync(c, Guid.NewGuid()),
        ["OtherSources.PauseEmailAsync"] = (idp, c) => idp.OtherSources.PauseEmailAsync(c, Guid.NewGuid()),
        ["OtherSources.CheckEmailNowAsync"] = (idp, c) => idp.OtherSources.CheckEmailNowAsync(c, Guid.NewGuid()),
        ["OtherSources.ListEmailRunsAsync"] = (idp, c) => idp.OtherSources.ListEmailRunsAsync(c, Guid.NewGuid()),
        ["OtherSources.TestOneDriveAsync"] = (idp, c) => idp.OtherSources.TestOneDriveAsync(c, OneDrive),
        ["OtherSources.ListOneDriveFilesAsync"] = (idp, c) => idp.OtherSources.ListOneDriveFilesAsync(c, OneDrive),
        ["Schemas.ListAsync"] = (idp, c) => idp.Schemas.ListAsync(c),
        ["Schemas.GetAsync"] = (idp, c) => idp.Schemas.GetAsync(c, "pkg_missing"),
        ["Schemas.GetClientValidationAsync"] = (idp, c) => idp.Schemas.GetClientValidationAsync(c, "pkg_missing"),
        ["Schemas.GetReadmeAsync"] = (idp, c) => idp.Schemas.GetReadmeAsync(c, "pkg_missing"),
        ["Schemas.GetUsageAsync"] = (idp, c) => idp.Schemas.GetUsageAsync(c, "pkg_missing"),
        ["Schemas.ListReprocessingAsync"] = (idp, c) => idp.Schemas.ListReprocessingAsync(c),
        ["Schemas.CreateAsync"] = (idp, c) => idp.Schemas.CreateAsync(c, new CreateBlankPackageRequest("", null, "Invoice", null)),
        ["Schemas.PreviewChangeAsync"] = (idp, c) => idp.Schemas.PreviewChangeAsync(c, "pkg_missing", new SchemaDefinition("Invoice", "Invoice", [])),
        ["Schemas.SaveAsync"] = (idp, c) => idp.Schemas.SaveAsync(c, "pkg_missing", new ReadmeArtifactChange("x"), new SaveSchemaOptions { PackageVersion = "1.0.0" }),
        ["Schemas.SaveClassifierAsync"] = (idp, c) => idp.Schemas.SaveClassifierAsync(c, "pkg_missing", new ClassifierDto(null, null, null, null, null, null), new SaveSchemaOptions()),
        ["Schemas.DuplicateAsync"] = (idp, c) => idp.Schemas.DuplicateAsync(c, "pkg_missing"),
        ["Schemas.DuplicatePartsAsync"] = (idp, c) => idp.Schemas.DuplicatePartsAsync(c, "pkg_missing", new DuplicatePackageAdvancedRequest("Copy", null, null, null)),
        ["Schemas.GetDuplicateTemplateAsync"] = (idp, c) => idp.Schemas.GetDuplicateTemplateAsync(c, "pkg_missing"),
        ["Schemas.EnableAsync"] = (idp, c) => idp.Schemas.EnableAsync(c, "pkg_missing"),
        ["Schemas.DisableAsync"] = (idp, c) => idp.Schemas.DisableAsync(c, "pkg_missing"),
        ["Schemas.DeleteAsync"] = (idp, c) => idp.Schemas.DeleteAsync(c, "pkg_missing"),
        ["Schemas.RestoreAsync"] = (idp, c) => idp.Schemas.RestoreAsync(c, "pkg_missing"),
        ["Schemas.ResetAsync"] = (idp, c) => idp.Schemas.ResetAsync(c, "pkg_missing"),
        ["Schemas.ValidateAsync"] = (idp, c) => idp.Schemas.ValidateAsync(c, "pkg_missing"),
        ["Schemas.RunRulesAsync"] = (idp, c) => idp.Schemas.RunRulesAsync(c, "pkg_missing"),
        ["Schemas.RunTestsAsync"] = (idp, c) => idp.Schemas.RunTestsAsync(c, "pkg_missing"),
        ["Schemas.GetTestResultsAsync"] = (idp, c) => idp.Schemas.GetTestResultsAsync(c, "pkg_missing"),
        ["Schemas.PreviewDocumentationAsync"] = (idp, c) => idp.Schemas.PreviewDocumentationAsync(c, "pkg_missing"),
        ["Schemas.ExportAsync"] = (idp, c) => idp.Schemas.ExportAsync(c, "pkg_missing"),
        ["Schemas.EstimateExportAsync"] = (idp, c) => idp.Schemas.EstimateExportAsync(c, "pkg_missing", new ConfigureExportRequest()),
        ["Schemas.ValidateExportAsync"] = (idp, c) => idp.Schemas.ValidateExportAsync(c, "pkg_missing", new ConfigureExportRequest()),
        ["Schemas.ImportAsync"] = (idp, c) => idp.Schemas.ImportAsync(c, new MemoryStream()),
        ["Schemas.ValidateImportAsync"] = (idp, c) => idp.Schemas.ValidateImportAsync(c, new MemoryStream()),
        ["Schemas.AnalyzeImportAsync"] = (idp, c) => idp.Schemas.AnalyzeImportAsync(c, new MemoryStream()),
        ["Schemas.ConfigureImportAsync"] = (idp, c) => idp.Schemas.ConfigureImportAsync(c, new MemoryStream(), new ConfigureImportRequest()),
        ["Schemas.FindImportConflictsAsync"] = (idp, c) => idp.Schemas.FindImportConflictsAsync(c, new MemoryStream(), new ResolveConflictRequest(ConflictType.PackageIdExists, ConflictResolution.UseExisting)),
        ["Schemas.ListForAdministrationAsync"] = (idp, c) => idp.Schemas.ListForAdministrationAsync(c),
        ["Schemas.GetForAdministrationAsync"] = (idp, c) => idp.Schemas.GetForAdministrationAsync(c, "pkg_missing"),
        ["Schemas.ListArchivedAsync"] = (idp, c) => idp.Schemas.ListArchivedAsync(c),
        ["Schemas.ListOfUserAsync"] = (idp, c) => idp.Schemas.ListOfUserAsync(c, "x"),
        ["Schemas.EnableManyAsync"] = (idp, c) => idp.Schemas.EnableManyAsync(c, new BulkOperationRequest([])),
        ["Schemas.DisableManyAsync"] = (idp, c) => idp.Schemas.DisableManyAsync(c, new BulkOperationRequest([])),
        ["Schemas.DeleteManyAsync"] = (idp, c) => idp.Schemas.DeleteManyAsync(c, new BulkOperationRequest([])),
        ["Schemas.RestoreManyAsync"] = (idp, c) => idp.Schemas.RestoreManyAsync(c, new BulkOperationRequest([])),
        ["Schemas.PurgeAsync"] = (idp, c) => idp.Schemas.PurgeAsync(c, "pkg_missing"),
        ["Schemas.ChangeOwnerAsync"] = (idp, c) => idp.Schemas.ChangeOwnerAsync(c, "pkg_missing", "x"),
        ["Schemas.GetStatisticsAsync"] = (idp, c) => idp.Schemas.GetStatisticsAsync(c),
        ["Schemas.GetSystemHealthAsync"] = (idp, c) => idp.Schemas.GetSystemHealthAsync(c),
        ["Schemas.RunMaintenanceAsync"] = (idp, c) => idp.Schemas.RunMaintenanceAsync(c, []),
        ["Ai.GetSettingsAsync"] = (idp, c) => idp.Ai.GetSettingsAsync(c),
        ["Ai.SaveSettingsAsync"] = (idp, c) => idp.Ai.SaveSettingsAsync(c, NoAi),
        ["Ai.TestSettingsAsync"] = (idp, c) => idp.Ai.TestSettingsAsync(c, NoAi),
        ["Ai.GetUsageAsync"] = (idp, c) => idp.Ai.GetUsageAsync(c),
        ["Monitoring.GetSummaryAsync"] = (idp, c) => idp.Monitoring.GetSummaryAsync(c),
        ["Monitoring.GetTimeseriesAsync"] = (idp, c) => idp.Monitoring.GetTimeseriesAsync(c),
        ["Monitoring.GetCorrectionsAsync"] = (idp, c) => idp.Monitoring.GetCorrectionsAsync(c),
        ["Monitoring.GetSourceSharesAsync"] = (idp, c) => idp.Monitoring.GetSourceSharesAsync(c),
        ["Monitoring.GetPipelineAsync"] = (idp, c) => idp.Monitoring.GetPipelineAsync(c),
        ["Monitoring.GetOverviewAsync"] = (idp, c) => idp.Monitoring.GetOverviewAsync(c),
        ["Monitoring.GetSchemaHealthAsync"] = (idp, c) => idp.Monitoring.GetSchemaHealthAsync(c),
        ["Monitoring.GetErrorsAsync"] = (idp, c) => idp.Monitoring.GetErrorsAsync(c),
        ["Monitoring.ExportErrorsAsync"] = (idp, c) => idp.Monitoring.ExportErrorsAsync(c),
        ["AdminAudit.ListAsync"] = (idp, c) => idp.AdminAudit.ListAsync(c),
    };

    private static IEnumerable<string> PublicMethods() => typeof(IBoldIdpClient).GetProperties()
        .SelectMany(group => group.PropertyType.GetMethods().Select(m => $"{group.Name}.{m.Name}"));

    [Fact]
    public void Every_public_method_is_listed_with_its_server_route()
    {
        var methods = PublicMethods().Order(StringComparer.Ordinal).ToArray();

        Assert.Equal(methods, Operations.All.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(methods.Where(m => Operations.All[m].NeedsCaller && !OwnUsersOnly.Any(o => m.StartsWith(o, StringComparison.Ordinal))), Calls.Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Every_method_asks_for_the_same_permission_as_its_server_route()
    {
        var endpoints = server.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToArray();

        foreach (var (name, operation) in Operations.All)
        {
            // A route without a method of its own, as the health route, counts as every method.
            var endpoint = Assert.Single(endpoints, e =>
                string.Equals("/" + e.RoutePattern.RawText!.TrimStart('/'), operation.Route, StringComparison.OrdinalIgnoreCase)
                && e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods.Contains(operation.HttpMethod) != false);
            var policies = endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>().Select(a => a.Policy).OfType<string>().Distinct().ToArray();
            var open = endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null;

            Assert.True(open == !operation.NeedsCaller, $"{name}: the server route is {(open ? "open" : "closed")}.");
            Assert.True(policies.SequenceEqual(operation.Permissions),
                $"{name} asks for '{string.Join(", ", operation.Permissions)}', the server route for '{string.Join(", ", policies)}'.");
        }
    }

    [Fact]
    public async Task Each_role_can_call_exactly_the_methods_its_permissions_allow()
    {
        await using var app = await TestApp.StartAsync();

        foreach (var role in UserRoles.DisplayOrder)
        {
            var caller = TestApp.Caller(BoldIdpRole.Parse(role.ToString()));
            var permissions = RolePermissionMap.PermissionsFor([role]);
            foreach (var (name, call) in Calls)
            {
                var error = await Record.ExceptionAsync(() => call(app.Idp, caller));
                var operation = Operations.All[name];
                var allowed = operation.Permissions.All(permissions.Contains)
                    && (!operation.NeedsDownload || role is UserRole.TenantAdmin or UserRole.ManualReviewOperator or UserRole.ProcessingSupervisor);

                Assert.True(allowed != error is BoldIdpForbiddenException, $"{role} calling {name}: {error?.GetType().Name ?? "no error"}: {error?.Message}");
                Assert.True(error is null or BoldIdpException, $"{role} calling {name}: {error}");
            }
        }
    }

    [Fact]
    public void Only_the_types_meant_for_the_app_are_public_and_the_library_does_not_reference_the_server()
    {
        var library = typeof(IBoldIdpClient).Assembly;

        Assert.DoesNotContain(library.GetReferencedAssemblies(), a => a.Name == "BoldIdp.Api");
        Assert.DoesNotContain(library.GetExportedTypes().SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            .SelectMany(m => m.GetParameters().Select(p => p.ParameterType).Append(m.ReturnType)), t => t.Namespace?.StartsWith("MediatR", StringComparison.Ordinal) == true);
    }
}
