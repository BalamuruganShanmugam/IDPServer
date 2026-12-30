using BoldIdp.Application.EmailIntake;
using BoldIdp.Domain.EmailIntake;
using BoldIdp.Infrastructure.EmailIntake;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace BoldIdp.UnitTests.EmailIntake;

/// <summary>S-009C §4 processing rules (AC-04 to AC-11) against the fake mailbox.</summary>
public sealed class EmailIntakeProcessorTests
{
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly byte[] Pdf = new byte[20_000];
    private static readonly byte[] SmallImage = new byte[2_000];
    private static readonly byte[] LargeImage = new byte[40_000];

    private sealed class ManualClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 11, 23, 9, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class RecordingIngestor : IEmailDocumentIngestor
    {
        public List<string> Imported { get; } = new();

        /// <summary>File names that throw on import.</summary>
        public HashSet<string> Failing { get; } = new(StringComparer.OrdinalIgnoreCase);

        public Task<Guid> IngestAsync(EmailSource source, MailMessage message, MailAttachment attachment, CancellationToken cancellationToken = default)
        {
            if (Failing.Contains(attachment.FileName)) throw new InvalidOperationException("damaged file");
            Imported.Add(attachment.FileName);
            return Task.FromResult(Guid.NewGuid());
        }
    }

    private sealed class Fixture
    {
        public ManualClock Clock { get; } = new();
        public FakeMailboxStore Store { get; } = new();
        public InMemoryEmailSourceRepository Sources { get; } = new();
        public InMemoryEmailActivityRepository Activity { get; } = new();
        public InMemoryMailboxConnectionStore Connections { get; } = new();

        public FakeMailboxAccess Access => new(Store);
        public InMemoryEmailIntakeState State { get; } = new();
        public InMemoryEmailSourceLock Lock { get; } = new();
        public RecordingIngestor Ingestor { get; } = new();

        public EmailIntakeProcessor Processor => new(Sources, Activity, Access,
            new MailboxConnectorResolver(new IMailboxConnector[] { new FakeMicrosoft365Connector(Store), new FakeGmailConnector(Store) }),
            Ingestor, State, Clock, NullLogger<EmailIntakeProcessor>.Instance, Ledger);

        public InMemoryEmailImportLedger Ledger { get; } = new();

        public EmailIntakeScheduler Scheduler => new(Sources, Lock, Processor, Connections, Access, Clock, NullLogger<EmailIntakeScheduler>.Instance);

        public async Task<EmailSource> AddAsync(EmailSourceSettings settings)
        {
            var source = EmailSource.Create(Tenant, settings, Clock.Now);
            await Sources.SaveAsync(source);
            return source;
        }

        public string Deliver(EmailSource source, string from, string subject, params MailAttachment[] attachments) =>
            Store.Deliver(source.Type, source.MailboxToOpen, source.Folder, from, subject, attachments, Clock.Now);

        public IReadOnlyList<FakeMailboxStore.FakeMessage> In(EmailSource source, string folder) => Store.Messages(source.Type, source.MailboxToOpen, folder);

        public async Task<IReadOnlyList<EmailActivity>> ActivityAsync() => (await Activity.ListAsync(Tenant, null, 1, 100)).Items;
    }

    private static MailAttachment File(string name, byte[]? content = null, bool inline = false) =>
        new(name, name.EndsWith(".pdf") ? "application/pdf" : name.EndsWith(".png") ? "image/png" : "application/octet-stream", content ?? Pdf, inline);

    [Fact]
    public async Task Imports_Pdf_Jpg_And_Png_Then_Marks_Read_And_Moves()
    {
        var f = new Fixture();
        var source = await f.AddAsync(EmailSourceRulesTests.Microsoft365());
        f.Deliver(source, "billing@northwind.com", "Invoice 1", File("a.pdf"), File("b.jpg", LargeImage), File("c.png", LargeImage));

        await f.Processor.RunAsync(source);

        Assert.Equal(new[] { "a.pdf", "b.jpg", "c.png" }, f.Ingestor.Imported);
        Assert.Empty(f.In(source, "Inbox"));
        var moved = Assert.Single(f.In(source, "Processed"));
        Assert.True(moved.IsRead);
        var entry = Assert.Single(await f.ActivityAsync());
        Assert.Equal(EmailActivityResult.Imported, entry.Result);
        Assert.Equal(3, entry.DocumentIds.Count);
    }

    [Fact]
    public async Task Unsupported_Files_Are_Skipped_And_Named()
    {
        var f = new Fixture();
        var source = await f.AddAsync(EmailSourceRulesTests.Gmail());
        f.Deliver(source, "a@b.com", "Mixed", File("a.pdf"), File("sheet.xlsx"));

        await f.Processor.RunAsync(source);

        Assert.Equal(new[] { "a.pdf" }, f.Ingestor.Imported);
        Assert.Contains("sheet.xlsx skipped (unsupported file type)", Assert.Single(await f.ActivityAsync()).Detail);
        Assert.Single(f.In(source, "Archive"));
    }

    [Fact]
    public async Task Inline_And_Small_Images_Are_Ignored_When_Enabled()
    {
        var f = new Fixture();
        var source = await f.AddAsync(EmailSourceRulesTests.Gmail());
        f.Deliver(source, "a@b.com", "With logo", File("invoice.pdf"), File("logo.png", SmallImage), File("banner.png", LargeImage, inline: true));

        await f.Processor.RunAsync(source);

        Assert.Equal(new[] { "invoice.pdf" }, f.Ingestor.Imported);
    }

    [Fact]
    public async Task Small_Images_Are_Imported_When_Ignore_Is_Off()
    {
        var f = new Fixture();
        var source = await f.AddAsync(EmailSourceRulesTests.Gmail(s => s with { IgnoreInlineImages = false }));
        f.Deliver(source, "a@b.com", "Photo", File("small.png", SmallImage));

        await f.Processor.RunAsync(source);

        Assert.Equal(new[] { "small.png" }, f.Ingestor.Imported);
    }

    [Fact]
    public async Task Filtered_Messages_Are_Logged_Once_And_Left_In_Place()
    {
        var f = new Fixture();
        var source = await f.AddAsync(EmailSourceRulesTests.Microsoft365(s => s with { AllowedSenders = new[] { "*@northwind.com" }, SubjectContains = "invoice" }));
        f.Deliver(source, "sales@unknown.example", "Invoice offer", File("a.pdf"));
        f.Deliver(source, "billing@northwind.com", "Newsletter", File("b.pdf"));

        await f.Processor.RunAsync(source);
        await f.Processor.RunAsync(source);

        Assert.Empty(f.Ingestor.Imported);
        Assert.Equal(2, f.In(source, "Inbox").Count);
        var activity = await f.ActivityAsync();
        Assert.Equal(2, activity.Count);
        Assert.All(activity, a => Assert.Equal(EmailActivityResult.Skipped, a.Result));
        Assert.Contains(activity, a => a.Detail == "Sender is not on the allowed list.");
    }

    [Fact]
    public async Task Message_Without_Importable_Attachment_Is_Skipped_Once()
    {
        var f = new Fixture();
        var source = await f.AddAsync(EmailSourceRulesTests.Gmail());
        f.Deliver(source, "a@b.com", "Hello");

        await f.Processor.RunAsync(source);
        await f.Processor.RunAsync(source);

        Assert.Equal("No attachment.", Assert.Single(await f.ActivityAsync()).Detail);
        Assert.Single(f.In(source, "Inbox"));
    }

    [Fact]
    public async Task Read_Messages_Are_Ignored_With_Only_Unread()
    {
        var f = new Fixture();
        var source = await f.AddAsync(EmailSourceRulesTests.Gmail());
        f.Store.Deliver(source.Type, source.MailboxToOpen, "Inbox", "a@b.com", "Old", new[] { File("old.pdf") }, f.Clock.Now, isRead: true);

        await f.Processor.RunAsync(source);

        Assert.Empty(f.Ingestor.Imported);
    }

    [Fact]
    public async Task Failing_Message_Is_Retried_Then_Moved_To_Failure_Folder_Without_Duplicates()
    {
        var f = new Fixture();
        var source = await f.AddAsync(EmailSourceRulesTests.Microsoft365());
        f.Ingestor.Failing.Add("bad.pdf");
        f.Deliver(source, "a@b.com", "Two files", File("good.pdf"), File("bad.pdf"));

        await f.Processor.RunAsync(source);
        Assert.Single(f.In(source, "Inbox"));
        await f.Processor.RunAsync(source);
        await f.Processor.RunAsync(source);

        Assert.Equal(new[] { "good.pdf" }, f.Ingestor.Imported);
        Assert.Empty(f.In(source, "Inbox"));
        Assert.Single(f.In(source, "Failed"));
        Assert.Empty(f.In(source, "Processed"));
        var last = (await f.ActivityAsync()).First();
        Assert.Equal(EmailActivityResult.Failed, last.Result);
        Assert.Contains("moved to Failed", last.Detail);
    }

    [Fact]
    public async Task After_Import_Runs_Only_When_All_Attachments_Succeed()
    {
        var f = new Fixture();
        var source = await f.AddAsync(EmailSourceRulesTests.Gmail(s => s with { MaxRetries = 5 }));
        f.Ingestor.Failing.Add("b.pdf");
        f.Deliver(source, "a@b.com", "Pair", File("a.pdf"), File("b.pdf"));

        await f.Processor.RunAsync(source);
        Assert.Single(f.In(source, "Inbox"));
        Assert.Empty(f.In(source, "Archive"));

        f.Ingestor.Failing.Clear();
        await f.Processor.RunAsync(source);

        Assert.Equal(new[] { "a.pdf", "b.pdf" }, f.Ingestor.Imported);
        Assert.Single(f.In(source, "Archive"));
    }

    [Theory]
    [InlineData(AfterImportAction.MarkRead, "Inbox", true)]
    [InlineData(AfterImportAction.MoveToDeletedItems, "Deleted Items", false)]
    public async Task Microsoft365_Actions_Are_Applied(AfterImportAction action, string folder, bool read)
    {
        var f = new Fixture();
        var source = await f.AddAsync(EmailSourceRulesTests.Microsoft365(s => s with { AfterImport = action }));
        f.Deliver(source, "a@b.com", "x", File("a.pdf"));

        await f.Processor.RunAsync(source);

        Assert.Equal(read, Assert.Single(f.In(source, folder)).IsRead);
    }

    [Fact]
    public async Task Gmail_Move_To_Trash_Is_Applied()
    {
        var f = new Fixture();
        var source = await f.AddAsync(EmailSourceRulesTests.Gmail(s => s with { OnlyUnread = false, AfterImport = AfterImportAction.MoveToTrash }));
        f.Deliver(source, "a@b.com", "x", File("a.pdf"));

        await f.Processor.RunAsync(source);

        Assert.Single(f.In(source, "Trash"));
    }

    [Fact]
    public async Task Revoked_Sign_In_Sets_Needs_Attention_And_Stops_Polling()
    {
        var f = new Fixture();
        var source = await f.AddAsync(EmailSourceRulesTests.Gmail());
        f.Deliver(source, "a@b.com", "x", File("a.pdf"));
        f.Store.Revoke(source.Account);

        Assert.Equal(1, await f.Scheduler.RunOnceAsync());
        Assert.Equal(EmailSourceStatus.NeedsAttention, source.Status);

        f.Clock.Now = f.Clock.Now.AddHours(1);
        Assert.Equal(0, await f.Scheduler.RunOnceAsync());
        Assert.Empty(f.Ingestor.Imported);
    }

    [Fact]
    public async Task Throttling_Keeps_The_Source_Active()
    {
        var f = new Fixture();
        var source = await f.AddAsync(EmailSourceRulesTests.Gmail());
        var processor = new EmailIntakeProcessor(f.Sources, f.Activity, f.Access,
            new MailboxConnectorResolver(new IMailboxConnector[] { new ThrottledConnector() }), f.Ingestor, f.State, f.Clock, NullLogger<EmailIntakeProcessor>.Instance);

        await processor.RunAsync(source);

        Assert.Equal(EmailSourceStatus.Active, source.Status);
        Assert.Equal(f.Clock.Now, source.LastCheckedOn);
    }

    [Fact]
    public async Task An_Unreachable_Mailbox_Needs_Attention_After_Three_Checks_And_Recovers_By_Itself()
    {
        var f = new Fixture();
        var source = await f.AddAsync(EmailSourceRulesTests.Gmail());
        var unreachable = new EmailIntakeProcessor(f.Sources, f.Activity, f.Access,
            new MailboxConnectorResolver(new IMailboxConnector[] { new ThrottledConnector() }), f.Ingestor, f.State, f.Clock, NullLogger<EmailIntakeProcessor>.Instance);

        for (var i = 0; i < 3; i++) await unreachable.RunAsync(source);

        Assert.Equal(EmailSourceStatus.NeedsAttention, source.Status);
        Assert.Contains("busy", source.Problem);
        Assert.Equal(EmailActivityResult.Failed, Assert.Single(await f.ActivityAsync()).Result);
        Assert.Equal(EmailSourceStatus.NeedsAttention, EmailSource.FromSnapshot(source.ToSnapshot()).Status);

        f.Clock.Now = f.Clock.Now.AddHours(1);
        Assert.Equal(1, await f.Scheduler.RunOnceAsync());
        Assert.Equal(EmailSourceStatus.Active, (await f.Sources.GetAsync(Tenant, source.Id))!.Status);
    }

    private sealed class ThrottledConnector : FakeMailboxConnector
    {
        public ThrottledConnector() : base(EmailSourceType.Gmail, new FakeMailboxStore()) { }

        public override Task<IReadOnlyList<MailMessage>> GetMessagesAsync(MailboxCredential credential, string mailbox, string folder, bool onlyUnread, CancellationToken cancellationToken = default) =>
            throw new MailboxTransientException("Gmail is busy (429).");
    }

    [Fact]
    public async Task Unused_Sign_Ins_Older_Than_A_Day_Are_Removed()
    {
        var f = new Fixture();
        var used = await f.AddAsync(EmailSourceRulesTests.Gmail());
        var old = new MailboxConnection(Guid.NewGuid(), Tenant, EmailSourceType.Gmail, "x@example.com", "r", "s", f.Clock.Now.AddDays(-2), null);
        var fresh = old with { Id = Guid.NewGuid(), CreatedOn = f.Clock.Now };
        await f.Connections.SaveAsync(old);
        await f.Connections.SaveAsync(fresh);

        Assert.Equal(1, await f.Scheduler.RemoveOrphanConnectionsAsync());
        Assert.Null(await f.Connections.GetAsync(Tenant, old.Id));
        Assert.NotNull(await f.Connections.GetAsync(Tenant, fresh.Id));
        Assert.NotNull(used);
    }

    [Fact]
    public async Task Scheduler_Skips_Paused_Not_Due_And_Locked_Sources()
    {
        var f = new Fixture();
        var paused = await f.AddAsync(EmailSourceRulesTests.Gmail(s => s with { Enabled = false }));
        var due = await f.AddAsync(EmailSourceRulesTests.Gmail(s => s with { Account = "two@example.com", PollIntervalMinutes = 15 }));
        var locked = await f.AddAsync(EmailSourceRulesTests.Gmail(s => s with { Account = "three@example.com" }));
        using var held = f.Lock.TryAcquire(locked.Id);

        Assert.Equal(1, await f.Scheduler.RunOnceAsync());
        Assert.Null(paused.LastCheckedOn);
        Assert.Equal(f.Clock.Now, due.LastCheckedOn);
        Assert.Null(locked.LastCheckedOn);

        f.Clock.Now = f.Clock.Now.AddMinutes(10);
        held!.Dispose();
        Assert.Equal(1, await f.Scheduler.RunOnceAsync());
        Assert.NotEqual(f.Clock.Now, due.LastCheckedOn);
    }

    [Fact]
    public async Task Leave_In_Mailbox_Imports_Each_Email_Once_And_Changes_Nothing()
    {
        var f = new Fixture();
        var source = await f.AddAsync(EmailSourceRulesTests.Microsoft365(s => s with { AfterImport = AfterImportAction.LeaveInMailbox }));
        f.Deliver(source, "billing@northwind.com", "Invoice 1", File("a.pdf"));

        await f.Processor.RunAsync(source);
        await f.Processor.RunAsync(source);

        Assert.Equal(new[] { "a.pdf" }, f.Ingestor.Imported);
        var stays = Assert.Single(f.In(source, "Inbox"));
        Assert.False(stays.IsRead);
        Assert.Empty(f.In(source, "Processed"));
        Assert.Contains("Left in the mailbox", Assert.Single(await f.ActivityAsync()).Detail);
    }

    [Fact]
    public async Task Leave_In_Mailbox_Ignores_Email_Received_Before_The_Source_Was_Created()
    {
        var f = new Fixture();
        var probe = EmailSource.Create(Tenant, EmailSourceRulesTests.Microsoft365(), f.Clock.Now);
        f.Deliver(probe, "billing@northwind.com", "Old invoice", File("old.pdf"));
        f.Clock.Now = f.Clock.Now.AddMinutes(1);
        var source = await f.AddAsync(EmailSourceRulesTests.Microsoft365(s => s with { AfterImport = AfterImportAction.LeaveInMailbox }));

        await f.Processor.RunAsync(source);

        Assert.Empty(f.Ingestor.Imported);
        Assert.Empty(await f.ActivityAsync());
    }

    [Fact]
    public async Task Leave_In_Mailbox_Gives_Up_Without_Moving_After_Retries()
    {
        var f = new Fixture();
        var source = await f.AddAsync(EmailSourceRulesTests.Microsoft365(s => s with { AfterImport = AfterImportAction.LeaveInMailbox, MaxRetries = 1 }));
        f.Deliver(source, "billing@northwind.com", "Broken", File("bad.pdf"));
        f.Ingestor.Failing.Add("bad.pdf");

        await f.Processor.RunAsync(source);
        await f.Processor.RunAsync(source);

        Assert.Single(f.In(source, "Inbox"));
        Assert.Empty(f.In(source, "Failed"));
        Assert.Contains("left in the mailbox", Assert.Single(await f.ActivityAsync()).Detail);
    }
}
