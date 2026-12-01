using System.Text.Json;
using BoldIdp.Domain.Integrations;

namespace BoldIdp.Application.EmailIntake;

/// <summary>
/// Stores email intake runs (as <see cref="IntegrationSyncJob"/>) and which emails each source has already handled.
/// Also coordinates runs: at most one run per source at a time, and "run now" requests for the worker.
/// </summary>
public interface IEmailIntakeRunStore
{
    Task SaveRunAsync(IntegrationSyncJob run, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<IntegrationSyncJob>> GetRunsAsync(Guid sourceId, int limit, CancellationToken cancellationToken = default);

    Task<bool> IsHandledAsync(Guid sourceId, string dedupeKey, CancellationToken cancellationToken = default);

    Task MarkHandledAsync(Guid sourceId, string dedupeKey, CancellationToken cancellationToken = default);

    /// <summary>Returns false when a run for this source is already in progress.</summary>
    bool TryBeginRun(Guid sourceId);

    void EndRun(Guid sourceId);

    /// <summary>Asks the worker to run this source on its next pass, without waiting for the schedule.</summary>
    void RequestRun(Guid sourceId);

    /// <summary>Returns and clears the pending "run now" requests.</summary>
    IReadOnlyCollection<Guid> TakeRequestedRuns();

    /// <summary>Completes when a run is requested or the timeout passes.</summary>
    Task WaitForRequestAsync(TimeSpan timeout, CancellationToken cancellationToken);
}

/// <summary>Creates one document from one attachment.</summary>
public interface IEmailAttachmentImporter
{
    /// <returns>The new document id.</returns>
    Task<Guid> ImportAsync(string fileName, string contentType, byte[] content, string? documentType, CancellationToken cancellationToken = default);
}

public static class EmailIntakeOutcomes
{
    public const string Imported = "Imported";
    public const string Skipped = "Skipped";
    public const string Failed = "Failed";
}

public static class EmailIntakeRunStatus
{
    public const string Running = "Running";
    public const string Completed = "Completed";
    public const string CompletedWithErrors = "CompletedWithErrors";
    public const string Failed = "Failed";
}

/// <summary>Result for one email in a run. Serialized into <c>IntegrationSyncJob.ItemResultsJson</c>.</summary>
public sealed record EmailIntakeItemResult
{
    public string MessageId { get; init; } = string.Empty;
    public DateTimeOffset ReceivedAtUtc { get; init; }
    public string From { get; init; } = string.Empty;
    public string Subject { get; init; } = string.Empty;
    public IReadOnlyList<string> Attachments { get; init; } = [];
    public IReadOnlyList<Guid> DocumentIds { get; init; } = [];
    public string Outcome { get; init; } = EmailIntakeOutcomes.Imported;
    public string Detail { get; init; } = string.Empty;
}

/// <summary>A run as returned by the API.</summary>
public sealed record EmailIntakeRunDto
{
    public Guid Id { get; init; }
    public Guid SourceId { get; init; }
    public string Trigger { get; init; } = string.Empty;
    public string Status { get; init; } = string.Empty;
    public DateTimeOffset? StartedAtUtc { get; init; }
    public DateTimeOffset? CompletedAtUtc { get; init; }
    public int EmailsRead { get; init; }
    public int DocumentsCreated { get; init; }
    public int EmailsSkipped { get; init; }
    public int EmailsFailed { get; init; }
    public string? ErrorMessage { get; init; }
    public IReadOnlyList<EmailIntakeItemResult> Items { get; init; } = [];

    public static EmailIntakeRunDto From(IntegrationSyncJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        return new EmailIntakeRunDto
        {
            Id = job.Id,
            SourceId = job.IntegrationSourceId,
            Trigger = job.SyncTrigger,
            Status = job.Status,
            StartedAtUtc = job.StartedAtUtc,
            CompletedAtUtc = job.CompletedAtUtc,
            EmailsRead = job.DocumentsProcessed,
            DocumentsCreated = job.DocumentsSucceeded,
            EmailsSkipped = job.DocumentsSkipped,
            EmailsFailed = job.DocumentsFailed,
            ErrorMessage = job.ErrorMessage,
            Items = ReadItems(job.ItemResultsJson),
        };
    }

    public static IReadOnlyList<EmailIntakeItemResult> ReadItems(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<List<EmailIntakeItemResult>>(json, EmailIntakeConstants.JsonOptions) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }
}
