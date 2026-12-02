using BoldIdp.Application.EmailIntake;
using BoldIdp.Domain.EmailIntake;
using Xunit;

namespace BoldIdp.UnitTests.EmailIntake;

/// <summary>S-009C AC-02, AC-03.</summary>
public sealed class EmailSourceRulesTests
{
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly DateTimeOffset Now = new(2026, 11, 23, 9, 0, 0, TimeSpan.Zero);

    internal static EmailSourceSettings Microsoft365(Func<EmailSourceSettings, EmailSourceSettings>? change = null)
    {
        var s = new EmailSourceSettings("Supplier invoices", EmailSourceType.Microsoft365, "ap@contoso.example", "ap@contoso.example", "Inbox",
            Array.Empty<string>(), null, true, true, AfterImportAction.MarkReadAndMove, "Processed", "Failed", 3, 5, true);
        return change is null ? s : change(s);
    }

    internal static EmailSourceSettings Gmail(Func<EmailSourceSettings, EmailSourceSettings>? change = null)
    {
        var s = new EmailSourceSettings("Purchase orders", EmailSourceType.Gmail, "orders@example.com", null, "Inbox",
            Array.Empty<string>(), null, true, true, AfterImportAction.MarkReadAndArchive, null, "Bold IDP - Failed", 3, 5, true);
        return change is null ? s : change(s);
    }

    private static IReadOnlyList<EmailSourceValidationError> ErrorsOf(EmailSourceSettings settings) =>
        Assert.Throws<EmailSourceValidationException>(() => EmailSource.Create(Tenant, settings, Now)).Errors;

    [Fact]
    public void Valid_Microsoft365_And_Gmail_Sources_Are_Created_Active()
    {
        var m = EmailSource.Create(Tenant, Microsoft365(), Now);
        var g = EmailSource.Create(Tenant, Gmail(), Now);
        Assert.Equal(EmailSourceStatus.Active, m.Status);
        Assert.Equal(EmailSourceStatus.Active, g.Status);
        Assert.Null(g.MailboxAddress);
        Assert.Equal("orders@example.com", g.MailboxToOpen);
    }

    [Theory]
    [InlineData(EmailSourceType.Microsoft365, true, new[] { AfterImportAction.MarkReadAndMove, AfterImportAction.MarkRead, AfterImportAction.Move, AfterImportAction.MoveToDeletedItems })]
    [InlineData(EmailSourceType.Microsoft365, false, new[] { AfterImportAction.Move, AfterImportAction.MoveToDeletedItems })]
    [InlineData(EmailSourceType.Gmail, true, new[] { AfterImportAction.MarkReadAndArchive, AfterImportAction.MarkRead, AfterImportAction.Archive, AfterImportAction.MoveToTrash })]
    [InlineData(EmailSourceType.Gmail, false, new[] { AfterImportAction.Archive, AfterImportAction.MoveToTrash })]
    public void Allowed_Actions_Follow_Type_And_Unread_Setting(EmailSourceType type, bool onlyUnread, AfterImportAction[] expected) =>
        Assert.Equal(expected, EmailIntakeRules.AllowedActions(type, onlyUnread));

    [Fact]
    public void Mark_As_Read_Is_Rejected_When_Only_Unread_Is_Off()
    {
        var errors = ErrorsOf(Gmail(s => s with { OnlyUnread = false, AfterImport = AfterImportAction.MarkReadAndArchive }));
        Assert.Contains(errors, e => e.Field == "afterImport");
    }

    [Fact]
    public void Gmail_Actions_Are_Rejected_For_Microsoft365()
    {
        Assert.Contains(ErrorsOf(Microsoft365(s => s with { AfterImport = AfterImportAction.Archive })), e => e.Field == "afterImport");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Name_Is_Required(string name) => Assert.Contains(ErrorsOf(Microsoft365(s => s with { Name = name })), e => e.Field == "name");

    [Fact]
    public void Name_Over_100_Characters_Is_Rejected() =>
        Assert.Contains(ErrorsOf(Microsoft365(s => s with { Name = new string('a', 101) })), e => e.Field == "name");

    [Fact]
    public void Account_Is_Required() => Assert.Contains(ErrorsOf(Gmail(s => s with { Account = "" })), e => e.Field == "account");

    [Theory]
    [InlineData(null)]
    [InlineData("not-an-address")]
    public void Microsoft365_Needs_A_Valid_Mailbox(string? mailbox) =>
        Assert.Contains(ErrorsOf(Microsoft365(s => s with { MailboxAddress = mailbox })), e => e.Field == "mailboxAddress");

    [Fact]
    public void Imported_Folder_Is_Required_Only_For_Move_Actions()
    {
        Assert.Contains(ErrorsOf(Microsoft365(s => s with { ImportedFolder = "" })), e => e.Field == "importedFolder");
        var markRead = EmailSource.Create(Tenant, Microsoft365(s => s with { AfterImport = AfterImportAction.MarkRead, ImportedFolder = "" }), Now);
        Assert.Null(markRead.ImportedFolder);
    }

    [Fact]
    public void Failure_Folder_Is_Always_Required_And_Must_Differ()
    {
        Assert.Contains(ErrorsOf(Gmail(s => s with { FailedFolder = "" })), e => e.Field == "failedFolder");
        Assert.Contains(ErrorsOf(Microsoft365(s => s with { FailedFolder = "processed" })), e => e.Field == "failedFolder");
        Assert.Contains(ErrorsOf(Microsoft365(s => s with { FailedFolder = "Inbox" })), e => e.Field == "failedFolder");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(10)]
    public void Retries_Must_Be_1_3_Or_5(int retries) =>
        Assert.Contains(ErrorsOf(Gmail(s => s with { MaxRetries = retries })), e => e.Field == "maxRetries");

    [Theory]
    [InlineData(1)]
    [InlineData(30)]
    public void Poll_Interval_Must_Be_5_15_Or_60(int minutes) =>
        Assert.Contains(ErrorsOf(Gmail(s => s with { PollIntervalMinutes = minutes })), e => e.Field == "pollIntervalMinutes");

    [Fact]
    public void Status_Is_Paused_Then_NeedsAttention_Then_Active_After_Reconnect()
    {
        var source = EmailSource.Create(Tenant, Gmail(), Now);
        source.Pause(Now);
        Assert.Equal(EmailSourceStatus.Paused, source.Status);
        source.Resume(Now);
        source.MarkNeedsAttention("Sign-in expired.", Now);
        Assert.Equal(EmailSourceStatus.NeedsAttention, source.Status);
        Assert.False(source.IsDue(Now.AddHours(1)));
        source.Reconnect("orders@example.com", null, Now);
        Assert.Equal(EmailSourceStatus.Active, source.Status);
    }

    [Fact]
    public void Source_Is_Due_After_Its_Interval()
    {
        var source = EmailSource.Create(Tenant, Gmail(s => s with { PollIntervalMinutes = 15 }), Now);
        Assert.True(source.IsDue(Now));
        source.RecordCheck(Now);
        Assert.False(source.IsDue(Now.AddMinutes(14)));
        Assert.True(source.IsDue(Now.AddMinutes(15)));
    }

    [Fact]
    public void Request_Without_Action_Gets_The_Default_For_Type_And_Unread()
    {
        var settings = EmailSourceService.ToSettings(new EmailSourceRequest { Name = "x", Type = "Gmail", Account = "a@b.com", OnlyUnread = false, FailedFolder = "F" });
        Assert.Equal(AfterImportAction.Archive, settings.AfterImport);
    }

    [Fact]
    public void Request_With_Unknown_Type_Is_Rejected()
    {
        var ex = Assert.Throws<EmailSourceValidationException>(() => EmailSourceService.ToSettings(new EmailSourceRequest { Type = "Pop3" }));
        Assert.Contains(ex.Errors, e => e.Field == "type");
    }

    [Fact]
    public void Leave_In_Mailbox_Is_Microsoft365_Only()
    {
        EmailSource.Create(Tenant, Microsoft365(s => s with { AfterImport = AfterImportAction.LeaveInMailbox }), Now);
        Assert.Contains(ErrorsOf(Gmail(s => s with { AfterImport = AfterImportAction.LeaveInMailbox })), e => e.Field == "afterImport");
    }
}
