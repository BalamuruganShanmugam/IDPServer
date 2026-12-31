using System.Net;
using System.Text.Json;
using BoldIdp.Application.ApiIntake;
using BoldIdp.Application.Contracts.Integrations;
using BoldIdp.Application.EmailIntake;
using BoldIdp.Application.FolderIntake;
using BoldIdp.Application.SftpIntake;
using BoldIdp.Hosting;
using Xunit;

namespace BoldIdp.HostingTests;

/// <summary>Where documents come from, managed by the app (SV-HOSTING AC-4, AC-15).</summary>
public sealed class SourceTests
{
    [Fact]
    public async Task Another_system_sends_a_document_with_the_key_of_a_rest_source()
    {
        await using var app = await TestApp.StartAsync();
        var admin = TestApp.Caller(BoldIdpRole.TenantAdmin(), "Asha");
        var sources = app.Idp.ApiSources;

        var created = await sources.CreateAsync(admin, new CreateApiSourceRequest { Name = "ERP" });
        var id = created.Source.PublicId;
        var refused = await sources.ReceiveAsync(Upload(id, "wrong key"));
        var accepted = await sources.ReceiveAsync(Upload(id, created.ApiKey));

        Assert.Equal(401, refused.StatusCode);
        Assert.Equal(202, accepted.StatusCode);
        var document = JsonDocument.Parse(accepted.RawJson!).RootElement.GetProperty("documentId").GetGuid();
        Assert.Equal(200, (await sources.GetReceivedStatusAsync(new InboundStatusRequest(id, IPAddress.Loopback, created.ApiKey, document))).StatusCode);
        Assert.Equal(document, (await app.Idp.Documents.GetAsync(admin, document)).DocumentId);
        Assert.NotEmpty(await sources.ListRequestsAsync(admin, created.Source.Id));

        var renewed = await sources.RegenerateKeyAsync(admin, created.Source.Id, new RegenerateCredentialRequest());
        Assert.NotEqual(created.ApiKey, renewed.Value);
        await sources.RevokePreviousKeyAsync(admin, created.Source.Id);
        Assert.Equal(401, (await sources.ReceiveAsync(Upload(id, created.ApiKey))).StatusCode);

        Assert.NotEmpty((await sources.EnableSigningAsync(admin, created.Source.Id)).Value);
        Assert.False((await sources.DisableSigningAsync(admin, created.Source.Id)).SigningEnabled);
        Assert.False((await sources.DisableAsync(admin, created.Source.Id)).Enabled);
        await sources.DeleteAsync(admin, created.Source.Id);
        await Assert.ThrowsAsync<BoldIdpNotFoundException>(() => sources.GetAsync(admin, created.Source.Id));
        var actions = await app.Idp.AdminAudit.ListAsync(admin);
        Assert.Contains(actions.Items, a => a.ActorName == "Asha" && a.TargetName == "ERP");

        static InboundUploadRequest Upload(string id, string key) =>
            new(id, IPAddress.Loopback, key, null, null, null, Steps.Invoice, true, [new InboundFile("invoice.pdf", Steps.Invoice)], null);
    }

    [Fact]
    public async Task A_wrong_value_names_the_field_for_every_kind_of_source()
    {
        await using var app = await TestApp.StartAsync();
        var admin = TestApp.Caller(BoldIdpRole.TenantAdmin());

        await HasFieldAsync(() => app.Idp.ApiSources.CreateAsync(admin, new CreateApiSourceRequest()));
        await HasFieldAsync(() => app.Idp.SftpSources.CreateAsync(admin, new SftpSourceRequest()));
        await HasFieldAsync(() => app.Idp.FolderSources.CreateAsync(admin, new FolderSourceRequest()));
        await HasFieldAsync(() => app.Idp.EmailSources.CreateAsync(admin, new EmailSourceRequest()));

        static async Task HasFieldAsync(Func<Task> call)
        {
            var error = await Assert.ThrowsAsync<BoldIdpValidationException>(call);
            Assert.NotEmpty(error.Errors);
            Assert.All(error.Errors, e => Assert.NotEmpty(e.Field));
        }
    }

    [Fact]
    public async Task An_email_source_is_created_paused_and_deleted()
    {
        await using var app = await TestApp.StartAsync(change: o => o.Settings["EmailIntake:ConnectorMode"] = "Fake");
        var admin = TestApp.Caller(BoldIdpRole.TenantAdmin());
        var sources = app.Idp.EmailSources;

        var created = await sources.CreateAsync(admin, new EmailSourceRequest { Name = "Invoices", Account = "invoices@example.test", MailboxAddress = "invoices@example.test", AfterImport = "MarkRead", FailedFolder = "Failed" });

        Assert.Equal(created.Id, Assert.Single(await sources.ListAsync(admin)).Id);
        Assert.NotEqual(created.Status, (await sources.PauseAsync(admin, created.Id)).Status);
        await sources.ResumeAsync(admin, created.Id);
        await sources.CheckNowAsync(admin, created.Id);
        Assert.NotEmpty(await sources.ListFoldersAsync(admin, created.Type, created.Account));
        Assert.Empty((await sources.ListActivityAsync(admin, Guid.NewGuid())).Items);
        await sources.DeleteAsync(admin, created.Id);
        await Assert.ThrowsAsync<BoldIdpNotFoundException>(() => sources.GetAsync(admin, created.Id));
    }

    [Fact]
    public async Task A_mailbox_sign_in_starts_only_for_the_apps_own_address_and_an_unknown_one_is_refused()
    {
        await using var app = await TestApp.StartAsync(change: o => o.Settings["App:PublicUrl"] = "https://app.example.test");
        var admin = TestApp.Caller(BoldIdpRole.TenantAdmin());
        var sources = app.Idp.EmailSources;

        await Assert.ThrowsAsync<BoldIdpValidationException>(() => sources.StartSignInAsync(admin, "microsoft", "https://other.example.test"));
        await Assert.ThrowsAsync<BoldIdpNotFoundException>(() => sources.GetSignInResultAsync(admin, "unknown"));
        Assert.Equal("Failed", (await sources.FinishSignInAsync("microsoft", "code", "unknown")).Result.Status);
        Assert.NotEmpty((await sources.GetSettingsAsync(admin)).Providers);
    }

    [Fact]
    public async Task The_sources_of_the_earlier_design_can_still_be_managed()
    {
        await using var app = await TestApp.StartAsync();
        var admin = TestApp.Caller(BoldIdpRole.TenantAdmin(), "Asha");
        var sources = app.Idp.OtherSources;
        var request = Steps.NewSource("Contracts");

        var created = await sources.CreateAsync(admin, request);

        Assert.DoesNotContain("hidden", created.ConfigurationJson, StringComparison.Ordinal);
        await Assert.ThrowsAsync<BoldIdpConflictException>(() => sources.CreateAsync(admin, request));
        var wrong = await Assert.ThrowsAsync<BoldIdpValidationException>(() => sources.CreateAsync(admin, request with { Name = "Other", ConfigurationJson = """{"accountType":"Personal"}""" }));
        Assert.Equal("configuration.accountType", Assert.Single(wrong.Errors).Field);
        Assert.Equal("NotTested", (await sources.TestAsync(admin, created.Id)).Result);
        Assert.Single(await sources.ListByTypeAsync(admin, "sharepoint"));
        // It is not an email source, so the email methods do not know it.
        await Assert.ThrowsAsync<BoldIdpNotFoundException>(() => sources.ActivateEmailAsync(admin, created.Id));
        Assert.NotEmpty((await Assert.ThrowsAsync<BoldIdpValidationException>(() => sources.TestMailboxAsync(admin, new EmailSourceConfig()))).Errors);
        await sources.DeleteAsync(admin, created.Id);
        Assert.DoesNotContain(await sources.ListAsync(admin), s => s.Id == created.Id);
    }

    [DatabaseFact]
    public async Task An_older_source_that_someone_else_changed_first_is_a_conflict()
    {
        await using var app = await TestApp.StartAsync();
        var admin = TestApp.Caller(BoldIdpRole.TenantAdmin());
        var created = await app.Idp.OtherSources.CreateAsync(admin, Steps.NewSource("Contracts"));
        var change = new UpdateIntegrationSourceRequest { Name = "Renamed", Version = created.Version };

        Assert.Equal("Renamed", (await app.Idp.OtherSources.UpdateAsync(admin, created.Id, change)).Name);
        await Assert.ThrowsAsync<BoldIdpConflictException>(() => app.Idp.OtherSources.UpdateAsync(admin, created.Id, change with { Name = "Too late" }));
    }

    [Fact]
    public async Task A_folder_outside_the_allowed_ones_is_refused()
    {
        var allowed = Path.Combine(Path.GetTempPath(), "boldidp-allowed");
        await using var app = await TestApp.StartAsync(change: o => o.Settings["FolderIntake:AllowedRoots:0"] = allowed);
        var admin = TestApp.Caller(BoldIdpRole.TenantAdmin());

        await Assert.ThrowsAsync<BoldIdpValidationException>(() => app.Idp.FolderSources.BrowseAsync(admin, Path.GetTempPath()));
        await Assert.ThrowsAsync<BoldIdpNotFoundException>(() => app.Idp.FolderSources.PauseAsync(admin, Guid.NewGuid()));
        await Assert.ThrowsAsync<BoldIdpNotFoundException>(() => app.Idp.SftpSources.PauseAsync(admin, Guid.NewGuid()));
        Assert.NotNull(await app.Idp.SftpSources.GetSettingsAsync(admin));
    }
}
