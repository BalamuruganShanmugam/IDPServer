using System.Security.Claims;
using Asp.Versioning;
using BoldIdp.Application.SchemaPackages;
using BoldIdp.Application.SchemaPackages.Catalog;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BoldIdp.Api.Controllers;

[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/admin")]
[Produces("application/json", "application/problem+json")]
public sealed class SchemaAdminController : ControllerBase
{
    private readonly IMediator _mediator;

    public SchemaAdminController(IMediator mediator) => _mediator = mediator;

    private bool CanManage => User.HasClaim(SchemaPermissions.ClaimType, SchemaPermissions.Manage);
    private string ActorId => User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub") ?? "unknown";

    [HttpGet("packages")]
    [Authorize(Policy = SchemaPermissions.Manage)]
    [ProducesResponseType(typeof(AdminPackageListResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetPackages(CancellationToken cancellationToken) =>
        Ok(await _mediator.Send(new GetAdminPackagesQuery(), cancellationToken));

    [HttpGet("packages/{packageId}")]
    [Authorize(Policy = SchemaPermissions.Manage)]
    [ProducesResponseType(typeof(AdminPackageDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetPackage(string packageId, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new GetAdminPackageQuery(packageId), cancellationToken);
        return result is null ? NotFound() : Ok(result);
    }

    [HttpPost("packages/bulk-enable")]
    [Authorize(Policy = SchemaPermissions.Manage)]
    [ProducesResponseType(typeof(BulkOperationResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> BulkEnable([FromBody] BulkOperationRequest body, CancellationToken cancellationToken) =>
        Ok(await _mediator.Send(new BulkEnablePackagesCommand(body, CanManage), cancellationToken));

    [HttpPost("packages/bulk-disable")]
    [Authorize(Policy = SchemaPermissions.Manage)]
    [ProducesResponseType(typeof(BulkOperationResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> BulkDisable([FromBody] BulkOperationRequest body, CancellationToken cancellationToken) =>
        Ok(await _mediator.Send(new BulkDisablePackagesCommand(body, CanManage), cancellationToken));

    [HttpPost("packages/bulk-archive")]
    [Authorize(Policy = SchemaPermissions.Manage)]
    [ProducesResponseType(typeof(BulkOperationResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> BulkArchive([FromBody] BulkOperationRequest body, CancellationToken cancellationToken) =>
        Ok(await _mediator.Send(new BulkArchivePackagesCommand(body, ActorId, CanManage), cancellationToken));

    [HttpPost("packages/bulk-restore")]
    [Authorize(Policy = SchemaPermissions.Manage)]
    [ProducesResponseType(typeof(BulkOperationResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> BulkRestore([FromBody] BulkOperationRequest body, CancellationToken cancellationToken) =>
        Ok(await _mediator.Send(new BulkRestorePackagesCommand(body, CanManage), cancellationToken));

    [HttpGet("packages/archived")]
    [Authorize(Policy = SchemaPermissions.Manage)]
    [ProducesResponseType(typeof(AdminPackageListResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetArchived(CancellationToken cancellationToken) =>
        Ok(await _mediator.Send(new GetArchivedAdminPackagesQuery(), cancellationToken));

    [HttpDelete("packages/{packageId}/purge")]
    [Authorize(Policy = SchemaPermissions.Manage)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Purge(string packageId, CancellationToken cancellationToken)
    {
        var purged = await _mediator.Send(new PurgeAdminPackageCommand(packageId, CanManage), cancellationToken);
        return purged ? NoContent() : NotFound();
    }

    [HttpGet("system/stats")]
    [Authorize(Policy = SchemaPermissions.Manage)]
    [ProducesResponseType(typeof(SystemStatsDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetStats(CancellationToken cancellationToken) =>
        Ok(await _mediator.Send(new GetSystemStatsQuery(), cancellationToken));

    [HttpGet("system/health")]
    [Authorize(Policy = SchemaPermissions.Manage)]
    [ProducesResponseType(typeof(SystemHealthDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetHealth(CancellationToken cancellationToken) =>
        Ok(await _mediator.Send(new GetSystemHealthQuery(), cancellationToken));

    [HttpPost("system/maintenance")]
    [Authorize(Policy = SchemaPermissions.Manage)]
    [ProducesResponseType(typeof(MaintenanceResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> RunMaintenance([FromBody] MaintenanceRequest body, CancellationToken cancellationToken) =>
        Ok(await _mediator.Send(new RunSystemMaintenanceCommand(body, CanManage), cancellationToken));

    [HttpGet("users/{userId}/packages")]
    [Authorize(Policy = SchemaPermissions.Manage)]
    [ProducesResponseType(typeof(AdminPackageListResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetUserPackages(string userId, CancellationToken cancellationToken) =>
        Ok(await _mediator.Send(new GetUserPackagesQuery(userId), cancellationToken));

    [HttpPost("packages/{packageId}/ownership")]
    [Authorize(Policy = SchemaPermissions.Manage)]
    [ProducesResponseType(typeof(SchemaPackageDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> TransferOwnership(string packageId, [FromBody] TransferOwnershipRequest body, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new TransferPackageOwnershipCommand(packageId, body with { ActorId = ActorId, CanManage = CanManage }), cancellationToken);
        return result is null ? NotFound() : Ok(result);
    }
}
