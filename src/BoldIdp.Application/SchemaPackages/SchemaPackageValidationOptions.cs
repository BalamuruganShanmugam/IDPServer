namespace BoldIdp.Application.SchemaPackages;

/// <summary>Package safety limits, bound from <c>Processing:SchemaPackage:Limits</c> (FR-7L, R23).</summary>
public sealed class SchemaPackageValidationOptions
{
    public const string SectionName = "Processing:SchemaPackage:Limits";

    public int MaxFileCount { get; set; } = 50;
    public long MaxFileSizeBytes { get; set; } = 256 * 1024;
    public long MaxJsonSizeBytes { get; set; } = 256 * 1024;
    public long MaxPackageSizeBytes { get; set; } = 1024 * 1024;
    public int MaxJsonDepth { get; set; } = 32;
    public int MaxRegexLength { get; set; } = 256;
    public int RegexTimeoutMilliseconds { get; set; } = 100;
}
