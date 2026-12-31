using System.Security.Claims;
using Asp.Versioning;
using BoldIdp.Application.ApiIntake;
using BoldIdp.Application.EmailIntake;
using BoldIdp.Application.Identity;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BoldIdp.Api.Controllers;

/// <summary>REST API sources (S-009E): admin screens. Callers use InboundController.</summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/api-sources")]
[Produces("application/json", "application/problem+json")]
public sealed class ApiSourcesController : ControllerBase
{
    private readonly ApiSourceService _service;

    public ApiSourcesController(ApiSourceService service) => _service = service;

    [HttpGet("settings", Name = "GetApiIntakeSettings")]
    [Authorize(Policy = EmailIntakePermissions.Read)]
    [ProducesResponseType(typeof(ApiIntakeSettingsDto), StatusCodes.Status200OK)]
    public ActionResult<ApiIntakeSettingsDto> Settings() => Ok(_service.GetSettings());

    [HttpGet(Name = "GetApiSources")]
    [Authorize(Policy = EmailIntakePermissions.Read)]
    [ProducesResponseType(typeof(IReadOnlyList<ApiSourceDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<ApiSourceDto>>> List(CancellationToken cancellationToken) =>
        Ok(await _service.ListAsync(cancellationToken));

    [HttpGet("{id:guid}", Name = "GetApiSource")]
    [Authorize(Policy = EmailIntakePermissions.Read)]
    [ProducesResponseType(typeof(ApiSourceDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public Task<IActionResult> Get([FromRoute] Guid id, CancellationToken cancellationToken) =>
        Run(() => _service.GetAsync(id, cancellationToken));

    [HttpGet("{id:guid}/requests", Name = "GetApiSourceRequests")]
    [Authorize(Policy = EmailIntakePermissions.Read)]
    [ProducesResponseType(typeof(IReadOnlyList<ApiRequestDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public Task<IActionResult> Requests([FromRoute] Guid id, [FromQuery] int limit = 100, CancellationToken cancellationToken = default) =>
        Run(() => _service.ListRequestsAsync(id, limit, cancellationToken));

    [HttpPost(Name = "CreateApiSource")]
    [Authorize(Policy = EmailIntakePermissions.Manage)]
    [ProducesResponseType(typeof(ApiSourceCreatedDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Create([FromBody] CreateApiSourceRequest request, CancellationToken cancellationToken)
    {
        try
        {
            var created = await _service.CreateAsync(request, Actor(), cancellationToken);
            Response.Headers.CacheControl = "no-store";
            return CreatedAtRoute("GetApiSource", new { id = created.Source.Id, version = "1.0" }, created);
        }
        catch (ApiSourceValidationException ex)
        {
            return Invalid(ex);
        }
    }

    [HttpPut("{id:guid}", Name = "UpdateApiSource")]
    [Authorize(Policy = EmailIntakePermissions.Manage)]
    [ProducesResponseType(typeof(ApiSourceDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public Task<IActionResult> Update([FromRoute] Guid id, [FromBody] UpdateApiSourceRequest request, CancellationToken cancellationToken) =>
        Run(() => _service.UpdateAsync(id, request, Actor(), cancellationToken));

    [HttpPost("{id:guid}/signing/enable", Name = "EnableApiSourceSigning")]
    [Authorize(Policy = EmailIntakePermissions.Manage)]
    [ProducesResponseType(typeof(ApiCredentialDto), StatusCodes.Status200OK)]
    public Task<IActionResult> EnableSigning([FromRoute] Guid id, CancellationToken cancellationToken) =>
        Run(() => _service.EnableSigningAsync(id, Actor(), cancellationToken), noStore: true);

    [HttpPost("{id:guid}/signing/disable", Name = "DisableApiSourceSigning")]
    [Authorize(Policy = EmailIntakePermissions.Manage)]
    [ProducesResponseType(typeof(ApiSourceDto), StatusCodes.Status200OK)]
    public Task<IActionResult> DisableSigning([FromRoute] Guid id, CancellationToken cancellationToken) =>
        Run(() => _service.DisableSigningAsync(id, Actor(), cancellationToken));

    [HttpPost("{id:guid}/api-key/regenerate", Name = "RegenerateApiSourceKey")]
    [Authorize(Policy = EmailIntakePermissions.Manage)]
    [ProducesResponseType(typeof(ApiCredentialDto), StatusCodes.Status200OK)]
    public Task<IActionResult> RegenerateKey([FromRoute] Guid id, [FromBody] RegenerateCredentialRequest request, CancellationToken cancellationToken) =>
        Run(() => _service.RegenerateApiKeyAsync(id, request, Actor(), cancellationToken), noStore: true);

    [HttpPost("{id:guid}/api-key/revoke-previous", Name = "RevokePreviousApiSourceKey")]
    [Authorize(Policy = EmailIntakePermissions.Manage)]
    [ProducesResponseType(typeof(ApiSourceDto), StatusCodes.Status200OK)]
    public Task<IActionResult> RevokeKey([FromRoute] Guid id, CancellationToken cancellationToken) =>
        Run(() => _service.RevokePreviousApiKeyAsync(id, Actor(), cancellationToken));

    [HttpPost("{id:guid}/hmac-secret/regenerate", Name = "RegenerateApiSourceSecret")]
    [Authorize(Policy = EmailIntakePermissions.Manage)]
    [ProducesResponseType(typeof(ApiCredentialDto), StatusCodes.Status200OK)]
    public Task<IActionResult> RegenerateSecret([FromRoute] Guid id, [FromBody] RegenerateCredentialRequest request, CancellationToken cancellationToken) =>
        Run(() => _service.RegenerateHmacSecretAsync(id, request, Actor(), cancellationToken), noStore: true);

    [HttpPost("{id:guid}/hmac-secret/revoke-previous", Name = "RevokePreviousApiSourceSecret")]
    [Authorize(Policy = EmailIntakePermissions.Manage)]
    [ProducesResponseType(typeof(ApiSourceDto), StatusCodes.Status200OK)]
    public Task<IActionResult> RevokeSecret([FromRoute] Guid id, CancellationToken cancellationToken) =>
        Run(() => _service.RevokePreviousHmacSecretAsync(id, Actor(), cancellationToken));

    [HttpPost("{id:guid}/enable", Name = "EnableApiSource")]
    [Authorize(Policy = EmailIntakePermissions.Manage)]
    [ProducesResponseType(typeof(ApiSourceDto), StatusCodes.Status200OK)]
    public Task<IActionResult> Enable([FromRoute] Guid id, CancellationToken cancellationToken) =>
        Run(() => _service.EnableAsync(id, Actor(), cancellationToken));

    [HttpPost("{id:guid}/disable", Name = "DisableApiSource")]
    [Authorize(Policy = EmailIntakePermissions.Manage)]
    [ProducesResponseType(typeof(ApiSourceDto), StatusCodes.Status200OK)]
    public Task<IActionResult> Disable([FromRoute] Guid id, CancellationToken cancellationToken) =>
        Run(() => _service.DisableAsync(id, Actor(), cancellationToken));

    [HttpDelete("{id:guid}", Name = "DeleteApiSource")]
    [Authorize(Policy = EmailIntakePermissions.Manage)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Delete([FromRoute] Guid id, CancellationToken cancellationToken)
    {
        try
        {
            await _service.DeleteAsync(id, Actor(), cancellationToken);
            return NoContent();
        }
        catch (ApiSourceNotFoundException ex)
        {
            return Problem(ex.Message, statusCode: StatusCodes.Status404NotFound, title: "ApiSourceNotFound");
        }
    }

    private async Task<IActionResult> Run<T>(Func<Task<T>> action, bool noStore = false)
    {
        try
        {
            var result = await action();
            if (noStore)
            {
                Response.Headers.CacheControl = "no-store";
            }

            return Ok(result);
        }
        catch (ApiSourceNotFoundException ex)
        {
            return Problem(ex.Message, statusCode: StatusCodes.Status404NotFound, title: "ApiSourceNotFound");
        }
        catch (ApiSourceValidationException ex)
        {
            return Invalid(ex);
        }
    }

    private ObjectResult Invalid(ApiSourceValidationException ex)
    {
        var problem = new ProblemDetails
        {
            Status = StatusCodes.Status400BadRequest,
            Title = "ApiSourceInvalid",
            Detail = ex.Message,
            Instance = HttpContext?.Request.Path.Value
        };
        problem.Extensions["errors"] = ex.Errors.Select(e => new { field = e.Field, message = e.Message }).ToArray();
        return new ObjectResult(problem) { StatusCode = StatusCodes.Status400BadRequest, ContentTypes = { "application/problem+json" } };
    }

    private AdminActor Actor()
    {
        var id = User.FindFirstValue(ClaimTypes.NameIdentifier);
        return new AdminActor(Guid.TryParse(id, out var g) && g != Guid.Empty ? g : null, User.FindFirstValue(ClaimTypes.Name) ?? "Unknown user");
    }
}
