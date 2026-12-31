using System.Net;
using System.Text.Json;
using BoldIdp.Application;
using BoldIdp.Application.Identity;
using BoldIdp.Application.SchemaPackages;
using BoldIdp.Domain;
using BoldIdp.Domain.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static BoldIdp.IntegrationTests.IdentityTestClient;

namespace BoldIdp.IntegrationTests;

/// <summary>
/// A user limited to some schemas cannot read, change, reprocess or delete a document of another schema through its id.
/// Such a document is reported as not found, as in the document list (D-06).
/// </summary>
public sealed class DocumentSchemaScopeTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;

    public DocumentSchemaScopeTests(WebApplicationFactory<Program> factory) => _factory = factory;

    private T Service<T>() where T : notnull => _factory.Services.GetRequiredService<T>();

    /// <summary>A signed-in Document Processor who may only work with the first schema, and the names of the first two schemas.</summary>
    private async Task<(string Token, string Own, string Other)> LimitedUserAsync()
    {
        var packages = (await Service<ISchemaPackageRepository>().ListAsync(true, CancellationToken.None)).Select(r => r.Package).DistinctBy(p => p.SchemaName).Take(2).ToList();
        var user = TenantUser.CreateActive(DefaultTenant.Id, "Limited", UniqueEmail("limited"),
            new[] { new RoleAssignment(UserRole.DocumentProcessor, false, new[] { packages[0].PackageId.Value }) }, Service<IUserPasswordHasher>().Hash(NewUserPassword), DateTimeOffset.UtcNow);
        await Service<ITenantUserRepository>().SaveAsync(user);
        return (await LoginTokenAsync(_factory.CreateClient(), user.Email, NewUserPassword), packages[0].SchemaName, packages[1].SchemaName);
    }

    private async Task<Guid> SeedAsync(string? schema)
    {
        var document = new DocumentContext
        {
            Id = Guid.NewGuid(), TenantId = DefaultTenant.Id, FileName = "a.pdf", OriginalFileName = "a.pdf", DisplayFileName = "a.pdf", ContentType = "application/pdf",
            ContentBytes = "%PDF-1.4"u8.ToArray(), ContentLength = 8, SchemaName = schema, DocumentType = "Invoice", UploadedAtUtc = DateTimeOffset.UtcNow
        };
        document.TransitionTo(DocumentStatus.Processing);
        document.TransitionTo(DocumentStatus.Failed);
        await Service<BoldIdp.Domain.IDocumentRepository>().UpsertAsync(document);
        return document.Id;
    }

    private async Task<HttpStatusCode> StatusAsync(HttpMethod method, string path, string token, object? body = null) =>
        (await _factory.CreateClient().SendAsync(Authed(method, "/api/v1/documents/" + path, token, body))).StatusCode;

    /// <summary>A new request that takes a document id must declare its schema check, or be listed here with the reason.</summary>
    [Fact]
    public void Every_request_with_a_document_id_is_schema_scoped()
    {
        // Only sent after the scoped history query has succeeded.
        var allowed = new[] { "RecordExportGeneratedCommand" };
        var missing = typeof(BoldIdp.Application.Reviews.Authorization.IDocumentScopedRequest).Assembly.GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false } && typeof(MediatR.IBaseRequest).IsAssignableFrom(t) && t.GetProperty("DocumentId")?.PropertyType == typeof(Guid))
            .Where(t => !typeof(BoldIdp.Application.Reviews.Authorization.IDocumentScopedRequest).IsAssignableFrom(t))
            .Select(t => t.Name).Except(allowed).ToList();

        Assert.Empty(missing);
    }

    [Fact]
    public async Task Documents_of_other_schemas_cannot_be_read()
    {
        var (token, _, other) = await LimitedUserAsync();
        var id = await SeedAsync(other);

        foreach (var address in new[] { "", "/file", "/content", "/viewer-metadata", "/workspace", "/review-workspace", "/extraction", "/ocr", "/classification", "/details", "/summary", "/fields", "/history", "/status", "/export/json" })
        {
            var status = await StatusAsync(HttpMethod.Get, id + address, token);
            Assert.True(status == HttpStatusCode.NotFound, $"{address} answered {status}");
        }
    }

    [Fact]
    public async Task Documents_of_other_schemas_cannot_be_changed_or_deleted()
    {
        var (token, own, other) = await LimitedUserAsync();
        var foreign = await SeedAsync(other);

        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(HttpMethod.Post, $"{foreign}/classification/override", token, new { documentType = own, reason = "x" }));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(HttpMethod.Post, $"{foreign}/reprocess", token));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(HttpMethod.Delete, foreign.ToString(), token));

        var many = await JsonAsync(await _factory.CreateClient().SendAsync(Authed(HttpMethod.Post, "/api/v1/documents/delete", token, new { documentIds = new[] { foreign } })));
        Assert.Equal(0, many.GetProperty("deleted").GetArrayLength());

        // The "all failed documents" group must not reach other schemas either.
        var group = await JsonAsync(await _factory.CreateClient().SendAsync(Authed(HttpMethod.Post, "/api/v1/documents/reprocess", token, new { scope = "failed" })));
        Assert.DoesNotContain(group.GetProperty("queued").EnumerateArray(), x => x.GetGuid() == foreign);

        var stored = await Service<BoldIdp.Domain.IDocumentRepository>().GetByIdAsync(foreign);
        Assert.Equal(DocumentStatus.Failed, stored!.Status);
        Assert.Equal(other, stored.SchemaName);
    }

    [Fact]
    public async Task Own_and_unclassified_documents_still_work()
    {
        var (token, own, _) = await LimitedUserAsync();

        foreach (var schema in new[] { own, null })
        {
            var id = await SeedAsync(schema);
            Assert.Equal(HttpStatusCode.OK, await StatusAsync(HttpMethod.Get, $"{id}/file", token));
            Assert.Equal(HttpStatusCode.OK, await StatusAsync(HttpMethod.Get, $"{id}/details", token));
            Assert.Equal(HttpStatusCode.OK, await StatusAsync(HttpMethod.Delete, id.ToString(), token));
        }

        Assert.Equal(HttpStatusCode.Accepted, await StatusAsync(HttpMethod.Post, $"{await SeedAsync(own)}/reprocess", token));
    }

    [Fact]
    public async Task Administrators_still_reach_every_schema()
    {
        var (_, _, other) = await LimitedUserAsync();
        var id = await SeedAsync(other);
        var admin = await LoginTokenAsync(_factory.CreateClient());

        Assert.Equal(HttpStatusCode.OK, await StatusAsync(HttpMethod.Get, $"{id}/file", admin));
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(HttpMethod.Delete, id.ToString(), admin));
    }
}
