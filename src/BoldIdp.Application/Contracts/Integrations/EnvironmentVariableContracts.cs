namespace BoldIdp.Application.Contracts.Integrations;

/// <summary>
/// Environment variable response metadata (secret value is never exposed).
/// </summary>
public sealed record EnvironmentVariableDto
{
    public required Guid Id { get; init; }
    public required string Name { get; init; }
    public required string Description { get; init; }
    public required string CreatedBy { get; init; }
    public required DateTimeOffset CreatedAtUtc { get; init; }
    public required string UpdatedBy { get; init; }
    public required DateTimeOffset UpdatedAtUtc { get; init; }

    public static EnvironmentVariableDto From(BoldIdp.Domain.Integrations.EnvironmentVariable variable) => new()
    {
        Id = variable.Id,
        Name = variable.Name,
        Description = variable.Description,
        CreatedBy = variable.CreatedBy,
        CreatedAtUtc = variable.CreatedAtUtc,
        UpdatedBy = variable.UpdatedBy,
        UpdatedAtUtc = variable.UpdatedAtUtc,
    };
}

/// <summary>
/// Request to create or set an environment variable.
/// </summary>
public sealed record CreateEnvironmentVariableRequest
{
    public required string Name { get; init; }
    public required string Value { get; init; }
    public string? Description { get; init; }
}

/// <summary>
/// Request to update an environment variable value or description.
/// </summary>
public sealed record UpdateEnvironmentVariableRequest
{
    public string? Value { get; init; }
    public string? Description { get; init; }
}
