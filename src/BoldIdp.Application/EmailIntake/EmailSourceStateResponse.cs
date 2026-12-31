using BoldIdp.Domain.Integrations;

namespace BoldIdp.Application.EmailIntake;

/// <summary>Whether an email source of the earlier design is on, and what it brought in.</summary>
public sealed record EmailSourceStateResponse
{
    public required Guid Id { get; init; }
    public required string Status { get; init; }
    public required bool IsEnabled { get; init; }
    public DateTimeOffset? LastSyncAtUtc { get; init; }
    public required long TotalDocumentsIngested { get; init; }
    public required int Version { get; init; }

    public static EmailSourceStateResponse From(IntegrationSource source) => new()
    {
        Id = source.Id,
        Status = source.Status.ToString(),
        IsEnabled = source.IsEnabled,
        LastSyncAtUtc = source.LastSyncAtUtc,
        TotalDocumentsIngested = source.TotalDocumentsIngested,
        Version = source.Version,
    };
}
