using System.Text.Json;
using BoldIdp.Domain.Integrations;
using Microsoft.Extensions.Logging;

namespace BoldIdp.Application.EmailIntake;

public interface IEmailIntakeService
{
    /// <summary>
    /// Reads new emails for one Email source, imports matching attachments as documents and records the run.
    /// Returns null when a run for the source is already in progress.
    /// </summary>
    Task<IntegrationSyncJob?> RunAsync(IntegrationSource source, string trigger, CancellationToken cancellationToken = default);
}

public sealed class EmailIntakeService : IEmailIntakeService
{
    private readonly IMailboxReader _reader;
    private readonly IEmailAttachmentImporter _importer;
    private readonly IEmailIntakeRunStore _runs;
    private readonly IIntegrationSourceRepository _sources;
    private readonly TimeProvider _time;
    private readonly ILogger<EmailIntakeService> _logger;

    public EmailIntakeService(
        IMailboxReader reader,
        IEmailAttachmentImporter importer,
        IEmailIntakeRunStore runs,
        IIntegrationSourceRepository sources,
        TimeProvider time,
        ILogger<EmailIntakeService> logger)
    {
        _reader = reader;
        _importer = importer;
        _runs = runs;
        _sources = sources;
        _time = time;
        _logger = logger;
    }

    public async Task<IntegrationSyncJob?> RunAsync(IntegrationSource source, string trigger, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);

        if (!_runs.TryBeginRun(source.Id))
        {
            _logger.LogInformation("Email intake for source {SourceId} is already running; skipping {Trigger} run.", source.Id, trigger);
            return null;
        }

        var job = new IntegrationSyncJob
        {
            TenantId = source.TenantId,
            IntegrationSourceId = source.Id,
            SyncTrigger = trigger,
            Status = EmailIntakeRunStatus.Running,
            CreatedAtUtc = _time.GetUtcNow(),
            StartedAtUtc = _time.GetUtcNow(),
        };
        var items = new List<EmailIntakeItemResult>();

        try
        {
            var config = EmailSourceConfig.TryParse(source.ConfigurationJson)
                ?? throw new InvalidOperationException("The email source configuration is missing or not valid JSON.");

            var errors = config.Validate(source.CredentialPath);
            if (errors.Count > 0)
            {
                throw new InvalidOperationException(string.Join(" ", errors));
            }

            var receivedAfter = config.ResolveReceivedAfter(source.CreatedAtUtc, _time.GetUtcNow());
            var messages = await _reader.ListMessagesAsync(config, source.CredentialPath, receivedAfter, config.MaxEmailsPerRun, cancellationToken);

            foreach (var message in messages)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (await _runs.IsHandledAsync(source.Id, message.DedupeKey, cancellationToken))
                {
                    continue;
                }

                var item = await ProcessMessageAsync(source, config, message, cancellationToken);
                items.Add(item);
                job.DocumentsProcessed++;
                job.DocumentsSucceeded += item.DocumentIds.Count;
                if (item.Outcome == EmailIntakeOutcomes.Skipped)
                {
                    job.DocumentsSkipped++;
                }
                else if (item.Outcome == EmailIntakeOutcomes.Failed)
                {
                    job.DocumentsFailed++;
                }

                await _runs.MarkHandledAsync(source.Id, message.DedupeKey, cancellationToken);
            }

            job.Status = job.DocumentsFailed > 0 ? EmailIntakeRunStatus.CompletedWithErrors : EmailIntakeRunStatus.Completed;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            job.Status = EmailIntakeRunStatus.Failed;
            job.ErrorMessage = "The run was cancelled.";
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Email intake run failed for source {SourceId}.", source.Id);
            job.Status = EmailIntakeRunStatus.Failed;
            job.ErrorMessage = ex.Message;
        }
        finally
        {
            job.CompletedAtUtc = _time.GetUtcNow();
            job.ItemResultsJson = JsonSerializer.Serialize(items, EmailIntakeConstants.JsonOptions);
            await _runs.SaveRunAsync(job, CancellationToken.None);
            await UpdateSourceAsync(source, job);
            _runs.EndRun(source.Id);
        }

        _logger.LogInformation(
            "Email intake for source {SourceId}: {Emails} emails, {Documents} documents, {Skipped} skipped, {Failed} failed.",
            source.Id, job.DocumentsProcessed, job.DocumentsSucceeded, job.DocumentsSkipped, job.DocumentsFailed);

        return job;
    }

    private async Task<EmailIntakeItemResult> ProcessMessageAsync(
        IntegrationSource source,
        EmailSourceConfig config,
        MailboxMessage message,
        CancellationToken cancellationToken)
    {
        var baseItem = new EmailIntakeItemResult
        {
            MessageId = message.Id,
            ReceivedAtUtc = message.ReceivedAtUtc,
            From = message.FromAddress,
            Subject = message.Subject,
        };

        var emailDecision = EmailIntakeFilter.EvaluateEmail(config, message);
        if (emailDecision != EmailDecision.Accept)
        {
            // Skipped emails are left untouched in the mailbox.
            return baseItem with { Outcome = EmailIntakeOutcomes.Skipped, Detail = EmailIntakeFilter.Describe(emailDecision) };
        }

        IReadOnlyList<MailboxAttachment> attachments;
        try
        {
            attachments = await _reader.GetAttachmentsAsync(config, source.CredentialPath, message.Id, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Could not download attachments of message {MessageId}.", message.Id);
            return baseItem with { Outcome = EmailIntakeOutcomes.Failed, Detail = "Could not download attachments: " + ex.Message };
        }

        var names = attachments.Select(attachment => attachment.Name).ToArray();
        var documentIds = new List<Guid>();
        var notes = new List<string>();

        foreach (var attachment in attachments)
        {
            var decision = EmailIntakeFilter.EvaluateAttachment(config, attachment);
            if (decision != AttachmentDecision.Accept)
            {
                notes.Add($"{attachment.Name}: {EmailIntakeFilter.Describe(decision)}");
                continue;
            }

            var contentType = EmailIntakeFilter.ContentTypeFor(attachment.Name);
            if (contentType is null)
            {
                notes.Add($"{attachment.Name}: {EmailIntakeFilter.Describe(AttachmentDecision.SkipFileType)}");
                continue;
            }

            try
            {
                var documentType = string.Equals(config.DocumentType, "Auto", StringComparison.OrdinalIgnoreCase) ? null : config.DocumentType;
                var documentId = await _importer.ImportAsync(attachment.Name, contentType, attachment.Content, documentType, cancellationToken);
                documentIds.Add(documentId);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Could not import attachment {Attachment} of message {MessageId}.", attachment.Name, message.Id);
                notes.Add($"{attachment.Name}: import failed ({ex.Message})");
            }
        }

        var imported = documentIds.Count > 0;
        var afterNote = await ApplyAfterImportAsync(source, config, message.Id, imported, cancellationToken);
        if (afterNote is not null)
        {
            notes.Add(afterNote);
        }

        return baseItem with
        {
            Attachments = names,
            DocumentIds = documentIds,
            Outcome = imported ? EmailIntakeOutcomes.Imported : EmailIntakeOutcomes.Failed,
            Detail = imported
                ? Join($"{documentIds.Count} document(s) created", notes)
                : Join(attachments.Count == 0 ? "No attachments" : "No attachment could be imported", notes),
        };
    }

    /// <summary>
    /// Marks, moves or deletes the email. Failures here are reported but never undo the import.
    /// </summary>
    private async Task<string?> ApplyAfterImportAsync(
        IntegrationSource source,
        EmailSourceConfig config,
        string messageId,
        bool imported,
        CancellationToken cancellationToken)
    {
        try
        {
            if (!imported)
            {
                if (!string.IsNullOrWhiteSpace(config.FailedFolderId))
                {
                    await _reader.MarkReadAsync(config, source.CredentialPath, messageId, cancellationToken);
                    await _reader.MoveAsync(config, source.CredentialPath, messageId, config.FailedFolderId, cancellationToken);
                    return "moved to failed folder";
                }

                return null;
            }

            switch (config.AfterImport)
            {
                case MailAfterImport.Delete:
                    await _reader.DeleteAsync(config, source.CredentialPath, messageId, cancellationToken);
                    return "email deleted";
                case MailAfterImport.MarkReadAndMove when !string.IsNullOrWhiteSpace(config.ImportedFolderId):
                    await _reader.MarkReadAsync(config, source.CredentialPath, messageId, cancellationToken);
                    await _reader.MoveAsync(config, source.CredentialPath, messageId, config.ImportedFolderId, cancellationToken);
                    return null;
                default:
                    await _reader.MarkReadAsync(config, source.CredentialPath, messageId, cancellationToken);
                    return null;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "After-import action failed for message {MessageId}.", messageId);
            return "could not update the email: " + ex.Message;
        }
    }

    private async Task UpdateSourceAsync(IntegrationSource source, IntegrationSyncJob job)
    {
        try
        {
            source.LastSyncAtUtc = job.CompletedAtUtc;
            source.TotalDocumentsIngested += job.DocumentsSucceeded;
            if (job.Status == EmailIntakeRunStatus.Failed && source.Status == IntegrationConfigStatus.Active)
            {
                source.Status = IntegrationConfigStatus.Error;
            }
            else if (job.Status != EmailIntakeRunStatus.Failed && source.Status == IntegrationConfigStatus.Error)
            {
                source.Status = IntegrationConfigStatus.Active;
            }

            source.UpdatedBy = "email-intake";
            await _sources.UpdateAsync(source, CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not update source {SourceId} after an email intake run.", source.Id);
        }
    }

    private static string Join(string head, IReadOnlyCollection<string> notes) =>
        notes.Count == 0 ? head : head + "; " + string.Join("; ", notes);
}
