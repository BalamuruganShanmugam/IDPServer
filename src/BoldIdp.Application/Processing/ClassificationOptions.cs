using Microsoft.Extensions.Options;

namespace BoldIdp.Application.Processing;

/// <summary>Classification settings, bound from <c>Processing:Classification</c> (decision D6).</summary>
public sealed class ClassificationOptions
{
    public const string SectionName = "Processing:Classification";

    /// <summary>Global confidence floor below which the result is Unknown. Default 0.5.</summary>
    public double MinConfidence { get; set; } = 0.5;
}

public sealed class ClassificationOptionsValidator : IValidateOptions<ClassificationOptions>
{
    public ValidateOptionsResult Validate(string? name, ClassificationOptions options) =>
        !double.IsNaN(options.MinConfidence) && options.MinConfidence is >= 0.0 and <= 1.0
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail($"{ClassificationOptions.SectionName}:MinConfidence must be between 0.0 and 1.0.");
}
