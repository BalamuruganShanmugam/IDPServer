using BoldIdp.Application.Identity;
using BoldIdp.Domain.Identity;

namespace BoldIdp.Hosting;

/// <summary>
/// The person a method is called for. Bold IDP checks what this person may do and writes the name into the history.
/// Create one for each request with <see cref="FromApp"/> or <see cref="FromSession"/>.
/// </summary>
public sealed class BoldIdpCaller
{
    private BoldIdpCaller(BoldIdpSignIn signIn, Guid userId, string name, IReadOnlyList<RoleAssignment> roles, string? accessToken)
    {
        SignIn = signIn;
        UserId = userId;
        Name = name;
        Roles = roles;
        AccessToken = accessToken;
    }

    internal BoldIdpSignIn SignIn { get; }

    internal Guid UserId { get; }

    internal string Name { get; }

    internal IReadOnlyList<RoleAssignment> Roles { get; }

    internal string? AccessToken { get; }

    /// <summary>A user your app has signed in (<see cref="BoldIdpSignIn.App"/>). Bold IDP trusts these values, so take them from your own sign-in and never from the browser.</summary>
    /// <param name="userId">The user's ID. It must always be the same for this user, and not empty.</param>
    /// <param name="name">The name shown in the history.</param>
    /// <param name="roles">What the user may do in Bold IDP. At least one role, each at most once.</param>
    /// <exception cref="ArgumentException">The ID, the name or the roles are missing, or a role is given twice.</exception>
    public static BoldIdpCaller FromApp(Guid userId, string name, IEnumerable<BoldIdpRole> roles)
    {
        if (userId == Guid.Empty) throw new ArgumentException("The user ID is empty.", nameof(userId));
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(roles);
        var assignments = roles.Select(r => (r ?? throw new ArgumentException("A role is missing.", nameof(roles))).Assignment).ToArray();
        if (assignments.Length == 0) throw new ArgumentException("At least one role is needed.", nameof(roles));
        if (assignments.DistinctBy(a => a.Role).Count() != assignments.Length)
        {
            throw new ArgumentException("A role is given twice. Give it once, with all its schemas.", nameof(roles));
        }

        return new BoldIdpCaller(BoldIdpSignIn.App, userId, name.Trim(), RoleAssignment.NormalizeAll(assignments), null);
    }

    /// <summary>A user Bold IDP has signed in (<see cref="BoldIdpSignIn.BoldIdp"/>). The token is checked again on every call.</summary>
    /// <param name="accessToken">The <c>AccessToken</c> from <see cref="IBoldIdpAuth.LoginAsync"/>.</param>
    /// <exception cref="ArgumentException">The token is empty.</exception>
    public static BoldIdpCaller FromSession(string accessToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(accessToken);
        return new BoldIdpCaller(BoldIdpSignIn.BoldIdp, Guid.Empty, string.Empty, [], accessToken);
    }
}

/// <summary>One of the five Bold IDP roles. Three of them can be limited to some schemas.</summary>
public sealed class BoldIdpRole
{
    private BoldIdpRole(RoleAssignment assignment) => Assignment = assignment;

    internal RoleAssignment Assignment { get; }

    /// <summary>May do everything.</summary>
    public static BoldIdpRole TenantAdmin() => All(UserRole.TenantAdmin);

    /// <summary>Reads and changes schemas and integrations, and reads analytics.</summary>
    public static BoldIdpRole SchemaDesigner() => All(UserRole.SchemaDesigner);

    /// <summary>Uploads documents and changes the document type, for all schemas.</summary>
    public static BoldIdpRole DocumentProcessor() => All(UserRole.DocumentProcessor);

    /// <summary>Uploads documents and changes the document type, for some schemas.</summary>
    /// <param name="schemaIds">The package IDs of the schemas.</param>
    /// <exception cref="ArgumentException">There is no schema in the list.</exception>
    public static BoldIdpRole DocumentProcessor(params string[] schemaIds) => Limited(UserRole.DocumentProcessor, schemaIds);

    /// <summary>Reads and works on reviews, for all schemas.</summary>
    public static BoldIdpRole ManualReviewOperator() => All(UserRole.ManualReviewOperator);

    /// <summary>Reads and works on reviews, for some schemas.</summary>
    /// <param name="schemaIds">The package IDs of the schemas.</param>
    /// <exception cref="ArgumentException">There is no schema in the list.</exception>
    public static BoldIdpRole ManualReviewOperator(params string[] schemaIds) => Limited(UserRole.ManualReviewOperator, schemaIds);

    /// <summary>Works on and assigns reviews, reads their history, overrides rules, changes the document type and reads analytics, for all schemas.</summary>
    public static BoldIdpRole ProcessingSupervisor() => All(UserRole.ProcessingSupervisor);

    /// <summary>Works on and assigns reviews, reads their history, overrides rules, changes the document type and reads analytics, for some schemas.</summary>
    /// <param name="schemaIds">The package IDs of the schemas.</param>
    /// <exception cref="ArgumentException">There is no schema in the list.</exception>
    public static BoldIdpRole ProcessingSupervisor(params string[] schemaIds) => Limited(UserRole.ProcessingSupervisor, schemaIds);

    /// <summary>A role by its name, for example from your own user table.</summary>
    /// <param name="name"><c>TenantAdmin</c>, <c>SchemaDesigner</c>, <c>DocumentProcessor</c>, <c>ManualReviewOperator</c> or <c>ProcessingSupervisor</c>, spelled exactly like this.</param>
    /// <param name="schemaIds">The package IDs of the schemas; leave it out for all schemas.</param>
    /// <exception cref="ArgumentException">The role is unknown, the list is empty, or the role cannot be limited to schemas.</exception>
    public static BoldIdpRole Parse(string name, IEnumerable<string>? schemaIds = null)
    {
        if (!UserRoles.TryParse(name, out var role)) throw new ArgumentException($"'{name}' is not a Bold IDP role.", nameof(name));
        return schemaIds is null ? All(role) : Limited(role, schemaIds);
    }

    private static BoldIdpRole All(UserRole role) => new(new RoleAssignment(role, true, []));

    // An empty list is refused: it would be easy to pass one by mistake, and it must never mean "all schemas".
    private static BoldIdpRole Limited(UserRole role, IEnumerable<string> schemaIds)
    {
        ArgumentNullException.ThrowIfNull(schemaIds);
        if (!UserRoles.IsSchemaScoped(role)) throw new ArgumentException($"{role} always covers all schemas.", nameof(schemaIds));
        var ids = schemaIds.ToArray();
        if (ids.Length == 0 || ids.Any(string.IsNullOrWhiteSpace))
        {
            throw new ArgumentException("Give at least one schema ID, and no empty ones. For all schemas, leave the list out.", nameof(schemaIds));
        }

        return new BoldIdpRole(new RoleAssignment(role, false, ids));
    }
}
