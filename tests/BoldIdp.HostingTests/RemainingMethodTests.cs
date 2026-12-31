using BoldIdp.Application.Abstractions;
using BoldIdp.Application.Ai;
using BoldIdp.Application.Contracts.Integrations;
using BoldIdp.Application.Identity;
using BoldIdp.Domain;
using BoldIdp.Hosting;
using Xunit;
using static BoldIdp.HostingTests.Steps;

namespace BoldIdp.HostingTests;

/// <summary>Methods of documents, reviews, exports, destinations, users, AI and monitoring that the longer tests do not pass (SV-HOSTING AC-15).</summary>
public sealed class RemainingMethodTests
{
    private static readonly BoldIdpCaller Admin = TestApp.Caller(BoldIdpRole.TenantAdmin(), "Asha");

    [Fact]
    public async Task The_text_that_ocr_read_is_given_back()
    {
        await using var app = await TestApp.StartAsync(change: o => o.Use<IOcrProvider>(new OcrStandIn("INVOICE from OCR")));
        Assert.Equal("INVOICE from OCR", (await app.Idp.Documents.GetOcrTextAsync(Admin, await UploadAsync(app, Admin))).RawText);
    }

    [Fact]
    public async Task A_person_corrects_the_type_of_a_document()
    {
        await using var app = await TestApp.StartAsync();
        var documentId = await UploadAsync(app, Admin);
        var other = (await app.Idp.Schemas.ListAsync(Admin)).Items.First(s => s.SchemaName.Contains("Receipt", StringComparison.Ordinal));
        var type = (await app.Idp.Schemas.GetAsync(Admin, other.Id)).Schema.DocumentType;
        await Assert.ThrowsAsync<BoldIdpValidationException>(() => app.Idp.Documents.ChangeTypeAsync(Admin, documentId, "No such type", "why"));
        await app.Idp.Documents.ChangeTypeAsync(Admin, documentId, type, "It is a receipt");

        await WaitForAsync(async () => (await app.Idp.Documents.GetClassificationAsync(Admin, documentId)).DocumentType == type ? type : null);
    }

    [Fact]
    public async Task A_person_picks_one_of_two_schemas_that_both_fit()
    {
        await using var app = await TestApp.StartAsync();
        var schemas = app.Idp.Schemas;
        var builtIn = (await schemas.ListAsync(Admin)).Items.Single(p => p.SchemaName == "Invoice Processing");
        var own = await schemas.DuplicateAsync(Admin, builtIn.Id, "Our Invoice");
        await schemas.EnableAsync(Admin, own.Summary.Id);
        var documentId = await UploadAsync(app, Admin);
        var reviewId = await ReviewOfAsync(app, Admin, documentId);
        var opened = await app.Idp.Reviews.LockAsync(Admin, reviewId);
        var choice = (await app.Idp.Reviews.GetAsync(Admin, reviewId)).SchemaChoice!;
        var other = choice.Candidates.First(c => !c.Current).SchemaName;

        ChooseReviewSchema Pick(string schema) => new() { SchemaName = schema, RowVersion = opened.RowVersion, SessionId = opened.SessionId, LockGeneration = opened.LockGeneration };
        await Assert.ThrowsAsync<BoldIdpValidationException>(() => app.Idp.Reviews.ChooseSchemaAsync(Admin, reviewId, Pick("No such schema")));
        var picked = await app.Idp.Reviews.ChooseSchemaAsync(Admin, reviewId, Pick(other));

        Assert.Equal((other, true), (picked.SchemaName, picked.Reprocessing));
        // The document gets a new review with the picked schema.
        var next = await WaitForAsync(async () => (await app.Idp.Reviews.ListAsync(Admin)).Items.FirstOrDefault(r => r.DocumentId == documentId && r.ReviewId != reviewId));
        Assert.Equal(other, (await app.Idp.Reviews.GetAsync(Admin, next.ReviewId)).SchemaChoice!.Candidates.Single(c => c.Current).SchemaName);
    }

    [Fact]
    public async Task A_failed_export_is_sent_again()
    {
        var database = new DatabaseStandIn { Down = true };
        await using var app = await TestApp.StartAsync(change: o =>
        {
            o.Use<IDatabaseDestinationDispatcher>(database);
            o.Settings["ExportScheduler:PollIntervalSeconds"] = "1";
        });
        await app.Idp.Destinations.CreateAsync(Admin, NewDestination("Warehouse", DatabaseStandIn.Configuration) with { DestinationType = "SqlDatabase", AuthMethod = "EnvironmentVariable" });
        var documentId = await UploadAsync(app, Admin);
        await ApproveAsync(app, Admin, await ReviewOfAsync(app, Admin, documentId));
        var exports = app.Idp.Exports;
        // Bold IDP tries three times by itself.
        var failed = await WaitForAsync(async () => (await exports.ListAsync(Admin, documentId)).Items.SingleOrDefault(e => e.Status.ToString() == "FailedPermanent"));

        database.Down = false;
        await exports.RetryAsync(Admin, failed.Id);

        await WaitForAsync(async () => (await exports.GetAsync(Admin, failed.Id)).Status.ToString() == "Exported" ? "sent" : null);
    }

    [Fact]
    public async Task A_destination_is_tried_before_it_is_saved()
    {
        await using var app = await TestApp.StartAsync(change: o => o.Use<IDatabaseDestinationDispatcher>(new DatabaseStandIn()));
        var destinations = app.Idp.Destinations;
        var request = new AdHocDestinationRequest
        {
            DestinationType = "SqlDatabase",
            ConfigurationJson = DatabaseStandIn.Configuration
        };

        Assert.Equal("Success", (await destinations.TestUnsavedAsync(Admin, request)).Result);
        Assert.Equal("Success", (await destinations.SendSampleAsync(Admin, request)).Result);
        Assert.Equal("Invoices", Assert.Single(await destinations.ListTablesAsync(Admin, request)).Name);
        Assert.Equal(new DatabaseColumn("Number", "Invoices", true), Assert.Single(await destinations.DiscoverColumnsAsync(Admin, request)));
        var table = (await destinations.InspectTablesAsync(Admin, request)).Main;
        Assert.Equal(("Invoices", true, false), (table.Table, table.Exists, table.Managed));
    }

    [Fact]
    public async Task A_user_is_changed_and_gets_the_emails()
    {
        var mail = new MailServerStandIn();
        await using var app = await TestApp.StartAsync(BoldIdpSignIn.BoldIdp, o =>
        {
            o.Settings["App:PublicUrl"] = "https://app.example.test";
            o.Use<IInvitationEmailSender>(mail);
        });
        const string Address = "10.1.2.3";
        var admin = BoldIdpCaller.FromSession((await app.Idp.Auth.LoginAsync(TestApp.AdminEmail, TestApp.AdminPassword, Address)).AccessToken);
        var users = app.Idp.Users;

        Assert.Contains(await users.ListSchemaOptionsAsync(admin), s => s.Name == "Invoice Processing");
        var user = await users.CreateAsync(admin, new CreateUserRequest { Name = "Mei", Email = "mei@example.test", Roles = [new RoleAssignmentDto("DocumentProcessor", true, null)] });
        await users.ResendInvitationAsync(admin, user.Id);
        Assert.Equal(["mei@example.test", "mei@example.test"], mail.Sent.Select(m => m.ToEmail));
        // Only the newest link works.
        var password = TestApp.AdminPassword + "a";
        await app.Idp.Auth.AcceptInvitationAsync(Token(mail.Sent[1].AcceptUrl), password, password, Address);

        await users.UpdateAsync(admin, user.Id, new UpdateUserRequest { Name = "Mei Lin", Email = "mei@example.test", Roles = [new RoleAssignmentDto("ManualReviewOperator", true, null)] });
        var saved = await users.GetAsync(admin, user.Id);
        Assert.Equal(("Mei Lin", "ManualReviewOperator"), (saved.Name, Assert.Single(saved.Roles).Role));
        // A reviewer now, so a review can be given to this person.
        Assert.Contains(await app.Idp.Reviews.ListReviewersAsync(admin), r => r.UserId == user.Id && r.Name == "Mei Lin" && r.OpenReviews == 0);
        var review = await ReviewOfAsync(app, admin, await UploadAsync(app, admin));
        var rowVersion = (await app.Idp.Reviews.GetAsync(admin, review)).Review.RowVersion;
        await Assert.ThrowsAsync<BoldIdpValidationException>(() => app.Idp.Reviews.AssignAsync(admin, review, Guid.NewGuid(), rowVersion));
        Assert.Equal(user.Id, (await app.Idp.Reviews.AssignAsync(admin, review, user.Id, rowVersion)).AssignedTo);

        Assert.Equal("Sent", (await users.SendPasswordResetAsync(admin, user.Id)).Delivery);
        await app.Idp.Auth.InspectPasswordResetAsync(Token(mail.Sent[2].AcceptUrl), Address);

        static string Token(string link) => Uri.UnescapeDataString(link[(link.LastIndexOf('=') + 1)..]);
    }

    [Fact]
    public async Task An_ai_service_is_tried_before_it_is_saved()
    {
        await using var app = await TestApp.StartAsync(change: o => o.Use<IAiClient>(new AiStandIn("made-up-key-1234", """{"ok":true}""")));
        var request = new SaveAiSettingsRequest(true, "OpenAI", null, null, "gpt-4o", "made-up-key-1234");

        var good = await app.Idp.Ai.TestSettingsAsync(Admin, request);
        Assert.True(good.Success, good.Message);
        var refused = await app.Idp.Ai.TestSettingsAsync(Admin, request with { ApiKey = "made-up-key-9999" });
        Assert.Equal((false, "The key was refused."), (refused.Success, refused.Message));
        Assert.False((await app.Idp.Ai.GetSettingsAsync(Admin)).Enabled);
    }

    [Fact]
    public async Task The_numbers_over_time_the_corrections_and_the_sources_are_counted()
    {
        await using var app = await TestApp.StartAsync();
        var documentId = await UploadAsync(app, Admin);
        await ApproveAsync(app, Admin, await ReviewOfAsync(app, Admin, documentId));
        var monitoring = app.Idp.Monitoring;

        Assert.Equal(1, (await monitoring.GetTimeseriesAsync(Admin, "documents", "7d", "day")).Points.Sum(p => p.Value));
        var source = Assert.Single(await monitoring.GetSourceSharesAsync(Admin, "7d"));
        Assert.Equal(1, source.Count);
        // The date and the total were filled in by a person.
        var corrected = await WaitForAsync(async () => await monitoring.GetCorrectionsAsync(Admin, "7d", 10) is { Count: > 0 } found ? found : null);
        Assert.Contains(corrected, c => c.FieldName == "InvoiceDate" && c.CorrectedCount == 1);
    }
}
