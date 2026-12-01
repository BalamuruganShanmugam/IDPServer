namespace BoldIdp.Domain.SchemaPackages;

/// <summary>Stable identity of a <see cref="SchemaPackage"/>.</summary>
public readonly record struct PackageId
{
    [System.Text.Json.Serialization.JsonConstructor]
    public PackageId(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new ArgumentException("Package id is required.", nameof(value));
        Value = value;
    }

    public string Value { get; }

    public override string ToString() => Value;
}
