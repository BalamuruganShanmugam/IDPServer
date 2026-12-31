using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Application.SchemaPackages;
using BoldIdp.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static BoldIdp.HostingTests.Steps;

namespace BoldIdp.HostingTests;

/// <summary>A caller limited to some schemas works with the documents of those schemas only (SV-HOSTING AC-8, SG-06).</summary>
public sealed class DocumentScopeTests
{
    /// <summary>Every method that takes the ID of one document.</summary>
    private static readonly Dictionary<string, Func<IBoldIdpDocuments, BoldIdpCaller, Guid, Task>> OneDocument = new()
    {
        [nameof(IBoldIdpDocuments.GetAsync)] = (d, c, id) => d.GetAsync(c, id),
        [nameof(IBoldIdpDocuments.GetStatusAsync)] = (d, c, id) => d.GetStatusAsync(c, id),
        [nameof(IBoldIdpDocuments.GetFieldsAsync)] = (d, c, id) => d.GetFieldsAsync(c, id),
        [nameof(IBoldIdpDocuments.GetFieldListAsync)] = (d, c, id) => d.GetFieldListAsync(c, id),
        [nameof(IBoldIdpDocuments.GetSummaryAsync)] = (d, c, id) => d.GetSummaryAsync(c, id),
        [nameof(IBoldIdpDocuments.GetDetailsAsync)] = (d, c, id) => d.GetDetailsAsync(c, id),
        [nameof(IBoldIdpDocuments.GetClassificationAsync)] = (d, c, id) => d.GetClassificationAsync(c, id),
        [nameof(IBoldIdpDocuments.GetOcrTextAsync)] = (d, c, id) => d.GetOcrTextAsync(c, id),
        [nameof(IBoldIdpDocuments.GetContentInfoAsync)] = (d, c, id) => d.GetContentInfoAsync(c, id),
        [nameof(IBoldIdpDocuments.OpenFileAsync)] = async (d, c, id) => await (await d.OpenFileAsync(c, id)).Content.DisposeAsync(),
        [nameof(IBoldIdpDocuments.GetHistoryAsync)] = (d, c, id) => d.GetHistoryAsync(c, id),
        [nameof(IBoldIdpDocuments.ExportDataAsync)] = (d, c, id) => d.ExportDataAsync(c, id, "json"),
        [nameof(IBoldIdpDocuments.GetViewerMetadataAsync)] = (d, c, id) => d.GetViewerMetadataAsync(c, id),
        [nameof(IBoldIdpDocuments.GetViewerWorkspaceAsync)] = (d, c, id) => d.GetViewerWorkspaceAsync(c, id),
        [nameof(IBoldIdpDocuments.GetReviewWorkspaceAsync)] = (d, c, id) => d.GetReviewWorkspaceAsync(c, id),
        // These change the document, so they come last.
        [nameof(IBoldIdpDocuments.ChangeTypeAsync)] = (d, c, id) => d.ChangeTypeAsync(c, id, "Invoice", "Checked"),
        [nameof(IBoldIdpDocuments.ReprocessAsync)] = (d, c, id) => d.ReprocessAsync(c, id),
        [nameof(IBoldIdpDocuments.DeleteAsync)] = (d, c, id) => d.DeleteAsync(c, id),
    };

    [Fact]
    public void The_list_above_is_complete()
    {
        var methods = typeof(IBoldIdpDocuments).GetMethods().Where(m => m.GetParameters().Any(p => p.Name == "documentId")).Select(m => m.Name);
        // Only an administrator may export the history, and an administrator is never limited.
        Assert.Equal(methods.Except([nameof(IBoldIdpDocuments.ExportHistoryAsync)]).Order(StringComparer.Ordinal), OneDocument.Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_document_of_another_schema_is_not_found_and_not_changed()
    {
        await using var app = await TestApp.StartAsync();
        var admin = TestApp.Caller(BoldIdpRole.TenantAdmin());
        var id = await UploadAsync(app, admin);
        var limited = TestApp.Caller(BoldIdpRole.DocumentProcessor("some-other-package"));
        var documents = app.Idp.Documents;

        var open = new List<string>();
        foreach (var (name, call) in OneDocument)
        {
            var error = await Record.ExceptionAsync(() => call(documents, limited, id));
            if (error is not BoldIdpNotFoundException) open.Add($"{name}: {error?.GetType().Name ?? "answered"}");
        }

        Assert.True(open.Count == 0, string.Join(Environment.NewLine, open));

        // In a group, such a document is skipped with the same reason as one that does not exist.
        Assert.Equal(id, Assert.Single((await documents.ReprocessManyAsync(limited, [id])).Skipped).DocumentId);
        Assert.Equal(id, Assert.Single((await documents.DeleteManyAsync(limited, [id])).Skipped).DocumentId);
        Assert.Equal(0, await documents.CountReprocessGroupAsync(limited, "notApproved"));
        Assert.Equal(1, await documents.CountReprocessGroupAsync(admin, "notApproved"));
        Assert.Empty((await documents.ReprocessGroupAsync(limited, "notApproved")).Queued);
        var job = await JobOfAsync(app, id);
        await Assert.ThrowsAsync<BoldIdpNotFoundException>(() => documents.GetJobProgressAsync(limited, job));

        Assert.Equal("ReviewRequired", (await documents.GetStatusAsync(admin, id)).DocumentStatus);
    }

    [Fact]
    public async Task A_document_of_an_own_schema_works_as_before()
    {
        await using var app = await TestApp.StartAsync();
        var admin = TestApp.Caller(BoldIdpRole.TenantAdmin());
        var id = await UploadAsync(app, admin);
        var limited = TestApp.Caller(BoldIdpRole.DocumentProcessor(await PackageOfAsync(app, admin, id)));

        await app.Idp.Documents.GetJobProgressAsync(limited, await JobOfAsync(app, id));
        Assert.Equal(1, await app.Idp.Documents.CountReprocessGroupAsync(limited, "notApproved"));
        var unlimited = TestApp.Caller(BoldIdpRole.DocumentProcessor());
        var answered = 0;
        foreach (var (name, call) in OneDocument.Where(m => m.Key is not (nameof(IBoldIdpDocuments.ChangeTypeAsync) or nameof(IBoldIdpDocuments.ReprocessAsync) or nameof(IBoldIdpDocuments.DeleteAsync))))
        {
            // Some views give nobody of this role an answer, for example the review page; the limit must not change that either way.
            var expected = await Record.ExceptionAsync(() => call(app.Idp.Documents, unlimited, id));
            var error = await Record.ExceptionAsync(() => call(app.Idp.Documents, limited, id));
            Assert.True(expected?.Message == error?.Message, $"{name}: {error}");
            if (error is null) answered++;
        }

        Assert.True(answered >= 12, $"Only {answered} views answered.");
        Assert.Equal([id], (await app.Idp.Documents.DeleteAsync(limited, id)).Deleted);
    }

    [Fact]
    public async Task The_dashboards_show_the_own_schemas_only()
    {
        await using var app = await TestApp.StartAsync();
        var admin = TestApp.Caller(BoldIdpRole.TenantAdmin());
        var id = await UploadAsync(app, admin);
        var own = TestApp.Caller(BoldIdpRole.DocumentProcessor(await PackageOfAsync(app, admin, id)));
        var other = TestApp.Caller(BoldIdpRole.DocumentProcessor("some-other-package"));

        foreach (var caller in new[] { admin, own })
        {
            var full = await app.Idp.Documents.GetDashboardAsync(caller);
            Assert.Equal((1, id), (full.TotalDocuments, Assert.Single(full.RecentDocuments).DocumentId));
            var counts = await app.Idp.Documents.GetDashboardSummaryAsync(caller);
            Assert.Equal((1, 1), (counts.Total, counts.ReviewRequired));
        }

        var empty = await app.Idp.Documents.GetDashboardAsync(other);
        Assert.Equal(0, empty.TotalDocuments);
        Assert.Empty(empty.RecentDocuments);
        Assert.Equal(0, (await app.Idp.Documents.GetDashboardSummaryAsync(other)).Total);
    }

    [Fact]
    public async Task Reading_and_changing_need_the_schema_in_the_role_that_allows_it()
    {
        await using var app = await TestApp.StartAsync();
        var admin = TestApp.Caller(BoldIdpRole.TenantAdmin());
        var id = await UploadAsync(app, admin);
        // May review this schema, but upload and delete only in another one.
        var mixed = BoldIdpCaller.FromApp(Guid.NewGuid(), "Priya",
            [BoldIdpRole.ManualReviewOperator(await PackageOfAsync(app, admin, id)), BoldIdpRole.DocumentProcessor("some-other-package")]);

        await app.Idp.Documents.GetFieldsAsync(mixed, id);
        await Assert.ThrowsAsync<BoldIdpNotFoundException>(() => app.Idp.Documents.DeleteAsync(mixed, id));
        await Assert.ThrowsAsync<BoldIdpNotFoundException>(() => app.Idp.Documents.ReprocessAsync(mixed, id));
        await Assert.ThrowsAsync<BoldIdpNotFoundException>(() => app.Idp.Documents.ChangeTypeAsync(mixed, id, "Invoice", "Checked"));
        await app.Idp.Documents.GetAsync(admin, id);
    }

    [Fact]
    public async Task A_document_without_a_schema_stays_visible_so_that_the_uploader_can_follow_it()
    {
        await using var app = await TestApp.StartAsync();
        var limited = TestApp.Caller(BoldIdpRole.DocumentProcessor("some-other-package"));
        var id = await UploadAsync(app, TestApp.Caller(BoldIdpRole.TenantAdmin()));
        await Assert.ThrowsAsync<BoldIdpNotFoundException>(() => app.Idp.Documents.GetStatusAsync(limited, id));

        // As right after the upload, or when the reading failed before a type was found.
        await using var scope = app.Inner.CreateAsyncScope();
        var stored = scope.ServiceProvider.GetRequiredService<BoldIdp.Domain.IDocumentRepository>();
        var document = (await stored.GetByIdAsync(id, default))!;
        document.SchemaName = null;
        await stored.UpsertAsync(document, default);

        await app.Idp.Documents.GetStatusAsync(limited, id);
        await app.Idp.Documents.GetAsync(limited, id);
        Assert.Equal([id], (await app.Idp.Documents.DeleteAsync(limited, id)).Deleted);
    }

    private static async Task<Guid> JobOfAsync(TestApp app, Guid documentId)
    {
        await using var scope = app.Inner.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<IProcessingJobRepository>().GetAllAsync()).First(j => j.DocumentId == documentId).JobId;
    }

    /// <summary>The package ID of the document's schema, as a role needs it.</summary>
    private static async Task<string> PackageOfAsync(TestApp app, BoldIdpCaller admin, Guid documentId)
    {
        var schema = (await app.Idp.Documents.GetFieldsAsync(admin, documentId)).SchemaName;
        await using var scope = app.Inner.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<ISchemaPackageRepository>().ListAsync(true)).Single(r => r.Package.SchemaName == schema).Package.PackageId.Value;
    }
}
