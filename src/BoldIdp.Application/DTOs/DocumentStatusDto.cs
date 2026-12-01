namespace BoldIdp.Application.DTOs;

public sealed record DocumentStatusDto
{
    public Guid DocumentId { get; init; }

    public string Status { get; init; } = string.Empty;

    public string CurrentStage { get; init; } = string.Empty;

    public int Progress { get; init; }

    public DateTimeOffset LastUpdated { get; init; }
}
