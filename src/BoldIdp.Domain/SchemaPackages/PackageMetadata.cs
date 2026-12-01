namespace BoldIdp.Domain.SchemaPackages;

/// <summary>Package governance metadata (FR-7M). <c>UpdatedDate</c> is canonical; JSON alias is <c>modifiedDate</c>.</summary>
public sealed record PackageMetadata
{
    public PackageMetadata(
        PackageId packageId,
        PackageVersion packageVersion,
        SchemaVersion schemaVersion,
        DateTimeOffset createdDate,
        DateTimeOffset updatedDate,
        SchemaSource source,
        bool enabled,
        string description = "",
        string category = "",
        string businessArea = "",
        IReadOnlyList<string>? tags = null,
        string createdBy = "system",
        string updatedBy = "system",
        PackageId? sourcePackageId = null,
        DateTimeOffset? duplicationDate = null,
        string? owner = null,
        DateTimeOffset? lastUsedDate = null,
        int usageCount = 0)
    {
        PackageId = packageId;
        PackageVersion = packageVersion;
        SchemaVersion = schemaVersion;
        CreatedDate = createdDate;
        UpdatedDate = updatedDate;
        Source = source;
        Enabled = enabled;
        Description = description ?? string.Empty;
        Category = category ?? string.Empty;
        BusinessArea = businessArea ?? string.Empty;
        Tags = tags?.ToArray() ?? [];
        CreatedBy = string.IsNullOrWhiteSpace(createdBy) ? "system" : createdBy;
        UpdatedBy = string.IsNullOrWhiteSpace(updatedBy) ? "system" : updatedBy;
        SourcePackageId = sourcePackageId;
        DuplicationDate = duplicationDate;
        Owner = string.IsNullOrWhiteSpace(owner) ? CreatedBy : owner.Trim();
        LastUsedDate = lastUsedDate;
        UsageCount = usageCount < 0 ? 0 : usageCount;
    }

    public PackageId PackageId { get; init; }
    public PackageVersion PackageVersion { get; init; }
    public SchemaVersion SchemaVersion { get; init; }
    public DateTimeOffset CreatedDate { get; init; }
    public DateTimeOffset UpdatedDate { get; init; }
    public SchemaSource Source { get; init; }
    public bool Enabled { get; init; }
    public string Description { get; init; }
    public string Category { get; init; }
    public string BusinessArea { get; init; }
    public IReadOnlyList<string> Tags { get; init; }
    public string CreatedBy { get; init; }
    public string UpdatedBy { get; init; }
    public PackageId? SourcePackageId { get; init; }
    public DateTimeOffset? DuplicationDate { get; init; }
    public string Owner { get; init; }
    public DateTimeOffset? LastUsedDate { get; init; }
    public int UsageCount { get; init; }
}
