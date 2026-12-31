using System.Text;
using BoldIdp.Application.Reviews.Contracts;
using BoldIdp.Domain.Reviews;
using BoldIdp.Hosting;
using Xunit;
using static BoldIdp.HostingTests.Steps;

namespace BoldIdp.HostingTests;

/// <summary>The review features besides the usual approval (SV-HOSTING AC-4, AC-8, AC-9).</summary>
public sealed class ReviewTests
{
    [Fact]
    public async Task A_supervisor_assigns_and_moves_a_review_and_reads_its_history()
    {
        await using var app = await TestApp.StartAsync();
        var supervisor = TestApp.Caller(BoldIdpRole.ProcessingSupervisor(), "Sam");
        var id = await ReviewOfAsync(app, supervisor, await UploadAsync(app, TestApp.Caller(BoldIdpRole.TenantAdmin())));
        var (priya, ravi) = (Guid.NewGuid(), Guid.NewGuid());

        var rowVersion = (await app.Idp.Reviews.GetAsync(supervisor, id)).Review.RowVersion;
        await Assert.ThrowsAsync<BoldIdpConflictException>(() => app.Idp.Reviews.AssignAsync(supervisor, id, priya, Convert.ToBase64String(new byte[8])));
        Assert.Equal(priya, (await app.Idp.Reviews.AssignAsync(supervisor, id, priya, rowVersion)).AssignedTo);
        Assert.Single((await app.Idp.Reviews.ListAsync(TestApp.Caller(BoldIdpRole.ManualReviewOperator(), "Priya", priya), new ReviewFilter { AssignedTo = "me" })).Items);

        rowVersion = (await app.Idp.Reviews.GetAsync(supervisor, id)).Review.RowVersion;
        await app.Idp.Reviews.ReassignAsync(supervisor, id, ravi, "Priya is on holiday", rowVersion);
        Assert.Single((await app.Idp.Reviews.ListAsync(supervisor, new ReviewFilter { AssignedTo = ravi.ToString() })).Items);

        await WaitForAsync(async () => (await app.Idp.Reviews.GetAuditAsync(supervisor, id, pageSize: 50)).Items.FirstOrDefault(e => e.EventType == nameof(ReviewReassigned)));
        Assert.NotEmpty(await app.Idp.Reviews.GetHistoryAsync(supervisor, id));
        var file = await app.Idp.Reviews.ExportAuditAsync(supervisor, id, "csv");
        Assert.Contains(nameof(ReviewReassigned), Encoding.UTF8.GetString(file.Content), StringComparison.Ordinal);
        await Assert.ThrowsAsync<BoldIdpValidationException>(() => app.Idp.Reviews.ExportAuditAsync(supervisor, id, "docx"));
        Assert.Equal(1, (await app.Idp.Reviews.GetStatsAsync(supervisor)).ByStatus.Values.Sum());
    }

    [Fact]
    public async Task A_review_is_rejected_with_a_reason()
    {
        await using var app = await TestApp.StartAsync();
        var priya = TestApp.Caller(BoldIdpRole.ManualReviewOperator());
        var id = await ReviewOfAsync(app, priya, await UploadAsync(app, TestApp.Caller(BoldIdpRole.TenantAdmin())));
        var opened = await app.Idp.Reviews.LockAsync(priya, id);
        var rejection = new RejectReview
        {
            Reason = "Duplicate invoice",
            RowVersion = opened.RowVersion,
            SessionId = opened.SessionId,
            LockGeneration = opened.LockGeneration
        };

        await Assert.ThrowsAsync<BoldIdpValidationException>(() => app.Idp.Reviews.RejectAsync(priya, id, rejection with { Reason = "" }));
        await Assert.ThrowsAsync<BoldIdpLockedException>(() => app.Idp.Reviews.RejectAsync(TestApp.Caller(BoldIdpRole.ManualReviewOperator()), id, rejection with { SessionId = null, LockGeneration = null }));
        Assert.Equal(ReviewStatus.Rejected, (await app.Idp.Reviews.RejectAsync(priya, id, rejection)).ReviewStatus);
        await Assert.ThrowsAsync<BoldIdpConflictException>(() => app.Idp.Reviews.LockAsync(priya, id));
    }

    [Fact]
    public async Task Changes_are_checked_without_saving_and_an_unknown_schema_or_reason_is_refused()
    {
        await using var app = await TestApp.StartAsync();
        var priya = TestApp.Caller(BoldIdpRole.ManualReviewOperator());
        var id = await ReviewOfAsync(app, priya, await UploadAsync(app, TestApp.Caller(BoldIdpRole.TenantAdmin())));
        var opened = await app.Idp.Reviews.LockAsync(priya, id);
        var before = await app.Idp.Reviews.GetAsync(priya, id);
        var field = before.Fields.First(f => f.FieldName == "InvoiceDate");

        await app.Idp.Reviews.ValidateAsync(priya, id, [new ModifiedFieldDto(field.FieldId, "2026-03-14", null, ReviewFieldAction.Correct)]);
        Assert.Equal(before.Review.RowVersion, (await app.Idp.Reviews.GetAsync(priya, id)).Review.RowVersion);

        var error = await Record.ExceptionAsync(() => app.Idp.Reviews.ChooseSchemaAsync(priya, id, new ChooseReviewSchema
        {
            SchemaName = "NoSuchSchema",
            RowVersion = opened.RowVersion,
            SessionId = opened.SessionId,
            LockGeneration = opened.LockGeneration
        }));
        Assert.True(error is BoldIdpValidationException or BoldIdpConflictException, error?.ToString());
        await Assert.ThrowsAsync<BoldIdpValidationException>(() => app.Idp.Reviews.UnlockAsync(priya, id, opened.SessionId, "bored"));
        await app.Idp.Reviews.UnlockAsync(priya, id, opened.SessionId, "exit");
    }

    [Fact]
    public async Task A_supervisor_limited_to_another_schema_does_not_find_the_review()
    {
        await using var app = await TestApp.StartAsync();
        var admin = TestApp.Caller(BoldIdpRole.TenantAdmin());
        var id = await ReviewOfAsync(app, admin, await UploadAsync(app, admin));
        var rowVersion = (await app.Idp.Reviews.GetAsync(admin, id)).Review.RowVersion;
        var limited = TestApp.Caller(BoldIdpRole.ProcessingSupervisor("some-other-package"));

        await Assert.ThrowsAsync<BoldIdpNotFoundException>(() => app.Idp.Reviews.AssignAsync(limited, id, Guid.NewGuid(), rowVersion));
        await Assert.ThrowsAsync<BoldIdpNotFoundException>(() => app.Idp.Reviews.GetAuditAsync(limited, id));
        await Assert.ThrowsAsync<BoldIdpNotFoundException>(() => app.Idp.Reviews.GetHistoryAsync(limited, id));
        await Assert.ThrowsAsync<BoldIdpNotFoundException>(() => app.Idp.Reviews.ExportAuditAsync(limited, id, "json"));
        await Assert.ThrowsAsync<BoldIdpNotFoundException>(() => app.Idp.Reviews.ValidateAsync(limited, id, []));
        await Assert.ThrowsAsync<BoldIdpNotFoundException>(() => app.Idp.Reviews.RejectAsync(limited, id, new RejectReview { Reason = "x", RowVersion = rowVersion }));
    }
}
