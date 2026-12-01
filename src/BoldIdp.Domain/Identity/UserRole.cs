namespace BoldIdp.Domain.Identity;

/// <summary>The five predefined roles. The enum order IS the display order (master spec §3). Do not reorder.</summary>
public enum UserRole
{
    TenantAdmin = 0,
    SchemaDesigner = 1,
    DocumentProcessor = 2,
    ManualReviewOperator = 3,
    ProcessingSupervisor = 4
}

public static class UserRoles
{
    public static IReadOnlyList<UserRole> DisplayOrder { get; } = new[]
    {
        UserRole.TenantAdmin, UserRole.SchemaDesigner, UserRole.DocumentProcessor, UserRole.ManualReviewOperator, UserRole.ProcessingSupervisor
    };

    public static string Label(UserRole role) => role switch
    {
        UserRole.TenantAdmin => "Tenant Administrator",
        UserRole.SchemaDesigner => "Schema Designer",
        UserRole.DocumentProcessor => "Document Processor",
        UserRole.ManualReviewOperator => "Manual Review Operator",
        UserRole.ProcessingSupervisor => "Processing Supervisor",
        _ => role.ToString()
    };

    /// <summary>Schema-scoped roles can be limited to selected schemas. TenantAdmin and SchemaDesigner always cover all schemas.</summary>
    public static bool IsSchemaScoped(UserRole role) =>
        role is UserRole.DocumentProcessor or UserRole.ManualReviewOperator or UserRole.ProcessingSupervisor;

    /// <summary>Lower number = higher priority. Used to pick the primary role.</summary>
    public static int Priority(UserRole role) => role switch
    {
        UserRole.TenantAdmin => 1,
        UserRole.ProcessingSupervisor => 2,
        UserRole.SchemaDesigner => 3,
        UserRole.ManualReviewOperator => 4,
        UserRole.DocumentProcessor => 5,
        _ => 99
    };

    /// <summary>Exact, case-sensitive match on the key ("TenantAdmin"). Numbers and other spellings are rejected.</summary>
    public static bool TryParse(string? value, out UserRole role)
    {
        foreach (var candidate in DisplayOrder)
        {
            if (string.Equals(candidate.ToString(), value, StringComparison.Ordinal))
            {
                role = candidate;
                return true;
            }
        }

        role = default;
        return false;
    }
}
