using Asp.Versioning;
using BoldIdp.Application.Identity;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BoldIdp.Api.Controllers;

/// <summary>Admin > Audit Logs (master spec §9, §10.4). Newest first.</summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/admin/audit-logs")]
public sealed class AdminAuditLogsController : ControllerBase
{
    private readonly AdminAuditQueryService _query;

    public AdminAuditLogsController(AdminAuditQueryService query) => _query = query;

    [HttpGet(Name = "GetAdminAuditLogs")]
    [Authorize(Policy = AdminPermissions.AuditRead)]
    [ProducesResponseType(typeof(AuditEventPageDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<AuditEventPageDto>> List(
        [FromQuery] string? category,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = AdminAuditQueryService.DefaultPageSize,
        CancellationToken cancellationToken = default) =>
        Ok(await _query.ListAsync(category, page, pageSize, cancellationToken));
}
