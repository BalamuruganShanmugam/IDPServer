namespace BoldIdp.Application.DTOs;

public sealed record DocumentLifecycleDto
{
    public Guid DocumentId { get; init; }

    public string Status { get; init; } = string.Empty;

    public string CurrentStage { get; init; } = string.Empty;

    public int Progress { get; init; }

    public DateTimeOffset LastUpdatedUtc { get; init; }
}
