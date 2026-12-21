using BoldIdp.Application.EmailIntake;
using BoldIdp.Domain.EmailIntake;
using BoldIdp.Infrastructure.EmailIntake;
using MailKit;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace BoldIdp.UnitTests.EmailIntake;

/// <summary>S-009C v1.2: generic IMAP email sources (username and password, SSL/TLS).</summary>
public sealed class ImapEmailSourceTests
{
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly DateTimeOffset Now = new(2026, 11, 29, 9, 0, 0, TimeSpan.Zero);

    internal static EmailSourceSettings Imap(Func<EmailSourceSettings, EmailSourceSettings>? change = null)
    {
        var s = new EmailSourceSettings("IMAP invoices", EmailSourceType.Imap, "ap@example.com", null, "Inbox",
            Array.Empty<string>(), null, true, true, AfterImportAction.MarkReadAndMove, "Processed", "Failed", 3, 5, true,
            ImapHost: "imap.example.com", ImapPort: 993);
        return change is null ? s : change(s);
    }

    private static IReadOnlyList<EmailSourceValidationError> ErrorsOf(Func<EmailSourceSettings, EmailSourceSettings> change) =>
        Assert.Throws<EmailSourceValidationException>(() => EmailSource.Create(Tenant, Imap(change), Now)).Errors;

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
    [InlineData(true, new[] { AfterImportAction.MarkReadAndMove, AfterImportAction.MarkRead, AfterImportAction.Move, AfterImportAction.Delete })]
    [InlineData(false, new[] { AfterImportAction.Move, AfterImportAction.Delete })]
    public void Imap_Offers_Mark_Move_And_Delete_Actions(bool onlyUnread, AfterImportAction[] expected) =>
        Assert.Equal(expected, EmailIntakeRules.AllowedActions(EmailSourceType.Imap, onlyUnread));

    [Fact]
    public void Imap_Source_Keeps_Server_Port_And_Username_And_Needs_No_Sign_In()
    {
        var source = EmailSource.Create(Tenant, Imap(), Now);
        Assert.Equal("imap.example.com", source.ImapHost);
        Assert.Equal(993, source.ImapPort);
        Assert.Equal("ap@example.com", source.MailboxToOpen);
        Assert.Null(source.ConnectionId);
        Assert.Equal(EmailSourceStatus.Active, source.Status);
    }

    [Fact]
    public void Imap_Requires_A_Valid_Server_Port_And_Username()
    {
        Assert.Contains(ErrorsOf(s => s with { ImapHost = " " }), e => e.Field == "imapHost");
        Assert.Contains(ErrorsOf(s => s with { ImapHost = "bad host!" }), e => e.Field == "imapHost");
        Assert.Contains(ErrorsOf(s => s with { ImapPort = 0 }), e => e.Field == "imapPort");
        Assert.Contains(ErrorsOf(s => s with { ImapPort = 70000 }), e => e.Field == "imapPort");
        Assert.Contains(ErrorsOf(s => s with { Account = "" }), e => e.Field == "account" && e.Message == "Enter the username.");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(15)]
    [InlineData(60)]
    public void Imap_Accepts_One_Five_Fifteen_And_Sixty_Minutes(int minutes) =>
        Assert.Equal(minutes, EmailSource.Create(Tenant, Imap(s => s with { PollIntervalMinutes = minutes }), Now).PollIntervalMinutes);

    [Fact]
    public void Imap_Rejects_Other_Intervals_And_Microsoft_Only_Actions()
    {
        Assert.Contains(ErrorsOf(s => s with { PollIntervalMinutes = 10 }), e => e.Field == "pollIntervalMinutes");
        Assert.Contains(ErrorsOf(s => s with { AfterImport = AfterImportAction.Archive }), e => e.Field == "afterImport");
    }

    [Theory]
    [InlineData(AfterImportAction.MarkReadAndMove, "Processed", true)]
    [InlineData(AfterImportAction.Move, "Processed", false)]
    [InlineData(AfterImportAction.MarkRead, "Inbox", true)]
    [InlineData(AfterImportAction.Delete, null, false)]
    public async Task After_Import_Marks_Moves_Or_Deletes_The_Email(AfterImportAction action, string? expectedFolder, bool expectRead)
    {
        var store = new FakeMailboxStore();
        var sources = new InMemoryEmailSourceRepository();
        var activity = new InMemoryEmailActivityRepository();
        var source = EmailSource.Create(Tenant, Imap(s => s with { AfterImport = action }), Now);
        await sources.SaveAsync(source);
        store.Deliver(EmailSourceType.Imap, source.MailboxToOpen, "Inbox", "billing@northwind.com", "Invoice 7", new[] { new MailAttachment("a.pdf", "application/pdf", new byte[20_000]) }, Now);

        await Processor(store, sources, activity, new Ingestor()).RunAsync(source);

        if (expectedFolder is null)
        {
            Assert.Empty(store.Messages(EmailSourceType.Imap, source.MailboxToOpen, "Inbox"));
            Assert.Empty(store.Messages(EmailSourceType.Imap, source.MailboxToOpen, "Processed"));
        }
        else
        {
            var kept = Assert.Single(store.Messages(EmailSourceType.Imap, source.MailboxToOpen, expectedFolder));
            Assert.Equal(expectRead, kept.IsRead);
        }

        var entry = Assert.Single((await activity.ListAsync(Tenant, null, 1, 10)).Items);
        Assert.Equal(EmailActivityResult.Imported, entry.Result);
    }

    [Fact]
    public async Task DeleteEmail_MovesToTrashFolder_InsteadOfPermanentDelete()
    {
        var store = new FakeMailboxStore();
        var sources = new InMemoryEmailSourceRepository();
        var activity = new InMemoryEmailActivityRepository();
        var source = EmailSource.Create(Tenant, Imap(s => s with { AfterImport = AfterImportAction.Delete }), Now);
        await sources.SaveAsync(source);
        store.Deliver(EmailSourceType.Imap, source.MailboxToOpen, "Inbox", "billing@northwind.com", "Invoice 9", new[] { new MailAttachment("a.pdf", "application/pdf", new byte[20_000]) }, Now);

        await Processor(store, sources, activity, new Ingestor()).RunAsync(source);

        Assert.Empty(store.Messages(EmailSourceType.Imap, source.MailboxToOpen, "Inbox"));
        Assert.Single(store.Messages(EmailSourceType.Imap, source.MailboxToOpen, "Trash"));
    }

    [Theory]
    [InlineData("10.0.0.5", false, true)]
    [InlineData("10.0.0.5", true, false)]
    [InlineData("192.168.1.10", false, true)]
    [InlineData("172.16.0.1", false, true)]
    [InlineData("127.0.0.1", true, true)]
    [InlineData("169.254.169.254", true, true)]
    [InlineData("::1", true, true)]
    [InlineData("::ffff:127.0.0.1", true, true)]
    [InlineData("8.8.8.8", false, false)]
    public void Host_Policy_Blocks_Internal_Addresses(string address, bool allowPrivate, bool blocked) =>
        Assert.Equal(blocked, ImapHostPolicy.IsBlocked(System.Net.IPAddress.Parse(address), allowPrivate));

    [Fact]
    public async Task Failed_Email_Goes_To_The_Failure_Folder_After_The_Last_Retry()
    {
        var store = new FakeMailboxStore();
        var sources = new InMemoryEmailSourceRepository();
        var activity = new InMemoryEmailActivityRepository();
        var source = EmailSource.Create(Tenant, Imap(s => s with { MaxRetries = 1, AfterImport = AfterImportAction.Move }), Now);
        await sources.SaveAsync(source);
        store.Deliver(EmailSourceType.Imap, source.MailboxToOpen, "Inbox", "billing@northwind.com", "Invoice 8", new[] { new MailAttachment("bad.pdf", "application/pdf", new byte[20_000]) }, Now);
        var ingestor = new Ingestor();
        ingestor.Failing.Add("bad.pdf");

        await Processor(store, sources, activity, ingestor).RunAsync(source);

        Assert.Single(store.Messages(EmailSourceType.Imap, source.MailboxToOpen, "Failed"));
        Assert.Empty(store.Messages(EmailSourceType.Imap, source.MailboxToOpen, "Inbox"));
    }

    [Fact]
    public void Message_Ids_Carry_UidValidity_And_Reject_A_Rebuilt_Folder()
    {
        var id = ImapMailboxConnector.MessageId(77, new UniqueId(77, 1234));
        Assert.Equal("77:1234", id);
        Assert.Equal(1234u, ImapMailboxConnector.ParseMessageId(id, 77).Id);
        Assert.Throws<MailboxAccessException>(() => ImapMailboxConnector.ParseMessageId(id, 78));
        Assert.Throws<MailboxAccessException>(() => ImapMailboxConnector.ParseMessageId("not-an-id", 77));
    }

    private static EmailIntakeProcessor Processor(FakeMailboxStore store, InMemoryEmailSourceRepository sources, InMemoryEmailActivityRepository activity, IEmailDocumentIngestor ingestor) =>
        new(sources, activity, new FakeMailboxAccess(store),
            new MailboxConnectorResolver(new IMailboxConnector[] { new FakeImapConnector(store) }),
            ingestor, new InMemoryEmailIntakeState(), new Clock(), NullLogger<EmailIntakeProcessor>.Instance, new InMemoryEmailImportLedger());
}
