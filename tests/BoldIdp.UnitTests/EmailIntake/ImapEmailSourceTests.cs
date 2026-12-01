using System.Text;
using BoldIdp.Application.EmailIntake;
using BoldIdp.Domain.EmailIntake;
using BoldIdp.Infrastructure.EmailIntake;
using MailKit;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace BoldIdp.UnitTests.EmailIntake;

/// <summary>S-009C v1.2: IMAP (Outlook or Gmail) email sources with OAuth sign-in.</summary>
public sealed class ImapEmailSourceTests
{
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly DateTimeOffset Now = new(2026, 11, 29, 9, 0, 0, TimeSpan.Zero);

    internal static EmailSourceSettings Imap(EmailSourceType type, Func<EmailSourceSettings, EmailSourceSettings>? change = null)
    {
        var s = new EmailSourceSettings("IMAP invoices", type, "ap@contoso.example", null, "Inbox",
            Array.Empty<string>(), null, true, true, AfterImportAction.MarkReadAndArchive, "Processed", "Failed", 3, 5, true);
        return change is null ? s : change(s);
    }

    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Ingestor : IEmailDocumentIngestor
    {
        public HashSet<string> Failing { get; } = new(StringComparer.OrdinalIgnoreCase);

        public Task<Guid> IngestAsync(EmailSource source, MailMessage message, MailAttachment attachment, CancellationToken cancellationToken = default) =>
            Failing.Contains(attachment.FileName) ? throw new InvalidOperationException("damaged file") : Task.FromResult(Guid.NewGuid());
    }

    [Theory]
    [InlineData(EmailSourceType.ImapOutlook, true)]
    [InlineData(EmailSourceType.ImapOutlook, false)]
    [InlineData(EmailSourceType.ImapGmail, true)]
    [InlineData(EmailSourceType.ImapGmail, false)]
    public void Imap_Offers_The_Same_Actions_As_Gmail(EmailSourceType type, bool onlyUnread) =>
        Assert.Equal(EmailIntakeRules.AllowedActions(EmailSourceType.Gmail, onlyUnread), EmailIntakeRules.AllowedActions(type, onlyUnread));

    [Fact]
    public void Imap_Hosts_Are_Outlook_And_Gmail_On_Port_993()
    {
        Assert.Equal("outlook.office365.com", EmailIntakeRules.ImapHost(EmailSourceType.ImapOutlook));
        Assert.Equal("imap.gmail.com", EmailIntakeRules.ImapHost(EmailSourceType.ImapGmail));
        Assert.Equal(993, EmailIntakeRules.ImapPort);
        Assert.True(EmailIntakeRules.IsImap(EmailSourceType.ImapGmail));
        Assert.False(EmailIntakeRules.IsImap(EmailSourceType.Gmail));
    }

    [Fact]
    public void Imap_Source_Needs_No_Mailbox_Address_And_Opens_The_Signed_In_Account()
    {
        var source = EmailSource.Create(Tenant, Imap(EmailSourceType.ImapOutlook, s => s with { MailboxAddress = "shared@contoso.example" }), Now);
        Assert.Null(source.MailboxAddress);
        Assert.Equal("ap@contoso.example", source.MailboxToOpen);
        Assert.Equal(EmailSourceStatus.Active, source.Status);
    }

    [Theory]
    [InlineData(AfterImportAction.MarkReadAndMove)]
    [InlineData(AfterImportAction.Move)]
    [InlineData(AfterImportAction.MoveToDeletedItems)]
    [InlineData(AfterImportAction.LeaveInMailbox)]
    public void Imap_Rejects_Microsoft_Only_Actions(AfterImportAction action)
    {
        var errors = Assert.Throws<EmailSourceValidationException>(() =>
            EmailSource.Create(Tenant, Imap(EmailSourceType.ImapGmail, s => s with { OnlyUnread = true, AfterImport = action }), Now)).Errors;
        Assert.Contains(errors, e => e.Field == "afterImport" && e.Message == "This action is not available for this mailbox type.");
    }

    [Theory]
    [InlineData(EmailSourceType.ImapOutlook, AfterImportAction.MoveToTrash, "Deleted Items", false)]
    [InlineData(EmailSourceType.ImapOutlook, AfterImportAction.Archive, "Archive", false)]
    [InlineData(EmailSourceType.ImapOutlook, AfterImportAction.MarkReadAndArchive, "Archive", true)]
    [InlineData(EmailSourceType.ImapGmail, AfterImportAction.MoveToTrash, "[Gmail]/Trash", false)]
    [InlineData(EmailSourceType.ImapGmail, AfterImportAction.Archive, "[Gmail]/All Mail", false)]
    [InlineData(EmailSourceType.ImapGmail, AfterImportAction.MarkReadAndArchive, "[Gmail]/All Mail", true)]
    public async Task After_Import_Moves_The_Email_And_Marks_It_Read_Only_When_Asked(EmailSourceType type, AfterImportAction action, string expectedFolder, bool expectRead)
    {
        var store = new FakeMailboxStore();
        var sources = new InMemoryEmailSourceRepository();
        var activity = new InMemoryEmailActivityRepository();
        var source = EmailSource.Create(Tenant, Imap(type, s => s with { AfterImport = action }), Now);
        await sources.SaveAsync(source);
        store.Deliver(type, source.MailboxToOpen, "Inbox", "billing@northwind.com", "Invoice 7", new[] { new MailAttachment("a.pdf", "application/pdf", new byte[20_000]) }, Now);

        await Processor(store, sources, activity, new Ingestor()).RunAsync(source);

        Assert.Empty(store.Messages(type, source.MailboxToOpen, "Inbox"));
        var moved = Assert.Single(store.Messages(type, source.MailboxToOpen, expectedFolder));
        Assert.Equal(expectRead, moved.IsRead);
        var entry = Assert.Single((await activity.ListAsync(Tenant, null, 1, 10)).Items);
        Assert.Equal(EmailActivityResult.Imported, entry.Result);
    }

    [Fact]
    public async Task Failed_Email_Goes_To_The_Failure_Folder_After_The_Last_Retry()
    {
        var store = new FakeMailboxStore();
        var sources = new InMemoryEmailSourceRepository();
        var activity = new InMemoryEmailActivityRepository();
        var source = EmailSource.Create(Tenant, Imap(EmailSourceType.ImapGmail, s => s with { MaxRetries = 1 }), Now);
        await sources.SaveAsync(source);
        store.Deliver(EmailSourceType.ImapGmail, source.MailboxToOpen, "Inbox", "billing@northwind.com", "Invoice 8", new[] { new MailAttachment("bad.pdf", "application/pdf", new byte[20_000]) }, Now);
        var ingestor = new Ingestor();
        ingestor.Failing.Add("bad.pdf");

        await Processor(store, sources, activity, ingestor).RunAsync(source);

        Assert.Single(store.Messages(EmailSourceType.ImapGmail, source.MailboxToOpen, "Failed"));
        Assert.Empty(store.Messages(EmailSourceType.ImapGmail, source.MailboxToOpen, "Inbox"));
    }

    [Fact]
    public void Message_Ids_Carry_UidValidity_And_Reject_A_Rebuilt_Folder()
    {
        var id = ImapMailboxConnectorBase.MessageId(77, new UniqueId(77, 1234));
        Assert.Equal("77:1234", id);
        Assert.Equal(1234u, ImapMailboxConnectorBase.ParseMessageId(id, 77).Id);
        Assert.Throws<MailboxAccessException>(() => ImapMailboxConnectorBase.ParseMessageId(id, 78));
        Assert.Throws<MailboxAccessException>(() => ImapMailboxConnectorBase.ParseMessageId("not-an-id", 77));
    }

    [Fact]
    public void Account_Is_Read_From_The_Id_Token_Claims()
    {
        var token = Jwt("{\"preferred_username\":\"ap@contoso.example\",\"name\":\"AP\"}");
        Assert.Equal("ap@contoso.example", TokenClaims.Account(token, "preferred_username", "email"));
        Assert.Null(TokenClaims.Account(Jwt("{\"name\":\"no address\"}"), "preferred_username", "email"));
        Assert.Null(TokenClaims.Account("ya29.opaque-google-token", "email"));
        Assert.Null(TokenClaims.Account(null, "email"));
    }

    [Fact]
    public void Imap_Sign_In_Uses_The_Existing_App_Registrations_With_Imap_Scopes()
    {
        var options = Microsoft.Extensions.Options.Options.Create(new EmailIntakeOptions
        {
            OAuth = new EmailIntakeOAuthOptions
            {
                Microsoft = new OAuthClientOptions { ClientId = "ms-client", ClientSecret = "s", Tenant = "organizations" },
                Google = new OAuthClientOptions { ClientId = "g-client", ClientSecret = "s" }
            }
        });
        var microsoft = new ImapMicrosoftOAuthProvider(new NoHttp(), options);
        var google = new ImapGoogleOAuthProvider(new NoHttp(), options);

        Assert.Equal("imap-microsoft", microsoft.RouteName);
        Assert.Equal("imap-google", google.RouteName);
        Assert.True(microsoft.IsConfigured && google.IsConfigured);
        Assert.Contains(Uri.EscapeDataString(ImapMicrosoftOAuthProvider.ImapScope), microsoft.BuildAuthorizationUrl("st", "ch", "https://x/cb"));
        Assert.Contains("client_id=ms-client", microsoft.BuildAuthorizationUrl("st", "ch", "https://x/cb"));
        var googleUrl = google.BuildAuthorizationUrl("st", "ch", "https://x/cb");
        Assert.Contains(Uri.EscapeDataString(ImapGoogleOAuthProvider.ImapScope), googleUrl);
        Assert.Contains("access_type=offline", googleUrl);
    }

    private sealed class NoHttp : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => throw new InvalidOperationException("No HTTP in this test.");
    }

    private static EmailIntakeProcessor Processor(FakeMailboxStore store, InMemoryEmailSourceRepository sources, InMemoryEmailActivityRepository activity, IEmailDocumentIngestor ingestor) =>
        new(sources, activity, new FakeMailboxAccess(store),
            new MailboxConnectorResolver(new IMailboxConnector[] { new FakeImapOutlookConnector(store), new FakeImapGmailConnector(store) }),
            ingestor, new InMemoryEmailIntakeState(), new Clock(), NullLogger<EmailIntakeProcessor>.Instance, new InMemoryEmailImportLedger());

    private static string Jwt(string payloadJson) =>
        "eyJhbGciOiJub25lIn0." + Convert.ToBase64String(Encoding.UTF8.GetBytes(payloadJson)).TrimEnd('=').Replace('+', '-').Replace('/', '_') + ".sig";
}
