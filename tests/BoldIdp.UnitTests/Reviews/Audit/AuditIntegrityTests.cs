using System.Text;
using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Application.Reviews.Audit;
using BoldIdp.Application.Reviews.Authorization;
using BoldIdp.Domain;
using BoldIdp.Domain.Reviews;
using BoldIdp.Infrastructure.Repositories.InMemory;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace BoldIdp.UnitTests.Reviews.Audit;

public class AuditIntegrityTests
{
    private static string Key(byte seed) => Convert.ToBase64String(Enumerable.Repeat(seed, 32).ToArray());

    private static AuditIntegrityService Service(string active, params (string Id, byte Seed)[] keys) =>
        new(Options.Create(new AuditIntegrityOptions { ActiveKeyId = active, Keys = keys.ToDictionary(k => k.Id, k => Key(k.Seed)) }));

    private static ReviewAudit Entry(Guid? tenant = null) => new(Guid.NewGuid(), Guid.NewGuid(), tenant ?? Guid.NewGuid(), "FieldModified", Guid.NewGuid(),
        new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc), new Dictionary<string, string> { ["fieldId"] = Guid.NewGuid().ToString(), ["afterValue"] = "42" });

    [Fact]
    public void Signed_Entry_Verifies()
    {
        var s = Service("k1", ("k1", 1));
        var e = s.Sign(Entry());
        Assert.NotNull(e.Signature);
        Assert.Equal("k1", e.SignatureKeyId);
        Assert.True(s.Verify(e));
    }

    [Fact]
    public void Unsigned_Entry_Fails() => Assert.False(Service("k1", ("k1", 1)).Verify(Entry()));

    [Fact]
    public void Modified_Metadata_Is_Detected()
    {
        var s = Service("k1", ("k1", 1));
        var e = s.Sign(Entry());
        var tampered = e with { Metadata = new Dictionary<string, string>(e.Metadata) { ["afterValue"] = "43" } };
        Assert.False(s.Verify(tampered));
    }

    [Fact]
    public void Modified_Header_Fields_Are_Detected()
    {
        var s = Service("k1", ("k1", 1));
        var e = s.Sign(Entry());
        Assert.False(s.Verify(e with { TenantId = Guid.NewGuid() }));
        Assert.False(s.Verify(e with { ReviewId = Guid.NewGuid() }));
        Assert.False(s.Verify(e with { EventType = "ReviewApproved" }));
        Assert.False(s.Verify(e with { UserId = Guid.NewGuid() }));
        Assert.False(s.Verify(e with { OccurredAt = e.OccurredAt.AddSeconds(1) }));
    }

    // PostgreSQL keeps 6 decimals of a second, SQL Server 7.
    [Fact]
    public void A_New_Entry_Still_Verifies_After_PostgreSql_Stored_Its_Time()
    {
        var s = Service("k1", ("k1", 1));
        var time = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc).AddTicks(1234567);
        var signed = s.Sign(Entry() with { OccurredAt = time });

        Assert.Equal(time.AddTicks(-7), signed.OccurredAt);
        Assert.Equal(DateTimeKind.Utc, signed.OccurredAt.Kind);
        Assert.True(s.Verify(signed));
        Assert.True(s.Verify(signed with { OccurredAt = AsPostgreSqlStores(signed.OccurredAt) }));
    }

    // The signature was made outside this code with the full time 03:04:05.1234567, as the versions before SG-30 was fixed did.
    [Theory]
    [InlineData(1234567, true)] // read back from SQL Server
    [InlineData(1234560, true)] // read back from PostgreSQL: the last decimal is gone
    [InlineData(1234550, false)]
    [InlineData(1234570, false)]
    [InlineData(1234566, false)]
    [InlineData(1234568, false)]
    public void An_Entry_Signed_Before_The_Fix_Verifies_Only_With_Its_Own_Time(int ticks, bool valid)
    {
        var entry = new ReviewAudit(
            Guid.Parse("11111111-1111-1111-1111-111111111111"), Guid.Parse("22222222-2222-2222-2222-222222222222"),
            Guid.Parse("33333333-3333-3333-3333-333333333333"), "FieldModified", Guid.Parse("44444444-4444-4444-4444-444444444444"),
            new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc).AddTicks(ticks), new Dictionary<string, string> { ["afterValue"] = "42" })
        {
            Signature = "wu4St4w+m3CdTDHw5aJUT/GsQNcaCJQxeaVyQYECtag=",
            SignatureKeyId = "k1"
        };
        var s = Service("k1", ("k1", 1));

        Assert.Equal(valid, s.Verify(entry));
        Assert.False(s.Verify(entry with { Metadata = new Dictionary<string, string> { ["afterValue"] = "43" } }));
    }

    private static DateTime AsPostgreSqlStores(DateTime time) => time.AddTicks(-(time.Ticks % TimeSpan.TicksPerMicrosecond));

    [Fact]
    public void Forged_Signature_Is_Detected()
    {
        var s = Service("k1", ("k1", 1));
        Assert.False(s.Verify(s.Sign(Entry()) with { Signature = "AAAA" }));
        Assert.False(s.Verify(s.Sign(Entry()) with { Signature = "not base64!" }));
    }

    [Fact]
    public void Sequence_Is_Not_Part_Of_The_Signature()
    {
        var s = Service("k1", ("k1", 1));
        Assert.True(s.Verify(s.Sign(Entry()) with { Sequence = 99 }));
    }

    [Fact]
    public void Different_Key_Does_Not_Verify()
    {
        var signed = Service("k1", ("k1", 1)).Sign(Entry());
        Assert.False(Service("k1", ("k1", 2)).Verify(signed));
    }

    [Fact]
    public void Key_Rotation_Old_Entries_Still_Verify_And_New_Use_Active_Key()
    {
        var old = Service("k1", ("k1", 1)).Sign(Entry());
        var rotated = Service("k2", ("k1", 1), ("k2", 2));
        Assert.True(rotated.Verify(old));
        var fresh = rotated.Sign(Entry());
        Assert.Equal("k2", fresh.SignatureKeyId);
        Assert.True(rotated.Verify(fresh));
        Assert.False(Service("k2", ("k2", 2)).Verify(old));
    }

    [Fact]
    public void Missing_Or_Weak_Keys_Fail_Closed()
    {
        Assert.Throws<InvalidOperationException>(() => new AuditIntegrityService(Options.Create(new AuditIntegrityOptions())));
        Assert.Throws<InvalidOperationException>(() => new AuditIntegrityService(Options.Create(new AuditIntegrityOptions { ActiveKeyId = "a", Keys = { ["a"] = Convert.ToBase64String(new byte[8]) } })));
        Assert.Throws<InvalidOperationException>(() => new AuditIntegrityService(Options.Create(new AuditIntegrityOptions { ActiveKeyId = "zz", Keys = { ["a"] = Key(1) } })));
        Assert.Throws<InvalidOperationException>(() => new AuditIntegrityService(Options.Create(new AuditIntegrityOptions { ActiveKeyId = "a", Keys = { ["a"] = "%%%" } })));
    }

    [Fact]
    public void Ephemeral_Key_Only_When_Explicitly_Allowed()
    {
        var s = new AuditIntegrityService(Options.Create(new AuditIntegrityOptions { AllowEphemeralKey = true }));
        Assert.True(s.Verify(s.Sign(Entry())));
    }

    [Fact]
    public async Task Drain_Persists_Signature_With_Entry()
    {
        var audit = new InMemoryReviewAuditRepository();
        var s = Service("k1", ("k1", 1));
        var f = new DocumentExtractionField { Id = Guid.NewGuid(), FieldName = "A", FieldValue = "v", Confidence = 0.4m, ValidationStatus = "NeedsReview" };
        var review = Review.Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "d.pdf", "Invoice", new[] { ReviewReason.LowConfidence }, new[] { f }, DateTime.UtcNow);
        await new ReviewEventDrain(audit, new InMemoryReviewEventPublisher(), s).DrainAsync(review, "corr");
        var stored = await audit.GetAuditHistoryAsync(review.TenantId, review.Id);
        Assert.NotEmpty(stored);
        Assert.All(stored, e => Assert.True(s.Verify(e)));
    }

    // ---- export ----
    private static async Task<(ExportReviewAuditQueryHandler H, Review R, InMemoryReviewAuditRepository A, AuditIntegrityService S)> ArrangeExport(Guid tenant)
    {
        var reviews = new InMemoryReviewRepository();
        var audit = new InMemoryReviewAuditRepository();
        var s = Service("k1", ("k1", 1));
        var f = new DocumentExtractionField { Id = Guid.NewGuid(), FieldName = "A", FieldValue = "v", Confidence = 0.4m, ValidationStatus = "NeedsReview" };
        var r = Review.Create(tenant, Guid.NewGuid(), Guid.NewGuid(), "d.pdf", "Invoice", new[] { ReviewReason.LowConfidence }, new[] { f }, DateTime.UtcNow);
        await reviews.SaveAsync(r);
        var t0 = DateTime.UtcNow.AddHours(-3);
        await audit.StoreAuditAsync(s.Sign(new ReviewAudit(Guid.NewGuid(), r.Id, tenant, "ReviewCreated", null, t0, new Dictionary<string, string>())));
        await audit.StoreAuditAsync(s.Sign(new ReviewAudit(Guid.NewGuid(), r.Id, tenant, "FieldModified", Guid.NewGuid(), t0.AddHours(1),
            new Dictionary<string, string> { ["fieldId"] = f.Id.ToString(), ["fieldName"] = "A", ["beforeValue"] = "=cmd,\"x\"", ["afterValue"] = "n" })
        { FieldId = f.Id }));
        await audit.StoreAuditAsync(s.Sign(new ReviewAudit(Guid.NewGuid(), r.Id, tenant, "ReviewApproved", Guid.NewGuid(), t0.AddHours(2), new Dictionary<string, string>())));
        var h = new ExportReviewAuditQueryHandler(new ReviewTenantGuard(reviews, new PlaceholderReviewerRoleLookup()), audit, s,
            new AuditRetentionPolicy(Options.Create(new AuditRetentionOptions())));
        return (h, r, audit, s);
    }

    [Fact]
    public async Task Json_Export_Matches_Query_And_Reports_Retention()
    {
        var tenant = Guid.NewGuid();
        var (h, r, _, _) = await ArrangeExport(tenant);
        var res = await h.Handle(new ExportReviewAuditQuery(tenant, r.Id, "json"), default);
        Assert.Equal("application/json", res.ContentType);
        var doc = System.Text.Json.JsonDocument.Parse(res.Content).RootElement;
        Assert.Equal(3, doc.GetProperty("totalCount").GetInt32());
        Assert.Equal(7, doc.GetProperty("retentionYears").GetInt32());
        Assert.True(doc.GetProperty("integrityVerified").GetBoolean());
        Assert.Equal(new[] { "ReviewCreated", "FieldModified", "ReviewApproved" }, doc.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("eventType").GetString()));
        Assert.All(doc.GetProperty("items").EnumerateArray(), i => Assert.False(string.IsNullOrEmpty(i.GetProperty("signature").GetString())));
    }

    [Fact]
    public async Task Csv_Export_Has_Header_Rows_And_Safe_Escaping()
    {
        var tenant = Guid.NewGuid();
        var (h, r, _, _) = await ArrangeExport(tenant);
        var res = await h.Handle(new ExportReviewAuditQuery(tenant, r.Id, "CSV"), default);
        Assert.Equal("text/csv", res.ContentType);
        var text = Encoding.UTF8.GetString(res.Content);
        var lines = text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.StartsWith("auditId,reviewId,tenantId,eventType", lines[0]);
        Assert.Equal(4, lines.Length);
        Assert.Contains("\"'=cmd,\"\"x\"\"\"", text);
    }

    [Fact]
    public async Task Filters_Event_Field_And_Date_Are_Honoured()
    {
        var tenant = Guid.NewGuid();
        var (h, r, a, _) = await ArrangeExport(tenant);
        var all = await a.GetAuditHistoryAsync(tenant, r.Id);
        var fieldId = all[1].FieldId!.Value.ToString();

        async Task<int> Count(ExportReviewAuditQuery q) =>
            System.Text.Json.JsonDocument.Parse((await h.Handle(q, default)).Content).RootElement.GetProperty("totalCount").GetInt32();

        Assert.Equal(1, await Count(new ExportReviewAuditQuery(tenant, r.Id, "json", EventType: "ReviewApproved")));
        Assert.Equal(1, await Count(new ExportReviewAuditQuery(tenant, r.Id, "json", FieldId: fieldId)));
        Assert.Equal(0, await Count(new ExportReviewAuditQuery(tenant, r.Id, "json", FieldId: Guid.NewGuid().ToString())));
        Assert.Equal(2, await Count(new ExportReviewAuditQuery(tenant, r.Id, "json", From: all[1].OccurredAt.ToString("O"))));
        Assert.Equal(2, await Count(new ExportReviewAuditQuery(tenant, r.Id, "json", To: all[1].OccurredAt.ToString("O"))));
    }

    [Fact]
    public async Task Other_Tenant_Gets_NotFound()
    {
        var (h, r, _, _) = await ArrangeExport(Guid.NewGuid());
        await Assert.ThrowsAsync<BoldIdp.Application.Reviews.Errors.ReviewNotFoundException>(() => h.Handle(new ExportReviewAuditQuery(Guid.NewGuid(), r.Id), default));
    }

    [Fact]
    public async Task Tampered_Entry_Fails_Export()
    {
        var tenant = Guid.NewGuid();
        var (h, r, a, s) = await ArrangeExport(tenant);
        // The store is append-only, so tampering is simulated with a second handler over a store holding a forged entry.
        var forged = new InMemoryReviewAuditRepository();
        var good = (await a.GetAuditHistoryAsync(tenant, r.Id))[0];
        await forged.StoreAuditAsync(good with { Metadata = new Dictionary<string, string> { ["x"] = "tampered" } });
        var reviews = new InMemoryReviewRepository();
        await reviews.SaveAsync(r);
        var h2 = new ExportReviewAuditQueryHandler(new ReviewTenantGuard(reviews, new PlaceholderReviewerRoleLookup()), forged, s, new AuditRetentionPolicy(Options.Create(new AuditRetentionOptions())));
        var ex = await Assert.ThrowsAsync<AuditIntegrityException>(() => h2.Handle(new ExportReviewAuditQuery(tenant, r.Id), default));
        Assert.Single(ex.FailedEntryIds);
    }

    [Theory]
    [InlineData("xml", null, null, null)]
    [InlineData(null, null, null, null)]
    [InlineData("json", "bad", null, null)]
    [InlineData("json", null, "nope", null)]
    [InlineData("json", null, "2026-02-01", "2026-01-01")]
    public void Export_Validator_Rejects_Bad_Input(string? format, string? fieldId, string? from, string? to) =>
        Assert.False(new ExportReviewAuditQueryValidator().Validate(new ExportReviewAuditQuery(Guid.NewGuid(), Guid.NewGuid(), format, null, fieldId, from, to)).IsValid);

    // ---- retention ----
    [Fact]
    public void Retention_Defaults_To_Seven_Years_And_Exposes_Metadata()
    {
        var p = new AuditRetentionPolicy(Options.Create(new AuditRetentionOptions()));
        Assert.Equal(7, p.Metadata.RetentionYears);
        Assert.Equal(new DateTime(2033, 1, 1, 0, 0, 0, DateTimeKind.Utc), p.RetainUntil(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)));
    }

    [Fact]
    public void Retention_Config_Override_Binds_From_Configuration()
    {
        var cfg = new Microsoft.Extensions.Configuration.ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Audit:Retention:RetentionYears"] = "10" }).Build();
        var o = new AuditRetentionOptions();
        cfg.GetSection(AuditRetentionOptions.SectionName).Bind(o);
        Assert.Equal(10, new AuditRetentionPolicy(Options.Create(o)).Metadata.RetentionYears);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(6)]
    [InlineData(-1)]
    [InlineData(101)]
    public void Retention_Invalid_Values_Are_Rejected(int years)
    {
        var o = new AuditRetentionOptions { RetentionYears = years };
        Assert.False(new AuditRetentionOptionsValidator().Validate(null, o).Succeeded);
        Assert.Throws<InvalidOperationException>(() => new AuditRetentionPolicy(Options.Create(o)));
    }
}
