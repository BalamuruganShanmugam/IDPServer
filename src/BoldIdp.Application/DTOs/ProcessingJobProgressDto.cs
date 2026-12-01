namespace BoldIdp.Application.DTOs;

public sealed record ProcessingJobProgressDto
{
    public Guid JobId { get; init; }

    public Guid DocumentId { get; init; }

    public string Status { get; init; } = string.Empty;

    public string CurrentStage { get; init; } = string.Empty;

    public int Progress { get; init; }

    public DateTimeOffset CreatedAtUtc { get; init; }

    public DateTimeOffset LastUpdatedUtc { get; init; }
}
