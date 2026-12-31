using System.Text.Json;
using BoldIdp.Application.Contracts.Integrations;
using BoldIdp.Application.Reviews.Contracts;
using BoldIdp.Application.Reviews.Workspace;
using BoldIdp.Domain.Integrations;
using BoldIdp.Domain.Reviews;
using BoldIdp.Hosting;
using BoldIdp.IntegrationTests;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BoldIdp.HostingTests;

/// <summary>What the tests do again and again: upload an invoice, review it, wait for the background work.</summary>
internal static class Steps
{
    /// <summary>An invoice without a date and a total, so that a person has to fill them in.</summary>
    public static readonly byte[] Invoice = SamplePdf.WithText("INVOICE\nInvoice Number: INV-2041\nVendor Name: Contoso Ltd");

    public static async Task<Guid> UploadAsync(TestApp app, BoldIdpCaller caller)
    {
        var uploaded = await app.Idp.Documents.UploadAsync(caller, "invoice.pdf", "application/pdf", Invoice);
        await WaitForAsync(async () => Finished((await app.Idp.Documents.GetStatusAsync(caller, uploaded.DocumentId)).DocumentStatus));
        return uploaded.DocumentId;
    }

    /// <summary>What a review page does: lock, confirm or fill every field that still needs a person, save, approve.</summary>
    public static async Task ApproveAsync(TestApp app, BoldIdpCaller caller, Guid reviewId)
    {
        var opened = await app.Idp.Reviews.LockAsync(caller, reviewId);
        var page = await app.Idp.Reviews.GetAsync(caller, reviewId);
        var saved = await app.Idp.Reviews.SaveDraftAsync(caller, reviewId, new SaveReviewDraft
        {
            RowVersion = opened.RowVersion,
            SessionId = opened.SessionId,
            LockGeneration = opened.LockGeneration,
            Fields = page.Fields.Select(Resolve).ToArray()
        });
        Assert.True(saved.Approval!.CanApprove, JsonSerializer.Serialize(saved.Approval.Blockers));
        var approved = await app.Idp.Reviews.ApproveAsync(caller, reviewId, new ApproveReview
        {
            RowVersion = saved.RowVersion,
            SessionId = opened.SessionId,
            LockGeneration = opened.LockGeneration
        });
        Assert.Equal(ReviewStatus.Approved, approved.ReviewStatus);
    }

    public static ModifiedFieldDto Resolve(ReviewWorkspaceFieldDto field) => field.FieldName switch
    {
        "InvoiceDate" => new(field.FieldId, "2026-03-14", null, ReviewFieldAction.Correct),
        "TotalAmount" => new(field.FieldId, "420.00", null, ReviewFieldAction.Correct),
        _ => new(field.FieldId, field.FieldValue, null, ReviewFieldAction.Validate)
    };

    /// <summary>A destination that is never reached: the test needs the export to start, not to arrive.</summary>
    public static Task AddDestinationAsync(TestApp app) =>
        app.Inner.GetRequiredService<IIntegrationDestinationRepository>().CreateAsync(new IntegrationDestination
        {
            TenantId = Guid.Parse("00000000-0000-0000-0000-000000000001"),
            Name = "Accounting",
            DestinationType = IntegrationDestinationType.RESTWebhook,
            ConfigurationJson = "{\"url\":\"https://erp.example.test\"}",
            Status = IntegrationConfigStatus.Active,
            DeliveryMode = DeliveryMode.OnApproval,
            IsEnabled = true,
        });

    public static string? Finished(string status) => status is "Processing" or "Queued" or "Uploaded" ? null : status;

    public static async Task<T> WaitForAsync<T>(Func<Task<T?>> read) where T : class
    {
        for (var i = 0; i < 300; i++)
        {
            if (await read() is { } value) return value;
            await Task.Delay(100);
        }

        throw new TimeoutException("Not finished after 30 seconds.");
    }

    /// <summary>A destination that writes into Bold IDP's own test inbox, so that nothing leaves the computer.</summary>
    public static CreateIntegrationDestinationRequest NewDestination(string name, string configurationJson = """{"mode":"local-inbox"}""") => new()
    {
        Name = name,
        DestinationType = "RESTWebhook",
        AuthMethod = "None",
        CredentialRef = "EnvironmentVariable",
        CredentialPath = string.Empty,
        ConfigurationJson = configurationJson,
        DeliveryMode = "OnApproval"
    };

    /// <summary>A source of the earlier design.</summary>
    public static CreateIntegrationSourceRequest NewSource(string name) => new()
    {
        Name = name,
        SourceType = "SharePoint",
        AuthMethod = "OAuth2",
        CredentialRef = "EnvironmentVariable",
        CredentialPath = "SHAREPOINT_SECRET",
        ConfigurationJson = """{"clientSecret":"hidden"}"""
    };

    public static async Task<Guid> ReviewOfAsync(TestApp app, BoldIdpCaller caller, Guid documentId) =>
        (await app.Idp.Reviews.ListAsync(caller)).Items.Single(i => i.DocumentId == documentId).ReviewId;
}
