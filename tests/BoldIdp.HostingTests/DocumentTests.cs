using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using BoldIdp.Application.Processing;
using BoldIdp.Hosting;
using Xunit;
using static BoldIdp.HostingTests.Steps;

namespace BoldIdp.HostingTests;

/// <summary>Everything an app does with documents besides reviewing them (SV-HOSTING AC-2, AC-4, AC-9).</summary>
public sealed partial class DocumentTests(ServerFixture server) : IClassFixture<ServerFixture>
{
    [Fact]
    public async Task Every_view_of_a_document_is_the_same_as_the_server_gives()
    {
        await using var app = await TestApp.StartAsync();
        var userId = Guid.NewGuid();
        var admin = TestApp.Caller(BoldIdpRole.TenantAdmin(), "Demo User", userId);
        var id = await UploadAsync(app, admin);

        using var http = server.CreateClient();
        http.DefaultRequestHeaders.Add("X-User-Id", userId.ToString());
        using var form = new MultipartFormDataContent();
        var content = new ByteArrayContent(Invoice);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        form.Add(content, "Document", "invoice.pdf");
        var serverId = (await (await http.PostAsync("/api/v1/documents/upload", form)).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("documentId").GetGuid();
        await WaitForAsync(async () => Finished((await http.GetFromJsonAsync<JsonElement>($"/api/v1/documents/{serverId}/status")).GetProperty("status").GetString()!));

        var documents = app.Idp.Documents;
        await SameAsync("", async () => await documents.GetAsync(admin, id), wrapped: true);
        await SameAsync("/classification", async () => await documents.GetClassificationAsync(admin, id));
        await SameAsync("/extraction", async () => await documents.GetFieldsAsync(admin, id));
        await SameAsync("/content", async () => await documents.GetContentInfoAsync(admin, id));
        await SameAsync("/details", async () => await documents.GetDetailsAsync(admin, id));
        await SameAsync("/summary", async () => await documents.GetSummaryAsync(admin, id));
        await SameAsync("/fields", async () => await documents.GetFieldListAsync(admin, id));
        await SameAsync("/viewer-metadata", async () => await documents.GetViewerMetadataAsync(admin, id));
        await SameAsync("/workspace", async () => await documents.GetViewerWorkspaceAsync(admin, id));
        await SameAsync("/review-workspace", async () => await documents.GetReviewWorkspaceAsync(admin, id));
        await SameAsync("/history", async () => await documents.GetHistoryAsync(admin, id));
        await SameFileAsync("/history/export/csv", await documents.ExportHistoryAsync(admin, id, "csv"));
        await SameFileAsync("/history/export/json", await documents.ExportHistoryAsync(admin, id, "json"));

        async Task SameAsync(string route, Func<Task<object>> read, bool wrapped = false)
        {
            var fromServer = await http.GetFromJsonAsync<JsonElement>($"/api/v1/documents/{serverId}{route}");
            if (wrapped) fromServer = fromServer.GetProperty("data");
            Assert.Equal(Comparable(JsonSerializer.Serialize(fromServer)), Comparable(JsonSerializer.Serialize(await read(), JsonSerializerOptions.Web)));
        }

        async Task SameFileAsync(string route, BoldIdp.Application.Exports.DocumentExportFile file)
        {
            var answer = await http.GetAsync($"/api/v1/documents/{serverId}{route}");
            Assert.Equal(answer.Content.Headers.ContentType!.MediaType, file.ContentType);
            Assert.Equal(answer.Content.Headers.ContentDisposition!.FileName!.Replace(serverId.ToString(), id.ToString(), StringComparison.Ordinal), file.FileName);
            Assert.Equal(Comparable(await answer.Content.ReadAsStringAsync()), Comparable(Encoding.UTF8.GetString(file.Content)));
        }
    }

    [Fact]
    public async Task Lists_find_the_document_and_count_all_matches()
    {
        await using var app = await TestApp.StartAsync();
        var admin = TestApp.Caller(BoldIdpRole.TenantAdmin());
        var first = await UploadAsync(app, admin);
        var second = await UploadAsync(app, admin);

        var page = await app.Idp.Documents.ListAsync(admin, new DocumentFilter { Page = 1, PageSize = 1 });
        Assert.Single(page.Items);
        Assert.Equal(2, page.TotalCount);
        Assert.Empty((await app.Idp.Documents.ListAsync(admin, new DocumentFilter { Search = "no-such-name" })).Items);
        Assert.Equal(new[] { first, second }.Order(), (await app.Idp.Documents.GetRepositoryAsync(admin)).Items.Select(d => d.DocumentId).Order());
        var tab = await app.Idp.Documents.GetRepositoryAsync(admin, new RepositoryFilter { Page = 2, PageSize = 1 });
        Assert.Single(tab.Items);
        Assert.Equal((2, 2, 2), (tab.Page, tab.TotalItems, tab.Metrics!.TotalDocuments));
        Assert.Equal(0, (await app.Idp.Documents.GetRepositoryAsync(admin, new RepositoryFilter { Search = "no-such-name" })).TotalItems);
        Assert.Equal(2, (await app.Idp.Documents.GetRecentAsync(admin)).TotalCount);

        await WaitForAsync(async () => Finished((await app.Idp.Documents.GetStatusAsync(admin, first)).DocumentStatus));
        await WaitForAsync(async () => Finished((await app.Idp.Documents.GetStatusAsync(admin, second)).DocumentStatus));
        var home = await app.Idp.Documents.GetHomeAsync(admin, days: 2);
        Assert.Equal(new[] { first, second }.Order(), home.Documents.Select(d => d.DocumentId).Order());
        Assert.Equal(2, home.ReceivedPerDay.Count);
        Assert.Equal(2, home.ReceivedPerDay.Sum());
        Assert.Equal([second], (await app.Idp.Documents.GetConfidencesAsync(admin, [second, Guid.NewGuid()])).Select(c => c.DocumentId));
        Assert.Equal(2, (await app.Idp.Documents.GetDashboardSummaryAsync(admin)).Total);
        Assert.Equal(2, (await app.Idp.Documents.GetDashboardAsync(admin)).TotalDocuments);
    }

    [Fact]
    public async Task Everyone_signed_in_may_view_the_file_but_only_review_staff_may_download_it()
    {
        await using var app = await TestApp.StartAsync();
        var admin = TestApp.Caller(BoldIdpRole.TenantAdmin());
        var processor = TestApp.Caller(BoldIdpRole.DocumentProcessor());
        var id = await UploadAsync(app, admin);

        var file = await app.Idp.Documents.OpenFileAsync(processor, id);
        await using (file.Content)
        {
            using var copy = new MemoryStream();
            await file.Content.CopyToAsync(copy);
            Assert.Equal(Invoice, copy.ToArray());
        }

        Assert.Equal(("invoice.pdf", "application/pdf"), (file.FileName, file.ContentType));
        await Assert.ThrowsAsync<BoldIdpForbiddenException>(() => app.Idp.Documents.OpenFileAsync(processor, id, download: true));
        await Assert.ThrowsAsync<BoldIdpForbiddenException>(() => app.Idp.Documents.ExportHistoryAsync(processor, id, "csv"));
        foreach (var role in new[] { BoldIdpRole.ManualReviewOperator(), BoldIdpRole.ProcessingSupervisor() })
        {
            await (await app.Idp.Documents.OpenFileAsync(TestApp.Caller(role), id, download: true)).Content.DisposeAsync();
        }

        await (await app.Idp.Documents.OpenFileAsync(admin, id, download: true)).Content.DisposeAsync();
        await Assert.ThrowsAsync<BoldIdpNotFoundException>(() => app.Idp.Documents.OpenFileAsync(admin, Guid.NewGuid()));
        await Assert.ThrowsAsync<BoldIdpValidationException>(() => app.Idp.Documents.ExportHistoryAsync(admin, id, "docx"));

        Assert.Contains(await app.Idp.Documents.GetHistoryAsync(admin, id, new HistoryFilter { EventType = "DocumentDownloaded" }), e => e.DocumentId == id);
    }

    [Fact]
    public async Task A_document_is_read_again_and_deleted()
    {
        await using var app = await TestApp.StartAsync();
        var admin = TestApp.Caller(BoldIdpRole.TenantAdmin(), "Asha");
        var id = await UploadAsync(app, admin);
        var before = await ReviewOfAsync(app, admin, id);

        Assert.Equal(1, await app.Idp.Documents.CountReprocessGroupAsync(admin, ReprocessScopes.NotApproved));
        Assert.Equal([id], (await app.Idp.Documents.ReprocessAsync(admin, id)).Queued);
        await WaitForAsync(async () => (await app.Idp.Reviews.ListAsync(admin, new ReviewFilter { Status = ["NeedsReview"] })).Items.SingleOrDefault(r => r.DocumentId == id && r.ReviewId != before));

        await Assert.ThrowsAsync<BoldIdpNotFoundException>(() => app.Idp.Documents.ReprocessAsync(admin, Guid.NewGuid()));
        await Assert.ThrowsAsync<BoldIdpValidationException>(() => app.Idp.Documents.ReprocessManyAsync(admin, []));
        await Assert.ThrowsAsync<BoldIdpValidationException>(() => app.Idp.Documents.ReprocessGroupAsync(admin, "everything"));
        await Assert.ThrowsAsync<BoldIdpValidationException>(() => app.Idp.Documents.DeleteManyAsync(admin, []));

        await WaitForAsync(async () => Finished((await app.Idp.Documents.GetStatusAsync(admin, id)).DocumentStatus));
        Assert.Equal([id], (await app.Idp.Documents.DeleteAsync(admin, id)).Deleted);
        await Assert.ThrowsAsync<BoldIdpNotFoundException>(() => app.Idp.Documents.GetAsync(admin, id));
        await Assert.ThrowsAsync<BoldIdpNotFoundException>(() => app.Idp.Documents.DeleteAsync(admin, id));
    }

    [Fact]
    public async Task A_document_someone_reviews_cannot_be_deleted_or_read_again_by_another()
    {
        await using var app = await TestApp.StartAsync();
        var admin = TestApp.Caller(BoldIdpRole.TenantAdmin(), "Asha");
        var id = await UploadAsync(app, admin);
        await app.Idp.Reviews.LockAsync(TestApp.Caller(BoldIdpRole.ManualReviewOperator()), await ReviewOfAsync(app, admin, id));

        Assert.Equal(DocumentReprocessService.InReviewByAnotherReason, (await Assert.ThrowsAsync<BoldIdpConflictException>(() => app.Idp.Documents.ReprocessAsync(admin, id))).Message);
        Assert.Equal(DocumentDeleteService.InReviewReason, (await Assert.ThrowsAsync<BoldIdpConflictException>(() => app.Idp.Documents.DeleteAsync(admin, id))).Message);
        await Assert.ThrowsAsync<BoldIdpLockedException>(() => app.Idp.Documents.ChangeTypeAsync(admin, id, "Receipt", "It is a receipt"));
    }

    /// <summary>Without what differs in every run: IDs and times.</summary>
    private static string Comparable(string text) => Time().Replace(Id().Replace(text, "<id>"), "<time>");

    [GeneratedRegex("[0-9a-f]{8}-?[0-9a-f]{4}-?[0-9a-f]{4}-?[0-9a-f]{4}-?[0-9a-f]{12}")]
    private static partial Regex Id();

    [GeneratedRegex(@"\d{4}-\d\d-\d\dT[\d:.]+(Z|\+\d\d:\d\d|\\u002B\d\d:\d\d)?")]
    private static partial Regex Time();
}
