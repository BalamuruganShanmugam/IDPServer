using System.Net;
using BoldIdp.Application.Abstractions;
using BoldIdp.Application.ApiIntake;
using BoldIdp.Application.Contracts.Integrations;
using BoldIdp.Application.EmailIntake;
using BoldIdp.Application.FolderIntake;
using BoldIdp.Application.SftpIntake;
using BoldIdp.Hosting;
using Xunit;

namespace BoldIdp.HostingTests;

/// <summary>Every method of the sources, up to the document that arrives. Outside services are stand-ins (SV-HOSTING AC-4, AC-15).</summary>
public sealed class SourceManagementTests
{
    private static readonly BoldIdpCaller Admin = TestApp.Caller(BoldIdpRole.TenantAdmin(), "Asha");

    [Fact]
    public async Task A_file_in_a_watched_folder_becomes_a_document()
    {
        var root = Directory.CreateTempSubdirectory("boldidp-watched-").FullName;
        try
        {
            var folder = Directory.CreateDirectory(Path.Combine(root, "invoices")).FullName;
            await using var app = await TestApp.StartAsync(change: o =>
            {
                o.Settings["FolderIntake:AllowedRoots:0"] = root;
                o.Settings["FolderIntake:TickSeconds"] = "1";
            });
            var sources = app.Idp.FolderSources;
            var request = new FolderSourceRequest { Name = "Scanner", Path = folder, FileTypes = ["PDF"], SettleSeconds = 10, PollIntervalMinutes = 1, Enabled = false };

            Assert.Equal([root], (await sources.GetSettingsAsync(Admin)).AllowedRoots);
            Assert.Equal(["invoices"], (await sources.BrowseAsync(Admin, root)).Folders.Select(Path.GetFileName));
            Assert.True((await sources.TestAsync(Admin, request)).Succeeded);
            Assert.False((await sources.TestAsync(Admin, request with { Path = Path.Combine(root, "missing") })).Succeeded);

            var created = await sources.CreateAsync(Admin, request);
            Assert.Equal(created.Id, Assert.Single(await sources.ListAsync(Admin)).Id);
            Assert.Equal("Copier", (await sources.UpdateAsync(Admin, created.Id, request with { Name = "Copier" })).Name);
            Assert.Equal("Copier", (await sources.GetAsync(Admin, created.Id)).Name);

            var file = Path.Combine(folder, "invoice.pdf");
            await File.WriteAllBytesAsync(file, Steps.Invoice);
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(-5));
            Assert.True((await sources.ResumeAsync(Admin, created.Id)).Enabled);
            await Steps.WaitForAsync(async () =>
            {
                await sources.CheckNowAsync(Admin, created.Id);
                return (await sources.GetAsync(Admin, created.Id)).ImportedToday == 1 ? "imported" : null;
            });
            Assert.False(File.Exists(file));
            Assert.True(File.Exists(Path.Combine(folder, "Processed", "invoice.pdf")));

            Assert.False((await sources.PauseAsync(Admin, created.Id)).Enabled);
            await sources.DeleteAsync(Admin, created.Id);
            await Assert.ThrowsAsync<BoldIdpNotFoundException>(() => sources.GetAsync(Admin, created.Id));
        }
        finally
        {
            TestApp.DeleteFolder(root);
        }
    }

    [Fact]
    public async Task A_file_on_an_sftp_server_becomes_a_document()
    {
        var server = new SftpStandIn { Password = "made-up" };
        await using var app = await TestApp.StartAsync(change: o =>
        {
            o.Use<ISftpConnector>(server);
            o.Settings["SftpIntake:SchedulerTickSeconds"] = "1";
            o.Settings["SftpIntake:StabilitySeconds"] = "1";
        });
        var sources = app.Idp.SftpSources;
        var request = new SftpSourceRequest { Name = "Vendor", Host = "sftp.example.test", Username = "vendor", Password = "made-up", HostKeyFingerprint = SftpStandIn.Fingerprint };

        Assert.True((await sources.TestAsync(Admin, request)).Succeeded);
        Assert.False((await sources.TestAsync(Admin, request with { Password = "wrong" })).Succeeded);

        var created = await sources.CreateAsync(Admin, request);
        Assert.True(created.HasPassword);
        Assert.Equal(created.Id, Assert.Single(await sources.ListAsync(Admin)).Id);
        // Without a password the saved one stays.
        var changed = await sources.UpdateAsync(Admin, created.Id, request with { Name = "Vendor 2", Password = null });
        Assert.Equal(("Vendor 2", true), (changed.Name, changed.HasPassword));

        server.Files["/incoming/invoice.pdf"] = Steps.Invoice;
        Assert.True((await sources.ResumeAsync(Admin, created.Id)).Enabled);
        await Steps.WaitForAsync(async () =>
        {
            await sources.CheckNowAsync(Admin, created.Id);
            return (await sources.GetAsync(Admin, created.Id)).ImportedToday == 1 ? "imported" : null;
        });
        await Steps.WaitForAsync(() => Task.FromResult(server.Files.Keys.SingleOrDefault(f => f.StartsWith("/processed/", StringComparison.Ordinal))));

        Assert.False((await sources.PauseAsync(Admin, created.Id)).Enabled);
        await sources.DeleteAsync(Admin, created.Id);
        await Assert.ThrowsAsync<BoldIdpNotFoundException>(() => sources.GetAsync(Admin, created.Id));
    }

    [Fact]
    public async Task A_person_signs_in_to_a_mailbox()
    {
        const string App = "https://app.example.test";
        await using var app = await TestApp.StartAsync(change: o =>
        {
            o.Settings["App:PublicUrl"] = App;
            o.Use<IMailboxOAuthProvider>(new MailboxSignInStandIn("invoices@example.test"));
        });
        var sources = app.Idp.EmailSources;

        var started = await sources.StartSignInAsync(Admin, "microsoft", App);
        Assert.Contains(Uri.EscapeDataString(App + "/api/v1/email-sources/oauth/microsoft/callback"), started.AuthorizationUrl, StringComparison.Ordinal);
        Assert.Equal("Pending", (await sources.GetSignInResultAsync(Admin, started.State)).Status);
        Assert.Equal("Completed", (await sources.FinishSignInAsync("microsoft", "code", started.State)).Result.Status);

        var done = await sources.GetSignInResultAsync(Admin, started.State);
        Assert.Equal(("Completed", "invoices@example.test"), (done.Status, done.Account));
        // The new source takes the mailbox from the sign-in.
        var source = await sources.CreateAsync(Admin, new EmailSourceRequest { Name = "Invoices", ConnectionId = done.ConnectionId, MailboxAddress = done.Account, AfterImport = "MarkRead", FailedFolder = "Failed", Enabled = false });
        Assert.Equal("invoices@example.test", source.Account);
    }

    [Fact]
    public async Task An_email_source_is_tested_changed_and_signed_in_again()
    {
        await using var app = await TestApp.StartAsync(change: o => o.Settings["EmailIntake:ConnectorMode"] = "Fake");
        var sources = app.Idp.EmailSources;
        var request = new EmailSourceRequest { Name = "Invoices", Account = "invoices@example.test", MailboxAddress = "invoices@example.test", AfterImport = "MarkRead", FailedFolder = "Failed" };

        Assert.True((await sources.TestAsync(Admin, request)).Succeeded);
        Assert.False((await sources.TestAsync(Admin, request with { Folder = "No such folder" })).Succeeded);
        var created = await sources.CreateAsync(Admin, request);
        Assert.Equal("Bills", (await sources.UpdateAsync(Admin, created.Id, request with { Name = "Bills" })).Name);
        Assert.Equal("bills@example.test", (await sources.ReconnectAsync(Admin, created.Id, "bills@example.test")).Account);
        var saved = await sources.GetAsync(Admin, created.Id);
        Assert.Equal(("Bills", "bills@example.test"), (saved.Name, saved.Account));
        await Assert.ThrowsAsync<BoldIdpValidationException>(() => sources.ReconnectAsync(Admin, created.Id, "not an address"));
        await Assert.ThrowsAsync<BoldIdpNotFoundException>(() => sources.UpdateAsync(Admin, Guid.NewGuid(), request));
    }

    [Fact]
    public async Task A_rest_source_is_changed_and_gets_a_new_signing_secret()
    {
        await using var app = await TestApp.StartAsync();
        var sources = app.Idp.ApiSources;
        Assert.Contains("pdf", (await sources.GetSettingsAsync(Admin)).FileTypes, StringComparer.OrdinalIgnoreCase);
        var created = await sources.CreateAsync(Admin, new CreateApiSourceRequest { Name = "ERP", SigningEnabled = true });
        var id = created.Source.Id;

        Assert.Equal(id, Assert.Single(await sources.ListAsync(Admin)).Id);
        await sources.UpdateAsync(Admin, id, new UpdateApiSourceRequest { Name = "ERP 2", AllowedIpRanges = ["10.0.0.0/8"] });
        var saved = await sources.GetAsync(Admin, id);
        Assert.Equal(("ERP 2", "10.0.0.0/8"), (saved.Name, Assert.Single(saved.AllowedIpRanges)));

        var renewed = await sources.RegenerateSigningSecretAsync(Admin, id, new RegenerateCredentialRequest { GracePeriod = "OneHour" });
        Assert.NotEqual(created.HmacSecret, renewed.Value);
        Assert.NotNull(renewed.Source.PreviousHmacSecretExpiresOn);
        Assert.Null((await sources.RevokePreviousSigningSecretAsync(Admin, id)).PreviousHmacSecretExpiresOn);

        await sources.DisableAsync(Admin, id);
        Assert.True((await sources.EnableAsync(Admin, id)).Enabled);
        // The caller is outside the allowed addresses.
        var refused = await sources.ReceiveAsync(new InboundUploadRequest(created.Source.PublicId, IPAddress.Loopback, created.ApiKey, null, null, null, Steps.Invoice, true, [new InboundFile("invoice.pdf", Steps.Invoice)], null));
        Assert.Equal(403, refused.StatusCode);
    }

    [Fact]
    public async Task An_email_of_the_earlier_design_becomes_a_document()
    {
        var mailbox = new MailboxStandIn(Steps.Invoice);
        await using var app = await TestApp.StartAsync(change: o => o.Use<IMailboxReader>(mailbox));
        var sources = app.Idp.OtherSources;
        var settings = new EmailSourceConfig
        {
            DirectoryTenantId = Guid.NewGuid().ToString(),
            ClientId = Guid.NewGuid().ToString(),
            SecretVariableName = "MAIL_SECRET",
            Mailbox = "invoices@example.test",
            AfterImport = MailAfterImport.MarkRead
        };
        Assert.Equal("invoices@example.test", (await sources.TestMailboxAsync(Admin, settings)).Message);
        Assert.Equal("Inbox", Assert.Single(await sources.ListMailboxFoldersAsync(Admin, settings)).Path);
        Assert.Contains("Email", await sources.ListTypesAsync(Admin));
        Assert.Contains("OAuth2", await sources.ListSignInMethodsAsync(Admin));

        var created = await sources.CreateAsync(Admin, Steps.NewSource("Mail") with { SourceType = "Email", ConfigurationJson = settings.ToJson() });
        await sources.UpdateAsync(Admin, created.Id, new UpdateIntegrationSourceRequest { Name = "Mail 2", Version = created.Version });
        Assert.Equal("Mail 2", (await sources.GetAsync(Admin, created.Id)).Name);

        Assert.True((await sources.ActivateEmailAsync(Admin, created.Id)).IsEnabled);
        var run = await Steps.WaitForAsync(async () => (await sources.ListEmailRunsAsync(Admin, created.Id)).FirstOrDefault(r => r.CompletedAtUtc is not null));
        Assert.Equal(("Completed", 1, 1), (run.Status, run.EmailsRead, run.DocumentsCreated));
        Assert.Equal(["mail-1"], mailbox.Read);
        Assert.False((await sources.PauseEmailAsync(Admin, created.Id)).IsEnabled);

        // A person can ask for a check while it is paused. The same email is not imported again.
        await sources.CheckEmailNowAsync(Admin, created.Id);
        await Steps.WaitForAsync(async () => (await sources.ListEmailRunsAsync(Admin, created.Id)).Count(r => r.CompletedAtUtc is not null) > 1 ? "again" : null);
        Assert.Equal(1, (await sources.ListEmailRunsAsync(Admin, created.Id)).Sum(r => r.DocumentsCreated));
    }

    [Fact]
    public async Task A_onedrive_is_tested_and_its_files_are_listed()
    {
        await using var app = await TestApp.StartAsync(change: o => o.Use<IOneDriveService>(new OneDriveStandIn()));
        var drive = new OneDriveFetchOptions { DirectoryTenantId = "t", ClientId = "c", CredentialPath = "DRIVE_SECRET", DriveId = "finance" };

        Assert.Equal("finance", (await app.Idp.OtherSources.TestOneDriveAsync(Admin, drive)).UserDisplayName);
        Assert.Equal("invoice.pdf", Assert.Single(await app.Idp.OtherSources.ListOneDriveFilesAsync(Admin, drive)).Name);
        // Microsoft refuses the app, not the caller.
        await Assert.ThrowsAsync<BoldIdpValidationException>(() => app.Idp.OtherSources.TestOneDriveAsync(Admin, drive with { DriveId = "refused" }));
    }
}
