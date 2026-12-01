using BoldIdp.Domain.SchemaPackages;

namespace BoldIdp.Application.SchemaPackages;

/// <summary>Pure, in-memory package validator (FR-7L). Performs no I/O and never throws for invalid input.</summary>
public interface ISchemaPackageValidator
{
    /// <summary>
    /// Validates a package file set. With <paramref name="isImport"/> true (default) the package may not claim the
    /// System source or reuse a system package identity.
    /// </summary>
    SchemaPackageValidationResult Validate(IReadOnlyList<SchemaPackageFile>? files, bool isImport = true);
}
