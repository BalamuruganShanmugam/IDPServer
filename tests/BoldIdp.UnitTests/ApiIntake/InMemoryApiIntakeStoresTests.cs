using BoldIdp.Application.ApiIntake;
using BoldIdp.Domain.ApiIntake;
using BoldIdp.Infrastructure.ApiIntake;
using Xunit;

namespace BoldIdp.UnitTests.ApiIntake;

public sealed class InMemoryApiIntakeStoresTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 27, 10, 0, 0, TimeSpan.Zero);
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");

    private static ApiRequestRecord Record(Guid source, string code, int status, DateTimeOffset at, Guid? doc = null, int pages = 0) =>
        new(Guid.NewGuid(), Tenant, source, at, code, status, "f.pdf", "ref", doc, pages, "203.0.113.1");

    [Fact]
    public async Task Repository_finds_by_public_id_and_filters_by_tenant()
    {
        var repo = new InMemoryApiSourceRepository();
        var source = ApiSource.Create(Tenant, "src_AAAAAAAAAAAAAAAAAAAAAAAA", new ApiSourceSettings("Name", "", 50, Array.Empty<string>()), "h", "l4", null, null, Now);
        await repo.SaveAsync(source);
        Assert.NotNull(await repo.FindByPublicIdAsync("src_AAAAAAAAAAAAAAAAAAAAAAAA"));
        Assert.Null(await repo.GetAsync(Guid.NewGuid(), source.Id));
        Assert.True(await repo.DeleteAsync(Tenant, source.Id));
        Assert.Null(await repo.FindByPublicIdAsync("src_AAAAAAAAAAAAAAAAAAAAAAAA"));
    }

    [Fact]
    public async Task Log_counts_and_finds()
    {
        var log = new InMemoryApiRequestLog();
        var source = Guid.NewGuid();
        var doc = Guid.NewGuid();
        await log.AddAsync(Record(source, "Accepted", 202, Now.AddHours(-2), doc, 3));
        await log.AddAsync(Record(source, "IdempotentReplay", 202, Now.AddHours(-1), doc));
        await log.AddAsync(Record(source, "ApiKeyInvalid", 401, Now.AddHours(-1)));
        await log.AddAsync(Record(source, "Accepted", 202, Now.AddDays(-3), Guid.NewGuid(), 2));
        var counts = await log.CountAsync(source, Now);
        Assert.Equal(new ApiSourceCounts(1, 1, 2, Now.AddHours(-2)), counts);
        Assert.NotNull(await log.FindAcceptedAsync(source, doc));
        Assert.Equal("ApiKeyInvalid", (await log.LastRejectedAsync(source))!.ResultCode);
        Assert.Equal(5, await log.SumAcceptedPagesAsync(Tenant, Now.AddDays(-30)));
        Assert.Equal(3, await log.SumAcceptedPagesAsync(Tenant, Now.AddDays(-1)));
    }

    [Fact]
    public async Task Log_drops_records_older_than_90_days()
    {
        var log = new InMemoryApiRequestLog();
        var source = Guid.NewGuid();
        await log.AddAsync(Record(source, "Accepted", 202, Now.AddDays(-91)));
        await log.AddAsync(Record(source, "Accepted", 202, Now));
        Assert.Single(await log.ListAsync(source, 100));
    }

    [Fact]
    public async Task Idempotency_rejects_duplicates_and_forgets_after_7_days()
    {
        var store = new InMemoryApiIdempotencyStore();
        var source = Guid.NewGuid();
        var entry = new ApiIdempotencyEntry(source, "INV-1", "abc", Guid.NewGuid(), "{}", Now);
        Assert.True(await store.TryAddAsync(entry));
        Assert.False(await store.TryAddAsync(entry with { FileSha256 = "def" }));
        Assert.NotNull(await store.GetAsync(source, "INV-1", Now.AddDays(6)));
        Assert.Null(await store.GetAsync(source, "INV-1", Now.AddDays(8)));
    }
}

