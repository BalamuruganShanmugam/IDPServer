using BoldIdp.Application.Documents;
using BoldIdp.Application.Identity;
using BoldIdp.Domain;
using BoldIdp.Domain.Reviews;
using BoldIdp.Infrastructure;
using BoldIdp.Infrastructure.Persistence;
using BoldIdp.Infrastructure.Repositories.Database;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace BoldIdp.UnitTests.Persistence;

/// <summary>The paged lists in SQL must answer exactly like the rules in memory, for every filter. Skipped without a test database.</summary>
public sealed class DocumentListStoreTests
{
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly SchemaAccess[] Accesses = [SchemaAccess.All, SchemaAccess.Only(["INVOICE processing"]), SchemaAccess.Only([])];

    [PostgresFact]
    public Task Every_filter_gives_the_same_page_and_counts_as_in_memory() => WithStoresAsync(async (memory, sql) =>
    {
        var requests = new List<DocumentPageRequest>();
        foreach (var status in new string?[] { null, "All", "Processing", "ReviewRequired", "InReview", "Completed", "Rejected", "Failed" })
        foreach (var approval in new string?[] { null, "auto", "reviewed" })
            requests.Add(new DocumentPageRequest(1, 10, status, Approval: approval));
        foreach (var search in new[] { "invoice", "50%_off", "%", "_", "JOHN", " receipt ", "processing", "nothing-like-this" }) requests.Add(new DocumentPageRequest(1, 20, Search: search));
        foreach (var source in new[] { "Upload", "EMAIL", "none" }) requests.Add(new DocumentPageRequest(1, 20, Source: source));
        requests.Add(new DocumentPageRequest(2, 7, Type: "invoice", Schema: "Invoice Processing"));
        requests.Add(new DocumentPageRequest(3, 25));
        requests.Add(new DocumentPageRequest(99, 10));

        var states = new HashSet<DocumentListState>();
        foreach (var access in Accesses)
        foreach (var request in requests)
        {
            var expected = await memory.GetPageAsync(request, access);
            var actual = await sql.GetPageAsync(request, access);
            Assert.Equal(expected.Documents.Select(d => d.Id), actual.Documents.Select(d => d.Id));
            Assert.Equal(expected.Documents.Select(d => d.AuditTrail.Count), actual.Documents.Select(d => d.AuditTrail.Count));
            Assert.Equal(expected.Total, actual.Total);
            Assert.Equal((expected.ApprovedAutomatically, expected.ApprovedByReview), (actual.ApprovedAutomatically, actual.ApprovedByReview));
            Assert.Equal(expected.States.Where(s => s.Value > 0).OrderBy(s => s.Key), actual.States.Where(s => s.Value > 0).OrderBy(s => s.Key));
            Assert.Equal(expected.Reviews.OrderBy(r => r.Key), actual.Reviews.OrderBy(r => r.Key));
            Assert.Equal(expected.Types.Order(StringComparer.Ordinal), actual.Types.Order(StringComparer.Ordinal));
            Assert.Equal(expected.Schemas.Order(StringComparer.Ordinal), actual.Schemas.Order(StringComparer.Ordinal));
            Assert.Equal(expected.Sources.Order(StringComparer.Ordinal), actual.Sources.Order(StringComparer.Ordinal));
            states.UnionWith(actual.States.Where(s => s.Value > 0).Select(s => s.Key));
        }

        Assert.Equal(Enum.GetValues<DocumentListState>().Length, states.Count);
    });

    [PostgresFact]
    public Task The_other_lists_give_the_same_documents_as_in_memory() => WithStoresAsync(async (memory, sql) =>
    {
        foreach (var access in Accesses)
        {
            foreach (var status in Enum.GetValues<DocumentStatus>())
                Assert.Equal((await memory.GetNewestAsync(status, 5, access)).Select(d => d.Id), (await sql.GetNewestAsync(status, 5, access)).Select(d => d.Id));
            var days = Enumerable.Range(0, 16).Select(day => Start.ToOffset(TimeSpan.FromHours(5.5)).AddDays(day)).ToList();
            Assert.Equal(await memory.CountPerDayAsync(days, access), await sql.CountPerDayAsync(days, access));
        }

        DocumentStatus[] wanted = [DocumentStatus.Completed, DocumentStatus.Failed];
        var headers = await sql.GetHeadersAsync(Start.AddDays(2), Start.AddDays(9), wanted);
        Assert.NotEmpty(headers);
        Assert.Equal((await memory.GetHeadersAsync(Start.AddDays(2), Start.AddDays(9), wanted)).Select(d => (d.Id, d.Status, d.SchemaName, d.DisplayFileName)), headers.Select(d => (d.Id, d.Status, d.SchemaName, d.DisplayFileName)));

        var ids = headers.Take(3).Select(d => d.Id).Reverse().Append(Guid.NewGuid()).ToList();
        Assert.Equal(ids.Take(3), (await sql.GetManyAsync(ids)).Select(d => d.Id));
    });

    private sealed class Contexts(string connection) : IDbContextFactory<BoldIdpDbContext>
    {
        public BoldIdpDbContext CreateDbContext() => new PostgreSqlBoldIdpDbContext(new DbContextOptionsBuilder<PostgreSqlBoldIdpDbContext>().UseNpgsql(connection).Options);
    }

    private static async Task WithStoresAsync(Func<IDocumentListStore, IDocumentListStore, Task> test)
    {
        var connection = TestPostgres.Server + ";Database=boldidp_lists_" + Guid.NewGuid().ToString("N");
        var contexts = new Contexts(connection);
        var store = new PersistentStateStore(contexts, new PersistenceSerializer(), Options.Create(new DatabaseOptions { Provider = "PostgreSql", ConnectionString = connection, ApplyMigrationsOnStartup = true }), NullLogger<PersistentStateStore>.Instance);
        try
        {
            await store.EnsureDatabaseReadyAsync();
            var documents = new DatabaseDocumentRepository(contexts, store);
            var reviews = new DatabaseReviewRepository(contexts, store);
            await SeedAsync(documents, reviews);
            await test(new InMemoryDocumentListStore(documents, reviews), new DatabaseDocumentListStore(contexts, store));
        }
        finally
        {
            await using var db = contexts.CreateDbContext();
            await db.Database.EnsureDeletedAsync();
        }
    }

    private static async Task SeedAsync(DatabaseDocumentRepository documents, DatabaseReviewRepository reviews)
    {
        var random = new Random(7);
        T Pick<T>(params T[] values) => values[random.Next(values.Length)];
        for (var i = 0; i < 200; i++)
        {
            var document = new DocumentContext
            {
                TenantId = Tenant, FileName = "f", OriginalFileName = "f", DisplayFileName = Pick("Invoice 50%_off", "receipt", "INVOICE", "Scan") + $" {i}.pdf",
                DocumentType = Pick<string?>("Invoice", " Invoice ", "Receipt", null, ""), SchemaName = Pick<string?>("Invoice Processing", "invoice processing", "Receipt Processing", null, " "),
                SourceSystem = Pick("", "Email", "email", "Upload"), CreatedBy = Pick("John", "maya"), Status = Pick(Enum.GetValues<DocumentStatus>()),
                // Several share a time, so the order must not depend on chance.
                UploadedAtUtc = Start.AddHours(random.Next(60) * 6), CreatedAt = DateTime.UtcNow
            };
            document.AddAudit("Uploaded", "John");
            if (random.Next(2) == 0) document.AddAudit(HistoryEventTypes.AutoApproved, "System");
            await documents.UpsertAsync(document);

            for (var r = random.Next(3); r > 0; r--)
            {
                var review = Review.Create(Tenant, document.Id, Guid.NewGuid(), "f", "Invoice", [ReviewReason.LowConfidence], [], DateTime.UtcNow.AddMinutes(-random.Next(1000)));
                if (random.Next(2) == 0) review.AcquireLock(Guid.NewGuid(), TimeSpan.FromMinutes(5), DateTime.UtcNow);
                await reviews.SaveAsync(review);
            }
        }
    }
}
