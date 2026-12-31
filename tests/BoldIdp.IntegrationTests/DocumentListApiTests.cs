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

/// <summary>The document lists page by page: counts cover all documents, rows only the page, and neither shows documents of schemas the user may not see.</summary>
public sealed class DocumentListApiTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;

    public DocumentListApiTests(WebApplicationFactory<Program> factory) => _factory = factory;

    private T Service<T>() where T : notnull => _factory.Services.GetRequiredService<T>();

    private async Task<JsonElement> GetAsync(string path, string token)
    {
        var response = await _factory.CreateClient().SendAsync(Authed(HttpMethod.Get, "/api/v1/documents" + path, token));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await JsonAsync(response)).GetProperty("data");
    }

    private async Task<Guid> SeedAsync(string? schema, string name, DocumentStatus status = DocumentStatus.Completed, bool auto = false, int minutesAgo = 0)
    {
        var document = new DocumentContext
        {
            Id = Guid.NewGuid(), TenantId = DefaultTenant.Id, FileName = name, OriginalFileName = name, DisplayFileName = name, ContentType = "application/pdf",
            SchemaName = schema, DocumentType = "Invoice", Status = status, UploadedAtUtc = DateTimeOffset.UtcNow.AddMinutes(-minutesAgo)
        };
        if (auto) document.AddAudit(HistoryEventTypes.AutoApproved, "System");
        await Service<BoldIdp.Domain.IDocumentRepository>().UpsertAsync(document);
        return document.Id;
    }

    private async Task<(string Token, string Own, string Other)> LimitedUserAsync()
    {
        var packages = (await Service<ISchemaPackageRepository>().ListAsync(true, CancellationToken.None)).Select(r => r.Package).DistinctBy(p => p.SchemaName).Take(2).ToList();
        var user = TenantUser.CreateActive(DefaultTenant.Id, "Limited", UniqueEmail("limited"),
            new[] { new RoleAssignment(UserRole.DocumentProcessor, false, new[] { packages[0].PackageId.Value }) }, Service<IUserPasswordHasher>().Hash(NewUserPassword), DateTimeOffset.UtcNow);
        await Service<ITenantUserRepository>().SaveAsync(user);
        return (await LoginTokenAsync(_factory.CreateClient(), user.Email, NewUserPassword), packages[0].SchemaName, packages[1].SchemaName);
    }

    private static List<Guid> Ids(JsonElement documents) => documents.EnumerateArray().Select(d => d.GetProperty("documentId").GetGuid()).ToList();

    [Fact]
    public async Task A_page_holds_its_rows_and_the_counts_of_every_matching_document()
    {
        var admin = await LoginTokenAsync(_factory.CreateClient());
        var name = "page-" + Guid.NewGuid().ToString("N");
        var ids = new List<Guid>();
        for (var i = 0; i < 5; i++) ids.Add(await SeedAsync(null, $"{name}-{i}.pdf", auto: i < 2, minutesAgo: i));

        var second = await GetAsync($"/repository?page=2&pageSize=2&searchText={name.ToUpperInvariant()}", admin);
        Assert.Equal(ids.Skip(2).Take(2), Ids(second.GetProperty("items")));
        Assert.Equal((5, 3, 2), (second.GetProperty("totalItems").GetInt32(), second.GetProperty("pageCount").GetInt32(), second.GetProperty("page").GetInt32()));
        Assert.Equal((5, 2, 3), (second.GetProperty("approvalCounts").GetProperty("all").GetInt32(), second.GetProperty("approvalCounts").GetProperty("auto").GetInt32(), second.GetProperty("approvalCounts").GetProperty("reviewed").GetInt32()));
        Assert.True(second.GetProperty("metrics").GetProperty("completedDocuments").GetInt32() >= 5);

        var automatic = await GetAsync($"/repository?page=1&pageSize=10&approval=auto&searchText={name}", admin);
        Assert.Equal(ids.Take(2), Ids(automatic.GetProperty("items")));

        var inbox = await GetAsync($"?page=1&pageSize=2&search={name}", admin);
        Assert.Equal(ids.Take(2), Ids(inbox));

        // Without a page the answer keeps its old form: every document, no page counts.
        var all = await GetAsync("/repository", admin);
        Assert.False(all.TryGetProperty("page", out _));
        Assert.Empty(ids.Except(Ids(all.GetProperty("items"))));
    }

    [Fact]
    public async Task Documents_of_other_schemas_are_neither_listed_nor_counted()
    {
        var (token, own, other) = await LimitedUserAsync();
        var name = "scope-" + Guid.NewGuid().ToString("N");
        var before = (await GetAsync("/home", token)).GetProperty("receivedPerDay").EnumerateArray().Sum(x => x.GetInt32());
        var mine = await SeedAsync(own, name + "-own.pdf", DocumentStatus.Failed);
        var foreign = await SeedAsync(other, name + "-other.pdf", DocumentStatus.Failed);
        // Visible to everyone, so only the search keeps it out.
        await SeedAsync(null, "unrelated.pdf");

        var page = await GetAsync($"/repository?page=1&pageSize=10&searchText={name}", token);
        Assert.Equal([mine], Ids(page.GetProperty("items")));
        Assert.Equal(1, page.GetProperty("totalItems").GetInt32());
        Assert.DoesNotContain(other, page.GetProperty("filterOptions").GetProperty("schemaNames").EnumerateArray().Select(x => x.GetString()));

        Assert.Equal([mine], Ids(await GetAsync($"/confidences?ids={mine},{foreign},not-an-id", token)));
        Assert.Equal([mine], Ids(await GetAsync($"?page=1&pageSize=10&search={name}", token)));

        var home = await GetAsync("/home", token);
        Assert.Contains(mine, Ids(home.GetProperty("documents")));
        Assert.DoesNotContain(foreign, Ids(home.GetProperty("documents")));
        Assert.Equal(before + 2, home.GetProperty("receivedPerDay").EnumerateArray().Sum(x => x.GetInt32()));
    }

    [Theory]
    [InlineData("/repository?page=1")]
    [InlineData("/home")]
    [InlineData("/confidences?ids=")]
    public async Task The_lists_need_a_signed_in_user(string address) =>
        Assert.Equal((await _factory.CreateClient().GetAsync("/api/v1/documents")).StatusCode, (await _factory.CreateClient().GetAsync("/api/v1/documents" + address)).StatusCode);
}
