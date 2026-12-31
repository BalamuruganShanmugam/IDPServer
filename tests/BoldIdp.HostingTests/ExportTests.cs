using BoldIdp.Hosting;
using Xunit;
using static BoldIdp.HostingTests.Steps;

namespace BoldIdp.HostingTests;

/// <summary>Exports of approved documents, and the destinations they go to (SV-HOSTING AC-1, AC-8).</summary>
public sealed class ExportTests
{
    [Fact]
    public async Task A_destination_added_later_receives_a_document_that_was_approved_before()
    {
        await using var app = await TestApp.StartAsync();
        var admin = TestApp.Caller(BoldIdpRole.TenantAdmin());
        var documentId = await UploadAsync(app, admin);
        await Assert.ThrowsAsync<BoldIdpConflictException>(() => app.Idp.Exports.ExportDocumentAsync(admin, documentId));
        await AddDestinationAsync(app);
        await ApproveAsync(app, admin, await ReviewOfAsync(app, admin, documentId));
        var first = await WaitForAsync(async () => (await app.Idp.Exports.ListAsync(admin, documentId)).Items.SingleOrDefault());
        await Assert.ThrowsAsync<BoldIdpConflictException>(() => app.Idp.Exports.ExportDocumentAsync(admin, documentId));

        await app.Idp.Destinations.CreateAsync(admin, NewDestination("Added later"));
        var started = await app.Idp.Exports.ExportDocumentAsync(admin, documentId);
        Assert.NotEqual(first.Id, started.ExportId);

        Assert.Equal(started.ExportId, (await app.Idp.Exports.GetHistoryAsync(admin, started.ExportId)).ExportId);
        Assert.Equal(started.ExportId, (await app.Idp.Exports.GetAttemptsAsync(admin, started.ExportId)).ExportId);
        Assert.Contains((await app.Idp.Exports.GetDocumentStatusAsync(admin, documentId)).ExportId!.Value, new[] { first.Id, started.ExportId });
        Assert.NotNull((await app.Idp.Exports.GetMonitoringAsync(admin)).Metrics);

        // Only an export that failed for good can be sent again.
        await Assert.ThrowsAsync<BoldIdpConflictException>(() => app.Idp.Exports.RetryAsync(admin, started.ExportId));
        await Assert.ThrowsAsync<BoldIdpNotFoundException>(() => app.Idp.Exports.RetryAsync(admin, Guid.NewGuid()));

        var limited = TestApp.Caller(BoldIdpRole.ManualReviewOperator("some-other-package"));
        Assert.Empty((await app.Idp.Exports.ListAsync(limited)).Items);
        await Assert.ThrowsAsync<BoldIdpNotFoundException>(() => app.Idp.Exports.GetAsync(limited, started.ExportId));
        await Assert.ThrowsAsync<BoldIdpNotFoundException>(() => app.Idp.Exports.GetHistoryAsync(limited, started.ExportId));
        await Assert.ThrowsAsync<BoldIdpNotFoundException>(() => app.Idp.Exports.GetAttemptsAsync(limited, started.ExportId));
        await Assert.ThrowsAsync<BoldIdpNotFoundException>(() => app.Idp.Exports.GetDocumentStatusAsync(limited, documentId));
    }
}
