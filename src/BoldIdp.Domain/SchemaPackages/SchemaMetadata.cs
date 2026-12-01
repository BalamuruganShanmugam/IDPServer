namespace BoldIdp.Domain.SchemaPackages;

/// <summary>Projection of a <see cref="SchemaPackage"/> (FR-7A): name, version, source.</summary>
public sealed record SchemaMetadata(string SchemaName, SchemaVersion SchemaVersion, SchemaSource SchemaSource);
