using System.Security.Claims;
using BoldIdp.Application.SchemaPackages;

namespace BoldIdp.Application.Identity;

/// <summary>The schemas a caller may act on for one permission, as a test on the schema name stored on reviews, documents and monitor rows.</summary>
public sealed class SchemaAccess
{
    private readonly HashSet<string>? _names;

    private SchemaAccess(HashSet<string>? names) => _names = names;

    public static SchemaAccess All { get; } = new(null);

    public static SchemaAccess Only(IEnumerable<string> schemaNames) => new(new HashSet<string>(schemaNames, StringComparer.OrdinalIgnoreCase));

    public bool IsAll => _names is null;

    /// <summary>The covered schema names; null when all schemas are covered.</summary>
    public IReadOnlyCollection<string>? Names => _names;

    /// <summary>An item with no schema is covered only by "all schemas".</summary>
    public bool Covers(string? schemaName) =>
        _names is null || (!string.IsNullOrWhiteSpace(schemaName) && _names.Contains(schemaName));
}

/// <summary>FR-011.6: the one place that turns a caller's per-permission scope (package ids) into a schema check.</summary>
public interface ISchemaScopeResolver
{
    Task<SchemaAccess> ResolveAsync(ClaimsPrincipal principal, string permission, CancellationToken cancellationToken = default);

    Task<SchemaAccess> ResolveAsync(PermissionScope scope, CancellationToken cancellationToken = default);
}

public sealed class SchemaScopeResolver : ISchemaScopeResolver
{
    private readonly ISchemaPackageRepository _packages;

    public SchemaScopeResolver(ISchemaPackageRepository packages) => _packages = packages;

    public Task<SchemaAccess> ResolveAsync(ClaimsPrincipal principal, string permission, CancellationToken cancellationToken = default) =>
        ResolveAsync(PermissionScopes.FromPrincipal(principal, permission), cancellationToken);

    public async Task<SchemaAccess> ResolveAsync(PermissionScope scope, CancellationToken cancellationToken = default)
    {
        if (scope.AllSchemas)
        {
            return SchemaAccess.All;
        }

        if (scope.SchemaIds.Count == 0)
        {
            return SchemaAccess.Only(Array.Empty<string>());
        }

        var ids = new HashSet<string>(scope.SchemaIds, StringComparer.Ordinal);
        var names = (await _packages.ListAsync(true, cancellationToken))
            .Where(r => ids.Contains(r.Package.PackageId.Value))
            .Select(r => r.Package.SchemaName);
        return SchemaAccess.Only(names.Concat(scope.SchemaIds));
    }
}

/// <summary>The signed-in caller of the current request; null outside a request (background jobs), which is not schema-limited.</summary>
public interface ICallerPrincipalAccessor
{
    ClaimsPrincipal? Principal { get; }
}

/// <summary>The current caller's schema access for one permission. Cached per request (scoped), never across requests.</summary>
public interface ICallerSchemaScope
{
    Task<SchemaAccess> ForAsync(string permission, CancellationToken cancellationToken = default);
}

public sealed class CallerSchemaScope : ICallerSchemaScope
{
    private readonly ICallerPrincipalAccessor _caller;
    private readonly ISchemaScopeResolver _resolver;
    private readonly Dictionary<string, SchemaAccess> _cache = new(StringComparer.Ordinal);

    public CallerSchemaScope(ICallerPrincipalAccessor caller, ISchemaScopeResolver resolver)
    {
        _caller = caller;
        _resolver = resolver;
    }

    public async Task<SchemaAccess> ForAsync(string permission, CancellationToken cancellationToken = default)
    {
        if (_caller.Principal is not { Identity.IsAuthenticated: true } principal)
        {
            return SchemaAccess.All;
        }

        if (!_cache.TryGetValue(permission, out var access))
        {
            _cache[permission] = access = await _resolver.ResolveAsync(principal, permission, cancellationToken);
        }

        return access;
    }
}

/// <summary>Default outside the web host: no caller, so nothing is schema-limited.</summary>
public sealed class NoCallerPrincipalAccessor : ICallerPrincipalAccessor
{
    public ClaimsPrincipal? Principal => null;
}

/// <summary>The object exists but is outside the caller's schema scope; reported as 404 so its existence is not revealed (D-06).</summary>
public sealed class OutOfScopeException : Exception
{
    public OutOfScopeException() : base("Not found.")
    {
    }
}
