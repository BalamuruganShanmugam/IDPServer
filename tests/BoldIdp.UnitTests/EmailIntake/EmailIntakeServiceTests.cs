using BoldIdp.Application.EmailIntake;
using BoldIdp.Domain.Integrations;
using BoldIdp.Infrastructure.EmailIntake;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace BoldIdp.UnitTests.EmailIntake;

/// <summary>BUG-0009: filtered-out emails stay untouched and Move keeps the read status (IMailboxReader pipeline).</summary>
public sealed class EmailIntakeServiceTests
{
    private const string ProcessedFolder = "processed-id";

    private sealed class RecordingReader : IMailboxReader
    {
        public List<MailboxMessage> Messages { get; } = new();
        public List<string> Calls { get; } = new();

        public Task<MailboxTestResult> TestAsync(EmailSourceConfig config, string? credentialPath, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<MailboxFolder>> ListFoldersAsync(EmailSourceConfig config, string? credentialPath, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<MailboxMessage>> ListMessagesAsync(EmailSourceConfig config, string? credentialPath, DateTimeOffset receivedAfterUtc, int max, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<MailboxMessage>>(Messages.ToArray());

        public Task<IReadOnlyList<MailboxAttachment>> GetAttachmentsAsync(EmailSourceConfig config, string? credentialPath, string messageId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<MailboxAttachment>>(new[] { new MailboxAttachment("a1", "invoice.pdf", "application/pdf", 20_000, false, new byte[20_000]) });

        public Task MarkReadAsync(EmailSourceConfig config, string? credentialPath, string messageId, CancellationToken cancellationToken = default)
        {
            Calls.Add("read:" + messageId);
            return Task.CompletedTask;
        }

        public Task MoveAsync(EmailSourceConfig config, string? credentialPath, string messageId, string destinationFolderId, CancellationToken cancellationToken = default)
        {
            Calls.Add("move:" + messageId);
            return Task.CompletedTask;
        }

        public Task DeleteAsync(EmailSourceConfig config, string? credentialPath, string messageId, CancellationToken cancellationToken = default)
        {
            Calls.Add("delete:" + messageId);
            return Task.CompletedTask;
        }
    }

    private sealed class Importer : IEmailAttachmentImporter
    {
        public Task<Guid> ImportAsync(string fileName, string contentType, byte[] content, string? documentType, CancellationToken cancellationToken = default) => Task.FromResult(Guid.NewGuid());
    }

    private sealed class Sources : IIntegrationSourceRepository
    {
        public Task<IntegrationSource?> GetByIdAsync(Guid id, Guid tenantId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IEnumerable<IntegrationSource>> GetAllByTenantAsync(Guid tenantId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IEnumerable<IntegrationSource>> GetByTypeAsync(Guid tenantId, IntegrationSourceType sourceType, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IEnumerable<IntegrationSource>> GetActiveAsync(Guid tenantId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IntegrationSource> CreateAsync(IntegrationSource source, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IntegrationSource> UpdateAsync(IntegrationSource source, CancellationToken ct = default) => Task.FromResult(source);
        public Task DeleteAsync(Guid id, Guid tenantId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> NameExistsAsync(string name, Guid tenantId, Guid? excludeId = null, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private static MailboxMessage Mail(string id, string from, string subject, bool isRead = false) =>
        new(id, null, subject, from, DateTimeOffset.UtcNow, isRead, true);

    private static async Task<(IntegrationSyncJob? Job, RecordingReader Reader)> RunAsync(MailAfterImport action, ReadModeCase readMode, params MailboxMessage[] messages)
    {
        var reader = new RecordingReader();
        reader.Messages.AddRange(messages);
        var config = new EmailSourceConfig
        {
            DirectoryTenantId = Guid.NewGuid().ToString(),
            ClientId = Guid.NewGuid().ToString(),
            SecretVariableName = "SECRET",
            Mailbox = "ap@contoso.example",
            AllowedSenders = ["@northwind.com"],
            SubjectKeywords = ["Invoice"],
            AfterImport = action,
            ImportedFolderId = ProcessedFolder,
            ReadMode = readMode == ReadModeCase.All ? MailReadMode.NotImported : MailReadMode.UnreadOnly,
        };
        var source = new IntegrationSource { TenantId = Guid.NewGuid(), SourceType = IntegrationSourceType.Email, ConfigurationJson = config.ToJson(), CredentialPath = "SECRET" };
        var service = new EmailIntakeService(reader, new Importer(), new InMemoryEmailIntakeRunStore(), new Sources(), TimeProvider.System, NullLogger<EmailIntakeService>.Instance);
        return (await service.RunAsync(source, "test"), reader);
    }

    public enum ReadModeCase { UnreadOnly, All }

    [Theory]
    [InlineData(MailAfterImport.MarkRead)]
    [InlineData(MailAfterImport.MarkReadAndMove)]
    [InlineData(MailAfterImport.Delete)]
    public async Task Filtered_Out_Emails_Are_Never_Touched(MailAfterImport action)
    {
        var (job, reader) = await RunAsync(action, ReadModeCase.UnreadOnly,
            Mail("wrong-sender", "x@other.com", "Invoice 1"),
            Mail("wrong-subject", "a@northwind.com", "Newsletter"),
            Mail("no-subject", "a@northwind.com", string.Empty),
            Mail("match", "a@northwind.com", "Invoice 2"));

        Assert.NotNull(job);
        Assert.DoesNotContain(reader.Calls, c => c.EndsWith(":wrong-sender") || c.EndsWith(":wrong-subject") || c.EndsWith(":no-subject"));
        Assert.Contains(reader.Calls, c => c.EndsWith(":match"));
    }

    [Fact]
    public async Task Mark_Read_And_Move_Marks_Then_Moves()
    {
        var (_, reader) = await RunAsync(MailAfterImport.MarkReadAndMove, ReadModeCase.UnreadOnly, Mail("match", "a@northwind.com", "Invoice 2"));

        Assert.Equal(new[] { "read:match", "move:match" }, reader.Calls);
    }

    [Fact]
    public async Task Delete_Only_Deletes_The_Matching_Email()
    {
        var (_, reader) = await RunAsync(MailAfterImport.Delete, ReadModeCase.UnreadOnly,
            Mail("wrong-subject", "a@northwind.com", "Newsletter"), Mail("match", "a@northwind.com", "Invoice 2"));

        Assert.Equal(new[] { "delete:match" }, reader.Calls);
    }
}
