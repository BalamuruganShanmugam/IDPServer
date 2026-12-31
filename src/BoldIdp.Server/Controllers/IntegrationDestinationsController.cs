using BoldIdp.Application.Contracts.Integrations;
using BoldIdp.Application.Integrations;
using BoldIdp.Domain.Integrations;
using Microsoft.AspNetCore.Mvc;

namespace BoldIdp.Api.Controllers;

/// <summary>
/// Integration Destinations API — manage where approved documents go TO
/// </summary>
[ApiController]
[Microsoft.AspNetCore.Authorization.Authorize(Policy = BoldIdp.Application.EmailIntake.EmailIntakePermissions.Read)]
[Route("api/v1/integrations/destinations")]
public sealed class IntegrationDestinationsController : ControllerBase
{
    private readonly DestinationService _destinations;

    public IntegrationDestinationsController(DestinationService destinations) => _destinations = destinations;

    /// <summary>
    /// Get all integration destinations for the current tenant
    /// </summary>
    [HttpGet]
    [ProducesResponseType(typeof(IEnumerable<IntegrationDestinationResponse>), StatusCodes.Status200OK)]
    public Task<IActionResult> ListDestinations(CancellationToken ct) =>
        RunAsync(() => _destinations.ListAsync(ct));

    /// <summary>
    /// Get destinations by type
    /// </summary>
    [HttpGet("by-type/{destinationType}")]
    [ProducesResponseType(typeof(IEnumerable<IntegrationDestinationResponse>), StatusCodes.Status200OK)]
    public Task<IActionResult> GetByType([FromRoute] string destinationType, CancellationToken ct) =>
        RunAsync(() => _destinations.ListByTypeAsync(destinationType, ct));

    /// <summary>
    /// Get a specific destination by ID
    /// </summary>
    [HttpGet("{id}")]
    [ProducesResponseType(typeof(IntegrationDestinationResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public Task<IActionResult> GetDestination([FromRoute] Guid id, CancellationToken ct) =>
        RunAsync(() => _destinations.GetAsync(id, ct));

    /// <summary>
    /// Create a new integration destination
    /// </summary>
    [Microsoft.AspNetCore.Authorization.Authorize(Policy = BoldIdp.Application.EmailIntake.EmailIntakePermissions.Manage)]
    [HttpPost]
    [ProducesResponseType(typeof(IntegrationDestinationResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public Task<IActionResult> CreateDestination(
        [FromBody] CreateIntegrationDestinationRequest request,
        CancellationToken ct) =>
        RunAsync(() => _destinations.CreateAsync(request, UserName, ct), created => CreatedAtAction(nameof(GetDestination), new { id = created.Id }, created));

    /// <summary>
    /// Update an existing integration destination
    /// </summary>
    [Microsoft.AspNetCore.Authorization.Authorize(Policy = BoldIdp.Application.EmailIntake.EmailIntakePermissions.Manage)]
    [HttpPut("{id}")]
    [ProducesResponseType(typeof(IntegrationDestinationResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public Task<IActionResult> UpdateDestination(
        [FromRoute] Guid id,
        [FromBody] UpdateIntegrationDestinationRequest request,
        CancellationToken ct) =>
        RunAsync(() => _destinations.UpdateAsync(id, request, UserName, ct));

    /// <summary>
    /// How many exports wait for this destination and would stop if it were deleted.
    /// </summary>
    [Microsoft.AspNetCore.Authorization.Authorize(Policy = BoldIdp.Application.EmailIntake.EmailIntakePermissions.Manage)]
    [HttpGet("{id}/waiting-exports")]
    [ProducesResponseType(typeof(WaitingExportsResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<WaitingExportsResponse>> GetWaitingExports([FromRoute] Guid id, CancellationToken ct)
    {
        try
        {
            return Ok(new WaitingExportsResponse(await _destinations.CountWaitingExportsAsync(id, ct)));
        }
        catch (DestinationRequestException ex)
        {
            return Refused(ex);
        }
    }

    public sealed record WaitingExportsResponse(int Count);

    /// <summary>
    /// Delete an integration destination. Exports that wait for it stop with the reason "Destination was deleted".
    /// </summary>
    [Microsoft.AspNetCore.Authorization.Authorize(Policy = BoldIdp.Application.EmailIntake.EmailIntakePermissions.Manage)]
    [HttpDelete("{id}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public Task<IActionResult> DeleteDestination([FromRoute] Guid id, CancellationToken ct) =>
        RunAsync(async () =>
        {
            await _destinations.DeleteAsync(id, ct);
            return true;
        }, _ => NoContent());

    /// <summary>
    /// Test connection to a destination
    /// </summary>
    [Microsoft.AspNetCore.Authorization.Authorize(Policy = BoldIdp.Application.EmailIntake.EmailIntakePermissions.Manage)]
    [HttpPost("{id}/test-connection")]
    [ProducesResponseType(typeof(TestIntegrationDestinationResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public Task<IActionResult> TestConnection(
        [FromRoute] Guid id,
        [FromBody] TestIntegrationDestinationRequest? request,
        CancellationToken ct) =>
        RunAsync(() => _destinations.TestAsync(id, request, ct));

    /// <summary>Tests an unsaved destination configuration (used by the wizard).</summary>
    [Microsoft.AspNetCore.Authorization.Authorize(Policy = BoldIdp.Application.EmailIntake.EmailIntakePermissions.Manage)]
    [HttpPost("test")]
    public Task<IActionResult> TestUnsaved([FromBody] AdHocDestinationRequest request, CancellationToken ct) =>
        RunAsync(() => _destinations.TestUnsavedAsync(request, ct));

    /// <summary>Sends one sample document to an unsaved destination configuration.</summary>
    [Microsoft.AspNetCore.Authorization.Authorize(Policy = BoldIdp.Application.EmailIntake.EmailIntakePermissions.Manage)]
    [HttpPost("sample")]
    public Task<IActionResult> SendSample([FromBody] AdHocDestinationRequest request, CancellationToken ct) =>
        RunAsync(() => _destinations.SendSampleAsync(request, ct));

    /// <summary>Approved documents, by a person or automatically, newest first, for the wizard preview picker: up to 20 of each schema.</summary>
    [HttpGet("preview-documents")]
    public async Task<IActionResult> PreviewDocuments([FromServices] BoldIdp.Application.Exports.ApprovedDocuments approved, CancellationToken ct) =>
        Ok(await approved.ListAsync(ct));

    /// <summary>
    /// The approved field values of one document, used to build the wizard preview. Read-only. "payload" is the schema-shaped
    /// payload the export sends (FR-7D.5), before any destination field mapping; null when the document's schema package is gone.
    /// </summary>
    [HttpGet("preview-documents/{documentId:guid}")]
    public async Task<IActionResult> PreviewDocument(Guid documentId, [FromServices] BoldIdp.Application.Exports.ApprovedDocuments approved, CancellationToken ct) =>
        await approved.GetAsync(documentId, ct) is { } values ? Ok(values) : NotFound(new { error = "No approved document was found." });

    /// <summary>Lists the columns of an existing database table.</summary>
    [Microsoft.AspNetCore.Authorization.Authorize(Policy = BoldIdp.Application.EmailIntake.EmailIntakePermissions.Manage)]
    [HttpPost("database/discover-columns")]
    public Task<IActionResult> DiscoverColumns([FromBody] AdHocDestinationRequest request, CancellationToken ct) =>
        RunAsync(() => _destinations.DiscoverColumnsAsync(request, ct));

    /// <summary>The tables of the connection's database schema, with whether Bold IDP manages each, for the table-name dropdown.</summary>
    [Microsoft.AspNetCore.Authorization.Authorize(Policy = BoldIdp.Application.EmailIntake.EmailIntakePermissions.Manage)]
    [HttpPost("database/tables")]
    public Task<IActionResult> ListTables([FromBody] AdHocDestinationRequest request, CancellationToken ct) =>
        RunAsync(() => _destinations.ListTablesAsync(request, ct));

    /// <summary>
    /// The state of one schema's tables (main and child tables): whether each exists, whether Bold IDP manages it, and its columns with
    /// what a delivery needs to know (nullable, default, filled by the database).
    /// </summary>
    [Microsoft.AspNetCore.Authorization.Authorize(Policy = BoldIdp.Application.EmailIntake.EmailIntakePermissions.Manage)]
    [HttpPost("database/inspect")]
    public Task<IActionResult> InspectTables([FromBody] AdHocDestinationRequest request, CancellationToken ct) =>
        RunAsync(() => _destinations.InspectTablesAsync(request, ct));

    /// <summary>
    /// Lists JSON envelopes written by the local webhook inbox. No outbound call.
    /// </summary>
    [HttpGet("{id}/inbox")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public Task<IActionResult> ListInbox([FromRoute] Guid id, CancellationToken ct) =>
        RunAsync(() => _destinations.ListInboxAsync(id, ct), deliveries => Ok(deliveries.Select(delivery => new
        {
            delivery.DeliveryId,
            delivery.RelativePath,
            delivery.WrittenAtUtc,
            delivery.PayloadJson,
        })));

    /// <summary>
    /// Manually trigger delivery of documents to this destination
    /// </summary>
    [Microsoft.AspNetCore.Authorization.Authorize(Policy = BoldIdp.Application.EmailIntake.EmailIntakePermissions.Manage)]
    [HttpPost("{id}/deliver")]
    [ProducesResponseType(typeof(ManualDeliveryResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public Task<IActionResult> ManualDelivery(
        [FromRoute] Guid id,
        [FromBody] ManualDeliveryRequest request,
        CancellationToken ct) =>
        RunAsync(() => _destinations.DeliverAsync(id, request, ct));

    /// <summary>
    /// Get supported destination types
    /// </summary>
    [HttpGet("supported-types")]
    [ProducesResponseType(typeof(IEnumerable<object>), StatusCodes.Status200OK)]
    public IActionResult GetSupportedTypes()
    {
        var types = Enum.GetValues(typeof(IntegrationDestinationType))
            .Cast<IntegrationDestinationType>()
            .Select(t => new { id = (int)t, name = t.ToString() })
            .ToList();

        return Ok(types);
    }

    /// <summary>
    /// Get supported delivery modes
    /// </summary>
    [HttpGet("supported-delivery-modes")]
    [ProducesResponseType(typeof(IEnumerable<object>), StatusCodes.Status200OK)]
    public IActionResult GetSupportedDeliveryModes()
    {
        var modes = Enum.GetValues(typeof(DeliveryMode))
            .Cast<DeliveryMode>()
            .Select(m => new { id = (int)m, name = m.ToString() })
            .ToList();

        return Ok(modes);
    }

    private string UserName => User?.Identity?.Name ?? "system";

    private async Task<IActionResult> RunAsync<T>(Func<Task<T>> request, Func<T, IActionResult>? answer = null)
    {
        try
        {
            var result = await request();
            return answer is null ? Ok(result) : answer(result);
        }
        catch (DestinationRequestException ex)
        {
            return Refused(ex);
        }
    }

    private ActionResult Refused(DestinationRequestException ex) => ex.Refusal switch
    {
        DestinationRefusal.NotFound => NotFound(),
        DestinationRefusal.Conflict => Conflict(new { error = ex.Message }),
        _ when ex.SftpKey is { } key => BadRequest(new { error = ex.Message, hostKey = key.HostKey, hostKeyStatus = key.HostKeyStatus }),
        _ => BadRequest(new { error = ex.Message }),
    };
}
