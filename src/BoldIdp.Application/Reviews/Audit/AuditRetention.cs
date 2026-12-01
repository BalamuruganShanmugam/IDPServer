using Microsoft.Extensions.Options;

namespace BoldIdp.Application.Reviews.Audit;

/// <summary>Audit retention (S-004R §8.4): 7 years by default; configuration only, no physical deletion in this phase.</summary>
public sealed class AuditRetentionOptions
{
    public const string SectionName = "Audit:Retention";
    public const int DefaultYears = 7;
    public const int MaxYears = 100;

    /// <summary>Environment override: <c>Audit__Retention__RetentionYears</c>. Never below the 7-year compliance minimum.</summary>
    public int RetentionYears { get; set; } = DefaultYears;

    public bool IsValid(out string? error)
    {
        error = RetentionYears is >= DefaultYears and <= MaxYears
            ? null
            : $"Audit:Retention:RetentionYears must be between {DefaultYears} and {MaxYears}.";
        return error is null;
    }
}

public sealed class AuditRetentionOptionsValidator : IValidateOptions<AuditRetentionOptions>
{
    public ValidateOptionsResult Validate(string? name, AuditRetentionOptions options) =>
        options.IsValid(out var error) ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(error!);
}

public sealed record AuditRetentionMetadata(int RetentionYears);

public interface IAuditRetentionPolicy
{
    AuditRetentionMetadata Metadata { get; }

    DateTime RetainUntil(DateTime occurredAt);
}

public sealed class AuditRetentionPolicy : IAuditRetentionPolicy
{
    public AuditRetentionPolicy(IOptions<AuditRetentionOptions> options)
    {
        var o = options.Value;
        if (!o.IsValid(out var error))
        {
            throw new InvalidOperationException(error);
        }

        Metadata = new AuditRetentionMetadata(o.RetentionYears);
    }

    public AuditRetentionMetadata Metadata { get; }

    public DateTime RetainUntil(DateTime occurredAt) => occurredAt.ToUniversalTime().AddYears(Metadata.RetentionYears);
}
