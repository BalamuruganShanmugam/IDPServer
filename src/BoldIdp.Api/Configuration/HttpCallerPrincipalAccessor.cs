using System.Security.Claims;
using BoldIdp.Application.Identity;

namespace BoldIdp.Api.Configuration;

public sealed class HttpCallerPrincipalAccessor : ICallerPrincipalAccessor
{
    private readonly IHttpContextAccessor _accessor;

    public HttpCallerPrincipalAccessor(IHttpContextAccessor accessor) => _accessor = accessor;

    public ClaimsPrincipal? Principal => _accessor.HttpContext?.User;
}
