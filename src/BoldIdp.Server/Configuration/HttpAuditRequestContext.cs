using System.Security.Claims;
using BoldIdp.Application.Reviews.Audit;

namespace BoldIdp.Api.Configuration;

/// <summary>Reads the audit caller details (name, role, IP) from the current HTTP request. Empty outside a request (e.g. background jobs).</summary>
public sealed class HttpAuditRequestContext : IAuditRequestContext
{
    private readonly IHttpContextAccessor _accessor;

    public HttpAuditRequestContext(IHttpContextAccessor accessor) => _accessor = accessor;

    private ClaimsPrincipal? User => _accessor.HttpContext?.User;

    public Guid? UserId => Guid.TryParse(User?.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;

    public string? UserName => User?.FindFirstValue(ClaimTypes.Name);

    public string? Role => User?.FindFirstValue(ClaimTypes.Role);

    public string? IpAddress => _accessor.HttpContext?.Connection.RemoteIpAddress?.ToString();
}
