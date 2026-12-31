using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Application.Reviews.Contracts;
using BoldIdp.Application.Reviews.Workspace;
using BoldIdp.Domain.Integrations;
using BoldIdp.Domain.Reviews;
using BoldIdp.Hosting;
using BoldIdp.IntegrationTests;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static BoldIdp.HostingTests.Steps;

namespace BoldIdp.HostingTests;

/// <summary>One invoice from upload to export, in both login ways, compared with the server (SV-HOSTING AC-1, AC-2, AC-8, AC-9).</summary>
public sealed class InvoiceFlowTests(ServerFixture server) : IClassFixture<ServerFixture>
{
    [Theory]
    [InlineData(BoldIdpSignIn.App)]
    [InlineData(BoldIdpSignIn.BoldIdp)]
    public async Task An_invoice_goes_from_upload_through_review_and_approval_to_export(BoldIdpSignIn signIn)
    {
        await using var app = await TestApp.StartAsync(signIn);
        await AddDestinationAsync(app);
        BoldIdpCaller uploader, reviewer;
        string reviewerName;
        if (signIn == BoldIdpSignIn.App)
        {
            uploader = TestApp.Caller(BoldIdpRole.DocumentProcessor(), "Ravi");
            reviewer = TestApp.Caller(BoldIdpRole.ManualReviewOperator(), reviewerName = "Priya");
        }
        else
        {
            var login = await app.Idp.Auth.LoginAsync(TestApp.AdminEmail, TestApp.AdminPassword, "10.0.0.1");
            uploader = reviewer = BoldIdpCaller.FromSession(login.AccessToken);
            reviewerName = "Admin";
        }

        var documentId = await UploadAsync(app, uploader);
        var item = Assert.Single((await app.Idp.Reviews.ListAsync(reviewer)).Items);
        Assert.Equal(documentId, item.DocumentId);

        await ApproveAsync(app, reviewer, item.ReviewId);

        var file = await app.Idp.Documents.ExportDataAsync(reviewer, documentId, "json");
        var data = Encoding.UTF8.GetString(file.Content);
        Assert.All(new[] { "INV-2041", "2026-03-14", "420" }, value => Assert.Contains(value, data, StringComparison.Ordinal));

        // The approval starts the export to the destination, without another call.
        var export = await WaitForAsync(async () => (await app.Idp.Exports.ListAsync(reviewer)).Items.SingleOrDefault());
        Assert.Equal(documentId, export.DocumentId);
        Assert.Equal(export.Id, (await app.Idp.Exports.GetAsync(reviewer, export.Id)).Id);

        // The history names the person who approved.
        var history = await WaitForAsync(async () =>
        {
            var events = await app.Inner.GetRequiredService<IReviewAuditRepository>().GetAuditHistoryAsync(BoldIdp.Application.DefaultTenant.Id, item.ReviewId);
            return events.FirstOrDefault(e => JsonSerializer.Serialize(e).Contains("ReviewApproved", StringComparison.Ordinal));
        });
        Assert.Contains(reviewerName, JsonSerializer.Serialize(history), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_uploader_in_the_history_is_the_caller()
    {
        await using var app = await TestApp.StartAsync();
        var id = Guid.NewGuid();

        var documentId = await UploadAsync(app, TestApp.Caller(BoldIdpRole.DocumentProcessor(), "Ravi", id));

        var stored = await app.Inner.GetRequiredService<BoldIdp.Domain.IDocumentRepository>().GetByIdAsync(documentId);
        Assert.Equal(id.ToString(), stored!.CreatedBy);
    }

    [Fact]
    public async Task The_library_reads_the_same_data_from_an_invoice_as_the_server()
    {
        await using var app = await TestApp.StartAsync();
        var admin = TestApp.Caller(BoldIdpRole.TenantAdmin());
        var documentId = await UploadAsync(app, admin);
        var library = Encoding.UTF8.GetString((await app.Idp.Documents.ExportDataAsync(admin, documentId, "json")).Content);

        using var http = server.CreateClient();
        http.DefaultRequestHeaders.Add("X-User-Id", Guid.NewGuid().ToString());
        using var form = new MultipartFormDataContent();
        var content = new ByteArrayContent(Invoice);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        form.Add(content, "Document", "invoice.pdf");
        var uploaded = await http.PostAsync("/api/v1/documents/upload", form);
        uploaded.EnsureSuccessStatusCode();
        var serverId = (await uploaded.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("documentId").GetGuid();
        await WaitForAsync(async () => Finished((await http.GetFromJsonAsync<JsonElement>($"/api/v1/documents/{serverId}/status")).GetProperty("status").GetString()!));
        var fromServer = await http.GetStringAsync($"/api/v1/documents/{serverId}/export/json");

        Assert.Contains("INV-2041", library, StringComparison.Ordinal);
        Assert.Equal(fromServer.Replace(serverId.ToString(), "ID", StringComparison.Ordinal), library.Replace(documentId.ToString(), "ID", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Two_people_cannot_work_on_one_review_and_approval_needs_every_field_resolved()
    {
        await using var app = await TestApp.StartAsync();
        var documentId = await UploadAsync(app, TestApp.Caller(BoldIdpRole.TenantAdmin()));
        var priyaId = Guid.NewGuid();
        var priya = TestApp.Caller(BoldIdpRole.ManualReviewOperator(), "Priya", priyaId);
        var ravi = TestApp.Caller(BoldIdpRole.ManualReviewOperator(), "Ravi");
        var reviewId = (await app.Idp.Reviews.ListAsync(priya)).Items.Single(i => i.DocumentId == documentId).ReviewId;

        var opened = await app.Idp.Reviews.LockAsync(priya, reviewId);
        var locked = await Assert.ThrowsAsync<BoldIdpLockedException>(() => app.Idp.Reviews.LockAsync(ravi, reviewId));
        Assert.Equal(priyaId, locked.LockedBy);
        Assert.NotNull(locked.LockedUntil);
        // A second window of the same person is refused too; the same page after a refresh gets its lock back.
        Assert.Equal(priyaId, (await Assert.ThrowsAsync<BoldIdpLockedException>(() => app.Idp.Reviews.LockAsync(priya, reviewId))).LockedBy);
        opened = await app.Idp.Reviews.LockAsync(priya, reviewId, opened.SessionId, opened.LockGeneration);
        await app.Idp.Reviews.KeepLockAsync(priya, reviewId, opened.SessionId!.Value, opened.LockGeneration!.Value);

        var unresolved = await Assert.ThrowsAsync<BoldIdpValidationException>(() => app.Idp.Reviews.ApproveAsync(priya, reviewId, new ApproveReview
        {
            RowVersion = opened.RowVersion,
            SessionId = opened.SessionId,
            LockGeneration = opened.LockGeneration
        }));
        Assert.Equal(["fields[InvoiceDate]", "fields[TotalAmount]"], unresolved.Errors.Select(e => e.Field).Order());
        await Assert.ThrowsAsync<BoldIdpConflictException>(() => app.Idp.Reviews.SaveDraftAsync(priya, reviewId, new SaveReviewDraft
        {
            RowVersion = Convert.ToBase64String(new byte[8]),
            SessionId = opened.SessionId,
            LockGeneration = opened.LockGeneration,
            Notes = "x"
        }));

        await app.Idp.Reviews.UnlockAsync(priya, reviewId, opened.SessionId);
        await app.Idp.Reviews.LockAsync(ravi, reviewId);
    }

    [Fact]
    public async Task A_caller_limited_to_another_schema_does_not_find_the_review()
    {
        await using var app = await TestApp.StartAsync();
        var admin = TestApp.Caller(BoldIdpRole.TenantAdmin());
        await UploadAsync(app, admin);
        var reviewId = (await app.Idp.Reviews.ListAsync(admin)).Items.Single().ReviewId;
        var limited = TestApp.Caller(BoldIdpRole.ManualReviewOperator("some-other-package"));

        Assert.Empty((await app.Idp.Reviews.ListAsync(limited)).Items);
        await Assert.ThrowsAsync<BoldIdpNotFoundException>(() => app.Idp.Reviews.GetAsync(limited, reviewId));
        await Assert.ThrowsAsync<BoldIdpNotFoundException>(() => app.Idp.Reviews.LockAsync(limited, reviewId));
    }

    [Fact]
    public async Task A_wrong_file_and_an_unknown_document_give_clear_errors()
    {
        await using var app = await TestApp.StartAsync();
        var admin = TestApp.Caller(BoldIdpRole.TenantAdmin());

        Assert.NotEmpty((await Assert.ThrowsAsync<BoldIdpValidationException>(() => app.Idp.Documents.UploadAsync(admin, "a.txt", "text/plain", Invoice))).Errors);
        await Assert.ThrowsAsync<BoldIdpValidationException>(() => app.Idp.Documents.UploadAsync(admin, "a.pdf", "application/pdf", ReadOnlyMemory<byte>.Empty));
        await Assert.ThrowsAsync<BoldIdpValidationException>(() => app.Idp.Documents.ExportDataAsync(admin, Guid.NewGuid(), "docx"));
        await Assert.ThrowsAsync<BoldIdpNotFoundException>(() => app.Idp.Documents.GetStatusAsync(admin, Guid.NewGuid()));
        await Assert.ThrowsAsync<BoldIdpNotFoundException>(() => app.Idp.Documents.ExportDataAsync(admin, Guid.NewGuid(), "json"));
    }
}
