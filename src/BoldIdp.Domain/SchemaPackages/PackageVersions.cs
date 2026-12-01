using System.Text.RegularExpressions;

namespace BoldIdp.Domain.SchemaPackages;

/// <summary>Package semver (major.minor.patch). Versions the whole package (D8).</summary>
public readonly partial record struct PackageVersion
{
    [System.Text.Json.Serialization.JsonConstructor]
    public PackageVersion(string value)
    {
        if (value is null || !Pattern().IsMatch(value))
            throw new ArgumentException("Package version must be semver major.minor.patch.", nameof(value));
        Value = value;
    }

    public string Value { get; }

    public override string ToString() => Value;

    [GeneratedRegex(@"^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$", RegexOptions.None, 1000)]
    private static partial Regex Pattern();
}

/// <summary>Schema version (major.minor). Versions the field contract (D8).</summary>
public readonly partial record struct SchemaVersion
{
    [System.Text.Json.Serialization.JsonConstructor]
    public SchemaVersion(string value)
    {
        if (value is null || !Pattern().IsMatch(value))
            throw new ArgumentException("Schema version must be major.minor.", nameof(value));
        Value = value;
    }

    public string Value { get; }

    public override string ToString() => Value;

    [GeneratedRegex(@"^(0|[1-9]\d*)\.(0|[1-9]\d*)$", RegexOptions.None, 1000)]
    private static partial Regex Pattern();
}
