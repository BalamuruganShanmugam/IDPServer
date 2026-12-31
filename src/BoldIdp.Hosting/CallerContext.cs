using System.Security.Claims;
using BoldIdp.Application.Identity;
using BoldIdp.Application.Reviews.Audit;

namespace BoldIdp.Hosting;

/// <summary>
/// The caller of the current method call, for the core's schema limits and history. The server's HttpContext does the same: it follows
/// the call into nested scopes, and is empty for background work, also when that work was started during a call.
/// </summary>
internal sealed class CallerContext : ICallerPrincipalAccessor, IAuditRequestContext
{
    private static readonly AsyncLocal<Holder?> Current = new();

    public ClaimsPrincipal? Principal => Current.Value?.Principal;

    public Guid? UserId => Guid.TryParse(Principal?.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;

    public string? UserName => Principal?.FindFirstValue(ClaimTypes.Name);

    public string? Role => Principal?.FindFirstValue(ClaimTypes.Role);

    public string? IpAddress => null;

    /// <summary>Sets the caller until the result is disposed.</summary>
    public static IDisposable Use(ClaimsPrincipal principal) => Current.Value = new Holder { Principal = principal };

    private sealed class Holder : IDisposable
    {
        public ClaimsPrincipal? Principal;

        // Emptied, not only unset: work that was started during the call still holds this object.
        public void Dispose() => Principal = null;
    }
}
